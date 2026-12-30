using System.Collections.Immutable;
using DnSpy.Core;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;
using VbSyntaxTree = Microsoft.CodeAnalysis.VisualBasic.VisualBasicSyntaxTree;
using VbDiagnosticSeverity = Microsoft.CodeAnalysis.DiagnosticSeverity;

namespace DnSpy.Core.Tests;

public sealed class VisualBasicNativePrinterTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private static void AssertParsesAsVb(string text, string context)
    {
        var tree = VbSyntaxTree.ParseText(text);
        var errors = tree.GetDiagnostics().Where(d => d.Severity == VbDiagnosticSeverity.Error).ToList();
        Assert.True(errors.Count == 0,
            context + " VB parse errors:\n" + string.Join("\n", errors.Take(20)) + "\n--- text ---\n" + text);
    }

    private static void AssertNoConverterArtifacts(string text, string context)
    {
        Assert.DoesNotContain("CSharpImpl", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Cannot convert", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Conversion failed", text, StringComparison.Ordinal);
        Assert.DoesNotContain("''' Input:", text, StringComparison.Ordinal);
        Assert.DoesNotContain("$\"", text, StringComparison.Ordinal);
        _ = context;
    }

    private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly) LoadSample()
    {
        var workspace = new AssemblyWorkspace();
        var assembly = workspace.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { LoadSymbols = false });
        return (workspace, assembly);
    }

    [Fact]
    public void NativeVb_SampleLibraryTypes_PrintDirectlyAndParseAsVb()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var typeNames = new[]
            {
                "DnSpy.SampleLibrary.TaskBoard",
                "DnSpy.SampleLibrary.WorkItem",
                "DnSpy.SampleLibrary.InMemoryTaskRepository",
                "DnSpy.SampleLibrary.TaskBoardExtensions",
                "DnSpy.SampleLibrary.Priority",
                "DnSpy.SampleLibrary.ITaskRepository",
            };
            foreach (var typeName in typeNames)
            {
                var node = assembly.FindTypeNode(typeName);
                Assert.NotNull(node);
                var result = workspace.Decompiler.Decompile(assembly, node!.Token, DecompilerLanguage.VisualBasic);
                Assert.True(result.Success, $"{typeName}: {result.Error}");
                AssertNoConverterArtifacts(result.Text, typeName);
                AssertParsesAsVb(result.Text, typeName);
                Assert.Contains("' Token: 0x", result.Text);
                Assert.DoesNotContain("// Token:", result.Text);
            }

            var board = workspace.Decompiler.Decompile(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.Token, DecompilerLanguage.VisualBasic).Text;
            Assert.Contains("Public NotInheritable Class TaskBoard", board);
            Assert.Contains("Public Async Function BuildReportAsync", board);
            Assert.Contains("Await ", board);
            Assert.Contains("From g In items.GroupByPriority()", board);
            Assert.Contains("String.Format(", board);
            Assert.Contains("Function(", board);
            Assert.Contains("DirectCast(", board);
            Assert.Contains("Implements ITaskRepository", workspace.Decompiler.Decompile(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository")!.Token, DecompilerLanguage.VisualBasic).Text);
            Assert.Contains("Implements ITaskRepository.GetAllAsync", workspace.Decompiler.Decompile(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.InMemoryTaskRepository")!.Token, DecompilerLanguage.VisualBasic).Text);

            var extensions = workspace.Decompiler.Decompile(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoardExtensions")!.Token, DecompilerLanguage.VisualBasic).Text;
            Assert.Contains("Public Module TaskBoardExtensions", extensions);
            Assert.Contains("<Extension>", extensions);
            Assert.Contains("System.Linq.Enumerable.GroupBy(items, Function(i) i.Priority)", extensions);
            Assert.Contains("System.Linq.Enumerable.OrderByDescending", extensions);
            Assert.Contains("Function(g) g.Key", extensions);

            var priority = workspace.Decompiler.Decompile(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.Priority")!.Token, DecompilerLanguage.VisualBasic).Text;
            Assert.Contains("Public Enum Priority", priority);
            Assert.Contains("Critical", priority);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void NativeVb_WholeSampleModule_HasNativeAssemblyAttributesAndParses()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var result = workspace.Decompiler.DecompileAssembly(assembly, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            AssertNoConverterArtifacts(result.Text, "whole module");
            AssertParsesAsVb(result.Text, "whole module");
            Assert.Contains("Namespace DnSpy.SampleLibrary", result.Text);
            Assert.Contains("<Assembly: AssemblyTitle(\"DnSpy.SampleLibrary\")>", result.Text);
            Assert.DoesNotContain("' Assembly-level attributes", result.Text);
            Assert.Contains("' Token: 0x", result.Text);
            Assert.DoesNotContain("// Token:", result.Text);
            Assert.True(result.TokenLines is { Count: > 0 });
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void NativeVb_SyntheticConstructs_CoverControlFlowGenericsLambdasLinqOperatorsAndParse()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Linq;

            namespace Coverage;

            public class BaseCoverage
            {
                public virtual void BaseMethod() { }
            }

            [Obsolete("legacy")]
            public class Coverage<T> : BaseCoverage, IDisposable where T : class, new()
            {
                private readonly int _value;
                public event EventHandler? Changed;

                public int Value { get; set; } = 1;
                public int Computed => _value + 1;

                public Coverage(int value)
                {
                    _value = value;
                }

                public T Echo<U>(T value) where U : struct => value;

                public void Hook()
                {
                    Changed += OnChanged;
                    Changed -= OnChanged;
                }

                private void OnChanged(object? sender, EventArgs e) { }

                public void Dispose() { }

                public int Loop(int n)
                {
                    int total = 0;
                    for (int i = 0; i < n; i++)
                    {
                        if (i == 2) continue;
                        if (i > 8) break;
                        total += i;
                    }
                    int j = 0;
                    bool flag = true;
                    while (flag)
                    {
                        flag = false;
                        j++;
                    }
                    do
                    {
                        total++;
                        j--;
                    } while (j > 0);
                    return total;
                }

                public string Switch(int n)
                {
                    switch (n)
                    {
                        case 0:
                            return "zero";
                        case 1:
                        case 2:
                            return "small";
                        default:
                            return "other";
                    }
                }

                public void TryUsing(string? path)
                {
                    try
                    {
                        using (var stream = new MemoryStream())
                        {
                            if (path == null)
                                throw new ArgumentNullException(nameof(path));
                            stream.WriteByte(1);
                        }
                    }
                    catch (ArgumentException ex) when (ex.ParamName == "path")
                    {
                        Console.WriteLine(ex.Message);
                    }
                    catch (Exception)
                    {
                        throw;
                    }
                    finally
                    {
                        _ = path;
                    }
                }

                public Func<int, int> MakeLambda(int offset)
                {
                    Func<int, int> f = x => x + offset;
                    Action<int> a = x => Console.WriteLine(x);
                    return f;
                }

                public IEnumerable<int> Query(int[] values)
                {
                    return from v in values where v > 0 orderby v descending select v * 2;
                }

                public int Operators(int a, int b)
                {
                    int andBits = a & b;
                    int orBits = a | b;
                    int xorBits = a ^ b;
                    int notBits = ~a;
                    int mod = a % b;
                    int div = a / b;
                    string concat = "x" + a;
                    return (andBits | orBits | xorBits | notBits | mod | div) + concat.Length;
                }

                public void CastsAndLiterals(object value)
                {
                    int i = (int)value;
                    var baseCoverage = (BaseCoverage)value;
                    string? s = value as string;
                    bool isString = value is string;
                    int[] arr = new int[] { 1, 2, 3 };
                    int[] pad = new int[3];
                    var dictionary = new Dictionary<string, int> { { "a", 1 }, { "b", 2 } };
                    var list = new List<int> { 1, 2 };
                    int defaultValue = default(int);
                    foreach (var v in arr)
                        i += v;
                    Console.WriteLine($"n={i} {s} {isString} {pad.Length} {dictionary.Count} {list.Count} {defaultValue}");
                }

                public int Pattern(object? value)
                {
                    return value switch
                    {
                        int n when n > 5 => n,
                        string s => s.Length,
                        _ => 0,
                    };
                }

                public struct Point
                {
                    public int X;
                    public int Y;
                }

                public delegate int Transformer(int x);

                public enum Color
                {
                    Red,
                    Green = 5,
                    Blue,
                }
            }
            """;

        var (workspace, assembly, tempDir) = CompileAndLoad(source);
        try
        {
            var node = assembly.FindTypeNode("Coverage.Coverage`1");
            Assert.NotNull(node);
            var result = workspace.Decompiler.Decompile(assembly, node!.Token, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            AssertNoConverterArtifacts(result.Text, "coverage");
            AssertParsesAsVb(result.Text, "coverage");
            var text = result.Text;
            Assert.Contains("<Obsolete(\"legacy\")>", text);
            Assert.Contains("Class Coverage(Of T As {Class, New})", text);
            Assert.Contains("Inherits BaseCoverage", text);
            Assert.Contains("Implements IDisposable", text);
            Assert.Contains("Public Event Changed As EventHandler", text);
            Assert.Contains("AddHandler", text);
            Assert.Contains("RemoveHandler", text);
            Assert.Contains("Public Function Echo", text);
            Assert.Contains("(Of U As Structure)", text);
            Assert.Contains("For ", text);
            Assert.Contains("Next", text);
            Assert.Contains("While ", text);
            Assert.Contains("End While", text);
            Assert.Contains("Do", text);
            Assert.Contains("Loop While", text);
            Assert.Contains("Select Case", text);
            Assert.Contains("Case Else", text);
            Assert.Contains("Using ", text);
            Assert.Contains("End Using", text);
            Assert.Contains("Try", text);
            Assert.Contains("Catch", text);
            Assert.Contains("Finally", text);
            Assert.Contains("End Try", text);
            Assert.Contains("Function(", text);
            Assert.Contains("Sub(", text);
            Assert.Contains("From v In values", text);
            Assert.Contains("Where ", text);
            Assert.Contains("Order By v Descending", text);
            Assert.Contains("Select ", text);
            Assert.Contains("Mod", text);
            Assert.Contains("\\", text);
            Assert.Contains("And", text);
            Assert.Contains("Or", text);
            Assert.Contains("Xor", text);
            Assert.Contains("Not", text);
            Assert.Contains(" & ", text);
            Assert.Contains("CType(", text);
            Assert.Contains("TryCast(", text);
            Assert.Contains("TypeOf ", text);
            Assert.Contains("Nothing", text);
            Assert.Contains("String.Format(", text);
            Assert.Contains("Structure Point", text);
            Assert.Contains("Delegate Function Transformer", text);
            Assert.Contains("Enum Color", text);
        }
        finally
        {
            workspace.Dispose();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void NativeVb_ConverterFallback_IsIsolatedToUnsupportedMethod()
    {
        const string source = """
            using System;
            public class FallbackSource
            {
                public int Good() => 42;
                public int UnsupportedSize() => sizeof(int);
            }
            """;
        var (workspace, assembly, tempDir) = CompileAndLoad(source);
        try
        {
            var node = assembly.FindTypeNode("FallbackSource");
            Assert.NotNull(node);
            var result = workspace.Decompiler.Decompile(assembly, node!.Token, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            Assert.Contains("Public Function Good() As Integer", result.Text);
            Assert.Contains("Return 42", result.Text);
            Assert.Contains("UnsupportedSize", result.Text);
            AssertParsesAsVb(result.Text, "fallback source");
        }
        finally
        {
            workspace.Dispose();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void NativeVb_UnsupportedConstruct_IsPrintedNativelyWithoutFallback()
    {
        var tree = new ICSharpCode.Decompiler.CSharp.Syntax.SyntaxTree();
        var type = new ICSharpCode.Decompiler.CSharp.Syntax.TypeDeclaration
        {
            ClassType = ICSharpCode.Decompiler.CSharp.Syntax.ClassType.Class,
            Modifiers = ICSharpCode.Decompiler.CSharp.Syntax.Modifiers.Public,
            Name = "FallbackProbe",
        };
        var good = new ICSharpCode.Decompiler.CSharp.Syntax.MethodDeclaration
        {
            Modifiers = ICSharpCode.Decompiler.CSharp.Syntax.Modifiers.Public,
            ReturnType = new ICSharpCode.Decompiler.CSharp.Syntax.PrimitiveType("int"),
            Name = "Good",
            Body = new ICSharpCode.Decompiler.CSharp.Syntax.BlockStatement(),
        };
        good.Body.Statements.Add(new ICSharpCode.Decompiler.CSharp.Syntax.ReturnStatement
        {
            Expression = new ICSharpCode.Decompiler.CSharp.Syntax.PrimitiveExpression(1),
        });
        var bad = new ICSharpCode.Decompiler.CSharp.Syntax.MethodDeclaration
        {
            Modifiers = ICSharpCode.Decompiler.CSharp.Syntax.Modifiers.Public,
            ReturnType = new ICSharpCode.Decompiler.CSharp.Syntax.PrimitiveType("int"),
            Name = "StackAllocProbe",
            Body = new ICSharpCode.Decompiler.CSharp.Syntax.BlockStatement(),
        };
        bad.Body.Statements.Add(new ICSharpCode.Decompiler.CSharp.Syntax.ExpressionStatement
        {
            Expression = new ICSharpCode.Decompiler.CSharp.Syntax.StackAllocExpression
            {
                Type = new ICSharpCode.Decompiler.CSharp.Syntax.PrimitiveType("int"),
                CountExpression = new ICSharpCode.Decompiler.CSharp.Syntax.PrimitiveExpression(3),
            },
        });
        type.Members.Add(good);
        type.Members.Add(bad);
        tree.Members.Add(type);
        var fallbackCalls = new List<string>();
        var result = VisualBasicAstPrinter.Print(tree, module: null, includeTokenComments: false, member =>
        {
            fallbackCalls.Add(((ICSharpCode.Decompiler.CSharp.Syntax.EntityDeclaration)member).Name);
            return "' FALLBACK " + ((ICSharpCode.Decompiler.CSharp.Syntax.EntityDeclaration)member).Name + "\n";
        });
        Assert.Empty(fallbackCalls);
        Assert.Contains("Public Function Good() As Integer", result.Text);
        Assert.Contains("Return 1", result.Text);
        Assert.Contains("New Integer(2) {}", result.Text);
        Assert.DoesNotContain("FALLBACK", result.Text);
        AssertParsesAsVb(result.Text, "native stackalloc");
    }

    [Fact]
    public void NativeVb_ModernConstructs_PrintNativelyAndParse()
    {
        const string source = """
            using System;
            using System.Collections.Generic;
            using System.IO;
            using System.Threading.Tasks;

            namespace ModernVb;

            public class Shape
            {
                public int Value;

                public static Shape operator +(Shape a, Shape b) => a;
                public static implicit operator int(Shape a) => a.Value;
                public static Shape operator ++(Shape a) => a;
                public static bool operator true(Shape a) => true;
                public static bool operator false(Shape a) => false;

                public event EventHandler? Changed
                {
                    add { }
                    remove { }
                }

                public event EventHandler? ChangedSimple;

                public IEnumerable<int> LocalIterator()
                {
                    IEnumerable<int> Inner() { yield return 1; }
                    return Inner();
                }

                public async Task AwaitUsingAsync(Stream stream)
                {
                    await using (var copy = stream)
                    {
                        await Task.Delay(1);
                    }
                }

                public int ThrowExpressions(string? text)
                {
                    var value = text ?? throw new ArgumentNullException(nameof(text));
                    return value.Length;
                }

                public string SwitchExpression(int value) => value switch
                {
                    1 => "one",
                    > 5 => "large",
                    _ => "other",
                };

                public string Pattern(object value) => value is Shape { Value: 1 } shape ? shape.ToString() : "no";

                public void CollectionMemberInitializer()
                {
                    var dictionary = new Dictionary<string, List<int>>
                    {
                        { "a", new List<int> { 1 } }
                    };
                    Console.WriteLine(dictionary.Count);
                }

                public void Raise() => ChangedSimple?.Invoke(this, EventArgs.Empty);
            }
            """;
        var (workspace, assembly, tempDir) = CompileAndLoad(source);
        try
        {
            var node = assembly.FindTypeNode("ModernVb.Shape");
            Assert.NotNull(node);
            var result = workspace.Decompiler.Decompile(assembly, node!.Token, DecompilerLanguage.VisualBasic);
            Assert.True(result.Success, result.Error);
            AssertNoConverterArtifacts(result.Text, "modern constructs");
            AssertParsesAsVb(result.Text, "modern constructs");
            var text = result.Text;
            Assert.Contains("Operator +", text);
            Assert.Contains("Widening Operator CType", text);
            Assert.Contains("op_Increment", text);
            Assert.Contains("Custom Event Changed", text);
            Assert.Contains("AddHandler(value As EventHandler)", text);
            Assert.Contains("RemoveHandler(value As EventHandler)", text);
            Assert.Contains("Iterator Function", text);
            Assert.Contains("Try", text);
            Assert.Contains("Finally", text);
            Assert.Contains("Throw ", text);
            Assert.Contains("DirectCast(value, Shape)", text);
            Assert.Contains("RaiseEvent ChangedSimple", text);
        }
        finally
        {
            workspace.Dispose();
            try { Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly, string TempDir) CompileAndLoad(string source)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "dnspy-vb-native-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var dllPath = Path.Combine(tempDir, "Coverage.dll");
        var syntaxTree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
        var refs = new List<MetadataReference>();
        foreach (var path in (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")?.ToString() ?? "")
                     .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            if (File.Exists(path))
                refs.Add(MetadataReference.CreateFromFile(path));
        }
        var compilation = CSharpCompilation.Create(
            "Coverage",
            new[] { syntaxTree },
            refs,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        var emit = compilation.Emit(dllPath);
        Assert.True(emit.Success, string.Join("\n", emit.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error)));
        var workspace = new AssemblyWorkspace();
        var assembly = workspace.LoadAssembly(dllPath, new AssemblyLoadOptions { LoadSymbols = false });
        return (workspace, assembly, tempDir);
    }
}
