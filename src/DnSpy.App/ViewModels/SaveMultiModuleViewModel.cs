using System.Collections.ObjectModel;
using System.Text;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>One module entry in the Save Multi-Module dialog with its own cloned options.</summary>
public sealed class SaveMultiModuleItemViewModel : ObservableObject
{
	private bool _saved;
	private string? _error;
	private string _fileName;
	private ModuleSaveOptions _options;
	private string? _validationError;

	public SaveMultiModuleItemViewModel(LoadedAssembly assembly, ModuleSaveOptions? options = null)
	{
		Assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		OriginalFileName = assembly.Path;
		_fileName = assembly.Path;
		_options = options?.Clone() ?? ModuleSaveOptions.CreateDefault(assembly);
		_options.FileName = _fileName;
		_options.OriginalFileName = OriginalFileName;
		Validate();
	}

	public LoadedAssembly Assembly { get; }
	public string OriginalFileName { get; }
	public string FileName
	{
		get => _fileName;
		set
		{
			if (SetProperty(ref _fileName, value ?? string.Empty))
			{
				_options.FileName = _fileName;
				Validate();
				OnPropertyChanged(nameof(DisplayName));
				OnPropertyChanged(nameof(StatusText));
			}
		}
	}
	public ModuleSaveOptions Options
	{
		get => _options;
		set
		{
			if (ReferenceEquals(_options, value))
				return;
			_options = value ?? throw new ArgumentNullException(nameof(value));
			_options.FileName = _fileName;
			_options.OriginalFileName = OriginalFileName;
			OnPropertyChanged();
			Validate();
			OnPropertyChanged(nameof(StatusText));
		}
	}
	public string AssemblyName => Assembly.Name;
	public string DisplayName => $"{Assembly.Name} — {FileName}";
	public bool IsDirty => Assembly.IsDirty || Assembly.HasInMemoryEdits;
	public string? ValidationError { get => _validationError; private set { if (SetProperty(ref _validationError, value)) OnPropertyChanged(nameof(HasValidationError)); } }
	public bool HasValidationError => !string.IsNullOrEmpty(_validationError);
	public string? Error
	{
		get => _error;
		set
		{
			if (SetProperty(ref _error, value))
				OnPropertyChanged(nameof(StatusText));
		}
	}
	public bool Saved
	{
		get => _saved;
		set
		{
			if (SetProperty(ref _saved, value))
				OnPropertyChanged(nameof(StatusText));
		}
	}
	public string StatusText => HasValidationError ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Error: {0}"), ValidationError) : Error is not null ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Error: {0}"), Error) : Saved ? Localization.T("Saved") : IsDirty ? Localization.T("Modified") : Localization.T("Unchanged");
	public override string ToString() => DisplayName;

	public void Validate()
	{
		var name = (_fileName ?? string.Empty).Trim();
		if (name.Length == 0)
		{
			ValidationError = Localization.T("Missing filename");
			return;
		}
		string full;
		try { full = Path.GetFullPath(name); }
		catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
		{
			ValidationError = Localization.T("Invalid filename");
			return;
		}
		if (Directory.Exists(full))
		{
			ValidationError = Localization.T("Filename points to a directory.");
			return;
		}
		ValidationError = _options.GetValidationError(Assembly.Module);
	}
}

/// <summary>
/// View model for saving multiple dirty loaded assemblies/modules. Each item carries a cloned
/// <see cref="ModuleSaveOptions"/>; validation and per-item options editing mirror baseline
/// SaveMultiModuleVM (CanExecuteSaveError / FixErrorsByEditingSettings).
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
	private bool _isSavedState;

	public SaveMultiModuleViewModel(IEnumerable<LoadedAssembly> assemblies, Func<LoadedAssembly, string, ModuleSaveOptions, Task<bool>>? saveHandler = null)
	{
		ArgumentNullException.ThrowIfNull(assemblies);
		SaveHandler = saveHandler;
		foreach (var assembly in assemblies)
		{
			var item = new SaveMultiModuleItemViewModel(assembly);
			item.PropertyChanged += (_, _) => OnModuleSettingsSaved();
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
				OnPropertyChanged(nameof(IsLoaded));
				OnPropertyChanged(nameof(CanSave));
				OnPropertyChanged(nameof(CanClose));
				OnPropertyChanged(nameof(IsSavingOrCanceling));
				OnModuleSettingsSaved();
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
				OnPropertyChanged(nameof(IsLoaded));
				OnPropertyChanged(nameof(CanClose));
				OnPropertyChanged(nameof(IsSavingOrCanceling));
				OnModuleSettingsSaved();
			}
		}
	}

	public bool IsSavingOrCanceling => IsSaving || IsCanceling;
	public bool IsLoaded => !IsSaving && !IsCanceling && !_isSavedState;
	public bool CanSave => IsLoaded && Modules.Count > 0;
	public bool CanClose => !IsSaving && !IsCanceling;
	public bool CanCancelSave => IsSaving;
	public string CurrentFileName { get => _currentFileName; private set => SetProperty(ref _currentFileName, value ?? ""); }
	public double TotalProgress { get => _totalProgress; private set => SetProperty(ref _totalProgress, Math.Clamp(value, 0, 100)); }
	public double CurrentFileProgress { get => _currentFileProgress; private set => SetProperty(ref _currentFileProgress, Math.Clamp(value, 0, 100)); }
	public string LogText => _log.ToString();
	public string LogMessage => LogText;
	public int ErrorCount { get => _errorCount; private set { if (SetProperty(ref _errorCount, value)) { OnPropertyChanged(nameof(HasError)); OnPropertyChanged(nameof(HasNoError)); } } }
	public bool HasError => _errorCount > 0;
	public bool HasNoError => !HasError;

	public string? CanExecuteSaveError
	{
		get
		{
			if (!IsLoaded)
				return Localization.T("It's only possible to save when loaded");
			for (int i = 0; i < Modules.Count; i++)
			{
				var module = Modules[i];
				if (module.HasValidationError)
					return string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("File #{0} ({1}) has errors"), i + 1, string.IsNullOrWhiteSpace(module.FileName) ? Localization.T("Empty filename") : module.FileName);
			}
			return null;
		}
	}
	public bool CanExecuteSave => string.IsNullOrEmpty(CanExecuteSaveError) && Modules.Count > 0;
	public bool CanShowModuleErrors => IsLoaded && !CanExecuteSave;
	public string? FixErrorsText => CanShowModuleErrors ? Localization.T(" -- Fix the errors by editing the options.") : null;

	public void OnModuleSettingsSaved()
	{
		foreach (var module in Modules)
			module.Validate();
		OnPropertyChanged(nameof(CanExecuteSaveError));
		OnPropertyChanged(nameof(CanExecuteSave));
		OnPropertyChanged(nameof(CanShowModuleErrors));
		OnPropertyChanged(nameof(FixErrorsText));
	}

	private void AddLog(string message)
	{
		_log.AppendLine(message);
		OnPropertyChanged(nameof(LogText));
		OnPropertyChanged(nameof(LogMessage));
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
		OnModuleSettingsSaved();
		if (!CanExecuteSave)
			return false;
		IsSaving = true;
		_isSavedState = false;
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
				AddLog(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Writing {0}…"), item.FileName));
				try
				{
					var path = Path.GetFullPath(item.FileName);
					Directory.CreateDirectory(Path.GetDirectoryName(path) ?? ".");
					item.Options.FileName = path;
					item.Options.OriginalFileName = item.OriginalFileName;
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
						item.Error = Localization.T("Save failed.");
						AddLog(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Error: failed to write {0}"), path));
						ErrorCount++;
						allOk = false;
					}
					else
					{
						item.Saved = true;
						AddLog(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Saved {0}"), path));
					}
				}
				catch (OperationCanceledException)
				{
					item.Error = Localization.T("Canceled");
					AddLog(Localization.T("Save was canceled."));
					allOk = false;
					break;
				}
				catch (Exception ex)
				{
					item.Error = ex.Message;
					AddLog(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Error: {0}"), ex.Message));
					ErrorCount++;
					allOk = false;
				}
				CurrentFileProgress = 100;
				TotalProgress = 100.0 * (i + 1) / Math.Max(1, Modules.Count);
				OnPropertyChanged(nameof(HasNoError));
			}
			if (allOk)
				AddLog(Localization.T("All files written."));
			OnPropertyChanged(nameof(HasNoError));
			if (allOk)
				Saved?.Invoke(this, EventArgs.Empty);
			return allOk;
		}
		finally
		{
			IsSaving = false;
			IsCanceling = false;
			CurrentFileName = "";
			_isSavedState = allOk;
			OnPropertyChanged(nameof(IsLoaded));
			OnPropertyChanged(nameof(CanSave));
			OnPropertyChanged(nameof(CanExecuteSave));
			OnPropertyChanged(nameof(CanShowModuleErrors));
			OnPropertyChanged(nameof(HasNoError));
			_cts?.Dispose();
			_cts = null;
		}
	}
}
