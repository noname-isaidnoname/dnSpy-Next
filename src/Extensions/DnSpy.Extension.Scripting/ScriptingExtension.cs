using DnSpy.Core;
using DnSpy.Extensions;

namespace DnSpy.Extension.Scripting;

/// <summary>
/// Native replacement for dnSpy.Scripting.Roslyn (C# Interactive). Exposes stateful Roslyn C#
/// sessions with globals, streaming output, cancellation, response-file config and IsCompleteSubmission.
/// </summary>
public sealed class ScriptingExtension : IScriptingExtension
{
    private readonly string _language;
    private readonly string _id;
    private readonly string _name;
    private readonly string _description;
    private IExtensionHost? _host;
    private IScriptingSession? _defaultSession;
    private readonly object _sessionLock = new();

    public ScriptingExtension() : this(ScriptingSession.CSharpLanguage)
    {
    }

    public ScriptingExtension(string language)
    {
        _language = ScriptingSession.NormalizeLanguage(language);
        if (_language == ScriptingSession.VisualBasicLanguage)
        {
            _id = "DnSpy.Scripting.VisualBasic";
            _name = "Visual Basic Scripting";
            _description = "Stateful Visual Basic Interactive REPL and script execution powered by Roslyn.";
        }
        else
        {
            _id = "DnSpy.Scripting.Roslyn";
            _name = "C# Scripting";
            _description = "Stateful C# Interactive REPL and script execution powered by Roslyn.";
        }
    }

    public string Id => _id;
    public string Name => _name;
    public string Version => ProductInfo.Version;
    public string Category => "Scripting";
    public string Description => _description;
    public string Language => _language;

    /// <summary>Namespaces imported into every script submission.</summary>
    public IReadOnlyList<string> DefaultImports =>
        _language == ScriptingSession.VisualBasicLanguage
            ? ScriptingSession.DefaultVisualBasicImports
            : ScriptingSession.DefaultCSharpImports;

    public void Initialize(IExtensionHost host)
    {
        _host = host;
        var prefix = _language == ScriptingSession.VisualBasicLanguage ? "vb" : "scripting";
        host.RegisterFeature(new ExtensionFeature(
            $"{prefix}-repl",
            _language == ScriptingSession.VisualBasicLanguage ? "Visual Basic Interactive REPL" : "C# Interactive REPL",
            "Execute stateful snippets; variables, methods and imports persist between runs with streaming output and cancel.",
            "Scripting"));
        host.RegisterFeature(new ExtensionFeature(
            $"{prefix}-assemblies",
            "Reference loaded assemblies",
            "Reference assemblies by file path and resolve #r/#load using profile/scripts and workspace search paths.",
            "Scripting"));
        host.RegisterFeature(new ExtensionFeature(
            $"{prefix}-reset",
            "Reset script state",
            "Clear variables, methods and submitted code and start a fresh interactive session (config reload optional).",
            "Scripting"));
        host.Log(_language == ScriptingSession.VisualBasicLanguage
            ? "Visual Basic scripting extension ready: Roslyn Visual Basic Interactive engine loaded."
            : "C# scripting extension ready: Roslyn C# Interactive engine loaded.", ExtensionLogLevel.Info);
    }

    public IScriptingSession CreateSession() => new ScriptingSession(_language, _host);

    private IScriptingSession DefaultSession
    {
        get
        {
            lock (_sessionLock)
                return _defaultSession ??= CreateSession();
        }
    }

    public Task<ScriptExecutionResult> ExecuteAsync(string code, IReadOnlyList<string> referencePaths, CancellationToken cancellationToken = default) =>
        DefaultSession.ExecuteAsync(code, new ScriptExecutionOptions { ReferencePaths = referencePaths }, cancellationToken);

    public void Reset()
    {
        IScriptingSession? session;
        lock (_sessionLock)
        {
            session = _defaultSession;
            _defaultSession = null;
        }
        if (session is not null)
        {
            try { session.CancelAsync().GetAwaiter().GetResult(); } catch { }
            try { session.ResetAsync(loadConfig: true).GetAwaiter().GetResult(); } catch { }
            session.Dispose();
        }
    }

    public Task CancelAsync() => DefaultSession.CancelAsync();

    public async Task ResetAsync(bool loadConfig = true)
    {
        IScriptingSession? session;
        lock (_sessionLock)
        {
            session = _defaultSession;
            _defaultSession = null;
        }
        if (session is not null)
        {
            await session.ResetAsync(loadConfig).ConfigureAwait(false);
            session.Dispose();
        }
        if (loadConfig)
        {
            // Next execution lazily initializes and loads config; no blocking reset.
        }
    }

    public bool IsCompleteSubmission(string code) => DefaultSession.IsCompleteSubmission(code);

    public Task<ScriptExecutionResult> LoadConfigAsync(string? configPath = null, CancellationToken cancellationToken = default) =>
        DefaultSession.ExecuteAsync("", new ScriptExecutionOptions
        {
            LoadConfig = true,
            SearchDirectories = string.IsNullOrWhiteSpace(configPath)
                ? Array.Empty<string>()
                : new[] { Path.GetDirectoryName(Path.GetFullPath(configPath)) ?? "" },
        }, cancellationToken);
}

/// <summary>Visual Basic Interactive scripting extension (baseline dnSpy.Scripting.Roslyn VB).</summary>
public sealed class VisualBasicScriptingExtension : IScriptingExtension
{
    private readonly ScriptingExtension _inner = new(ScriptingSession.VisualBasicLanguage);

    public string Id => _inner.Id;
    public string Name => _inner.Name;
    public string Version => _inner.Version;
    public string Category => _inner.Category;
    public string Description => _inner.Description;
    public string Language => _inner.Language;

    public void Initialize(IExtensionHost host) => _inner.Initialize(host);
    public Task<ScriptExecutionResult> ExecuteAsync(string code, IReadOnlyList<string> referencePaths, CancellationToken cancellationToken = default) =>
        _inner.ExecuteAsync(code, referencePaths, cancellationToken);
    public void Reset() => _inner.Reset();
    public IScriptingSession CreateSession() => _inner.CreateSession();
    public Task CancelAsync() => _inner.CancelAsync();
    public Task ResetAsync(bool loadConfig = true) => _inner.ResetAsync(loadConfig);
    public bool IsCompleteSubmission(string code) => _inner.IsCompleteSubmission(code);
    public Task<ScriptExecutionResult> LoadConfigAsync(string? configPath = null, CancellationToken cancellationToken = default) =>
        _inner.LoadConfigAsync(configPath, cancellationToken);
}
