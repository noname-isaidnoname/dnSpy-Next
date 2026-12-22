using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.Views;

/// <summary>
/// Non-modal dialog used by File → Create Assembly… / Create NetModule…. Collects the name,
/// output path and full baseline module/assembly options, validates them live, then creates the
/// module in memory through <see cref="MainWindowViewModel"/>.
/// </summary>
public partial class CreateAssemblyDialog : Window
{
    private readonly MainWindowViewModel? _vm;
    private bool _creating;
    private bool _updating;
    private bool _pathEditedByUser;
    private string? _lastProgrammaticPath;

    private static readonly string[] ClrVersions = ["1.0", "1.1", "2.0 - 3.5", "4.0 - 4.8"];
    private static readonly ClrVersion[] ClrVersionValues = [ClrVersion.CLR10, ClrVersion.CLR11, ClrVersion.CLR20, ClrVersion.CLR40];
    private static readonly string[] HashAlgorithms = ["None", "MD5", "SHA1"];
    private static readonly AssemblyHashAlgorithm[] HashAlgorithmValues =
    [
        AssemblyHashAlgorithm.None, AssemblyHashAlgorithm.MD5, AssemblyHashAlgorithm.SHA1,
    ];
    private static readonly string[] ProcessArchitectures = ["None", "MSIL", "x86", "IA64", "AMD64", "ARM", "ARM64", "NoPlatform"];
    private static readonly AssemblyAttributes[] ProcessArchitectureValues =
    [
        AssemblyAttributes.PA_None, AssemblyAttributes.PA_MSIL, AssemblyAttributes.PA_x86, AssemblyAttributes.PA_IA64,
        AssemblyAttributes.PA_AMD64, AssemblyAttributes.PA_ARM, AssemblyAttributes.PA_ARM64, AssemblyAttributes.PA_NoPlatform,
    ];
    private static readonly string[] ContentTypes = ["Default", "WindowsRuntime"];

    public CreateAssemblyDialog()
    {
        InitializeComponent();
        KindName = "Assembly";
        FileExtension = ".dll";
        ClrVersionBox.ItemsSource = ClrVersions;
        ClrVersionBox.SelectedIndex = 3;
        MvidBox.Text = Guid.NewGuid().ToString();
        ClrVersionBox.SelectionChanged += (_, _) => { UpdateValidation(); };
        MvidBox.TextChanged += (_, _) => { UpdateValidation(); };
        VersionBox.TextChanged += (_, _) => { UpdateValidation(); };
        CultureBox.TextChanged += (_, _) => { UpdateValidation(); };
        PublicKeyBox.TextChanged += (_, _) => { UpdateValidation(); };
        HashAlgorithmBox.ItemsSource = HashAlgorithms;
        HashAlgorithmBox.SelectedIndex = 2;
        ProcessArchitectureBox.ItemsSource = ProcessArchitectures;
        ProcessArchitectureBox.SelectedIndex = 0;
        ContentTypeBox.ItemsSource = ContentTypes;
        ContentTypeBox.SelectedIndex = 0;
        HashAlgorithmBox.SelectionChanged += (_, _) => { UpdateValidation(); };
        ProcessArchitectureBox.SelectionChanged += (_, _) => { UpdateValidation(); };
        ContentTypeBox.SelectionChanged += (_, _) => { UpdateValidation(); };
        RetargetableBox.IsCheckedChanged += (_, _) => UpdateValidation();
        PaSpecifiedBox.IsCheckedChanged += (_, _) => UpdateValidation();
        EnableJitTrackingBox.IsCheckedChanged += (_, _) => UpdateValidation();
        DisableJitOptimizerBox.IsCheckedChanged += (_, _) => UpdateValidation();
        CustomAttributesList.ItemsSource = CustomAttributes;
        DeclSecuritiesList.ItemsSource = DeclSecurities;
    }

    private void AddAttribute_Click(object? sender, RoutedEventArgs e)
    {
        CustomAttributes.Add(new CustomAttributeOptions { ConstructorType = "System.Runtime.CompilerServices.RuntimeCompatibilityAttribute" });
    }

    private void RemoveAttribute_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CustomAttributeOptions row })
            CustomAttributes.Remove(row);
    }

    private void AddDeclSec_Click(object? sender, RoutedEventArgs e)
    {
        DeclSecurities.Add(new DeclSecurityOptions
        {
            Action = SecurityAction.Demand,
            SecurityAttributes =
            {
                new SecurityAttributeOptions
                {
                    Type = "System.Security.Permissions.SecurityPermissionAttribute",
                    NamedArguments =
                    {
                        new CustomAttributeNamedArgumentOptions { IsField = false, Name = "Unrestricted", Type = "System.Boolean", Value = "true" },
                    },
                },
            },
        });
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
        AssemblyOptionsPanel.IsVisible = !netModule;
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

    public string MvidText
    {
        get => MvidBox.Text ?? "";
        set
        {
            _updating = true;
            MvidBox.Text = value ?? "";
            _updating = false;
            UpdateValidation();
        }
    }

    public Guid Mvid => Guid.TryParse((MvidText ?? "").Trim(), out var g) ? g : Guid.Empty;
    public int ClrVersionIndex
    {
        get => Math.Clamp(ClrVersionBox.SelectedIndex, 0, ClrVersionValues.Length - 1);
        set
        {
            _updating = true;
            ClrVersionBox.SelectedIndex = Math.Clamp(value, 0, ClrVersionValues.Length - 1);
            _updating = false;
            UpdateValidation();
        }
    }
    public ClrVersion ClrVersion => ClrVersionValues[ClrVersionIndex];
    public string VersionText { get => VersionBox.Text ?? ""; set { _updating = true; VersionBox.Text = value ?? ""; _updating = false; UpdateValidation(); } }
    public string CultureText { get => CultureBox.Text ?? ""; set { _updating = true; CultureBox.Text = value ?? ""; _updating = false; UpdateValidation(); } }
    public string PublicKeyText { get => PublicKeyBox.Text ?? ""; set { _updating = true; PublicKeyBox.Text = value ?? ""; _updating = false; UpdateValidation(); } }
    public int HashAlgorithmIndex
    {
        get => Math.Clamp(HashAlgorithmBox.SelectedIndex, 0, HashAlgorithmValues.Length - 1);
        set { _updating = true; HashAlgorithmBox.SelectedIndex = Math.Clamp(value, 0, HashAlgorithmValues.Length - 1); _updating = false; UpdateValidation(); }
    }
    public AssemblyHashAlgorithm HashAlgorithm => HashAlgorithmValues[HashAlgorithmIndex];
    public int ProcessArchitectureIndex
    {
        get => Math.Clamp(ProcessArchitectureBox.SelectedIndex, 0, ProcessArchitectureValues.Length - 1);
        set { _updating = true; ProcessArchitectureBox.SelectedIndex = Math.Clamp(value, 0, ProcessArchitectureValues.Length - 1); _updating = false; UpdateValidation(); }
    }
    public int ContentTypeIndex
    {
        get => Math.Clamp(ContentTypeBox.SelectedIndex, 0, ContentTypes.Length - 1);
        set { _updating = true; ContentTypeBox.SelectedIndex = Math.Clamp(value, 0, ContentTypes.Length - 1); _updating = false; UpdateValidation(); }
    }
    public bool AssemblyRetargetable { get => RetargetableBox.IsChecked == true; set => RetargetableBox.IsChecked = value; }
    public bool AssemblyPaSpecified { get => PaSpecifiedBox.IsChecked == true; set => PaSpecifiedBox.IsChecked = value; }
    public bool AssemblyEnableJitTracking { get => EnableJitTrackingBox.IsChecked == true; set => EnableJitTrackingBox.IsChecked = value; }
    public bool AssemblyDisableJitOptimizer { get => DisableJitOptimizerBox.IsChecked == true; set => DisableJitOptimizerBox.IsChecked = value; }
    public ObservableCollection<CustomAttributeOptions> CustomAttributes { get; } = new();
    public ObservableCollection<DeclSecurityOptions> DeclSecurities { get; } = new();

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
            LoadedAssembly? assembly;
            if (IsNetModule)
            {
                assembly = await _vm.CreateNetModuleAsync(new CreateNetModuleOptions
                {
                    Name = name,
                    Path = fullPath,
                    Mvid = Mvid,
                    ClrVersion = ClrVersion,
                });
            }
            else
            {
                assembly = await _vm.CreateAssemblyAsync(BuildAssemblyOptions(name, fullPath));
            }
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

    public CreateAssemblyOptions BuildAssemblyOptions(string name, string? path = null)
    {
        var attributes = ProcessArchitectureValues[ProcessArchitectureIndex] |
            ((AssemblyAttributes)((uint)ContentTypeIndex << 9) & AssemblyAttributes.ContentType_Mask);
        if (AssemblyRetargetable) attributes |= AssemblyAttributes.Retargetable;
        if (AssemblyPaSpecified) attributes |= AssemblyAttributes.PA_Specified;
        if (AssemblyEnableJitTracking) attributes |= AssemblyAttributes.EnableJITcompileTracking;
        if (AssemblyDisableJitOptimizer) attributes |= AssemblyAttributes.DisableJITcompileOptimizer;
        var publicKey = ParseHex(PublicKeyText);
        if (publicKey.Length > 0) attributes |= AssemblyAttributes.PublicKey;
        var options = new CreateAssemblyOptions
        {
            Name = name,
            Path = path,
            Mvid = Mvid,
            ClrVersion = ClrVersion,
            Version = Version.TryParse((VersionText ?? "").Trim(), out var v) ? v : new Version(1, 0, 0, 0),
            Culture = (CultureText ?? "").Trim(),
            PublicKey = publicKey,
            HashAlgorithm = HashAlgorithm,
            Attributes = attributes,
        };
        if (CustomAttributes.Count > 0)
            options.CustomAttributes = CustomAttributes.Select(CloneCA).ToList();
        if (DeclSecurities.Count > 0)
            options.DeclSecurities = DeclSecurities.ToList();
        return options;
    }

    private static CustomAttributeOptions CloneCA(CustomAttributeOptions o) => new()
    {
        ConstructorType = o.ConstructorType,
        RawData = o.RawData,
        ConstructorParameterTypes = o.ConstructorParameterTypes.ToList(),
        ConstructorArguments = o.ConstructorArguments.ToList(),
        NamedArguments = o.NamedArguments.ToList(),
        DisplayText = o.DisplayText,
        ExistingIndex = o.ExistingIndex,
        IsUnchanged = o.IsUnchanged,
    };

    private static byte[] ParseHex(string? text)
    {
        var hex = (text ?? "").Trim().Replace(" ", "").Replace("-", "");
        if (hex.Length == 0 || hex.Length % 2 != 0)
            return Array.Empty<byte>();
        try { return Convert.FromHexString(hex); }
        catch { return Array.Empty<byte>(); }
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
        if (error is null && !Guid.TryParse((MvidText ?? "").Trim(), out _))
            error = "Mvid must be a valid GUID.";
        if (error is null && !IsNetModule && !Version.TryParse((VersionText ?? "").Trim(), out _))
            error = "Assembly version must be a valid version (for example 1.0.0.0).";
        if (error is null && !IsNetModule)
        {
            var pub = (PublicKeyText ?? "").Replace(" ", "").Replace("-", "");
            if (pub.Length % 2 != 0 || pub.Any(c => !Uri.IsHexDigit(c)))
                error = "Public key must be a valid hexadecimal string with an even number of digits.";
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
            if (ErrorText.IsVisible == false || ErrorText.Text != error)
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

    private void NewMvid_Click(object? sender, RoutedEventArgs e) => MvidText = Guid.NewGuid().ToString();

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
