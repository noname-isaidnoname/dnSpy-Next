using DnSpy.Extensions;

namespace DnSpy.Extension.Scripting;

/// <summary>
/// Native replacement for dnSpy.Scripting.Roslyn. Exposes the stateful Roslyn C# Interactive
/// engine through the extension capability contract.
/// </summary>
public sealed class ScriptingExtension : IScriptingExtension
{
    private readonly CSharpScriptEngine _engine = new();

    public string Id => "DnSpy.Scripting.Roslyn";
    public string Name => "C# Scripting";
    public string Version => "1.0.0";
    public string Category => "Scripting";
    public string Description => "Stateful C# Interactive REPL and script execution powered by Roslyn.";

    /// <summary>Namespaces imported into every script submission.</summary>
    public IReadOnlyList<string> DefaultImports => _engine.DefaultImports;

    public void Initialize(IExtensionHost host)
    {
        _engine.Initialize(host);
    }

    public Task<ScriptExecutionResult> ExecuteAsync(
        string code,
        IReadOnlyList<string> referencePaths,
        CancellationToken cancellationToken = default) =>
        _engine.ExecuteAsync(code, referencePaths, cancellationToken);

    public void Reset() => _engine.Reset();
}
