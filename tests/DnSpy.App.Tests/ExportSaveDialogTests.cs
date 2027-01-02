using System.Reflection.PortableExecutable;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.Writer;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class ExportSaveDialogTests
{
    private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
    private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

    private static string CreateTempDir(string prefix)
    {
        var dir = Path.Combine(Path.GetTempPath(), prefix + "-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
        catch
        {
            // best effort
        }
    }

    private static void ApplyDarkTheme() => ThemeManager.Apply(ThemeKind.Dark);

    private static void ForceRender(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private static byte[] CapturePng(Window window, string name)
    {
        ForceRender(window);
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Directory.CreateDirectory(ArtifactDirectory);
        var path = Path.Combine(ArtifactDirectory, name + ".png");
        frame!.Save(path, PngBitmapEncoderOptions.Default);
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
        return bytes;
    }

    private static LoadedAssembly LoadSample(out AssemblyWorkspace workspace, bool loadSymbols = true)
    {
        workspace = new AssemblyWorkspace();
        return workspace.LoadAssembly(SamplePath, new AssemblyLoadOptions { LoadSymbols = loadSymbols });
    }

    private static ProjectExportResult CreateExportResult(
        string directory,
        string? solutionFile,
        IReadOnlyList<string>? errors = null,
        IReadOnlyList<string>? warnings = null)
    {
        var project = Path.Combine(directory, "Project.csproj");
        var files = new List<string> { "Project.csproj" };
        if (solutionFile is not null)
            files.Add(Path.GetFileName(solutionFile));
        return new ProjectExportResult(
            directory,
            [project],
            solutionFile,
            files,
            errors ?? [],
            warnings ?? [],
            TimeSpan.FromMilliseconds(12));
    }

    [AvaloniaFact]
    public async Task ExportDialog_Validation_NewGuid_FolderPicker_AndRender()
    {
        ApplyDarkTheme();
        var sourceDir = CreateTempDir("dnspy-export-dialog-default");
        var pickedDir = CreateTempDir("dnspy-export-dialog-picked");
        try
        {
            var assembly = LoadSample(out var workspace);
            using var workspaceScope = workspace;
            var dialogs = new HeadlessDialogService();
            var vm = new ExportToProjectViewModel([assembly], dialogs);
            var dialog = new ExportToProjectDialog(vm);
            dialog.Show();
            ForceRender(dialog);

            var exportButton = dialog.FindControl<Button>("ExportButton");
            Assert.NotNull(exportButton);
            Assert.Equal("Export to Project", dialog.Title);
            Assert.Equal("DnSpy.SampleLibrary.sln", vm.SolutionFilename);
            Assert.True(vm.CreateSolution);
            Assert.True(vm.UnpackResources);
            Assert.True(vm.CreateResX);
            Assert.False(vm.DecompileXaml);
            Assert.False(vm.CanDecompileXaml);
            Assert.False(vm.UseSdkStyleProjectFormat);
            Assert.Equal(ProjectVersion.VS2010, vm.ProjectVersion);
            Assert.Equal(["C#", "VB"], vm.LanguageNames);
            Assert.Equal("One file will be decompiled. Select more than one assembly to decompile more than one file.", vm.FilesToExportMessage);
            Assert.True(vm.HasError);
            Assert.Contains("Missing destination folder", vm.ErrorMessage!);
            Assert.False(vm.CanExport);
            Assert.False(exportButton!.IsEnabled);
            Assert.NotNull(dialog.FindControl<TextBox>("FolderBox"));
            Assert.NotNull(dialog.FindControl<TextBox>("SolutionBox"));
            Assert.NotNull(dialog.FindControl<CheckBox>("CreateSolutionCheck"));
            Assert.NotNull(dialog.FindControl<ComboBox>("VersionCombo"));
            Assert.NotNull(dialog.FindControl<ComboBox>("LanguageCombo"));
            Assert.NotNull(dialog.FindControl<TextBox>("ProjectGuidBox"));
            Assert.NotNull(dialog.FindControl<CheckBox>("UnpackResourcesCheck"));
            Assert.NotNull(dialog.FindControl<CheckBox>("CreateResXCheck"));
            Assert.NotNull(dialog.FindControl<CheckBox>("DecompileXamlCheck"));
            Assert.NotNull(dialog.FindControl<CheckBox>("UseSdkStyleCheck"));
            Assert.NotNull(dialog.FindControl<CheckBox>("OpenProjectCheck"));
            Assert.NotNull(dialog.FindControl<ProgressBar>("ProgressBar"));
            CapturePng(dialog, "export-dialog-invalid");

            var originalGuid = vm.ProjectGuidText;
            Assert.True(Guid.TryParse(originalGuid, out _));
            vm.Directory = sourceDir;
            vm.ProjectGuidText = "not-a-guid";
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.HasError);
            Assert.Equal("Invalid GUID", vm.ProjectGuidError);
            Assert.False(exportButton.IsEnabled);

            vm.ProjectGuidText = Guid.NewGuid().ToString();
            vm.SolutionFilename = "";
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.HasError);
            Assert.Equal("Missing filename", vm.SolutionFilenameError);
            Assert.False(exportButton.IsEnabled);
            vm.CreateSolution = false;
            Assert.False(vm.HasError);
            Assert.True(vm.CanExport);
            Dispatcher.UIThread.RunJobs();
            Assert.True(exportButton.IsEnabled);
            vm.CreateSolution = true;
            vm.SolutionFilename = "Custom.sln";
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.HasError);
            Assert.True(exportButton.IsEnabled);

            vm.GenerateNewProjectGuid();
            Assert.NotEqual(originalGuid, vm.ProjectGuidText);
            Assert.True(Guid.TryParse(vm.ProjectGuidText, out _));
            CapturePng(dialog, "export-dialog-valid");
            ThemeManager.Apply(ThemeKind.Light);
            ForceRender(dialog);
            CapturePng(dialog, "export-dialog-light");
            ThemeManager.Apply(ThemeKind.Dark);
            ForceRender(dialog);

            dialogs.NextFolder = pickedDir;
            await vm.PickDestDirAsync();
            Assert.Equal(pickedDir, vm.Directory);

            vm.UnpackResources = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.CanCreateResX);
            Assert.False(vm.CanDecompileXaml);
            vm.UnpackResources = true;
            Assert.True(vm.CanCreateResX);

            var vmWithBaml = new ExportToProjectViewModel(
                [assembly],
                dialogs,
                bamlCallback: (asm, resource, entry, data, ct) => ProjectExportBamlResult.Ok("<UserControl/>"));
            Assert.True(vmWithBaml.UnpackResources);
            Assert.True(vmWithBaml.CanDecompileXaml);
            Assert.True(vmWithBaml.DecompileXaml);

            var vmMulti = new ExportToProjectViewModel([assembly, assembly], dialogs);
            Assert.Equal("2 files will be decompiled.", vmMulti.FilesToExportMessage);

            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            TryDelete(sourceDir);
            TryDelete(pickedDir);
        }
    }

    [AvaloniaFact]
    public async Task ExportDialog_RealExport_CleanResultAutoClosesAndCreatesProject()
    {
        ApplyDarkTheme();
        var target = CreateTempDir("dnspy-export-dialog-real");
        try
        {
            var assembly = LoadSample(out var workspace);
            using var workspaceScope = workspace;
            var vm = new ExportToProjectViewModel([assembly]);
            vm.Directory = target;
            vm.SolutionFilename = "DialogExport.sln";
            vm.UseSdkStyleProjectFormat = true;
            vm.DecompileXaml = false;
            var dialog = new ExportToProjectDialog(vm);
            dialog.Show();
            ForceRender(dialog);

            var result = await dialog.ExportAsync();
            Dispatcher.UIThread.RunJobs();

            Assert.NotNull(result);
            Assert.True(result!.Success, string.Join(Environment.NewLine, result.Errors));
            Assert.Empty(result.Errors);
            Assert.Empty(result.Warnings);
            Assert.NotNull(result.SolutionFile);
            Assert.True(File.Exists(result.SolutionFile));
            Assert.True(File.Exists(result.ProjectFile));
            Assert.True(vm.IsComplete);
            Assert.True(vm.ShouldAutoClose);
            Assert.False(dialog.IsVisible);
            Assert.Empty(vm.ErrorLog);
            Assert.False(vm.ExportErrors);
            Assert.False(vm.ExportWarnings);
        }
        finally
        {
            TryDelete(target);
        }
    }

    [AvaloniaFact]
    public async Task ExportDialog_ErrorsWarnings_KeepDialogOpen_AndProgressUpdates()
    {
        ApplyDarkTheme();
        var target = CreateTempDir("dnspy-export-dialog-fake");
        try
        {
            var assembly = LoadSample(out var workspace);
            using var workspaceScope = workspace;

            // Error log keeps the dialog open.
            var errorVm = new ExportToProjectViewModel(
                [assembly],
                exportAsync: (assemblies, options, progress, ct) => Task.FromResult(
                    CreateExportResult(target, null, errors: ["boom error"])));
            errorVm.Directory = target;
            errorVm.CreateSolution = false;
            var errorDialog = new ExportToProjectDialog(errorVm);
            errorDialog.Show();
            var errorResult = await errorDialog.ExportAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(errorResult);
            Assert.True(errorDialog.IsVisible);
            Assert.True(errorVm.IsComplete);
            Assert.True(errorVm.ExportErrors);
            Assert.Contains("boom error", errorVm.ErrorLog);
            Assert.False(errorVm.CanExport);
            var errorBox = errorDialog.FindControl<TextBox>("ErrorLogBox");
            Assert.NotNull(errorBox);
            Assert.True(errorBox!.IsVisible);
            var closeButton = errorDialog.FindControl<Button>("CloseButton");
            Assert.NotNull(closeButton);
            Assert.True(closeButton!.IsVisible);
            CapturePng(errorDialog, "export-dialog-errors");
            errorDialog.Close();
            Dispatcher.UIThread.RunJobs();

            // Warnings keep the dialog open too.
            var warnVm = new ExportToProjectViewModel(
                [assembly],
                exportAsync: (assemblies, options, progress, ct) => Task.FromResult(
                    CreateExportResult(target, null, warnings: ["baml warning"])));
            warnVm.Directory = target;
            warnVm.CreateSolution = false;
            var warnDialog = new ExportToProjectDialog(warnVm);
            warnDialog.Show();
            var warnResult = await warnDialog.ExportAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(warnResult);
            Assert.True(warnDialog.IsVisible);
            Assert.True(warnVm.IsComplete);
            Assert.True(warnVm.ExportWarnings);
            Assert.Contains("baml warning", warnVm.WarningLog);
            Assert.False(warnVm.ShouldAutoClose);
            var warningBox = warnDialog.FindControl<TextBox>("WarningLogBox");
            Assert.NotNull(warningBox);
            Assert.True(warningBox!.IsVisible);
            CapturePng(warnDialog, "export-dialog-warnings");
            warnDialog.Close();
            Dispatcher.UIThread.RunJobs();

            // Clean completion closes the dialog, reports progress, and opens the generated file.
            var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            string? openedFile = null;
            var solutionPath = Path.Combine(target, "Done.sln");
            var cleanVm = new ExportToProjectViewModel(
                [assembly],
                exportAsync: async (assemblies, options, progress, ct) =>
                {
                    progress?.Report(new ProjectExportProgress(1, 3, "file1.cs"));
                    await gate.Task;
                    progress?.Report(new ProjectExportProgress(3, 3, null));
                    return CreateExportResult(target, solutionPath);
                },
                openProject: path => openedFile = path);
            cleanVm.Directory = target;
            cleanVm.CreateSolution = true;
            cleanVm.SolutionFilename = "Done.sln";
            cleanVm.OpenProject = true;
            var cleanDialog = new ExportToProjectDialog(cleanVm);
            cleanDialog.Show();
            ForceRender(cleanDialog);

            var exportTask = cleanDialog.ExportAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.True(cleanVm.IsExporting);
            Assert.False(cleanVm.CanEditSettings);
            var progressBar = cleanDialog.FindControl<ProgressBar>("ProgressBar");
            Assert.NotNull(progressBar);
            Assert.True(progressBar!.IsVisible);
            Assert.True(cleanVm.TotalProgress >= 1);
            Assert.Equal(3, cleanVm.ProgressMaximum);
            Assert.Equal("file1.cs", cleanVm.CurrentItem);
            CapturePng(cleanDialog, "export-dialog-exporting");

            gate.SetResult(true);
            var cleanResult = await exportTask;
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(cleanResult);
            Assert.False(cleanDialog.IsVisible);
            Assert.Equal(3, cleanVm.TotalProgress);
            Assert.Equal(solutionPath, openedFile);
            Assert.False(cleanVm.HasError);
        }
        finally
        {
            TryDelete(target);
        }
    }

    [AvaloniaFact]
    public async Task SaveModuleDialog_Tabs_Validation_Reset_AndRender()
    {
        ApplyDarkTheme();
        var tempDir = CreateTempDir("dnspy-save-dialog");
        try
        {
            var assembly = LoadSample(out var workspace);
            using var workspaceScope = workspace;
            var dialogs = new HeadlessDialogService();
            var dialog = new SaveModuleDialog(assembly, dialogs);
            dialog.Show();
            ForceRender(dialog);
            var vm = dialog.ViewModel!;
            var tabs = dialog.FindControl<TabControl>("Tabs");
            Assert.NotNull(tabs);
            var okButton = dialog.FindControl<Button>("OkButton");
            Assert.NotNull(okButton);

            Assert.Equal("Save Module", dialog.Title);
            Assert.Equal(assembly.Path, vm.FileName);
            Assert.Equal(assembly.Path, vm.OriginalFileName);
            Assert.True(vm.CanWritePdb);
            Assert.True(vm.WritePdb);
            Assert.True(vm.ShareMethodBodies);
            Assert.True(vm.CanSaveMixedModeModule);
            Assert.Equal(ModuleKind.Dll, vm.ModuleKind);
            Assert.Equal(2, vm.ModuleKindIndex);
            Assert.Equal("dll", vm.Extension);
            Assert.True(vm.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveAll));
            Assert.False(vm.HasError);
            Assert.True(okButton!.IsEnabled);
            Assert.Equal(5, tabs!.ItemCount);

            for (var i = 0; i < 5; i++)
            {
                tabs.SelectedIndex = i;
                ForceRender(dialog);
                CapturePng(dialog, $"save-module-dialog-tab{i}");
            }
            tabs.SelectedIndex = 0;
            ForceRender(dialog);

            vm.FileName = "";
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.HasError);
            Assert.Equal("Missing filename", vm.FileNameError);
            Assert.False(vm.CanSave);
            Assert.False(okButton.IsEnabled);
            CapturePng(dialog, "save-module-dialog-invalid");

            vm.FileName = tempDir;
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.HasError);
            Assert.Contains("directory", vm.FileNameError!, StringComparison.OrdinalIgnoreCase);

            var targetPath = Path.Combine(tempDir, "saved.dll");
            vm.FileName = targetPath;
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.HasError, vm.ErrorMessage);
            Assert.True(okButton.IsEnabled);

            // Numeric fields validate live and accept decimal/hex/empty.
            vm.PEHeadersOptions.TimeDateStamp.StringValue = "xyz";
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.PEHeadersOptions.TimeDateStamp.HasError);
            Assert.True(vm.HasError);
            Assert.False(okButton.IsEnabled);
            vm.PEHeadersOptions.TimeDateStamp.StringValue = "0x10";
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.HasError);
            Assert.Equal(16u, vm.PEHeadersOptions.TimeDateStamp.Value);
            Assert.True(okButton.IsEnabled);
            vm.PEHeadersOptions.TimeDateStamp.StringValue = "";
            Assert.Null(vm.PEHeadersOptions.TimeDateStamp.Value);

            vm.MetadataOptions.MetadataHeaderOptions.VersionString = new string('x', 300);
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.HasError);
            Assert.True(vm.MetadataOptions.MetadataHeaderOptions.HasVersionStringError);
            vm.MetadataOptions.MetadataHeaderOptions.VersionString = "v4.0.30319";
            Assert.False(vm.HasError);

            vm.Cor20HeaderOptions.MajorRuntimeVersion.StringValue = "999999";
            Dispatcher.UIThread.RunJobs();
            Assert.True(vm.HasError);
            vm.Cor20HeaderOptions.MajorRuntimeVersion.StringValue = "2";
            Assert.False(vm.HasError);

            // Metadata flags tri-state behavior.
            vm.MetadataOptions.PreserveRids = false;
            Assert.False(vm.MetadataOptions.PreserveTypeRefRids);
            Assert.False(vm.MetadataOptions.PreserveMethodSpecRids);
            vm.MetadataOptions.PreserveMethodSpecRids = true;
            Assert.Null(vm.MetadataOptions.PreserveRids);
            vm.MetadataOptions.PreserveRids = true;
            Assert.True(vm.MetadataOptions.PreserveTypeRefRids);
            Assert.True(vm.MetadataOptions.PreserveMethodSpecRids);
            vm.MetadataOptions.PreserveAllHeapOffsets = false;
            Assert.False(vm.MetadataOptions.PreserveStringsOffsets);
            vm.MetadataOptions.PreserveBlobOffsets = true;
            Assert.Null(vm.MetadataOptions.PreserveAllHeapOffsets);

            // ModuleKind updates Subsystem and Characteristics Dll flag.
            vm.ModuleKindIndex = 1; // Windows
            Assert.Equal(0, vm.PEHeadersOptions.SubsystemIndex);
            Assert.False(vm.PEHeadersOptions.Dll);
            vm.ModuleKindIndex = 2; // Dll
            Assert.Equal(1, vm.PEHeadersOptions.SubsystemIndex);
            Assert.True(vm.PEHeadersOptions.Dll);

            // Reset restores defaults and filename.
            vm.FileName = Path.Combine(tempDir, "changed.dll");
            vm.PEHeadersOptions.TimeDateStamp.StringValue = "42";
            vm.MetadataOptions.PreserveRids = false;
            vm.MetadataOptions.PreserveAllHeapOffsets = false;
            vm.MetadataOptions.MetadataHeaderOptions.VersionString = "custom";
            vm.ModuleKindIndex = 1;
            vm.ShareMethodBodies = false;
            Dispatcher.UIThread.RunJobs();
            var resetButton = dialog.FindControl<Button>("ResetButton");
            Assert.NotNull(resetButton);
            resetButton!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(assembly.Path, vm.FileName);
            Assert.True(vm.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveAll));
            Assert.True(vm.MetadataOptions.PreserveTypeRefRids);
            Assert.True(vm.MetadataOptions.PreserveAllHeapOffsets);
            Assert.Equal(2, vm.ModuleKindIndex);
            Assert.True(vm.ShareMethodBodies);
            Assert.False(vm.HasError, vm.ErrorMessage);
            Assert.Equal("v4.0.30319", vm.MetadataOptions.MetadataHeaderOptions.VersionString);

            dialog.Close();
            Dispatcher.UIThread.RunJobs();

            // PDB unavailable state is disabled with a note.
            var noSymbols = LoadSample(out var noSymbolsWorkspace, loadSymbols: false);
            using var noSymbolsScope = noSymbolsWorkspace;
            var noPdbDialog = new SaveModuleDialog(noSymbols);
            noPdbDialog.Show();
            ForceRender(noPdbDialog);
            var noPdbVm = noPdbDialog.ViewModel!;
            Assert.False(noPdbVm.CanWritePdb);
            Assert.True(noPdbVm.IsPdbUnavailable);
            Assert.False(noPdbVm.WritePdb);
            var pdbCheck = noPdbDialog.FindControl<CheckBox>("WritePdbCheck");
            Assert.NotNull(pdbCheck);
            Assert.False(pdbCheck!.IsEnabled);
            noPdbDialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            TryDelete(tempDir);
        }
    }

    [AvaloniaFact]
    public async Task SaveModuleDialog_CallbackReceivesOptions_AndDirectSaveRoundTrips()
    {
        ApplyDarkTheme();
        var tempDir = CreateTempDir("dnspy-save-dialog-callback");
        var sourceDir = CreateTempDir("dnspy-save-dialog-source");
        try
        {
            var assembly = LoadSample(out var workspace);
            using var workspaceScope = workspace;
            string? capturedPath = null;
            ModuleSaveOptions? capturedOptions = null;
            var callbackDialog = new SaveModuleDialog(
                assembly,
                saveAsync: (asm, path, options) =>
                {
                    capturedPath = path;
                    capturedOptions = options;
                    return Task.FromResult(true);
                });
            callbackDialog.Show();
            ForceRender(callbackDialog);
            var vm = callbackDialog.ViewModel!;
            var targetPath = Path.Combine(tempDir, "callback.dll");
            vm.FileName = targetPath;
            vm.PEHeadersOptions.TimeDateStamp.StringValue = "305419896"; // 0x12345678
            vm.PEHeadersOptions.SubsystemIndex = 0; // WindowsGui
            vm.MetadataOptions.MetadataHeaderOptions.Signature.StringValue = "0x424A5342";
            vm.Cor20HeaderOptions.TrackDebugData = true;
            Dispatcher.UIThread.RunJobs();
            Assert.False(vm.HasError, vm.ErrorMessage);

            var ok = await callbackDialog.SaveAsync();
            Dispatcher.UIThread.RunJobs();
            Assert.True(ok);
            Assert.True(callbackDialog.Saved);
            Assert.False(callbackDialog.IsVisible);
            Assert.Equal(Path.GetFullPath(targetPath), capturedPath);
            Assert.NotNull(capturedOptions);
            Assert.Equal(0x12345678u, capturedOptions!.PEHeadersOptions.TimeDateStamp);
            Assert.Equal(dnlib.PE.Subsystem.WindowsGui, capturedOptions.PEHeadersOptions.Subsystem);
            Assert.Equal(0x424A5342u, capturedOptions.MetadataOptions.MetadataHeaderOptions.Signature);
            Assert.True(capturedOptions.Cor20HeaderOptions.Flags!.Value.HasFlag(dnlib.DotNet.MD.ComImageFlags.TrackDebugData));
            Assert.True(capturedOptions.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveAll));
            Assert.True(capturedOptions.MetadataOptions.Flags.HasFlag(MetadataFlags.PreserveRids));

            // Failing callback keeps the dialog open and shows the error.
            SaveModuleViewModel? failDialogVm = null;
            var failDialog = new SaveModuleDialog(
                assembly,
                saveAsync: (asm, path, options) =>
                {
                    failDialogVm!.SetError("custom save failure");
                    return Task.FromResult(false);
                });
            failDialogVm = failDialog.ViewModel;
            failDialog.Show();
            failDialogVm!.FileName = Path.Combine(tempDir, "fail.dll");
            Assert.False(await failDialog.SaveAsync());
            Dispatcher.UIThread.RunJobs();
            Assert.True(failDialog.IsVisible);
            Assert.False(failDialog.Saved);
            Assert.Contains("custom save failure", failDialogVm.DisplayError!);
            failDialog.Close();
            Dispatcher.UIThread.RunJobs();

            // Direct fallback path writes a real module with the chosen options.
            var sourceCopy = Path.Combine(sourceDir, "DnSpy.SampleLibrary.dll");
            File.Copy(SamplePath, sourceCopy, overwrite: true);
            var pdb = Path.ChangeExtension(SamplePath, ".pdb");
            if (File.Exists(pdb))
                File.Copy(pdb, Path.ChangeExtension(sourceCopy, ".pdb"), overwrite: true);
            var directWorkspace = new AssemblyWorkspace();
            try
            {
                var directAssembly = directWorkspace.LoadAssembly(sourceCopy);
                var directDialog = new SaveModuleDialog(directAssembly);
                directDialog.Show();
                var directVm = directDialog.ViewModel!;
                var directTarget = Path.Combine(tempDir, "direct.dll");
                // Pre-create target to check optional backup creation.
                File.Copy(sourceCopy, directTarget);
                directVm.FileName = directTarget;
                directVm.CreateBackup = true;
                directVm.WritePdb = false;
                directVm.PEHeadersOptions.TimeDateStamp.StringValue = "12345";
                directVm.PEHeadersOptions.SubsystemIndex = 0; // WindowsGui
                ForceRender(directDialog);
                var directOk = await directDialog.SaveAsync();
                Dispatcher.UIThread.RunJobs();
                Assert.True(directOk, directVm.DisplayError);
                Assert.True(File.Exists(directTarget));
                Assert.True(File.Exists(directTarget + ".bak"));
                using (var stream = File.OpenRead(directTarget))
                using (var pe = new PEReader(stream))
                {
                    Assert.Equal(System.Reflection.PortableExecutable.Subsystem.WindowsGui, pe.PEHeaders.PEHeader!.Subsystem);
                    Assert.Equal(12345, pe.PEHeaders.CoffHeader.TimeDateStamp);
                }
                using var reloaded = ModuleDefMD.Load(directTarget);
                Assert.Contains(reloaded.Types, t => t.FullName == "DnSpy.SampleLibrary.TaskBoard");
            }
            finally
            {
                directWorkspace.Dispose();
            }
        }
        finally
        {
            TryDelete(tempDir);
            TryDelete(sourceDir);
        }
    }


    [AvaloniaFact]
    public async Task ExportDialog_WiresWorkspacePreferencesThreadsAndPersistsProjectVersion()
    {
        ApplyDarkTheme();
        var profile = CreateTempDir("dnspy-export-profile");
        var target = CreateTempDir("dnspy-export-parity");
        try
        {
            var settingsService = new SettingsService(profile);
            settingsService.Load();
            settingsService.Current.ExportToProjectVersion = nameof(ProjectVersion.VS2019);
            settingsService.Save();
            var main = new MainWindowViewModel(settingsService, new HeadlessDialogService(), suppressStartupRestore: true);
            try
            {
                var assembly = main.Workspace.LoadAssembly(SamplePath);
                var prefs = main.Workspace.Decompiler.Preferences;
                prefs.ShowTokenAndRvaComments = false;
                prefs.IndentationString = "  ";
                prefs.HexadecimalNumbers = true;
                var vm = main.CreateExportToProjectViewModel(assembly);
                Assert.Equal(ProjectVersion.VS2019, vm.ProjectVersion);
                Assert.Same(prefs, vm.Preferences);
                Assert.True(vm.NumberOfThreads >= 1);

                var options = vm.BuildOptions();
                Assert.Same(prefs, options.Preferences);
                Assert.Equal(vm.NumberOfThreads, options.NumberOfThreads);
                vm.NumberOfThreads = 3;
                Assert.Equal(3, vm.BuildOptions().NumberOfThreads);

                vm.ProjectVersion = ProjectVersion.VS2022;
                vm.Directory = target;
                vm.SolutionFilename = "Prefs.sln";
                vm.UseSdkStyleProjectFormat = true;
                vm.DecompileXaml = false;
                var result = await vm.ExportAsync();
                Assert.NotNull(result);
                Assert.True(result!.Success, string.Join(Environment.NewLine, result.Errors));
                Assert.Empty(result.Errors);

                Assert.Equal(nameof(ProjectVersion.VS2022), settingsService.Current.ExportToProjectVersion);
                var reloaded = new SettingsService(profile).Load();
                Assert.Equal(nameof(ProjectVersion.VS2022), reloaded.ExportToProjectVersion);
                Assert.Contains("VisualStudioVersion = 17.0.31903.59", File.ReadAllText(result.SolutionFile!));
                var taskBoard = File.ReadAllText(Path.Combine(result.ProjectDirectory,
                    result.Files.First(f => f.EndsWith("TaskBoard.cs", StringComparison.OrdinalIgnoreCase))));
                Assert.DoesNotContain("// Token: 0x", taskBoard);
                Assert.Contains("\n  public", taskBoard);
                Assert.Contains("0x64", taskBoard);

                settingsService.Current.ExportToProjectVersion = "bogus";
                settingsService.Current.Normalize();
                Assert.Equal(nameof(ProjectVersion.VS2010), settingsService.Current.ExportToProjectVersion);
            }
            finally
            {
                main.Workspace.Dispose();
            }
        }
        finally
        {
            TryDelete(profile);
            TryDelete(target);
        }
    }

    [AvaloniaFact]
    public async Task SaveModuleDialog_PickFile_UpdatesFileName()
    {
        ApplyDarkTheme();
        var tempDir = CreateTempDir("dnspy-save-dialog-pick");
        try
        {
            var assembly = LoadSample(out var workspace);
            using var workspaceScope = workspace;
            var picked = Path.Combine(tempDir, "picked-module.dll");
            var dialogs = new HeadlessDialogService { NextSaveFile = picked };
            var dialog = new SaveModuleDialog(assembly, dialogs);
            dialog.Show();
            ForceRender(dialog);
            var vm = dialog.ViewModel!;
            await vm.PickFileNameAsync();
            Assert.Equal(picked, vm.FileName);
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
        finally
        {
            TryDelete(tempDir);
        }
    }
}
