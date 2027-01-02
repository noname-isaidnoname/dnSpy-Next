using System.Diagnostics;
using System.Windows.Input;
using dnlib.DotNet;
using DnSpy.App.Services;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

/// <summary>
/// View model for the baseline-style Export to Project dialog. Public methods and properties are
/// used by the dialog, headless tests and automation.
/// </summary>
public sealed class ExportToProjectViewModel : ObservableObject
{
    public const int MaxLogLength = 8 * 1024;

    private enum ExportState
    {
        Editing,
        Exporting,
        Complete,
    }

    private readonly IReadOnlyList<LoadedAssembly> _assemblies;
    private readonly IFileDialogService? _dialogs;
    private readonly ProjectExportBamlDecompiler? _bamlCallback;
    private readonly Func<IReadOnlyList<LoadedAssembly>, ProjectExportOptions, IProgress<ProjectExportProgress>?, CancellationToken, Task<ProjectExportResult>>? _exportAsync;
    private readonly Action<string>? _openProject;
    private readonly bool _canDecompileBaml;

    private string _directory = string.Empty;
    private string _solutionFilename;
    private bool _createSolution = true;
    private int _projectVersionIndex;
    private int _languageIndex;
    private string _projectGuidText;
    private bool _unpackResources = true;
    private bool _createResX = true;
    private bool _decompileXaml;
    private bool _useSdkStyleProjectFormat;
    private bool _dontReferenceStdLib;
    private bool _openProjectOption;
    private string _filesToExportMessage;
    private ExportState _state = ExportState.Editing;
    private string _errorLog = string.Empty;
    private string _warningLog = string.Empty;
    private bool _exportErrors;
    private bool _exportWarnings;
    private bool _isIndeterminate;
    private double _progressMinimum;
    private double _progressMaximum = 1;
    private double _totalProgress;
    private CancellationTokenSource? _cts;

    public ExportToProjectViewModel(
        IReadOnlyList<LoadedAssembly> assemblies,
        IFileDialogService? dialogs = null,
        IBamlDecompilerExtension? bamlDecompiler = null,
        Func<IReadOnlyList<LoadedAssembly>, ProjectExportOptions, IProgress<ProjectExportProgress>?, CancellationToken, Task<ProjectExportResult>>? exportAsync = null,
        Action<string>? openProject = null,
        ProjectVersion initialProjectVersion = ProjectVersion.VS2010,
        ProjectExportBamlDecompiler? bamlCallback = null,
        DecompilerPreferences? preferences = null,
        int numberOfThreads = 0,
        ProjectExportLanguage initialLanguage = ProjectExportLanguage.CSharp)
    {
        _assemblies = assemblies ?? throw new ArgumentNullException(nameof(assemblies));
        ProjectVersionNames = Enum.GetNames<ProjectVersion>();
        LanguageNames = ["C#", "VB"];
        _dialogs = dialogs;
        _exportAsync = exportAsync;
        _openProject = openProject;
        _bamlCallback = bamlCallback ?? CreateBamlCallback(bamlDecompiler);
        _canDecompileBaml = _bamlCallback is not null;
        _decompileXaml = _canDecompileBaml;
        Preferences = preferences;
        NumberOfThreads = numberOfThreads;
        _dontReferenceStdLib = assemblies.Any(a => a.Assembly?.IsCorLib() == true);
        _solutionFilename = ProjectExportValidator.DefaultSolutionFilename(assemblies);
        _projectGuidText = Guid.NewGuid().ToString("D");
        _projectVersionIndex = Array.IndexOf(ProjectVersionNames, initialProjectVersion.ToString());
        if (_projectVersionIndex < 0)
            _projectVersionIndex = Array.IndexOf(ProjectVersionNames, ProjectVersion.VS2010.ToString());
        _languageIndex = initialLanguage == ProjectExportLanguage.VisualBasic ? 1 : 0;
        _filesToExportMessage = ProjectExportValidator.CreateFilesToExportMessage(assemblies.Count);

        PickDestDirCommand = new AsyncRelayCommand(PickDestDirAsync, () => CanEditSettings);
        ExportProjectsCommand = new AsyncRelayCommand(async () => { await ExportAsync(); }, () => CanExport);
        GenerateNewProjectGuidCommand = new RelayCommand(GenerateNewProjectGuid, () => CanEditSettings);
        CancelCommand = new RelayCommand(Cancel, () => IsExporting);
        OpenProjectCommand = new RelayCommand(OpenGeneratedProject, () => IsComplete && Result?.OpenFile is not null);
    }

    public IReadOnlyList<LoadedAssembly> Assemblies => _assemblies;
    /// <summary>Decompiler options applied to the generated project (workspace preferences in the app).</summary>
    public DecompilerPreferences? Preferences { get; set; }
    /// <summary>Worker thread count for project decompilation; zero or negative uses the processor count.</summary>
    public int NumberOfThreads { get; set; }
    public string[] ProjectVersionNames { get; }
    public string[] LanguageNames { get; }
    public string FilesToExportMessage
    {
        get => _filesToExportMessage;
    }
    public string FileCountMessage => ProjectExportValidator.CreateFilesToExportMessage(_assemblies.Count);

    public ICommand PickDestDirCommand { get; }
    public AsyncRelayCommand ExportProjectsCommand { get; }
    public ICommand GenerateNewProjectGuidCommand { get; }
    public ICommand CancelCommand { get; }
    public ICommand OpenProjectCommand { get; }

    public string Directory
    {
        get => _directory;
        set
        {
            if (SetProperty(ref _directory, value ?? string.Empty))
                RaiseValidationChanged();
        }
    }

    public string SolutionFilename
    {
        get => _solutionFilename;
        set
        {
            if (SetProperty(ref _solutionFilename, value ?? string.Empty))
                RaiseValidationChanged();
        }
    }

    public bool CreateSolution
    {
        get => _createSolution;
        set
        {
            if (SetProperty(ref _createSolution, value))
                RaiseValidationChanged();
        }
    }

    public int ProjectVersionIndex
    {
        get => _projectVersionIndex;
        set
        {
            if (value < 0 || value >= ProjectVersionNames.Length)
                return;
            if (SetProperty(ref _projectVersionIndex, value))
                OnPropertyChanged(nameof(ProjectVersion));
        }
    }

    public ProjectVersion ProjectVersion
    {
        get => (ProjectVersion)ProjectVersionIndex;
        set => ProjectVersionIndex = Array.IndexOf(ProjectVersionNames, value.ToString());
    }

    public int LanguageIndex
    {
        get => _languageIndex;
        set
        {
            if (value < 0 || value >= LanguageNames.Length)
                return;
            SetProperty(ref _languageIndex, value);
        }
    }

    public string SelectedLanguage => LanguageNames[Math.Clamp(LanguageIndex, 0, LanguageNames.Length - 1)];

    public string ProjectGuidText
    {
        get => _projectGuidText;
        set
        {
            if (SetProperty(ref _projectGuidText, value ?? string.Empty))
                RaiseValidationChanged();
        }
    }

    public Guid? ProjectGuid
    {
        get
        {
            var error = ProjectExportValidator.ValidateProjectGuidText(ProjectGuidText, out var guid);
            return error is null ? guid : null;
        }
    }

    public bool UnpackResources
    {
        get => _unpackResources;
        set
        {
            if (SetProperty(ref _unpackResources, value))
            {
                OnPropertyChanged(nameof(CanCreateResX));
                OnPropertyChanged(nameof(CanDecompileXaml));
                OnPropertyChanged(nameof(DecompileXaml));
            }
        }
    }

    public bool CreateResX
    {
        get => _createResX;
        set => SetProperty(ref _createResX, value);
    }

    public bool DecompileXaml
    {
        get => _decompileXaml && _canDecompileBaml;
        set
        {
            if (!_canDecompileBaml)
                return;
            if (SetProperty(ref _decompileXaml, value))
                OnPropertyChanged(nameof(CanDecompileXaml));
        }
    }

    public bool UseSdkStyleProjectFormat
    {
        get => _useSdkStyleProjectFormat;
        set => SetProperty(ref _useSdkStyleProjectFormat, value);
    }

    public bool DontReferenceStdLib
    {
        get => _dontReferenceStdLib;
        set => SetProperty(ref _dontReferenceStdLib, value);
    }

    public bool OpenProject
    {
        get => _openProjectOption;
        set => SetProperty(ref _openProjectOption, value);
    }

    public bool CanDecompileBaml => UnpackResources && _canDecompileBaml;
    public bool CanDecompileXaml => CanDecompileBaml;
    public bool CanCreateResX => UnpackResources && IsEditing;
    public bool CanEditSettings => IsEditing;
    public bool IsEditing => _state == ExportState.Editing;
    public bool IsExporting => _state == ExportState.Exporting;
    public bool IsComplete => _state == ExportState.Complete;
    public bool IsNotComplete => !IsComplete;

    public string? DirectoryError => ProjectExportValidator.ValidateDirectory(Directory);
    public string? SolutionFilenameError => ProjectExportValidator.ValidateSolutionFilename(CreateSolution, SolutionFilename);
    public string? ProjectGuidError => ProjectExportValidator.ValidateProjectGuidText(ProjectGuidText, out _);
    public bool HasDirectoryError => DirectoryError is not null;
    public bool HasSolutionFilenameError => SolutionFilenameError is not null;
    public bool HasProjectGuidError => ProjectGuidError is not null;
    public string? ErrorMessage => DirectoryError ?? SolutionFilenameError ?? ProjectGuidError;
    public bool HasError => ErrorMessage is not null;
    public bool CanExport => IsEditing && !HasError;

    public string ErrorLog
    {
        get => _errorLog;
        set
        {
            if (SetProperty(ref _errorLog, value ?? string.Empty))
                OnPropertyChanged(nameof(HasErrorLog));
        }
    }

    public bool ExportErrors
    {
        get => _exportErrors;
        set
        {
            if (SetProperty(ref _exportErrors, value))
            {
                OnPropertyChanged(nameof(NoExportErrors));
                OnPropertyChanged(nameof(HasErrorLog));
            }
        }
    }

    public bool NoExportErrors => !_exportErrors;
    public bool HasErrorLog => ExportErrors && !string.IsNullOrEmpty(ErrorLog);

    public string WarningLog
    {
        get => _warningLog;
        set
        {
            if (SetProperty(ref _warningLog, value ?? string.Empty))
                OnPropertyChanged(nameof(HasWarningLog));
        }
    }

    public bool ExportWarnings
    {
        get => _exportWarnings;
        set
        {
            if (SetProperty(ref _exportWarnings, value))
                OnPropertyChanged(nameof(HasWarningLog));
        }
    }

    public bool HasWarningLog => ExportWarnings && !string.IsNullOrEmpty(WarningLog);

    public bool IsIndeterminate
    {
        get => _isIndeterminate;
        set => SetProperty(ref _isIndeterminate, value);
    }

    public double ProgressMinimum
    {
        get => _progressMinimum;
        set => SetProperty(ref _progressMinimum, value);
    }

    public double ProgressMaximum
    {
        get => _progressMaximum;
        set => SetProperty(ref _progressMaximum, Math.Max(1, value));
    }

    public double TotalProgress
    {
        get => _totalProgress;
        set => SetProperty(ref _totalProgress, value);
    }

    public ProjectExportResult? Result { get; private set; }
    public bool Cancelled { get; private set; }

    private string? _currentItem;
    public string? CurrentItem
    {
        get => _currentItem;
        private set => SetProperty(ref _currentItem, value);
    }
    public bool ShouldAutoClose => IsComplete && !Cancelled && Result is { Success: true } r &&
                                   r.Warnings.Count == 0 && !ExportErrors && !ExportWarnings;

    public event EventHandler<ProjectExportResult>? ExportCompleted;
    public event EventHandler? CancelledEvent;

    public void GenerateNewProjectGuid()
    {
        if (!CanEditSettings)
            return;
        ProjectGuidText = Guid.NewGuid().ToString("D");
    }

    public async Task PickDestDirAsync()
    {
        if (_dialogs is null || !CanEditSettings)
            return;
        var picked = await _dialogs.PickFolderAsync(Localization.T("Select destination folder"), string.IsNullOrWhiteSpace(Directory) ? null : Directory);
        if (!string.IsNullOrWhiteSpace(picked))
            Directory = picked;
    }

    public void Cancel()
    {
        Cancelled = true;
        try { _cts?.Cancel(); } catch { }
        CancelledEvent?.Invoke(this, EventArgs.Empty);
    }

    public void AddError(string message)
    {
        ExportErrors = true;
        if (string.IsNullOrEmpty(message))
            return;
        if (ErrorLog.Length >= MaxLogLength)
            return;
        var next = ErrorLog + message.TrimEnd() + Environment.NewLine;
        if (next.Length > MaxLogLength)
            next = next[..MaxLogLength] + "[...]";
        ErrorLog = next;
    }

    public void AddWarning(string message)
    {
        ExportWarnings = true;
        if (string.IsNullOrEmpty(message))
            return;
        if (WarningLog.Length >= MaxLogLength)
            return;
        var next = WarningLog + message.TrimEnd() + Environment.NewLine;
        if (next.Length > MaxLogLength)
            next = next[..MaxLogLength] + "[...]";
        WarningLog = next;
    }

    public ProjectExportOptions BuildOptions()
    {
        var guid = ProjectGuid;
        return new ProjectExportOptions
        {
            TargetDirectory = Directory.Trim(),
            SolutionFilename = SolutionFilename.Trim(),
            CreateSolution = CreateSolution,
            ProjectVersion = ProjectVersion,
            UseSdkStyleProjectFormat = UseSdkStyleProjectFormat,
            UnpackResources = UnpackResources,
            CreateResX = UnpackResources && CreateResX,
            DecompileXaml = UnpackResources && DecompileXaml && _canDecompileBaml,
            BamlDecompiler = _canDecompileBaml ? _bamlCallback : null,
            ProjectGuid = guid,
            DontReferenceStdLib = DontReferenceStdLib,
            Language = LanguageIndex == 1 ? ProjectExportLanguage.VisualBasic : ProjectExportLanguage.CSharp,
            OpenProject = OpenProject,
            IncludeDebugInfo = true,
            Preferences = Preferences,
            NumberOfThreads = NumberOfThreads,
        };
    }

    /// <summary>
    /// Runs the export asynchronously. Returns null when validation or state prevents starting or
    /// when the export was cancelled; otherwise returns the full Core result (errors/warnings/files).
    /// </summary>
    public async Task<ProjectExportResult?> ExportAsync(CancellationToken cancellationToken = default)
    {
        if (!CanExport)
            return null;

        var options = BuildOptions();
        Result = null;
        Cancelled = false;
        ErrorLog = string.Empty;
        WarningLog = string.Empty;
        ExportErrors = false;
        ExportWarnings = false;
        CurrentItem = null;
        ProgressMinimum = 0;
        ProgressMaximum = Math.Max(1, _assemblies.Count);
        TotalProgress = 0;
        IsIndeterminate = false;

        _state = ExportState.Exporting;
        RaiseStateChanged();

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _cts = linked;
        var progressSink = new CallbackProgress<ProjectExportProgress>(ApplyProgress);
        try
        {
            var runner = _exportAsync ?? ((assemblies, opts, progress, ct) =>
                new ProjectExporter().ExportAsync(assemblies, opts, progress, ct));
            var result = await runner(_assemblies, options, progressSink, linked.Token).ConfigureAwait(true);
            return CompleteWithResult(result);
        }
        catch (OperationCanceledException)
        {
            Cancelled = true;
            CompleteWithoutResult();
            return null;
        }
        catch (Exception ex)
        {
            var errorText = ex.ToString();
            var result = new ProjectExportResult(
                options.TargetDirectory,
                [],
                null,
                [],
                [errorText],
                [],
                TimeSpan.Zero);
            return CompleteWithResult(result);
        }
        finally
        {
            if (ReferenceEquals(_cts, linked))
                _cts = null;
        }
    }

    private ProjectExportResult CompleteWithResult(ProjectExportResult result)
    {
        Result = result;
        foreach (var error in result.Errors)
            AddError(error);
        foreach (var warning in result.Warnings)
            AddWarning(warning);
        if (result.Errors.Count > 0)
            ExportErrors = true;
        if (result.Warnings.Count > 0)
            ExportWarnings = true;
        if (result.FileCount > 0 && TotalProgress <= 0)
        {
            ProgressMaximum = result.FileCount;
            TotalProgress = result.FileCount;
        }
        _state = ExportState.Complete;
        RaiseStateChanged();
        ExportCompleted?.Invoke(this, result);
        if (ShouldAutoClose && OpenProject && result.OpenFile is { Length: > 0 } openFile)
            OpenGeneratedPath(openFile);
        return result;
    }

    private void CompleteWithoutResult()
    {
        _state = ExportState.Complete;
        RaiseStateChanged();
    }

    private void ApplyProgress(ProjectExportProgress progress)
    {
        if (progress.Total > 0)
        {
            ProgressMinimum = 0;
            ProgressMaximum = progress.Total;
        }
        if (progress.Completed > TotalProgress)
            TotalProgress = progress.Completed;
        if (progress.Completed > ProgressMaximum)
            ProgressMaximum = progress.Completed;
        if (progress.CurrentItem is not null && IsExporting)
            CurrentItem = progress.CurrentItem;
    }

    private void OpenGeneratedProject()
    {
        if (Result?.OpenFile is { Length: > 0 } file)
            OpenGeneratedPath(file);
    }

    private void OpenGeneratedPath(string path)
    {
        try
        {
            if (_openProject is not null)
            {
                _openProject(path);
                return;
            }
            if (File.Exists(path))
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch
        {
            // Opening the generated project is best effort.
        }
    }

    private void RaiseValidationChanged()
    {
        OnPropertyChanged(nameof(DirectoryError));
        OnPropertyChanged(nameof(SolutionFilenameError));
        OnPropertyChanged(nameof(ProjectGuidError));
        OnPropertyChanged(nameof(HasDirectoryError));
        OnPropertyChanged(nameof(HasSolutionFilenameError));
        OnPropertyChanged(nameof(HasProjectGuidError));
        OnPropertyChanged(nameof(ProjectGuid));
        OnPropertyChanged(nameof(ErrorMessage));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanEditSettings));
        if (ExportProjectsCommand is AsyncRelayCommand asyncCommand)
        {
            // AsyncRelayCommand exposes RaiseCanExecuteChanged.
            asyncCommand.RaiseCanExecuteChanged();
        }
        if (PickDestDirCommand is RelayCommand pickCommand)
            pickCommand.RaiseCanExecuteChanged();
        if (PickDestDirCommand is AsyncRelayCommand asyncPick)
            asyncPick.RaiseCanExecuteChanged();
        if (GenerateNewProjectGuidCommand is RelayCommand guidCommand)
            guidCommand.RaiseCanExecuteChanged();
    }

    private void RaiseStateChanged()
    {
        OnPropertyChanged(nameof(IsEditing));
        OnPropertyChanged(nameof(IsExporting));
        OnPropertyChanged(nameof(IsComplete));
        OnPropertyChanged(nameof(IsNotComplete));
        OnPropertyChanged(nameof(CanEditSettings));
        OnPropertyChanged(nameof(CanExport));
        OnPropertyChanged(nameof(CanCreateResX));
        OnPropertyChanged(nameof(CanDecompileXaml));
        OnPropertyChanged(nameof(ShouldAutoClose));
        OnPropertyChanged(nameof(HasErrorLog));
        OnPropertyChanged(nameof(HasWarningLog));
        if (ExportProjectsCommand is AsyncRelayCommand asyncCommand)
            asyncCommand.RaiseCanExecuteChanged();
        if (CancelCommand is RelayCommand cancelCommand)
            cancelCommand.RaiseCanExecuteChanged();
        if (OpenProjectCommand is RelayCommand openCommand)
            openCommand.RaiseCanExecuteChanged();
    }

    private static ProjectExportBamlDecompiler? CreateBamlCallback(IBamlDecompilerExtension? extension)
    {
        if (extension is null)
            return null;
        return (assembly, resourceName, entryName, bamlData, cancellationToken) =>
        {
            var result = extension is DnSpy.Extension.BamlDecompiler.BamlDecompilerExtension concrete
                ? concrete.DecompileBytes(bamlData, assembly, concrete.Options, cancellationToken)
                : extension.DecompileBytes(bamlData, assembly, cancellationToken);
            if (result.Success && !string.IsNullOrEmpty(result.Xaml))
                return ProjectExportBamlResult.Ok(result.Xaml, result.ReferencedAssemblies, result.TypeName);
            return ProjectExportBamlResult.Fail(result.Error ?? Localization.T("BAML decompilation failed."));
        };
    }

    private sealed class CallbackProgress<T> : IProgress<T>
    {
        private readonly Action<T> _handler;
        private readonly SynchronizationContext? _context = SynchronizationContext.Current;

        public CallbackProgress(Action<T> handler) => _handler = handler;

        public void Report(T value)
        {
            if (_context is not null && _context != SynchronizationContext.Current)
                _context.Post(_ => _handler(value), null);
            else
                _handler(value);
        }
    }
}
