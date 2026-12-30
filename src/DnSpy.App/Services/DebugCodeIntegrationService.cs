using System.Collections.Specialized;
using System.ComponentModel;
using System.Linq;
using Avalonia.Threading;
using dnlib.DotNet;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.Services;

/// <summary>A source location at which the debugger is currently stopped.</summary>
public sealed record DebugSourceLocation(string SourcePath, int Line, int? Column = null);

/// <summary>Snapshot of one breakpoint in the shared debugger breakpoint store.</summary>
public sealed record DebugStoredBreakpoint(
	string FilePath,
	int Line,
	DapBreakpointSpec Spec,
	bool Verified,
	bool Pending,
	string? Message,
	int Id,
	string? FunctionName = null,
	bool IsTemporary = false)
{
	public bool IsFunctionBreakpoint => !string.IsNullOrWhiteSpace(FunctionName);
	public bool IsTemporaryBreakpoint => IsTemporary || Spec.IsTemporary;
	public string NameText => IsFunctionBreakpoint ? FunctionName! : $"{System.IO.Path.GetFileName(FilePath)}:{Line}";
	public bool Enabled => Spec.Enabled;
	public bool IsTracepoint => !string.IsNullOrWhiteSpace(Spec.LogMessage);
	public bool HasCondition => !string.IsNullOrWhiteSpace(Spec.Condition);
	public bool HasHitCondition => !string.IsNullOrWhiteSpace(Spec.HitCondition);
	public bool HasFilter => !string.IsNullOrWhiteSpace(Spec.Filter);
	public bool HasOptions => HasCondition || HasHitCondition || HasFilter || IsTracepoint;
	public string StatusText => !Enabled ? Localization.T("Disabled") : Pending ? Localization.T("Pending") : Verified ? Localization.T("Verified") : Localization.T("Unverified");

	public string OptionsText
	{
		get
		{
			var parts = new List<string>(4);
			if (HasCondition)
				parts.Add(Spec.ConditionKind == DapBreakpointConditionKind.WhenChanged
					? string.Format(Localization.T("Condition (when changed): {0}"), Spec.Condition)
					: string.Format(Localization.T("Condition: {0}"), Spec.Condition));
			if (HasHitCondition)
				parts.Add(string.Format(Localization.T("Hit count: {0}"), Spec.HitCondition));
			if (HasFilter)
				parts.Add(string.Format(Localization.T("Filter: {0}"), Spec.Filter));
			if (IsTracepoint)
				parts.Add(Spec.ContinueOnHit
					? string.Format(Localization.T("Log: {0}"), Spec.LogMessage)
					: string.Format(Localization.T("Log (break): {0}"), Spec.LogMessage));
			return string.Join(" · ", parts);
		}
	}

	public string ToolTipText
	{
		get
		{
			var builder = new System.Text.StringBuilder();
			builder.Append(FilePath).Append(':').Append(Line);
			builder.Append('\n').Append(StatusText);
			if (!string.IsNullOrWhiteSpace(Message))
				builder.Append(": ").Append(Message);
			if (HasOptions)
				builder.Append('\n').Append(OptionsText);
			return builder.ToString();
		}
	}
}

/// <summary>Request to navigate a code document view to a specific 1-based line.</summary>
public sealed class DebugNavigationRequest : EventArgs
{
	public DebugNavigationRequest(CodeDocumentViewModel document, int line)
	{
		Document = document;
		Line = line;
	}

	public CodeDocumentViewModel Document { get; }
	public int Line { get; }
}

/// <summary>
/// Shared bridge between the code documents/views and the debugger window:
/// <list type="bullet">
/// <item>persists breakpoints across DebuggerWindow lifetimes and synchronizes them with the active
/// <see cref="DebuggerWindowViewModel"/> (store is canonical while no window is open; the view model
/// is mirrored while a window is open);</item>
/// <item>builds/caches <see cref="DebugDocumentMap"/> source maps per open document;</item>
/// <item>publishes the current stopped source location from the debugger stack frame;</item>
/// <item>implements breakpoint, class-breakpoint, exception-settings, show-next-statement and
/// go-to-disassembly operations on top of real source locations.</item>
/// </list>
/// </summary>
public sealed class DebugCodeIntegrationService : IDisposable
{
	private readonly MainWindow _window;
	private readonly MainWindowViewModel _main;
	private readonly DebugCodeMappingService _mappingService = new();
	private readonly object _mapLock = new();
	private readonly Dictionary<CodeDocumentViewModel, (string Text, DebugDocumentMap Map)> _mapCache = new();
	private readonly Dictionary<CodeDocumentViewModel, Task<DebugDocumentMap>> _pendingMaps = new();
	private readonly Dictionary<string, (DebugStoredBreakpoint Breakpoint, DateTime RemovedUtc)> _recentlyRemoved = new();

	private List<DebugStoredBreakpoint> _breakpoints = new();
	private readonly Dictionary<string, TemporaryBreakpoint> _temporaryBreakpoints = new(StringComparerForPaths());
	private bool _cleaningTemporaryBreakpoint;
	private bool _syncingTemporaryBreakpoint;
	private DebuggerWindow? _debuggerWindow;
	private DebuggerWindowViewModel? _debuggerVm;
	private DebugSourceLocation? _currentLocation;
	private bool _syncingStoreToVm;
	private bool _disposed;

	public DebugCodeIntegrationService(MainWindow window, MainWindowViewModel main)
	{
		_window = window ?? throw new ArgumentNullException(nameof(window));
		_main = main ?? throw new ArgumentNullException(nameof(main));
		LoadBreakpointsFromSettings();
	}

	public event EventHandler? BreakpointsChanged;
	public event EventHandler? CurrentStatementChanged;
	public event EventHandler? DebuggerStateChanged;
	public event EventHandler<CodeDocumentViewModel>? DocumentMapChanged;
	public event EventHandler<DebugNavigationRequest>? NavigationRequested;

	public IReadOnlyList<DebugStoredBreakpoint> Breakpoints => _breakpoints;
	public DebuggerWindow? ActiveDebuggerWindow => _debuggerWindow;
	public DebuggerWindowViewModel? ActiveDebugger => _debuggerVm;
	public DebugSourceLocation? CurrentSourceLocation => _currentLocation;
	public StackFrameItemViewModel? CurrentFrame => _debuggerVm?.SelectedFrame;
	public bool IsPaused => _debuggerVm?.IsPaused == true;
	public bool CanShowNextStatement => IsPaused && CurrentSourceLocation is not null;
	public bool CanContinue => _debuggerVm?.CanContinue == true;
	public bool CanPause => _debuggerVm?.CanPause == true;
	public bool CanStop => _debuggerVm?.CanStop == true;
	public bool CanRestart => _debuggerVm?.CanRestart == true;
	public bool CanDetach => _debuggerVm?.CanDetach == true;

	// ---------------------------------------------------------------------
	// Debugger window attachment / breakpoint store synchronization
	// ---------------------------------------------------------------------

	public DebuggerWindow? EnsureDebuggerWindow()
	{
		if (_disposed)
			return null;
		if (_window.ActiveDebuggerWindow is { IsVisible: true } existing)
		{
			if (!ReferenceEquals(_debuggerWindow, existing))
				AttachDebuggerWindow(existing, syncStoreToViewModel: true);
			return existing;
		}
		_main.OpenDebuggerCommand.Execute(null);
		var created = _window.ActiveDebuggerWindow;
		if (created is not null && !ReferenceEquals(_debuggerWindow, created))
			AttachDebuggerWindow(created, syncStoreToViewModel: true);
		return created;
	}

	/// <summary>
	/// Binds the shared store to a newly created DebuggerWindow and optionally pushes stored
	/// breakpoints into its view model (used when opening a new window).
	/// </summary>
	public void AttachDebuggerWindow(DebuggerWindow window, bool syncStoreToViewModel)
	{
		ArgumentNullException.ThrowIfNull(window);
		if (_disposed)
			return;
		if (ReferenceEquals(_debuggerWindow, window))
		{
			UpdateCurrentStatement();
			RaiseDebuggerStateChanged();
			return;
		}
		DetachDebuggerWindow();
		_debuggerWindow = window;
		_debuggerVm = window.ViewModel;
		_debuggerVm.BreakpointsChanged += OnVmBreakpointsChanged;
		_debuggerVm.PropertyChanged += OnVmPropertyChanged;
		_debuggerVm.Breakpoints.CollectionChanged += OnVmBreakpointsCollectionChanged;
		_debuggerVm.StackFrames.CollectionChanged += OnVmStackFramesCollectionChanged;
		window.Closed += OnDebuggerWindowClosed;

		if (syncStoreToViewModel && _breakpoints.Count > 0)
			_ = SyncStoreToViewModelAsync(window, window.ViewModel, _breakpoints);
		else
			RebuildStoreFromVm(notify: true);
		UpdateCurrentStatement();
		RaiseDebuggerStateChanged();
	}

	public void DetachDebuggerWindow(DebuggerWindow? window = null)
	{
		if (window is not null && !ReferenceEquals(window, _debuggerWindow))
			return;
		if (_debuggerVm is not null)
			RebuildStoreFromVm(notify: false);
		if (_temporaryBreakpoints.Count > 0)
			RestoreTemporaryBreakpointsInStore();
		if (_debuggerWindow is not null)
			_debuggerWindow.Closed -= OnDebuggerWindowClosed;
		if (_debuggerVm is not null)
		{
			_debuggerVm.BreakpointsChanged -= OnVmBreakpointsChanged;
			_debuggerVm.PropertyChanged -= OnVmPropertyChanged;
			_debuggerVm.Breakpoints.CollectionChanged -= OnVmBreakpointsCollectionChanged;
			_debuggerVm.StackFrames.CollectionChanged -= OnVmStackFramesCollectionChanged;
		}
		_debuggerWindow = null;
		_debuggerVm = null;
		bool hadLocation = _currentLocation is not null;
		_currentLocation = null;
		if (hadLocation)
			CurrentStatementChanged?.Invoke(this, EventArgs.Empty);
		RaiseDebuggerStateChanged();
	}

	private void OnDebuggerWindowClosed(object? sender, EventArgs e)
	{
		if (sender is DebuggerWindow window)
			DetachDebuggerWindow(window);
	}

	private void OnVmBreakpointsChanged(object? sender, EventArgs e)
	{
		if (_syncingStoreToVm || _disposed)
			return;
		RebuildStoreFromVm(notify: true);
	}

	private void OnVmBreakpointsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		if (_syncingStoreToVm || _disposed)
			return;
		RebuildStoreFromVm(notify: true);
	}

	private void OnVmStackFramesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		if (_disposed)
			return;
		UpdateCurrentStatement();
		RaiseDebuggerStateChanged();
	}

	private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
	{
		if (_disposed)
			return;
		if (e.PropertyName is nameof(DebuggerWindowViewModel.ViewState)
			or nameof(DebuggerWindowViewModel.IsPaused)
			or nameof(DebuggerWindowViewModel.IsRunning)
			or nameof(DebuggerWindowViewModel.IsLaunching)
			or nameof(DebuggerWindowViewModel.IsNotDebugging)
			or nameof(DebuggerWindowViewModel.IsExited)
			or nameof(DebuggerWindowViewModel.SelectedFrame)
			or nameof(DebuggerWindowViewModel.SelectedFrameId)
			or nameof(DebuggerWindowViewModel.CanContinue)
			or nameof(DebuggerWindowViewModel.CanPause)
			or nameof(DebuggerWindowViewModel.CanStop)
			or nameof(DebuggerWindowViewModel.CanRestart))
		{
			if (e.PropertyName is nameof(DebuggerWindowViewModel.ViewState)
				or nameof(DebuggerWindowViewModel.IsPaused)
				or nameof(DebuggerWindowViewModel.IsRunning)
				or nameof(DebuggerWindowViewModel.IsExited)
				or nameof(DebuggerWindowViewModel.IsNotDebugging))
			{
				if (_temporaryBreakpoints.Count > 0 && _debuggerVm is { IsRunning: false })
					_ = CleanupTemporaryBreakpointsAsync();
			}
			UpdateCurrentStatement();
			RaiseDebuggerStateChanged();
		}
	}

	private void RaiseDebuggerStateChanged() =>
		DebuggerStateChanged?.Invoke(this, EventArgs.Empty);

	private void UpdateCurrentStatement()
	{
		DebugSourceLocation? location = null;
		if (_debuggerVm is { IsPaused: true, SelectedFrame: { } frame } &&
			!string.IsNullOrWhiteSpace(frame.SourcePath) && frame.Line > 0)
		{
			location = new DebugSourceLocation(
				DebugCodeMappingService.NormalizeComparablePath(frame.SourcePath!),
				frame.Line,
				frame.Column > 0 ? frame.Column : null);
		}
		bool changed = !Equals(_currentLocation, location);
		_currentLocation = location;
		if (changed)
			CurrentStatementChanged?.Invoke(this, EventArgs.Empty);
	}

	private async Task SyncStoreToViewModelAsync(DebuggerWindow window, DebuggerWindowViewModel vm, IReadOnlyList<DebugStoredBreakpoint> store)
	{
		_syncingStoreToVm = true;
		try
		{
			foreach (var functionBreakpoint in store.Where(b => b.IsFunctionBreakpoint && !b.IsTemporaryBreakpoint))
			{
				if (_disposed || !ReferenceEquals(_debuggerVm, vm) || !ReferenceEquals(_debuggerWindow, window))
					return;
				try
				{
					var spec = new DapFunctionBreakpointSpec(
						functionBreakpoint.FunctionName ?? "",
						functionBreakpoint.Enabled,
						functionBreakpoint.Spec.Condition,
						functionBreakpoint.Spec.HitCondition,
						functionBreakpoint.Spec.Labels);
					await vm.AddFunctionBreakpointAsync(spec).ConfigureAwait(true);
				}
				catch
				{
				}
			}
			foreach (var group in store.Where(b => !b.IsFunctionBreakpoint && !b.IsTemporaryBreakpoint)
				.GroupBy(b => DebugCodeMappingService.NormalizeComparablePath(b.FilePath), StringComparerForPaths()))
			{
				if (_disposed || !ReferenceEquals(_debuggerVm, vm) || !ReferenceEquals(_debuggerWindow, window))
					return;
				var specs = group
					.OrderBy(b => b.Line)
					.Select(b => b.Spec with { Line = b.Line })
					.ToList();
				if (specs.Count == 0)
					continue;
				try
				{
					await vm.SetBreakpointSpecsAsync(group.Key, specs).ConfigureAwait(true);
				}
				catch
				{
					// A failing sync must not lose the stored breakpoints; they stay pending in the store.
				}
			}
		}
		finally
		{
			_syncingStoreToVm = false;
		}
		if (!_disposed && ReferenceEquals(_debuggerVm, vm))
			RebuildStoreFromVm(notify: true);
	}

	private void RebuildStoreFromVm(bool notify)
	{
		var vm = _debuggerVm;
		if (vm is null)
			return;
		var list = new List<DebugStoredBreakpoint>(vm.Breakpoints.Count);
		foreach (var bp in vm.Breakpoints)
		{
			if (bp.IsFunctionBreakpoint)
			{
				list.Add(new DebugStoredBreakpoint(
					"",
					0,
					bp.ToSpec() with { Line = 0 },
					bp.Verified,
					bp.IsPending,
					bp.Message,
					bp.Id,
					FunctionName: bp.FunctionName,
					IsTemporary: bp.IsTemporary));
				continue;
			}
			string path = DebugCodeMappingService.NormalizeComparablePath(bp.FilePath);
			if (path.Length == 0)
				path = bp.FilePath;
			list.Add(new DebugStoredBreakpoint(
				path,
				bp.Line,
				bp.ToSpec() with { Line = bp.Line },
				bp.Verified,
				bp.IsPending,
				bp.Message,
				bp.Id,
				IsTemporary: bp.IsTemporary));
		}
		list.Sort(CompareBreakpoints);
		bool changed = !BreakpointListsEqual(_breakpoints, list);
		_breakpoints = list;
		if (notify && !_syncingTemporaryBreakpoint)
			SaveBreakpointsToSettings();
		if (notify && changed)
			BreakpointsChanged?.Invoke(this, EventArgs.Empty);
		else if (notify && !changed)
		{
			// Still notify: VM may have changed live status/message in a way that should refresh views.
			BreakpointsChanged?.Invoke(this, EventArgs.Empty);
		}
	}

	private void LoadBreakpointsFromSettings()
	{
		try
		{
			var saved = _main.SettingsService?.Current?.DebuggerBreakpoints;
			if (saved is null || saved.Count == 0)
				return;
			var list = new List<DebugStoredBreakpoint>();
			foreach (var entry in saved)
			{
				if (entry is null)
					continue;
				if (entry.IsFunctionBreakpoint)
				{
					var fspec = entry.ToFunctionSpec();
					if (string.IsNullOrWhiteSpace(fspec.Name))
						continue;
					var spec = new DapBreakpointSpec(0, fspec.Condition, fspec.HitCondition, null, fspec.Enabled, null, DapBreakpointConditionKind.IsTrue, true, fspec.Labels);
					list.Add(new DebugStoredBreakpoint("", 0, spec, Verified: false, Pending: true, Message: null, Id: 0, FunctionName: fspec.Name));
				}
				else
				{
					if (string.IsNullOrWhiteSpace(entry.FilePath))
						continue;
					string file = DebugCodeMappingService.NormalizeComparablePath(entry.FilePath);
					int line = Math.Max(1, entry.Line);
					var spec = entry.ToSpec() with { Line = line, IsTemporary = false };
					list.Add(new DebugStoredBreakpoint(file, line, spec, Verified: false, Pending: true, Message: null, Id: 0));
				}
			}
			list.Sort(CompareBreakpoints);
			_breakpoints = list;
		}
		catch
		{
		}
	}

	private void SaveBreakpointsToSettings()
	{
		if (_disposed)
			return;
		try
		{
			var settings = _main.SettingsService?.Current;
			if (settings is null)
				return;
			var list = new List<SavedDebugBreakpoint>();
			foreach (var bp in _breakpoints)
			{
				if (bp.IsTemporaryBreakpoint)
					continue;
				if (bp.IsFunctionBreakpoint)
					list.Add(SavedDebugBreakpoint.FromFunction(new DapFunctionBreakpointSpec(bp.FunctionName ?? "", bp.Enabled, bp.Spec.Condition, bp.Spec.HitCondition, bp.Spec.Labels)));
				else
					list.Add(SavedDebugBreakpoint.FromSpec(bp.FilePath, bp.Line, bp.Spec with { Line = bp.Line, IsTemporary = false }));
			}
			settings.DebuggerBreakpoints = list;
			_main.SaveSettings();
		}
		catch
		{
		}
	}

	private static int CompareBreakpoints(DebugStoredBreakpoint a, DebugStoredBreakpoint b)
	{
		int c = string.Compare(a.FilePath, b.FilePath, StringComparison.Ordinal);
		if (c != 0)
			return c;
		c = a.Line.CompareTo(b.Line);
		if (c != 0)
			return c;
		return string.Compare(a.FunctionName ?? "", b.FunctionName ?? "", StringComparison.Ordinal);
	}

	private static bool BreakpointListsEqual(IReadOnlyList<DebugStoredBreakpoint> a, IReadOnlyList<DebugStoredBreakpoint> b)
	{
		if (a.Count != b.Count)
			return false;
		for (int i = 0; i < a.Count; i++)
		{
			if (!Equals(a[i], b[i]))
				return false;
		}
		return true;
	}

	private static StringComparer StringComparerForPaths() =>
		OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

	// ---------------------------------------------------------------------
	// Mapping cache
	// ---------------------------------------------------------------------

	public DebugDocumentMap? TryGetCachedMap(CodeDocumentViewModel document)
	{
		if (document is null)
			return null;
		lock (_mapLock)
		{
			if (_mapCache.TryGetValue(document, out var cached) &&
				string.Equals(cached.Text, document.IsEditableIl ? document.EditableText : document.Text, StringComparison.Ordinal))
				return cached.Map;
			return null;
		}
	}

	public async Task<DebugDocumentMap> GetDocumentMapAsync(CodeDocumentViewModel document, bool force = false)
	{
		ArgumentNullException.ThrowIfNull(document);
		string text = document.IsEditableIl ? document.EditableText : document.Text;
		Task<DebugDocumentMap> task;
		bool created = false;
		lock (_mapLock)
		{
			if (!force)
			{
				if (_mapCache.TryGetValue(document, out var cached) &&
					string.Equals(cached.Text, text, StringComparison.Ordinal))
					return cached.Map;
				if (_pendingMaps.TryGetValue(document, out var pending))
				{
					task = pending;
				}
				else
				{
					var prefs = _main.Workspace.Decompiler.Preferences;
					task = Task.Run(() => _mappingService.Build(document, prefs));
					_pendingMaps[document] = task;
					created = true;
				}
			}
			else
			{
				var prefs = _main.Workspace.Decompiler.Preferences;
				task = Task.Run(() => _mappingService.Build(document, prefs));
				_pendingMaps[document] = task;
				created = true;
			}
		}
		if (!created)
			return await task.ConfigureAwait(true);

		DebugDocumentMap map;
		try
		{
			map = await task.ConfigureAwait(true);
		}
		finally
		{
			lock (_mapLock)
			{
				if (_pendingMaps.TryGetValue(document, out var current) && ReferenceEquals(current, task))
					_pendingMaps.Remove(document);
			}
		}
		lock (_mapLock)
		{
			_mapCache[document] = (text, map);
		}
		RaiseDocumentMapChanged(document);
		return map;
	}

	private void RaiseDocumentMapChanged(CodeDocumentViewModel document)
	{
		if (_disposed)
			return;
		void Raise() => DocumentMapChanged?.Invoke(this, document);
		if (Dispatcher.UIThread.CheckAccess())
			Raise();
		else
			Dispatcher.UIThread.Post(() =>
			{
				if (!_disposed)
					Raise();
			});
	}

	private void RaiseBreakpointsChanged()
	{
		if (_disposed)
			return;
		if (!_syncingTemporaryBreakpoint)
			SaveBreakpointsToSettings();
		BreakpointsChanged?.Invoke(this, EventArgs.Empty);
	}

	// ---------------------------------------------------------------------
	// Breakpoint queries
	// ---------------------------------------------------------------------

	public IReadOnlyList<DebugStoredBreakpoint> GetBreakpointsForSource(string filePath, int? line = null)
	{
		if (string.IsNullOrWhiteSpace(filePath))
			return Array.Empty<DebugStoredBreakpoint>();
		var hits = new List<DebugStoredBreakpoint>();
		foreach (var bp in _breakpoints)
		{
			if (bp.IsFunctionBreakpoint)
				continue;
			if (line is int wanted && bp.Line != wanted)
				continue;
			if (DebugCodeMappingService.PathsEqual(bp.FilePath, filePath))
				hits.Add(bp);
		}
		return hits;
	}

	public DebugStoredBreakpoint? FindBreakpointForSource(string filePath, int line) =>
		GetBreakpointsForSource(filePath, line).FirstOrDefault();

	public DebugStoredBreakpoint? FindBreakpointForDocumentLine(CodeDocumentViewModel document, DebugDocumentMap map, int displayLine, int? column = null)
	{
		var entry = map.FindByDocumentLine(displayLine, column);
		if (entry is null)
			return null;
		return FindBreakpointForSource(entry.SourcePath, entry.SourceLine);
	}

	public bool HasBreakpointForDocumentLine(CodeDocumentViewModel document, DebugDocumentMap? map, int displayLine, int? column = null)
	{
		if (map is null)
			return false;
		return FindBreakpointForDocumentLine(document, map, displayLine, column) is not null;
	}

	// ---------------------------------------------------------------------
	// Breakpoint mutations
	// ---------------------------------------------------------------------

	public async Task<bool> AddBreakpointAtSourceAsync(string filePath, int line, DapBreakpointSpec? options = null)
	{
		if (_disposed || string.IsNullOrWhiteSpace(filePath) || line <= 0)
			return false;
		string fullPath = DebugCodeMappingService.NormalizeComparablePath(filePath);
		var spec = (options ?? new DapBreakpointSpec(line)) with { Line = line };
		var vm = _debuggerVm;
		if (vm is not null)
		{
			bool ok = await vm.AddBreakpointAsync(fullPath, line, spec).ConfigureAwait(true);
			if (!_disposed && ReferenceEquals(_debuggerVm, vm))
				RebuildStoreFromVm(notify: true);
			if (ok)
				ForgetRecentlyRemoved(fullPath, line);
			return ok;
		}
		var next = _breakpoints.Where(b => !(b.Line == line && DebugCodeMappingService.PathsEqual(b.FilePath, fullPath))).ToList();
		next.Add(new DebugStoredBreakpoint(fullPath, line, spec, Verified: false, Pending: true, Message: null, Id: 0));
		next.Sort(CompareBreakpoints);
		_breakpoints = next;
		ForgetRecentlyRemoved(fullPath, line);
		RaiseBreakpointsChanged();
		return true;
	}

	public async Task<bool> UpdateBreakpointAtSourceAsync(string filePath, int line, DapBreakpointSpec spec)
	{
		if (_disposed || string.IsNullOrWhiteSpace(filePath) || line <= 0)
			return false;
		string fullPath = DebugCodeMappingService.NormalizeComparablePath(filePath);
		var updated = spec with { Line = line };
		var vm = _debuggerVm;
		if (vm is not null)
		{
			var existing = vm.FindBreakpoint(fullPath, line);
			bool ok = existing is not null
				? await vm.UpdateBreakpointOptionsAsync(existing, updated).ConfigureAwait(true)
				: await vm.AddBreakpointAsync(fullPath, line, updated).ConfigureAwait(true);
			if (!_disposed && ReferenceEquals(_debuggerVm, vm))
				RebuildStoreFromVm(notify: true);
			if (ok)
				ForgetRecentlyRemoved(fullPath, line);
			return ok;
		}
		var next = _breakpoints.ToList();
		int index = next.FindIndex(b => b.Line == line && DebugCodeMappingService.PathsEqual(b.FilePath, fullPath));
		if (index >= 0)
		{
			var old = next[index];
			next[index] = old with { Spec = updated, Line = line };
		}
		else
		{
			next.Add(new DebugStoredBreakpoint(fullPath, line, updated, Verified: false, Pending: true, Message: null, Id: 0));
		}
		next.Sort(CompareBreakpoints);
		_breakpoints = next;
		ForgetRecentlyRemoved(fullPath, line);
		RaiseBreakpointsChanged();
		return true;
	}

	public async Task<bool> RemoveBreakpointAtSourceAsync(string filePath, int line)
	{
		if (_disposed || string.IsNullOrWhiteSpace(filePath) || line <= 0)
			return false;
		string fullPath = DebugCodeMappingService.NormalizeComparablePath(filePath);
		var vm = _debuggerVm;
		if (vm is not null)
		{
			var existing = vm.FindBreakpoint(fullPath, line);
			if (existing is null)
			{
				RebuildStoreFromVm(notify: true);
				return false;
			}
			var snapshot = FindBreakpointForSource(fullPath, line);
			bool ok = await vm.RemoveBreakpointAsync(existing).ConfigureAwait(true);
			if (!_disposed && ReferenceEquals(_debuggerVm, vm))
				RebuildStoreFromVm(notify: true);
			if (ok && snapshot is not null)
				RememberRecentlyRemoved(snapshot);
			return ok;
		}
		var removed = FindBreakpointForSource(fullPath, line);
		var next = _breakpoints
			.Where(b => !(b.Line == line && DebugCodeMappingService.PathsEqual(b.FilePath, fullPath)))
			.ToList();
		if (next.Count == _breakpoints.Count)
			return false;
		_breakpoints = next;
		if (removed is not null)
			RememberRecentlyRemoved(removed);
		RaiseBreakpointsChanged();
		return true;
	}

	private void RememberRecentlyRemoved(DebugStoredBreakpoint breakpoint)
	{
		string key = DebugCodeMappingService.NormalizeComparablePath(breakpoint.FilePath) + "|" + breakpoint.Line.ToString(System.Globalization.CultureInfo.InvariantCulture);
		_recentlyRemoved[key] = (breakpoint, DateTime.UtcNow);
		if (_recentlyRemoved.Count > 64)
		{
			var cutoff = DateTime.UtcNow.AddSeconds(-5);
			foreach (var stale in _recentlyRemoved.Where(pair => pair.Value.RemovedUtc < cutoff).Select(pair => pair.Key).ToList())
				_recentlyRemoved.Remove(stale);
		}
	}

	private void ForgetRecentlyRemoved(string filePath, int line)
	{
		string key = DebugCodeMappingService.NormalizeComparablePath(filePath) + "|" + line.ToString(System.Globalization.CultureInfo.InvariantCulture);
		_recentlyRemoved.Remove(key);
	}

	/// <summary>
	/// Returns a just-removed breakpoint at a source location (used when a double-click on a glyph
	/// first triggered a single-click delete and then opens the settings dialog instead).
	/// </summary>
	public DebugStoredBreakpoint? TryConsumeRecentlyRemovedBreakpoint(string filePath, int line, TimeSpan maxAge)
	{
		string key = DebugCodeMappingService.NormalizeComparablePath(filePath) + "|" + line.ToString(System.Globalization.CultureInfo.InvariantCulture);
		if (!_recentlyRemoved.TryGetValue(key, out var entry))
			return null;
		_recentlyRemoved.Remove(key);
		if (DateTime.UtcNow - entry.RemovedUtc > maxAge)
			return null;
		return entry.Breakpoint;
	}

	public async Task<bool> ToggleBreakpointAtSourceAsync(string filePath, int line)
	{
		var existing = FindBreakpointForSource(filePath, line);
		if (existing is not null)
			return await RemoveBreakpointAtSourceAsync(existing.FilePath, existing.Line).ConfigureAwait(true);
		return await AddBreakpointAtSourceAsync(filePath, line, new DapBreakpointSpec(line)).ConfigureAwait(true);
	}

	public async Task<bool> SetBreakpointEnabledAtSourceAsync(string filePath, int line, bool? enabled = null)
	{
		var existing = FindBreakpointForSource(filePath, line);
		if (existing is null)
			return false;
		bool newValue = enabled ?? !existing.Enabled;
		return await UpdateBreakpointAtSourceAsync(existing.FilePath, existing.Line,
			existing.Spec with { Line = existing.Line, Enabled = newValue }).ConfigureAwait(true);
	}

	/// <summary>Removes every breakpoint (baseline Delete All Breakpoints, Ctrl+Shift+F9).</summary>
	public async Task<bool> ClearAllBreakpointsAsync()
	{
		if (_disposed)
			return false;
		var vm = _debuggerVm;
		if (vm is not null)
		{
			bool ok = await vm.ClearBreakpointsAsync().ConfigureAwait(true);
			if (!_disposed && ReferenceEquals(_debuggerVm, vm))
				RebuildStoreFromVm(notify: true);
			return ok;
		}
		if (_breakpoints.Count == 0)
			return true;
		_breakpoints = new List<DebugStoredBreakpoint>();
		_recentlyRemoved.Clear();
		RaiseBreakpointsChanged();
		return true;
	}

	/// <summary>Enables or disables every breakpoint (baseline Enable/Disable All Breakpoints).</summary>
	public async Task<int> SetAllBreakpointsEnabledAsync(bool enabled)
	{
		if (_disposed)
			return 0;
		var changedFiles = _breakpoints
			.Where(b => !b.IsFunctionBreakpoint)
			.GroupBy(b => b.FilePath, StringComparerForPaths())
			.Select(group =>
			{
				var specs = group
					.OrderBy(b => b.Line)
					.Select(b => b.Spec with { Line = b.Line, Enabled = enabled })
					.ToList();
				return (File: group.Key, Specs: specs);
			})
			.ToList();
		var functionSpecs = _breakpoints
			.Where(b => b.IsFunctionBreakpoint)
			.Select(b => new DapFunctionBreakpointSpec(b.FunctionName ?? "", enabled, b.Spec.Condition, b.Spec.HitCondition, b.Spec.Labels))
			.ToList();
		if (changedFiles.Count == 0 && functionSpecs.Count == 0)
			return 0;
		var vm = _debuggerVm;
		if (vm is not null)
		{
			foreach (var (file, specs) in changedFiles)
			{
				if (_disposed || !ReferenceEquals(_debuggerVm, vm))
					break;
				try
				{
					await vm.SetBreakpointSpecsAsync(file, specs).ConfigureAwait(true);
				}
				catch
				{
					// Keep the remaining files going.
				}
			}
			foreach (var spec in functionSpecs)
			{
				if (_disposed || !ReferenceEquals(_debuggerVm, vm))
					break;
				try { await vm.AddFunctionBreakpointAsync(spec).ConfigureAwait(true); } catch { }
			}
			if (!_disposed && ReferenceEquals(_debuggerVm, vm))
				RebuildStoreFromVm(notify: true);
			return _breakpoints.Count;
		}
		int count = _breakpoints.Count;
		_breakpoints = _breakpoints
			.Select(b => b with { Spec = b.Spec with { Line = b.Line, Enabled = enabled } })
			.OrderBy(b => b, Comparer<DebugStoredBreakpoint>.Create(CompareBreakpoints))
			.ToList();
		RaiseBreakpointsChanged();
		return count;
	}

	// ---- Document-line wrappers (mapping-backed) ----

	public async Task<DebugMappingEntry?> FindMappedEntryAsync(CodeDocumentViewModel document, int displayLine, int? column = null, bool forceMap = false)
	{
		var map = await GetDocumentMapAsync(document, forceMap).ConfigureAwait(true);
		return map.FindByDocumentLine(displayLine, column);
	}

	public async Task<bool> ToggleBreakpointAtDocumentLineAsync(CodeDocumentViewModel document, int displayLine, int? column = null)
	{
		var map = await GetDocumentMapAsync(document).ConfigureAwait(true);
		var entry = map.FindByDocumentLine(displayLine, column);
		if (entry is null)
		{
			ReportUnmapped(document, displayLine, map);
			return false;
		}
		return await ToggleBreakpointAtSourceAsync(entry.SourcePath, entry.SourceLine).ConfigureAwait(true);
	}

	public async Task<bool> SetBreakpointEnabledAtDocumentLineAsync(CodeDocumentViewModel document, int displayLine, bool? enabled = null, int? column = null)
	{
		var map = await GetDocumentMapAsync(document).ConfigureAwait(true);
		var entry = map.FindByDocumentLine(displayLine, column);
		if (entry is null)
		{
			ReportUnmapped(document, displayLine, map);
			return false;
		}
		var existing = FindBreakpointForSource(entry.SourcePath, entry.SourceLine);
		if (existing is null)
		{
			_main.StatusMessage = Localization.T("No breakpoint at this line to enable or disable.");
			return false;
		}
		return await SetBreakpointEnabledAtSourceAsync(existing.FilePath, existing.Line, enabled).ConfigureAwait(true);
	}

	public async Task<bool> RemoveBreakpointAtDocumentLineAsync(CodeDocumentViewModel document, int displayLine, int? column = null)
	{
		var map = await GetDocumentMapAsync(document).ConfigureAwait(true);
		var entry = map.FindByDocumentLine(displayLine, column);
		if (entry is null)
			return false;
		return await RemoveBreakpointAtSourceAsync(entry.SourcePath, entry.SourceLine).ConfigureAwait(true);
	}

	public async Task<bool> AddBreakpointAtDocumentLineAsync(CodeDocumentViewModel document, int displayLine, DapBreakpointSpec? options, int? column = null)
	{
		var map = await GetDocumentMapAsync(document).ConfigureAwait(true);
		var entry = map.FindByDocumentLine(displayLine, column);
		if (entry is null)
		{
			ReportUnmapped(document, displayLine, map);
			return false;
		}
		return await AddBreakpointAtSourceAsync(entry.SourcePath, entry.SourceLine, options).ConfigureAwait(true);
	}

	private void ReportUnmapped(CodeDocumentViewModel document, int displayLine, DebugDocumentMap map)
	{
		string reason = string.IsNullOrWhiteSpace(map.Status) ? Localization.T("no PDB source mapping") : map.Status;
		_main.StatusMessage = string.Format(Localization.T("Cannot set a breakpoint at {0}:{1} — {2}"), document.Title, displayLine, reason);
	}

	// ---------------------------------------------------------------------
	// Batch / class breakpoints
	// ---------------------------------------------------------------------

	/// <summary>Adds several source breakpoints in one batch, preserving existing breakpoint options.</summary>
	public async Task<int> AddBreakpointsAsync(IEnumerable<(string FilePath, int Line, DapBreakpointSpec Spec)> requests)
	{
		if (_disposed || requests is null)
			return 0;
		var groups = new Dictionary<string, List<(int Line, DapBreakpointSpec Spec)>>(StringComparerForPaths());
		foreach (var req in requests)
		{
			if (string.IsNullOrWhiteSpace(req.FilePath) || req.Line <= 0)
				continue;
			string file = DebugCodeMappingService.NormalizeComparablePath(req.FilePath);
			if (!groups.TryGetValue(file, out var list))
				groups[file] = list = new List<(int Line, DapBreakpointSpec Spec)>();
			list.Add((req.Line, (req.Spec ?? new DapBreakpointSpec(req.Line)) with { Line = req.Line }));
		}
		if (groups.Count == 0)
			return 0;

		// Merge with existing breakpoints per file; skip lines that already have a real breakpoint.
		var changedFiles = new List<(string File, List<DapBreakpointSpec> Specs)>();
		int totalAdded = 0;
		foreach (var pair in groups)
		{
			var existing = _breakpoints
				.Where(b => DebugCodeMappingService.PathsEqual(b.FilePath, pair.Key))
				.OrderBy(b => b.Line)
				.ToList();
			var merged = existing.Select(b => b.Spec with { Line = b.Line }).ToList();
			var lines = new HashSet<int>(merged.Select(s => s.Line));
			var seenNew = new HashSet<int>();
			int addedHere = 0;
			foreach (var (line, spec) in pair.Value.OrderBy(item => item.Line))
			{
				if (!seenNew.Add(line))
					continue;
				if (lines.Contains(line))
					continue;
				lines.Add(line);
				merged.Add(spec with { Line = line });
				addedHere++;
			}
			if (addedHere == 0)
				continue;
			merged.Sort((a, b) => a.Line.CompareTo(b.Line));
			changedFiles.Add((pair.Key, merged));
			totalAdded += addedHere;
		}
		if (changedFiles.Count == 0)
			return 0;

		var vm = _debuggerVm;
		if (vm is not null)
		{
			foreach (var (file, specs) in changedFiles)
			{
				if (_disposed || !ReferenceEquals(_debuggerVm, vm))
					break;
				try
				{
					await vm.SetBreakpointSpecsAsync(file, specs).ConfigureAwait(true);
				}
				catch
				{
					// Keep remaining files going; the store remains canonical on failures.
				}
			}
			if (!_disposed && ReferenceEquals(_debuggerVm, vm))
				RebuildStoreFromVm(notify: true);
			return totalAdded;
		}

		var next = _breakpoints.ToList();
		foreach (var (file, specs) in changedFiles)
		{
			next.RemoveAll(b => DebugCodeMappingService.PathsEqual(b.FilePath, file));
			foreach (var spec in specs)
				next.Add(new DebugStoredBreakpoint(file, spec.Line, spec, Verified: false, Pending: true, Message: null, Id: 0));
		}
		next.Sort(CompareBreakpoints);
		_breakpoints = next;
		RaiseBreakpointsChanged();
		return totalAdded;
	}

	/// <summary>
	/// Resolves the TypeDef shown by (or containing) <paramref name="document"/>.
	/// </summary>
	public TypeDef? ResolveDocumentType(CodeDocumentViewModel? document)
	{
		if (document is null)
			return null;
		try
		{
			if (document.EntityToken != 0)
			{
				object? resolved = document.Assembly.Module.ResolveToken(document.EntityToken);
				if (resolved is TypeDef directType)
					return directType;
				if (resolved is MethodDef method)
					return method.DeclaringType;
				if (resolved is PropertyDef property)
					return property.DeclaringType;
				if (resolved is EventDef evt)
					return evt.DeclaringType;
				if (resolved is FieldDef field)
					return field.DeclaringType;
			}
			for (var node = document.Node; node is not null; node = node.Parent)
			{
				if (node.Kind == AssemblyNodeKind.Type && node.Token != 0)
				{
					if (document.Assembly.Module.ResolveToken(node.Token) is TypeDef nodeType)
						return nodeType;
				}
				if (node.MetadataObject is TypeDef metadataType)
					return metadataType;
			}
		}
		catch
		{
			// Unresolvable tokens simply have no containing type.
		}
		return null;
	}

	/// <summary>
	/// Adds method-entry source breakpoints for every source-mapped method of the document's type.
	/// netcoredbg's setFunctionBreakpoints is not exposed by the DAP service, so baseline class
	/// breakpoints are adapted to real method-entry source breakpoints resolved from the PDB.
	/// </summary>
	public async Task<int> AddClassBreakpointsAsync(CodeDocumentViewModel document, DapBreakpointSpec? template = null, TypeDef? explicitType = null)
	{
		if (_disposed)
			return 0;
		var type = explicitType ?? ResolveDocumentType(document);
		if (type is null)
		{
			_main.StatusMessage = Localization.T("No type is available at the current position for a class breakpoint.");
			return 0;
		}
		var entries = GetClassMethodEntryLocations(document, type);
		if (entries.Count == 0)
		{
			// PDB-less assembly: fall back to real DAP function breakpoints at method entry
			// (netcoredbg setFunctionBreakpoints, Type::Method) and mark the fallback honestly.
			int addedFunctions = await AddFunctionBreakpointsForTypeAsync(type, template).ConfigureAwait(true);
			if (addedFunctions > 0)
			{
				string kind = Localization.T(template?.IsTracepoint == true ? "tracepoint(s)" : "breakpoint(s)");
				_main.StatusMessage = string.Format(Localization.T("No PDB source mapping for {0}; added {1} method-entry function {2} via DAP setFunctionBreakpoints (Type::Method)."), type.Name, addedFunctions, kind);
				return addedFunctions;
			}
			_main.StatusMessage = string.Format(Localization.T("No source-mapped methods or function breakpoints found for {0} (missing PDB or methods have no sequence points)."), type.Name);
			return 0;
		}
		var baseSpec = template ?? new DapBreakpointSpec(1);
		var requests = new List<(string FilePath, int Line, DapBreakpointSpec Spec)>();
		foreach (var entry in entries)
			requests.Add((entry.SourcePath, entry.SourceLine, baseSpec with { Line = entry.SourceLine }));
		int added = await AddBreakpointsAsync(requests).ConfigureAwait(true);
		if (added > 0)
		{
			string kind = Localization.T(template?.IsTracepoint == true ? "class tracepoint(s)" : "class breakpoint(s)");
			int missingSource = entries.Count(e => !System.IO.File.Exists(e.SourcePath));
			string note = missingSource > 0
				? " " + string.Format(Localization.T("({0} PDB source path(s) are absent on disk; sent as PDB-path breakpoints and netcoredbg may still bind via PDB)"), missingSource)
				: "";
			_main.StatusMessage = string.Format(Localization.T("Added {0} {1} for {2}.{3}"), added, kind, type.Name, note);
		}
		else
		{
			_main.StatusMessage = string.Format(Localization.T("Class breakpoints for {0} already exist."), type.Name);
		}
		return added;
	}

	/// <summary>Adds DAP function breakpoints (&lt;Type&gt;::Method) for every concrete method of a type.</summary>
	public async Task<int> AddFunctionBreakpointsForTypeAsync(TypeDef type, DapBreakpointSpec? template = null)
	{
		if (_disposed || type is null)
			return 0;
		string typeName = GetReflectionTypeName(type);
		var specs = new List<DapFunctionBreakpointSpec>();
		var settings = _main.SettingsService?.Current;
		bool hideCompilerGenerated = settings?.DebuggerHideCompilerGeneratedMembers == true;
		bool respectHideAttributes = settings?.DebuggerRespectHideMemberAttributes == true;
		foreach (var method in type.Methods)
		{
			if (method.IsAbstract || method.Body is null)
				continue;
			string methodSimpleName = method.Name?.String ?? "";
			if (hideCompilerGenerated &&
				(methodSimpleName.Contains('<', StringComparison.Ordinal) || methodSimpleName.Contains('>', StringComparison.Ordinal) ||
				 method.CustomAttributes.Any(a => string.Equals(a.TypeFullName, "System.Runtime.CompilerServices.CompilerGeneratedAttribute", StringComparison.Ordinal))))
				continue;
			if (respectHideAttributes && method.CustomAttributes.Any(a =>
				a.TypeFullName is "System.Diagnostics.DebuggerHiddenAttribute" or "System.Diagnostics.DebuggerNonUserCodeAttribute" or "System.Diagnostics.DebuggerStepThroughAttribute"))
				continue;
			string name = $"{typeName}::{method.Name}";
			specs.Add(new DapFunctionBreakpointSpec(
				name,
				template?.Enabled ?? true,
				template?.Condition,
				template?.HitCondition,
				template?.Labels));
		}
		if (specs.Count == 0)
			return 0;
		int added = 0;
		var vm = _debuggerVm;
		if (vm is not null)
		{
			foreach (var spec in specs)
			{
				if (_disposed || !ReferenceEquals(_debuggerVm, vm))
					break;
				if (await vm.AddFunctionBreakpointAsync(spec).ConfigureAwait(true))
					added++;
			}
			if (!_disposed && ReferenceEquals(_debuggerVm, vm))
				RebuildStoreFromVm(notify: true);
			return added;
		}
		var next = _breakpoints.ToList();
		foreach (var spec in specs)
		{
			if (next.Any(b => b.IsFunctionBreakpoint && string.Equals(b.FunctionName, spec.Name, StringComparison.Ordinal)))
				continue;
			var storedSpec = new DapBreakpointSpec(0, spec.Condition, spec.HitCondition, null, spec.Enabled, null, DapBreakpointConditionKind.IsTrue, true, spec.Labels);
			next.Add(new DebugStoredBreakpoint("", 0, storedSpec, Verified: false, Pending: true, Message: null, Id: 0, FunctionName: spec.Name));
			added++;
		}
		if (added > 0)
		{
			next.Sort(CompareBreakpoints);
			_breakpoints = next;
			RaiseBreakpointsChanged();
		}
		return added;
	}

	public static bool IsExceptionType(TypeDef? type)
	{
		for (var current = type; current is not null; current = current.BaseType?.ResolveTypeDef())
		{
			if (current.DeclaringType is null &&
				string.Equals(current.Namespace?.String, "System", StringComparison.Ordinal) &&
				string.Equals(current.Name?.String, "Exception", StringComparison.Ordinal))
				return true;
		}
		return false;
	}

	public static string GetReflectionTypeName(TypeDef type)
	{
		var parts = new Stack<string>();
		for (var current = type; current is not null; current = current.DeclaringType)
			parts.Push(current.Name?.String ?? "");
		string nested = string.Join("+", parts);
		string ns = type.Namespace?.String ?? "";
		return ns.Length == 0 ? nested : ns + "." + nested;
	}

	/// <summary>Returns the source-mapped method entry locations of <paramref name="type"/>.</summary>
	public IReadOnlyList<DebugMethodEntryLocation> GetClassMethodEntryLocations(CodeDocumentViewModel document, TypeDef type)
	{
		var tokens = new List<int>();
		foreach (var method in type.Methods)
		{
			if (method.IsAbstract || method.Body is null)
				continue;
			tokens.Add((int)method.MDToken.Raw);
		}
		if (tokens.Count == 0)
			return Array.Empty<DebugMethodEntryLocation>();
		return _mappingService.GetMethodEntryLocations(document.Assembly, tokens);
	}

	// ---------------------------------------------------------------------
	// Debugger command helpers
	// ---------------------------------------------------------------------

	/// <summary>
	/// Enables the exception type at the document (when it derives from System.Exception) and opens
	/// the Exception Settings dialog for it.
	/// </summary>
	public bool ShowExceptionSettings(CodeDocumentViewModel? document)
	{
		var window = EnsureDebuggerWindow();
		if (window is null)
			return false;
		var type = document is not null ? ResolveDocumentType(document) : null;
		if (type is not null && IsExceptionType(type))
		{
			string name = GetReflectionTypeName(type);
			var settings = window.ViewModel.ExceptionSettings;
			settings.FilterText = "";
			settings.ShowOnlyEnabled = false;
			settings.SelectedCategory = ExceptionSettingsViewModel.AllCategories;
			var item = settings.Items.FirstOrDefault(i =>
				string.Equals(i.Name, name, StringComparison.Ordinal) ||
				string.Equals(i.DapCondition, name, StringComparison.Ordinal)) ??
				settings.Items.FirstOrDefault(i =>
				string.Equals(i.Name, type.FullName, StringComparison.Ordinal) ||
				string.Equals(i.DapCondition, type.FullName, StringComparison.Ordinal));
			if (item is not null)
			{
				item.BreakWhenThrown = true;
				settings.SelectedItem = item;
			}
			else
			{
				settings.AddException(name);
			}
			_main.StatusMessage = string.Format(Localization.T("Break when {0} is thrown."), name);
		}
		_ = window.ShowExceptionSettingsDialogAsync();
		return true;
	}

	public async Task<bool> ShowNextStatementAsync()
	{
		if (_disposed)
			return false;
		if (_debuggerVm is not { IsPaused: true })
		{
			_main.StatusMessage = Localization.T("The debugger is not paused.");
			return false;
		}
		if (_currentLocation is not { } location)
		{
			_main.StatusMessage = Localization.T("The current stack frame has no source location.");
			return false;
		}
		// Prefer an already-open document that maps this source location.
		foreach (var doc in _main.Documents.ToList())
		{
			if (doc.IsEditableIl || doc.Kind is not (CodeDocumentKind.CSharp or CodeDocumentKind.IL))
				continue;
			var map = await GetDocumentMapAsync(doc).ConfigureAwait(true);
			int? displayLine = map.FindDisplayLineForSource(location.SourcePath, location.Line);
			if (displayLine is null)
				continue;
			_main.ActivateDocument(doc);
			NavigationRequested?.Invoke(this, new DebugNavigationRequest(doc, displayLine.Value));
			return true;
		}
		// Fall back to opening the decompiled module for the frame's module and locating the line.
		string? moduleName = _debuggerVm.SelectedFrame?.ModuleName;
		if (!string.IsNullOrWhiteSpace(moduleName))
		{
			var assembly = _main.Workspace.Assemblies.FirstOrDefault(a =>
				string.Equals(a.ModuleName, moduleName, StringComparison.OrdinalIgnoreCase) ||
				string.Equals(a.FileName, moduleName, StringComparison.OrdinalIgnoreCase));
			if (assembly is not null)
			{
				var moduleDoc = await _main.OpenModuleAsync(assembly, DecompilerLanguage.CSharp).ConfigureAwait(true);
				var map = await GetDocumentMapAsync(moduleDoc).ConfigureAwait(true);
				int? displayLine = map.FindDisplayLineForSource(location.SourcePath, location.Line);
				if (displayLine is not null)
				{
					_main.ActivateDocument(moduleDoc);
					NavigationRequested?.Invoke(this, new DebugNavigationRequest(moduleDoc, displayLine.Value));
					return true;
				}
			}
		}
		_main.StatusMessage = string.Format(Localization.T("No open document maps {0}:{1}."), Path.GetFileName(location.SourcePath), location.Line);
		return false;
	}

	public bool CanGoToDisassembly(CodeDocumentViewModel? document) =>
		document is { IsEditableIl: false, Kind: CodeDocumentKind.CSharp or CodeDocumentKind.IL };

	/// <summary>
	/// Opens the IL view for the current document entity and selects the line corresponding to the
	/// current stopped location (or the source location of the caret line when paused code is not
	/// available).
	/// </summary>
	public async Task<bool> GoToDisassemblyAsync(CodeDocumentViewModel? document, int? displayLine = null, int? column = null)
	{
		if (_disposed || document is null || document.IsEditableIl)
			return false;
		// While paused with a stopped frame, Go To Disassembly uses the real debugger
		// disassembly contract: DAP disassemble when supported, otherwise ClrMD process memory
		// + Iced.Intel, and finally managed IL explicitly labelled "IL (managed)" when no
		// native instruction pointer is available.
		if (_debuggerVm is { IsPaused: true, SelectedFrame: not null } vm)
		{
			vm.ShowDisassemblyPane = true;
			bool shown = await vm.ShowDisassemblyForCurrentFrameAsync().ConfigureAwait(true);
			if (shown)
			{
				_debuggerWindow?.FocusDebuggerPane("Disassembly");
				_main.StatusMessage = Localization.T(vm.DisassemblyIsManagedIL
					? "Opened managed IL disassembly (labelled IL (managed)) for the current frame."
					: "Opened native disassembly for the current frame.");
				return true;
			}
			// Fall through to the managed IL editor view when the debugger pane could not
			// produce disassembly for this frame (for example the module is not loaded).
		}
		if (document.Kind == CodeDocumentKind.IL && document.EntityToken != 0)
		{
			// Already viewing IL for this entity: jump to the mapped line if one is known.
			int? target = null;
			if (_currentLocation is { } loc)
			{
				var ilMap = await GetDocumentMapAsync(document).ConfigureAwait(true);
				target = ilMap.FindDisplayLineForSource(loc.SourcePath, loc.Line);
			}
			if (target is not null)
			{
				NavigationRequested?.Invoke(this, new DebugNavigationRequest(document, target.Value));
				return true;
			}
			return true;
		}

		// Resolve the source location at the requested/caret line before switching language, so the
		// IL document can be positioned at the matching source line.
		DebugMappingEntry? entry = null;
		if (displayLine is int line && line > 0)
		{
			var currentMap = await GetDocumentMapAsync(document).ConfigureAwait(true);
			entry = currentMap.FindByDocumentLine(line, column);
		}
		if (entry is null && _currentLocation is not null)
		{
			var currentMap = await GetDocumentMapAsync(document).ConfigureAwait(true);
			entry = currentMap.FindBySourceNearest(_currentLocation.SourcePath, _currentLocation.Line, displayLine);
		}

		CodeDocumentViewModel? ilDoc = null;
		var disassemblerSettings = DnSpy.Core.DisassemblerSettingsStore.Current;
		// Baseline disassembly viewer content settings: ShowCode selects decompiled code and
		// ShowILCode selects IL comments; NewTab controls whether a fresh document tab is used.
		var targetLanguage = disassemblerSettings.ShowCode && !disassemblerSettings.ShowILCode
			? DecompilerLanguage.CSharp
			: DecompilerLanguage.IL;
		if (document.EntityToken != 0)
		{
			var node = _main.Workspace.FindNodeByToken(document.Assembly, document.EntityToken) ??
				AssemblyTreeLookup.FindNodeByToken(document.Assembly, document.EntityToken);
			if (node is not null)
				ilDoc = await _main.OpenEntityAsync(document.Assembly, node, targetLanguage, forceNewTab: disassemblerSettings.OpenNewTab).ConfigureAwait(true);
		}
		else
		{
			ilDoc = await _main.OpenModuleAsync(document.Assembly, targetLanguage).ConfigureAwait(true);
		}
		if (ilDoc is null)
		{
			_main.StatusMessage = Localization.T("Could not open disassembly (IL) for the current document.");
			return false;
		}
		_main.ActivateDocument(ilDoc);
		int? ilLine = null;
		if (entry is not null)
		{
			var ilMap = await GetDocumentMapAsync(ilDoc).ConfigureAwait(true);
			ilLine = ilMap.FindDisplayLineForSource(entry.SourcePath, entry.SourceLine);
		}
		if (ilLine is null && _currentLocation is { } current)
		{
			var ilMap = await GetDocumentMapAsync(ilDoc).ConfigureAwait(true);
			ilLine = ilMap.FindDisplayLineForSource(current.SourcePath, current.Line);
		}
		if (ilLine is not null)
			NavigationRequested?.Invoke(this, new DebugNavigationRequest(ilDoc, ilLine.Value));
		return true;
	}

	/// <summary>True when the active debugger has a stopped frame with a source location for Set Next Statement.</summary>
	public bool CanSetNextStatement => _debuggerVm?.CanSetNextStatement == true;

	/// <summary>
	/// Sends a real DAP <c>gotoTargets</c> + <c>goto</c> Set Next Statement request through the
	/// active debugger window; returns an honest unsupported result when the adapter lacks it.
	/// </summary>
	public async Task<DebugSetNextStatementResult> SetNextStatementAsync(int line, int? column = null, string? filePath = null)
	{
		if (_disposed || _debuggerVm is null)
			return new DebugSetNextStatementResult(false, null, Localization.T("No active debugger window."));
		string path = filePath ?? _currentLocation?.SourcePath ?? _debuggerVm.SelectedFrame?.SourcePath ?? "";
		if (string.IsNullOrWhiteSpace(path) || line <= 0)
			return new DebugSetNextStatementResult(false, null, Localization.T("A stopped source location is required for Set Next Statement."));
		return await _debuggerVm.SetNextStatementAsync(path, line, column ?? _currentLocation?.Column).ConfigureAwait(true);
	}

	/// <summary>True when the active debugger can report supported engine operations.</summary>
	public bool SupportsEditAndContinue => _debuggerVm?.SupportsEditAndContinue == true;
	public bool SupportsUnwindToFrame => _debuggerVm?.SupportsUnwindToFrame == true;
	public string EditAndContinueSupportText => _debuggerVm?.EditAndContinueSupportText ?? Localization.T("No active debugger window.");
	public string UnwindToFrameSupportText => _debuggerVm?.UnwindToFrameSupportText ?? Localization.T("No active debugger window.");
	public string SetNextStatementSupportText => _debuggerVm?.SetNextStatementSupportText ?? Localization.T("No active debugger window.");

	// ---------------------------------------------------------------------
	// Run To Cursor and navigation
	// ---------------------------------------------------------------------

	private sealed record TemporaryBreakpoint(
		string FilePath,
		int Line,
		bool HadPrevious,
		DapBreakpointSpec? PreviousSpec);

	/// <summary>
	/// Run To Cursor: sets a temporary breakpoint at the cursor's mapped source line, continues,
	/// and removes the temporary breakpoint (restoring any prior breakpoint spec) when execution
	/// stops or exits.
	/// </summary>
	public async Task<bool> RunToCursorAsync(CodeDocumentViewModel document, int displayLine, int? column = null)
	{
		if (_disposed || document is null)
			return false;
		var vm = _debuggerVm;
		if (vm is null || !vm.IsPaused)
		{
			_main.StatusMessage = Localization.T("Run To Cursor requires the debugger to be paused.");
			return false;
		}
		var map = await GetDocumentMapAsync(document).ConfigureAwait(true);
		var entry = map.FindByDocumentLine(displayLine, column);
		if (entry is null)
		{
			ReportUnmapped(document, displayLine, map);
			return false;
		}
		string fullPath = DebugCodeMappingService.NormalizeComparablePath(entry.SourcePath);
		int line = entry.SourceLine;
		var existing = FindBreakpointForSource(fullPath, line);
		var key = fullPath + "|" + line.ToString(System.Globalization.CultureInfo.InvariantCulture);
		if (!_temporaryBreakpoints.ContainsKey(key))
		{
			var previousSpec = existing is null ? null : existing.Spec with { Line = line };
			_temporaryBreakpoints[key] = new TemporaryBreakpoint(fullPath, line, existing is not null, previousSpec);
		}
		var tempSpec = (existing?.Spec ?? new DapBreakpointSpec(line)) with { Line = line, Enabled = true, IsTemporary = true };
		bool added = await UpdateBreakpointAtSourceAsync(fullPath, line, tempSpec).ConfigureAwait(true);
		if (!added)
		{
			_temporaryBreakpoints.Remove(key);
			_main.StatusMessage = string.Format(Localization.T("Could not set a temporary breakpoint at {0}:{1}."), System.IO.Path.GetFileName(fullPath), line);
			return false;
		}
		_main.StatusMessage = string.Format(Localization.T("Running to cursor ({0}:{1})…"), System.IO.Path.GetFileName(fullPath), line);
		bool continued = await vm.ContinueAsync().ConfigureAwait(true);
		if (!continued)
		{
			await CleanupTemporaryBreakpointsAsync().ConfigureAwait(true);
			return false;
		}
		return true;
	}

	private void RestoreTemporaryBreakpointsInStore()
	{
		if (_temporaryBreakpoints.Count == 0)
			return;
		var pending = _temporaryBreakpoints.ToList();
		_temporaryBreakpoints.Clear();
		var next = _breakpoints.Where(b => !b.IsTemporaryBreakpoint).ToList();
		foreach (var pair in pending)
		{
			var temp = pair.Value;
			if (temp.HadPrevious && temp.PreviousSpec is not null &&
				!next.Any(b => !b.IsFunctionBreakpoint && b.Line == temp.Line && DebugCodeMappingService.PathsEqual(b.FilePath, temp.FilePath)))
			{
				next.Add(new DebugStoredBreakpoint(temp.FilePath, temp.Line, temp.PreviousSpec with { Line = temp.Line, IsTemporary = false }, Verified: false, Pending: true, Message: null, Id: 0));
			}
		}
		next.Sort(CompareBreakpoints);
		_breakpoints = next;
	}

	private async Task CleanupTemporaryBreakpointsAsync()
	{
		if (_disposed || _cleaningTemporaryBreakpoint || _temporaryBreakpoints.Count == 0)
			return;
		_cleaningTemporaryBreakpoint = true;
		_syncingTemporaryBreakpoint = true;
		try
		{
			var pending = _temporaryBreakpoints.ToList();
			_temporaryBreakpoints.Clear();
			var vm = _debuggerVm;
			foreach (var pair in pending)
			{
				var temp = pair.Value;
				if (_disposed)
					break;
				try
				{
					if (temp.HadPrevious && temp.PreviousSpec is not null)
						await UpdateBreakpointAtSourceAsync(temp.FilePath, temp.Line, temp.PreviousSpec with { Line = temp.Line, IsTemporary = false }).ConfigureAwait(true);
					else
						await RemoveBreakpointAtSourceAsync(temp.FilePath, temp.Line).ConfigureAwait(true);
				}
				catch
				{
				}
			}
		}
		finally
		{
			_syncingTemporaryBreakpoint = false;
			_cleaningTemporaryBreakpoint = false;
		}
	}

	/// <summary>Opens a source file location in the workspace (reusing a mapped decompiled document or opening the file text).</summary>
	public async Task<bool> OpenSourceLocationAsync(string sourcePath, int line, bool newTab)
	{
		if (_disposed || string.IsNullOrWhiteSpace(sourcePath))
			return false;
		string normalized = DebugCodeMappingService.NormalizeComparablePath(sourcePath);
		bool sourceFileExists = System.IO.File.Exists(normalized);
		if (newTab && sourceFileExists)
		{
			try
			{
				var sourceDoc = await _main.OpenSourceFileAsync(normalized, line, forceNewTab: true).ConfigureAwait(true);
				if (sourceDoc is not null)
				{
					NavigationRequested?.Invoke(this, new DebugNavigationRequest(sourceDoc, Math.Max(1, line)));
					return true;
				}
			}
			catch
			{
			}
		}
		foreach (var doc in _main.Documents.ToList())
		{
			if (doc.IsEditableIl || doc.Kind is not (CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic))
				continue;
			var map = await GetDocumentMapAsync(doc).ConfigureAwait(true);
			int? displayLine = map.FindDisplayLineForSource(normalized, line);
			if (displayLine is null)
				continue;
			if (!newTab || !sourceFileExists)
				_main.ActivateDocument(doc);
			else
				_main.ActivateDocument(doc);
			NavigationRequested?.Invoke(this, new DebugNavigationRequest(doc, displayLine.Value));
			return true;
		}
		if (!sourceFileExists)
		{
			_main.StatusMessage = string.Format(Localization.T("Source file not found: {0}"), normalized);
			return false;
		}
		try
		{
			var doc = await _main.OpenSourceFileAsync(normalized, line, newTab).ConfigureAwait(true);
			if (doc is null)
				return false;
			NavigationRequested?.Invoke(this, new DebugNavigationRequest(doc, Math.Max(1, line)));
			return true;
		}
		catch (Exception ex)
		{
			_main.StatusMessage = string.Format(Localization.T("Could not open source file: {0}"), ex.Message);
			return false;
		}
	}

	/// <summary>Disassembly fallback for a frame: opens IL for the frame's mapped token/module.</summary>
	public async Task<bool> GoToFrameDisassemblyAsync(StackFrameItemViewModel? frame)
	{
		if (_disposed || frame is null)
			return false;
		var assembly = _main.Workspace.Assemblies.FirstOrDefault(a =>
			string.Equals(a.FileName, frame.ModuleName, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(a.ModuleName, frame.ModuleName, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(a.Name + ".dll", frame.ModuleName, StringComparison.OrdinalIgnoreCase));
		if (assembly is null)
		{
			_main.StatusMessage = string.Format(Localization.T("Disassembly (IL fallback) unavailable: module '{0}' is not loaded in the workspace."), frame.ModuleName);
			return false;
		}
		CodeDocumentViewModel? doc = null;
		if (frame.Token != 0)
			doc = await _main.OpenTokenAsync(assembly, frame.Token, DecompilerLanguage.IL, recordHistory: true).ConfigureAwait(true);
		if (doc is null)
			doc = await _main.OpenModuleAsync(assembly, DecompilerLanguage.IL).ConfigureAwait(true);
		if (doc is null)
			return false;
		_main.ActivateDocument(doc);
		_main.StatusMessage = string.Format(Localization.T("Opened IL disassembly (fallback for native disassembly; adapter has no DAP disassemble) for {0}."), frame.FunctionName);
		return true;
	}

	/// <summary>Runs to the source location of a call-stack frame (uses an active document cursor when available).</summary>
	public async Task<bool> RunToCursorAtFrameAsync(StackFrameItemViewModel? frame)
	{
		if (_disposed || frame is null || string.IsNullOrWhiteSpace(frame.SourcePath) || frame.Line <= 0)
		{
			_main.StatusMessage = Localization.T("The selected frame has no source location for Run To Cursor.");
			return false;
		}
		if (_debuggerVm is null || !_debuggerVm.IsPaused)
		{
			_main.StatusMessage = Localization.T("Run To Cursor requires the debugger to be paused.");
			return false;
		}
		foreach (var doc in _main.Documents.ToList())
		{
			if (doc.IsEditableIl || doc.Kind is not (CodeDocumentKind.CSharp or CodeDocumentKind.IL or CodeDocumentKind.VisualBasic))
				continue;
			var map = await GetDocumentMapAsync(doc).ConfigureAwait(true);
			int? displayLine = map.FindDisplayLineForSource(frame.SourcePath!, frame.Line);
			if (displayLine is null)
				continue;
			bool ok = await RunToCursorAsync(doc, displayLine.Value).ConfigureAwait(true);
			if (ok)
				return true;
		}
		// No open document maps the frame location: set a temporary source breakpoint there directly.
		string fullPath = DebugCodeMappingService.NormalizeComparablePath(frame.SourcePath!);
		int line = frame.Line;
		var existing = FindBreakpointForSource(fullPath, line);
		var key = fullPath + "|" + line.ToString(System.Globalization.CultureInfo.InvariantCulture);
		_temporaryBreakpoints[key] = new TemporaryBreakpoint(fullPath, line, existing is not null, existing is null ? null : existing.Spec with { Line = line });
		var tempSpec = (existing?.Spec ?? new DapBreakpointSpec(line)) with { Line = line, Enabled = true, IsTemporary = true };
		if (!await UpdateBreakpointAtSourceAsync(fullPath, line, tempSpec).ConfigureAwait(true))
		{
			_temporaryBreakpoints.Remove(key);
			return false;
		}
		bool continued = await _debuggerVm.ContinueAsync().ConfigureAwait(true);
		if (!continued)
			await CleanupTemporaryBreakpointsAsync().ConfigureAwait(true);
		return continued;
	}

	// ---------------------------------------------------------------------
	// Dispose
	// ---------------------------------------------------------------------

	public void Dispose()
	{
		if (_disposed)
			return;
		if (_temporaryBreakpoints.Count > 0)
		{
			try { CleanupTemporaryBreakpointsAsync().GetAwaiter().GetResult(); } catch { }
		}
		DetachDebuggerWindow();
		_disposed = true;
	}
}
