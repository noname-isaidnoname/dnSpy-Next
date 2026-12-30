using System.Collections.Immutable;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;
using System.Text;
using DnSpy.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class PortablePdbParityTests
{
    private static string[] RuntimeReferences()
    {
        var tpa = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string ?? "";
        return tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries);
    }

    private static (string Dir, string DllPath, string SourcePath) BuildSample(bool embedded)
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-pdb-parity", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var sourcePath = Path.Combine(dir, "PdbSample.cs");
        var source = @"public class PdbSample
{
    public static int Helper(int x) { return x + 1; }
    public static int Run(int input)
    {
        var localNeedle = input + 1;
        return Helper(localNeedle);
    }
}
";
        File.WriteAllText(sourcePath, source);
        var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest), sourcePath, Encoding.UTF8);
        var refs = RuntimeReferences()
            .Where(p => p.EndsWith("System.Runtime.dll", StringComparison.OrdinalIgnoreCase) ||
                        p.EndsWith("System.Private.CoreLib.dll", StringComparison.OrdinalIgnoreCase) ||
                        p.EndsWith("netstandard.dll", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))
            .ToList();
        if (refs.Count == 0)
            refs.Add(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
        var compilation = CSharpCompilation.Create(
            "PdbSample",
            new[] { tree },
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Debug));
        var dllPath = Path.Combine(dir, "PdbSample.dll");
        var pdbPath = Path.Combine(dir, "PdbSample.pdb");
        var emitOptions = new EmitOptions(debugInformationFormat: embedded ? DebugInformationFormat.Embedded : DebugInformationFormat.PortablePdb);
        using (var peStream = File.Create(dllPath))
        {
            if (embedded)
            {
                var result = compilation.Emit(peStream, options: emitOptions);
                Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            }
            else
            {
                using var pdbStream = File.Create(pdbPath);
                var result = compilation.Emit(peStream, pdbStream, options: emitOptions);
                Assert.True(result.Success, string.Join("\n", result.Diagnostics));
            }
        }
        return (dir, dllPath, sourcePath);
    }

    [Fact]
    public void EmbeddedPortablePdb_LocalNamesSearchAndAnalysisSourceLocation()
    {
        var (dir, dllPath, sourcePath) = BuildSample(embedded: true);
        try
        {
            // Embedded PDB is present in the PE debug directory and there is no external .pdb.
            Assert.False(File.Exists(Path.ChangeExtension(dllPath, ".pdb")));
            using var pe = new PEReader(File.OpenRead(dllPath));
            Assert.Contains(pe.ReadDebugDirectory(), e => e.Type == DebugDirectoryEntryType.EmbeddedPortablePdb);

            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(dllPath);
            var service = new AssemblySearchService();
            var localHits = service.SearchAdvanced(workspace, new AdvancedSearchOptions
            {
                Query = "localNeedle",
                Target = SearchTargetKind.Local,
                Assemblies = new[] { assembly },
            });
            Assert.Contains(localHits.Results, r => r.Kind == AdvancedSearchResultKind.Local && r.FindText == "localNeedle");

            var typeNode = assembly.FindTypeNode("PdbSample")!;
            var runNode = typeNode.GetChildren().First(n => n.Name == "Run");
            var report = new AssemblyAnalyzer().AnalyzeReport(workspace, runNode);
            var items = report.Sections.SelectMany(s => s.Items).ToList();
            Assert.Contains(items, i => i.SourceLine > 0 && !string.IsNullOrWhiteSpace(i.SourcePath) &&
                                        Path.GetFileName(i.SourcePath!).Equals("PdbSample.cs", StringComparison.OrdinalIgnoreCase));
            Assert.Contains(items, i => string.Equals(i.SourcePath, sourcePath, StringComparison.OrdinalIgnoreCase));

            // IL disassembler reads sequence points/names from embedded PDB.
            workspace.Decompiler.Preferences.ILShowLineNumbersAndFilenames = true;
            var il = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.IL);
            Assert.Contains("PdbSample.cs", il.Text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void ExternalPortablePdb_LocalNamesSearchWorks()
    {
        var (dir, dllPath, _) = BuildSample(embedded: false);
        try
        {
            Assert.True(File.Exists(Path.ChangeExtension(dllPath, ".pdb")));
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(dllPath);
            var hits = new AssemblySearchService().SearchAdvanced(workspace, new AdvancedSearchOptions
            {
                Query = "localNeedle",
                Target = SearchTargetKind.Local,
                Assemblies = new[] { assembly },
            });
            Assert.Contains(hits.Results, r => r.FindText == "localNeedle");
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void PortablePdbFile_ParsesSourceLinkMapping()
    {
        // Build a minimal portable PDB carrying Source Link custom debug info on the module row.
        var mb = new MetadataBuilder();
        var sourceLinkJson = "{\"documents\":{\"C:/repo/*\":\"https://raw.githubusercontent.com/org/repo/main/*\"}}";
        var blob = mb.GetOrAddBlob(Encoding.UTF8.GetBytes(sourceLinkJson));
        var kind = mb.GetOrAddGuid(new Guid("CC110556-A091-4D38-9FEC-25AB9A351A6A"));
        mb.AddCustomDebugInformation(MetadataTokens.EntityHandle(TableIndex.Module, 1), kind, blob);
        var rowCounts = new int[MetadataTokens.TableCount];
        rowCounts[(int)TableIndex.Module] = 1;
        var pdbBuilder = new PortablePdbBuilder(mb, ImmutableArray.Create(rowCounts), default, content => new BlobContentId(Guid.Empty, 1));
        var output = new BlobBuilder();
        pdbBuilder.Serialize(output);
        var pdbBytes = output.ToArray();

        var type = typeof(AssemblySearchService).Assembly.GetType("DnSpy.Core.PortablePdbFile", throwOnError: true)!;
        var open = type.GetMethod("TryOpenFromPdbBytes", BindingFlags.Public | BindingFlags.Static)!;
        using var pdb = (IDisposable)open.Invoke(null, new object[] { pdbBytes })!;
        Assert.NotNull(pdb);
        var mapMethod = type.GetMethod("TryGetSourceLinkUrl", BindingFlags.Public | BindingFlags.Instance)!;
        var url = (string?)mapMethod.Invoke(pdb, new object[] { "C:/repo/src/File.cs" });
        Assert.Equal("https://raw.githubusercontent.com/org/repo/main/src/File.cs", url);
        var noMatch = (string?)mapMethod.Invoke(pdb, new object[] { "D:/other/File.cs" });
        Assert.Null(noMatch);
    }
}
