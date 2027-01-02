using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Xunit;

namespace DnSpy.App.Tests;

// Contract-only surface checks for classic dnSpy .x.dll extensions. The real ExtensionHost
// loading tests are owned by LegacyExtension*Tests; these pin the dnSpy.Contracts.* shim surface.
public sealed class LegacyContractSurfaceTests
{
    private static readonly Assembly DnSpyContracts = typeof(dnSpy.Contracts.Documents.IDsDocument).Assembly;
    private static readonly Assembly DnSpyLogic = typeof(dnSpy.Contracts.Decompiler.IDecompiler).Assembly;

    [Fact]
    public void Key_contract_types_exist_with_expected_namespaces()
    {
        Assert.Equal("dnSpy.Contracts.DnSpy", DnSpyContracts.GetName().Name);
        Assert.Equal("dnSpy.Contracts.Logic", DnSpyLogic.GetName().Name);

        Type[] dnspyTypes =
        {
            typeof(dnSpy.Contracts.Documents.DsDocument),
            typeof(dnSpy.Contracts.Documents.DsDocumentInfo),
            typeof(dnSpy.Contracts.Documents.FilenameKey),
            typeof(dnSpy.Contracts.Documents.IDsDocumentService),
            typeof(dnSpy.Contracts.Documents.IDsDocumentProvider),
            typeof(dnSpy.Contracts.Documents.TreeView.DocumentTreeNodeData),
            typeof(dnSpy.Contracts.Documents.TreeView.NodeFormatter),
            typeof(dnSpy.Contracts.Documents.TreeView.NodePathName),
            typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNode),
            typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNodeContext),
            typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDocumentViewerOutput),
            typeof(dnSpy.Contracts.TreeView.IMDTokenNode),
            typeof(dnSpy.Contracts.Text.Classification.TextClassifierContext),
            typeof(dnSpy.Contracts.Text.Classification.TextClassificationTag),
            typeof(dnSpy.Contracts.Text.Classification.TextClassifierTextColorWriter),
            typeof(dnSpy.Contracts.Output.IOutputService),
            typeof(dnSpy.Contracts.Output.IOutputWriter),
            typeof(dnSpy.Contracts.Menus.IMenuService),
            typeof(dnSpy.Contracts.Hex.HexBuffer),
            typeof(dnSpy.Contracts.Hex.HexPosition),
            typeof(dnSpy.Contracts.Hex.HexSpan),
            typeof(dnSpy.Contracts.MVVM.DataFieldVM),
            typeof(dnSpy.Contracts.MVVM.EnumListVM),
            typeof(dnSpy.Contracts.Metadata.ModuleId),
            typeof(dnSpy.Contracts.Metadata.ModuleTokenId),
            typeof(dnSpy.Contracts.Settings.Fonts.ThemeFontSettingsService),
            typeof(dnSpy.Contracts.Themes.ColorType),
            typeof(dnSpy.Contracts.Themes.ThemeChangedEventArgs),
            typeof(dnSpy.Contracts.Images.DsImages),
            typeof(dnSpy.Contracts.AsmEditor.Compiler.CompilationKind),
        };
        foreach (var t in dnspyTypes)
            Assert.NotNull(t);

        Type[] logicTypes =
        {
            typeof(dnSpy.Contracts.Decompiler.IDecompiler),
            typeof(dnSpy.Contracts.Decompiler.DecompilerOutputExtensions),
            typeof(dnSpy.Contracts.Decompiler.MethodDebugInfo),
            typeof(dnSpy.Contracts.Decompiler.TextSpan),
            typeof(dnSpy.Contracts.Text.TextColor),
            typeof(dnSpy.Contracts.Text.BoxedTextColor),
            typeof(dnSpy.Contracts.Text.ITextColorWriterExtensions),
            typeof(dnSpy.Contracts.Text.SpanData<>),
            typeof(dnSpy.Contracts.Text.SpanDataCollection<>),
            typeof(dnSpy.Contracts.Utilities.SimpleTypeConverter),
        };
        foreach (var t in logicTypes)
            Assert.NotNull(t);
    }

    [Fact]
    public void Key_members_match_classic_contract_surface()
    {
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.IDsDocument).GetProperty("SerializedDocument"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.IDsDocument).GetProperty("Key"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.IDsDocument).GetProperty("AssemblyDef"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.IDsDocument).GetProperty("ModuleDef"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.IDsDocument).GetProperty("PEImage"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.IDsDocument).GetMethod("get_Filename"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.IDsDocument).GetMethod("set_Filename"));

        Assert.NotNull(typeof(dnSpy.Contracts.Documents.TreeView.DocumentTreeNodeData).GetMethod("ToString", new[] { typeof(dnSpy.Contracts.Documents.TreeView.DocumentNodeWriteOptions) }));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.TreeView.DocumentTreeNodeData).GetMethod("WriteFilename", BindingFlags.Instance | BindingFlags.NonPublic));

        Assert.NotNull(typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNode).GetMethod("Decompile"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNodeCollection).GetMethod("Decompile"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.Tabs.DocViewer.IDecompileNodeContext).GetProperty("Output"));
        Assert.NotNull(typeof(dnSpy.Contracts.Output.IOutputService).GetMethod("Create", new[] { typeof(Guid), typeof(string), typeof(Microsoft.VisualStudio.Utilities.IContentType) }));
        Assert.NotNull(typeof(dnSpy.Contracts.Output.IOutputService).GetMethod("Select"));
        Assert.NotNull(typeof(dnSpy.Contracts.Decompiler.IDecompiler).GetMethod("CanDecompile"));
        Assert.NotNull(typeof(dnSpy.Contracts.Decompiler.IDecompiler).GetMethod("WriteCommentBegin"));
        Assert.NotNull(typeof(dnSpy.Contracts.Decompiler.DecompilerOutputExtensions).GetMethod("WriteLine"));

        Assert.Equal(1, Convert.ToInt32(dnSpy.Contracts.Decompiler.DecompilerReferenceFlags.Definition));
        Assert.Equal(2, Convert.ToInt32(dnSpy.Contracts.Decompiler.DecompilerReferenceFlags.Local));
        Assert.Equal(16, Convert.ToInt32(dnSpy.Contracts.Decompiler.DecompilerReferenceFlags.NoFollow));

        Assert.NotNull(typeof(dnSpy.Contracts.Images.DsImages).GetProperty("String"));
        Assert.NotNull(typeof(dnSpy.Contracts.Images.DsImages).GetProperty("TextFile"));
        Assert.NotNull(typeof(dnSpy.Contracts.Menus.MenuConstants).GetField("GUIDOBJ_DOCUMENTVIEWERCONTROL_GUID"));
        Assert.NotNull(typeof(dnSpy.Contracts.Settings.Dialog.AppSettingsConstants).GetField("GUID_OUTPUT"));
        Assert.NotNull(typeof(dnSpy.Contracts.Documents.DocumentConstants).GetField("DOCUMENTTYPE_FILE"));
        Assert.NotNull(typeof(dnSpy.Contracts.TreeView.Text.TreeViewNodeClassifierContext).GetConstructor(new[] { typeof(string), typeof(dnSpy.Contracts.TreeView.ITreeView), typeof(dnSpy.Contracts.TreeView.TreeNodeData), typeof(bool), typeof(bool), typeof(IReadOnlyCollection<dnSpy.Contracts.Text.SpanData<object>>) }));
    }

    [Fact]
    public void Real_old_extension_contract_refs_resolve_against_shims()
    {
        var oldDir = FindOldDnSpyDirectory();
        if (oldDir is null)
            return;

        var extensionFiles = Directory.GetFiles(oldDir, "*.x.dll", SearchOption.TopDirectoryOnly)
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        Assert.NotEmpty(extensionFiles);

        var typeSet = BuildTypeSet(DnSpyContracts, DnSpyLogic);
        var memberSet = BuildMemberSet(DnSpyContracts, DnSpyLogic);

        var missingTypes = new List<string>();
        var missingMembers = new List<string>();
        foreach (var file in extensionFiles.Concat(FindExampleExtensions(oldDir)))
        {
            using var fs = File.OpenRead(file);
            using var pe = new PEReader(fs);
            var md = pe.GetMetadataReader();
            var missingTypeHandles = new HashSet<TypeReferenceHandle>();
            foreach (var h in md.TypeReferences)
            {
                var tr = md.GetTypeReference(h);
                var scope = GetScopeName(md, tr);
                if (scope is not ("dnSpy.Contracts.DnSpy" or "dnSpy.Contracts.Logic"))
                    continue;
                var fullName = GetTypeRefFullName(md, h);
                if (!typeSet.Contains(fullName))
                {
                    missingTypes.Add(Path.GetFileName(file) + ": " + fullName);
                    missingTypeHandles.Add(h);
                }
            }
            foreach (var h in md.MemberReferences)
            {
                var mr = md.GetMemberReference(h);
                if (mr.Parent.Kind != HandleKind.TypeReference)
                    continue;
                var parent = (TypeReferenceHandle)mr.Parent;
                var tr = md.GetTypeReference(parent);
                var scope = GetScopeName(md, tr);
                if (scope is not ("dnSpy.Contracts.DnSpy" or "dnSpy.Contracts.Logic"))
                    continue;
                var fullName = GetTypeRefFullName(md, parent);
                if (!typeSet.Contains(fullName))
                    continue;
                var kind = mr.GetKind() == MemberReferenceKind.Method ? "M:" : "F:";
                var name = md.GetString(mr.Name);
                if (!memberSet.TryGetValue(fullName, out var members) || !members.Contains(kind + name))
                    missingMembers.Add(Path.GetFileName(file) + ": " + fullName + "::" + kind + name);
            }
        }

        Assert.True(missingTypes.Count == 0, "Missing types: " + string.Join("; ", missingTypes.Distinct(StringComparer.Ordinal).Take(30)));
        Assert.True(missingMembers.Count == 0, "Missing members: " + string.Join("; ", missingMembers.Distinct(StringComparer.Ordinal).Take(80)));
    }

    private static string? FindOldDnSpyDirectory()
    {
        var env = Environment.GetEnvironmentVariable("DNSPY_OLD_DNSPY_DIR");
        if (!string.IsNullOrEmpty(env) && Directory.Exists(env))
            return env;
        var candidates = new[]
        {
            "/home/fesuoy/Desktop/Stuff/CSharp-old/dnSpy/dnSpy/dnSpy/bin/Release/net11.0-windows/win-x64",
            Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "..", "CSharp-old", "dnSpy", "dnSpy", "dnSpy", "bin", "Release", "net11.0-windows", "win-x64")),
        };
        return candidates.FirstOrDefault(Directory.Exists);
    }

    private static IEnumerable<string> FindExampleExtensions(string oldDir)
    {
        var examples = Path.GetFullPath(Path.Combine(oldDir, "..", "..", "..", "..", "..", "..", "..", "Extensions", "Examples"));
        var alt = "/home/fesuoy/Desktop/Stuff/CSharp-old/dnSpy/Extensions/Examples";
        var root = Directory.Exists(examples) ? examples : alt;
        if (!Directory.Exists(root))
            return Array.Empty<string>();
        return Directory.GetFiles(root, "*.x.dll", SearchOption.AllDirectories)
            .Where(f => f.Contains("net11.0-windows", StringComparison.OrdinalIgnoreCase) && f.Contains("win-x64", StringComparison.OrdinalIgnoreCase) &&
                !f.Contains("refint", StringComparison.OrdinalIgnoreCase) && !f.Contains(Path.DirectorySeparatorChar + "ref" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            .ToArray();
    }

    private static HashSet<string> BuildTypeSet(params Assembly[] assemblies)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var asm in assemblies)
            foreach (var t in asm.GetTypes())
                if (t.FullName is not null)
                    set.Add(t.FullName);
        return set;
    }

    private static Dictionary<string, HashSet<string>> BuildMemberSet(params Assembly[] assemblies)
    {
        var map = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var asm in assemblies)
        {
            foreach (var t in asm.GetTypes())
            {
                if (t.FullName is null)
                    continue;
                var set = new HashSet<string>(StringComparer.Ordinal);
                foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    set.Add("M:" + m.Name);
                foreach (var c in t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static))
                    set.Add("M:" + c.Name);
                foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly))
                    set.Add("F:" + f.Name);
                map[t.FullName] = set;
            }
        }
        return map;
    }

    private static string GetScopeName(MetadataReader md, TypeReference tr)
    {
        var scope = tr.ResolutionScope;
        if (scope.Kind == HandleKind.AssemblyReference)
            return md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)scope).Name);
        return string.Empty;
    }

    private static string GetTypeRefFullName(MetadataReader md, TypeReferenceHandle handle)
    {
        var tr = md.GetTypeReference(handle);
        var name = md.GetString(tr.Name);
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            return GetTypeRefFullName(md, (TypeReferenceHandle)tr.ResolutionScope) + "+" + name;
        var ns = md.GetString(tr.Namespace);
        return string.IsNullOrEmpty(ns) ? name : ns + "." + name;
    }
}
