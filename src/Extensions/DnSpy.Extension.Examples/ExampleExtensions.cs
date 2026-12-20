using DnSpy.Extensions;

namespace DnSpy.Extension.Examples;

/// <summary>Minimal example extension demonstrating feature registration and host logging.</summary>
public sealed class Example1Extension : IDnSpyExtension
{
    public string Id => "DnSpy.Examples.Example1";
    public string Name => "Example 1 (Hello)";
    public string Version => "1.0.0";
    public string Category => "Examples";
    public string Description => "Smallest possible extension: registers a greeting feature and writes to the application log.";

    public void Initialize(IExtensionHost host)
    {
        host.RegisterFeature(new ExtensionFeature(
            "example1-greeting",
            "Hello from Example 1",
            "Demonstrates IDnSpyExtension, ExtensionFeature registration and host logging.",
            "Examples"));
        host.Log("Hello from Example 1! Extensions can register features and log messages through IExtensionHost.", ExtensionLogLevel.Info);
    }
}

/// <summary>Second example extension demonstrating how capability interfaces are discovered.</summary>
public sealed class Example2Extension : IDnSpyExtension
{
    public string Id => "DnSpy.Examples.Example2";
    public string Name => "Example 2 (Capabilities)";
    public string Version => "1.0.0";
    public string Category => "Examples";
    public string Description => "Shows how a feature extension implements a capability interface (IAnalyzerExtension, IScriptingExtension, ...).";

    public void Initialize(IExtensionHost host)
    {
        host.RegisterFeature(new ExtensionFeature(
            "example2-capabilities",
            "Capability contracts",
            "Explains that extensions expose services through interfaces in DnSpy.Extensions.Abstractions.",
            "Examples"));
        host.Log("Example 2 loaded: implement IAnalyzerExtension, IScriptingExtension, IAsmEditorExtension, IBamlDecompilerExtension or IDebuggerExtension to contribute services.", ExtensionLogLevel.Info);
    }
}
