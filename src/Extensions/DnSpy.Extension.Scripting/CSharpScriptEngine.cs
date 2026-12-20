using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Scripting;
using Microsoft.CodeAnalysis.Scripting;

namespace DnSpy.Extension.Scripting;

/// <summary>
/// Stateful C# Interactive engine backed by Roslyn scripting. Each successful submission
/// extends the previous <see cref="ScriptState{T}"/> so variables and methods persist
/// between snippets, like the C# Interactive window.
/// </summary>
public sealed class CSharpScriptEngine : IScriptingExtension
{
    private static readonly IReadOnlyList<string> s_defaultImports =
    [
        "System",
        "System.Linq",
        "System.Collections.Generic",
        "System.Threading",
        "System.Threading.Tasks",
        "System.IO",
        "System.Text",
        "System.Text.RegularExpressions",
        "System.Reflection",
    ];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, CachedReference> _referenceCache = new(StringComparer.OrdinalIgnoreCase);

    private ScriptState<object>? _state;
    private HashSet<string> _stateReferencePaths = new(StringComparer.OrdinalIgnoreCase);

    public string Id => "DnSpy.Scripting.Roslyn";
    public string Name => "C# Scripting";
    public string Version => "1.0.0";
    public string Category => "Scripting";
    public string Description => "Stateful C# Interactive scripting powered by the Roslyn scripting engine.";

    /// <summary>Namespaces imported into every script submission.</summary>
    public IReadOnlyList<string> DefaultImports => s_defaultImports;

    public void Initialize(IExtensionHost host)
    {
        host.RegisterFeature(new ExtensionFeature(
            "scripting-repl",
            "C# Interactive REPL",
            "Execute stateful C# snippets; variables, methods and imports persist between runs.",
            "Scripting"));
        host.RegisterFeature(new ExtensionFeature(
            "scripting-assemblies",
            "Reference loaded assemblies",
            "Reference assemblies by file path so scripts can use dnSpy, the target and sample libraries.",
            "Scripting"));
        host.RegisterFeature(new ExtensionFeature(
            "scripting-reset",
            "Reset script state",
            "Clear variables, methods and submitted code and start a fresh C# Interactive session.",
            "Scripting"));
        host.Log("C# scripting extension ready: Roslyn C# Interactive engine loaded.", ExtensionLogLevel.Info);
    }

    public async Task<ScriptExecutionResult> ExecuteAsync(
        string code,
        IReadOnlyList<string> referencePaths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(code);
        referencePaths ??= Array.Empty<string>();

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        var stopwatch = Stopwatch.StartNew();
        var stdout = new StringWriter { NewLine = "\n" };
        var stderr = new StringWriter { NewLine = "\n" };
        var warnings = new List<string>();
        string? error = null;
        var returnValues = new List<string>();
        string? returnLine = null;
        var originalOut = Console.Out;
        var originalError = Console.Error;

        try
        {
            var options = BuildOptions(referencePaths, warnings);

            object? returnValue = null;
            Console.SetOut(stdout);
            Console.SetError(stderr);
            try
            {
                ScriptState<object> nextState;
                if (_state is null)
                {
                    nextState = await CSharpScript.RunAsync<object>(
                        code,
                        options,
                        globals: null,
                        cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    nextState = await _state.ContinueWithAsync<object>(
                        code,
                        options,
                        cancellationToken).ConfigureAwait(false);
                }

                _state = nextState;
                returnValue = nextState.ReturnValue;
                _stateReferencePaths = new HashSet<string>(
                    _stateReferencePaths.Concat(referencePaths.Where(p => !string.IsNullOrWhiteSpace(p))),
                    StringComparer.OrdinalIgnoreCase);
            }
            finally
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
            }

            if (returnValue is not null)
            {
                var formatted = FormatValue(returnValue);
                returnValues.Add(formatted);
                returnLine = $"return: {formatted}";
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (CompilationErrorException ex)
        {
            error = FormatDiagnostics(ex.Diagnostics);
        }
        catch (Exception ex)
        {
            error = FormatRuntimeException(ex);
        }
        finally
        {
            Console.SetOut(originalOut);
            Console.SetError(originalError);
            stopwatch.Stop();
            _gate.Release();
        }

        var output = ComposeOutput(stdout.ToString(), stderr.ToString(), warnings, returnLine);
        return new ScriptExecutionResult(
            Success: error is null,
            Output: output,
            Error: error,
            Elapsed: stopwatch.Elapsed,
            ReturnValues: returnValues);
    }

    public void Reset()
    {
        _gate.Wait();
        try
        {
            _state = null;
            _stateReferencePaths.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    private ScriptOptions BuildOptions(IReadOnlyList<string> referencePaths, List<string> warnings)
    {
        // Baseline runtime references so common BCL types resolve even outside normal hosting.
        var explicitPaths = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void TryAdd(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
                return;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch
            {
                warnings.Add($"warning: invalid reference path: {path}");
                return;
            }

            if (seen.Add(fullPath))
                explicitPaths.Add(fullPath);
        }

        TryAdd(typeof(object).Assembly.Location);
        TryAdd(typeof(Enumerable).Assembly.Location);
        TryAdd(typeof(Task).Assembly.Location);
        TryAdd(typeof(Regex).Assembly.Location);
        TryAdd(typeof(File).Assembly.Location);
        TryAdd(typeof(StringBuilder).Assembly.Location);

        try
        {
            foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                if (assembly.IsDynamic)
                    continue;
                string location;
                try
                {
                    location = assembly.Location;
                }
                catch
                {
                    continue;
                }
                if (!string.IsNullOrEmpty(location) && File.Exists(location))
                    TryAdd(location);
            }
        }
        catch
        {
            // Enumeration of loaded assemblies is best effort.
        }

        // Keep every reference the current script state was built with so ContinueWithAsync
        // always receives a superset of the previous submission's references.
        foreach (var path in _stateReferencePaths)
        {
            if (seen.Add(path) && File.Exists(path))
                explicitPaths.Add(path);
        }

        foreach (var requested in referencePaths)
        {
            if (string.IsNullOrWhiteSpace(requested))
                continue;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(requested.Trim());
            }
            catch
            {
                warnings.Add($"warning: invalid reference path: {requested}");
                continue;
            }

            if (!File.Exists(fullPath))
            {
                warnings.Add($"warning: reference not found: {requested}");
                continue;
            }

            if (seen.Add(fullPath))
                explicitPaths.Add(fullPath);
        }

        var metadataReferences = new List<MetadataReference>();
        foreach (var path in explicitPaths)
        {
            if (TryGetReference(path, warnings, out var reference))
                metadataReferences.Add(reference);
        }

        return ScriptOptions.Default
            .AddReferences(metadataReferences)
            .AddImports(s_defaultImports)
            .WithFilePath("Submission.cs");
    }

    private bool TryGetReference(string fullPath, List<string> warnings, out MetadataReference reference)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
            {
                warnings.Add($"warning: reference not found: {fullPath}");
                reference = null!;
                return false;
            }

            if (_referenceCache.TryGetValue(fullPath, out var cached) &&
                cached.LastWriteTimeUtc == info.LastWriteTimeUtc &&
                cached.Length == info.Length)
            {
                reference = cached.Reference;
                return true;
            }

            var created = MetadataReference.CreateFromFile(fullPath);
            _referenceCache[fullPath] = new CachedReference(info.LastWriteTimeUtc, info.Length, created);
            reference = created;
            return true;
        }
        catch (Exception ex)
        {
            warnings.Add($"warning: could not load reference '{fullPath}': {ex.Message}");
            reference = null!;
            return false;
        }
    }

    private static string FormatDiagnostics(IEnumerable<Diagnostic> diagnostics)
    {
        var lines = new List<string>();
        foreach (var diagnostic in diagnostics)
        {
            lines.Add(FormatDiagnostic(diagnostic));
        }
        return lines.Count == 0 ? "error: compilation failed." : string.Join("\n", lines);
    }

    private static string FormatDiagnostic(Diagnostic diagnostic)
    {
        var severity = diagnostic.Severity.ToString().ToLowerInvariant();
        var message = diagnostic.GetMessage(CultureInfo.InvariantCulture);
        var lineSpan = diagnostic.Location.GetMappedLineSpan();
        if (lineSpan.IsValid)
        {
            var line = lineSpan.StartLinePosition.Line + 1;
            var column = lineSpan.StartLinePosition.Character + 1;
            return $"{severity} {diagnostic.Id}: {message} (line {line}, col {column})";
        }
        return $"{severity} {diagnostic.Id}: {message}";
    }

    private static string FormatRuntimeException(Exception exception)
    {
        Exception actual = exception;
        while (actual is TargetInvocationException { InnerException: not null } tie)
            actual = tie.InnerException!;

        if (actual is AggregateException { InnerExceptions.Count: 1 } aggregate)
            actual = aggregate.InnerExceptions[0]!;

        var builder = new StringBuilder();
        builder.Append("error: ");
        builder.Append(actual.GetType().FullName ?? actual.GetType().Name);
        builder.Append(": ");
        builder.Append(actual.Message);
        var stack = actual.StackTrace;
        if (!string.IsNullOrWhiteSpace(stack))
        {
            builder.Append('\n');
            builder.Append(stack.Trim());
        }
        return builder.ToString();
    }

    private static string ComposeOutput(
        string stdout,
        string stderr,
        List<string> warnings,
        string? returnLine)
    {
        var result = stdout;
        if (!string.IsNullOrEmpty(stderr))
            result = AppendBlock(result, stderr);

        foreach (var warning in warnings)
            result = AppendLine(result, warning);

        if (returnLine is not null)
            result = AppendLine(result, returnLine);

        return result;
    }

    private static string AppendBlock(string current, string block)
    {
        if (string.IsNullOrEmpty(current))
            return block;
        return current.EndsWith('\n')
            ? current + block
            : current + "\n" + block;
    }

    private static string AppendLine(string current, string line)
    {
        if (string.IsNullOrEmpty(current))
            return line;
        return current.EndsWith('\n')
            ? current + line
            : current + "\n" + line;
    }

    /// <summary>Formats a script return value deterministically for the REPL output.</summary>
    private static string FormatValue(object? value) => FormatValue(value, 0);

    private static string FormatValue(object? value, int depth)
    {
        switch (value)
        {
            case null:
                return "null";
            case string s:
                return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            case char c:
                return $"'{c}'";
            case bool b:
                return b ? "true" : "false";
            case Type t:
                return t.ToString();
            case Enum e:
                return e.ToString();
        }

        if (value is IEnumerable enumerable && depth < 2)
        {
            const int maxItems = 100;
            var parts = new List<string>();
            var count = 0;
            try
            {
                foreach (var item in enumerable)
                {
                    if (count >= maxItems)
                    {
                        parts.Add("...");
                        break;
                    }
                    parts.Add(FormatValue(item, depth + 1));
                    count++;
                }
                return "[" + string.Join(", ", parts) + "]";
            }
            catch
            {
                // Fall through to ToString for enumerables that fail to enumerate.
            }
        }

        if (value is IFormattable formattable)
            return formattable.ToString(null, CultureInfo.InvariantCulture) ?? string.Empty;

        return value.ToString() ?? string.Empty;
    }

    private sealed record CachedReference(DateTime LastWriteTimeUtc, long Length, MetadataReference Reference);
}
