using System.Collections.ObjectModel;
using Avalonia.Controls;
using DnSpy.App.Services;
using Avalonia.Layout;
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

    private ModuleDef? _fallbackModule;

    private ModuleDef PickerModule =>
        _vm?.Workspace.Assemblies.FirstOrDefault()?.Module
        ?? (_fallbackModule ??= new ModuleDefUser("CreateAssembly", Guid.NewGuid(), AssemblyRefUser.CreateMscorlibReferenceCLR40()));

    private void AddAttribute_Click(object? sender, RoutedEventArgs e)
    {
        var row = new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" };
        WireCustomAttributeRow(row);
        CustomAttributes.Add(row);
    }

    private void WireCustomAttributeRow(CustomAttributeRowViewModel row)
    {
        row.PickConstructorCommand = new AsyncRelayCommand(async () =>
        {
            var choice = await PickConstructorAsync(row);
            if (choice is not null)
                ApplyConstructorChoice(row, choice);
        });
    }

    private void RemoveAttribute_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CustomAttributeRowViewModel row })
            CustomAttributes.Remove(row);
    }

    private void PickCustomAttributeConstructor_Click(object? sender, RoutedEventArgs e) =>
        _ = PickAndApplyConstructorAsync(sender);

    private async Task PickAndApplyConstructorAsync(object? sender)
    {
        if (sender is not Control { DataContext: CustomAttributeRowViewModel row })
            return;
        var choice = await PickConstructorAsync(row);
        if (choice is not null)
            ApplyConstructorChoice(row, choice);
    }

    private sealed record ConstructorChoice(string TypeFullName, string[] ParameterTypes, string Display)
    {
        public override string ToString() => Display;
    }

    private async Task<ConstructorChoice?> PickConstructorAsync(CustomAttributeRowViewModel row)
    {
        var module = PickerModule;
        var current = (row.ConstructorType ?? "").Trim();
        var picker = new TypePickerDialog(module, current);
        var pickedType = await picker.ShowDialog<string?>(this);
        if (string.IsNullOrWhiteSpace(pickedType))
            return null;
        current = pickedType!.Trim();
        var choices = FindConstructorChoices(module, current);
        if (choices.Count == 0)
            return null;
        if (choices.Count == 1)
            return choices[0];
        return choices.FirstOrDefault(c => c.ParameterTypes.Length == row.ConstructorArguments.Count) ?? choices[0];
    }

    private List<ConstructorChoice> FindConstructorChoices(ModuleDef module, string typeName)
    {
        var list = new List<ConstructorChoice>();
        TypeDef? attrType = null;
        try
        {
            attrType = module.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, typeName, StringComparison.Ordinal));
            if (attrType is null && _vm is not null)
            {
                foreach (var asm in _vm.Workspace.Assemblies)
                {
                    attrType = asm.Modules.SelectMany(m => m.GetTypes()).FirstOrDefault(t => string.Equals(t.FullName, typeName, StringComparison.Ordinal));
                    if (attrType is not null)
                        break;
                }
            }
        }
        catch { }
        if (attrType is not null)
        {
            foreach (var m in attrType.Methods.Where(m => m.Name == ".ctor" && m.MethodSig is not null))
            {
                var ps = m.MethodSig!.Params.Select(p => TypeNameFormatter.FormatEditable(p)).ToArray();
                list.Add(new ConstructorChoice(TypeNameFormatter.FormatTypeDefOrRef(attrType), ps,
                    $"{TypeNameFormatter.FormatTypeDefOrRef(attrType)}({string.Join(", ", ps)})"));
            }
            return list;
        }
        if (!string.IsNullOrWhiteSpace(typeName))
            list.Add(new ConstructorChoice(typeName, Array.Empty<string>(), typeName + "()"));
        return list;
    }

    private void ApplyConstructorChoice(CustomAttributeRowViewModel row, ConstructorChoice choice)
    {
        row.ConstructorType = choice.TypeFullName ?? "";
        row.ConstructorParameterTypes.Clear();
        row.ConstructorParameterTypes.AddRange(choice.ParameterTypes);
        var existing = row.ConstructorArguments.Select(a => (a.Type, a.Value)).ToList();
        row.ConstructorArguments.Clear();
        for (var i = 0; i < choice.ParameterTypes.Length; i++)
        {
            var ptype = choice.ParameterTypes[i];
            var arg = new CustomAttributeArgumentRowViewModel { Type = ptype };
            arg.Value = i < existing.Count ? existing[i].Value : DefaultAttributeValue(ptype);
            row.ConstructorArguments.Add(arg);
        }
        row.RefreshDisplayText();
    }

    private static string DefaultAttributeValue(string type)
    {
        var t = (type ?? "").Trim();
        if (t is "bool" or "System.Boolean") return "false";
        if (t is "char" or "System.Char") return "0";
        if (t is "string" or "System.String") return "";
        if (t is "sbyte" or "System.SByte" or "byte" or "System.Byte" or "short" or "System.Int16" or "ushort" or "System.UInt16" or
            "int" or "System.Int32" or "uint" or "System.UInt32" or "long" or "System.Int64" or "ulong" or "System.UInt64" or
            "float" or "System.Single" or "double" or "System.Double")
            return "0";
        if (t.EndsWith("[]", StringComparison.Ordinal)) return "[]";
        if (t.Contains("System.Type", StringComparison.Ordinal)) return "System.Object";
        return "0";
    }

    private void AddAttributeArgument_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CustomAttributeRowViewModel row })
        {
            row.AddArgument();
            row.RefreshDisplayText();
        }
    }

    private void RemoveAttributeArgument_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CustomAttributeArgumentRowViewModel arg } && arg.Owner is CustomAttributeRowViewModel row)
        {
            row.RemoveArgument(arg);
            row.RefreshDisplayText();
        }
    }

    private void AddAttributeNamedArgument_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CustomAttributeRowViewModel row })
        {
            row.AddNamedArgument();
            row.RefreshDisplayText();
        }
    }

    private void RemoveAttributeNamedArgument_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CustomAttributeNamedArgumentRowViewModel arg } && arg.Owner is CustomAttributeRowViewModel row)
        {
            row.RemoveNamedArgument(arg);
            row.RefreshDisplayText();
        }
    }

    private async void PickEnumValue_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: CustomAttributeArgumentRowViewModel arg })
            return;
        var typeName = (arg.Type ?? "").Trim();
        if (typeName.Length == 0)
            return;
        TypeDef? FindEnum(ModuleDef module) =>
            module.GetTypes().FirstOrDefault(t => string.Equals(t.FullName, typeName, StringComparison.Ordinal))
            ?? module.GetTypes().FirstOrDefault(t => string.Equals(t.Name?.String, typeName, StringComparison.Ordinal));
        TypeDef? td = FindEnum(PickerModule);
        if (td is null && _vm is not null)
        {
            foreach (var asm in _vm.Workspace.Assemblies)
            {
                td = FindEnum(asm.Module);
                if (td is not null)
                    break;
            }
        }
        if (td is null || !td.IsEnum)
            return;
        var entries = td.Fields.Where(f => f.IsLiteral).Select(f => (f.Name?.String ?? "", $"{f.Name} = {ConstantValueParser.FormatConstant(f.Constant?.Value)}")).ToList();
        if (entries.Count == 0)
            return;
        var list = new ListBox { ItemsSource = entries.Select(e => e.Item2).ToList(), Height = 220, Margin = new Avalonia.Thickness(8) };
        var ok = new Button { Content = Localization.T("OK"), MinWidth = 84, IsDefault = true };
        var cancel = new Button { Content = Localization.T("Cancel"), MinWidth = 84, IsCancel = true };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Avalonia.Thickness(8) };
        buttons.Children.Add(cancel);
        buttons.Children.Add(ok);
        var stack = new StackPanel();
        stack.Children.Add(list);
        stack.Children.Add(buttons);
        var win = new Window
        {
            Title = Localization.T("Pick Enum Value"),
            Width = 340,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = stack,
        };
        ok.Click += (_, _) => win.Close(true);
        cancel.Click += (_, _) => win.Close(false);
        list.DoubleTapped += (_, _) => win.Close(true);
        var accepted = await win.ShowDialog<bool?>(this);
        if (accepted != true)
            return;
        var idx = list.SelectedIndex;
        if (idx >= 0 && idx < entries.Count)
            arg.Value = entries[idx].Item1;
    }

    private void AddDeclSec_Click(object? sender, RoutedEventArgs e)
    {
        var row = new DeclSecurityRowViewModel { ActionIndex = Array.IndexOf(MetadataEditorViewModel.SecurityActionValues, SecurityAction.Demand) };
        if (row.ActionIndex < 0)
            row.ActionIndex = 0;
        var attr = new SecurityAttributeRowViewModel { Type = "System.Security.Permissions.SecurityPermissionAttribute" };
        attr.NamedArguments.Add(new CustomAttributeNamedArgumentRowViewModel { IsField = false, Name = "Unrestricted", Type = "System.Boolean", Value = "true" });
        attr.UpdateDisplayText();
        row.SecurityAttributes.Add(attr);
        row.UpdateDisplayText();
        DeclSecurities.Add(row);
    }

    private void RemoveDeclSec_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DeclSecurityRowViewModel row })
            DeclSecurities.Remove(row);
    }

    private void AddSecurityAttribute_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DeclSecurityRowViewModel row })
            row.AddSecurityAttribute();
    }

    private void RemoveSecurityAttribute_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SecurityAttributeRowViewModel attr } && FindParent<DeclSecurityRowViewModel>(sender) is { } row)
            row.RemoveSecurityAttribute(attr);
    }

    private void AddSecurityNamedArgument_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: SecurityAttributeRowViewModel attr })
        {
            attr.AddNamedArgument();
            attr.UpdateDisplayText();
        }
    }

    private void RemoveSecurityNamedArgument_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CustomAttributeNamedArgumentRowViewModel arg } && arg.Owner is SecurityAttributeRowViewModel attr)
        {
            attr.RemoveNamedArgument(arg);
            attr.UpdateDisplayText();
        }
    }

    private static T? FindParent<T>(object? sender) where T : class
    {
        if (sender is Avalonia.Visual visual)
        {
            foreach (var ancestor in Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(visual))
                if (ancestor.DataContext is T match)
                    return match;
        }
        return null;
    }

    public CreateAssemblyDialog(MainWindowViewModel vm, bool netModule)
        : this()
    {
        _vm = vm ?? throw new ArgumentNullException(nameof(vm));
        IsNetModule = netModule;
        KindName = netModule ? "NetModule" : "Assembly";
        FileExtension = netModule ? ".netmodule" : ".dll";
        Title = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Create {0}"), KindName);
        HeadingText.Text = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Create {0}"), KindName);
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
    public ObservableCollection<CustomAttributeRowViewModel> CustomAttributes { get; } = new();
    public ObservableCollection<DeclSecurityRowViewModel> DeclSecurities { get; } = new();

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
                ShowError(_vm.StatusMessage.Length > 0 ? _vm.StatusMessage : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Failed to create {0}."), KindName));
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
            options.CustomAttributes = CustomAttributes.Select(r => r.BuildOptions()).ToList();
        if (DeclSecurities.Count > 0)
            options.DeclSecurities = DeclSecurities.Select(r => r.BuildOptions()).ToList();
        return options;
    }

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
                ? string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} already exists; saving will overwrite it."), fullPath)
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Virtual path: {0} — the module stays in memory until you save it."), fullPath);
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
            error = Localization.T("Mvid must be a valid GUID.");
        if (error is null && !IsNetModule && !Version.TryParse((VersionText ?? "").Trim(), out _))
            error = Localization.T("Assembly version must be a valid version (for example 1.0.0.0).");
        if (error is null && !IsNetModule)
        {
            var pub = (PublicKeyText ?? "").Replace(" ", "").Replace("-", "");
            if (pub.Length % 2 != 0 || pub.Any(c => !Uri.IsHexDigit(c)))
                error = Localization.T("Public key must be a valid hexadecimal string with an even number of digits.");
        }
        var pathText = (PathBox.Text ?? "").Trim();
        if (error is null)
        {
            if (pathText.Length == 0)
            {
                error = Localization.T("Output path is required.");
            }
            else
            {
                try
                {
                    fullPath = Path.GetFullPath(pathText);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
                {
                    error = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Invalid output path: {0}"), ex.Message);
                }
                if (error is null && Directory.Exists(fullPath))
                    error = Localization.T("Output path points to an existing directory.");
                if (error is null && _vm?.Workspace.FindByPath(fullPath) is not null)
                    error = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("A module is already loaded from '{0}'."), fullPath);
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
        var picked = await _vm.Dialogs.PickSaveFileAsync(string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Create {0}"), KindName), suggested, FileExtension);
        if (!string.IsNullOrWhiteSpace(picked))
            PathText = picked;
    }

    private async void Create_Click(object? sender, RoutedEventArgs e) => await CreateAsync();

    private void Cancel_Click(object? sender, RoutedEventArgs e) => Close(false);
}
