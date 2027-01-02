using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace DnSpy.App.TearHost;

internal static class LegacyTearSupport
{
    private static string? _migrationDir;
    private static string? _migrationXml;
    private static ExtensionHost? _legacyHost;
    private static string? _legacyDir;
    private static string? _legacyProfile;
    private static string? _legacyLog;
    private static readonly List<string> _legacyOutput = new();

    private static string OldXml => $"""
<settings>
  <section _="34CF0AF5-D265-4393-BC68-9B8C9B8EA622" ThemeGuid="61AA341E-281D-4154-985F-C81E9269034B" ShowAllThemes="true" />
  <section _="4D05C47D-3F6A-429E-9CB3-232E10D45468" UIName="de" />
  <section _="3E04ABE0-FD5E-4938-B40C-F86AA0FA377D" SyntaxHighlight="false" SingleClickExpandsTreeViewChildren="false" ShowAssemblyVersion="false" ShowToken="false" FilterDraggedItems="2" MemberKind0="0" MemberKind1="1" MemberKind2="2" MemberKind3="3" MemberKind4="4" />
  <section _="53863C11-DF95-43F2-8F86-5E9DFCCE6893">
    <section _="FileLists" name="My List">
      <section _="FileList" name="My List"><section _="File" name="C:\Lib\One.dll" /></section>
    </section>
    <section _="TabGroupWindow" name="Main" index="0" is-horizontal="true">
      <section _="TabGroup" index="0">
        <section _="Tab">
          <section _="Content" _g_="DE0390B0-747C-4F53-9CFF-1D10B93DD5DD" Language="F5A318D4-4B2A-48D2-AE33-F4D2B1EFF4B0" />
          <section _="UI" CaretPosition="12" TopLinePosition="0" />
          <section _="TabUI" zoom="1.5" />
          <section _="Path">
            <section _="Name" id="AB10C139-2735-4595-9E47-2EE0EE247C6D" name="{System.Security.SecurityElement.Escape(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location.ToUpperInvariant())}" />
            <section _="Name" id="21FE74FA-4413-4F4F-964C-63DC966D66CC" name="DnSpy.SampleLibrary" />
            <section _="Name" id="EB18E75B-3627-405F-B7A0-B2F38FCDC071" name="DnSpy.SampleLibrary.TaskBoard" />
          </section>
        </section>
      </section>
    </section>
  </section>
  <section _="33E1988B-8EFF-4F4C-A064-FA99A7D0C64D">
    <section _="SavedWindowState" Bounds="10,20,1500,950" IsFullScreen="true" WindowState="2" />
    <section _="MainWindowControlState">
      <section _="ToolWindow" location="1" index="0" is-horizontal="false"><section _="Group" index="0"><section _="Content" g="A13FFEAD-9F74-4456-9204-034EDBDE3244" /></section></section>
    </section>
  </section>
  <section _="6A7E565D-DC09-4AAE-A7C8-E86A835FCBFC" LanguageGuid="9EF276FD-3293-42A4-B48A-1D6A69086B3D" />
  <section _="EAA1BE38-7A55-44AF-AD93-5B7EE2327EDD">
    <section _="Bookmark" IsEnabled="true" Name="Tear Bookmark" Labels="a, b">
      <section _="BML" __BMT="DotNetBody" Token="100663297" Offset="0" AssemblyFullName="Test, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null" ModuleName="Test.dll" />
    </section>
  </section>
  <section _="91F1ED94-1BEA-4853-9240-B542A7D022CA" UseHexadecimal="false" SortLocals="true" FullString="true" />
  <section _="FBC6039C-8A7A-49DC-9C32-52C1B73DE0A3">
    <section _="Breakpoint" IsEnabled="true" Labels="bp">
      <section _="BPL" Token="100663297" Offset="0" AssemblyFullName="Test" ModuleName="Test.dll" Method="System.Void C::M()" />
      <section _="Condition" Kind="1" Condition="x &gt; 2" />
    </section>
  </section>
  <section _="4052EF89-2381-4CD0-B296-A5497C204B98">
    <section _="Watch" Index="0"><section _="Expression" Value="x" /><section _="Expression" Value="y" /></section>
  </section>
</settings>
""";

    private const string FixtureSource = @"
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.ComponentModel.Composition;
using dnSpy.Contracts.App;
using dnSpy.Contracts.Documents.TreeView;
using dnSpy.Contracts.Extension;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Menus;
using dnSpy.Contracts.Settings;
using dnSpy.Contracts.Settings.Dialog;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.ToolWindows;
using dnSpy.Contracts.ToolWindows.App;
using dnSpy.Contracts.TreeView;
using dnSpy.Contracts.Decompiler;
using dnlib.DotNet;

[assembly: AssemblyTitle(""Tear Legacy"")]
[assembly: AssemblyProduct(""Tear Legacy"")]

namespace TearLegacy
{
    static class Log
    {
        public static void Write(string s)
        {
            var p = Environment.GetEnvironmentVariable(""TEAR_LEGACY_LOG"");
            if (!string.IsNullOrEmpty(p)) File.AppendAllText(p, s + ""\n"");
        }
    }

    [ExportExtension]
    sealed class TearExtension : IExtension
    {
        public IEnumerable<string> MergedResourceDictionaries { get { yield break; } }
        public ExtensionInfo ExtensionInfo => new ExtensionInfo { ShortDescription = ""Tear legacy extension"" };
        public void OnEvent(ExtensionEvent @event, object? obj) => Log.Write(""Event:"" + @event);
    }

    [ExportAutoLoaded(LoadType = AutoLoadedLoadType.BeforeExtensions)]
    sealed class TearAuto : IAutoLoaded
    {
        [ImportingConstructor] TearAuto() { Log.Write(""Auto:Before""); }
    }

    public static class Ids
    {
        public const string Menu = ""88888888-8888-8888-8888-888888888888"";
        public const string ToolWindow = ""99999999-9999-9999-9999-999999999999"";
        public static readonly Guid Settings = new Guid(""AAAAAAAA-AAAA-AAAA-AAAA-AAAAAAAAAAAA"");
    }

    [ExportMenu(OwnerGuid = MenuConstants.APP_MENU_GUID, Guid = Ids.Menu, Header = ""_TearLegacy"")]
    sealed class TearMenu : IMenu { }

    [ExportMenuItem(OwnerGuid = Ids.Menu, Header = ""Tear Legacy Command"", Group = ""0,G"", Order = 0)]
    sealed class TearCommand : MenuItemBase
    {
        readonly ISettingsService settings;
        [ImportingConstructor] TearCommand(ISettingsService settings) => this.settings = settings;
        public override void Execute(IMenuItemContext context)
        {
            settings.RecreateSection(Ids.Settings).Attribute(""Ran"", true);
            Log.Write(""Command:Executed"");
            MsgBox.Instance.Show(""Tear legacy ran"");
        }
    }

    sealed class TearWindow : ToolWindowContent
    {
        public override Guid Guid => new Guid(Ids.ToolWindow);
        public override string Title => ""Tear Legacy Window"";
        public override object? UIObject => ""Tear legacy content"";
    }

    [Export(typeof(IToolWindowContentProvider))]
    sealed class TearWindowProvider : IToolWindowContentProvider
    {
        readonly TearWindow window = new TearWindow();
        public IEnumerable<ToolWindowContentInfo> ContentInfos { get { yield return new ToolWindowContentInfo(window.Guid); } }
        public ToolWindowContent? GetOrCreate(Guid guid) => guid == window.Guid ? window : null;
    }

    [Export(typeof(IAppSettingsPageProvider))]
    sealed class TearSettingsProvider : IAppSettingsPageProvider
    {
        readonly ISettingsService settings;
        [ImportingConstructor] TearSettingsProvider(ISettingsService settings) => this.settings = settings;
        public IEnumerable<AppSettingsPage> Create() { yield return new TearSettingsPage(settings); yield return new TearApply2Page(); yield return new TearTopPage(); }
    }

    sealed class TearSettingsPage : AppSettingsPage
    {
        readonly ISettingsService settings;
        public TearSettingsPage(ISettingsService settings) => this.settings = settings;
        public override Guid Guid => new Guid(""BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBBB"");
        public override double Order => 1;
        public override string Title => ""Tear Legacy Settings"";
        public override object? UIObject => ""Tear legacy settings"";
        public override void OnApply()
        {
            settings.RecreateSection(Ids.Settings).Attribute(""Applied"", true);
            Log.Write(""Settings:Applied"");
        }
    }

    sealed class TearApply2Page : AppSettingsPage, IAppSettingsPage2
    {
        public override Guid Guid => new Guid(""BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBB2"");
        public override Guid ParentGuid => new Guid(AppSettingsConstants.GUID_COMPILER);
        public override double Order => 25000;
        public override string Title => ""Tear Compiler Extra"";
        public override object? UIObject => ""tear compiler extra"";
        public override void OnApply() => throw new InvalidOperationException(""OnApply(IAppRefreshSettings) expected"");
        public void OnApply(IAppRefreshSettings appRefreshSettings)
        {
            appRefreshSettings.Add(new Guid(""DDDDDDDD-DDDD-DDDD-DDDD-DDDDDDDDDDDD""), ""refresh-value"");
            Log.Write(""TearApply2:Applied"");
        }
        public override void OnClosed() => Log.Write(""TearApply2:Closed"");
    }

    sealed class TearTopPage : AppSettingsPage
    {
        public override Guid Guid => new Guid(""BBBBBBBB-BBBB-BBBB-BBBB-BBBBBBBBBBB3"");
        public override double Order => 500;
        public override string Title => ""Tear Top Settings"";
        public override object? UIObject => ""tear top settings"";
        public override void OnApply() => Log.Write(""TearTop:Applied"");
        public override void OnClosed() => Log.Write(""TearTop:Closed"");
    }

    [Export(typeof(IAppSettingsModifiedListener))]
    sealed class TearSettingsListener : IAppSettingsModifiedListener
    {
        public void OnSettingsModified(IAppRefreshSettings appRefreshSettings)
        {
            var key = new Guid(""DDDDDDDD-DDDD-DDDD-DDDD-DDDDDDDDDDDD"");
            Log.Write(""TearListener:"" + appRefreshSettings.Has(key) + "":"" + appRefreshSettings.GetValue(key));
        }
    }

    [ExportTreeNodeDataProvider(Guid = DocumentTreeViewConstants.ASSEMBLY_NODE_GUID)]
    sealed class TearTreeProvider : ITreeNodeDataProvider
    {
        public IEnumerable<TreeNodeData> Create(TreeNodeDataProviderContext context) { yield return new TearNode(); }
    }

    sealed class TearNode : DocumentTreeNodeData
    {
        public static readonly Guid Id = new Guid(""CCCCCCCC-CCCC-CCCC-CCCC-CCCCCCCCCCCC"");
        public override Guid Guid => Id;
        public override NodePathName NodePathName => new NodePathName(Id);
        protected override ImageReference GetIcon(IDotNetImageService dnImgMgr) => ImageReference.None;
        protected override void WriteCore(ITextColorWriter output, IDecompiler decompiler, DocumentNodeWriteOptions options) =>
            output.Write(BoxedTextColor.Text, ""Tear Legacy Node"");
    }
}
";

    public static JsonObject MigrationReset()
    {
        _migrationDir ??= Path.Combine(Path.GetTempPath(), "dnspy-tear-legacy-" + Environment.ProcessId);
        try { if (Directory.Exists(_migrationDir)) Directory.Delete(_migrationDir, true); } catch { }
        Directory.CreateDirectory(_migrationDir);
        var profile = Path.Combine(_migrationDir, "profile");
        Directory.CreateDirectory(profile);
        _migrationXml = Path.Combine(profile, "dnSpy.xml");
        File.WriteAllText(_migrationXml, OldXml);
        var service = new SettingsService(profile);
        var settings = service.Load();
        return MigrationSnapshot(service, settings, profile);
    }

    public static JsonObject MigrationModifyOld()
    {
        if (_migrationXml is null) MigrationReset();
        var migrationXml = _migrationXml ?? throw new InvalidOperationException("Migration XML path was not initialized.");
        File.WriteAllText(migrationXml, """
<settings>
  <section _="34CF0AF5-D265-4393-BC68-9B8C9B8EA622" ThemeGuid="B3D71E74-C353-4206-9AD1-05847BE95CBE" />
</settings>
""");
        var profile = Path.Combine(Path.GetDirectoryName(migrationXml)!, "");
        var service = new SettingsService(profile);
        var settings = service.Load();
        return MigrationSnapshot(service, settings, profile);
    }

    private static JsonObject MigrationSnapshot(SettingsService service, AppSettings s, string profile)
    {
        return new JsonObject
        {
            ["ok"] = true,
            ["theme"] = s.Theme,
            ["language"] = s.Language,
            ["explorerSyntaxHighlight"] = s.ExplorerSyntaxHighlight,
            ["bookmarkCount"] = s.Bookmarks.Count,
            ["breakpointCount"] = s.DebuggerBreakpoints.Count,
            ["watchCount"] = s.DebuggerWatch1.Count,
            ["toolWindowIds"] = new JsonArray(s.ToolWindows.Select(w => (JsonNode?)JsonValue.Create(w.Id)).ToArray()),
            ["savedTabCount"] = s.SavedTabs.Count,
            ["savedTabPath"] = s.SavedTabs.Count > 0 ? s.SavedTabs[0].AssemblyPath : "",
            ["savedTabZoom"] = s.SavedTabs.Count > 0 ? s.SavedTabs[0].ZoomLevel : 0,
            ["savedTabCaretOffset"] = s.SavedTabs.Count > 0 ? (s.SavedTabs[0].CaretCharOffset ?? -1) : -1,
            ["imported"] = service.LastLegacyImport?.Imported == true,
            ["jsonExists"] = File.Exists(Path.Combine(profile, "settings.json")),
        };
    }

    private static bool _legacyFixtureCompiled;
    private static string? _legacyCompiledFixtureDll;

    private static string EnsureLegacyFixtureDll()
    {
        if (_legacyCompiledFixtureDll is not null && File.Exists(_legacyCompiledFixtureDll))
            return _legacyCompiledFixtureDll;
        var identity = FixtureSource;
        foreach (var path in new[] { typeof(dnSpy.Contracts.Extension.IExtension).Assembly.Location, typeof(System.Windows.Controls.StackPanel).Assembly.Location })
        {
            try { identity += "|" + path + "|" + File.GetLastWriteTimeUtc(path).Ticks; } catch { }
        }
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identity)))[..16];
        var cacheDir = Path.Combine(Path.GetTempPath(), "dnspy-tear-legacy-fixture-" + hash);
        Directory.CreateDirectory(cacheDir);
        var cacheDll = Path.Combine(cacheDir, "Legacy.Tear.x.dll");
        if (File.Exists(cacheDll))
        {
            _legacyCompiledFixtureDll = cacheDll;
            return cacheDll;
        }
        using var mutex = new Mutex(false, "dnspy-tear-legacy-fixture-" + hash);
        bool acquired = false;
        try
        {
            try { acquired = mutex.WaitOne(TimeSpan.FromSeconds(60)); }
            catch (AbandonedMutexException) { acquired = true; }
            if (!acquired)
                throw new TimeoutException("Timed out waiting for Tear legacy fixture compilation.");
            if (!File.Exists(cacheDll))
            {
                var tempDir = Path.Combine(cacheDir, "tmp-" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(tempDir);
                try
                {
                    CompileFixture(tempDir);
                    File.Move(Path.Combine(tempDir, "Legacy.Tear.x.dll"), cacheDll, overwrite: true);
                }
                finally
                {
                    try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, true); } catch { }
                }
            }
        }
        finally
        {
            if (acquired) mutex.ReleaseMutex();
        }
        _legacyCompiledFixtureDll = cacheDll;
        return cacheDll;
    }

    private static void PrepareLegacyExtensionFiles()
    {
        _legacyDir ??= Path.Combine(Path.GetTempPath(), "dnspy-tear-legacy-ext-" + Environment.ProcessId);
        var extDir = Path.Combine(_legacyDir, "Extensions", "Sub");
        if (!_legacyFixtureCompiled || !Directory.Exists(extDir) || Directory.GetFiles(extDir, "*.x.dll").Length == 0)
        {
            if (Directory.Exists(extDir))
            {
                try { Directory.Delete(extDir, true); } catch { }
            }
            Directory.CreateDirectory(extDir);
            File.Copy(EnsureLegacyFixtureDll(), Path.Combine(extDir, "Legacy.Tear.x.dll"), overwrite: true);
            _legacyFixtureCompiled = true;
        }
        _legacyProfile = Path.Combine(_legacyDir, "profile");
        try { if (Directory.Exists(_legacyProfile)) Directory.Delete(_legacyProfile, true); } catch { }
        Directory.CreateDirectory(_legacyProfile);
        _legacyLog = Path.Combine(_legacyDir, "events.log");
        try { if (File.Exists(_legacyLog)) File.Delete(_legacyLog); } catch { }
        Environment.SetEnvironmentVariable("TEAR_LEGACY_LOG", _legacyLog);
        _legacyOutput.Clear();
    }

    public static JsonObject ExtensionReset()
    {
        if (_legacyHost is not null) { try { _legacyHost.Shutdown(); } catch { } }
        _legacyHost = null;
        PrepareLegacyExtensionFiles();
        var profile = _legacyProfile ?? throw new InvalidOperationException("Legacy extension profile path was not initialized.");
        _legacyHost = new ExtensionHost((m, _) => _legacyOutput.Add(m), profile);
        _legacyHost.SetProfileDirectory(profile);
        _legacyHost.AddExtraDirectory(_legacyDir!);
        _legacyHost.Discover();
        return ExtensionSnapshot(includeSettings: false);
    }

    private static ExtensionHost EnsureLegacyHost()
    {
        if (_legacyHost is null)
            ExtensionReset();
        return _legacyHost ?? throw new InvalidOperationException("Legacy extension host was not initialized.");
    }

    private static MainWindowViewModel? _settingsPagesVm;
    private static SettingsDialog? _settingsPagesDialog;
    private static bool _settingsPagesDialogOpen;

    public static JsonObject LegacySettingsPagesOpen()
    {
        if (_settingsPagesDialogOpen && _settingsPagesDialog is not null && _legacyLog is not null)
        {
            try { File.WriteAllText(_legacyLog, ""); } catch { }
            return LegacySettingsPagesSnapshot();
        }
        if (_settingsPagesDialog is not null)
        {
            try { if (_settingsPagesDialogOpen) _settingsPagesDialog.Close(); } catch { }
            _settingsPagesDialogOpen = false;
            _settingsPagesDialog = null;
        }
        var reuseVm = _settingsPagesVm is not null && _legacyDir is not null && _legacyLog is not null && Directory.Exists(_legacyDir);
        if (!reuseVm)
        {
            if (_settingsPagesVm is not null)
            {
                try { _settingsPagesVm.ShutdownExtensions(); } catch { }
                _settingsPagesVm = null;
            }
            if (_legacyHost is not null)
            {
                try { _legacyHost.Shutdown(); } catch { }
                _legacyHost = null;
            }
            PrepareLegacyExtensionFiles();
        }
        else
        {
            try { File.WriteAllText(_legacyLog!, ""); } catch { }
            try { _settingsPagesVm!.Extensions.Discover(); } catch { }
        }
        if (!reuseVm)
        {
            var settings = new SettingsService(_legacyProfile!);
            settings.Load();
            _settingsPagesVm = new MainWindowViewModel(settings, new HeadlessDialogService(), new[] { _legacyDir! }, suppressStartupRestore: true);
        }
        _settingsPagesDialog = new SettingsDialog(_settingsPagesVm!);
        _settingsPagesDialog.Show();
        _settingsPagesDialogOpen = true;
        Dispatcher.UIThread.RunJobs();
        return LegacySettingsPagesSnapshot();
    }

    public static JsonObject LegacySettingsPagesSave()
    {
        if (_settingsPagesDialog is null || !_settingsPagesDialogOpen) LegacySettingsPagesOpen();
        _settingsPagesDialog!.SaveSettings();
        _settingsPagesDialogOpen = false;
        Dispatcher.UIThread.RunJobs();
        return LegacySettingsPagesSnapshot();
    }

    public static JsonObject LegacySettingsPagesCancel()
    {
        if (_settingsPagesDialog is null || !_settingsPagesDialogOpen) LegacySettingsPagesOpen();
        if (_settingsPagesDialogOpen)
        {
            _settingsPagesDialog!.Close();
            _settingsPagesDialogOpen = false;
        }
        Dispatcher.UIThread.RunJobs();
        return LegacySettingsPagesSnapshot();
    }

    public static JsonObject LegacySettingsPagesSnapshot()
    {
        var events = _legacyLog is not null && File.Exists(_legacyLog) ? File.ReadAllLines(_legacyLog) : Array.Empty<string>();
        var rootTitles = _settingsPagesDialog?.Categories.Select(c => c.Title).ToArray() ?? Array.Empty<string>();
        var compiler = _settingsPagesDialog?.Categories.FirstOrDefault(c => c.Title == "Compiler");
        var compilerTitles = compiler?.Children.Select(c => c.Title).ToArray() ?? Array.Empty<string>();
        return new JsonObject
        {
            ["ok"] = true,
            ["rootTitles"] = new JsonArray(rootTitles.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["compilerTitles"] = new JsonArray(compilerTitles.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
            ["events"] = new JsonArray(events.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray()),
            ["applyCount"] = events.Count(e => e == "TearApply2:Applied"),
            ["apply2ClosedCount"] = events.Count(e => e == "TearApply2:Closed"),
            ["topClosedCount"] = events.Count(e => e == "TearTop:Closed"),
            ["listenerCount"] = events.Count(e => e.StartsWith("TearListener:", StringComparison.Ordinal)),
            ["listenerValue"] = events.LastOrDefault(e => e.StartsWith("TearListener:", StringComparison.Ordinal)) ?? "",
        };
    }

    public static JsonObject LegacySettingsPagesShutdown()
    {
        if (_settingsPagesDialog is not null)
        {
            try { if (_settingsPagesDialogOpen) _settingsPagesDialog.Close(); } catch { }
            _settingsPagesDialogOpen = false;
            _settingsPagesDialog = null;
        }
        if (_settingsPagesVm is not null)
        {
            try { _settingsPagesVm.ShutdownExtensions(); } catch { }
            _settingsPagesVm = null;
        }
        if (_legacyHost is not null)
        {
            try { _legacyHost.Shutdown(); } catch { }
            _legacyHost = null;
        }
        return new JsonObject { ["ok"] = true };
    }

    public static JsonObject ExtensionCommand()
    {
        var host = EnsureLegacyHost();
        var cmd = host.Commands.FirstOrDefault(c => c.Title == "Tear Legacy Command") ?? throw new InvalidOperationException("command missing");
        cmd.Execute();
        return ExtensionSnapshot(includeSettings: false);
    }

    public static JsonObject ExtensionAppLoaded()
    {
        var host = EnsureLegacyHost();
        host.NotifyAppLoaded();
        return ExtensionSnapshot(includeSettings: false);
    }

    public static JsonObject ExtensionSaveSettings()
    {
        var host = EnsureLegacyHost();
        var page = host.SettingsPages.FirstOrDefault(p => p.Title == "Tear Legacy Settings") ?? throw new InvalidOperationException("settings page missing");
        page.Save();
        host.SaveLegacySettings();
        return ExtensionSnapshot(includeSettings: true);
    }

    public static JsonObject ExtensionShutdown()
    {
        var host = EnsureLegacyHost();
        host.Shutdown();
        return ExtensionSnapshot(includeSettings: false);
    }

    public static JsonObject ExtensionRediscover()
    {
        var host = EnsureLegacyHost();
        host.Discover();
        return ExtensionSnapshot(includeSettings: false);
    }

    private static JsonObject ExtensionSnapshot(bool includeSettings)
    {
        var host = _legacyHost!;
        var events = _legacyLog is not null && File.Exists(_legacyLog) ? File.ReadAllLines(_legacyLog) : Array.Empty<string>();
        var json = new JsonObject
        {
            ["ok"] = true,
            ["legacyExtensions"] = host.Extensions.Count(e => e.Id.StartsWith("legacy:", StringComparison.Ordinal)),
            ["features"] = host.Features.Count,
            ["commands"] = host.Commands.Count,
            ["menuItems"] = host.MenuItems.Count,
            ["toolWindows"] = host.ToolWindows.Count,
            ["settingsPages"] = host.SettingsPages.Count,
            ["decompilers"] = host.LegacyDecompilers.Count,
            ["output"] = _legacyOutput.Count,
            ["failed"] = host.FailedExtensions.Count,
            ["events"] = new JsonArray(events.Select(e => (JsonNode?)JsonValue.Create(e)).ToArray()),
        };
        if (includeSettings)
        {
            var path = Path.Combine(_legacyProfile!, "legacy-extensions", "settings.json");
            var text = File.Exists(path) ? File.ReadAllText(path) : "";
            json["settingsJsonExists"] = File.Exists(path);
            json["settingsHasApplied"] = text.Contains("Applied", StringComparison.Ordinal);
            json["settingsHasRan"] = false;
        }
        return json;
    }

    public static JsonObject CurrentSnapshot()
    {
        var profile = _migrationDir is { } md ? Path.Combine(md, "profile") : null;
        var settings = profile is not null && File.Exists(Path.Combine(profile, "settings.json"))
            ? new SettingsService(profile).Load()
            : null;
        return new JsonObject
        {
            ["ok"] = true,
            ["theme"] = settings?.Theme ?? "",
            ["legacyExtensions"] = _legacyHost?.Extensions.Count(e => e.Id.StartsWith("legacy:", StringComparison.Ordinal)) ?? 0,
            ["failed"] = _legacyHost?.FailedExtensions.Count ?? 0,
        };
    }

    private static void CompileFixture(string directory)
    {
        var output = Path.Combine(directory, "Legacy.Tear.x.dll");
        var references = new List<MetadataReference>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddReference(string path)
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path) || !seen.Add(path)) return;
            try { AssemblyName.GetAssemblyName(path); references.Add(MetadataReference.CreateFromFile(path)); } catch { }
        }
        var needed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "System.Private.CoreLib", "System.Runtime", "netstandard", "System.Collections",
            "System.Linq", "System.ComponentModel.Composition", "System.ComponentModel.Primitives",
            "System.ObjectModel", "System.Runtime.Extensions", "System.Threading", "System.Threading.Tasks",
        };
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
                if (needed.Contains(Path.GetFileNameWithoutExtension(path)))
                    AddReference(path);
        AddReference(typeof(dnSpy.Contracts.Extension.IExtension).Assembly.Location);
        AddReference(typeof(dnSpy.Contracts.Decompiler.IDecompiler).Assembly.Location);
        AddReference(typeof(System.ComponentModel.Composition.ExportAttribute).Assembly.Location);
        AddReference(typeof(dnlib.DotNet.TypeDef).Assembly.Location);
        AddReference(typeof(System.Windows.Controls.StackPanel).Assembly.Location);
        var tree = CSharpSyntaxTree.ParseText(FixtureSource);
        var compilation = CSharpCompilation.Create("Legacy.Tear.x", new[] { tree }, references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var result = compilation.Emit(output);
        if (!result.Success)
            throw new InvalidOperationException("Tear fixture compile failed: " + string.Join("; ", result.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
    }
}
