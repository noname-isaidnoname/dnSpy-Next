using System.Collections;
using System.ComponentModel;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.LogicalTree;
using Avalonia.Media;
using dnSpy.Contracts.App;
using dnSpy.Contracts.Decompiler;
using dnSpy.Contracts.Documents.Tabs;
using dnSpy.Contracts.Documents.TreeView;
using dnSpy.Contracts.Extension;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Menus;
using dnSpy.Contracts.Output;
using dnSpy.Contracts.Settings;
using dnSpy.Contracts.Settings.Dialog;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.ToolBars;
using dnSpy.Contracts.ToolWindows;
using dnSpy.Contracts.ToolWindows.App;
using dnSpy.Contracts.TreeView;
using dnlib.DotNet;
using DnSpy.App.Automation;
using DnSpy.Core;
using DnSpy.Extensions;
using AbstractionsExtensionInfo = DnSpy.Extensions.ExtensionInfo;
using WpfControls = System.Windows.Controls;
using WpfFrameworkElement = System.Windows.FrameworkElement;
using AbstractionsIAppSettingsPageProvider = DnSpy.Extensions.IAppSettingsPageProvider;
using LegacyAutoLoadedLoadType = dnSpy.Contracts.Extension.AutoLoadedLoadType;
using LegacyIAutoLoaded = dnSpy.Contracts.Extension.IAutoLoaded;

namespace DnSpy.App.Services;

/// <summary>Descriptor for a decompiler contributed by a classic .x.dll extension.</summary>
public sealed class LegacyDecompilerDescriptor
{
    public string ExtensionId { get; init; } = "";
    public string Name { get; init; } = "";
    public string GenericName { get; init; } = "";
    public Guid UniqueGuid { get; init; }
    public Guid GenericGuid { get; init; }
    internal IDecompiler? Decompiler { get; init; }

    public string Decompile(LoadedAssembly assembly, AssemblyTreeNode? node)
    {
        if (Decompiler is null)
            return "// Legacy decompiler is not available.";
        var output = new LegacyDecompilerOutput();
        var ctx = new DecompilationContext();
        try
        {
            if ((node is null || node.Kind == AssemblyNodeKind.Assembly) && assembly.Assembly is not null)
            {
                Decompiler.Decompile(assembly.Assembly, output, ctx);
                return output.ToString();
            }
            var metadata = node?.MetadataObject;
            switch (metadata)
            {
                case TypeDef type:
                    Decompiler.Decompile(type, output, ctx);
                    break;
                case MethodDef method:
                    Decompiler.Decompile(method, output, ctx);
                    break;
                case FieldDef field:
                    Decompiler.Decompile(field, output, ctx);
                    break;
                case PropertyDef property:
                    Decompiler.Decompile(property, output, ctx);
                    break;
                case EventDef ev:
                    Decompiler.Decompile(ev, output, ctx);
                    break;
                case AssemblyDef asm:
                    Decompiler.Decompile(asm, output, ctx);
                    break;
                case ModuleDef module:
                    Decompiler.Decompile(module, output, ctx);
                    break;
                default:
                    if (assembly.Assembly is not null)
                        Decompiler.Decompile(assembly.Assembly, output, ctx);
                    else
                        Decompiler.Decompile(assembly.Module, output, ctx);
                    break;
            }
        }
        catch (Exception ex)
        {
            return "// Legacy decompiler failed: " + ex + "\n" + output;
        }
        return output.ToString();
    }
}

internal sealed class LegacyDecompilerOutput : IDecompilerOutput, dnSpy.Contracts.Documents.Tabs.DocViewer.IDocumentViewerOutput
{
    private readonly StringBuilder _sb = new();
    private readonly Dictionary<string, object?> _customData = new(StringComparer.Ordinal);
    private int _indent;
    private bool _atLineStart = true;
    private readonly List<Func<System.Windows.UIElement>> _uiElements = new();
    private readonly List<(string Text, Action OnClick)> _buttons = new();

    public int Length => _sb.Length;
    public int NextPosition => _sb.Length;
    public bool UsesCustomData => _customData.Count > 0;
    public bool CanBeCached { get; private set; } = true;
    public void DisableCaching() => CanBeCached = false;
    public void AddUIElement(Func<System.Windows.UIElement> createElement) { if (createElement is not null) _uiElements.Add(createElement); }
    public void AddButton(string text, Action onClick) => _buttons.Add((text, onClick));
    public IReadOnlyList<Func<System.Windows.UIElement>> UIElements => _uiElements;
    public IReadOnlyList<(string Text, Action OnClick)> Buttons => _buttons;

    public void IncreaseIndent() => _indent++;
    public void DecreaseIndent() { if (_indent > 0) _indent--; }
    public void WriteLine()
    {
        _sb.Append('\n');
        _atLineStart = true;
    }
    private void WriteIndent()
    {
        if (!_atLineStart) return;
        _sb.Append(' ', _indent * 4);
        _atLineStart = false;
    }
    public void Write(string text, object color) => Write(text, 0, text?.Length ?? 0, color);
    public void Write(string text, int index, int length, object color)
    {
        if (text is null || length <= 0 || index < 0 || index >= text.Length) return;
        length = Math.Min(length, text.Length - index);
        var chunk = text.Substring(index, length);
        var lines = chunk.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (i > 0) { _sb.Append('\n'); _atLineStart = true; }
            if (lines[i].Length > 0) { WriteIndent(); _sb.Append(lines[i]); }
        }
    }
    public void Write(string text, object? reference, DecompilerReferenceFlags flags, object color) => Write(text, color);
    public void Write(string text, int index, int length, object? reference, DecompilerReferenceFlags flags, object color) => Write(text, index, length, color);
    public void AddCustomData<TData>(string id, TData data) => _customData[id ?? ""] = data;
    public override string ToString() => _sb.ToString();
}

internal sealed class LegacyDecompileNodeContext : dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNodeContext
{
    private readonly LegacyDecompilerOutput _output = new();
    public dnSpy.Contracts.Decompiler.IDecompilerOutput Output => _output;
    public dnSpy.Contracts.Documents.Tabs.DocViewer.IDocumentWriterService? DocumentWriterService => null;
    public dnSpy.Contracts.Decompiler.IDecompiler Decompiler { get; } = new LegacyNodeDecompiler();
    public dnSpy.Contracts.Decompiler.DecompilationContext DecompilationContext { get; } = new();
    public Microsoft.VisualStudio.Utilities.IContentType? ContentType { get; set; }
    public string? ContentTypeString { get; set; }
    public T UIThread<T>(Func<T> func) => func();
    public string GetText() => _output.ToString();
}

internal sealed class LegacyNodeDecompilerSettings : dnSpy.Contracts.Decompiler.DecompilerSettingsBase
{
    private static readonly dnSpy.Contracts.Decompiler.IDecompilerOption[] NoOptions = Array.Empty<dnSpy.Contracts.Decompiler.IDecompilerOption>();
    public override dnSpy.Contracts.Decompiler.DecompilerSettingsBase Clone() => new LegacyNodeDecompilerSettings();
    public override int Version => 1;
    public override event EventHandler? VersionChanged { add { } remove { } }
    public override IEnumerable<dnSpy.Contracts.Decompiler.IDecompilerOption> Options => NoOptions;
}

internal sealed class LegacyMetadataTextColorProvider : dnSpy.Contracts.Decompiler.MetadataTextColorProvider { }

internal sealed class LegacyNodeDecompiler : dnSpy.Contracts.Decompiler.IDecompiler
{
    public dnSpy.Contracts.Decompiler.DecompilerSettingsBase Settings { get; } = new LegacyNodeDecompilerSettings();
    public dnSpy.Contracts.Decompiler.MetadataTextColorProvider MetadataTextColorProvider { get; } = new LegacyMetadataTextColorProvider();
    public string ContentTypeString => "text";
    public string GenericNameUI => "C#";
    public string UniqueNameUI => "C#";
    public double OrderUI => 0;
    public Guid GenericGuid => dnSpy.Contracts.Decompiler.DecompilerConstants.LANGUAGE_CSHARP;
    public Guid UniqueGuid => dnSpy.Contracts.Decompiler.DecompilerConstants.LANGUAGE_CSHARP_ILSPY;
    public string FileExtension => ".cs";
    public string? ProjectFileExtension => ".csproj";
    public void WriteName(dnSpy.Contracts.Text.ITextColorWriter output, TypeDef type) => output.Write(BoxedTextColor.Text, type?.FullName ?? "");
    public void WriteName(dnSpy.Contracts.Text.ITextColorWriter output, PropertyDef property, bool? isIndexer) => output.Write(BoxedTextColor.Text, property?.Name ?? "");
    public void WriteType(dnSpy.Contracts.Text.ITextColorWriter output, ITypeDefOrRef? type, bool includeNamespace, IHasCustomAttribute? customAttributeProvider = null) => output.Write(BoxedTextColor.Text, type?.FullName ?? "");
    public void Decompile(MethodDef method, dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.DecompilationContext ctx) { }
    public void Decompile(PropertyDef property, dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.DecompilationContext ctx) { }
    public void Decompile(FieldDef field, dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.DecompilationContext ctx) { }
    public void Decompile(EventDef ev, dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.DecompilationContext ctx) { }
    public void Decompile(TypeDef type, dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.DecompilationContext ctx) { }
    public void DecompileNamespace(string @namespace, IEnumerable<TypeDef> types, dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.DecompilationContext ctx) { }
    public void Decompile(AssemblyDef asm, dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.DecompilationContext ctx) { }
    public void Decompile(ModuleDef mod, dnSpy.Contracts.Decompiler.IDecompilerOutput output, dnSpy.Contracts.Decompiler.DecompilationContext ctx) { }
    public void WriteToolTip(dnSpy.Contracts.Text.ITextColorWriter output, IMemberRef member, IHasCustomAttribute? typeAttributes) { }
    public void WriteNamespaceToolTip(dnSpy.Contracts.Text.ITextColorWriter output, string? @namespace) { }
    public void Write(dnSpy.Contracts.Text.ITextColorWriter output, IMemberRef member, dnSpy.Contracts.Decompiler.FormatterOptions flags) { }
    public bool ShowMember(IMemberRef member) => true;
}

/// <summary>
/// Compatibility host for classic dnSpy extensions (.x.dll + MEF/dnSpy.Contracts.*).
/// Discovers MEF-style exports across classic extension assemblies, instantiates them with
/// constructor/property injection, and adapts menus, tool windows, tree nodes, decompilers,
/// settings pages, toolbars, document factories and command-line handlers to the rebuild.
/// </summary>
public sealed class LegacyExtensionHost
{
    private readonly ExtensionHost _host;
    private readonly List<LegacyAssemblyContext> _loaded = new();
    private readonly List<LegacyComposition> _compositions = new();
    private readonly List<AbstractionsExtensionInfo> _infos = new();
    private readonly List<ExtensionLoadFailure> _failures = new();
    private readonly List<LegacyDecompilerDescriptor> _decompilers = new();
    private readonly List<LegacyTreeProviderDescriptor> _treeProviders = new();
    private readonly List<IAppCommandLineArgsHandler> _argsHandlers = new();
    private readonly List<LegacyDocFactoryDescriptor> _docFactories = new();
    private readonly List<LegacyDecompileNodeDescriptor> _decompileNodes = new();
    private readonly List<LegacySettingsModifiedListenerDescriptor> _settingsModifiedListeners = new();
    private LegacySettingsRefreshBatch? _settingsRefreshBatch;
    private LegacyHostServices? _hostServices;
    private LegacyTreeProvider? _treeProvider;
    private LegacySettingsService? _settings;
    private LegacyMessageBoxService? _messageBox;
    private readonly Dictionary<Guid, Func<ToolWindowContent?>> _toolWindowContentLookups = new();
    private readonly Dictionary<string, LegacyToolWindowLifecycle> _toolWindowLifecycles = new(StringComparer.OrdinalIgnoreCase);
    private readonly EventHandler<string> _toolWindowOpenHandler;
    private readonly EventHandler<string> _toolWindowCloseHandler;
    private LegacyUiObjectAdapter? _uiAdapter;
    private LegacyDocumentTreeView? _documentTreeView;
    private bool _appLoaded;
    private bool _shutdown;

    public LegacyExtensionHost(ExtensionHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _toolWindowOpenHandler = (_, id) => { if (_toolWindowLifecycles.TryGetValue(id, out var lifecycle)) lifecycle.OnOpen(); };
        _toolWindowCloseHandler = (_, id) => { if (_toolWindowLifecycles.TryGetValue(id, out var lifecycle)) lifecycle.OnClose(); };
        _host.ToolWindowOpenRequested += _toolWindowOpenHandler;
        _host.ToolWindowCloseRequested += _toolWindowCloseHandler;
    }

    public IReadOnlyList<AbstractionsExtensionInfo> Extensions => _infos;
    public IReadOnlyList<ExtensionLoadFailure> Failures => _failures;
    public IReadOnlyList<LegacyDecompilerDescriptor> Decompilers => _decompilers;
    public LegacySettingsService? Settings => _settings;
    internal IReadOnlyList<LegacyDocFactoryDescriptor> DocumentFactories => _docFactories;

    public void Discover(IReadOnlyList<string> files, IReadOnlyList<string> scanDirectories)
    {
        _toolWindowContentLookups.Clear();
        _toolWindowLifecycles.Clear();
        if (files.Count == 0)
            return;
        var profile = _host.ProfileDirectory ?? Path.Combine(Path.GetTempPath(), "dnspy-next-profile");
        _settings = new LegacySettingsService(profile);
        try
        {
            if (!_settings.ExistsOnDisk)
            {
                var legacyXml = LegacySettingsImporter.FindLegacySettingsFile(profile);
                if (legacyXml is not null)
                {
                    var migrated = LegacySettingsImporter.ImportFile(legacyXml, new AppSettings(), _settings);
                    if (migrated.ExtensionSectionsImported > 0)
                        _settings.Save();
                }
            }
        }
        catch (Exception ex)
        {
            _host.Log(string.Format(Localization.T("Classic extension settings migration failed: {0}"), ex.Message), ExtensionLogLevel.Warning);
        }
        _messageBox = new LegacyMessageBoxService(_host);
        MsgBox.SetInstance(_messageBox);
        _uiAdapter = new LegacyUiObjectAdapter(_host);
        _settingsRefreshBatch = new LegacySettingsRefreshBatch(ApplyLegacyRefresh);
        AppDirectories.BinDirectory = AppContext.BaseDirectory;
        AppDirectories.DataDirectory = profile;
        AppDirectories.SettingsFilename = Path.Combine(profile, "dnSpy.xml");

        var wpfCommandService = new LegacyWpfCommandService(_host);
        var documentTreeView = new LegacyDocumentTreeView(_host, wpfCommandService);
        _documentTreeView = documentTreeView;
        var documentTabService = new LegacyDocumentTabService(this, _host, documentTreeView);
        var commandLineArgs = new LegacyCommandLineArgs();
        var appWindow = new LegacyAppWindowService(_host, wpfCommandService, commandLineArgs);
        var toolWindowService = new LegacyToolWindowService(_host) { ContentResolver = ResolveToolWindowContent };
        var services = new LegacyHostServices(_host, _settings, _messageBox, new LegacyOutputService(_host), toolWindowService, commandLineArgs);
        _hostServices = services;
        try
        {
            foreach (var vsService in Microsoft.VisualStudio.Text.LegacyVsTextServices.CreateDefaults())
                services.RegisterService(vsService);
        }
        catch (Exception ex)
        {
            _host.Log(string.Format(Localization.T("Classic Visual Studio text services could not be initialized: {0}"), ex.Message), ExtensionLogLevel.Warning);
        }
        services.RegisterService(appWindow);
        services.RegisterService(documentTabService);
        services.RegisterService(documentTreeView);
        services.RegisterService(new LegacyTreeViewService());
        services.RegisterService(wpfCommandService);
        services.RegisterService(new LegacySettingsServiceFactory(profile));
        services.RegisterService(new LegacyThemeService());
        services.RegisterService(new LegacyServiceLocator(services));
        var loadedAssemblies = new List<(Assembly Assembly, string Path)>();
        foreach (var file in files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(file))
                continue;
            if (!CheckLegacyConfig(file, out var configError))
            {
                RecordFailure("", "<assembly>", Path.GetFileName(file), file, Localization.T("Unsupported classic extension"), configError ?? Localization.T("Configuration rejected the extension."));
                continue;
            }
            try
            {
                var context = new LegacyAssemblyLoadContext(file, scanDirectories, _host);
                var assembly = context.LoadFromAssemblyPath(file);
                loadedAssemblies.Add((assembly, file));
                _loaded.Add(new LegacyAssemblyContext(context, assembly, file));
            }
            catch (Exception ex)
            {
                RecordFailure("", "<assembly>", Path.GetFileName(file), file, Localization.T("Could not load classic extension assembly"), ex.ToString());
            }
        }

        var composition = new LegacyComposition(loadedAssemblies, services, _host, RecordFailure);
        _compositions.Add(composition);

        foreach (var (assembly, path) in loadedAssemblies)
        {
            var loadTypes = GetLoadableTypes(assembly, path);
            var exportTypes = loadTypes.Where(t => t is { IsAbstract: false, IsInterface: false } && HasExportAttributes(t)).ToList();
            if (exportTypes.Count == 0)
                continue;
            var extensionTypes = loadTypes.Where(t => t is { IsAbstract: false, IsInterface: false } && (typeof(IExtension).IsAssignableFrom(t) || HasAttribute(t, "dnSpy.Contracts.Extension.ExportExtensionAttribute"))).ToList();
            string extensionId = "";
            string extensionName = assembly.GetName().Name ?? Path.GetFileNameWithoutExtension(path);
            string extensionVersion = assembly.GetName().Version?.ToString() ?? ProductInfo.Version;
            string extensionDescription = "";
            const string extensionCategory = "Legacy";
            IExtension? primaryExtension = null;
            if (extensionTypes.Count == 0)
            {
                extensionId = "legacy:" + extensionName;
            }
            else
            {
                foreach (var type in extensionTypes.OrderBy(t => GetOrder(t)).ThenBy(t => t.FullName, StringComparer.Ordinal))
                {
                    try
                    {
                        var instance = composition.CreateInstance(type) as IExtension;
                        if (instance is null)
                            continue;
                        WpfXamlCompatLoader.RegisterMergedResourceDictionaries(_host, instance);
                        if (primaryExtension is null)
                        {
                            primaryExtension = instance;
                            var info = instance.ExtensionInfo;
                            extensionDescription = info?.ShortDescription ?? "";
                            if (string.IsNullOrWhiteSpace(extensionDescription))
                                extensionDescription = Localization.T("Classic dnSpy extension.");
                            var asmTitle = assembly.GetCustomAttributes<AssemblyTitleAttribute>().FirstOrDefault()?.Title;
                            var asmProduct = assembly.GetCustomAttributes<AssemblyProductAttribute>().FirstOrDefault()?.Product;
                            if (!string.IsNullOrWhiteSpace(asmProduct))
                                extensionName = asmProduct!;
                            else if (!string.IsNullOrWhiteSpace(asmTitle))
                                extensionName = asmTitle!;
                            extensionVersion = assembly.GetName().Version?.ToString() ?? extensionVersion;
                        }
                        extensionId = "legacy:" + extensionName;
                    }
                    catch (Exception ex)
                    {
                        RecordFailure("legacy:" + extensionName, type.FullName ?? type.Name, assembly.GetName().Name ?? "", path,
                            Localization.T("Failed to create classic extension"), ex.ToString());
                    }
                }
            }
            if (string.IsNullOrWhiteSpace(extensionId))
                extensionId = "legacy:" + extensionName;
            if (!_host.IsExtensionEnabled(extensionId))
            {
                composition.DisableAssembly(assembly);
                _host.Log(string.Format(Localization.T("Classic extension {0} ({1}) is disabled."), extensionName, extensionId), ExtensionLogLevel.Info);
                _infos.Add(new AbstractionsExtensionInfo(extensionId, extensionName, extensionVersion, extensionDescription, extensionCategory,
                    assembly.GetName().Name ?? "", Array.Empty<ExtensionFeature>(), path, null, Enabled: false));
                continue;
            }

            var features = new List<ExtensionFeature>();
            try
            {
                var extRecord = new LegacyExtensionRecord(extensionId, extensionName, path, primaryExtension, composition, assembly);
                composition.RegisterExtension(extRecord);
                AdaptContributions(extRecord, loadTypes, composition, features, extensionId, path);
                composition.OrderExtras(assembly);
                _infos.Add(new AbstractionsExtensionInfo(extensionId, extensionName, extensionVersion, extensionDescription, extensionCategory,
                    assembly.GetName().Name ?? "", features.ToArray(), path, null, Enabled: true));
                _host.Log(string.Format(Localization.T("Loaded classic dnSpy extension {0} v{1} ({2} contributed feature(s))"), extensionName, extensionVersion, features.Count), ExtensionLogLevel.Success);
                foreach (var feature in features)
                    _host.RegisterFeature(feature);
            }
            catch (Exception ex)
            {
                RecordFailure(extensionId, "<extension>", assembly.GetName().Name ?? "", path, Localization.T("Failed to initialize classic extension"), ex.ToString());
            }
        }

        foreach (var info in _infos)
            _host.Extensions.Add(info);
        foreach (var failure in _failures)
            _host.FailedExtensions.Add(failure);
        foreach (var descriptor in _decompilers)
            _host.RegisterLegacyDecompiler(descriptor);

        foreach (var comp in _compositions)
            comp.RunAutoLoaded(LegacyAutoLoadedLoadType.BeforeExtensions);
        foreach (var comp in _compositions)
            comp.RunAutoLoaded(LegacyAutoLoadedLoadType.AfterExtensions);
        foreach (var comp in _compositions)
        {
            comp.NotifyLifecycle(ExtensionEvent.Loaded);
            comp.RunAutoLoaded(LegacyAutoLoadedLoadType.AfterExtensionsLoaded);
        }
        foreach (var comp in _compositions)
            _argsHandlers.AddRange(comp.GetExports<IAppCommandLineArgsHandler>());

        if (_treeProviders.Count > 0)
        {
            _treeProvider = new LegacyTreeProvider(_treeProviders, _host, this);
            AssemblyTreeExtensionPoints.AddProvider(_treeProvider);
        }
    }

    public void NotifyAppLoaded()
    {
        if (_appLoaded) return;
        _appLoaded = true;
        foreach (var comp in _compositions)
        {
            comp.NotifyLifecycle(ExtensionEvent.AppLoaded);
            comp.RunAutoLoaded(LegacyAutoLoadedLoadType.AppLoaded);
        }
        var args = new LegacyCommandLineArgs();
        foreach (var handler in _argsHandlers.OrderBy(h => SafeOrder(h)))
        {
            try { handler.OnNewArgs(args); }
            catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic extension command-line handler failed: {0}"), ex), ExtensionLogLevel.Warning); }
        }
    }

    public void NotifyShutdown()
    {
        if (_shutdown) return;
        _shutdown = true;
        foreach (var comp in _compositions)
            comp.NotifyLifecycle(ExtensionEvent.AppExit);
        try { _settings?.Save(); } catch { }
        if (_treeProvider is not null)
            AssemblyTreeExtensionPoints.RemoveProvider(_treeProvider);
        _treeProvider = null;
        _host.ToolWindowOpenRequested -= _toolWindowOpenHandler;
        _host.ToolWindowCloseRequested -= _toolWindowCloseHandler;
        _toolWindowLifecycles.Clear();
        _hostServices = null;
    }

    private ToolWindowContent? ResolveToolWindowContent(Guid guid) =>
        _toolWindowContentLookups.TryGetValue(guid, out var factory) ? factory() : null;

    internal string? TryDecompileTreeNode(dnSpy.Contracts.TreeView.TreeNodeData node)
    {
        if (node is dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileSelf self)
        {
            var ctx = new LegacyDecompileNodeContext();
            try
            {
                if (self.Decompile(ctx))
                    return ctx.GetText();
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic tree node '{0}' failed to decompile itself: {1}"), node.GetType().FullName, ex.Message), ExtensionLogLevel.Warning);
            }
        }
        foreach (var descriptor in _decompileNodes.OrderBy(d => d.Order).ThenBy(d => d.Type.FullName, StringComparer.Ordinal))
        {
            try
            {
                var instance = descriptor.Composition.CreateInstance(descriptor.Type);
                var docNode = node as DocumentTreeNodeData;
                if (instance is dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNode single && docNode is not null)
                {
                    var ctx = new LegacyDecompileNodeContext();
                    if (single.Decompile(ctx, docNode))
                        return ctx.GetText();
                }
                if (instance is dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNodeCollection collection && docNode is not null)
                {
                    var ctx = new LegacyDecompileNodeContext();
                    if (collection.Decompile(ctx, new[] { docNode }))
                        return ctx.GetText();
                }
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic tree node decompiler '{0}' failed: {1}"), descriptor.Type.FullName, ex.Message), ExtensionLogLevel.Warning);
            }
        }
        return null;
    }

    public void SaveSettings() => _settings?.Save();

    internal DocumentTabContent? TryCreateDocumentTabContent(DocumentTreeNodeData[] nodes)
    {
        if (nodes is null || nodes.Length == 0)
            return null;
        foreach (var descriptor in _docFactories.OrderBy(d => d.Order).ThenBy(d => d.Type.FullName, StringComparer.Ordinal))
        {
            try
            {
                var factory = descriptor.Composition.CreateInstance(descriptor.Type) as IDocumentTabContentFactory;
                if (factory is null) continue;
                var context = new LegacyDocumentTabContentFactoryContext(nodes);
                var content = factory.Create(context);
                if (content is not null)
                    return content;
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic document factory '{0}' failed: {1}"), descriptor.Type.FullName, ex.Message), ExtensionLogLevel.Warning);
            }
        }
        return null;
    }

    internal (string? Title, string? Text) TryCreateDocumentFromFactories(dnSpy.Contracts.TreeView.TreeNodeData node)
    {
        var factoryNodes = node is DocumentTreeNodeData doc ? new[] { doc } : Array.Empty<DocumentTreeNodeData>();
        var content = TryCreateDocumentTabContent(factoryNodes);
        if (content is not null)
        {
            try
            {
                var locator = new LegacyDocumentTabUIContextLocator();
                var ui = content.CreateUIContext(locator);
                var showContext = new LegacyShowContext(ui);
                content.OnShow(showContext);
                var text = ExtractText(ui?.UIObject) ?? ExtractText(showContext.Tag);
                if (!string.IsNullOrWhiteSpace(text))
                    return (content.Title, text);
                return (content.Title, null);
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic document content '{0}' failed to show: {1}"), content.Title, ex.Message), ExtensionLogLevel.Warning);
            }
        }
        return (null, null);
    }

    private string? ExtractText(object? ui)
    {
        switch (ui)
        {
            case null:
                return null;
            case string s:
                return s;
            case TextBlock tb:
                return tb.Text;
            case TextBox box:
                return box.Text;
            case ContentControl cc:
                return ExtractText(cc.Content);
            case Panel panel:
            {
                var parts = new List<string>();
                foreach (var child in panel.Children)
                {
                    var text = ExtractText(child);
                    if (!string.IsNullOrWhiteSpace(text))
                        parts.Add(text!);
                }
                return parts.Count == 0 ? null : string.Join(Environment.NewLine, parts);
            }
            case System.Windows.DependencyObject wpfObj:
            {
                // WPF shim object (UserControl/ContentPresenter/Border/Grid...): adapt it to an
                // Avalonia control (honoring merged-resource DataTemplates) and read its text.
                try
                {
                    var control = _uiAdapter?.CreateControl(wpfObj, "Document") as Control;
                    if (control is not null)
                    {
                        var text = ExtractAvaloniaText(control);
                        if (!string.IsNullOrWhiteSpace(text))
                            return text;
                    }
                }
                catch { }
                return ExtractStringProperties(wpfObj);
            }
            case Control avalonia:
                return ExtractAvaloniaText(avalonia) ?? ExtractStringProperties(avalonia);
            default:
                return ExtractStringProperties(ui);
        }
    }

    private static string? ExtractAvaloniaText(Control control)
    {
        try
        {
            var texts = control.GetLogicalDescendants()
                .OfType<TextBlock>()
                .Select(t => t.Text)
                .Where(t => !string.IsNullOrWhiteSpace(t))
                .ToList();
            if (texts.Count > 0)
                return string.Join(Environment.NewLine, texts);
            if (control is TextBox box && !string.IsNullOrWhiteSpace(box.Text))
                return box.Text;
            if (control is TextBlock block)
                return block.Text;
        }
        catch { }
        return null;
    }

    private static string? ExtractStringProperties(object ui)
    {
        try
        {
            var prop = ui.GetType().GetProperty("Text", BindingFlags.Public | BindingFlags.Instance);
            if (prop is not null && prop.PropertyType == typeof(string))
                return prop.GetValue(ui) as string;
            if (ui is Avalonia.Controls.ContentControl cc)
                return ExtractStringProperties(cc.Content ?? "");
        }
        catch { }
        return null;
    }


    private void AdaptContributions(LegacyExtensionRecord record, List<Type> loadTypes, LegacyComposition composition,
        List<ExtensionFeature> features, string extensionId, string path)
    {
        var menus = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in loadTypes.Where(t => t is { IsAbstract: false, IsInterface: false }))
        {
            var menuAttr = GetAttributeData(type, "dnSpy.Contracts.Menus.ExportMenuAttribute");
            if (menuAttr is not null)
            {
                var guid = GetNamedString(menuAttr, "Guid");
                var header = GetNamedString(menuAttr, "Header") ?? type.Name;
                if (!string.IsNullOrWhiteSpace(guid))
                    menus[guid!] = CleanMenuHeader(header);
            }
        }

        RegisterVisualStudioExports(record, loadTypes, composition, features, extensionId);

        var seenTypes = new HashSet<Type>();
        foreach (var type in loadTypes.Where(t => t is { IsAbstract: false, IsInterface: false }))
        {
            if (!seenTypes.Add(type))
                continue;
            if (HasAttribute(type, "dnSpy.Contracts.Menus.ExportMenuItemAttribute") ||
                typeof(IMenuItem).IsAssignableFrom(type))
            {
                AdaptMenuItem(record, type, composition, menus, features, extensionId);
                continue;
            }
            if (HasAttribute(type, "dnSpy.Contracts.ToolBars.ExportToolBarButtonAttribute") ||
                typeof(IToolBarButton).IsAssignableFrom(type))
            {
                AdaptToolBarButton(record, type, composition, features, extensionId);
                continue;
            }
            if (HasAttribute(type, "dnSpy.Contracts.ToolBars.ExportToolBarObjectAttribute") ||
                typeof(IToolBarObject).IsAssignableFrom(type))
            {
                AdaptToolBarObject(record, type, composition, features, extensionId);
                continue;
            }
            if (HasAttribute(type, "dnSpy.Contracts.ToolWindows.App.ExportToolWindowContentAttribute") ||
                typeof(IToolWindowContentProvider).IsAssignableFrom(type) ||
                HasExportContract(type, typeof(IToolWindowContentProvider)))
            {
                AdaptToolWindowProvider(record, type, composition, features, extensionId);
            }
            if (HasAttribute(type, "dnSpy.Contracts.Settings.Dialog.ExportAppSettingsPageProviderAttribute") ||
                typeof(dnSpy.Contracts.Settings.Dialog.IAppSettingsPageProvider).IsAssignableFrom(type) ||
                HasExportContract(type, typeof(dnSpy.Contracts.Settings.Dialog.IAppSettingsPageProvider)))
            {
                AdaptSettingsPages(record, type, composition, features, extensionId);
            }
            if (HasAttribute(type, "dnSpy.Contracts.Settings.Dialog.ExportAppSettingsModifiedListenerAttribute") ||
                typeof(dnSpy.Contracts.Settings.Dialog.IAppSettingsModifiedListener).IsAssignableFrom(type) ||
                HasExportContract(type, typeof(dnSpy.Contracts.Settings.Dialog.IAppSettingsModifiedListener)))
            {
                var listenerAttr = GetAttributeData(type, "dnSpy.Contracts.Settings.Dialog.ExportAppSettingsModifiedListenerAttribute");
                var listenerOrder = listenerAttr is not null ? GetNamedDouble(listenerAttr, "Order", double.MaxValue) : double.MaxValue;
                _settingsModifiedListeners.Add(new LegacySettingsModifiedListenerDescriptor(record, type, composition, listenerOrder, extensionId));
            }
            if (HasAttribute(type, "dnSpy.Contracts.TreeView.ExportTreeNodeDataProviderAttribute") ||
                typeof(ITreeNodeDataProvider).IsAssignableFrom(type) ||
                HasExportContract(type, typeof(ITreeNodeDataProvider)))
            {
                var attr = GetAttributeData(type, "dnSpy.Contracts.TreeView.ExportTreeNodeDataProviderAttribute");
                var ownerGuid = attr is not null ? GetNamedString(attr, "Guid") : null;
                var order = attr is not null ? GetNamedDouble(attr, "Order", double.MaxValue) : double.MaxValue;
                _treeProviders.Add(new LegacyTreeProviderDescriptor(record, type, composition, ownerGuid, order, extensionId));
                features.Add(new ExtensionFeature("legacy-tree:" + type.FullName, string.Format(Localization.T("Tree nodes ({0})"), type.Name), Localization.T("Classic tree node provider"), Localization.T("Assembly Explorer")));
            }
            if (HasAttribute(type, "dnSpy.Contracts.Documents.Tabs.ExportDocumentTabContentFactoryAttribute") ||
                typeof(IDocumentTabContentFactory).IsAssignableFrom(type) ||
                HasExportContract(type, typeof(IDocumentTabContentFactory)))
            {
                var docFactoryAttr = GetAttributeData(type, "dnSpy.Contracts.Documents.Tabs.ExportDocumentTabContentFactoryAttribute");
                var docFactoryOrder = docFactoryAttr is not null ? GetNamedDouble(docFactoryAttr, "Order", double.MaxValue) : double.MaxValue;
                _docFactories.Add(new LegacyDocFactoryDescriptor(record, type, composition, docFactoryOrder));
                features.Add(new ExtensionFeature("legacy-doc:" + type.FullName, string.Format(Localization.T("Document factory ({0})"), type.Name), Localization.T("Classic document tab content factory"), Localization.T("Documents")));
            }
            if (typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNode).IsAssignableFrom(type) ||
                typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNodeCollection).IsAssignableFrom(type) ||
                HasAttribute(type, "dnSpy.Contracts.Documents.Tabs.DocViewer.ExportDecompileNodeAttribute") ||
                HasAttribute(type, "dnSpy.Contracts.Documents.Tabs.DocViewer.ExportDecompileNodeCollectionAttribute") ||
                HasExportContract(type, typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNode)))
            {
                var decompileNodeAttr = GetAttributeData(type, "dnSpy.Contracts.Documents.Tabs.DocViewer.ExportDecompileNodeAttribute") ??
                    GetAttributeData(type, "dnSpy.Contracts.Documents.Tabs.DocViewer.ExportDecompileNodeCollectionAttribute");
                var decompileNodeOrder = decompileNodeAttr is not null ? GetNamedDouble(decompileNodeAttr, "Order", double.MaxValue) : double.MaxValue;
                _decompileNodes.Add(new LegacyDecompileNodeDescriptor(record, type, composition, decompileNodeOrder, extensionId));
                features.Add(new ExtensionFeature("legacy-decompile-node:" + type.FullName, type.Name, Localization.T("Classic tree node decompiler"), Localization.T("Decompilers")));
            }
            if (typeof(IDecompilerProvider).IsAssignableFrom(type) || HasExportContract(type, typeof(IDecompilerProvider)))
            {
                try
                {
                    var provider = composition.CreateInstance(type) as IDecompilerProvider;
                    if (provider is not null)
                    {
                        foreach (var decompiler in provider.Create())
                        {
                            if (decompiler is null) continue;
                            var name = string.IsNullOrWhiteSpace(decompiler.UniqueNameUI) ? decompiler.GenericNameUI : decompiler.UniqueNameUI;
                            if (string.IsNullOrWhiteSpace(name)) name = decompiler.GetType().Name;
                            var descriptor = new LegacyDecompilerDescriptor
                            {
                                ExtensionId = extensionId,
                                Name = name,
                                GenericName = decompiler.GenericNameUI ?? "",
                                UniqueGuid = SafeGuid(decompiler.UniqueGuid),
                                GenericGuid = SafeGuid(decompiler.GenericGuid),
                                Decompiler = decompiler,
                            };
                            _decompilers.Add(descriptor);
                            features.Add(new ExtensionFeature("legacy-decompiler:" + descriptor.UniqueGuid, string.Format(Localization.T("Decompiler: {0}"), name), Localization.T("Classic decompiler provider"), Localization.T("Decompilers")));
                        }
                    }
                }
                catch (Exception ex)
                {
                    _host.Log(string.Format(Localization.T("Classic decompiler provider '{0}' failed: {1}"), type.FullName, ex.Message), ExtensionLogLevel.Warning);
                }
            }
        }
        ReportUnsupportedExports(record, loadTypes, features);
    }

    private static readonly HashSet<string> HandledExportContractNames = new(StringComparer.Ordinal)
    {
        "dnSpy.Contracts.Extension.IExtension",
        "dnSpy.Contracts.Extension.IAutoLoaded",
        "dnSpy.Contracts.Menus.IMenu",
        "dnSpy.Contracts.Menus.IMenuItem",
        "dnSpy.Contracts.ToolBars.IToolBarButton",
        "dnSpy.Contracts.ToolBars.IToolBarObject",
        "dnSpy.Contracts.ToolWindows.App.IToolWindowContentProvider",
        "dnSpy.Contracts.Settings.Dialog.IAppSettingsPageProvider",
        "dnSpy.Contracts.Settings.Dialog.IAppSettingsModifiedListener",
        "dnSpy.Contracts.TreeView.ITreeNodeDataProvider",
        "dnSpy.Contracts.Documents.Tabs.IDocumentTabContentFactory",
        "dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNode",
        "dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNodeCollection",
        "dnSpy.Contracts.Decompiler.IDecompilerProvider",
        "dnSpy.Contracts.App.IAppCommandLineArgsHandler",
        "Microsoft.VisualStudio.Text.Classification.EditorFormatDefinition",
        "Microsoft.VisualStudio.Text.Classification.ClassificationFormatDefinition",
        "Microsoft.VisualStudio.Text.Classification.MarkerFormatDefinition",
        "Microsoft.VisualStudio.Text.Classification.ClassificationTypeDefinition",
        "Microsoft.VisualStudio.Utilities.ContentTypeDefinition",
    };

    private void RegisterVisualStudioExports(LegacyExtensionRecord record, List<Type> loadTypes, LegacyComposition composition,
        List<ExtensionFeature> features, string extensionId)
    {
        object? classificationObj = null, contentTypeObj = null, formatMapObj = null, editorFormatMapObj = null;
        _hostServices?.TryGet(typeof(Microsoft.VisualStudio.Text.Classification.IClassificationTypeRegistryService), out classificationObj);
        _hostServices?.TryGet(typeof(Microsoft.VisualStudio.Utilities.IContentTypeRegistryService), out contentTypeObj);
        _hostServices?.TryGet(typeof(Microsoft.VisualStudio.Text.Classification.IClassificationFormatMapService), out formatMapObj);
        _hostServices?.TryGet(typeof(Microsoft.VisualStudio.Text.Classification.IEditorFormatMapService), out editorFormatMapObj);
        var classificationTypes = classificationObj as Microsoft.VisualStudio.Text.Classification.IClassificationTypeRegistryService;
        var contentTypes = contentTypeObj as Microsoft.VisualStudio.Utilities.IContentTypeRegistryService;
        var formatMaps = formatMapObj as Microsoft.VisualStudio.Text.Classification.IClassificationFormatMapService;
        var editorFormatMaps = editorFormatMapObj as Microsoft.VisualStudio.Text.Classification.IEditorFormatMapService;

        foreach (var type in loadTypes)
        {
            // Static/instance field and property exports (DNSPY/VS convention for classification/content types).
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                RegisterDefinitionMember(record, type, field, field.FieldType, composition, features, classificationTypes, contentTypes);
            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                if (prop.GetIndexParameters().Length == 0)
                    RegisterDefinitionMember(record, type, prop, prop.PropertyType, composition, features, classificationTypes, contentTypes);

            // Exported EditorFormatDefinition / ClassificationFormatDefinition subclasses.
            if (type is { IsAbstract: false, IsInterface: false } &&
                typeof(Microsoft.VisualStudio.Text.Classification.EditorFormatDefinition).IsAssignableFrom(type))
            {
                try
                {
                    if (composition.CreateInstance(type) is Microsoft.VisualStudio.Text.Classification.EditorFormatDefinition definition)
                    {
                        var dictionary = definition.CreateResourceDictionary();
                        var formatNames = GetClassificationTypeNames(type.GetCustomAttributesData());
                        foreach (var formatName in formatNames)
                        {
                            var ct = classificationTypes?.GetClassificationType(formatName);
                            if (ct is null) continue;
                            var props = Microsoft.VisualStudio.Text.Formatting.TextFormattingRunProperties.FromResourceDictionary(dictionary);
                            formatMaps?.GetClassificationFormatMap("Default").SetTextProperties(ct, props);
                            try { editorFormatMaps?.GetEditorFormatMap("Default").SetProperties(formatName, dictionary); } catch { }
                        }
                        if (formatNames.Count > 0)
                            features.Add(new ExtensionFeature("legacy-format:" + type.FullName, type.Name, Localization.T("Classic text classification format definition"), Localization.T("Text Classification")));
                    }
                }
                catch (Exception ex)
                {
                    _host.Log(string.Format(Localization.T("Classic text format definition '{0}' failed: {1}"), type.FullName, ex.Message), ExtensionLogLevel.Warning);
                }
            }
        }
    }

    private void RegisterDefinitionMember(LegacyExtensionRecord record, Type declaringType, MemberInfo member, Type memberType,
        LegacyComposition composition, List<ExtensionFeature> features,
        Microsoft.VisualStudio.Text.Classification.IClassificationTypeRegistryService? classificationTypes,
        Microsoft.VisualStudio.Utilities.IContentTypeRegistryService? contentTypes)
    {
        List<CustomAttributeData> attrs;
        try { attrs = member.GetCustomAttributesData().ToList(); }
        catch { return; }
        var exportContracts = new List<string>();
        foreach (var data in attrs)
        {
            var attrName = SafeAttributeTypeName(data);
            if (attrName is not "System.ComponentModel.Composition.ExportAttribute" and not "System.ComponentModel.Composition.InheritedExportAttribute")
                continue;
            var contract = data.ConstructorArguments.Count > 0 ? data.ConstructorArguments[0].Value as Type : null;
            exportContracts.Add((contract ?? memberType).FullName ?? (contract ?? memberType).Name);
        }
        if (exportContracts.Count == 0)
            return;
        var name = GetMemberStringAttribute(attrs, "Microsoft.VisualStudio.Utilities.NameAttribute", "Name");
        if (string.IsNullOrWhiteSpace(name))
            return;

        if (exportContracts.Contains("Microsoft.VisualStudio.Text.Classification.ClassificationTypeDefinition") && classificationTypes is not null)
        {
            var bases = GetMemberStringAttributes(attrs, "Microsoft.VisualStudio.Utilities.BaseDefinitionAttribute", "BaseDefinition");
            var baseTypes = bases.Select(b => classificationTypes.GetClassificationType(b)).Where(t => t is not null).ToList();
            try
            {
                classificationTypes.CreateClassificationType(name!, baseTypes);
                features.Add(new ExtensionFeature("legacy-classification-type:" + name, name!, Localization.T("Classic text classification type"), Localization.T("Text Classification")));
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic classification type '{0}' failed: {1}"), name, ex.Message), ExtensionLogLevel.Warning);
            }
        }
        else if (exportContracts.Contains("Microsoft.VisualStudio.Utilities.ContentTypeDefinition") && contentTypes is not null)
        {
            var bases = GetMemberStringAttributes(attrs, "Microsoft.VisualStudio.Utilities.BaseDefinitionAttribute", "BaseDefinition");
            try
            {
                if (contentTypes.GetContentType(name!) is null)
                    contentTypes.AddContentType(name!, bases);
                features.Add(new ExtensionFeature("legacy-content-type:" + name, name!, Localization.T("Classic text content type"), Localization.T("Text Classification")));
            }
            catch (ArgumentException)
            {
                // Already registered (for example re-discovery); content type registries are global.
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic content type '{0}' failed: {1}"), name, ex.Message), ExtensionLogLevel.Warning);
            }
        }
    }

    private void ReportUnsupportedExports(LegacyExtensionRecord record, List<Type> loadTypes, List<ExtensionFeature> features)
    {
        var reported = new HashSet<string>(StringComparer.Ordinal);
        void Report(Type contract)
        {
            if (contract.Assembly == record.Assembly)
                return;
            var fullName = contract.FullName ?? contract.Name;
            if (HandledExportContractNames.Contains(fullName))
                return;
            if (contract.Namespace is null ||
                fullName.StartsWith("System.", StringComparison.Ordinal) ||
                fullName.StartsWith("dnlib", StringComparison.Ordinal) ||
                fullName.StartsWith("Microsoft.CSharp", StringComparison.Ordinal))
                return;
            if (!reported.Add(fullName))
                return;
            features.Add(new ExtensionFeature("legacy-unsupported:" + fullName, contract.Name,
                string.Format(Localization.T("Unsupported classic export contract: {0}"), fullName), Localization.T("Unsupported classic exports")));
            _host.WriteOutput(string.Format(Localization.T("Classic extension {0} exports unsupported contract {1} (feature unavailable)."), record.Name, fullName),
                ExtensionLogLevel.Warning, "Extensions");
        }

        foreach (var type in loadTypes)
        {
            try
            {
                foreach (var data in type.GetCustomAttributesData())
                {
                    var attrName = SafeAttributeTypeName(data);
                    if (attrName is "System.ComponentModel.Composition.ExportAttribute" or "System.ComponentModel.Composition.InheritedExportAttribute")
                    {
                        if (data.ConstructorArguments.Count > 0 && data.ConstructorArguments[0].Value is Type contract)
                            Report(contract);
                    }
                    else if (attrName is "dnSpy.Contracts.Extension.ExportExtensionAttribute")
                    {
                    }
                }
            }
            catch { }
            foreach (var member in type.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
            {
                if (member is not (FieldInfo or PropertyInfo))
                    continue;
                try
                {
                    foreach (var data in member.GetCustomAttributesData())
                    {
                        var attrName = SafeAttributeTypeName(data);
                        if (attrName is not "System.ComponentModel.Composition.ExportAttribute" and not "System.ComponentModel.Composition.InheritedExportAttribute")
                            continue;
                        if (data.ConstructorArguments.Count > 0 && data.ConstructorArguments[0].Value is Type contract)
                            Report(contract);
                    }
                }
                catch { }
            }
        }
    }

    private static string SafeAttributeTypeName(CustomAttributeData data)
    {
        try { return data.AttributeType.FullName ?? data.AttributeType.Name; }
        catch { return ""; }
    }

    private static List<string> GetClassificationTypeNames(IEnumerable<CustomAttributeData> attrs)
    {
        var result = new List<string>();
        foreach (var data in attrs)
        {
            if (SafeAttributeTypeName(data) != "Microsoft.VisualStudio.Text.Classification.ClassificationTypeAttribute")
                continue;
            string? names = null;
            foreach (var named in data.NamedArguments)
                if (named.MemberName == "ClassificationTypeNames")
                    names = named.TypedValue.Value as string;
            if (names is null && data.ConstructorArguments.Count > 0)
                names = data.ConstructorArguments[0].Value as string;
            if (string.IsNullOrWhiteSpace(names))
                continue;
            foreach (var part in names!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (part.Length > 0)
                    result.Add(part);
        }
        return result;
    }

    private static string? GetMemberStringAttribute(IEnumerable<CustomAttributeData> attrs, string attrFullName, string argName)
    {
        foreach (var data in attrs)
        {
            if (SafeAttributeTypeName(data) != attrFullName)
                continue;
            foreach (var named in data.NamedArguments)
                if (named.MemberName == argName && named.TypedValue.Value is string s)
                    return s;
            foreach (var ctor in data.ConstructorArguments)
                if (ctor.Value is string s)
                    return s;
        }
        return null;
    }

    private static List<string> GetMemberStringAttributes(IEnumerable<CustomAttributeData> attrs, string attrFullName, string argName)
    {
        var result = new List<string>();
        foreach (var data in attrs)
        {
            if (SafeAttributeTypeName(data) != attrFullName)
                continue;
            string? value = null;
            foreach (var named in data.NamedArguments)
                if (named.MemberName == argName && named.TypedValue.Value is string s)
                    value = s;
            if (value is null)
                foreach (var ctor in data.ConstructorArguments)
                    if (ctor.Value is string s)
                        value = s;
            if (!string.IsNullOrWhiteSpace(value))
                result.Add(value!);
        }
        return result;
    }

    private void AdaptMenuItem(LegacyExtensionRecord record, Type type, LegacyComposition composition,
        Dictionary<string, string> menus, List<ExtensionFeature> features, string extensionId)
    {
        var attr = GetAttributeData(type, "dnSpy.Contracts.Menus.ExportMenuItemAttribute");
        var ownerGuid = attr is not null ? GetNamedString(attr, "OwnerGuid") : null;
        var header = attr is not null ? GetNamedString(attr, "Header") : null;
        var gesture = attr is not null ? GetNamedString(attr, "InputGestureText") : null;
        var group = attr is not null ? GetNamedString(attr, "Group") : null;
        var order = attr is not null ? GetNamedDouble(attr, "Order", 0) : 0;
        var groupOrder = ParseGroupOrder(group);
        order = groupOrder * 100000 + order;
        var commandId = "legacy-menu:" + extensionId + ":" + (type.FullName ?? type.Name);
        IMenuItem? instance = null;
        Exception? createError = null;
        try
        {
            instance = composition.CreateInstance(type) as IMenuItem;
        }
        catch (Exception ex) { createError = ex; }
        if (instance is null)
        {
            if (createError is not null)
                _host.Log(string.Format(Localization.T("Classic menu item '{0}' could not be created: {1}"), type.FullName, createError.Message), ExtensionLogLevel.Warning);
            return;
        }
        var captured = instance;
        var defaultContext = CreateDefaultMenuContext(ownerGuid, null);
        var displayHeader = CleanMenuHeader(header ?? captured.GetHeader(defaultContext) ?? type.Name);
        var isContext = string.IsNullOrWhiteSpace(ownerGuid);
        var key = NormalizeShortcut(gesture ?? captured.GetInputGestureText(defaultContext));
        Func<ExtensionContextMenuContext, bool> canExecuteWithContext = live =>
        {
            try
            {
                var ctx = CreateDefaultMenuContext(ownerGuid, null, live.Target, live);
                return captured.IsVisible(ctx) && captured.IsEnabled(ctx);
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic menu item '{0}' predicate failed: {1}"), displayHeader, ex.Message), ExtensionLogLevel.Warning);
                return false;
            }
        };
        Action<ExtensionContextMenuContext> executeWithContext = live =>
        {
            try
            {
                var ctx = CreateDefaultMenuContext(ownerGuid, null, live.Target, live);
                captured.Execute(ctx);
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic menu item '{0}' failed: {1}"), displayHeader, ex), ExtensionLogLevel.Error);
            }
        };
        _host.RegisterCommand(new ExtensionCommand(commandId, displayHeader, () =>
        {
            var target = InferContextTarget();
            var ctx = CreateDefaultMenuContext(ownerGuid, null, target);
            try { captured.Execute(ctx); }
            catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic menu item '{0}' failed: {1}"), displayHeader, ex), ExtensionLogLevel.Error); }
        }, () => true, key, extensionId, canExecuteWithContext, executeWithContext));
        if (isContext)
        {
            foreach (var target in new[] { ExtensionContextMenuTarget.ExplorerTree, ExtensionContextMenuTarget.CodeDocument })
            {
                var capturedTarget = target;
                Func<ExtensionContextMenuContext, bool> predicate = live => canExecuteWithContext(live with { Target = capturedTarget });
                _host.RegisterContextMenuItem(new ExtensionContextMenuEntry(extensionId, target, displayHeader, commandId, predicate, key,
                    groupOrder + (int)(order % 100000)));
            }
        }
        else
        {
            var menuPath = ResolveMenuPath(ownerGuid!, menus);
            var path = string.IsNullOrWhiteSpace(menuPath) ? "Extensions/Legacy/" + displayHeader : menuPath + "/" + displayHeader;
            _host.RegisterMenuItem(new ExtensionMenuItem(extensionId, path, commandId, key, null, order));
        }
        features.Add(new ExtensionFeature("legacy-menu:" + commandId, displayHeader, Localization.T("Classic menu command"), Localization.T("Menus")));
    }

    private void AdaptToolBarButton(LegacyExtensionRecord record, Type type, LegacyComposition composition,
        List<ExtensionFeature> features, string extensionId)
    {
        IToolBarButton? button;
        try { button = composition.CreateInstance(type) as IToolBarButton; }
        catch (Exception ex)
        {
            _host.Log(string.Format(Localization.T("Classic toolbar button '{0}' could not be created: {1}"), type.FullName, ex.Message), ExtensionLogLevel.Warning);
            return;
        }
        if (button is null) return;
        var attr = GetAttributeData(type, "dnSpy.Contracts.ToolBars.ExportToolBarButtonAttribute");
        var header = attr is not null ? GetNamedString(attr, "Header") : null;
        var tooltip = attr is not null ? GetNamedString(attr, "ToolTip") : null;
        var order = attr is not null ? GetNamedDouble(attr, "Order", 0) : 0;
        var commandId = "legacy-toolbar:" + extensionId + ":" + (type.FullName ?? type.Name);
        var title = CleanMenuHeader(header ?? button.GetHeader(CreateDefaultToolBarContext()) ?? type.Name);
        _host.RegisterCommand(new ExtensionCommand(commandId, title, () =>
        {
            try { button.Execute(CreateDefaultToolBarContext()); }
            catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic toolbar command '{0}' failed: {1}"), title, ex), ExtensionLogLevel.Error); }
        }, () => button.IsEnabled(CreateDefaultToolBarContext()), null, extensionId));
        _host.RegisterToolBarItem(new ExtensionToolBarItem(extensionId, commandId, title, commandId, null,
            tooltip ?? button.GetToolTip(CreateDefaultToolBarContext()) ?? title, order));
        features.Add(new ExtensionFeature("legacy-toolbar:" + commandId, title, Localization.T("Classic toolbar button"), Localization.T("Toolbars")));
    }

    private void AdaptToolBarObject(LegacyExtensionRecord record, Type type, LegacyComposition composition,
        List<ExtensionFeature> features, string extensionId)
    {
        IToolBarObject? obj;
        try { obj = composition.CreateInstance(type) as IToolBarObject; }
        catch (Exception ex)
        {
            _host.Log(string.Format(Localization.T("Classic toolbar object '{0}' could not be created: {1}"), type.FullName, ex.Message), ExtensionLogLevel.Warning);
            return;
        }
        if (obj is null) return;
        var attr = GetAttributeData(type, "dnSpy.Contracts.ToolBars.ExportToolBarObjectAttribute");
        var order = attr is not null ? GetNamedDouble(attr, "Order", 0) : 0;
        var title = type.Name;
        var id = "legacy-toolbar-obj:" + extensionId + ":" + (type.FullName ?? type.Name);
        _host.RegisterToolBarItem(new ExtensionToolBarItem(extensionId, id, title, "", null, title, order, () =>
        {
            object? ui;
            try
            {
                var context = CreateDefaultToolBarContext();
                if (!obj.IsVisible(context))
                    return new StackPanel();
                ui = obj.GetUIObject(context, null);
            }
            catch (Exception ex)
            {
                _host.WriteOutput(string.Format(Localization.T("Classic toolbar object '{0}' failed to create its UI: {1}"), title, ex.Message), ExtensionLogLevel.Warning, "Extensions");
                return _uiAdapter!.CreateControl(string.Format(Localization.T("Classic toolbar object '{0}' failed: {1}"), title, ex.Message), title);
            }
            return _uiAdapter!.CreateControl(ui, title);
        }));
        features.Add(new ExtensionFeature("legacy-toolbar-obj:" + id, title, Localization.T("Classic toolbar object"), Localization.T("Toolbars")));
    }

    private void AdaptToolWindowProvider(LegacyExtensionRecord record, Type type, LegacyComposition composition,
        List<ExtensionFeature> features, string extensionId)
    {
        IToolWindowContentProvider? provider;
        try { provider = composition.CreateInstance(type) as IToolWindowContentProvider; }
        catch (Exception ex)
        {
            _host.Log(string.Format(Localization.T("Classic tool window provider '{0}' failed: {1}"), type.FullName, ex.Message), ExtensionLogLevel.Warning);
            return;
        }
        if (provider is null) return;
        IEnumerable<ToolWindowContentInfo> infos;
        try { infos = provider.ContentInfos ?? Array.Empty<ToolWindowContentInfo>(); }
        catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic tool window content infos failed: {0}"), ex.Message), ExtensionLogLevel.Warning); return; }
        foreach (var info in infos)
        {
            var guid = info.Guid;
            if (guid == Guid.Empty) continue;
            var id = "legacy:toolwindow:" + guid.ToString("D");
            ToolWindowContent? cached = null;
            ToolWindowContent? GetContent()
            {
                if (cached is not null) return cached;
                try { cached = provider.GetOrCreate(guid); }
                catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic tool window '{0}' failed: {1}"), guid, ex), ExtensionLogLevel.Warning); }
                return cached;
            }
            _toolWindowContentLookups[guid] = () => GetContent();
            var lifecycle = new LegacyToolWindowLifecycle(GetContent, _host, id);
            _toolWindowLifecycles[id] = lifecycle;
            var titleContent = GetContent();
            var title = titleContent?.Title;
            if (string.IsNullOrWhiteSpace(title)) title = string.Format(Localization.T("{0} Tool Window"), record.Name);
            _host.RegisterToolWindow(new ExtensionToolWindow(extensionId, id, title!, () =>
            {
                var content = lifecycle.EnsureContent();
                if (content is null)
                    return CreateLegacyMessageControl(string.Format(Localization.T("{0}\nThe classic extension did not create this tool window."), title));
                lifecycle.MarkVisible(content);
                var currentTitle = string.IsNullOrWhiteSpace(SafeTitle(content)) ? title! : SafeTitle(content)!;
                return CreateLegacyToolWindowControl(currentTitle, content);
            }));
            features.Add(new ExtensionFeature("legacy-toolwindow:" + id, title!, Localization.T("Classic dnSpy tool window"), Localization.T("Tool Windows")));
        }
    }

    private void AdaptSettingsPages(LegacyExtensionRecord record, Type type, LegacyComposition composition,
        List<ExtensionFeature> features, string extensionId)
    {
        dnSpy.Contracts.Settings.Dialog.IAppSettingsPageProvider? provider;
        try { provider = composition.CreateInstance(type) as dnSpy.Contracts.Settings.Dialog.IAppSettingsPageProvider; }
        catch (Exception ex)
        {
            _host.Log(string.Format(Localization.T("Classic settings page provider '{0}' failed: {1}"), type.FullName, ex.Message), ExtensionLogLevel.Warning);
            return;
        }
        if (provider is null) return;
        IEnumerable<AppSettingsPage> pages;
        try { pages = provider.Create() ?? Array.Empty<AppSettingsPage>(); }
        catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic settings page provider failed: {0}"), ex.Message), ExtensionLogLevel.Warning); return; }
        foreach (var page in pages)
        {
            if (page is null) continue;
            var title = string.IsNullOrWhiteSpace(page.Title) ? type.Name : page.Title;
            var id = "legacy:settings:" + page.Guid.ToString("D");
            _host.RegisterSettingsPage(new LegacySettingsPageAdapter(page, id, title, extensionId, _uiAdapter!, _settingsRefreshBatch));
            features.Add(new ExtensionFeature("legacy-settings:" + id, title, Localization.T("Classic options page"), Localization.T("Settings")));
        }
    }

    private void ApplyLegacyRefresh(LegacyAppRefreshSettings refresh)
    {
        if (refresh.Has(dnSpy.Contracts.Settings.Dialog.AppSettingsConstants.DISABLE_MEMORY_MAPPED_IO))
        {
            var vm = _host.OwnerViewModel;
            if (vm is not null)
            {
                try { vm.Settings.UseMemoryMappedIO = false; } catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic settings refresh failed: {0}"), ex.Message), ExtensionLogLevel.Warning); }
            }
        }
        foreach (var descriptor in _settingsModifiedListeners.OrderBy(d => d.Order).ThenBy(d => d.Type.FullName, StringComparer.Ordinal))
        {
            try
            {
                if (descriptor.Composition.CreateInstance(descriptor.Type) is dnSpy.Contracts.Settings.Dialog.IAppSettingsModifiedListener listener)
                    listener.OnSettingsModified(refresh);
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic settings listener '{0}' failed: {1}"), descriptor.Type.FullName, ex.Message), ExtensionLogLevel.Warning);
            }
        }
    }

    private static Control CreateLegacyMessageControl(string message) => new TextBlock
    {
        Text = message,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(10),
        Foreground = new SolidColorBrush(ThemeManager.Current.TextPrimary),
    };

    private static string? SafeTitle(ToolWindowContent content)
    {
        try { return content.Title; } catch { return null; }
    }

    private Control CreateLegacyToolWindowControl(string title, ToolWindowContent content)
    {
        object? ui;
        try { ui = content.UIObject; }
        catch (Exception ex)
        {
            return _uiAdapter!.CreateControl(string.Format(Localization.T("Could not create UI: {0}"), ex.Message), title);
        }
        return _uiAdapter!.CreateControl(ui, title);
    }

    private ExtensionContextMenuTarget InferContextTarget()
    {
        var vm = _host.OwnerViewModel;
        if (vm is null)
            return ExtensionContextMenuTarget.ExplorerTree;
        if (vm.Explorer.SelectedNode is { IsPlaceholder: false })
            return ExtensionContextMenuTarget.ExplorerTree;
        return vm.ActiveDocument is not null ? ExtensionContextMenuTarget.CodeDocument : ExtensionContextMenuTarget.ExplorerTree;
    }

    private ExtensionContextMenuContext CaptureLiveContext(ExtensionContextMenuTarget target)
    {
        var vm = _host.OwnerViewModel;
        if (target == ExtensionContextMenuTarget.CodeDocument)
        {
            var doc = vm?.ActiveDocument;
            return new ExtensionContextMenuContext(
                ExtensionContextMenuTarget.CodeDocument,
                doc?.Assembly,
                doc?.Node,
                doc?.EntityToken ?? doc?.Node?.Token ?? 0,
                doc?.Kind.ToString(),
                doc?.IsModified == true,
                doc?.IsEditableIl == true);
        }
        var selected = vm?.Explorer.SelectedNode is { IsPlaceholder: false } node ? node.Node : null;
        return new ExtensionContextMenuContext(
            ExtensionContextMenuTarget.ExplorerTree,
            selected?.Assembly,
            selected,
            selected?.Token ?? 0,
            null,
            false,
            false);
    }

    private IMenuItemContext CreateDefaultMenuContext(string? ownerGuid, object? extra, ExtensionContextMenuTarget target = ExtensionContextMenuTarget.ExplorerTree, ExtensionContextMenuContext? live = null)
    {
        Guid menuGuid;
        if (string.IsNullOrWhiteSpace(ownerGuid))
            menuGuid = Guid.TryParse(MenuConstants.CTX_MENU_GUID, out var ctxg) ? ctxg : Guid.NewGuid();
        else
            menuGuid = Guid.TryParse(ownerGuid, out var mg) ? mg : Guid.NewGuid();
        var actualTarget = live?.Target ?? target;
        var effective = live ?? CaptureLiveContext(actualTarget);
        var creatorGuidText = actualTarget == ExtensionContextMenuTarget.CodeDocument
            ? MenuConstants.GUIDOBJ_DOCUMENTVIEWERCONTROL_GUID
            : MenuConstants.GUIDOBJ_DOCUMENTS_TREEVIEW_GUID;
        var creatorGuid = Guid.TryParse(creatorGuidText, out var cg) ? cg : Guid.Empty;
        var objs = new List<GuidObject>();
        var vm = _host.OwnerViewModel;
        var nodes = new List<TreeNodeData>();
        var codeDocument = actualTarget == ExtensionContextMenuTarget.CodeDocument ? vm?.ActiveDocument : null;
        if (actualTarget == ExtensionContextMenuTarget.ExplorerTree)
        {
            var selectedNodes = vm?.Explorer.GetSelectedNodes()
                .Select(n => n.Node)
                .Where(n => n.Assembly is not null)
                .ToList() ?? new List<AssemblyTreeNode>();
            if (effective.Node is { } liveNode && liveNode.Assembly is not null)
            {
                nodes.Add(LegacyContextTreeNodes.FromAssemblyNode(liveNode));
                // Preserve multi-selection when the live context node is part of the current explorer selection.
                if (selectedNodes.Any(n => ReferenceEquals(n, liveNode) ||
                    (n.Token == liveNode.Token && ReferenceEquals(n.Assembly, liveNode.Assembly) && n.Kind == liveNode.Kind)))
                {
                    foreach (var other in selectedNodes)
                    {
                        if (ReferenceEquals(other, liveNode) || (other.Token == liveNode.Token && ReferenceEquals(other.Assembly, liveNode.Assembly) && other.Kind == liveNode.Kind))
                            continue;
                        nodes.Add(LegacyContextTreeNodes.FromAssemblyNode(other));
                    }
                }
            }
            else
            {
                foreach (var selectedNode in selectedNodes)
                    nodes.Add(LegacyContextTreeNodes.FromAssemblyNode(selectedNode));
            }
        }
        else
        {
            if (codeDocument is not null)
                nodes.Add(LegacyContextTreeNodes.FromCodeDocument(codeDocument));
            else if (effective.Node is { } liveNode)
                nodes.Add(LegacyContextTreeNodes.FromAssemblyNode(liveNode));
            else if (effective.Token != 0)
                nodes.Add(new LegacyBridgeNode("Document", MapContextTokenGuid(effective.Token),
                    new NodePathName(MapContextTokenGuid(effective.Token), "document"), new LegacyBridgeTokenProvider(effective.Token)));
        }
        object? creatorObject = actualTarget == ExtensionContextMenuTarget.CodeDocument
            ? (codeDocument is not null ? new LegacyDocumentViewerContext(codeDocument) : null)
            : _documentTreeView;
        var creator = new GuidObject(creatorGuid, creatorObject);
        objs.Add(creator);
        if (nodes.Count > 0)
        {
            objs.Add(new GuidObject(MenuConstants.GUIDOBJ_TREEVIEW_NODES_ARRAY_GUID, nodes.ToArray()));
            foreach (var treeNode in nodes)
                objs.Add(new GuidObject(MenuConstants.GUIDOBJ_UNKNOWN_GUID, treeNode));
        }
        if (actualTarget == ExtensionContextMenuTarget.CodeDocument)
        {
            var viewer = codeDocument is not null ? new LegacyDocumentViewerContext(codeDocument) : null;
            if (viewer is not null)
                objs.Add(new GuidObject(MenuConstants.GUIDOBJ_DOCUMENTVIEWER_GUID, viewer));
            var token = effective.Token != 0 ? effective.Token : codeDocument?.EntityToken ?? codeDocument?.Node?.Token ?? 0;
            if (token != 0)
                objs.Add(new GuidObject(MenuConstants.GUIDOBJ_CODE_REFERENCE_GUID, new dnSpy.Contracts.Documents.Tabs.DocViewer.TextReference(
                    new LegacyBridgeTokenProvider(token), codeDocument?.Title ?? effective.DocumentKind)));
        }
        else
        {
            var tokenNode = nodes.OfType<dnSpy.Contracts.TreeView.IMDTokenNode>().FirstOrDefault(n => n.Reference is not null && n.Reference.MDToken.Raw != 0);
            if (tokenNode?.Reference is { } tokenRef)
                objs.Add(new GuidObject(MenuConstants.GUIDOBJ_CODE_REFERENCE_GUID, new dnSpy.Contracts.Documents.Tabs.DocViewer.TextReference(
                    tokenRef, tokenNode.ToString())));
        }
        if (extra is not null)
            objs.Add(new GuidObject(creatorGuid, extra));
        return new LegacyMenuItemContext(menuGuid, creator, objs);
    }

    private static Guid MapContextTokenGuid(int token)
    {
        var table = (uint)token >> 24;
        var guid = table switch
        {
            0x06 => DocumentTreeViewConstants.METHOD_NODE_GUID,
            0x02 => DocumentTreeViewConstants.TYPE_NODE_GUID,
            0x04 => DocumentTreeViewConstants.FIELD_NODE_GUID,
            0x17 => DocumentTreeViewConstants.PROPERTY_NODE_GUID,
            0x14 => DocumentTreeViewConstants.EVENT_NODE_GUID,
            _ => DocumentTreeViewConstants.PEDOCUMENT_NODE_GUID,
        };
        return Guid.TryParse(guid, out var value) ? value : Guid.Empty;
    }

    private IToolBarItemContext CreateDefaultToolBarContext() => new LegacyToolBarContext();

    private static string ResolveMenuPath(string ownerGuid, Dictionary<string, string> menus)
    {
        if (menus.TryGetValue(ownerGuid, out var custom))
            return custom;
        if (string.Equals(ownerGuid, MenuConstants.APP_MENU_FILE_GUID, StringComparison.OrdinalIgnoreCase)) return "File";
        if (string.Equals(ownerGuid, MenuConstants.APP_MENU_EDIT_GUID, StringComparison.OrdinalIgnoreCase)) return "Edit";
        if (string.Equals(ownerGuid, MenuConstants.APP_MENU_VIEW_GUID, StringComparison.OrdinalIgnoreCase)) return "View";
        if (string.Equals(ownerGuid, MenuConstants.APP_MENU_DEBUG_GUID, StringComparison.OrdinalIgnoreCase)) return "Debug";
        if (string.Equals(ownerGuid, MenuConstants.APP_MENU_WINDOW_GUID, StringComparison.OrdinalIgnoreCase)) return "Window";
        if (string.Equals(ownerGuid, MenuConstants.APP_MENU_HELP_GUID, StringComparison.OrdinalIgnoreCase)) return "Help";
        if (string.Equals(ownerGuid, MenuConstants.APP_MENU_GUID, StringComparison.OrdinalIgnoreCase)) return "Extensions";
        return "Extensions";
    }

    private static string CleanMenuHeader(string? header)
    {
        var text = (header ?? "").Replace("_", "").Trim();
        if (text.StartsWith("res:", StringComparison.OrdinalIgnoreCase))
        {
            var key = text[4..];
            try { return Localization.T(key); } catch { return key; }
        }
        return string.IsNullOrWhiteSpace(text) ? Localization.T("Extension Command") : text;
    }

    private static string? NormalizeShortcut(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        return text.Trim();
    }

    private static double ParseGroupOrder(string? group)
    {
        if (string.IsNullOrWhiteSpace(group)) return 0;
        var comma = group.IndexOf(',');
        var number = comma >= 0 ? group[..comma].Trim() : group.Trim();
        return double.TryParse(number, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : 0;
    }

    private static double SafeOrder(IAppCommandLineArgsHandler handler)
    {
        try { return handler.Order; } catch { return 0; }
    }

    private static Guid SafeGuid(Guid guid) => guid;

    private void RecordFailure(string extensionId, string typeName, string engineName, string? path, string message, string text)
    {
        _failures.Add(new ExtensionLoadFailure(extensionId, typeName, engineName, path, message, text));
    }

    private static bool CheckLegacyConfig(string assemblyPath, out string? error)
    {
        error = null;
        var xmlPath = assemblyPath + ".xml";
        if (!File.Exists(xmlPath))
            return true;
        try
        {
            var root = XDocument.Load(xmlPath).Root;
            if (root is null || root.Name.LocalName != "extension")
                return true;
            // Classic extension XML declares the old dnSpy version (for example 6.6.0), which is
            // independent of this rebuild's 1.x version, so do not reject on <version>.
            var fwText = root.Elements().FirstOrDefault(e => e.Name.LocalName == "framework-version")?.Value?.Trim();
            if (!string.IsNullOrEmpty(fwText) && Version.TryParse(fwText, out var fwMin))
            {
                var currentFw = Environment.Version;
                if (fwMin > new Version(currentFw.Major, currentFw.Minor, Math.Max(0, currentFw.Build)))
                {
                    error = string.Format(Localization.T("requires .NET framework version {0} (current {1})"), fwMin, currentFw);
                    return false;
                }
            }
            var osText = root.Elements().FirstOrDefault(e => e.Name.LocalName == "os-version")?.Value?.Trim();
            if (!string.IsNullOrEmpty(osText) && OperatingSystem.IsLinux() && !osText.Contains("linux", StringComparison.OrdinalIgnoreCase))
            {
                if (!Version.TryParse(osText, out var osMin) || osMin > Environment.OSVersion.Version)
                {
                    error = string.Format(Localization.T("requires OS '{0}' (Linux host)"), osText);
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            error = string.Format(Localization.T("invalid extension config XML: {0}"), ex.Message);
            return false;
        }
    }

    private static List<Type> GetLoadableTypes(Assembly assembly, string path)
    {
        try
        {
            return assembly.GetTypes().ToList();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>().ToList();
        }
        catch
        {
            return new List<Type>();
        }
    }

    private static bool HasExportAttributes(Type type)
    {
        if (HasAttribute(type, "System.ComponentModel.Composition.ExportAttribute") ||
            HasAttribute(type, "System.ComponentModel.Composition.InheritedExportAttribute"))
            return true;
        foreach (var fullName in new[]
        {
            "dnSpy.Contracts.Extension.ExportExtensionAttribute",
            "dnSpy.Contracts.Extension.ExportAutoLoadedAttribute",
            "dnSpy.Contracts.Menus.ExportMenuItemAttribute",
            "dnSpy.Contracts.Menus.ExportMenuAttribute",
            "dnSpy.Contracts.ToolBars.ExportToolBarButtonAttribute",
            "dnSpy.Contracts.ToolBars.ExportToolBarObjectAttribute",
            "dnSpy.Contracts.TreeView.ExportTreeNodeDataProviderAttribute",
            "dnSpy.Contracts.Documents.Tabs.ExportDocumentTabContentFactoryAttribute",
        })
        {
            if (HasAttribute(type, fullName))
                return true;
        }
        return false;
    }

    internal static bool HasAttribute(Type type, string fullName)
    {
        try
        {
            foreach (var data in type.GetCustomAttributesData())
                if (string.Equals(data.AttributeType.FullName, fullName, StringComparison.Ordinal))
                    return true;
        }
        catch { }
        try
        {
            foreach (var attr in type.GetCustomAttributes(inherit: false))
                if (string.Equals(attr.GetType().FullName, fullName, StringComparison.Ordinal))
                    return true;
        }
        catch { }
        return false;
    }

    internal static CustomAttributeData? GetAttributeData(Type type, string fullName)
    {
        try
        {
            return type.GetCustomAttributesData().FirstOrDefault(d => string.Equals(d.AttributeType.FullName, fullName, StringComparison.Ordinal));
        }
        catch
        {
            return null;
        }
    }

    internal static string? GetNamedString(CustomAttributeData data, string name)
    {
        foreach (var arg in data.NamedArguments)
            if (string.Equals(arg.MemberName, name, StringComparison.Ordinal))
                return arg.TypedValue.Value?.ToString();
        foreach (var arg in data.ConstructorArguments)
            if (arg.Value is string s)
                return s;
        return null;
    }

    internal static double GetNamedDouble(CustomAttributeData data, string name, double defaultValue)
    {
        foreach (var arg in data.NamedArguments)
            if (string.Equals(arg.MemberName, name, StringComparison.Ordinal))
            {
                try { return Convert.ToDouble(arg.TypedValue.Value, CultureInfo.InvariantCulture); }
                catch { return defaultValue; }
            }
        return defaultValue;
    }

    internal static bool HasExportContract(Type type, Type contract)
    {
        try
        {
            foreach (var data in type.GetCustomAttributesData())
            {
                if (string.Equals(data.AttributeType.FullName, "System.ComponentModel.Composition.ExportAttribute", StringComparison.Ordinal) ||
                    string.Equals(data.AttributeType.FullName, "System.ComponentModel.Composition.InheritedExportAttribute", StringComparison.Ordinal))
                {
                    var ct = data.ConstructorArguments.Count > 0 ? data.ConstructorArguments[0].Value as Type : null;
                    if (ct == contract || (ct is null && type.IsAssignableTo(contract)))
                        return true;
                }
            }
        }
        catch { }
        return type.IsAssignableTo(contract);
    }

    private static double GetOrder(Type type)
    {
        var data = GetAttributeData(type, "dnSpy.Contracts.Extension.ExportExtensionAttribute");
        if (data is not null)
            return GetNamedDouble(data, "Order", double.MaxValue);
        return 0;
    }
}

internal sealed class LegacyAssemblyContext
{
    public LegacyAssemblyLoadContext Context { get; }
    public Assembly Assembly { get; }
    public string Path { get; }
    public LegacyAssemblyContext(LegacyAssemblyLoadContext context, Assembly assembly, string path)
    {
        Context = context;
        Assembly = assembly;
        Path = path;
    }
}

internal sealed class LegacyExtensionRecord
{
    public string Id { get; }
    public string Name { get; }
    public string Path { get; }
    public IExtension? Extension { get; }
    public LegacyComposition Composition { get; }
    public Assembly Assembly { get; }
    public LegacyExtensionRecord(string id, string name, string path, IExtension? extension, LegacyComposition composition, Assembly assembly)
    {
        Id = id;
        Name = name;
        Path = path;
        Extension = extension;
        Composition = composition;
        Assembly = assembly;
    }
}

internal sealed class LegacySettingsModifiedListenerDescriptor
{
    public LegacyExtensionRecord Record { get; }
    public Type Type { get; }
    public LegacyComposition Composition { get; }
    public double Order { get; }
    public string ExtensionId { get; }
    public LegacySettingsModifiedListenerDescriptor(LegacyExtensionRecord record, Type type, LegacyComposition composition, double order, string extensionId)
    {
        Record = record;
        Type = type;
        Composition = composition;
        Order = order;
        ExtensionId = extensionId;
    }
}

internal sealed class LegacyDecompileNodeDescriptor
{
    public LegacyExtensionRecord Record { get; }
    public Type Type { get; }
    public LegacyComposition Composition { get; }
    public double Order { get; }
    public string ExtensionId { get; }
    public LegacyDecompileNodeDescriptor(LegacyExtensionRecord record, Type type, LegacyComposition composition, double order, string extensionId)
    {
        Record = record;
        Type = type;
        Composition = composition;
        Order = order;
        ExtensionId = extensionId;
    }
}

internal sealed class LegacyDocFactoryDescriptor
{
    public LegacyExtensionRecord Record { get; }
    public Type Type { get; }
    public LegacyComposition Composition { get; }
    public double Order { get; }
    public LegacyDocFactoryDescriptor(LegacyExtensionRecord record, Type type, LegacyComposition composition, double order = double.MaxValue)
    {
        Record = record;
        Type = type;
        Composition = composition;
        Order = order;
    }
}

internal sealed class LegacyTreeProviderDescriptor
{
    public LegacyExtensionRecord Record { get; }
    public Type Type { get; }
    public LegacyComposition Composition { get; }
    public string? OwnerGuid { get; }
    public double Order { get; }
    public string ExtensionId { get; }
    public LegacyTreeProviderDescriptor(LegacyExtensionRecord record, Type type, LegacyComposition composition, string? ownerGuid, double order, string extensionId)
    {
        Record = record;
        Type = type;
        Composition = composition;
        OwnerGuid = ownerGuid;
        Order = order;
        ExtensionId = extensionId;
    }
}

internal sealed class LegacyTreeProvider : IAssemblyTreeExtensionProvider
{
    private readonly IReadOnlyList<LegacyTreeProviderDescriptor> _descriptors;
    private readonly ExtensionHost _host;
    private readonly LegacyExtensionHost _owner;
    private readonly LegacyTreeView _classicTreeView = new(new Guid("B7A4E7D2-3C28-4E4C-9A8C-6E6E7F4B5C11"), new TreeViewOptions());
    public LegacyTreeProvider(IReadOnlyList<LegacyTreeProviderDescriptor> descriptors, ExtensionHost host, LegacyExtensionHost owner)
    {
        _descriptors = descriptors;
        _host = host;
        _owner = owner;
    }

    public IReadOnlyList<AssemblyTreeNode> GetChildren(LoadedAssembly assembly, ModuleDef? module)
    {
        var result = new List<AssemblyTreeNode>();
        var targetGuid = module is null ? DocumentTreeViewConstants.ASSEMBLY_NODE_GUID : DocumentTreeViewConstants.MODULE_NODE_GUID;
        foreach (var descriptor in _descriptors.OrderBy(d => d.Order).ThenBy(d => d.Type.FullName, StringComparer.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(descriptor.OwnerGuid))
            {
                if (module is not null) continue;
            }
            else if (!Guid.TryParse(descriptor.OwnerGuid, out var ownerGuid))
                continue;
            else if (!string.Equals(ownerGuid.ToString(), targetGuid, StringComparison.OrdinalIgnoreCase))
                continue;
            ITreeNodeDataProvider? provider;
            try { provider = descriptor.Composition.CreateInstance(descriptor.Type) as ITreeNodeDataProvider; }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic tree node provider '{0}' failed: {1}"), descriptor.Type.FullName, ex.Message), ExtensionLogLevel.Warning);
                continue;
            }
            if (provider is null) continue;
            try
            {
                var owner = new LegacyOwnerTreeNode(assembly, module);
                var nodes = provider.Create(new TreeNodeDataProviderContext(owner)) ?? Array.Empty<TreeNodeData>();
                foreach (var oldNode in nodes)
                {
                    if (oldNode is null) continue;
                    result.Add(ConvertNode(oldNode, assembly, descriptor.ExtensionId, null));
                }
            }
            catch (Exception ex)
            {
                _host.Log(string.Format(Localization.T("Classic tree node provider '{0}' failed while creating nodes: {1}"), descriptor.Type.FullName, ex.Message), ExtensionLogLevel.Warning);
            }
        }
        return result;
    }

    private AssemblyTreeNode ConvertNode(TreeNodeData node, LoadedAssembly assembly, string extensionId, LegacyTreeViewNode? classicParent)
    {
        var classicNode = (LegacyTreeViewNode)_classicTreeView.Create(node);
        if (classicParent is not null)
            classicParent.AddChild(classicNode);
        else
            _classicTreeView.Root.AddChild(classicNode);
        try { node.Initialize(); }
        catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic tree node '{0}' failed to initialize: {1}"), node.GetType().FullName, ex.Message), ExtensionLogLevel.Warning); }
        var text = SafeNodeText(node);
        var icon = node.Icon.Name;
        var bridge = new LegacyTreeNodeContent(node, assembly, this, _owner);
        return AssemblyTreeNode.CreateExtensionNode(
            text,
            text,
            assembly,
            string.IsNullOrWhiteSpace(icon) ? "Folder" : icon,
            bridge,
            () => GetSortedChildren(node).Select(c => ConvertNode(c, assembly, extensionId, classicNode)).ToList(),
            node.ShowExpander(true) || node is DocumentTreeNodeData);
    }

    private List<TreeNodeData> GetSortedChildren(TreeNodeData node)
    {
        List<TreeNodeData> children;
        try { children = node.CreateChildren().Where(c => c is not null).ToList(); }
        catch (Exception ex)
        {
            _host.Log(string.Format(Localization.T("Classic tree node '{0}' failed to create children: {1}"), node.GetType().FullName, ex.Message), ExtensionLogLevel.Warning);
            return new List<TreeNodeData>();
        }
        // Baseline groups children by their ITreeNodeGroup.Order and uses the group's comparer.
        children.Sort(CompareTreeNodes);
        return children;
    }

    private static int CompareTreeNodes(TreeNodeData x, TreeNodeData y)
    {
        if (ReferenceEquals(x, y)) return 0;
        ITreeNodeGroup? gx = null, gy = null;
        try { gx = x.TreeNodeGroup; } catch { }
        try { gy = y.TreeNodeGroup; } catch { }
        var ox = gx?.Order ?? double.MaxValue;
        var oy = gy?.Order ?? double.MaxValue;
        var c = ox.CompareTo(oy);
        if (c != 0) return c;
        var comparer = gx ?? gy;
        if (comparer is not null)
        {
            try
            {
                c = comparer.Compare(x, y);
                if (c != 0) return c;
            }
            catch { }
        }
        return StringComparer.OrdinalIgnoreCase.Compare(SafeNodeText(x), SafeNodeText(y));
    }

    internal static string SafeNodeText(TreeNodeData node)
    {
        try
        {
            if (node is DocumentTreeNodeData doc)
            {
                try
                {
                    var text = doc.ToString(null!, DocumentNodeWriteOptions.Title);
                    if (!string.IsNullOrWhiteSpace(text)) return text;
                }
                catch { }
            }
            var obj = node.Text;
            var str = obj as string ?? obj?.ToString();
            if (!string.IsNullOrWhiteSpace(str)) return str!;
        }
        catch { }
        try { return node.ToString() ?? node.GetType().Name; }
        catch { return node.GetType().Name; }
    }
}

internal sealed class LegacyOwnerTreeNode : ITreeNode
{
    private readonly List<ITreeNode> _children = new();
    private readonly LegacyTreeView _treeView = new(new Guid("E0ABA20F-5CD7-4CFD-A9D4-F9F3C655DD4A"), new TreeViewOptions());
    public ITreeView TreeView => _treeView;
    public TreeNodeData Data { get; }
    public ITreeNode? Parent => null;
    public IList<ITreeNode> Children => _children;
    public IEnumerable<TreeNodeData> DataChildren => _children.Select(c => c.Data);
    public bool LazyLoading { get; set; }
    public bool IsExpanded { get; set; }
    public bool IsHidden { get; set; }
    public bool IsVisible => true;
    public LegacyOwnerTreeNode(LoadedAssembly? assembly, ModuleDef? module)
    {
        if (assembly is not null)
        {
            var document = new LegacyHostDocument
            {
                Filename = module is not null ? assembly.GetModulePath(module) : assembly.Path,
                AssemblyDef = assembly.Assembly,
                ModuleDef = module ?? assembly.Module,
            };
            Data = module is null ? new AssemblyDocumentNode(document) : new ModuleDocumentNode(document);
        }
        else
        {
            Data = new LegacyRootTreeNodeData(new Guid("E0D1E8A9-4470-4CB8-8DD7-11708EA6ED44"));
        }
    }
    public void EnsureChildrenLoaded() { }
    public void RefreshUI() => Data.OnRefreshUI();
    public void Update() => Data.OnChildrenChanged(_children.Select(c => c.Data).ToArray(), Array.Empty<TreeNodeData>());
    public void AddChild(ITreeNode node) { if (node is not null) { _children.Add(node); Data.OnChildrenChanged(new[] { node.Data }, Array.Empty<TreeNodeData>()); } }
    public void AddChild(TreeNodeData data) => AddChild(new LegacyTreeViewNode(_treeView, data));
    public IEnumerable<ITreeNode> Descendants() { foreach (var c in _children) { yield return c; foreach (var d in c.Descendants()) yield return d; } }
    public IEnumerable<ITreeNode> DescendantsAndSelf() { yield return this; foreach (var d in Descendants()) yield return d; }
}

internal sealed class LegacyTreeNodeContent : IExtensionTreeNodeContent
{
    private readonly TreeNodeData _node;
    private readonly LoadedAssembly _assembly;
    private readonly LegacyTreeProvider _provider;
    private readonly LegacyExtensionHost _owner;
    public TreeNodeData ClassicNode => _node;
    public LegacyTreeNodeContent(TreeNodeData node, LoadedAssembly assembly, LegacyTreeProvider provider, LegacyExtensionHost owner)
    {
        _node = node;
        _assembly = assembly;
        _provider = provider;
        _owner = owner;
    }
    public string DocumentTitle => _owner.TryCreateDocumentFromFactories(_node).Title ?? LegacyTreeProvider.SafeNodeText(_node);
    public string? GetDocumentText()
    {
        var fromFactory = _owner.TryCreateDocumentFromFactories(_node);
        if (!string.IsNullOrWhiteSpace(fromFactory.Text))
            return fromFactory.Text;
        var decompiled = _owner.TryDecompileTreeNode(_node);
        if (!string.IsNullOrWhiteSpace(decompiled))
            return decompiled;
        if (_node is DocumentTreeNodeData doc)
        {
            try
            {
                var text = doc.ToString(null!, DocumentNodeWriteOptions.None);
                if (!string.IsNullOrWhiteSpace(text)) return text;
            }
            catch { }
        }
        var textValue = _node.Text;
        return textValue as string ?? textValue?.ToString() ?? _node.ToString();
    }
    public bool Activate()
    {
        try { return _node.Activate(); }
        catch { return false; }
    }
}

internal sealed class LegacyDocumentTabContentFactoryContext : IDocumentTabContentFactoryContext
{
    public DocumentTreeNodeData[] Nodes { get; }
    public LegacyDocumentTabContentFactoryContext(TreeNodeData node)
        : this(node is DocumentTreeNodeData doc ? new[] { doc } : Array.Empty<DocumentTreeNodeData>()) { }
    public LegacyDocumentTabContentFactoryContext(DocumentTreeNodeData[] nodes)
    {
        Nodes = nodes ?? Array.Empty<DocumentTreeNodeData>();
    }
}

internal sealed class LegacyDocumentTabUIContextLocator : IDocumentTabUIContextLocator
{
    private readonly Dictionary<object, object> _items = new();
    public T Get<T>() where T : class
    {
        if (_items.TryGetValue(typeof(T), out var existing) && existing is T typed)
            return typed;
        return Get(typeof(T), false, () => (T)CreateDefault(typeof(T)))!;
    }
    public T Get<T>(object key, Func<T> creator) where T : class => Get(key, false, creator);
    public T Get<T>(object key, bool useStrongReference, Func<T> creator) where T : class
    {
        if (_items.TryGetValue(key, out var existing) && existing is T typed)
            return typed;
        var created = creator();
        _items[key] = created;
        return created;
    }
    private static object CreateDefault(Type type)
    {
        if (type.IsAbstract || type.IsInterface)
            return null!;
        return Activator.CreateInstance(type)!;
    }
}

internal sealed class LegacyShowContext : IShowContext
{
    public DocumentTabUIContext UIContext { get; }
    public bool IsRefresh => false;
    public Action<ShowTabContentEventArgs>? OnShown { get; set; }
    public object? Tag { get; set; }
    public LegacyShowContext(DocumentTabUIContext uiContext) => UIContext = uiContext;
}

internal sealed class LegacyAppRefreshSettings : dnSpy.Contracts.Settings.Dialog.IAppRefreshSettings
{
    private readonly Dictionary<Guid, object?> _values = new();
    public void Add(Guid guid, object? value = null) => _values[guid] = value;
    public bool Has(Guid guid) => _values.ContainsKey(guid);
    public object? GetValue(Guid guid) => _values.TryGetValue(guid, out var value) ? value : null;
    public IEnumerable<Guid> Keys => _values.Keys;
    public void MergeFrom(LegacyAppRefreshSettings other)
    {
        foreach (var kv in other._values)
            _values[kv.Key] = kv.Value;
    }
    public void Clear() => _values.Clear();
}

internal sealed class LegacySettingsRefreshBatch
{
    private readonly object _lock = new();
    private readonly LegacyAppRefreshSettings _refresh = new();
    private readonly Action<LegacyAppRefreshSettings> _dispatch;
    private bool _hasPending;

    public LegacySettingsRefreshBatch(Action<LegacyAppRefreshSettings> dispatch) => _dispatch = dispatch;

    /// <summary>All classic pages are adapted once per extension discovery; no per-dialog count needed.</summary>
    public void RegisterPage() { }

    public void PageApplied(LegacyAppRefreshSettings refresh)
    {
        lock (_lock)
        {
            _hasPending = true;
            _refresh.MergeFrom(refresh);
        }
    }

    /// <summary>
    /// Called once for every classic page after the dialog closed with OK/Apply. All page OnApply
    /// methods already ran before the dialog closes, so the first completion dispatches the merged
    /// refresh once and clears it; later completions in the same dialog are no-ops. Cancel never
    /// reaches this method, so no stale refresh is left pending for the next dialog.
    /// </summary>
    public void PageCompleted()
    {
        LegacyAppRefreshSettings? dispatchRefresh = null;
        lock (_lock)
        {
            if (!_hasPending)
                return;
            dispatchRefresh = new LegacyAppRefreshSettings();
            dispatchRefresh.MergeFrom(_refresh);
            _refresh.Clear();
            _hasPending = false;
        }
        _dispatch(dispatchRefresh);
    }
}

internal sealed class LegacySettingsPageAdapter : AbstractionsIAppSettingsPageProvider
{
    private readonly AppSettingsPage _page;
    private readonly LegacyUiObjectAdapter _adapter;
    private readonly LegacySettingsRefreshBatch? _refreshBatch;
    private object? _uiObject;
    private object? _view;
    private bool _loaded;
    private LegacyAppRefreshSettings? _pendingRefresh;

    public LegacySettingsPageAdapter(AppSettingsPage page, string id, string title, string extensionId, LegacyUiObjectAdapter adapter, LegacySettingsRefreshBatch? refreshBatch = null)
    {
        _page = page;
        _adapter = adapter;
        _refreshBatch = refreshBatch;
        _refreshBatch?.RegisterPage();
        Id = id;
        Title = title;
        ExtensionId = extensionId;
    }
    public string Id { get; }
    public string Title { get; }
    public string ExtensionId { get; }
    public Guid PageGuid => _page.Guid;
    public Guid ParentGuid => _page.ParentGuid;
    public double Order => _page.Order;
    public string Category => Localization.T("Legacy Extensions");
    public string Description => Localization.T("Classic dnSpy extension settings page.");

    /// <summary>Loads the classic page UI once (baseline creates UIObject lazily on page selection).</summary>
    public void Load()
    {
        if (_loaded)
            return;
        _loaded = true;
        _uiObject = _page.UIObject;
    }

    public object? CreateView()
    {
        if (_view is not null)
            return _view;
        if (!_loaded)
            Load();
        object? ui = _uiObject;
        if (ui is Avalonia.Controls.Control control)
            return _view = control;
        if (ui is string)
        {
            var layout = new StackPanel { Spacing = 6, MaxWidth = 660, HorizontalAlignment = HorizontalAlignment.Left };
            layout.Children.Add(new TextBlock { Text = Title, FontSize = 20, FontWeight = FontWeight.SemiBold });
            layout.Children.Add(_adapter.CreateControl(ui));
            return _view = layout;
        }
        return _view = _adapter.CreateControl(ui, Title);
    }

    public void Save()
    {
        var refresh = new LegacyAppRefreshSettings();
        if (_page is dnSpy.Contracts.Settings.Dialog.IAppSettingsPage2 page2)
            page2.OnApply(refresh);
        else
            _page.OnApply();
        _pendingRefresh = refresh;
        _refreshBatch?.PageApplied(refresh);
    }

    public void OnAfterApply()
    {
        _pendingRefresh = null;
        _refreshBatch?.PageCompleted();
    }

    public void OnClosed()
    {
        _pendingRefresh = null;
        // Classic pages are adapted once per extension, but SettingsDialog builds a fresh dialog
        // each time it opens. Detach the cached Avalonia view so the next dialog can host it again
        // (re-adding an already-parented control fails and would drop the page from the dialog).
        if (_view is Avalonia.Controls.Control viewControl)
        {
            try
            {
                if (viewControl.Parent is Avalonia.Controls.Panel panel)
                    panel.Children.Remove(viewControl);
                else if (viewControl.Parent is Avalonia.Controls.ContentControl cc && ReferenceEquals(cc.Content, viewControl))
                    cc.Content = null;
            }
            catch { }
        }
        _view = null;
        _page.OnClosed();
    }
}

internal sealed class LegacyMenuItemContext : IMenuItemContext
{
    private readonly Dictionary<object, object> _state = new();
    public Guid MenuGuid { get; }
    public bool OpenedFromKeyboard => true;
    public GuidObject CreatorObject { get; }
    public IEnumerable<GuidObject> GuidObjects { get; }
    public LegacyMenuItemContext(Guid menuGuid, GuidObject creator, IEnumerable<GuidObject> objects)
    {
        MenuGuid = menuGuid;
        CreatorObject = creator;
        GuidObjects = objects.ToList();
    }
    public T? GetOrCreateState<T>(object key, Func<T> createState) where T : class
    {
        if (_state.TryGetValue(key, out var existing) && existing is T typed)
            return typed;
        var created = createState();
        if (created is not null)
            _state[key] = created;
        return created;
    }
    public T? Find<T>()
    {
        foreach (var obj in GuidObjects)
            if (obj.Object is T match)
                return match;
        return default;
    }
}

internal sealed class LegacyToolBarContext : IToolBarItemContext
{
    public Guid ToolBarGuid { get; }
    public GuidObject? CreatorObject { get; }
    public LegacyToolBarContext(Guid? toolBarGuid = null)
    {
        ToolBarGuid = toolBarGuid ?? (Guid.TryParse(ToolBarConstants.APP_TB_GUID, out var g) ? g : Guid.Empty);
        CreatorObject = new GuidObject(ToolBarGuid, null);
    }
}

internal sealed class LegacyCommandLineArgs : IAppCommandLineArgs
{
    private readonly AppOptions _options;
    public LegacyCommandLineArgs(AppOptions? options = null)
    {
        _options = options ?? Program.Options;
    }
    public string? SettingsFilename => _options.SettingsFilePath;
    public IEnumerable<string> Filenames => _options.Files;
    public bool SingleInstance => _options.RunInSingleInstance;
    public bool Activate => _options.Activate;
    public string Language => _options.Language ?? "";
    public string Culture => _options.Culture ?? "";
    public string SelectMember => _options.Select ?? "";
    public bool NewTab => _options.NewTab;
    public string? SearchText => _options.Search;
    public string SearchFor => _options.SearchFor ?? "";
    public string SearchIn => _options.SearchIn ?? "";
    public string Theme => _options.Theme ?? "";
    public bool LoadFiles => _options.LoadFiles;
    public bool? FullScreen => _options.FullScreen;
    public string ShowToolWindow => string.Join(",", _options.ShowToolWindows);
    public string HideToolWindow => string.Join(",", _options.HideToolWindows);
    public bool ShowStartupTime => _options.ShowStartupTime;
    public int DebugAttachPid => _options.DebugAttachPid ?? 0;
    public uint DebugEvent => _options.DebugEvent ?? 0;
    public ulong JitDebugInfo => _options.JitDebugInfo ?? 0;
    public string DebugAttachProcess => _options.DebugAttachProcess ?? "";
    public string ExtraExtensionDirectory => _options.ExtensionDirectory ?? "";
    public bool HasArgument(string argName) => _options.UserArgs.ContainsKey(argName);
    public string? GetArgumentValue(string argName) => _options.UserArgs.TryGetValue(argName, out var value) ? value : null;
    public IEnumerable<(string argument, string value)> GetArguments() => _options.UserArgs.Select(kv => (kv.Key, kv.Value));
}

internal sealed class LegacyHostServices
{
    private readonly Dictionary<Type, object> _services = new();
    public LegacyHostServices(ExtensionHost host, ISettingsService settings, IMessageBoxService messageBox, IOutputService output, IDsToolWindowService toolWindows, IAppCommandLineArgs args)
    {
        RegisterService(settings);
        _services[typeof(ISettingsService)] = settings;
        _services[typeof(IMessageBoxService)] = messageBox;
        _services[typeof(IOutputService)] = output;
        _services[typeof(IDsToolWindowService)] = toolWindows;
        _services[typeof(IAppCommandLineArgs)] = args;
    }
    public void RegisterService(object service)
    {
        if (service is null) return;
        _services[service.GetType()] = service;
        foreach (var iface in service.GetType().GetInterfaces())
            _services[iface] = service;
    }
    public bool TryGet(Type type, out object? service)
    {
        if (_services.TryGetValue(type, out var found))
        {
            service = found;
            return true;
        }
        foreach (var kv in _services)
        {
            if (type.IsAssignableFrom(kv.Key) || type.IsAssignableFrom(kv.Value.GetType()))
            {
                service = kv.Value;
                return true;
            }
        }
        service = null;
        return false;
    }
}

public sealed class LegacySettingsService : ISettingsService, ISettingsService2
{
    private sealed class SectionDto
    {
        public string Name { get; set; } = "";
        public Dictionary<string, string> Attributes { get; set; } = new();
        public List<SectionDto> Sections { get; set; } = new();
    }
    private sealed class RootDto
    {
        public Dictionary<string, SectionDto> Sections { get; set; } = new();
    }
    private readonly string _path;
    private readonly Dictionary<Guid, LegacySettingsSection> _sections = new();
    public LegacySettingsService(string profileDirectory)
    {
        var dir = Path.Combine(profileDirectory, "legacy-extensions");
        _path = Path.Combine(dir, "settings.json");
        try
        {
            if (File.Exists(_path))
            {
                var dto = JsonSerializer.Deserialize<RootDto>(File.ReadAllText(_path));
                if (dto is not null)
                {
                    foreach (var kv in dto.Sections)
                        if (Guid.TryParse(kv.Key, out var guid))
                            _sections[guid] = FromDto(kv.Value);
                }
            }
        }
        catch { }
    }
    public string FilePath => _path;
    public bool ExistsOnDisk => File.Exists(_path);
    public ISettingsSection[] Sections => _sections.Values.Cast<ISettingsSection>().ToArray();
    internal void ImportSection(Guid guid, LegacySettingsSection section) => _sections[guid] = section;
    public ISettingsSection GetOrCreateSection(Guid guid)
    {
        if (!_sections.TryGetValue(guid, out var section))
            _sections[guid] = section = new LegacySettingsSection(guid.ToString("D"));
        return section;
    }
    public void RemoveSection(Guid guid) => _sections.Remove(guid);
    public void RemoveSection(ISettingsSection section)
    {
        if (section is null) return;
        foreach (var key in _sections.Where(kv => ReferenceEquals(kv.Value, section) || string.Equals(kv.Value.Name, section.Name, StringComparison.Ordinal)).Select(kv => kv.Key).ToList())
            _sections.Remove(key);
    }
    public ISettingsSection RecreateSection(Guid guid)
    {
        var section = new LegacySettingsSection(guid.ToString("D"));
        _sections[guid] = section;
        return section;
    }
    public void Save() => Save(_path);
    public void Save(string filename)
    {
        try
        {
            var dir = Path.GetDirectoryName(filename);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var dto = new RootDto();
            foreach (var kv in _sections)
                dto.Sections[kv.Key.ToString("D")] = ToDto(kv.Value);
            File.WriteAllText(filename, JsonSerializer.Serialize(dto, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch { }
    }
    private static SectionDto ToDto(ISettingsSection section)
    {
        var dto = new SectionDto { Name = section.Name };
        foreach (var attr in section.Attributes)
            dto.Attributes[attr.key] = attr.value;
        foreach (var child in section.Sections)
            dto.Sections.Add(ToDto(child));
        return dto;
    }
    private static LegacySettingsSection FromDto(SectionDto dto)
    {
        var section = new LegacySettingsSection(dto.Name);
        foreach (var kv in dto.Attributes)
            section.SetRaw(kv.Key, kv.Value);
        foreach (var child in dto.Sections)
            section.AddChild(FromDto(child));
        return section;
    }
}

internal sealed class LegacySettingsSection : ISettingsSection
{
    private readonly List<KeyValuePair<string, string>> _attributes = new();
    private readonly List<ISettingsSection> _sections = new();
    public string Name { get; }
    public LegacySettingsSection(string name) => Name = name;
    public (string key, string value)[] Attributes => _attributes.Select(a => (a.Key, a.Value)).ToArray();
    public ISettingsSection[] Sections => _sections.ToArray();
    public void SetRaw(string key, string value)
    {
        var index = _attributes.FindIndex(a => string.Equals(a.Key, key, StringComparison.Ordinal));
        if (index >= 0) _attributes[index] = new(key, value);
        else _attributes.Add(new(key, value));
    }
    public void AddChild(ISettingsSection section) => _sections.Add(section);
    public ISettingsSection CreateSection(string name)
    {
        var section = new LegacySettingsSection(name);
        _sections.Add(section);
        return section;
    }
    public ISettingsSection GetOrCreateSection(string name)
    {
        foreach (var section in _sections)
            if (string.Equals(section.Name, name, StringComparison.Ordinal))
                return section;
        return CreateSection(name);
    }
    public void RemoveSection(string name)
    {
        for (int i = _sections.Count - 1; i >= 0; i--)
            if (string.Equals(_sections[i].Name, name, StringComparison.Ordinal))
                _sections.RemoveAt(i);
    }
    public void RemoveSection(ISettingsSection section) => _sections.Remove(section);
    public ISettingsSection[] SectionsWithName(string name) => _sections.Where(s => string.Equals(s.Name, name, StringComparison.Ordinal)).ToArray();
    public ISettingsSection? TryGetSection(string name) => _sections.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.Ordinal));
    public void Attribute<T>(string name, T value) => SetRaw(name, SettingsValueConverter.ToString(value));
    public T? Attribute<T>(string name)
    {
        var value = _attributes.FirstOrDefault(a => string.Equals(a.Key, name, StringComparison.Ordinal));
        if (value.Key is null)
            return default;
        return SettingsValueConverter.From<T>(value.Value);
    }
    public void RemoveAttribute(string name) => _attributes.RemoveAll(a => string.Equals(a.Key, name, StringComparison.Ordinal));
    public void CopyFrom(ISettingsSection section)
    {
        if (section is null) return;
        foreach (var attr in section.Attributes) SetRaw(attr.key, attr.value);
        foreach (var child in section.Sections)
            CreateSection(child.Name).CopyFrom(child);
    }
    public override string ToString() => Name;
}

internal static class SettingsValueConverter
{
    public static string ToString(object? value)
    {
        if (value is null) return "";
        if (value is bool b) return b ? "true" : "false";
        if (value is Guid g) return g.ToString("D");
        if (value is Enum e) return e.ToString();
        if (value is IFormattable f) return f.ToString(null, CultureInfo.InvariantCulture);
        return value.ToString() ?? "";
    }
    public static T? From<T>(string? text)
    {
        if (text is null) return default;
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        try
        {
            object? result;
            if (target == typeof(string)) result = text;
            else if (target == typeof(bool)) result = bool.Parse(text);
            else if (target == typeof(Guid)) result = Guid.Parse(text);
            else if (target == typeof(int)) result = int.Parse(text, CultureInfo.InvariantCulture);
            else if (target == typeof(uint)) result = uint.Parse(text, CultureInfo.InvariantCulture);
            else if (target == typeof(long)) result = long.Parse(text, CultureInfo.InvariantCulture);
            else if (target == typeof(ulong)) result = ulong.Parse(text, CultureInfo.InvariantCulture);
            else if (target == typeof(double)) result = double.Parse(text, CultureInfo.InvariantCulture);
            else if (target == typeof(float)) result = float.Parse(text, CultureInfo.InvariantCulture);
            else if (target == typeof(decimal)) result = decimal.Parse(text, CultureInfo.InvariantCulture);
            else if (target == typeof(Version)) result = Version.Parse(text);
            else if (target == typeof(TimeSpan)) result = TimeSpan.Parse(text, CultureInfo.InvariantCulture);
            else if (target == typeof(char)) result = text.Length > 0 ? text[0] : '\0';
            else if (target.IsEnum) result = Enum.Parse(target, text, ignoreCase: true);
            else result = Convert.ChangeType(text, target, CultureInfo.InvariantCulture);
            return result is null ? default : (T)result;
        }
        catch
        {
            return default;
        }
    }
}

internal sealed class LegacyMessageBoxService : IMessageBoxService
{
    private readonly ExtensionHost _host;
    public LegacyMessageBoxService(ExtensionHost host) => _host = host;

    public MsgBoxButton Show(string message, MsgBoxButton buttons = MsgBoxButton.OK, System.Windows.Window? ownerWindow = null)
    {
        if (!_host.HasDialogService)
        {
            _host.WriteOutput(message, ExtensionLogLevel.Warning, "Classic Extension");
            return FirstButton(buttons);
        }
        try { return WaitFor(_host.ShowMessageBoxAsync("dnSpy Next", message, buttons)); }
        catch (Exception ex)
        {
            _host.WriteOutput(string.Format(Localization.T("Classic message box failed: {0}\n{1}"), ex.Message, message), ExtensionLogLevel.Error, "Classic Extension");
            return FirstButton(buttons);
        }
    }

    private static MsgBoxButton FirstButton(MsgBoxButton buttons) =>
        buttons.HasFlag(MsgBoxButton.OK) ? MsgBoxButton.OK :
        buttons.HasFlag(MsgBoxButton.Yes) ? MsgBoxButton.Yes :
        buttons.HasFlag(MsgBoxButton.No) ? MsgBoxButton.No : MsgBoxButton.Cancel;

    public MsgBoxButton? ShowIgnorableMessage(Guid guid, string message, MsgBoxButton buttons = MsgBoxButton.OK, System.Windows.Window? ownerWindow = null) =>
        Show(message, buttons, ownerWindow);

    public T? Ask<T>(string labelMessage, string? defaultText = null, string? title = null, Func<string, T>? converter = null, Func<string, string?>? verifier = null, System.Windows.Window? ownerWindow = null)
    {
        if (!_host.HasDialogService)
        {
            _host.WriteOutput(labelMessage + (string.IsNullOrEmpty(defaultText) ? "" : " (" + defaultText + ")"), ExtensionLogLevel.Warning, "Classic Extension");
            return ConvertOrDefault(defaultText, converter);
        }
        var caption = string.IsNullOrWhiteSpace(title) ? Localization.T("Input") : title!;
        var converterFunc = converter ?? DefaultConverter<T>();
        Func<string, string?> validator = verifier ?? (s =>
        {
            try { _ = converterFunc(s); return string.Empty; }
            catch (Exception ex) { return ex.Message; }
        });
        try
        {
            var input = WaitFor(_host.ShowInputValidatedAsync(caption, labelMessage, defaultText, validator));
            if (input is null)
                return default;
            try { return converterFunc(input); }
            catch (Exception ex)
            {
                _host.WriteOutput(string.Format(Localization.T("Classic input conversion failed: {0}"), ex.Message), ExtensionLogLevel.Warning, "Classic Extension");
                return default;
            }
        }
        catch (Exception ex)
        {
            _host.WriteOutput(string.Format(Localization.T("Classic input dialog failed: {0}"), ex.Message), ExtensionLogLevel.Error, "Classic Extension");
            return ConvertOrDefault(defaultText, converter);
        }
    }

    private static T? ConvertOrDefault<T>(string? defaultText, Func<string, T>? converter)
    {
        if (defaultText is null)
            return default;
        try
        {
            var convert = converter ?? DefaultConverter<T>();
            return convert(defaultText);
        }
        catch { return default; }
    }

    private static Func<string, T> DefaultConverter<T>()
    {
        var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
        return s =>
        {
            if (target == typeof(string))
                return (T)(object)(s ?? "");
            if (string.IsNullOrWhiteSpace(s))
                return default!;
            var descriptor = TypeDescriptor.GetConverter(target);
            var value = descriptor.ConvertFromInvariantString(s);
            return value is null ? default! : (T)value;
        };
    }

    public void Show(Exception exception, string? msg = null, System.Windows.Window? ownerWindow = null)
    {
        var text = (msg is null ? "" : msg + "\n") + exception;
        if (_host.HasDialogService)
        {
            try { WaitFor(_host.ShowMessageBoxAsync("dnSpy Next", text, MsgBoxButton.OK)); return; }
            catch { }
        }
        _host.WriteOutput(text, ExtensionLogLevel.Error, "Classic Extension");
    }

    private static T WaitFor<T>(Task<T> task)
    {
        if (task.IsCompleted)
            return task.GetAwaiter().GetResult();
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            while (!task.IsCompleted)
            {
                Avalonia.Threading.Dispatcher.UIThread.RunJobs();
                Thread.Sleep(1);
            }
        }
        return task.GetAwaiter().GetResult();
    }
}

internal sealed class LegacyOutputService : IOutputService
{
    private readonly ExtensionHost _host;
    private readonly Dictionary<Guid, LegacyOutputPane> _panes = new();
    public LegacyOutputService(ExtensionHost host) => _host = host;
    public IOutputTextPane Create(Guid guid, string name)
    {
        if (!_panes.TryGetValue(guid, out var pane))
            _panes[guid] = pane = new LegacyOutputPane(_host, guid, name);
        return pane;
    }
    public IOutputTextPane? TryGet(Guid guid) => _panes.TryGetValue(guid, out var pane) ? pane : null;
}

internal sealed class LegacyOutputPane : IOutputTextPane
{
    private readonly ExtensionHost _host;
    private readonly StringBuilder _line = new();
    public Guid Guid { get; }
    public string Name { get; }
    public LegacyOutputPane(ExtensionHost host, Guid guid, string name)
    {
        _host = host;
        Guid = guid;
        Name = name;
    }
    public void Write(TextColor color, string? text) => _line.Append(text);
    public void Write(object color, string? text) => _line.Append(text);
    public void WriteLine(TextColor color, string? text)
    {
        _line.Append(text);
        WriteLine();
    }
    public void WriteLine()
    {
        _host.WriteOutput(_line.ToString(), ExtensionLogLevel.Info, Name);
        _line.Clear();
    }
}

internal sealed class LegacyToolWindowLifecycle
{
    private readonly Func<ToolWindowContent?> _getContent;
    private readonly ExtensionHost _host;
    private readonly string _id;
    private ToolWindowContent? _content;
    private bool _added;
    private bool _visible;

    public LegacyToolWindowLifecycle(Func<ToolWindowContent?> getContent, ExtensionHost host, string id)
    {
        _getContent = getContent;
        _host = host;
        _id = id;
    }

    public ToolWindowContent? Content => _content;

    public ToolWindowContent? EnsureContent()
    {
        var content = _content ??= _getContent();
        if (content is not null && !_added)
        {
            _added = true;
            Fire(content, ToolWindowContentVisibilityEvent.Added);
        }
        return content;
    }

    public void MarkVisible(ToolWindowContent? content = null)
    {
        content ??= EnsureContent();
        if (content is null || _visible)
            return;
        _visible = true;
        Fire(content, ToolWindowContentVisibilityEvent.Visible);
    }

    public void OnOpen()
    {
        var content = EnsureContent();
        MarkVisible(content);
    }

    public void OnClose()
    {
        var content = _content;
        if (content is null)
            return;
        if (_visible)
        {
            _visible = false;
            Fire(content, ToolWindowContentVisibilityEvent.Hidden);
        }
        if (_added)
        {
            _added = false;
            Fire(content, ToolWindowContentVisibilityEvent.Removed);
        }
    }

    private void Fire(ToolWindowContent content, ToolWindowContentVisibilityEvent ev)
    {
        try { content.OnVisibilityChanged(ev); }
        catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic tool window '{0}' visibility event failed: {1}"), _id, ex.Message), ExtensionLogLevel.Warning); }
    }
}

internal sealed class LegacyToolWindowService : IDsToolWindowService
{
    private readonly ExtensionHost _host;
    public Func<Guid, ToolWindowContent?>? ContentResolver { get; set; }
    public LegacyToolWindowService(ExtensionHost host) => _host = host;
    private static string IdFor(Guid guid) => "legacy:toolwindow:" + guid.ToString("D");
    public ToolWindowContent? Show(Guid guid, AppToolWindowLocation? location = null)
    {
        var content = ContentResolver?.Invoke(guid);
        if (content is null)
        {
            _host.WriteOutput(string.Format(Localization.T("Classic extension requested unknown tool window '{0}'."), guid.ToString("D")), ExtensionLogLevel.Warning, "Extensions");
            return null;
        }
        _host.OpenToolWindow(IdFor(guid));
        return content;
    }
    public void Show(ToolWindowContent content, AppToolWindowLocation? location = null)
    {
        if (content is not null) _host.OpenToolWindow(IdFor(content.Guid));
    }
    public void Close(ToolWindowContent content) { if (content is not null) Close(content.Guid); }
    public void Close(Guid guid) => _host.CloseToolWindow(IdFor(guid));
    public bool IsShown(ToolWindowContent content) => content is not null && IsShown(content.Guid);
    public bool IsShown(Guid guid) => _host.IsToolWindowShown(IdFor(guid));
    public bool Owns(IToolWindowGroup? toolWindowGroup) => toolWindowGroup is not null;
    public bool CanMove(ToolWindowContent? content, AppToolWindowLocation location) => content is not null;
    public void Move(ToolWindowContent? content, AppToolWindowLocation location)
    {
        if (content is null) return;
        var id = IdFor(content.Guid);
        if (!_host.IsToolWindowShown(id)) return;
        _host.WriteOutput(string.Format(Localization.T("Classic tool window '{0}' move requested to {1}; Avalonia docking keeps its current layout."), content.Title, location), ExtensionLogLevel.Info, "Extensions");
    }
    public bool CanMove(IToolWindowGroup? group, AppToolWindowLocation location) => group is not null;
    public void Move(IToolWindowGroup? group, AppToolWindowLocation location)
    {
        if (group is not null)
            _host.WriteOutput(string.Format(Localization.T("Classic tool window group move requested to {0}; Avalonia docking keeps its current layout."), location), ExtensionLogLevel.Info, "Extensions");
    }
}

internal sealed class LegacyPlaceholderToolWindowContent : ToolWindowContent
{
    public override Guid Guid { get; }
    public override string Title => Localization.T("Classic Tool Window");
    public override object? UIObject => Localization.T("The classic extension did not provide this tool window.");
    public LegacyPlaceholderToolWindowContent(Guid guid) => Guid = guid;
}

internal sealed class LegacyAssemblyLoadContext : AssemblyLoadContext
{
    private readonly string _directory;
    private readonly IReadOnlyList<string> _scanDirectories;
    private readonly ExtensionHost _host;
    public LegacyAssemblyLoadContext(string file, IReadOnlyList<string> scanDirectories, ExtensionHost host)
        : base(isCollectible: false)
    {
        _directory = Path.GetDirectoryName(file) ?? "";
        _scanDirectories = scanDirectories;
        _host = host;
    }
    protected override Assembly? Load(AssemblyName assemblyName)
    {
        var name = assemblyName.Name;
        if (string.IsNullOrEmpty(name)) return null;
        if (name is "System.ComponentModel.Composition" or "dnSpy.Contracts.DnSpy" or "dnSpy.Contracts.Logic")
        {
            foreach (var loaded in Default.Assemblies)
                if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                    return loaded;
            try { return Default.LoadFromAssemblyName(new AssemblyName(name)); } catch { return null; }
        }
        if (name is "PresentationFramework" or "PresentationCore" or "WindowsBase" or "System.Xaml" or "System.Windows.Forms")
        {
            foreach (var loaded in Default.Assemblies)
                if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                    return loaded;
            try { return Default.LoadFromAssemblyName(new AssemblyName(name)); } catch { }
            try
            {
                var shimPath = Path.Combine(AppContext.BaseDirectory, name + ".dll");
                if (File.Exists(shimPath))
                    return Default.LoadFromAssemblyPath(shimPath);
            }
            catch { }
            return null;
        }
        if (name.StartsWith("Microsoft.VisualStudio.", StringComparison.Ordinal))
        {
            foreach (var loaded in Default.Assemblies)
                if (string.Equals(loaded.GetName().Name, name, StringComparison.OrdinalIgnoreCase))
                    return loaded;
            try { return Default.LoadFromAssemblyName(new AssemblyName(name)); } catch { }
            try
            {
                var shimPath = Path.Combine(AppContext.BaseDirectory, name + ".dll");
                if (File.Exists(shimPath))
                    return Default.LoadFromAssemblyPath(shimPath);
            }
            catch { }
            return null;
        }
        if (name is "netstandard" or "mscorlib" or "System" or "Microsoft.CSharp") return null;
        if (name.StartsWith("System.", StringComparison.Ordinal) ||
            name.StartsWith("Avalonia", StringComparison.Ordinal) || name.StartsWith("dnlib", StringComparison.Ordinal) ||
            name.Equals("DnSpy.Core", StringComparison.Ordinal) || name.Equals("DnSpy.Extensions.Abstractions", StringComparison.Ordinal))
            return null;
        foreach (var dir in GetProbeDirs())
        {
            var candidate = Path.Combine(dir, name + ".dll");
            try
            {
                if (File.Exists(candidate))
                    return LoadFromAssemblyPath(candidate);
            }
            catch { }
        }
        return null;
    }
    private IEnumerable<string> GetProbeDirs()
    {
        if (Directory.Exists(_directory))
            yield return _directory;
        var parent = Path.GetDirectoryName(_directory);
        if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent) && !string.Equals(parent, _directory, StringComparison.OrdinalIgnoreCase))
            yield return parent;
    }
}

internal sealed class LegacyComposition
{
    private readonly List<(Assembly Assembly, string Path)> _assemblies;
    private readonly LegacyHostServices _services;
    private readonly ExtensionHost _host;
    private readonly List<LegacyExport> _exports = new();
    private readonly Dictionary<Type, object?> _instances = new();
    private readonly List<LegacyExtensionRecord> _extensions = new();
    private readonly List<Type> _autoLoaded = new();
    private readonly HashSet<Assembly> _disabledAssemblies = new();
    private bool _autoBefore, _autoAfter, _autoAfterLoaded, _autoAppLoaded;

    public void DisableAssembly(Assembly assembly)
    {
        _disabledAssemblies.Add(assembly);
        _autoLoaded.RemoveAll(t => t.Assembly == assembly);
        _exports.RemoveAll(e => e.ImplementationType.Assembly == assembly);
    }

    public LegacyComposition(List<(Assembly Assembly, string Path)> assemblies, LegacyHostServices services, ExtensionHost host,
        Action<string, string, string, string?, string, string> recordFailure)
    {
        _assemblies = assemblies;
        _services = services;
        _host = host;
        foreach (var (assembly, path) in assemblies)
        {
            List<Type> types;
            try { types = assembly.GetTypes().ToList(); }
            catch (ReflectionTypeLoadException ex) { types = ex.Types.OfType<Type>().ToList(); }
            catch { types = new List<Type>(); }
            foreach (var type in types)
            {
                if (type is not { IsAbstract: false, IsInterface: false }) continue;
                if (LegacyExtensionHost.HasAttribute(type, "dnSpy.Contracts.Extension.ExportAutoLoadedAttribute") || typeof(LegacyIAutoLoaded).IsAssignableFrom(type))
                    _autoLoaded.Add(type);
                foreach (var export in ReadExports(type))
                    _exports.Add(export);
            }
        }
    }

    private IEnumerable<LegacyExport> ReadExports(Type type)
    {
        var list = new List<LegacyExport>();
        bool sawAny = false;
        try
        {
            foreach (var data in type.GetCustomAttributesData())
            {
                var attrName = data.AttributeType.FullName;
                if (attrName == "System.ComponentModel.Composition.ExportAttribute" || attrName == "System.ComponentModel.Composition.InheritedExportAttribute")
                {
                    var contract = data.ConstructorArguments.Count > 0 ? data.ConstructorArguments[0].Value as Type : null;
                    list.Add(new LegacyExport(type, contract ?? type));
                    sawAny = true;
                }
                else if (attrName == "dnSpy.Contracts.Extension.ExportExtensionAttribute")
                {
                    list.Add(new LegacyExport(type, typeof(IExtension)));
                    sawAny = true;
                }
                else if (attrName == "dnSpy.Contracts.Extension.ExportAutoLoadedAttribute")
                {
                    list.Add(new LegacyExport(type, typeof(LegacyIAutoLoaded)));
                    sawAny = true;
                }
                else if (attrName == "dnSpy.Contracts.Menus.ExportMenuItemAttribute")
                {
                    list.Add(new LegacyExport(type, typeof(IMenuItem)));
                    sawAny = true;
                }
                else if (attrName == "dnSpy.Contracts.Menus.ExportMenuAttribute")
                {
                    list.Add(new LegacyExport(type, typeof(IMenu)));
                    sawAny = true;
                }
                else if (attrName == "dnSpy.Contracts.ToolBars.ExportToolBarButtonAttribute")
                {
                    list.Add(new LegacyExport(type, typeof(IToolBarButton)));
                    sawAny = true;
                }
                else if (attrName == "dnSpy.Contracts.ToolBars.ExportToolBarObjectAttribute")
                {
                    list.Add(new LegacyExport(type, typeof(IToolBarObject)));
                    sawAny = true;
                }
                else if (attrName == "dnSpy.Contracts.TreeView.ExportTreeNodeDataProviderAttribute")
                {
                    list.Add(new LegacyExport(type, typeof(ITreeNodeDataProvider)));
                    sawAny = true;
                }
                else if (attrName == "dnSpy.Contracts.Documents.Tabs.ExportDocumentTabContentFactoryAttribute")
                {
                    list.Add(new LegacyExport(type, typeof(IDocumentTabContentFactory)));
                    sawAny = true;
                }
            }
        }
        catch { }
        if (!sawAny)
        {
            foreach (var iface in type.GetInterfaces())
            {
                if (iface == typeof(IExtension) || iface == typeof(IMenuItem) || iface == typeof(IToolBarButton) ||
                    iface == typeof(IToolBarObject) || iface == typeof(IToolWindowContentProvider) ||
                    iface == typeof(dnSpy.Contracts.Settings.Dialog.IAppSettingsPageProvider) || iface == typeof(ITreeNodeDataProvider) ||
                    iface == typeof(IDocumentTabContentFactory) || iface == typeof(IDecompilerProvider) ||
                    iface == typeof(IAppCommandLineArgsHandler))
                {
                    list.Add(new LegacyExport(type, iface));
                }
            }
        }
        return list;
    }

    public void RegisterExtension(LegacyExtensionRecord record) => _extensions.Add(record);
    public void OrderExtras(Assembly assembly) { }

    public object? CreateInstance(Type type)
    {
        if (_disabledAssemblies.Contains(type.Assembly))
            return null;
        lock (_instances)
        {
            if (_instances.TryGetValue(type, out var existing))
                return existing;
        }
        object? instance = null;
        Exception? error = null;
        try { instance = CreateUncached(type); }
        catch (TargetInvocationException ex) { error = ex.InnerException ?? ex; }
        catch (Exception ex) { error = ex; }
        lock (_instances)
        {
            _instances[type] = instance;
        }
        if (error is not null)
            _host.Log(string.Format(Localization.T("Classic MEF component '{0}' could not be created: {1}"), type.FullName, error.Message), ExtensionLogLevel.Warning);
        return instance;
    }

    private object? CreateUncached(Type type)
    {
        ConstructorInfo? ctor = null;
        foreach (var candidate in type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (candidate.GetCustomAttributes(inherit: false).Any(a => a is System.ComponentModel.Composition.ImportingConstructorAttribute))
            {
                ctor = candidate;
                break;
            }
        }
        if (ctor is null)
            ctor = type.GetConstructor(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance, null, Type.EmptyTypes, null);
        if (ctor is null)
        {
            ctor = type.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                .OrderByDescending(c => c.GetParameters().Length)
                .FirstOrDefault();
        }
        if (ctor is null)
            throw new InvalidOperationException(Localization.T("No suitable constructor found."));
        var parameters = ctor.GetParameters();
        var args = new object?[parameters.Length];
        for (int i = 0; i < parameters.Length; i++)
        {
            args[i] = ResolveParameter(parameters[i]);
            if (args[i] is null && parameters[i].ParameterType.IsValueType && Nullable.GetUnderlyingType(parameters[i].ParameterType) is null)
                args[i] = Activator.CreateInstance(parameters[i].ParameterType);
        }
        var instance = ctor.Invoke(args);
        InjectMembers(instance);
        return instance;
    }

    private object? ResolveParameter(ParameterInfo parameter)
    {
        var importMany = parameter.GetCustomAttributes(inherit: false).FirstOrDefault(a => a.GetType().FullName == "System.ComponentModel.Composition.ImportManyAttribute");
        if (importMany is not null || TryGetEnumerableElement(parameter.ParameterType, out _))
            return ResolveMany(parameter.ParameterType);
        var importAttr = parameter.GetCustomAttributes(inherit: false).FirstOrDefault(a => a.GetType().FullName == "System.ComponentModel.Composition.ImportAttribute");
        Type contract = parameter.ParameterType;
        string? contractName = null;
        if (importAttr is not null)
        {
            var ct = importAttr.GetType().GetProperty("ContractType")?.GetValue(importAttr) as Type;
            contractName = importAttr.GetType().GetProperty("ContractName")?.GetValue(importAttr) as string;
            contract = ct ?? parameter.ParameterType;
        }
        var resolved = Resolve(contract, contractName);
        if (resolved is not null)
            return resolved;
        if (parameter.HasDefaultValue)
            return parameter.DefaultValue;
        return null;
    }

    private void InjectMembers(object instance)
    {
        var type = instance.GetType();
        foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (prop.GetIndexParameters().Length > 0) continue;
            if (prop.CanWrite && prop.GetCustomAttributes(inherit: false).Any(a => a.GetType().FullName is "System.ComponentModel.Composition.ImportAttribute" or "System.ComponentModel.Composition.ImportManyAttribute"))
                TrySetMember(prop.PropertyType, value => prop.SetValue(instance, value), instance, prop.GetCustomAttributes(inherit: false));
        }
        foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            if (field.GetCustomAttributes(inherit: false).Any(a => a.GetType().FullName is "System.ComponentModel.Composition.ImportAttribute" or "System.ComponentModel.Composition.ImportManyAttribute"))
                TrySetMember(field.FieldType, value => field.SetValue(instance, value), instance, field.GetCustomAttributes(inherit: false));
        }
    }

    private void TrySetMember(Type memberType, Action<object?> setter, object instance, object[] attributes)
    {
        var isMany = attributes.Any(a => a.GetType().FullName == "System.ComponentModel.Composition.ImportManyAttribute") || TryGetEnumerableElement(memberType, out _);
        object? value = isMany ? ResolveMany(memberType) : Resolve(memberType, null);
        if (value is null)
        {
            if (memberType.IsValueType && Nullable.GetUnderlyingType(memberType) is null)
                value = Activator.CreateInstance(memberType);
            else
                return;
        }
        try { setter(value); } catch { }
    }

    public object? Resolve(Type contract, string? contractName = null)
    {
        if (contractName is null && _services.TryGet(contract, out var service))
            return service;
        if (IsLazy(contract, out var lazyArg))
        {
            var factory = CreateLazyFactory(lazyArg!);
            try { return Activator.CreateInstance(contract, new object[] { factory }); } catch { return null; }
        }
        var candidates = _exports.Where(e => e.Matches(contract, contractName)).ToList();
        if (candidates.Count == 0)
        {
            if (!contract.IsAbstract && !contract.IsInterface && contract.GetConstructor(Type.EmptyTypes) is not null)
                return CreateInstance(contract);
            return null;
        }
        var chosen = candidates[0];
        var instance = CreateInstance(chosen.ImplementationType);
        if (instance is null) return null;
        return contract.IsInstanceOfType(instance) ? instance : null;
    }

    private object? ResolveMany(Type collectionType)
    {
        Type elementType;
        if (collectionType.IsArray)
            elementType = collectionType.GetElementType()!;
        else if (TryGetEnumerableElement(collectionType, out var found))
            elementType = found!;
        else
            elementType = collectionType;
        var items = new List<object>();
        foreach (var export in _exports.Where(e => e.Matches(elementType, null)).ToList())
        {
            var instance = CreateInstance(export.ImplementationType);
            if (instance is not null && elementType.IsInstanceOfType(instance))
                items.Add(instance);
        }
        if (collectionType.IsArray)
        {
            var array = Array.CreateInstance(elementType, items.Count);
            for (int i = 0; i < items.Count; i++)
                array.SetValue(items[i], i);
            return array;
        }
        if (collectionType.IsGenericType)
        {
            try
            {
                var listType = typeof(List<>).MakeGenericType(elementType);
                var list = (IList)Activator.CreateInstance(listType)!;
                foreach (var item in items) list.Add(item);
                if (collectionType.IsAssignableFrom(listType))
                    return list;
                if (collectionType.IsAssignableFrom(items.GetType()))
                    return items;
            }
            catch { }
        }
        return items;
    }

    private static bool IsLazy(Type type, out Type? argument)
    {
        argument = null;
        if (!type.IsGenericType) return false;
        var def = type.GetGenericTypeDefinition();
        if (def.Equals(typeof(Lazy<>)) || def.Equals(typeof(Lazy<,>)))
        {
            argument = type.GetGenericArguments()[0];
            return true;
        }
        return false;
    }

    private object CreateLazyFactory(Type argument)
    {
        var funcType = typeof(Func<>).MakeGenericType(argument);
        var generic = typeof(LegacyComposition).GetMethod(nameof(MakeLazyFunc), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(argument);
        var resolveMethod = typeof(LegacyComposition).GetMethod(nameof(ResolveLazyValue), BindingFlags.NonPublic | BindingFlags.Instance)!.MakeGenericMethod(argument);
        var resolveDelegate = resolveMethod.CreateDelegate(funcType, this);
        return generic.Invoke(null, new object[] { this, resolveDelegate })!;
    }

    private static Func<T> MakeLazyFunc<T>(LegacyComposition composition, Delegate resolve) => (Func<T>)resolve;
    private T? ResolveLazyValue<T>() where T : class => Resolve(typeof(T), null) as T;

    private static bool TryGetEnumerableElement(Type type, out Type? element)
    {
        element = null;
        if (type.IsArray)
        {
            element = type.GetElementType();
            return true;
        }
        if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>))
        {
            element = type.GetGenericArguments()[0];
            return true;
        }
        foreach (var iface in type.GetInterfaces())
        {
            if (iface.IsGenericType && iface.GetGenericTypeDefinition() == typeof(IEnumerable<>))
            {
                element = iface.GetGenericArguments()[0];
                return true;
            }
        }
        return false;
    }

    public void RunAutoLoaded(LegacyAutoLoadedLoadType phase)
    {
        switch (phase)
        {
            case LegacyAutoLoadedLoadType.BeforeExtensions: if (_autoBefore) return; _autoBefore = true; break;
            case LegacyAutoLoadedLoadType.AfterExtensions: if (_autoAfter) return; _autoAfter = true; break;
            case LegacyAutoLoadedLoadType.AfterExtensionsLoaded: if (_autoAfterLoaded) return; _autoAfterLoaded = true; break;
            case LegacyAutoLoadedLoadType.AppLoaded: if (_autoAppLoaded) return; _autoAppLoaded = true; break;
        }
        var ordered = new List<(Type Type, double Order)>();
        foreach (var type in _autoLoaded)
        {
            var attr = LegacyExtensionHost.GetAttributeData(type, "dnSpy.Contracts.Extension.ExportAutoLoadedAttribute");
            var loadType = LegacyAutoLoadedLoadType.AppLoaded;
            double order = double.MaxValue;
            if (attr is not null)
            {
                foreach (var named in attr.NamedArguments)
                {
                    if (named.MemberName == "LoadType" && named.TypedValue.Value is not null)
                        loadType = (LegacyAutoLoadedLoadType)Convert.ToInt32(named.TypedValue.Value, CultureInfo.InvariantCulture);
                    else if (named.MemberName == "Order" && named.TypedValue.Value is not null)
                        order = Convert.ToDouble(named.TypedValue.Value, CultureInfo.InvariantCulture);
                }
            }
            if (loadType == phase)
                ordered.Add((type, order));
        }
        foreach (var (type, _) in ordered.OrderBy(t => t.Order).ThenBy(t => t.Type.FullName, StringComparer.Ordinal))
        {
            try { CreateInstance(type); }
            catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic AutoLoaded component '{0}' failed: {1}"), type.FullName, ex.Message), ExtensionLogLevel.Warning); }
        }
    }

    public void NotifyLifecycle(ExtensionEvent evt)
    {
        foreach (var record in _extensions)
        {
            if (record.Extension is null) continue;
            try { record.Extension.OnEvent(evt, null); }
            catch (Exception ex) { _host.Log(string.Format(Localization.T("Classic extension '{0}' {1} handler failed: {2}"), record.Id, evt, ex), ExtensionLogLevel.Error); }
        }
    }

    public IEnumerable<T> GetExports<T>() where T : class
    {
        var result = new List<T>();
        foreach (var export in _exports.Where(e => e.Matches(typeof(T), null)).ToList())
        {
            var instance = CreateInstance(export.ImplementationType) as T;
            if (instance is not null)
                result.Add(instance);
        }
        return result;
    }

    private sealed class LegacyExport
    {
        public Type ImplementationType { get; }
        public Type ContractType { get; }
        public LegacyExport(Type implementationType, Type contractType)
        {
            ImplementationType = implementationType;
            ContractType = contractType;
        }
        public bool Matches(Type contract, string? contractName)
        {
            if (contractName is not null) return false;
            if (ContractType == contract) return true;
            if (contract.IsAssignableFrom(ContractType)) return true;
            if (contract.IsAssignableFrom(ImplementationType)) return true;
            return false;
        }
    }
}
