using DnSpy.App.Services;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>Baseline-style Save Assembly dialog with target path, backup and in-place overwrite support.</summary>
public partial class SaveAssemblyDialog : Window
{
    private readonly MainWindowViewModel? _vm;
    private readonly LoadedAssembly? _assembly;
    private bool _saving;

    public SaveAssemblyDialog()
    {
        InitializeComponent();
    }

    public SaveAssemblyDialog(MainWindowViewModel vm, LoadedAssembly assembly) : this()
    {
        _vm = vm;
        _assembly = assembly;
        Title = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Save Assembly As — {0}"), assembly.Name);
        SubtitleText.Text = $"{assembly.DisplayName} — {assembly.FileName}";
        PathBox.Text = assembly.Path;
        var changes = new List<string>();
        if (assembly.IsDirty || assembly.HasInMemoryEdits)
            changes.Add(Localization.T("in-memory edits present"));
        if (changes.Count == 0)
            changes.Add(Localization.T("no pending changes (saves a copy of the loaded module)"));
        InfoText.Text = $"{assembly.Path}  ·  {string.Join(", ", changes)}";
        Opened += (_, _) =>
        {
            PathBox.Focus();
            PathBox.SelectAll();
        };
    }

    public void SetTargetPath(string path)
    {
        PathBox.Text = path;
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || _assembly is null)
            return;
        var picked = await _vm.Dialogs.PickSaveFileAsync(Localization.T("Save Assembly As"), _assembly.FileName, _assembly.IsExe ? ".exe" : ".dll");
        if (!string.IsNullOrWhiteSpace(picked))
            PathBox.Text = picked;
    }

    private void UseOriginal_Click(object? sender, RoutedEventArgs e)
    {
        if (_assembly is not null)
            PathBox.Text = _assembly.Path;
    }

    private async void Save_Click(object? sender, RoutedEventArgs e) => await SaveAsync();

    /// <summary>Validates the target, creates an optional backup and saves the assembly. Returns true when saved.</summary>
    public async Task<bool> SaveAsync()
    {
        if (_saving || _vm is null || _assembly is null)
            return false;
        var text = (PathBox.Text ?? "").Trim();
        if (text.Length == 0)
        {
            ShowError(Localization.T("Enter a target file path."));
            return false;
        }
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(text);
        }
        catch (Exception ex)
        {
            ShowError(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Invalid path: {0}"), ex.Message));
            return false;
        }
        if (Directory.Exists(fullPath))
        {
            ShowError(Localization.T("The target path is a directory. Enter a file name."));
            return false;
        }
        _saving = true;
        SaveButton.IsEnabled = false;
        ErrorText.IsVisible = false;
        try
        {
            if (BackupCheck.IsChecked == true && File.Exists(fullPath))
            {
                try
                {
                    File.Copy(fullPath, fullPath + ".bak", overwrite: true);
                }
                catch (Exception ex)
                {
                    ShowError(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Could not create backup: {0}"), ex.Message));
                    return false;
                }
            }
            var ok = await _vm.SaveAssemblyToPathAsync(_assembly, fullPath);
            if (ok)
            {
                Close(true);
                return true;
            }
            return false;
        }
        finally
        {
            _saving = false;
            SaveButton.IsEnabled = true;
        }
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
