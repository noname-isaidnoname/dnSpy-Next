namespace DnSpy.App.Services;

/// <summary>Platform dialogs used by the main view model. The window supplies the implementation.</summary>
/// <summary>Result of the Save / Don't Save / Cancel prompt shown for modified documents.</summary>
public enum UnsavedChangesAction
{
    Save,
    DontSave,
    Cancel,
}

public interface IFileDialogService
{
    Task<string[]?> OpenAssembliesAsync();
    Task<string[]?> PickFilesAsync(string title);
    Task<string?> PickFolderAsync(string title, string? suggestedDirectory = null);
    Task<string?> PickSaveFileAsync(string title, string suggestedFileName, string extension);
    Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null);
    Task ShowMessageAsync(string title, string message, bool isError = false);
    Task<bool> ConfirmAsync(string title, string message);
    Task<UnsavedChangesAction> AskSaveChangesAsync(string title, string message);
    Task<dnSpy.Contracts.App.MsgBoxButton> ShowMessageBoxAsync(string title, string message, dnSpy.Contracts.App.MsgBoxButton buttons);
    Task<string?> PromptValidatedAsync(string title, string message, string initialValue, Func<string, string?>? verifier);
}

/// <summary>Null implementation used by headless unit tests and automation runs.</summary>
public sealed class HeadlessDialogService : IFileDialogService
{
    public string[]? NextOpenAssemblies { get; set; }
    public string[]? NextFiles { get; set; }
    public string? NextFolder { get; set; }
    public string? NextSaveFile { get; set; }
    public Queue<string?> PromptResponses { get; } = new();
    public string? NextPrompt { get; set; }
    public List<(string Title, string Message, bool IsError)> Messages { get; } = new();
    public List<(string Title, string Message)> ConfirmCalls { get; } = new();
    public bool ConfirmResult { get; set; } = true;
    public List<(string Title, string Message)> SaveChangesCalls { get; } = new();
    public Queue<UnsavedChangesAction> UnsavedChangesResponses { get; } = new();
    public UnsavedChangesAction UnsavedChangesResult { get; set; } = UnsavedChangesAction.DontSave;
    public List<(string Title, string Message, dnSpy.Contracts.App.MsgBoxButton Buttons)> MessageBoxCalls { get; } = new();
    public Queue<dnSpy.Contracts.App.MsgBoxButton> MessageBoxResponses { get; } = new();
    public dnSpy.Contracts.App.MsgBoxButton NextMessageBox { get; set; } = dnSpy.Contracts.App.MsgBoxButton.OK;
    public List<(string Title, string Message, string InitialValue, string? Verified)> ValidatedPromptCalls { get; } = new();

    public Task<string[]?> OpenAssembliesAsync() => Task.FromResult(NextOpenAssemblies);
    public Task<string[]?> PickFilesAsync(string title) => Task.FromResult(NextFiles);
    public Task<string?> PickFolderAsync(string title, string? suggestedDirectory = null) => Task.FromResult(NextFolder);
    public Task<string?> PickSaveFileAsync(string title, string suggestedFileName, string extension) => Task.FromResult(NextSaveFile);

    public Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null)
    {
        if (PromptResponses.Count > 0)
            return Task.FromResult(PromptResponses.Dequeue());
        return Task.FromResult(NextPrompt);
    }

    public Task ShowMessageAsync(string title, string message, bool isError = false)
    {
        Messages.Add((title, message, isError));
        return Task.CompletedTask;
    }

    public Task<bool> ConfirmAsync(string title, string message)
    {
        ConfirmCalls.Add((title, message));
        Messages.Add((title, message, false));
        return Task.FromResult(ConfirmResult);
    }

    public Task<UnsavedChangesAction> AskSaveChangesAsync(string title, string message)
    {
        SaveChangesCalls.Add((title, message));
        Messages.Add((title, message, false));
        if (UnsavedChangesResponses.Count > 0)
            return Task.FromResult(UnsavedChangesResponses.Dequeue());
        return Task.FromResult(UnsavedChangesResult);
    }

    public Task<dnSpy.Contracts.App.MsgBoxButton> ShowMessageBoxAsync(string title, string message, dnSpy.Contracts.App.MsgBoxButton buttons)
    {
        MessageBoxCalls.Add((title, message, buttons));
        Messages.Add((title, message, false));
        if (MessageBoxResponses.Count > 0)
            return Task.FromResult(MessageBoxResponses.Dequeue());
        return Task.FromResult(NextMessageBox);
    }

    public async Task<string?> PromptValidatedAsync(string title, string message, string initialValue, Func<string, string?>? verifier)
    {
        while (true)
        {
            var value = await PromptAsync(title, message, initialValue);
            var error = value is null ? "canceled" : verifier?.Invoke(value);
            ValidatedPromptCalls.Add((title, message, initialValue, error));
            if (value is null)
                return null;
            if (string.IsNullOrEmpty(error))
                return value;
            if (PromptResponses.Count == 0)
                return null;
            initialValue = value;
        }
    }
}
