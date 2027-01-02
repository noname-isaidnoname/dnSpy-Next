using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Runtime.Loader;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class LegacyVsTextShimTests
{
    private static readonly string[] VsAssemblyNames =
    {
        "Microsoft.VisualStudio.CoreUtility",
        "Microsoft.VisualStudio.Text.Data",
        "Microsoft.VisualStudio.Text.Logic",
        "Microsoft.VisualStudio.Text.UI",
        "Microsoft.VisualStudio.Text.UI.Wpf",
    };

    private static string? FindBaselineDir()
    {
        var value = Environment.GetEnvironmentVariable("DNSPY_BASELINE_DIR");
        if (string.IsNullOrWhiteSpace(value))
        {
            foreach (var start in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                var dir = new DirectoryInfo(start);
                while (dir is not null)
                {
                    if (File.Exists(Path.Combine(dir.FullName, "dnSpy.slnx")))
                    {
                        var envPath = Path.Combine(dir.FullName, ".env");
                        if (File.Exists(envPath))
                        {
                            foreach (var rawLine in File.ReadLines(envPath))
                            {
                                var line = rawLine.Trim();
                                if (line.StartsWith("DNSPY_BASELINE_DIR=", StringComparison.Ordinal))
                                {
                                    value = line.Substring("DNSPY_BASELINE_DIR=".Length).Trim().Trim('"', '\'');
                                    break;
                                }
                            }
                        }
                        break;
                    }
                    dir = dir.Parent;
                }
            }
        }
        return !string.IsNullOrWhiteSpace(value) && Directory.Exists(value) ? value : null;
    }

    private static string? FindOldExamplesDir(string? baseline)
    {
        if (baseline is null) return null;
        var dir = new DirectoryInfo(baseline);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "Extensions", "Examples", "Example2.Extension", "obj", "Release", "net11.0-windows", "win-x64");
            if (File.Exists(Path.Combine(candidate, "Example2.Extension.x.dll")))
                return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    private sealed class BaselineFactAttribute : FactAttribute
    {
        public BaselineFactAttribute(
            [System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null,
            [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (FindBaselineDir() is null)
                Skip = "Baseline dnSpyEx build not found (DNSPY_BASELINE_DIR / .env).";
        }
    }

    private sealed class ExamplesFactAttribute : FactAttribute
    {
        public ExamplesFactAttribute(
            [System.Runtime.CompilerServices.CallerFilePath] string? sourceFilePath = null,
            [System.Runtime.CompilerServices.CallerLineNumber] int sourceLineNumber = -1)
            : base(sourceFilePath, sourceLineNumber)
        {
            if (FindOldExamplesDir(FindBaselineDir()) is null)
                Skip = "Old Example1/Example2 extension build outputs not found next to DNSPY_BASELINE_DIR.";
        }
    }

    [Fact]
    public void ShimAssemblies_HaveExactClassicIdentities()
    {
        var assemblies = new[]
        {
            typeof(IContentType).Assembly,
            typeof(ITextBuffer).Assembly,
            typeof(IClassificationType).Assembly,
            typeof(ITextView).Assembly,
            typeof(IWpfTextView).Assembly,
        };
        Assert.Equal(VsAssemblyNames, assemblies.Select(a => a.GetName().Name).ToArray());
        Assert.All(assemblies, a => Assert.Equal(new Version(15, 0, 0, 0), a.GetName().Version));
    }

    private static bool IsVsAssembly(string? name) =>
        name is not null && VsAssemblyNames.Contains(name, StringComparer.Ordinal);

    private static Assembly ResolveVsAssembly(string name) => name switch
    {
        "Microsoft.VisualStudio.CoreUtility" => typeof(IContentType).Assembly,
        "Microsoft.VisualStudio.Text.Data" => typeof(ITextBuffer).Assembly,
        "Microsoft.VisualStudio.Text.Logic" => typeof(IClassificationType).Assembly,
        "Microsoft.VisualStudio.Text.UI" => typeof(ITextView).Assembly,
        "Microsoft.VisualStudio.Text.UI.Wpf" => typeof(IWpfTextView).Assembly,
        _ => throw new InvalidOperationException("Unexpected VS assembly: " + name),
    };

    private static string TypeRefFullName(MetadataReader md, TypeReferenceHandle handle)
    {
        var tr = md.GetTypeReference(handle);
        var ns = md.GetString(tr.Namespace);
        var name = md.GetString(tr.Name);
        var own = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
        if (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            return TypeRefFullName(md, (TypeReferenceHandle)tr.ResolutionScope) + "+" + name;
        return own;
    }

    private static string? TypeRefScopeAssembly(MetadataReader md, TypeReferenceHandle handle)
    {
        var tr = md.GetTypeReference(handle);
        while (tr.ResolutionScope.Kind == HandleKind.TypeReference)
            tr = md.GetTypeReference((TypeReferenceHandle)tr.ResolutionScope);
        if (tr.ResolutionScope.Kind == HandleKind.AssemblyReference)
            return md.GetString(md.GetAssemblyReference((AssemblyReferenceHandle)tr.ResolutionScope).Name);
        return null;
    }

    private static IEnumerable<string> EnumerateOldExtensionAssemblies()
    {
        var baseline = FindBaselineDir();
        if (baseline is null) yield break;
        foreach (var path in Directory.GetFiles(baseline, "*.x.dll").OrderBy(p => p, StringComparer.Ordinal))
            yield return path;
        foreach (var name in new[] { "dnSpy.Contracts.DnSpy.dll", "dnSpy.Contracts.Logic.dll", "dnSpy.Contracts.Debugger.dll" })
        {
            var path = Path.Combine(baseline, name);
            if (File.Exists(path)) yield return path;
        }
        var examples = FindOldExamplesDir(baseline);
        if (examples is not null)
        {
            foreach (var name in new[] { "Example1.Extension.x.dll", "Example2.Extension.x.dll" })
            {
                var path = Path.Combine(examples, name);
                if (File.Exists(path)) yield return path;
            }
        }
    }

    [BaselineFact]
    public void OldExtensions_BindEveryReferencedVsShimTypeAndMember()
    {
        var failures = new List<string>();
        var checkedTypes = 0;
        var checkedMembers = 0;
        var files = EnumerateOldExtensionAssemblies().ToList();
        Assert.NotEmpty(files);
        foreach (var path in files)
        {
            using var fs = File.OpenRead(path);
            using var pe = new PEReader(fs);
            var md = pe.GetMetadataReader();
            var provider = new NullProvider();
            foreach (var h in md.TypeReferences)
            {
                var scope = TypeRefScopeAssembly(md, h);
                if (!IsVsAssembly(scope)) continue;
                var full = TypeRefFullName(md, h);
                var type = ResolveVsAssembly(scope!).GetType(full, throwOnError: false);
                if (type is null)
                    failures.Add($"missing type {full} ({scope}) referenced by {Path.GetFileName(path)}");
                else
                    checkedTypes++;
            }
            foreach (var h in md.MemberReferences)
            {
                if (mrParentTypeRef(md, md.GetMemberReference(h)) is not { } trh) continue;
                var scope = TypeRefScopeAssembly(md, trh);
                if (!IsVsAssembly(scope)) continue;
                var mr = md.GetMemberReference(h);
                var full = TypeRefFullName(md, trh);
                var type = ResolveVsAssembly(scope!).GetType(full, throwOnError: false);
                if (type is null)
                {
                    failures.Add($"missing type {full} for member {md.GetString(mr.Name)} referenced by {Path.GetFileName(path)}");
                    continue;
                }
                var name = md.GetString(mr.Name);
                const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly;
                if (mr.GetKind() == MemberReferenceKind.Method)
                {
                    var sig = mr.DecodeMethodSignature(provider, null);
                    int paramCount = sig.ParameterTypes.Length;
                    int genArity = sig.GenericParameterCount;
                    var searchTypes = new List<Type> { type };
                    for (var b = type.BaseType; b is not null; b = b.BaseType) searchTypes.Add(b);
                    searchTypes.AddRange(type.GetInterfaces());
                    bool found = false;
                    foreach (var t in searchTypes.Distinct())
                    {
                        if (name is ".ctor" or ".cctor")
                        {
                            if (t.GetConstructors(flags).Any(c => c.GetParameters().Length == paramCount)) { found = true; break; }
                            continue;
                        }
                        var methods = t.GetMethods(flags).Where(m => m.Name == name && m.GetParameters().Length == paramCount);
                        if (genArity > 0) methods = methods.Where(m => m.IsGenericMethodDefinition && m.GetGenericArguments().Length == genArity);
                        if (methods.Any()) { found = true; break; }
                    }
                    if (!found)
                        failures.Add($"missing method {full}.{name}/{paramCount} referenced by {Path.GetFileName(path)}");
                    else
                        checkedMembers++;
                }
                else
                {
                    var field = type.GetField(name, flags) ?? type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static);
                    if (field is null)
                        failures.Add($"missing field {full}.{name} referenced by {Path.GetFileName(path)}");
                    else
                        checkedMembers++;
                }
            }
        }
        Assert.True(checkedTypes > 40, $"Expected VS type refs, got {checkedTypes}");
        Assert.True(checkedMembers > 100, $"Expected VS member refs, got {checkedMembers}");
        Assert.True(failures.Count == 0, "Unbound legacy VS shim references:\n" + string.Join("\n", failures.Distinct().Take(100)));
    }

    private static TypeReferenceHandle? mrParentTypeRef(MetadataReader md, MemberReference mr)
    {
        if (mr.Parent.Kind == HandleKind.TypeReference)
            return (TypeReferenceHandle)mr.Parent;
        return null;
    }

    [Fact]
    public void TextBufferAndSnapshot_RealEditingBehaviorWorks()
    {
        var contentTypes = new ContentTypeRegistryService();
        Assert.NotNull(contentTypes.GetContentType("text"));
        var code = contentTypes.AddContentType("code-test", new[] { "text" });
        Assert.True(code.IsOfType("text"));
        Assert.True(code.IsOfType("any"));
        Assert.False(code.IsOfType("xml"));

        var factory = new TextBufferFactoryService(contentTypes);
        var buffer = factory.CreateTextBuffer("alpha\nbeta\n", factory.PlaintextContentType);
        Assert.Equal(11, buffer.CurrentSnapshot.Length);
        Assert.Equal(3, buffer.CurrentSnapshot.LineCount);
        Assert.Equal("alpha", buffer.CurrentSnapshot.GetLineFromLineNumber(0).GetText());
        Assert.Equal("beta", buffer.CurrentSnapshot.GetLineFromPosition(8).GetText());
        Assert.Equal(1, buffer.CurrentSnapshot.GetLineNumberFromPosition(8));

        int changedCount = 0;
        TextContentChangedEventArgs? lastChanged = null;
        buffer.Changed += (_, e) => { changedCount++; lastChanged = e; };
        var tracking = buffer.CurrentSnapshot.CreateTrackingSpan(new Span(0, 5), SpanTrackingMode.EdgeExclusive);
        var point = buffer.CurrentSnapshot.CreateTrackingPoint(6, PointTrackingMode.Positive);
        var after = buffer.Replace(new Span(2, 1), "ZZ");
        Assert.Equal(1, changedCount);
        Assert.NotNull(lastChanged);
        Assert.Equal("alZZha\nbeta\n", after.GetText());
        Assert.Equal("alZZha", tracking.GetText(after));
        Assert.Equal("beta", after.GetLineFromPosition(point.GetPosition(after)).GetText());

        var spans = new NormalizedSnapshotSpanCollection(after, new[] { new Span(0, 2), new Span(1, 4), new Span(8, 4) });
        Assert.Equal(2, spans.Count);
        Assert.Equal(new Span(0, 5), spans[0].Span);
        Assert.Equal(new Span(8, 4), spans[1].Span);

        using (var roEdit = buffer.CreateReadOnlyRegionEdit())
        {
            roEdit.CreateReadOnlyRegion(new Span(0, 3));
            roEdit.Apply();
        }
        Assert.True(buffer.IsReadOnly(1));
        Assert.False(buffer.IsReadOnly(10));
    }

    [Fact]
    public void ClassificationRegistry_AndTagging_Work()
    {
        var registry = new ClassificationTypeRegistryService();
        var keyword = registry.GetClassificationType("keyword");
        Assert.NotNull(keyword);
        Assert.True(keyword.IsOfType("formal language"));
        var custom = registry.CreateClassificationType("custom-test", new[] { keyword });
        Assert.Same(custom, registry.GetClassificationType("custom-test"));
        var tag = new ClassificationTag(custom);
        Assert.Same(custom, tag.ClassificationType);

        var buffer = new TextBufferFactoryService().CreateTextBuffer("if x", new ContentTypeRegistryService().GetContentType("text"));
        var span = new SnapshotSpan(buffer.CurrentSnapshot, 0, 2);
        ITagSpan<IClassificationTag> tagSpan = new TagSpan<IClassificationTag>(span, tag);
        Assert.Equal("if", tagSpan.Span.GetText());
        Assert.Same(tag, tagSpan.Tag);
    }

    [Fact]
    public void EditorOptionsAndViewFactory_RealBehaviorWorks()
    {
        var defaults = LegacyVsTextServices.CreateDefaults();
        var contentTypes = Assert.IsType<ContentTypeRegistryService>(defaults.OfType<ContentTypeRegistryService>().Single());
        var classificationTypes = Assert.IsType<ClassificationTypeRegistryService>(defaults.OfType<ClassificationTypeRegistryService>().Single());
        var bufferFactory = Assert.IsType<TextBufferFactoryService>(defaults.OfType<TextBufferFactoryService>().Single());
        var optionsFactory = Assert.IsType<EditorOptionsFactoryService>(defaults.OfType<EditorOptionsFactoryService>().Single());
        var formatMaps = Assert.IsType<ClassificationFormatMapService>(defaults.OfType<ClassificationFormatMapService>().Single());
        var editorFormatMaps = Assert.IsType<EditorFormatMapService>(defaults.OfType<EditorFormatMapService>().Single());
        var editors = Assert.IsType<TextEditorFactoryService>(defaults.OfType<TextEditorFactoryService>().Single());

        var opts = optionsFactory.CreateOptions();
        string? changedId = null;
        opts.OptionChanged += (_, e) => changedId = e.OptionId;
        opts.SetOptionValue(DefaultTextViewOptions.WordWrapStyleId, WordWrapStyles.WordWrap);
        Assert.Equal(WordWrapStyles.WordWrap, opts.GetOptionValue(DefaultTextViewOptions.WordWrapStyleId));
        Assert.Equal(DefaultTextViewOptions.WordWrapStyleName, changedId);

        var buffer = bufferFactory.CreateTextBuffer("one\ntwo", contentTypes.GetContentType("text"));
        var view = editors.CreateTextView(buffer, editors.DefaultRoles, opts);
        Assert.Equal(2, view.TextViewLines.Count);
        Assert.Equal("one", view.TextViewLines[0].Extent.GetText());
        var line1 = view.TextViewLines.GetTextViewLineContainingBufferPosition(new SnapshotPoint(buffer.CurrentSnapshot, 5));
        Assert.NotNull(line1);
        Assert.Equal(1, line1!.Start.GetContainingLine().LineNumber);

        view.Caret.MoveTo(new SnapshotPoint(buffer.CurrentSnapshot, 4));
        Assert.Equal(4, view.Caret.Position.BufferPosition.Position);
        view.Selection.Select(new SnapshotSpan(buffer.CurrentSnapshot, 0, 3), isReversed: false);
        Assert.Equal("one", view.Selection.SelectedSpans[0].GetText());
        Assert.False(view.Selection.IsEmpty);

        view.ZoomLevel = 1.5;
        Assert.Equal(1.5, view.ZoomLevel);
        var host = editors.CreateTextViewHost(view, setFocus: false);
        Assert.Same(view, host.TextView);
        Assert.False(host.IsClosed);
        host.Close();
        Assert.True(host.IsClosed);
        Assert.True(view.IsClosed);

        var formatMap = formatMaps.GetClassificationFormatMap("Default");
        var keyword = classificationTypes.GetClassificationType("keyword");
        var props = TextFormattingRunProperties.Empty.SetBold(true);
        formatMap.SetTextProperties(keyword, props);
        Assert.True(formatMap.GetTextProperties(keyword).Bold);
        var editorFormatMap = editorFormatMaps.GetEditorFormatMap("Default");
        var dict = new System.Windows.ResourceDictionary();
        dict["Foreground"] = System.Windows.Media.Brushes.Red;
        editorFormatMap.SetProperties("keyword", dict);
        Assert.Same(dict, editorFormatMap.GetProperties("keyword"));
    }

    [ExamplesFact]
    public void OldExample2_ColorizerTagger_TypeLoadsAndRuns()
    {
        var examples = FindOldExamplesDir(FindBaselineDir())!;
        var path = Path.Combine(examples, "Example2.Extension.x.dll");
        var alc = new TestLegacyLoadContext();
        var asm = alc.LoadFromAssemblyPath(path);
        var registry = new ClassificationTypeRegistryService();
        var providerType = asm.GetType("Example2.Extension.TextTaggerProvider", throwOnError: true)!;
        var ctor = providerType.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance).Single();
        var provider = ctor.Invoke(new object[] { registry });
        var createTagger = providerType.GetMethod(nameof(ITaggerProvider.CreateTagger))!;
        var bufferFactory = new TextBufferFactoryService();
        var buffer = bufferFactory.CreateTextBuffer("if a bb cccc", new ContentTypeRegistryService().GetContentType("text"));
        var taggerInstance = createTagger.MakeGenericMethod(typeof(IClassificationTag)).Invoke(provider, new object[] { buffer });
        Assert.NotNull(taggerInstance);
        var tags = ((ITagger<IClassificationTag>)taggerInstance!).GetTags(new NormalizedSnapshotSpanCollection(new SnapshotSpan(buffer.CurrentSnapshot, 0, 12))).ToList();
        Assert.NotEmpty(tags);
        Assert.Contains(tags, t => t.Span.GetText() == "if");
        Assert.Contains(tags, t => t.Span.GetText() == "bb");
        Assert.Contains(tags, t => t.Span.GetText() == "cccc");
    }

    private sealed class TestLegacyLoadContext : AssemblyLoadContext
    {
        public TestLegacyLoadContext() : base(isCollectible: true) { }
        protected override Assembly? Load(AssemblyName assemblyName)
        {
            var name = assemblyName.Name;
            if (name is null) return null;
            if (IsVsAssembly(name))
                return ResolveVsAssembly(name);
            if (name is "dnSpy.Contracts.DnSpy" or "dnSpy.Contracts.Logic")
            {
                foreach (var loaded in Default.Assemblies)
                    if (string.Equals(loaded.GetName().Name, name, StringComparison.Ordinal))
                        return loaded;
                try { return Default.LoadFromAssemblyName(new AssemblyName(name)); } catch { return null; }
            }
            if (name is "System.ComponentModel.Composition" or "PresentationFramework" or "PresentationCore" or "WindowsBase" or "System.Xaml")
            {
                foreach (var loaded in Default.Assemblies)
                    if (string.Equals(loaded.GetName().Name, "PresentationFramework", StringComparison.Ordinal))
                        return loaded;
            }
            if (name.StartsWith("System.", StringComparison.Ordinal) || name is "netstandard" or "mscorlib" or "System")
                return null;
            return null;
        }
    }

    [BaselineFact]
    public void OldBundledExtensions_VsReferencesResolveAndTypeLoadingHasNoVsErrors()
    {
        var baseline = FindBaselineDir()!;
        var failures = new List<string>();
        var loadedAny = false;
        foreach (var path in Directory.GetFiles(baseline, "*.x.dll").OrderBy(p => p, StringComparer.Ordinal))
        {
            var alc = new TestLegacyLoadContext();
            var asm = alc.LoadFromAssemblyPath(path);
            try
            {
                var types = asm.GetTypes();
                loadedAny |= types.Length > 0;
            }
            catch (ReflectionTypeLoadException ex)
            {
                loadedAny |= ex.Types.Any(t => t is not null);
                foreach (var le in ex.LoaderExceptions.OfType<Exception>())
                {
                    if (le.Message.Contains("Microsoft.VisualStudio", StringComparison.Ordinal))
                        failures.Add(Path.GetFileName(path) + ": " + le.Message);
                }
            }
        }
        Assert.True(loadedAny);
        Assert.True(failures.Count == 0, string.Join("\n", failures.Distinct().Take(50)));
    }

    private sealed class NullProvider : ISignatureTypeProvider<string, object?>
    {
        public string GetArrayType(string elementType, ArrayShape shape) => elementType + "[]";
        public string GetByReferenceType(string elementType) => elementType;
        public string GetFunctionPointerType(MethodSignature<string> signature) => "fnptr";
        public string GetGenericInstantiation(string genericType, ImmutableArray<string> typeArguments) => genericType;
        public string GetGenericMethodParameter(object? genericContext, int index) => "!!" + index;
        public string GetGenericTypeParameter(object? genericContext, int index) => "!" + index;
        public string GetModifiedType(string modifier, string unmodifiedType, bool isRequired) => unmodifiedType;
        public string GetPinnedType(string elementType) => elementType;
        public string GetPointerType(string elementType) => elementType + "*";
        public string GetPrimitiveType(PrimitiveTypeCode typeCode) => typeCode.ToString();
        public string GetSZArrayType(string elementType) => elementType + "[]";
        public string GetTypeFromDefinition(MetadataReader reader, TypeDefinitionHandle handle, byte rawTypeKind) => "def";
        public string GetTypeFromReference(MetadataReader reader, TypeReferenceHandle handle, byte rawTypeKind) => TypeRefFullName(reader, handle);
        public string GetTypeFromSpecification(MetadataReader reader, object? genericContext, TypeSpecificationHandle handle, byte rawTypeKind) => "spec";
    }
}
