using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ICSharpCode.CodeConverter;
using dnlib.DotNet;
using Microsoft.CodeAnalysis;

namespace DnSpy.Core;

/// <summary>Result of converting decompiled C# text to Visual Basic.</summary>
public sealed record VisualBasicConversionResult(string? Text, string? Error)
{
    public bool Success => Error is null && Text is not null;
}

/// <summary>
/// Converts C# text produced by ICSharpCode.Decompiler into Visual Basic using
/// ICSharpCode.CodeConverter with Roslyn metadata references gathered from the trusted platform
/// assemblies, the target assembly (including in-memory edits) and its loaded dependencies.
/// </summary>
public static class VisualBasicDecompiler
{
    private static readonly ConcurrentDictionary<string, PortableExecutableReference> FileReferenceCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Lazy<IReadOnlyList<(string Path, PortableExecutableReference Reference)>> TrustedPlatformReferences =
        new(CreateTrustedPlatformReferences, LazyThreadSafetyMode.ExecutionAndPublication);
    private static readonly Regex TokenCommentRegex = new(@"Token:\s*0x([0-9A-Fa-f]{8})", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>Synchronously converts C# text to Visual Basic.</summary>
    public static VisualBasicConversionResult Convert(
        LoadedAssembly assembly,
        string csharpText,
        IEnumerable<string>? additionalReferencePaths = null,
        CancellationToken cancellationToken = default,
        bool wrapTopLevelMember = false,
        ModuleDef? module = null)
    {
        try
        {
#pragma warning disable VSTHRD002
            return Task.Run(() => ConvertAsync(assembly, csharpText, additionalReferencePaths, cancellationToken, wrapTopLevelMember, module), cancellationToken)
                .GetAwaiter()
                .GetResult();
#pragma warning restore VSTHRD002
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new VisualBasicConversionResult(null, ex.Message);
        }
    }

    /// <summary>Converts C# text to Visual Basic.</summary>
    public static async Task<VisualBasicConversionResult> ConvertAsync(
        LoadedAssembly assembly,
        string csharpText,
        IEnumerable<string>? additionalReferencePaths = null,
        CancellationToken cancellationToken = default,
        bool wrapTopLevelMember = false,
        ModuleDef? module = null)
    {
        if (string.IsNullOrWhiteSpace(csharpText))
            return new VisualBasicConversionResult("", null);
        var (convertibleCSharp, assemblyAttributes) = ExtractAssemblyLevelAttributes(csharpText);
        if (wrapTopLevelMember)
            convertibleCSharp = WrapTopLevelMember(convertibleCSharp);
        var references = BuildMetadataReferences(assembly, additionalReferencePaths, cancellationToken, module);
        try
        {
            var options = new CodeWithOptions(convertibleCSharp)
                .SetFromLanguage("C#")
                .SetToLanguage("Visual Basic")
                .WithTypeReferences(references);
            var result = await CodeConverter.ConvertAsync(options, cancellationToken).ConfigureAwait(false);
            if (!result.Success)
            {
                var errors = result.Exceptions is { Count: > 0 }
                    ? string.Join("; ", result.Exceptions.Where(e => !string.IsNullOrWhiteSpace(e)))
                    : "CodeConverter returned no converted code.";
                if (string.IsNullOrWhiteSpace(errors))
                    errors = "CodeConverter failed to convert the C# source.";
                return new VisualBasicConversionResult(null, errors);
            }
            var converted = NormalizeConvertedText(result.ConvertedCode ?? "");
            if (string.IsNullOrWhiteSpace(converted))
                return new VisualBasicConversionResult(null, "CodeConverter produced empty output.");
            if (wrapTopLevelMember)
                converted = UnwrapTopLevelMember(converted);
            if (assemblyAttributes.Count > 0)
            {
                var header = new StringBuilder();
                header.Append("' Assembly-level attributes (not representable in VB conversion):");
                foreach (var line in assemblyAttributes)
                    header.Append('\n').Append("' ").Append(line);
                header.Append('\n').Append('\n');
                converted = header + converted;
            }
            return new VisualBasicConversionResult(converted, null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new VisualBasicConversionResult(null, ex.Message);
        }
    }

    /// <summary>
    /// Builds Roslyn metadata references for converting code from the target assembly. Includes
    /// TPA framework references, the target assembly (or its in-memory snapshot), direct
    /// references resolved from the assembly directory/search directories and any supplied
    /// workspace assemblies.
    /// </summary>
    public static IReadOnlyList<PortableExecutableReference> BuildMetadataReferences(
        LoadedAssembly assembly,
        IEnumerable<string>? additionalReferencePaths = null,
        CancellationToken cancellationToken = default,
        ModuleDef? module = null)
    {
        var targetModule = module ?? assembly.Module;
        var references = new List<PortableExecutableReference>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var (path, reference) in TrustedPlatformReferences.Value)
        {
            seenPaths.Add(path);
            references.Add(reference);
        }

        void AddFile(string? path)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (string.IsNullOrWhiteSpace(path))
                return;
            string fullPath;
            try
            {
                fullPath = Path.GetFullPath(path);
            }
            catch
            {
                return;
            }
            if (!File.Exists(fullPath) || !seenPaths.Add(fullPath))
                return;
            var reference = TryGetFileReference(fullPath);
            if (reference is not null)
                references.Add(reference);
        }

        // The target assembly itself. Edited in-memory modules need a snapshot reference so
        // renamed/added members are visible to the converter's semantic model.
        try
        {
            var bytes = assembly.GetInMemoryModuleBytes(targetModule);
            if (bytes is not null)
            {
                try
                {
                    references.Add(MetadataReference.CreateFromImage(bytes));
                }
                catch
                {
                    // Fall back to the on-disk assembly below when the snapshot is not a valid PE.
                }
            }
        }
        catch
        {
            // Best effort; the on-disk path is added next.
        }
        AddFile(assembly.GetModulePath(targetModule));

        // Loaded workspace assemblies supplied by the host (if any).
        if (additionalReferencePaths is not null)
        {
            try
            {
                foreach (var path in additionalReferencePaths)
                    AddFile(path);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // Ignore an invalid provider result; TPA/target references still work.
            }
        }

        // Sibling assemblies next to the target and direct assembly references resolved through
        // its search directories.
        try
        {
            var directory = Path.GetDirectoryName(assembly.Path);
            if (!string.IsNullOrEmpty(directory) && Directory.Exists(directory))
            {
                foreach (var dll in Directory.EnumerateFiles(directory, "*.dll"))
                    AddFile(dll);
            }
        }
        catch
        {
            // Best effort.
        }

        try
        {
            foreach (var assemblyRef in targetModule.GetAssemblyRefs())
            {
                var name = assemblyRef.Name?.String;
                if (string.IsNullOrWhiteSpace(name))
                    continue;
                foreach (var searchDirectory in assembly.SearchDirectories)
                {
                    if (string.IsNullOrWhiteSpace(searchDirectory) || !Directory.Exists(searchDirectory))
                        continue;
                    var dll = Path.Combine(searchDirectory, name + ".dll");
                    if (File.Exists(dll))
                    {
                        AddFile(dll);
                        break;
                    }
                    var exe = Path.Combine(searchDirectory, name + ".exe");
                    if (File.Exists(exe))
                    {
                        AddFile(exe);
                        break;
                    }
                }
            }
        }
        catch
        {
            // Best effort.
        }

        return references;
    }

    private static PortableExecutableReference? TryGetFileReference(string fullPath)
    {
        try
        {
            var info = new FileInfo(fullPath);
            if (!info.Exists)
                return null;
            var key = $"{fullPath}|{info.Length}|{info.LastWriteTimeUtc.Ticks}";
            return FileReferenceCache.GetOrAdd(key, _ =>
            {
                var reference = (PortableExecutableReference)MetadataReference.CreateFromFile(fullPath);
                // Ensure the file is actually a readable metadata image now so one bad file does
                // not poison the reference list later during conversion.
                reference.GetMetadata();
                return reference;
            });
        }
        catch
        {
            return null;
        }
    }

    private static IReadOnlyList<(string Path, PortableExecutableReference Reference)> CreateTrustedPlatformReferences()
    {
        var result = new List<(string Path, PortableExecutableReference Reference)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        string? tpa = null;
        try
        {
            tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string;
        }
        catch
        {
            tpa = null;
        }
        if (!string.IsNullOrEmpty(tpa))
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var fullPath = Path.GetFullPath(path);
                    if (!File.Exists(fullPath) || !seen.Add(fullPath))
                        continue;
                    var reference = TryGetFileReference(fullPath);
                    if (reference is not null)
                        result.Add((fullPath, reference));
                }
                catch
                {
                    // Skip malformed TPA entries.
                }
            }
        }
        // Always make sure the core runtime assemblies are present even if TPA is unavailable.
        foreach (var path in new[]
        {
            typeof(object).Assembly.Location,
            typeof(Console).Assembly.Location,
            typeof(Enumerable).Assembly.Location,
        })
        {
            try
            {
                if (string.IsNullOrWhiteSpace(path))
                    continue;
                var fullPath = Path.GetFullPath(path);
                if (!File.Exists(fullPath) || !seen.Add(fullPath))
                    continue;
                var reference = TryGetFileReference(fullPath);
                if (reference is not null)
                    result.Add((fullPath, reference));
            }
            catch
            {
                // ignore
            }
        }
        return result;
    }

    /// <summary>
    /// Maps metadata tokens to 1-based declaration lines by scanning converted Visual Basic
    /// output for <c>' Token: 0xXXXXXXXX ...</c> comments emitted by the token-comment pass.
    /// </summary>
    public static IReadOnlyDictionary<int, int> ParseTokenLines(string visualBasicText)
    {
        var map = new Dictionary<int, int>();
        if (string.IsNullOrEmpty(visualBasicText))
            return map;
        var lines = visualBasicText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var trimmed = lines[i].TrimStart();
            if (!trimmed.StartsWith("'", StringComparison.Ordinal))
                continue;
            var match = TokenCommentRegex.Match(trimmed);
            if (!match.Success)
                continue;
            var tokensOnLine = new List<int>();
            foreach (Match m in TokenCommentRegex.Matches(trimmed))
            {
                if (int.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var token))
                    tokensOnLine.Add(token);
            }
            if (tokensOnLine.Count == 0)
                continue;
            // Point at the next declaration/content line after the contiguous comment block.
            var declarationIndex = i + 1;
            while (declarationIndex < lines.Length)
            {
                var next = lines[declarationIndex].TrimStart();
                if (next.Length == 0 || next.StartsWith("'", StringComparison.Ordinal))
                {
                    declarationIndex++;
                    continue;
                }
                break;
            }
            if (declarationIndex >= lines.Length)
                declarationIndex = i;
            var lineNumber = declarationIndex + 1;
            foreach (var token in tokensOnLine)
                map.TryAdd(token, lineNumber);
        }
        return map;
    }

    private const string MemberContainerName = "__DnSpyVbMemberContainer";

    /// <summary>
    /// Wraps a top-level C# member declaration (methods, properties, fields and events produced
    /// by decompiling a member token) in a synthetic class so CodeConverter sees valid C#.
    /// </summary>
    private static string WrapTopLevelMember(string csharpText)
    {
        var lines = csharpText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var split = 0;
        while (split < lines.Length)
        {
            var trimmed = lines[split].Trim();
            if (trimmed.Length == 0 ||
                (trimmed.StartsWith("using ", StringComparison.Ordinal) && trimmed.EndsWith(';')))
            {
                split++;
                continue;
            }
            break;
        }
        var prefix = string.Join('\n', lines.Take(split));
        var body = string.Join('\n', lines.Skip(split));
        var sb = new StringBuilder(csharpText.Length + 128);
        if (prefix.Length > 0)
            sb.Append(prefix).Append('\n');
        sb.Append("public class ").Append(MemberContainerName).Append('\n').Append("{\n");
        sb.Append(body).Append('\n').Append("}\n");
        return sb.ToString();
    }

    private static string UnwrapTopLevelMember(string visualBasicText)
    {
        var lines = visualBasicText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        var headerIndex = -1;
        for (var i = 0; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if ((trimmed.StartsWith("Class ", StringComparison.Ordinal) ||
                 trimmed.StartsWith("Friend Class ", StringComparison.Ordinal) ||
                 trimmed.StartsWith("Public Class ", StringComparison.Ordinal) ||
                 trimmed.StartsWith("Private Class ", StringComparison.Ordinal) ||
                 trimmed.StartsWith("Module ", StringComparison.Ordinal)) &&
                trimmed.EndsWith(MemberContainerName, StringComparison.Ordinal))
            {
                headerIndex = i;
                break;
            }
        }
        if (headerIndex < 0)
            return visualBasicText;
        var header = lines[headerIndex];
        var headerIndent = header.Length - header.TrimStart().Length;
        var endIndex = -1;
        for (var i = headerIndex + 1; i < lines.Count; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed is "End Class" or "End Module")
            {
                var indent = lines[i].Length - lines[i].TrimStart().Length;
                if (indent == headerIndent)
                {
                    endIndex = i;
                    break;
                }
            }
        }
        if (endIndex < 0)
            return visualBasicText;
        var result = new List<string>();
        result.AddRange(lines.Take(headerIndex));
        var bodyIndent = headerIndent + 4;
        for (var i = headerIndex + 1; i < endIndex; i++)
        {
            var line = lines[i];
            var remove = 0;
            while (remove < line.Length && remove < bodyIndent && (line[remove] == ' ' || line[remove] == '\t'))
                remove++;
            result.Add(line[remove..]);
        }
        result.AddRange(lines.Skip(endIndex + 1));
        var text = string.Join('\n', result);
        return text.TrimStart('\n').TrimEnd('\n');
    }

    /// <summary>
    /// CodeConverter cannot convert C# assembly/module-level attribute lists (it throws an
    /// InvalidCastException on the generated empty statement). Extract those attribute blocks so
    /// they can be preserved as VB comments while the type declarations convert normally.
    /// </summary>
    private static (string CSharp, IReadOnlyList<string> AssemblyAttributes) ExtractAssemblyLevelAttributes(string csharpText)
    {
        var lines = csharpText.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var kept = new List<string>(lines.Length);
        var attributes = new List<string>();
        var inAttribute = false;
        var depth = 0;
        foreach (var line in lines)
        {
            var trimmed = line.TrimStart();
            if (!inAttribute && (trimmed.StartsWith("[assembly:", StringComparison.Ordinal) ||
                                 trimmed.StartsWith("[module:", StringComparison.Ordinal)))
            {
                inAttribute = true;
                depth = 0;
            }
            if (inAttribute)
            {
                attributes.Add(trimmed);
                foreach (var c in line)
                {
                    if (c == '[')
                        depth++;
                    else if (c == ']')
                        depth = Math.Max(0, depth - 1);
                }
                if (depth == 0)
                    inAttribute = false;
                continue;
            }
            kept.Add(line);
        }
        if (attributes.Count == 0)
            return (csharpText, attributes);
        return (string.Join('\n', kept), attributes);
    }

    private static string NormalizeConvertedText(string text)
    {
        var normalized = text.Replace("\r\n", "\n").Replace('\r', '\n');
        // CodeConverter prefixes its output with a blank line; keep the document compact.
        normalized = normalized.TrimStart('\n');
        var lines = normalized.Split('\n');
        for (var i = 0; i < lines.Length; i++)
            lines[i] = lines[i].TrimEnd(' ', '\t');
        return string.Join('\n', lines);
    }
}
