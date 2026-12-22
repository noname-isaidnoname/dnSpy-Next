using DnSpy.Extensions;

namespace DnSpy.Extension.Scripting;

/// <summary>
/// Backwards-compatible C# scripting engine facade over <see cref="ScriptingSession"/>.
/// </summary>
public sealed class CSharpScriptEngine : IDisposable
{
    private readonly ScriptingSession _session;

    public CSharpScriptEngine() : this(null)
    {
    }

    public CSharpScriptEngine(IExtensionHost? host)
    {
        _session = new ScriptingSession(ScriptingSession.CSharpLanguage, host);
    }

    public IReadOnlyList<string> DefaultImports => ScriptingSession.DefaultCSharpImports;
    public ScriptingSession Session => _session;

    public void Initialize(IExtensionHost host)
    {
        // Kept for source compatibility; the owning ScriptingExtension registers features.
    }

    public Task<ScriptExecutionResult> ExecuteAsync(string code, IReadOnlyList<string> referencePaths, CancellationToken cancellationToken = default) =>
        _session.ExecuteAsync(code, new ScriptExecutionOptions { ReferencePaths = referencePaths }, cancellationToken);

    public void Reset() =>
        _session.ResetAsync(loadConfig: true).GetAwaiter().GetResult();

    public void Dispose() => _session.Dispose();
}
