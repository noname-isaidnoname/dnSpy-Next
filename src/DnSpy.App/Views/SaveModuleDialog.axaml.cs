using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>
/// Baseline-style Save Module dialog with Main / MD Writer Options / Metadata / Cor20 / PE tabs.
/// Shown non-modally (Show/ShowDialog) and testable through the public ViewModel and SaveAsync.
/// </summary>
public partial class SaveModuleDialog : Window
{
    private readonly LoadedAssembly? _assembly;
    private bool _saving;

    public SaveModuleDialog()
    {
        InitializeComponent();
    }

    public SaveModuleDialog(
        LoadedAssembly assembly,
        IFileDialogService? dialogs = null,
        Func<LoadedAssembly, string, ModuleSaveOptions, Task<bool>>? saveAsync = null)
        : this()
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        SaveHandler = saveAsync;
        ViewModel = new SaveModuleViewModel(assembly, dialogs);
        DataContext = ViewModel;
        Title = Localization.T("Save Module");
        Opened += (_, _) =>
        {
            FileNameBox?.Focus();
            FileNameBox?.SelectAll();
        };
    }

    public SaveModuleDialog(LoadedAssembly assembly, ModuleSaveOptions options, IFileDialogService? dialogs = null, bool optionsOnly = true)
        : this()
    {
        _assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
        ViewModel = new SaveModuleViewModel(assembly, dialogs, options);
        DataContext = ViewModel;
        OptionsOnly = optionsOnly;
        Title = optionsOnly ? Localization.T("Save Module Options") : Localization.T("Save Module");
        Opened += (_, _) =>
        {
            FileNameBox?.Focus();
            FileNameBox?.SelectAll();
        };
    }

    public SaveModuleViewModel? ViewModel { get; }
    public LoadedAssembly? Assembly => _assembly;
    public bool Saved { get; private set; }
    public bool OptionsOnly { get; private set; }
    public ModuleSaveOptions? ResultOptions { get; private set; }

    /// <summary>
    /// Optional save callback supplied by the main window. When null the dialog falls back to
    /// <see cref="AssemblyEditor.SaveAs(LoadedAssembly, string, ModuleSaveOptions?)"/>.
    /// </summary>
    public Func<LoadedAssembly, string, ModuleSaveOptions, Task<bool>>? SaveHandler { get; set; }

    /// <summary>Validates the options, optionally creates a .bak backup and saves the module.</summary>
    public async Task<bool> SaveAsync()
    {
        if (_saving || ViewModel is null || _assembly is null)
            return false;
        if (OptionsOnly)
            return await CommitOptionsAsync();
        if (ViewModel.HasError)
            return false;

        var text = (ViewModel.FileName ?? string.Empty).Trim();
        if (text.Length == 0)
        {
            ViewModel.SetError(Localization.T("Missing filename"));
            return false;
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(text);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ViewModel.SetError(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Invalid filename: {0}"), ex.Message));
            return false;
        }
        if (Directory.Exists(fullPath))
        {
            ViewModel.SetError(Localization.T("Filename points to a directory."));
            return false;
        }

        ViewModel.ClearError();
        _saving = true;
        try
        {
            if (ViewModel.CreateBackup && File.Exists(fullPath))
            {
                try
                {
                    File.Copy(fullPath, fullPath + ".bak", overwrite: true);
                }
                catch (Exception ex)
                {
                    ViewModel.SetError(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Could not create backup: {0}"), ex.Message));
                    return false;
                }
            }

            var options = ViewModel.CreateOptions();
            options.FileName = fullPath;
            options.OriginalFileName = ViewModel.OriginalFileName;

            bool ok;
            if (SaveHandler is not null)
            {
                ok = await SaveHandler(_assembly, fullPath, options);
                if (!ok && string.IsNullOrEmpty(ViewModel.DisplayError))
                    ViewModel.SetError(Localization.T("Save failed."));
            }
            else
            {
                try
                {
                    await Task.Run(() => new AssemblyEditor().SaveAs(_assembly, fullPath, options));
                    ok = true;
                }
                catch (Exception ex)
                {
                    ViewModel.SetError(ex.Message);
                    ok = false;
                }
            }

            if (!ok)
                return false;

            ViewModel.ClearError();
            Saved = true;
            if (IsVisible)
                Close(true);
            return true;
        }
        finally
        {
            _saving = false;
        }
    }

    /// <summary>Validates and returns the edited options without writing the module (Options... button).</summary>
    public Task<bool> CommitOptionsAsync()
    {
        if (ViewModel is null || _assembly is null || ViewModel.HasError)
            return Task.FromResult(false);
        var options = ViewModel.CreateOptions();
        options.FileName = ViewModel.FileName.Trim();
        options.OriginalFileName = ViewModel.OriginalFileName;
        ResultOptions = options;
        Saved = true;
        if (IsVisible)
            Close(true);
        return Task.FromResult(true);
    }

    /// <summary>Sets the target file name and saves (test/automation convenience).</summary>
    public Task<bool> SaveAsync(string path)
    {
        if (ViewModel is null || string.IsNullOrWhiteSpace(path))
            return Task.FromResult(false);
        ViewModel.FileName = path;
        return SaveAsync();
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
            return;
        try
        {
            await ViewModel.PickFileNameAsync();
        }
        catch (Exception ex)
        {
            ViewModel.SetError(ex.Message);
        }
    }

    private async void Ok_Click(object? sender, RoutedEventArgs e) => await SaveAsync();

    private void Reset_Click(object? sender, RoutedEventArgs e) => ViewModel?.Reset();

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
