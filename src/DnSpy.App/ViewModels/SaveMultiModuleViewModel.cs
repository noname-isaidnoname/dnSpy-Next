using System.Collections.ObjectModel;
using System.Text;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>One module entry in the Save Multi-Module dialog with its own cloned options.</summary>
public sealed class SaveMultiModuleItemViewModel : ObservableObject
{
	private bool _saved;
	private string? _error;

	public SaveMultiModuleItemViewModel(LoadedAssembly assembly, ModuleSaveOptions? options = null)
	{
		Assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		FileName = assembly.Path;
		Options = options?.Clone() ?? ModuleSaveOptions.CreateDefault(assembly);
		Options.FileName = FileName;
		Options.OriginalFileName = FileName;
	}

	public LoadedAssembly Assembly { get; }
	public string FileName { get; set; }
	public ModuleSaveOptions Options { get; set; }
	public string AssemblyName => Assembly.Name;
	public string DisplayName => $"{Assembly.Name} — {FileName}";
	public bool IsDirty => Assembly.IsDirty;

	public bool Saved
	{
		get => _saved;
		set
		{
			if (SetProperty(ref _saved, value))
				OnPropertyChanged(nameof(StatusText));
		}
	}

	public string? Error
	{
		get => _error;
		set
		{
			if (SetProperty(ref _error, value))
				OnPropertyChanged(nameof(StatusText));
		}
	}

	public string StatusText => Error is not null ? $"Error: {Error}" : Saved ? "Saved" : IsDirty ? "Modified" : "Unchanged";
	public override string ToString() => DisplayName;
}

/// <summary>
/// View model for saving multiple dirty loaded assemblies/modules. Each item carries a cloned
/// <see cref="ModuleSaveOptions"/>; progress, cancellation and a log are exposed. An assembly is
/// marked saved only after its write succeeds.
/// </summary>
public sealed class SaveMultiModuleViewModel : ObservableObject
{
	private readonly StringBuilder _log = new();
	private CancellationTokenSource? _cts;
	private bool _isSaving;
	private bool _isCanceling;
	private string _currentFileName = "";
	private double _totalProgress;
	private double _currentFileProgress;
	private int _errorCount;

	public SaveMultiModuleViewModel(IEnumerable<LoadedAssembly> assemblies, Func<LoadedAssembly, string, ModuleSaveOptions, Task<bool>>? saveHandler = null)
	{
		ArgumentNullException.ThrowIfNull(assemblies);
		SaveHandler = saveHandler;
		foreach (var assembly in assemblies)
		{
			var item = new SaveMultiModuleItemViewModel(assembly);
			Modules.Add(item);
		}
	}

	public ObservableCollection<SaveMultiModuleItemViewModel> Modules { get; } = new();
	public Func<LoadedAssembly, string, ModuleSaveOptions, Task<bool>>? SaveHandler { get; set; }
	public event EventHandler? Saved;

	public bool IsSaving
	{
		get => _isSaving;
		private set
		{
			if (SetProperty(ref _isSaving, value))
			{
				OnPropertyChanged(nameof(CanSave));
				OnPropertyChanged(nameof(CanClose));
				OnPropertyChanged(nameof(IsSavingOrCanceling));
			}
		}
	}

	public bool IsCanceling
	{
		get => _isCanceling;
		private set
		{
			if (SetProperty(ref _isCanceling, value))
			{
				OnPropertyChanged(nameof(CanClose));
				OnPropertyChanged(nameof(IsSavingOrCanceling));
			}
		}
	}

	public bool IsSavingOrCanceling => IsSaving || IsCanceling;
	public bool CanSave => !IsSaving && !IsCanceling && Modules.Count > 0;
	public bool CanClose => !IsSaving && !IsCanceling;
	public bool CanCancelSave => IsSaving;
	public string CurrentFileName { get => _currentFileName; private set => SetProperty(ref _currentFileName, value ?? ""); }
	public double TotalProgress { get => _totalProgress; private set => SetProperty(ref _totalProgress, Math.Clamp(value, 0, 100)); }
	public double CurrentFileProgress { get => _currentFileProgress; private set => SetProperty(ref _currentFileProgress, Math.Clamp(value, 0, 100)); }
	public string LogText => _log.ToString();
	public int ErrorCount { get => _errorCount; private set { if (SetProperty(ref _errorCount, value)) OnPropertyChanged(nameof(HasError)); } }
	public bool HasError => _errorCount > 0;
	public bool HasNoError => !HasError;

	private void AddLog(string message)
	{
		_log.AppendLine(message);
		OnPropertyChanged(nameof(LogText));
	}

	public void CancelSave()
	{
		if (!IsSaving)
			return;
		IsCanceling = true;
		try { _cts?.Cancel(); } catch { }
	}

	/// <summary>Saves all listed modules, marking each saved only after a successful write.</summary>
	public async Task<bool> SaveAllAsync()
	{
		if (!CanSave)
			return false;
		IsSaving = true;
		IsCanceling = false;
		ErrorCount = 0;
		TotalProgress = 0;
		CurrentFileProgress = 0;
		_cts = new CancellationTokenSource();
		var ct = _cts.Token;
		var allOk = true;
		try
		{
			for (var i = 0; i < Modules.Count; i++)
			{
				ct.ThrowIfCancellationRequested();
				var item = Modules[i];
				item.Error = null;
				item.Saved = false;
				CurrentFileName = item.FileName;
				CurrentFileProgress = 0;
				AddLog($"Writing {item.FileName}…");
				try
				{
					var path = Path.GetFullPath(item.FileName);
					Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
					item.Options.FileName = path;
					item.Options.OriginalFileName = item.Assembly.Path;
					bool ok;
					if (SaveHandler is not null)
						ok = await SaveHandler(item.Assembly, path, item.Options);
					else
						ok = await Task.Run(() =>
						{
							new AssemblyEditor().SaveAs(item.Assembly, path, item.Options);
							return true;
						}, ct);
					if (!ok)
					{
						item.Error = "Save failed.";
						AddLog($"Error: failed to write {path}");
						ErrorCount++;
						allOk = false;
					}
					else
					{
						item.Saved = true;
						AddLog($"Saved {path}");
					}
				}
				catch (OperationCanceledException)
				{
					item.Error = "Canceled";
					AddLog("Save was canceled.");
					allOk = false;
					break;
				}
				catch (Exception ex)
				{
					item.Error = ex.Message;
					AddLog($"Error: {ex.Message}");
					ErrorCount++;
					allOk = false;
				}
				CurrentFileProgress = 100;
				TotalProgress = 100.0 * (i + 1) / Math.Max(1, Modules.Count);
				OnPropertyChanged(nameof(HasNoError));
			}
			if (allOk)
				AddLog("All files written.");
			OnPropertyChanged(nameof(HasNoError));
			Saved?.Invoke(this, EventArgs.Empty);
			return allOk;
		}
		finally
		{
			IsSaving = false;
			IsCanceling = false;
			CurrentFileName = "";
			_cts?.Dispose();
			_cts = null;
			OnPropertyChanged(nameof(HasNoError));
		}
	}
}
