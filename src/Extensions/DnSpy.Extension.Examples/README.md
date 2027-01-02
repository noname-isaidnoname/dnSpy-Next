# Example extensions

This project contains two tiny extensions that document the native dnSpy Next extension SDK:

1. **Example 1 (Hello)** registers a feature and writes a greeting to the Output tool window.
2. **Example 2 (Capabilities)** explains the capability interfaces that the shell discovers through
   `ExtensionRegistry`.

## Writing an extension

Create a class library that references `DnSpy.Extensions.Abstractions` (and `DnSpy.Core` when it
needs workspace types). Add a public parameterless class implementing `IDnSpyExtension`:

```csharp
public sealed class MyExtension : IAnalyzerExtension
{
    public string Id => "My.Analyzer";
    public string Name => "My Analyzer";
    public string Version => ProductInfo.Version;
    public string Category => "Analysis";
    public string Description => "Example capability extension.";

    public void Initialize(IExtensionHost host)
    {
        host.RegisterFeature(new ExtensionFeature("my-feature", "My feature", "What it does", "Analysis"));
    }

    public AnalysisResult Analyze(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken ct = default) => ...
}
```

The registry discovers extension types from the application's extension assemblies and from any
`extensions/*.dll` folder next to the executable. Initialization failures are logged, never fatal.
Loaded extension features appear in **Help → About**, **Settings → Extensions** and the **Output**
tool window.
