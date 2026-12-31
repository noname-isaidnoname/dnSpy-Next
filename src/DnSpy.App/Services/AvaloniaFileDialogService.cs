using Avalonia.Controls;
using Avalonia.Platform.Storage;
using DnSpy.App.Views;

namespace DnSpy.App.Services;

/// <summary>File/folder pickers and message dialogs backed by Avalonia's StorageProvider.</summary>
public sealed class AvaloniaFileDialogService : IFileDialogService
{
    private readonly Window _owner;

    public AvaloniaFileDialogService(Window owner)
    {
        _owner = owner;
    }

    public async Task<string[]?> OpenAssembliesAsync()
    {
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = Localization.T("Open Assembly"),
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType(Localization.T("Assemblies (*.dll, *.exe, *.winmd)"))
                {
                    Patterns = ["*.dll", "*.exe", "*.winmd"],
                },
                FilePickerFileTypes.All,
            ],
        });
        if (files.Count == 0)
            return null;
        var result = new List<string>();
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                result.Add(path);
        }
        return result.Count == 0 ? null : result.ToArray();
    }

    public async Task<string[]?> PickFilesAsync(string title)
    {
        var files = await _owner.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = true,
            FileTypeFilter = [FilePickerFileTypes.All],
        });
        if (files.Count == 0)
            return null;
        var result = new List<string>();
        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrEmpty(path))
                result.Add(path);
        }
        return result.Count == 0 ? null : result.ToArray();
    }

    public async Task<string?> PickFolderAsync(string title, string? suggestedDirectory = null)
    {
        IStorageFolder? start = null;
        if (!string.IsNullOrEmpty(suggestedDirectory) && Directory.Exists(suggestedDirectory))
            start = await _owner.StorageProvider.TryGetFolderFromPathAsync(suggestedDirectory);
        var folders = await _owner.StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            SuggestedStartLocation = start,
        });
        if (folders.Count == 0)
            return null;
        return folders[0].TryGetLocalPath();
    }

    public async Task<string?> PickSaveFileAsync(string title, string suggestedFileName, string extension)
    {
        var file = await _owner.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = title,
            SuggestedFileName = suggestedFileName,
            DefaultExtension = extension.TrimStart('.'),
            FileTypeChoices =
            [
                new FilePickerFileType(string.Format(Localization.T("{0} file"), extension.TrimStart('.').ToUpperInvariant())) { Patterns = [$"*.{extension.TrimStart('.')}"] },
            ],
        });
        return file?.TryGetLocalPath();
    }

    public async Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null)
    {
        var dialog = new InputDialog(title, message, initialValue, placeholder);
        if (_owner.IsVisible)
            return await dialog.ShowDialog<string?>(_owner);
        dialog.Show();
        return null;
    }

    public async Task ShowMessageAsync(string title, string message, bool isError = false)
    {
        var dialog = new MessageDialog(title, message, isError);
        if (_owner.IsVisible)
            await dialog.ShowDialog(_owner);
        else
            dialog.Show();
    }

    public async Task<bool> ConfirmAsync(string title, string message)
    {
        var dialog = new ConfirmDialog(title, message);
        if (_owner.IsVisible)
            return await dialog.ShowDialog<bool>(_owner);
        dialog.Show();
        return false;
    }

    public async Task<UnsavedChangesAction> AskSaveChangesAsync(string title, string message)
    {
        var dialog = new UnsavedChangesDialog(title, message);
        if (_owner.IsVisible)
            return await dialog.ShowDialog<UnsavedChangesAction>(_owner);
        dialog.Show();
        return UnsavedChangesAction.Cancel;
    }

    public async Task<dnSpy.Contracts.App.MsgBoxButton> ShowMessageBoxAsync(string title, string message, dnSpy.Contracts.App.MsgBoxButton buttons)
    {
        var dialog = new ChoiceMessageDialog(title, message, buttons);
        if (_owner.IsVisible)
            return await dialog.ShowDialog<dnSpy.Contracts.App.MsgBoxButton>(_owner);
        dialog.Show();
        return dialog.DefaultButton;
    }

    public async Task<string?> PromptValidatedAsync(string title, string message, string initialValue, Func<string, string?>? verifier)
    {
        var dialog = new InputDialog(title, message, initialValue, null, verifier);
        if (_owner.IsVisible)
            return await dialog.ShowDialog<string?>(_owner);
        dialog.Show();
        return null;
    }
}
