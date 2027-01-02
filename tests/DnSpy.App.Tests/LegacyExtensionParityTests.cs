using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class LegacyExtensionParityTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private static readonly string FixtureSource = @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.ComponentModel.Composition;
using dnSpy.Contracts.App;
using dnSpy.Contracts.Decompiler;
using dnSpy.Contracts.Documents.Tabs;
using dnSpy.Contracts.Documents.TreeView;
using dnSpy.Contracts.Extension;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Menus;
using dnSpy.Contracts.Settings;
using dnSpy.Contracts.Settings.Dialog;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.ToolBars;
using dnSpy.Contracts.ToolWindows;
using dnSpy.Contracts.ToolWindows.App;
using dnSpy.Contracts.TreeView;
using dnSpy.Contracts.Documents.Tabs.DocViewer;
using dnSpy.Contracts.Controls;
using dnSpy.Contracts.Scripting;
using dnSpy.Contracts.Themes;
using dnSpy.Contracts.Command;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using dnlib.DotNet;

[assembly: AssemblyTitle(""Legacy Sample"")]
[assembly: AssemblyProduct(""Legacy Sample"")]

namespace Legacy.Sample
{
    static class Log
    {
        public static void Write(string s)
        {
            var p = Environment.GetEnvironmentVariable(""LEGACY_FIXTURE_LOG"");
            if (!string.IsNullOrEmpty(p)) File.AppendAllText(p, s + ""\n"");
        }
    }

    public static class Ids
    {
        public const string Menu = ""11111111-1111-1111-1111-111111111111"";
        public const string ToolWindow = ""22222222-2222-2222-2222-222222222222"";
        public static readonly Guid WpfToolWindow = new Guid(""22222222-2222-2222-2222-222222222223"");
        public static readonly Guid Settings = new Guid(""33333333-3333-3333-3333-333333333333"");
        public static readonly Guid WpfSettings = new Guid(""33333333-3333-3333-3333-333333333334"");
    }

    [ExportExtension]
    sealed class SampleExtension : IExtension
    {
        public IEnumerable<string> MergedResourceDictionaries { get { yield break; } }
        public ExtensionInfo ExtensionInfo => new ExtensionInfo { ShortDescription = ""Legacy sample extension"" };
        public void OnEvent(ExtensionEvent @event, object? obj) => Log.Write(""Event:"" + @event);
    }

    [ExportAutoLoaded(LoadType = AutoLoadedLoadType.BeforeExtensions, Order = 0)]
    sealed class BeforeAuto : IAutoLoaded
    {
        [ImportingConstructor] BeforeAuto() { Log.Write(""Auto:Before""); }
    }

    [ExportAutoLoaded(LoadType = AutoLoadedLoadType.AfterExtensionsLoaded, Order = 0)]
    sealed class AfterAuto : IAutoLoaded
    {
        [ImportingConstructor] AfterAuto() { Log.Write(""Auto:AfterLoaded""); }
    }

    [ExportAutoLoaded(LoadType = AutoLoadedLoadType.AppLoaded, Order = 0)]
    sealed class AppAuto : IAutoLoaded
    {
        [ImportingConstructor] AppAuto() { Log.Write(""Auto:AppLoaded""); }
    }

    [Export(typeof(IAppCommandLineArgsHandler))]
    sealed class SampleArgsHandler : IAppCommandLineArgsHandler
    {
        public double Order => 0;
        public void OnNewArgs(IAppCommandLineArgs args) => Log.Write(""ArgsHandler"");
    }

    [ExportMenu(OwnerGuid = MenuConstants.APP_MENU_GUID, Guid = Ids.Menu, Order = 0, Header = ""_Legacy"")]
    sealed class LegacyMenu : IMenu { }

    [ExportMenuItem(OwnerGuid = Ids.Menu, Header = ""Legacy Command"", InputGestureText = ""Ctrl+Alt+L"", Group = ""0,GROUP"", Order = 0)]
    sealed class LegacyCommand : MenuItemBase
    {
        readonly ISettingsService settings;
        [ImportingConstructor] LegacyCommand(ISettingsService settings) => this.settings = settings;
        public override void Execute(IMenuItemContext context)
        {
            settings.RecreateSection(Ids.Settings).Attribute(""CommandRan"", true);
            Log.Write(""Command:Executed"");
            MsgBox.Instance.Show(""Legacy command executed"");
        }
    }

    [ExportMenuItem(Header = ""Legacy Tree Command"", Group = ""0,CTX"", Order = 0)]
    sealed class LegacyContextCommand : MenuItemBase
    {
        public override void Execute(IMenuItemContext context) => Log.Write(""Context:Executed"");
    }

    [ExportMenuItem(Header = ""Legacy Context Probe"", Group = ""0,CTX"", Order = 1)]
    sealed class LegacyContextProbeCommand : MenuItemBase
    {
        static DocumentTreeNodeData[] GetNodes(IMenuItemContext context)
        {
            var arr = context.Find<TreeNodeData[]>();
            return arr == null ? Array.Empty<DocumentTreeNodeData>() : arr.OfType<DocumentTreeNodeData>().ToArray();
        }
        public override bool IsVisible(IMenuItemContext context) =>
            context.CreatorObject.Guid == new Guid(MenuConstants.GUIDOBJ_DOCUMENTS_TREEVIEW_GUID) ||
            context.CreatorObject.Guid == new Guid(MenuConstants.GUIDOBJ_DOCUMENTVIEWERCONTROL_GUID);
        public override bool IsEnabled(IMenuItemContext context) => GetNodes(context).Length > 0;
        public override void Execute(IMenuItemContext context)
        {
            var nodes = GetNodes(context);
            var node = nodes.Length > 0 ? nodes[0] : null;
            var tokenNode = (node as IMDTokenNode) ?? context.Find<IMDTokenNode>();
            var textRef = context.Find<TextReference>();
            var token = 0u;
            if (tokenNode != null && tokenNode.Reference != null) token = tokenNode.Reference.MDToken.Raw;
            var refToken = 0u;
            if (textRef != null && textRef.Reference is IMDTokenProvider provider) refToken = provider.MDToken.Raw;
            Log.Write(""ContextProbe:creator="" + context.CreatorObject.Guid + "";nodes="" + nodes.Length + "";node="" + (node == null ? """" : node.GetType().Name) + "";token="" + token.ToString(""X8"") + "";ref="" + refToken.ToString(""X8""));
        }
    }

    [ExportMenuItem(OwnerGuid = Ids.Menu, Header = ""Legacy Ask Probe"", Group = ""1,GROUP"", Order = 20)]
    sealed class LegacyAskProbeCommand : MenuItemBase
    {
        public override void Execute(IMenuItemContext context)
        {
            var result = MsgBox.Instance.Ask<string>(""Legacy input"", null, ""Legacy Ask"");
            Log.Write(""AskResult:"" + (result ?? ""<null>""));
            var choice = MsgBox.Instance.Show(""Legacy choice"", MsgBoxButton.Yes | MsgBoxButton.No);
            Log.Write(""MsgBoxResult:"" + choice);
        }
    }

    [ExportMenuItem(OwnerGuid = Ids.Menu, Header = ""Legacy ToolWindow Probe"", Group = ""1,GROUP"", Order = 21)]
    sealed class LegacyToolWindowProbeCommand : MenuItemBase
    {
        readonly IDsToolWindowService toolWindows;
        [ImportingConstructor] LegacyToolWindowProbeCommand(IDsToolWindowService toolWindows) => this.toolWindows = toolWindows;
        public override void Execute(IMenuItemContext context)
        {
            var content = toolWindows.Show(new Guid(Ids.ToolWindow));
            Log.Write(""ToolWindowShow:"" + (content != null) + "";"" + toolWindows.IsShown(new Guid(Ids.ToolWindow)));
            toolWindows.Close(new Guid(Ids.ToolWindow));
            Log.Write(""ToolWindowClose:"" + toolWindows.IsShown(new Guid(Ids.ToolWindow)));
            var reopened = toolWindows.Show(new Guid(Ids.ToolWindow));
            Log.Write(""ToolWindowReopen:"" + (reopened != null) + "";"" + toolWindows.IsShown(new Guid(Ids.ToolWindow)));
        }
    }

    [ExportMenuItem(OwnerGuid = Ids.Menu, Header = ""Legacy Services Probe"", Group = ""1,GROUP"", Order = 22)]
    sealed class LegacyServicesProbeCommand : MenuItemBase
    {
        readonly IAppWindow appWindow;
        readonly IDocumentTabService tabs;
        readonly IDocumentTreeView treeView;
        readonly ITreeViewService treeViewService;
        readonly IWpfCommandService wpfCommands;
        readonly IServiceLocator locator;
        readonly ISettingsServiceFactory settingsFactory;
        readonly IThemeService themeService;
        [ImportingConstructor]
        LegacyServicesProbeCommand(IAppWindow appWindow, IDocumentTabService tabs, IDocumentTreeView treeView,
            ITreeViewService treeViewService, IWpfCommandService wpfCommands, IServiceLocator locator,
            ISettingsServiceFactory settingsFactory, IThemeService themeService)
        {
            this.appWindow = appWindow; this.tabs = tabs; this.treeView = treeView;
            this.treeViewService = treeViewService; this.wpfCommands = wpfCommands;
            this.locator = locator; this.settingsFactory = settingsFactory; this.themeService = themeService;
        }
        public override void Execute(IMenuItemContext context)
        {
            appWindow.AddTitleInfo(""LegacyProbe"");
            var titleOk = appWindow.MainWindow != null && appWindow.MainWindow.Title.Contains(""LegacyProbe"");
            appWindow.RemoveTitleInfo(""LegacyProbe"");
            var tab = tabs.OpenEmptyTab();
            var tabOpen = tabs.ActiveTab == tab && tabs.SortedTabs.Contains(tab);
            tabs.Close(tab);
            var factoryNode = new LegacyTreeNode();
            var factoryContent = tabs.TryCreateContent(new[] { factoryNode });
            var factoryContentOk = factoryContent != null && factoryContent.Title == ""Legacy Factory Doc"";
            var tv = treeViewService.Create(Guid.NewGuid(), new TreeViewOptions());
            var node = tv.Create(new LegacyTreeNode());
            tv.Root.AddChild(node);
            tv.SelectItems(new[] { node.Data });
            var treeOk = tv.SelectedItem == node.Data && tv.TopLevelSelection.Length == 1;
            tv.Dispose();
            var cmds = wpfCommands.GetCommands(ControlConstants.GUID_MAINWINDOW);
            var resolved = locator.Resolve<IDocumentTabService>() == tabs;
            var factory = settingsFactory.Create();
            Log.Write(""Services:title="" + titleOk + "";tab="" + tabOpen + "";tree="" + treeOk + "";wpf="" + (cmds != null) + "";locator="" + resolved + "";factory="" + (factory != null) + "";theme="" + themeService.Theme.Name + "";docTree="" + (treeView.TreeView != null) + "";factoryContent="" + factoryContentOk);
        }
    }

    [ExportToolBarObject(Group = ""0,TB"", Order = 10)]
    sealed class TBCommand2 : ToolBarObjectBase
    {
        readonly ComboBox comboBox;
        TBCommand2()
        {
            comboBox = new ComboBox();
            comboBox.Width = 100;
            comboBox.Items.Add(""Item #1"");
            comboBox.Items.Add(""Item #2"");
            comboBox.Items.Add(""Item #3"");
            comboBox.Items.Add(""Item #4"");
            comboBox.SelectionChanged += (s, e) => Log.Write(""ToolbarObject:Selected="" + comboBox.SelectedIndex);
            comboBox.SelectedIndex = 1;
        }
        public override object GetUIObject(IToolBarItemContext context, IInputElement? commandTarget) => comboBox;
    }

    [ExportToolBarButton(Header = ""Legacy TB"", ToolTip = ""Legacy TB Tip"", Group = ""0,TB"", Order = 0)]
    sealed class LegacyToolBarButton : ToolBarButtonBase
    {
        public override void Execute(IToolBarItemContext context)
        {
            Log.Write(""Toolbar:Executed"");
            MsgBox.Instance.Show(""Legacy toolbar executed"");
        }
    }

    sealed class LegacyWindowContent : ToolWindowContent
    {
        public override Guid Guid => new Guid(Ids.ToolWindow);
        public override string Title => ""Legacy Sample Window"";
        public override object? UIObject => ""Legacy tool window content"";
        public override void OnVisibilityChanged(ToolWindowContentVisibilityEvent visEvent) => Log.Write(""ToolWindow:"" + visEvent);
    }

    sealed class LegacyWpfWindowContent : ToolWindowContent
    {
        public override Guid Guid => Ids.WpfToolWindow;
        public override string Title => ""Legacy WPF Window"";
        public override object? UIObject
        {
            get
            {
                var name = new TextBox { Text = ""initial"" };
                var check = new CheckBox { Content = ""Enabled"", IsChecked = false };
                var combo = new ComboBox(); combo.Items.Add(""A""); combo.Items.Add(""B""); combo.Items.Add(""C""); combo.SelectedIndex = 0;
                var button = new Button { Content = ""Apply"" };
                button.Click += (s, e) => Log.Write(""WpfToolWindow:name="" + name.Text + "";check="" + check.IsChecked + "";combo="" + combo.SelectedIndex);
                var panel = new StackPanel();
                panel.Children.Add(new TextBlock { Text = ""WPF Tool Window"" });
                panel.Children.Add(name);
                panel.Children.Add(check);
                panel.Children.Add(combo);
                panel.Children.Add(button);
                return panel;
            }
        }
    }

    [Export(typeof(IToolWindowContentProvider))]
    sealed class LegacyToolWindowProvider : IToolWindowContentProvider
    {
        readonly LegacyWindowContent content = new LegacyWindowContent();
        readonly LegacyWpfWindowContent wpfContent = new LegacyWpfWindowContent();
        public IEnumerable<ToolWindowContentInfo> ContentInfos
        {
            get
            {
                yield return new ToolWindowContentInfo(content.Guid, AppToolWindowLocation.DefaultHorizontal, 0, false);
                yield return new ToolWindowContentInfo(wpfContent.Guid, AppToolWindowLocation.DefaultHorizontal, 1, false);
            }
        }
        public ToolWindowContent? GetOrCreate(Guid guid) => guid == content.Guid ? content : guid == wpfContent.Guid ? wpfContent : null;
    }

    [ExportTreeNodeDataProvider(Guid = DocumentTreeViewConstants.ASSEMBLY_NODE_GUID)]
    sealed class LegacyTreeProvider : ITreeNodeDataProvider
    {
        public IEnumerable<TreeNodeData> Create(TreeNodeDataProviderContext context)
        {
            yield return new LegacyTreeNode();
        }
    }

    sealed class LegacyTreeNode : DocumentTreeNodeData
    {
        public static readonly Guid TheGuid = new Guid(""44444444-4444-4444-4444-444444444444"");
        public override Guid Guid => TheGuid;
        public override NodePathName NodePathName => new NodePathName(TheGuid);
        protected override ImageReference GetIcon(IDotNetImageService dnImgMgr) => ImageReference.None;
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.Text, ""Legacy Assembly Node"");
        public override bool Activate() { Log.Write(""Node:Activated""); return true; }
    }

    [Export(typeof(IAppSettingsPageProvider))]
    sealed class LegacySettingsProvider : IAppSettingsPageProvider
    {
        readonly ISettingsService settings;
        [ImportingConstructor] LegacySettingsProvider(ISettingsService settings) => this.settings = settings;
        public IEnumerable<AppSettingsPage> Create() { yield return new LegacySettingsPage(settings); yield return new LegacyWpfSettingsPage(); yield return new LegacyApply2Page(); yield return new LegacyTopLevelEarlyPage(); }
    }

    sealed class LegacyTopLevelEarlyPage : AppSettingsPage
    {
        public override Guid Guid => new Guid(""66666666-6666-6666-6666-666666666660"");
        public override double Order => 500;
        public override string Title => ""Legacy Early Root"";
        public override object? UIObject => ""legacy early root"";
        public override void OnApply() => Log.Write(""EarlyRoot:Applied"");
        public override void OnClosed() => Log.Write(""EarlyRoot:Closed"");
    }

    sealed class LegacyApply2Page : AppSettingsPage, IAppSettingsPage2
    {
        public override Guid Guid => new Guid(""66666666-6666-6666-6666-666666666661"");
        public override Guid ParentGuid => new Guid(AppSettingsConstants.GUID_COMPILER);
        public override double Order => 25000;
        public override string Title => ""Legacy Compiler Extra"";
        public override object? UIObject => ""legacy compiler extra"";
        public override void OnApply() => throw new InvalidOperationException(""OnApply(IAppRefreshSettings) must be called for IAppSettingsPage2"");
        public void OnApply(IAppRefreshSettings appRefreshSettings)
        {
            appRefreshSettings.Add(new Guid(""77777777-7777-7777-7777-777777777777""), ""value"");
            Log.Write(""Apply2:Applied:"" + (appRefreshSettings != null));
        }
        public override void OnClosed() => Log.Write(""Apply2:Closed"");
    }

    [Export(typeof(IAppSettingsModifiedListener))]
    sealed class LegacySettingsListener : IAppSettingsModifiedListener
    {
        public void OnSettingsModified(IAppRefreshSettings appRefreshSettings)
        {
            var key = new Guid(""77777777-7777-7777-7777-777777777777"");
            Log.Write(""Listener:"" + appRefreshSettings.Has(key) + "":"" + appRefreshSettings.GetValue(key));
        }
    }

    sealed class LegacySettingsPage : AppSettingsPage
    {
        readonly ISettingsService settings;
        public LegacySettingsPage(ISettingsService settings) => this.settings = settings;
        public override Guid Guid => new Guid(""55555555-5555-5555-5555-555555555555"");
        public override double Order => 100;
        public override string Title => ""Legacy Settings"";
        public override object? UIObject => ""Legacy settings page"";
        public override void OnApply()
        {
            settings.RecreateSection(Ids.Settings).Attribute(""PageApplied"", true);
            Log.Write(""Settings:Applied"");
        }
    }

    sealed class LegacyWpfSettingsPage : AppSettingsPage
    {
        readonly TextBox nameBox = new TextBox { Text = ""alpha"" };
        readonly CheckBox featureCheck = new CheckBox { Content = ""Enable feature"", IsChecked = false };
        readonly ComboBox modeCombo = new ComboBox();
        public LegacyWpfSettingsPage()
        {
            modeCombo.Items.Add(""One""); modeCombo.Items.Add(""Two""); modeCombo.SelectedIndex = 0;
        }
        public override Guid Guid => Ids.WpfSettings;
        public override double Order => 101;
        public override string Title => ""Legacy WPF Settings"";
        public override object? UIObject
        {
            get
            {
                var button = new Button { Content = ""Probe"" };
                button.Click += (s, e) => Log.Write(""WpfSettings:button="" + nameBox.Text + "";"" + featureCheck.IsChecked + "";"" + modeCombo.SelectedIndex);
                var panel = new StackPanel();
                panel.Children.Add(new TextBlock { Text = ""WPF Settings"" });
                panel.Children.Add(nameBox);
                panel.Children.Add(featureCheck);
                panel.Children.Add(modeCombo);
                panel.Children.Add(button);
                return panel;
            }
        }
        public override void OnApply() => Log.Write(""WpfSettings:apply="" + nameBox.Text + "";"" + featureCheck.IsChecked + "";"" + modeCombo.SelectedIndex);
    }

    [Export(typeof(IDecompilerProvider))]
    sealed class LegacyDecompilerProvider : IDecompilerProvider
    {
        public IEnumerable<IDecompiler> Create() { yield return new LegacyDecompiler(); }
    }

    sealed class LegacySettings : DecompilerSettingsBase
    {
        public override DecompilerSettingsBase Clone() => new LegacySettings();
        public override int Version => 1;
        public override event EventHandler? VersionChanged { add { } remove { } }
        public override IEnumerable<IDecompilerOption> Options => Array.Empty<IDecompilerOption>();
    }

    sealed class LegacyColorProvider : MetadataTextColorProvider { }

    sealed class LegacyDecompiler : IDecompiler
    {
        public DecompilerSettingsBase Settings { get; } = new LegacySettings();
        public MetadataTextColorProvider MetadataTextColorProvider { get; } = new LegacyColorProvider();
        public string ContentTypeString => ""text"";
        public string GenericNameUI => ""Legacy"";
        public string UniqueNameUI => ""Legacy Test Language"";
        public double OrderUI => 0;
        public Guid GenericGuid => new Guid(""66666666-6666-6666-6666-666666666666"");
        public Guid UniqueGuid => new Guid(""77777777-7777-7777-7777-777777777777"");
        public string FileExtension => "".txt"";
        public string? ProjectFileExtension => null;
        public void WriteName(ITextColorWriter output, TypeDef type) => output.Write(type.FullName);
        public void WriteName(ITextColorWriter output, PropertyDef property, bool? isIndexer) => output.Write(property.Name);
        public void WriteType(ITextColorWriter output, ITypeDefOrRef? type, bool includeNamespace, IHasCustomAttribute? customAttributeProvider = null) => output.Write(type?.FullName ?? """");
        public void Decompile(MethodDef method, IDecompilerOutput output, DecompilationContext ctx) => output.Write(""Legacy decompiled method: "" + method.FullName, BoxedTextColor.Text);
        public void Decompile(PropertyDef property, IDecompilerOutput output, DecompilationContext ctx) => output.Write(""Legacy decompiled property: "" + property.FullName, BoxedTextColor.Text);
        public void Decompile(FieldDef field, IDecompilerOutput output, DecompilationContext ctx) => output.Write(""Legacy decompiled field: "" + field.FullName, BoxedTextColor.Text);
        public void Decompile(EventDef ev, IDecompilerOutput output, DecompilationContext ctx) => output.Write(""Legacy decompiled event: "" + ev.FullName, BoxedTextColor.Text);
        public void Decompile(TypeDef type, IDecompilerOutput output, DecompilationContext ctx) => output.Write(""Legacy decompiled type: "" + type.FullName, BoxedTextColor.Text);
        public void DecompileNamespace(string @namespace, IEnumerable<TypeDef> types, IDecompilerOutput output, DecompilationContext ctx) => output.Write(""Legacy decompiled ns: "" + @namespace, BoxedTextColor.Text);
        public void Decompile(AssemblyDef asm, IDecompilerOutput output, DecompilationContext ctx) => output.Write(""Legacy decompiled assembly: "" + asm.FullName, BoxedTextColor.Text);
        public void Decompile(ModuleDef mod, IDecompilerOutput output, DecompilationContext ctx) => output.Write(""Legacy decompiled module: "" + mod.Name, BoxedTextColor.Text);
        public void WriteToolTip(ITextColorWriter output, IMemberRef member, IHasCustomAttribute? typeAttributes) => output.Write(member.FullName);
        public void WriteNamespaceToolTip(ITextColorWriter output, string? @namespace) => output.Write(@namespace ?? """");
        public void Write(ITextColorWriter output, IMemberRef member, FormatterOptions flags) => output.Write(member.FullName);
        public bool ShowMember(IMemberRef member) => true;
    }

    [ExportDocumentTabContentFactory]
    sealed class LegacyDocFactory : IDocumentTabContentFactory
    {
        public DocumentTabContent? Create(IDocumentTabContentFactoryContext context)
        {
            var node = context.Nodes.OfType<LegacyTreeNode>().FirstOrDefault();
            return node is null ? null : new LegacyDocContent(node);
        }
        public Guid? Serialize(DocumentTabContent content, ISettingsSection section) => null;
        public DocumentTabContent? Deserialize(Guid guid, ISettingsSection section, IDocumentTabContentFactoryContext context) => null;
    }

    sealed class LegacyDocContent : DocumentTabContent
    {
        readonly LegacyTreeNode node;
        public LegacyDocContent(LegacyTreeNode node) => this.node = node;
        public override string Title => ""Legacy Factory Doc"";
        public override DocumentTabContent Clone() => new LegacyDocContent(node);
        public override DocumentTabUIContext CreateUIContext(IDocumentTabUIContextLocator locator) => new LegacyDocUiContext();
    }

    sealed class LegacyDocUiContext : DocumentTabUIContext
    {
        public override object? UIObject => ""Legacy factory document content"";
    }
}
";

    private static string CompileLegacyFixture(string directory)
    {
        var output = Path.Combine(directory, "Legacy.Sample.x.dll");
        var references = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddReference(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !seen.Add(path))
                return;
            try
            {
                AssemblyName.GetAssemblyName(path);
                references.Add(MetadataReference.CreateFromFile(path));
            }
            catch { }
        }
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                AddReference(path);
        }
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try { AddReference(assembly.Location); } catch { }
        }
        // Ensure the classic dnSpy contract shims and dnlib are referenced even if not loaded yet.
        AddReference(typeof(dnSpy.Contracts.Extension.IExtension).Assembly.Location);
        AddReference(typeof(dnSpy.Contracts.Decompiler.IDecompiler).Assembly.Location);
        AddReference(typeof(System.ComponentModel.Composition.ExportAttribute).Assembly.Location);
        AddReference(typeof(dnlib.DotNet.TypeDef).Assembly.Location);
        AddReference(typeof(System.Windows.Controls.StackPanel).Assembly.Location);

        var tree = CSharpSyntaxTree.ParseText(FixtureSource);
        var compilation = CSharpCompilation.Create(
            "Legacy.Sample.x",
            new[] { tree },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = compilation.Emit(output);
        if (!result.Success)
            throw new InvalidOperationException("Fixture compile failed:\n" + string.Join("\n", result.Diagnostics.Select(d => d.ToString())));
        return output;
    }

    private static (string Directory, string LogPath) CreateTemp()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-legacy-ext-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return (dir, Path.Combine(dir, "events.log"));
    }

    [AvaloniaFact]
    public void ClassicXdlExtension_LoadsAndContributesRealFeatures()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            CompileLegacyFixture(dir);
            var logs = new List<string>();
            var host = new ExtensionHost((message, _) => logs.Add(message), profile);
            host.SetProfileDirectory(profile);
            host.AddExtraDirectory(dir);
            host.Discover();

            Assert.Empty(host.FailedExtensions);
            var info = Assert.Single(host.Extensions, e => e.Id.StartsWith("legacy:", StringComparison.Ordinal));
            Assert.Equal("Legacy Sample", info.Name);
            Assert.Equal("Legacy sample extension", info.Description);
            Assert.True(info.Enabled);
            Assert.NotEmpty(info.Features);

            var lines = File.Exists(logPath) ? File.ReadAllLines(logPath).ToList() : new List<string>();
            Assert.Contains("Event:Loaded", lines);
            Assert.Contains("Auto:Before", lines);
            Assert.Contains("Auto:AfterLoaded", lines);

            var legacyCommands = host.Commands.Where(c => c.Title == "Legacy Command").ToList();
            Assert.True(legacyCommands.Count == 1, "Commands: " + string.Join(" | ", host.Commands.Select(c => c.Title + "@" + c.Id)));
            var command = legacyCommands[0];
            command.Execute();
            Assert.Contains("Command:Executed", File.ReadAllLines(logPath));
            command.Execute();
            Assert.Contains("Legacy command executed", logs);
            Assert.Contains("Context:Executed", ExecuteContextCommand(host));
            var contextCommand = host.ContextMenuItems.Single(c => c.Path == "Legacy Tree Command" && c.Target == ExtensionContextMenuTarget.ExplorerTree);
            Assert.False(string.IsNullOrEmpty(contextCommand.CommandId));
            Assert.Contains(host.MenuItems, m => m.Path == "Legacy/Legacy Command" && m.KeyGesture == "Ctrl+Alt+L");
            Assert.Contains(host.ToolBarItems, t => t.Title == "Legacy TB");

            var toolbar = Assert.Single(host.Commands, c => c.Title == "Legacy TB");
            toolbar.Execute();
            Assert.Contains("Toolbar:Executed", File.ReadAllLines(logPath));
            Assert.Contains("Legacy toolbar executed", logs);

            var tw = Assert.Single(host.ToolWindows, t => t.Title == "Legacy Sample Window");
            var content = tw.CreateContent();
            var stack = Assert.IsType<StackPanel>(content);
            Assert.Contains(stack.Children.OfType<TextBlock>(), t => t.Text == "Legacy tool window content");
            Assert.Contains("ToolWindow:Visible", File.ReadAllLines(logPath));

            var decompiler = Assert.Single(host.LegacyDecompilers);
            Assert.Equal("Legacy Test Language", decompiler.Name);
            using var workspace = new AssemblyWorkspace();
            var loaded = workspace.LoadAssembly(SampleAssemblyPath);
            Assert.Contains("Legacy decompiled assembly", decompiler.Decompile(loaded, loaded.Tree));

            var treeNode = Assert.Single(loaded.Tree.GetChildren(), c => c.DisplayName == "Legacy Assembly Node");
            var nodeContent = Assert.IsAssignableFrom<IExtensionTreeNodeContent>(treeNode.MetadataObject);
            Assert.Contains("Legacy factory document content", nodeContent.GetDocumentText());

            var page = Assert.Single(host.SettingsPages, p => p.Title == "Legacy Settings");
            page.Save();
            host.NotifyAppLoaded();
            host.Shutdown();
            lines = File.ReadAllLines(logPath).ToList();
            Assert.Contains("Event:AppLoaded", lines);
            Assert.Contains("Auto:AppLoaded", lines);
            Assert.Contains("ArgsHandler", lines);
            Assert.Contains("Settings:Applied", lines);
            Assert.Contains("Event:AppExit", lines);
            var legacySettingsPath = Path.Combine(profile, "legacy-extensions", "settings.json");
            Assert.True(File.Exists(legacySettingsPath));
            var settingsJson = File.ReadAllText(legacySettingsPath);
            Assert.Contains("PageApplied", settingsJson);
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }


    [AvaloniaFact]
    public void ClassicExtensionInExtensionsSubdirectoryLoadsAndDisabledExtensionIsSkipped()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            var extDir = Path.Combine(dir, "Extensions", "Nested");
            Directory.CreateDirectory(extDir);
            CompileLegacyFixture(extDir);
            var settings = new SettingsService(profile);
            var loaded = settings.Load();
            loaded.DisabledExtensions.Add("legacy:Legacy Sample");
            settings.Save();

            var vm = new MainWindowViewModel(settings, new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var info = vm.Extensions.Extensions.Single(e => e.Id == "legacy:Legacy Sample");
            Assert.False(info.Enabled);
            Assert.Empty(vm.Extensions.LegacyDecompilers);
            Assert.DoesNotContain(vm.Extensions.Commands, c => c.Title == "Legacy Command");
            Assert.False(File.Exists(logPath) && File.ReadAllText(logPath).Contains("Event:Loaded", StringComparison.Ordinal));
            vm.ShutdownExtensions();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void ClassicSettingsPagesAreRegisteredOnceAndAppliedOnce()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            CompileLegacyFixture(dir);
            var settings = new SettingsService(profile);
            var vm = new MainWindowViewModel(settings, new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var dialog = new SettingsDialog(vm);
            var legacyPageKeys = dialog.PageKeys.Where(k => k.Contains("55555555", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.Single(legacyPageKeys);
            Assert.Single(FlattenCategories(dialog.Categories), n => n.Title == "Legacy Settings");
            var applyBefore = File.Exists(logPath) ? File.ReadAllLines(logPath).Count(l => l == "Settings:Applied") : 0;
            Assert.True(dialog.SaveSettings());
            var lines = File.ReadAllLines(logPath);
            Assert.Equal(applyBefore + 1, lines.Count(l => l == "Settings:Applied"));
            Assert.Equal(1, lines.Count(l => l.StartsWith("WpfSettings:apply=", StringComparison.Ordinal)));
            dialog.Close();
            vm.ShutdownExtensions();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void ClassicSettingsPagesUseBaselinePlacementOrderAndLifecycle()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            CompileLegacyFixture(dir);
            var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var dialog = new SettingsDialog(vm);
            dialog.Show();
            Dispatcher.UIThread.RunJobs();
            // Top-level extension pages are placed in the root by Order (not under Legacy Extensions).
            var rootTitles = dialog.Categories.Select(c => c.Title).ToList();
            var earlyIdx = rootTitles.IndexOf("Legacy Early Root");
            var envIdx = rootTitles.IndexOf("Environment");
            var decIdx = rootTitles.IndexOf("Decompiler");
            Assert.True(envIdx >= 0 && earlyIdx > envIdx && decIdx > earlyIdx, string.Join(" > ", rootTitles));
            // ParentGuid = AppSettingsConstants.GUID_COMPILER places the page under Compiler ordered by Order.
            var compilerGroup = dialog.Categories.Single(c => c.Title == "Compiler");
            var compilerTitles = compilerGroup.Children.Select(c => c.Title).ToList();
            Assert.Contains("Legacy Compiler Extra", compilerTitles);
            Assert.Equal("Legacy Compiler Extra", compilerTitles[^1]);
            Assert.DoesNotContain(dialog.Categories, c => c.Title == "Legacy Extensions");

            // Loading is lazy and idempotent; CreateView returns the same control.
            var provider = vm.Extensions.SettingsPages.Single(p => p.Title == "Legacy Compiler Extra");
            var view1 = provider.CreateView();
            var view2 = provider.CreateView();
            Assert.NotNull(view1);
            Assert.Same(view1, view2);

            Assert.True(dialog.SaveSettings());
            var lines = File.ReadAllLines(logPath);
            Assert.Contains("Apply2:Applied:True", lines);
            Assert.Contains("Listener:True:value", lines);
            Assert.Contains("EarlyRoot:Applied", lines);
            Assert.Contains("Apply2:Closed", lines);
            Assert.Contains("EarlyRoot:Closed", lines);
            Assert.Equal(1, lines.Count(l => l == "Apply2:Closed"));
            Assert.Equal(1, lines.Count(l => l == "EarlyRoot:Closed"));
            dialog.Close();
            vm.ShutdownExtensions();

            // Cancel path: no OnApply, but OnClosed still fires once.
            File.Delete(logPath);
            var vm2 = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var dialog2 = new SettingsDialog(vm2);
            dialog2.Show();
            Dispatcher.UIThread.RunJobs();
            dialog2.Close();
            var cancelLines = File.Exists(logPath) ? File.ReadAllLines(logPath) : Array.Empty<string>();
            Assert.DoesNotContain("Apply2:Applied:True", cancelLines);
            Assert.Contains("Apply2:Closed", cancelLines);
            Assert.Contains("EarlyRoot:Closed", cancelLines);
            vm2.ShutdownExtensions();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    private static IEnumerable<SettingsCategoryNode> FlattenCategories(IEnumerable<SettingsCategoryNode> nodes)
    {
        foreach (var node in nodes)
        {
            yield return node;
            foreach (var child in FlattenCategories(node.Children))
                yield return child;
        }
    }

    [AvaloniaFact]
    public async Task ClassicContextMenuUsesLiveExplorerAndCodeDocumentContext()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            CompileLegacyFixture(dir);
            var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            var loaded = vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
            var methodNode = loaded.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Method && n.Token != 0);
            var explorerLive = new ExtensionContextMenuContext(ExtensionContextMenuTarget.ExplorerTree, loaded, methodNode, methodNode.Token, null, false, false);
            var command = vm.Extensions.Commands.Single(c => c.Title == "Legacy Context Probe");
            var explorerEntry = vm.Extensions.ContextMenuItems.Single(c => c.Path == "Legacy Context Probe" && c.Target == ExtensionContextMenuTarget.ExplorerTree);
            Assert.True(explorerEntry.Predicate!(explorerLive));
            Assert.True(command.CanExecuteWithContext!(explorerLive));
            command.ExecuteWithContext!(explorerLive);
            var explorerLine = File.ReadAllLines(logPath).Last(l => l.StartsWith("ContextProbe:", StringComparison.Ordinal));
            Assert.Contains("creator=F64505EB-6D8B-4332-B697-73B2D1EE6C37", explorerLine, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("nodes=1", explorerLine);
            Assert.True(explorerLine.Contains("token=" + methodNode.Token.ToString("X8"), StringComparison.Ordinal), explorerLine);
            Assert.True(explorerLine.Contains("ref=" + methodNode.Token.ToString("X8"), StringComparison.Ordinal), explorerLine);

            var typeNode = loaded.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Type && n.FullName == "DnSpy.SampleLibrary.TaskBoard");
            var doc = await vm.OpenEntityAsync(loaded, typeNode, DecompilerLanguage.CSharp, recordHistory: false);
            Assert.NotNull(doc);
            var codeLive = new ExtensionContextMenuContext(ExtensionContextMenuTarget.CodeDocument, loaded, doc!.Node, doc.EntityToken != 0 ? doc.EntityToken : typeNode.Token, doc.Kind.ToString(), false, false);
            var codeEntry = vm.Extensions.ContextMenuItems.Single(c => c.Path == "Legacy Context Probe" && c.Target == ExtensionContextMenuTarget.CodeDocument);
            Assert.True(codeEntry.Predicate!(codeLive));
            Assert.True(command.CanExecuteWithContext!(codeLive));
            command.ExecuteWithContext!(codeLive);
            var codeLine = File.ReadAllLines(logPath).Last(l => l.StartsWith("ContextProbe:", StringComparison.Ordinal));
            Assert.Contains("creator=FF1980C8-049C-4B9C-8298-5B5C30558A97", codeLine, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("nodes=1", codeLine);
            var expectedToken = doc.EntityToken != 0 ? doc.EntityToken : typeNode.Token;
            Assert.True(codeLine.Contains("token=" + expectedToken.ToString("X8"), StringComparison.Ordinal), codeLine);
            Assert.True(codeLine.Contains("ref=" + expectedToken.ToString("X8"), StringComparison.Ordinal), codeLine);
            Assert.NotEqual(explorerLine, codeLine);
            vm.ShutdownExtensions();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void ClassicMessageBoxUsesHostDialogPromptAndFallback()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            CompileLegacyFixture(dir);
            var dialogs = new HeadlessDialogService();
            dialogs.NextPrompt = "typed value";
            dialogs.MessageBoxResponses.Enqueue(dnSpy.Contracts.App.MsgBoxButton.Yes);
            var vm = new MainWindowViewModel(new SettingsService(profile), dialogs, new[] { dir }, suppressStartupRestore: true);
            var ask = vm.Extensions.Commands.Single(c => c.Title == "Legacy Ask Probe");
            ask.Execute();
            var lines = File.ReadAllLines(logPath);
            Assert.Contains("AskResult:typed value", lines);
            Assert.Contains("MsgBoxResult:Yes", lines);
            Assert.Contains(dialogs.MessageBoxCalls, c => c.Message.Contains("Legacy choice") && c.Buttons == (dnSpy.Contracts.App.MsgBoxButton.Yes | dnSpy.Contracts.App.MsgBoxButton.No));
            Assert.Contains(dialogs.ValidatedPromptCalls, c => c.Title == "Legacy Ask" && c.Verified == "");
            vm.ShutdownExtensions();

            var fallbackHost = new ExtensionHost((_, _) => { }, Path.Combine(dir, "fallback"));
            fallbackHost.SetProfileDirectory(Path.Combine(dir, "fallback"));
            fallbackHost.AddExtraDirectory(dir);
            fallbackHost.Discover();
            fallbackHost.Commands.Single(c => c.Title == "Legacy Ask Probe").Execute();
            var fallbackLines = File.ReadAllLines(logPath);
            Assert.Contains("AskResult:<null>", fallbackLines);
            Assert.Contains("MsgBoxResult:Yes", fallbackLines);
            fallbackHost.Shutdown();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void ClassicServicesToolWindowCloseAndWpfObjectsWork()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            CompileLegacyFixture(dir);
            var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            vm.Extensions.Commands.Single(c => c.Title == "Legacy Services Probe").Execute();
            var serviceLine = File.ReadAllLines(logPath).Last(l => l.StartsWith("Services:", StringComparison.Ordinal));
            Assert.Contains("title=True", serviceLine);
            Assert.Contains("tab=True", serviceLine);
            Assert.Contains("tree=True", serviceLine);
            Assert.Contains("wpf=True", serviceLine);
            Assert.Contains("locator=True", serviceLine);
            Assert.Contains("factory=True", serviceLine);
            Assert.Contains("docTree=True", serviceLine);
            Assert.Contains("factoryContent=True", serviceLine);

            vm.Extensions.Commands.Single(c => c.Title == "Legacy ToolWindow Probe").Execute();
            var toolLines = File.ReadAllLines(logPath);
            Assert.Contains("ToolWindowShow:True;True", toolLines);
            Assert.Contains("ToolWindowClose:False", toolLines);
            Assert.Contains("ToolWindowReopen:True;True", toolLines);
            var lifecycle = toolLines.Where(l => l.StartsWith("ToolWindow:", StringComparison.Ordinal)).ToList();
            Assert.Contains("ToolWindow:Added", lifecycle);
            Assert.Contains("ToolWindow:Visible", lifecycle);
            Assert.Contains("ToolWindow:Hidden", lifecycle);
            Assert.Contains("ToolWindow:Removed", lifecycle);
            Assert.True(lifecycle.IndexOf("ToolWindow:Added") < lifecycle.IndexOf("ToolWindow:Visible"), string.Join(",", lifecycle));
            Assert.True(lifecycle.IndexOf("ToolWindow:Visible") < lifecycle.IndexOf("ToolWindow:Hidden"), string.Join(",", lifecycle));
            Assert.True(lifecycle.IndexOf("ToolWindow:Removed") < lifecycle.LastIndexOf("ToolWindow:Visible"), string.Join(",", lifecycle));
            var toolWindowId = "legacy:toolwindow:22222222-2222-2222-2222-222222222222";
            Assert.True(vm.Extensions.IsToolWindowShown(toolWindowId));

            var wpfWindow = vm.Extensions.ToolWindows.Single(t => t.Title == "Legacy WPF Window");
            var toolContent = Assert.IsAssignableFrom<Avalonia.Controls.Control>(wpfWindow.CreateContent());
            var toolHost = new Window { Content = toolContent, Width = 500, Height = 400 };
            toolHost.Show();
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
            Dispatcher.UIThread.RunJobs();
            var frame = toolHost.CaptureRenderedFrame();
            Assert.NotNull(frame);
            var artifacts = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
            Directory.CreateDirectory(artifacts);
            var pngPath = Path.Combine(artifacts, "legacy-wpf-toolwindow.png");
            frame!.Save(pngPath, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
            Assert.True(File.Exists(pngPath));
            var textBox = toolContent.GetLogicalDescendants().OfType<TextBox>().First();
            var check = toolContent.GetLogicalDescendants().OfType<CheckBox>().First();
            var combo = toolContent.GetLogicalDescendants().OfType<ComboBox>().First();
            var apply = toolContent.GetLogicalDescendants().OfType<Button>().First(b => string.Equals(b.Content as string, "Apply", StringComparison.Ordinal));
            Assert.Equal("initial", textBox.Text);
            Assert.Equal(0, combo.SelectedIndex);
            textBox.Text = "beta";
            check.IsChecked = true;
            combo.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            apply.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(File.ReadAllLines(logPath).Any(l => l == "WpfToolWindow:name=beta;check=True;combo=2"), string.Join("|", File.ReadAllLines(logPath)));
            toolHost.Close();
            Dispatcher.UIThread.RunJobs();

            var wpfPage = vm.Extensions.SettingsPages.Single(p => p.Title == "Legacy WPF Settings");
            var pageControl = Assert.IsAssignableFrom<Avalonia.Controls.Control>(wpfPage.CreateView());
            var pageHost = new Window { Content = pageControl, Width = 500, Height = 400 };
            pageHost.Show();
            Dispatcher.UIThread.RunJobs();
            var pageBox = pageControl.GetLogicalDescendants().OfType<TextBox>().First();
            var pageCheck = pageControl.GetLogicalDescendants().OfType<CheckBox>().First();
            var pageCombo = pageControl.GetLogicalDescendants().OfType<ComboBox>().First();
            var pageButton = pageControl.GetLogicalDescendants().OfType<Button>().First(b => string.Equals(b.Content as string, "Probe", StringComparison.Ordinal));
            Assert.Equal("alpha", pageBox.Text);
            pageBox.Text = "gamma";
            pageCheck.IsChecked = true;
            pageCombo.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            pageButton.RaiseEvent(new RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.True(File.ReadAllLines(logPath).Any(l => l == "WpfSettings:button=gamma;True;1"), string.Join("|", File.ReadAllLines(logPath)));
            pageControl.GetLogicalDescendants().OfType<Button>().Last();
            wpfPage.Save();
            Assert.Contains("WpfSettings:apply=gamma;True;1", File.ReadAllLines(logPath));
            pageHost.Close();
            Dispatcher.UIThread.RunJobs();
            vm.ShutdownExtensions();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [AvaloniaFact]
    public void ClassicToolbarObjectRendersInteractiveControlAndRaisesSelection()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            CompileLegacyFixture(dir);
            var vm = new MainWindowViewModel(new SettingsService(profile), new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            var window = new MainWindow { DataContext = vm, Width = 1280, Height = 800 };
            window.Show();
            Dispatcher.UIThread.RunJobs();
            var toolbarCombo = window.GetLogicalDescendants().OfType<ComboBox>()
                .FirstOrDefault(c => c.Items.OfType<object>().Any(i => string.Equals(i?.ToString(), "Item #1", StringComparison.Ordinal)));
            Assert.NotNull(toolbarCombo);
            Assert.Equal(1, toolbarCombo!.SelectedIndex);
            toolbarCombo.SelectedIndex = 2;
            Dispatcher.UIThread.RunJobs();
            var lines = File.ReadAllLines(logPath);
            Assert.Contains("ToolbarObject:Selected=1", lines);
            Assert.Contains("ToolbarObject:Selected=2", lines);
            try { window.Close(); } catch { }
            Dispatcher.UIThread.RunJobs();
            vm.ShutdownExtensions();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, true); } catch { }
        }
    }
    private static string ExecuteContextCommand(ExtensionHost host)
    {
        var cmd = host.Commands.First(c => c.Title == "Legacy Tree Command");
        cmd.Execute();
        return Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG") is { } p && File.Exists(p)
            ? File.ReadAllText(p)
            : "";
    }

    [AvaloniaFact]
    public async Task ClassicTreeAndDecompiler_OpenRealDocumentsThroughViewModel()
    {
        var (dir, logPath) = CreateTemp();
        var profile = Path.Combine(dir, "profile");
        var previousLog = Environment.GetEnvironmentVariable("LEGACY_FIXTURE_LOG");
        Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", logPath);
        try
        {
            CompileLegacyFixture(dir);
            var settings = new SettingsService(profile);
            var vm = new MainWindowViewModel(settings, new HeadlessDialogService(), new[] { dir }, suppressStartupRestore: true);
            Assert.Contains(vm.Extensions.Extensions, e => e.Id.StartsWith("legacy:", StringComparison.Ordinal));
            Assert.True(await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
            var loaded = vm.Workspace.Assemblies.First(a => string.Equals(a.Path, Path.GetFullPath(SampleAssemblyPath), StringComparison.OrdinalIgnoreCase));
            var treeNode = Assert.Single(loaded.Tree.GetChildren(), c => c.DisplayName == "Legacy Assembly Node");
            await vm.OpenNodeAsync(treeNode);
            Assert.NotNull(vm.ActiveDocument);
            Assert.Contains("Legacy factory document content", vm.ActiveDocument!.Text);
            var decompiler = Assert.Single(vm.Extensions.LegacyDecompilers);
            await vm.OpenLegacyDecompiledAsync(decompiler, loaded, loaded.Tree);
            Assert.NotNull(vm.ActiveDocument);
            Assert.Contains("Legacy decompiled assembly", vm.ActiveDocument!.Text);
            Assert.Contains("Node:Activated", File.ReadAllLines(logPath));
            vm.ShutdownExtensions();
        }
        finally
        {
            Environment.SetEnvironmentVariable("LEGACY_FIXTURE_LOG", previousLog);
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
