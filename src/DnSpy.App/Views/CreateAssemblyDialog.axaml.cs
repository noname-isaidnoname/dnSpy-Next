using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

/// <summary>
/// Non-modal dialog used by File → Create Assembly… / Create NetModule…. Collects a simple name
/// and the output/virtual path, validates both live, then creates the module in memory through
/// <see cref="MainWindowViewModel"/>.
/// </summary>
public partial class CreateAssemblyDialog : Window
{
    private readonly MainWindowViewModel? _vm;
    private bool _creating;
    private bool _updating;
    private bool _pathEditedByUser;
    private string? _lastProgrammaticPath;

    public CreateAssemblyDialog()
    {
        InitializeComponent();
        KindName = "Assembly";
        FileExtension = ".dll";
    }

    public CreateAssemblyDialog(MainWindowViewModel vm, bool netModule)
        : this()
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        IsNetModule = netModule;
        KindName = netModule ? "NetModule" : "Assembly";
        FileExtension = netModule ? ".netmodule" : ".dll";
        Title = $"Create {KindName}";
        HeadingText.Text = $"Create {KindName}";
        NameBox.Text = netModule ? "NewModule" : "NewAssembly";
        SetPathProgrammatically(BuildDefaultPath(NameBox.Text));
        NameBox.TextChanged += NameBox_TextChanged;
        PathBox.TextChanged += PathBox_TextChanged;
        Opened += (_, _) =>
        {
            NameBox.Focus();
            NameBox.SelectAll();
        };
        UpdateValidation();
    }

    public bool IsNetModule { get; }
    public string KindName { get; }
    public string FileExtension { get; }
    public LoadedAssembly? Result { get; private set; }
    public bool Created => Result is not null;
    public string? ValidationError => ErrorText.IsVisible ? ErrorText.Text : null;
    public bool CanCreate => CreateButton.IsEnabled;

    public string NameText
    {
        get => NameBox.Text ?? "";
        set
        {
            _updating = true;
            NameBox.Text = value ?? "";
            if (!_pathEditedByUser)
                SetPathProgrammatically(BuildDefaultPath(NameBox.Text));
            _updating = false;
            UpdateValidation();
        }
    }

    public string PathText
    {
        get => PathBox.Text ?? "";
        set
        {
            SetPathProgrammatically(value);
            _pathEditedByUser = true;
            UpdateValidation();
        }
    }

    private void SetPathProgrammatically(string value)
    {
        _updating = true;
        _lastProgrammaticPath = value ?? "";
        PathBox.Text = value ?? "";
        _updating = false;
    }

    /// <summary>Validates the fields and creates the assembly/netmodule in memory. Closes on success.</summary>
    public async Task<bool> CreateAsync()
    {
        if (_creating || _vm is null)
            return false;
        if (!TryGetValidatedInput(out var name, out var fullPath))
            return false;
        _creating = true;
        CreateButton.IsEnabled = false;
        try
        {
            var assembly = IsNetModule
                ? await _vm.CreateNetModuleAsync(name, fullPath)
                : await _vm.CreateAssemblyAsync(name, fullPath);
            if (assembly is null)
            {
                ShowError(_vm.StatusMessage.Length > 0 ? _vm.StatusMessage : $"Failed to create {KindName}.");
                return false;
            }
            Result = assembly;
            if (IsVisible)
                Close(true);
            return true;
        }
        finally
        {
            _creating = false;
            if (IsVisible)
                UpdateValidation();
        }
    }

    public bool Validate() => TryGetValidatedInput(out _, out _);

    private void NameBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_updating)
            return;
        if (!_pathEditedByUser)
            SetPathProgrammatically(BuildDefaultPath(NameBox.Text ?? ""));
        UpdateValidation();
    }

    private void PathBox_TextChanged(object? sender, TextChangedEventArgs e)
    {
        if (_updating)
            return;
        if (string.Equals(PathBox.Text ?? "", _lastProgrammaticPath, StringComparison.Ordinal))
            return;
        _pathEditedByUser = true;
        UpdateValidation();
    }

    private void UpdateValidation()
    {
        var valid = TryGetValidatedInput(out _, out var fullPath);
        CreateButton.IsEnabled = valid && !_creating;
        if (valid)
        {
            InfoText.Text = File.Exists(fullPath)
                ? $"{fullPath} already exists; saving will overwrite it."
                : $"Virtual path: {fullPath} — the module stays in memory until you save it.";
        }
    }

    private bool TryGetValidatedInput(out string name, out string fullPath)
    {
        name = "";
        fullPath = "";
        string? error = null;
        try
        {
            name = AssemblyWorkspace.ValidateNewModuleName(NameBox.Text ?? "");
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
        }
        var pathText = (PathBox.Text ?? "").Trim();
        if (error is null)
        {
            if (pathText.Length == 0)
            {
                error = "Output path is required.";
            }
            else
            {
                try
                {
                    fullPath = Path.GetFullPath(pathText);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    error = $"Invalid output path: {ex.Message}";
                }
                if (error is null && Directory.Exists(fullPath))
                    error = "Output path points to an existing directory.";
                if (error is null && _vm?.Workspace.FindByPath(fullPath) is not null)
                    error = $"A module is already loaded from '{fullPath}'.";
            }
        }
        if (error is not null)
        {
            ShowError(error);
            InfoText.Text = "";
            return false;
        }
        ErrorText.IsVisible = false;
        return true;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.IsVisible = true;
    }

    private string BuildDefaultPath(string? name)
    {
        var simple = (name ?? "").Trim();
        if (simple.Length == 0)
            simple = IsNetModule ? "NewModule" : "NewAssembly";
        try
        {
            return Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), simple + FileExtension));
        }
        catch
        {
            return simple + FileExtension;
        }
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
            return;
        var name = (NameBox.Text ?? "").Trim();
        if (name.Length == 0)
            name = IsNetModule ? "NewModule" : "NewAssembly";
        var suggested = name + FileExtension;
        var picked = await _vm.Dialogs.PickSaveFileAsync($"Create {KindName}", suggested, FileExtension);
        if (!string.IsNullOrWhiteSpace(picked))
            PathText = picked;
    }

    private async void Create_Click(object? sender, RoutedEventArgs e) => await CreateAsync();

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
