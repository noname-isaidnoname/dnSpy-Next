namespace DnSpy.App.Services;

/// <summary>Platform dialogs used by the main view model. The window supplies the implementation.</summary>
public interface IFileDialogService
{
    Task<string[]?> OpenAssembliesAsync();
    Task<string[]?> PickFilesAsync(string title);
    Task<string?> PickFolderAsync(string title, string? suggestedDirectory = null);
    Task<string?> PickSaveFileAsync(string title, string suggestedFileName, string extension);
    Task<string?> PromptAsync(string title, string message, string initialValue = "", string? placeholder = null);
    Task ShowMessageAsync(string title, string message, bool isError = false);
    Task<bool> ConfirmAsync(string title, string message);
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
}
