using System.Collections.Concurrent;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;

namespace DnSpy.Core;

/// <summary>
/// Portable PDB sequence-point lookup used by the analyzer to attach honest source locations
/// (SourcePath/SourceLine) to analysis hits. Supports embedded Portable PDBs, external sidecars
/// and Source Link URL mapping. Results are cached per assembly path; missing or unreadable PDBs
/// produce no location (null) instead of fabricating one.
/// </summary>
internal static class AnalysisPdbSourceMap
{
    private static readonly ConcurrentDictionary<string, PdbCache?> s_cache = new(StringComparer.OrdinalIgnoreCase);

    public static AnalysisItem WithSource(LoadedAssembly assembly, AnalysisItem item, int methodToken, int ilOffset)
    {
        if (assembly is null || item is null || ilOffset < 0)
            return item!;
        if (TryLookup(assembly, methodToken, ilOffset, out var path, out var line))
            return item with { SourcePath = path, SourceLine = line };
        return item;
    }

    public static bool TryLookup(LoadedAssembly assembly, int methodToken, int ilOffset, out string? sourcePath, out int? sourceLine)
    {
        sourcePath = null;
        sourceLine = null;
        if ((methodToken >> 24) != 0x06 || ilOffset < 0)
            return false;
        var cache = s_cache.GetOrAdd(assembly.Path, static path => PdbCache.TryOpen(path));
        if (cache is null)
            return false;
        var point = cache.FindAtOffset(methodToken, ilOffset);
        if (point is null || point.Value.IsHidden || point.Value.Line <= 0 || string.IsNullOrWhiteSpace(point.Value.DocumentPath))
            return false;
        sourcePath = cache.ResolveDocument(point.Value.DocumentPath);
        sourceLine = point.Value.Line;
        return !string.IsNullOrWhiteSpace(sourcePath);
    }

    private readonly record struct SequencePoint(int Offset, bool IsHidden, string DocumentPath, int Line);

    private sealed class PdbCache
    {
        private readonly PortablePdbFile _pdb;
        private readonly MetadataReader _reader;
        private readonly ConcurrentDictionary<int, List<SequencePoint>> _points = new();
        private readonly string _assemblyPath;

        private PdbCache(PortablePdbFile pdb, string assemblyPath)
        {
            _pdb = pdb;
            _reader = pdb.Reader;
            _assemblyPath = assemblyPath;
        }

        public static PdbCache? TryOpen(string assemblyPath)
        {
            try
            {
                var pdb = PortablePdbFile.TryOpen(assemblyPath);
                return pdb is null ? null : new PdbCache(pdb, assemblyPath);
            }
            catch
            {
                return null;
            }
        }

        public string ResolveDocument(string documentPath) => _pdb.ResolveDocument(documentPath, _assemblyPath);

        public SequencePoint? FindAtOffset(int methodToken, int ilOffset)
        {
            var list = GetPoints(methodToken);
            if (list.Count == 0)
                return null;
            SequencePoint? active = null;
            foreach (var point in list)
            {
                if (point.Offset > ilOffset)
                    break;
                active = point;
            }
            return active;
        }

        private List<SequencePoint> GetPoints(int methodToken)
        {
            return _points.GetOrAdd(methodToken, token =>
            {
                var list = new List<SequencePoint>();
                try
                {
                    var rid = token & 0x00FFFFFF;
                    if (rid <= 0 || rid > _reader.MethodDebugInformation.Count)
                        return list;
                    var handle = MetadataTokens.MethodDefinitionHandle(rid);
                    var info = _reader.GetMethodDebugInformation(handle.ToDebugInformationHandle());
                    foreach (var sp in info.GetSequencePoints())
                    {
                        var docPath = "";
                        if (!sp.Document.IsNil)
                        {
                            var doc = _reader.GetDocument(sp.Document);
                            docPath = _reader.GetString(doc.Name);
                        }
                        list.Add(new SequencePoint(sp.Offset, sp.IsHidden, docPath, sp.StartLine));
                    }
                    list.Sort(static (a, b) => a.Offset.CompareTo(b.Offset));
                }
                catch
                {
                    list.Clear();
                }
                return list;
            });
        }
    }
}
