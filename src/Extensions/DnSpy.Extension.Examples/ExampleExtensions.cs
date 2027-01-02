using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Input;
using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.Extension.Examples;

/// <summary>
/// Example 1 — mirrors baseline Example1.Extension: main/View menu commands, a keyboard shortcut,
/// a settings page (persisted per-extension JSON) and an output message on load.
/// </summary>
public sealed class Example1Extension : IDnSpyExtension
{
    private IExtensionHost? _host;

    public string Id => "DnSpy.Examples.Example1";
    public string Name => "Example 1 (Menus & Settings)";
    public string Version => ProductInfo.Version;
    public string Category => "Examples";
    public string Description => "Demonstrates menu commands, shortcuts, a persisted settings page and host dialogs.";

    public void Initialize(IExtensionHost host)
    {
        _host = host;
        host.RegisterFeature(new ExtensionFeature(
            "example1-greeting",
            "Hello from Example 1",
            "Demonstrates IDnSpyExtension, commands, menu contributions, settings pages and host logging.",
            "Examples"));

        void AddShowCommand(string id, string title, string message, string? gesture = null)
        {
            host.RegisterCommand(new ExtensionCommand(
                id,
                title,
                () => _ = host.ShowMessageAsync(message, "Example 1"),
                KeyGesture: gesture,
                ExtensionId: Id));
        }

        AddShowCommand("DnSpy.Examples.Example1.Command1", "Command #1", "Command #1", "Ctrl+Alt+1");
        AddShowCommand("DnSpy.Examples.Example1.Command2", "Command #2", "Command #2");
        AddShowCommand("DnSpy.Examples.Example1.Command3", "Command #3", "Command #3");
        AddShowCommand("DnSpy.Examples.Example1.Command4", "Command #4", "Command #4");
        AddShowCommand("DnSpy.Examples.Example1.Command5", "Command #5", "Command #5");
        AddShowCommand("DnSpy.Examples.Example1.ViewCommand1", "Command #1", "View Command #1", "Ctrl+Alt+2");
        AddShowCommand("DnSpy.Examples.Example1.ContextCommand", "Example 1 Context Command", "Context Command from Example 1");

        host.RegisterMenuItem(new ExtensionMenuItem(Id, "Extension/Command #1", "DnSpy.Examples.Example1.Command1", "Ctrl+Alt+1", Order: 0));
        host.RegisterMenuItem(new ExtensionMenuItem(Id, "Extension/Command #2", "DnSpy.Examples.Example1.Command2", Order: 10));
        host.RegisterMenuItem(new ExtensionMenuItem(Id, "Extension/Command #3", "DnSpy.Examples.Example1.Command3", Order: 20));
        host.RegisterMenuItem(new ExtensionMenuItem(Id, "Extension/Command #4", "DnSpy.Examples.Example1.Command4", Order: 30));
        host.RegisterMenuItem(new ExtensionMenuItem(Id, "Extension/Command #5", "DnSpy.Examples.Example1.Command5", Order: 40));
        host.RegisterMenuItem(new ExtensionMenuItem(Id, "View/Command #1", "DnSpy.Examples.Example1.ViewCommand1", "Ctrl+Alt+2", Order: 1000));

        host.RegisterToolBarItem(new ExtensionToolBarItem(Id, "DnSpy.Examples.Example1.Toolbar", "Click Me", "DnSpy.Examples.Example1.Command1", "Assembly", "Example 1 toolbar command"));
        host.RegisterContextMenuItem(new ExtensionContextMenuEntry(
            Id,
            ExtensionContextMenuTarget.ExplorerTree,
            "Example 1/Context Command",
            "DnSpy.Examples.Example1.ContextCommand",
            ctx => ctx.Node is not null && ctx.Token != 0));
        host.RegisterContextMenuItem(new ExtensionContextMenuEntry(
            Id,
            ExtensionContextMenuTarget.CodeDocument,
            "Example 1/Context Command",
            "DnSpy.Examples.Example1.ContextCommand",
            ctx => ctx.Token != 0));
        host.RegisterSettingsPage(new ExampleSettingsPageProvider(host));
        host.Log("Hello from Example 1! Commands, shortcuts and settings page registered.", ExtensionLogLevel.Info);
        host.WriteOutput("Example 1 loaded: commands, shortcuts and settings page registered.", ExtensionLogLevel.Info, "Extensions");
    }

    public void OnAppLoaded()
    {
        _host?.WriteOutput("Example 1: application loaded.", ExtensionLogLevel.Info, "Extensions");
    }
}

/// <summary>Example 1 settings page model (baseline MySettings: BoolOption1/2, StringOption3).</summary>
public sealed class ExampleSettings : INotifyPropertyChanged
{
    private bool _boolOption1 = true;
    private bool _boolOption2;
    private string _stringOption3 = "";

    public bool BoolOption1
    {
        get => _boolOption1;
        set { if (_boolOption1 != value) { _boolOption1 = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BoolOption1))); } }
    }

    public bool BoolOption2
    {
        get => _boolOption2;
        set { if (_boolOption2 != value) { _boolOption2 = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(BoolOption2))); } }
    }

    public string StringOption3
    {
        get => _stringOption3;
        set { value ??= ""; if (_stringOption3 != value) { _stringOption3 = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(StringOption3))); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public ExampleSettings Clone() => new() { BoolOption1 = BoolOption1, BoolOption2 = BoolOption2, StringOption3 = StringOption3 };

    public void CopyTo(ExampleSettings other)
    {
        other.BoolOption1 = BoolOption1;
        other.BoolOption2 = BoolOption2;
        other.StringOption3 = StringOption3;
    }
}

public sealed class ExampleSettingsPageProvider : IAppSettingsPageProvider
{
    private readonly IExtensionHost _host;
    private readonly string _extensionId;
    private ExampleSettings _working = new();
    private ExampleSettings _global = new();

    public ExampleSettingsPageProvider(IExtensionHost host, string extensionId = "DnSpy.Examples.Example1")
    {
        _host = host;
        _extensionId = extensionId;
        Load();
    }

    public string Id => _extensionId + ".settings";
    public string Title => "Example Settings";
    public string Category => "Extensions";
    public ExampleSettings Settings => _working;

    public object? CreateView() => _working;

    public void Load()
    {
        var settings = _host.GetSettings(_extensionId);
        _global = new ExampleSettings
        {
            BoolOption1 = ParseBool(settings.Get("BoolOption1"), true),
            BoolOption2 = ParseBool(settings.Get("BoolOption2"), false),
            StringOption3 = settings.Get("StringOption3") ?? "",
        };
        _working = _global.Clone();
    }

    public void Save()
    {
        _working.CopyTo(_global);
        var settings = _host.GetSettings(_extensionId);
        settings.Set("BoolOption1", _global.BoolOption1 ? "true" : "false");
        settings.Set("BoolOption2", _global.BoolOption2 ? "true" : "false");
        settings.Set("StringOption3", _global.StringOption3);
        settings.Save();
    }

    private static bool ParseBool(string? value, bool fallback) =>
        bool.TryParse(value, out var parsed) ? parsed : fallback;
}

/// <summary>
/// Example 2 — mirrors baseline Example2.Extension: a bottom dock panel, an output pane (the
/// "Example 2" output source), a tree colorizer hint and log messages.
/// </summary>
public sealed class Example2Extension : IDnSpyExtension
{
    private IExtensionHost? _host;

    public string Id => "DnSpy.Examples.Example2";
    public string Name => "Example 2 (Dock & Output)";
    public string Version => ProductInfo.Version;
    public string Category => "Examples";
    public string Description => "Demonstrates a docked tool panel, output logging and an explorer colorizer hint.";

    public void Initialize(IExtensionHost host)
    {
        _host = host;
        host.RegisterFeature(new ExtensionFeature(
            "example2-capabilities",
            "Dock panel & output",
            "Contributes a bottom dock panel, writes to its own output source and exposes a tree node colorizer.",
            "Examples"));

        host.RegisterCommand(new ExtensionCommand(
            "DnSpy.Examples.Example2.WriteHello",
            "Write Hello to the Log",
            () => host.WriteOutput("HELLO!", ExtensionLogLevel.Info, "Example 2 Logger"),
            ExtensionId: Id));
        host.RegisterMenuItem(new ExtensionMenuItem(Id, "View/Example 2 Panel", "DnSpy.Examples.Example2.ShowPanel", Order: 1010));

        var panel = new Example2PanelModel(host);
        host.RegisterPanel(new ExtensionPanelContribution(
            Id,
            "DnSpy.Examples.Example2.Panel",
            "Example 2",
            "Bottom",
            () => panel));

        host.RegisterToolWindow(new ExtensionToolWindow(
            Id,
            "DnSpy.Examples.Example2.ToolWindow",
            "Example 2 Tool Window",
            () => panel));
        host.RegisterTreeColorizer(new ExtensionTreeColorizer(
            Id,
            ColorForNode: _ => null,
            Underline: node => node.Kind is AssemblyNodeKind.Assembly or AssemblyNodeKind.Method));

        host.WriteOutput("Logger initialized (Example 2)", ExtensionLogLevel.Info, "Example 2 Logger");
        host.WriteOutput("Example 2 loaded: dock panel and output logger registered.", ExtensionLogLevel.Success, "Extensions");
    }

    public void OnShutdown()
    {
        _host?.WriteOutput("Example 2 shutdown.", ExtensionLogLevel.Info, "Example 2 Logger");
    }
}

public sealed class Example2PanelModel : INotifyPropertyChanged
{
    private readonly IExtensionHost _host;
    private string _message = "Example 2 dock panel";

    public Example2PanelModel(IExtensionHost host)
    {
        _host = host;
        WriteHelloCommand = new SimpleCommand(() =>
        {
            _host.WriteOutput("HELLO!", ExtensionLogLevel.Info, "Example 2 Logger");
            Message = "Wrote HELLO! to the Example 2 Logger output source.";
        });
    }

    public string Title => "Example 2";
    public string Message
    {
        get => _message;
        set { _message = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Message))); }
    }

    public ICommand WriteHelloCommand { get; }
    public ObservableCollection<string> OutputLines { get; } = new();
    public event PropertyChangedEventHandler? PropertyChanged;

    private sealed class SimpleCommand : ICommand
    {
        private readonly Action _execute;
        public SimpleCommand(Action execute) => _execute = execute;
        public event EventHandler? CanExecuteChanged { add { } remove { } }
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => _execute();
    }
}
