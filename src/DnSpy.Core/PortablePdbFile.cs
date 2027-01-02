using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text.Json;

namespace DnSpy.Core;

/// <summary>
/// Shared Portable PDB loader used by search local names, analyzer source locations and the IL
/// disassembler. Supports embedded Portable PDBs (PE debug directory EmbeddedPortablePdb),
/// external sidecar .pdb/.dll.pdb files and Source Link URL mapping.
/// </summary>
internal sealed class PortablePdbFile : IDisposable
{
    private static readonly Guid SourceLinkKind = new("CC110556-A091-4D38-9FEC-25AB9A351A6A");

    private readonly FileStream? _fileStream;
    private readonly PEReader? _peReader;
    private readonly MemoryStream? _pdbStream;
    private readonly Dictionary<string, string> _sourceLink = new(StringComparer.OrdinalIgnoreCase);

    public MetadataReaderProvider Provider { get; }
    public MetadataReader Reader { get; }
    public bool IsEmbedded { get; }
    public IReadOnlyDictionary<string, string> SourceLinkMap => _sourceLink;

    private PortablePdbFile(MetadataReaderProvider provider, FileStream? fileStream = null, PEReader? peReader = null,
        MemoryStream? pdbStream = null, bool embedded = false)
    {
        Provider = provider;
        Reader = provider.GetMetadataReader();
        _fileStream = fileStream;
        _peReader = peReader;
        _pdbStream = pdbStream;
        IsEmbedded = embedded;
        LoadSourceLink();
    }

    public static PortablePdbFile? TryOpen(string? assemblyPath)
    {
        if (string.IsNullOrWhiteSpace(assemblyPath) || !File.Exists(assemblyPath))
            return null;

        // Prefer an embedded portable PDB when the PE debug directory contains one.
        var embedded = TryOpenEmbedded(assemblyPath);
        if (embedded is not null)
            return embedded;

        return TryOpenExternal(assemblyPath);
    }

    public static PortablePdbFile? TryOpenExternal(string assemblyPath)
    {
        try
        {
            string? pdbPath = null;
            var sidecar = Path.ChangeExtension(assemblyPath, ".pdb");
            if (File.Exists(sidecar))
                pdbPath = sidecar;
            else
            {
                var alternate = assemblyPath + ".pdb";
                if (File.Exists(alternate))
                    pdbPath = alternate;
            }
            if (pdbPath is null)
                return null;
            var bytes = File.ReadAllBytes(pdbPath);
            return TryOpenFromPdbBytes(bytes);
        }
        catch
        {
            return null;
        }
    }

    public static PortablePdbFile? TryOpenFromPdbBytes(byte[] bytes)
    {
        if (bytes is null || bytes.Length < 4)
            return null;
        MemoryStream? stream = null;
        try
        {
            stream = new MemoryStream(bytes, writable: false);
            var provider = MetadataReaderProvider.FromPortablePdbStream(stream, MetadataStreamOptions.LeaveOpen);
            var instance = new PortablePdbFile(provider, pdbStream: stream);
            // Force metadata header parse so malformed/Windows PDBs fail early.
            _ = instance.Reader.DebugMetadataHeader;
            return instance;
        }
        catch
        {
            try { stream?.Dispose(); } catch { }
            return null;
        }
    }

    private static PortablePdbFile? TryOpenEmbedded(string assemblyPath)
    {
        FileStream? stream = null;
        PEReader? peReader = null;
        try
        {
            stream = File.OpenRead(assemblyPath);
            peReader = new PEReader(stream, PEStreamOptions.LeaveOpen);
            if (!peReader.HasMetadata)
            {
                peReader.Dispose();
                stream.Dispose();
                return null;
            }
            foreach (var entry in peReader.ReadDebugDirectory())
            {
                if (entry.Type != DebugDirectoryEntryType.EmbeddedPortablePdb)
                    continue;
                var provider = peReader.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
                var instance = new PortablePdbFile(provider, stream, peReader, embedded: true);
                _ = instance.Reader.DebugMetadataHeader;
                return instance;
            }
            peReader.Dispose();
            stream.Dispose();
            return null;
        }
        catch
        {
            try { peReader?.Dispose(); } catch { }
            try { stream?.Dispose(); } catch { }
            return null;
        }
    }

    private void LoadSourceLink()
    {
        try
        {
            var moduleHandle = MetadataTokens.EntityHandle(TableIndex.Module, 1);
            foreach (var handle in Reader.GetCustomDebugInformation(moduleHandle))
            {
                var info = Reader.GetCustomDebugInformation(handle);
                if (Reader.GetGuid(info.Kind) != SourceLinkKind)
                    continue;
                var bytes = Reader.GetBlobBytes(info.Value);
                using var doc = JsonDocument.Parse(bytes);
                if (!doc.RootElement.TryGetProperty("documents", out var documents))
                    continue;
                foreach (var property in documents.EnumerateObject())
                {
                    if (!string.IsNullOrEmpty(property.Name) && property.Value.ValueKind == JsonValueKind.String)
                    {
                        var value = property.Value.GetString();
                        if (!string.IsNullOrEmpty(value))
                            _sourceLink[property.Name] = value!;
                    }
                }
                break;
            }
        }
        catch
        {
            // Missing/malformed Source Link custom debug info is ignored.
        }
    }

    /// <summary>Maps a PDB document path through Source Link, returning the raw URL or null.</summary>
    public string? TryGetSourceLinkUrl(string documentPath)
    {
        if (string.IsNullOrWhiteSpace(documentPath) || _sourceLink.Count == 0)
            return null;
        var path = documentPath.Trim();
        string? best = null;
        int bestPrefixLength = -1;
        foreach (var pair in _sourceLink)
        {
            var key = pair.Key;
            var value = pair.Value;
            int wildcard = key.IndexOf('*');
            bool matches;
            string replacement;
            if (wildcard >= 0)
            {
                var prefix = key[..wildcard];
                var suffix = key[(wildcard + 1)..];
                if (path.Length < prefix.Length + suffix.Length)
                    continue;
                matches = path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
                          path.EndsWith(suffix, StringComparison.OrdinalIgnoreCase);
                replacement = path.Substring(prefix.Length, path.Length - prefix.Length - suffix.Length);
            }
            else
            {
                matches = string.Equals(path, key, StringComparison.OrdinalIgnoreCase);
                replacement = "";
            }
            if (!matches)
                continue;
            if (prefixLength(key) <= bestPrefixLength)
                continue;
            bestPrefixLength = prefixLength(key);
            if (wildcard >= 0)
            {
                int valueWildcard = value.IndexOf('*');
                best = valueWildcard >= 0
                    ? value[..valueWildcard] + replacement + value[(valueWildcard + 1)..]
                    : value;
            }
            else
            {
                best = value;
            }
        }
        return best;
    }

    private static int prefixLength(string key)
    {
        int wildcard = key.IndexOf('*');
        return wildcard >= 0 ? wildcard : key.Length;
    }

    /// <summary>
    /// Resolves a PDB document path to a usable source location: a local file when it exists,
    /// otherwise a Source Link URL when mapped, otherwise the normalized local path.
    /// </summary>
    public string ResolveDocument(string documentPath, string assemblyPath)
    {
        var text = (documentPath ?? "").Trim();
        if (text.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return text;
        var assemblyDirectory = "";
        try { assemblyDirectory = Path.GetDirectoryName(assemblyPath) ?? ""; } catch { }
        string local = text;
        if (local.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
        {
            try { local = new Uri(local).LocalPath; } catch { }
        }
        if (!string.IsNullOrEmpty(local) && !Path.IsPathRooted(local) && !string.IsNullOrEmpty(assemblyDirectory))
        {
            try { local = Path.Combine(assemblyDirectory, local); } catch { }
        }
        if (!string.IsNullOrEmpty(local))
        {
            try { local = Path.GetFullPath(local); } catch { }
        }
        if (!string.IsNullOrEmpty(local) && File.Exists(local))
            return local;
        var mapped = TryGetSourceLinkUrl(documentPath ?? "") ?? TryGetSourceLinkUrl(local);
        return !string.IsNullOrWhiteSpace(mapped) ? mapped! : local;
    }

    public void Dispose()
    {
        try { Provider.Dispose(); } catch { }
        try { _pdbStream?.Dispose(); } catch { }
        try { _peReader?.Dispose(); } catch { }
        try { _fileStream?.Dispose(); } catch { }
    }
}
