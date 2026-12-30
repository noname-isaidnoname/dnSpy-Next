using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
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
        public static readonly Guid Settings = new Guid(""33333333-3333-3333-3333-333333333333"");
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

    [Export(typeof(IToolWindowContentProvider))]
    sealed class LegacyToolWindowProvider : IToolWindowContentProvider
    {
        readonly LegacyWindowContent content = new LegacyWindowContent();
        public IEnumerable<ToolWindowContentInfo> ContentInfos
        {
            get { yield return new ToolWindowContentInfo(content.Guid, AppToolWindowLocation.DefaultHorizontal, 0, false); }
        }
        public ToolWindowContent? GetOrCreate(Guid guid) => guid == content.Guid ? content : null;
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
        public IEnumerable<AppSettingsPage> Create() { yield return new LegacySettingsPage(settings); }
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
