using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class DecompilerOptionParityTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    private static int TypeToken(LoadedAssembly assembly, string fullName)
    {
        var node = assembly.FindTypeNode(fullName);
        Assert.NotNull(node);
        return node!.Token;
    }

    private sealed class SyntheticFixture : IDisposable
    {
        public string Directory { get; }
        public AssemblyWorkspace Workspace { get; }
        public LoadedAssembly Assembly { get; }
        public int ConsumerToken { get; }

        public SyntheticFixture()
        {
            Directory = Path.Combine(Path.GetTempPath(), "dnspy-decompiler-option-tests", Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            var path = Path.Combine(Directory, "Synth.dll");

            var module = new ModuleDefUser("Synth") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
            var asm = new AssemblyDefUser("Synth");
            asm.Modules.Add(module);
            module.Types.Add(new TypeDefUser("<Module>"));
            var cor = module.CorLibTypes;
            var objectBase = new TypeRefUser(module, "System", "Object", cor.AssemblyRef);

            TypeDef NewClass(string ns, string name)
            {
                var type = new TypeDefUser(ns, name, objectBase)
                {
                    Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
                };
                module.Types.Add(type);
                return type;
            }

            var alpha = NewClass("Alpha", "Thing");
            var beta = NewClass("Beta", "Thing");
            var consumer = NewClass("Gamma", "Consumer");
            consumer.Fields.Add(new FieldDefUser("A", new FieldSig(alpha.ToTypeSig()), FieldAttributes.Public));
            consumer.Fields.Add(new FieldDefUser("B", new FieldSig(beta.ToTypeSig()), FieldAttributes.Public));

            var attrBase = new TypeRefUser(module, "System", "Attribute", cor.AssemblyRef);
            MethodDefUser MakeAttribute(string name)
            {
                var attr = NewClass("Gamma", name);
                attr.BaseType = attrBase;
                var ctor = new MethodDefUser(".ctor", MethodSig.CreateInstance(cor.Void),
                    MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName | MethodAttributes.RTSpecialName)
                {
                    Body = new CilBody(),
                };
                ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
                ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Call, new MemberRefUser(module, ".ctor", MethodSig.CreateInstance(cor.Void), attrBase)));
                ctor.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
                attr.Methods.Add(ctor);
                return ctor;
            }
            var attrA = MakeAttribute("MyA");
            var attrB = MakeAttribute("MyB");
            consumer.CustomAttributes.Add(new CustomAttribute(attrA));
            consumer.CustomAttributes.Add(new CustomAttribute(attrB));

            // static int Mix(int a, int b, int c) => a & (b + c);
            var mix = new MethodDefUser("Mix", MethodSig.CreateStatic(cor.Int32, cor.Int32, cor.Int32, cor.Int32),
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) { Body = new CilBody() };
            mix.ParamDefs.Add(new ParamDefUser("a", 1));
            mix.ParamDefs.Add(new ParamDefUser("b", 2));
            mix.ParamDefs.Add(new ParamDefUser("c", 3));
            mix.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            mix.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1));
            mix.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_2));
            mix.Body.Instructions.Add(Instruction.Create(OpCodes.Add));
            mix.Body.Instructions.Add(Instruction.Create(OpCodes.And));
            mix.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            consumer.Methods.Add(mix);

            // static int Req(int a, int b, int c) => (a + b) * c;
            var req = new MethodDefUser("Req", MethodSig.CreateStatic(cor.Int32, cor.Int32, cor.Int32, cor.Int32),
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) { Body = new CilBody() };
            req.ParamDefs.Add(new ParamDefUser("a", 1));
            req.ParamDefs.Add(new ParamDefUser("b", 2));
            req.ParamDefs.Add(new ParamDefUser("c", 3));
            req.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            req.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_1));
            req.Body.Instructions.Add(Instruction.Create(OpCodes.Add));
            req.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_2));
            req.Body.Instructions.Add(Instruction.Create(OpCodes.Mul));
            req.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            consumer.Methods.Add(req);

            // static int Num(int x) => x > 100 ? 1234 : -100;
            var num = new MethodDefUser("Num", MethodSig.CreateStatic(cor.Int32, cor.Int32),
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) { Body = new CilBody() };
            num.ParamDefs.Add(new ParamDefUser("x", 1));
            var negative = Instruction.Create(OpCodes.Ldc_I4, -100);
            num.Body.Instructions.Add(Instruction.Create(OpCodes.Ldarg_0));
            num.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, 100));
            num.Body.Instructions.Add(Instruction.Create(OpCodes.Ble_S, negative));
            num.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, 1234));
            num.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            num.Body.Instructions.Add(negative);
            num.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            consumer.Methods.Add(num);

            module.Write(path, new ModuleWriterOptions(module));
            Workspace = new AssemblyWorkspace();
            Assembly = Workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
            ConsumerToken = TypeToken(Assembly, "Gamma.Consumer");
        }

        public void Dispose()
        {
            Workspace.Dispose();
            try { System.IO.Directory.Delete(Directory, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CSharpBaselineOptionDefaults_AreSane()
    {
        var prefs = new DecompilerPreferences();
        Assert.True(prefs.FullyQualifyAmbiguousTypeNames);
        Assert.False(prefs.FullyQualifyAllTypes);
        Assert.False(prefs.ForceShowAllMembers);
        Assert.True(prefs.UseSourceCodeOrder);
        Assert.True(prefs.OneCustomAttributePerLine);
        Assert.False(prefs.HexadecimalNumbers);
        Assert.True(prefs.InsertParenthesesForReadability);
        Assert.Equal([4, 3, 2, 1, 0], prefs.DecompilationOrder);
    }

    [Fact]
    public void CSharpOneCustomAttributePerLine_ChangesOutput()
    {
        using var fixture = new SyntheticFixture();
        var prefs = fixture.Workspace.Decompiler.Preferences;
        prefs.ShowTokenAndRvaComments = false;
        Assert.True(prefs.OneCustomAttributePerLine);

        var defaults = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.ConsumerToken, DecompilerLanguage.CSharp);
        Assert.True(defaults.Success, defaults.Error);
        Assert.Contains("[MyA]\n[MyB]", defaults.Text);

        prefs.OneCustomAttributePerLine = false;
        var merged = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.ConsumerToken, DecompilerLanguage.CSharp);
        Assert.True(merged.Success, merged.Error);
        Assert.NotEqual(defaults.Text, merged.Text);
        Assert.Contains("[MyA, MyB]", merged.Text);
    }

    [Fact]
    public void CSharpFullyQualifyOptions_ChangeOutput()
    {
        using (var fixture = new SyntheticFixture())
        {
            var prefs = fixture.Workspace.Decompiler.Preferences;
            prefs.ShowTokenAndRvaComments = false;
            Assert.True(prefs.FullyQualifyAmbiguousTypeNames);
            Assert.False(prefs.FullyQualifyAllTypes);

            var qualified = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.ConsumerToken, DecompilerLanguage.CSharp);
            Assert.True(qualified.Success, qualified.Error);
            Assert.Contains("Alpha.Thing", qualified.Text);
            Assert.Contains("Beta.Thing", qualified.Text);

            prefs.FullyQualifyAmbiguousTypeNames = false;
            var shortNames = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.ConsumerToken, DecompilerLanguage.CSharp);
            Assert.True(shortNames.Success, shortNames.Error);
            Assert.NotEqual(qualified.Text, shortNames.Text);
            Assert.DoesNotContain("Alpha.Thing", shortNames.Text);
            Assert.Contains("Thing A;", shortNames.Text);
            Assert.Contains("Thing B;", shortNames.Text);
        }

        var (workspace, assembly) = LoadSample();
        try
        {
            var prefs = workspace.Decompiler.Preferences;
            prefs.ShowTokenAndRvaComments = false;
            var workItemToken = TypeToken(assembly, "DnSpy.SampleLibrary.WorkItem");
            var defaults = workspace.Decompiler.Decompile(assembly, workItemToken, DecompilerLanguage.CSharp);
            Assert.True(defaults.Success, defaults.Error);
            Assert.Contains("DateTime CreatedAt", defaults.Text);
            Assert.DoesNotContain("System.DateTime CreatedAt", defaults.Text);

            prefs.FullyQualifyAllTypes = true;
            var all = workspace.Decompiler.Decompile(assembly, workItemToken, DecompilerLanguage.CSharp);
            Assert.True(all.Success, all.Error);
            Assert.NotEqual(defaults.Text, all.Text);
            Assert.Contains("System.DateTime CreatedAt", all.Text);
            Assert.Contains("DnSpy.SampleLibrary.Priority Priority", all.Text);
            Assert.Contains("System.Collections.Generic.List<string>", all.Text);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void CSharpInsertParenthesesForReadability_ChangesOptionalButKeepsRequiredParens()
    {
        using var fixture = new SyntheticFixture();
        var prefs = fixture.Workspace.Decompiler.Preferences;
        prefs.ShowTokenAndRvaComments = false;
        Assert.True(prefs.InsertParenthesesForReadability);

        var readable = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.ConsumerToken, DecompilerLanguage.CSharp);
        Assert.True(readable.Success, readable.Error);
        Assert.Contains("a & (b + c)", readable.Text);
        Assert.Contains("(a + b) * c", readable.Text);

        prefs.InsertParenthesesForReadability = false;
        var minimal = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.ConsumerToken, DecompilerLanguage.CSharp);
        Assert.True(minimal.Success, minimal.Error);
        Assert.NotEqual(readable.Text, minimal.Text);
        Assert.Contains("a & b + c", minimal.Text);
        Assert.DoesNotContain("a & (b + c)", minimal.Text);
        Assert.Contains("(a + b) * c", minimal.Text);
    }

    [Fact]
    public void CSharpHexadecimalNumbers_ChangesIntegerLiteralsSafely()
    {
        using var fixture = new SyntheticFixture();
        var prefs = fixture.Workspace.Decompiler.Preferences;
        prefs.ShowTokenAndRvaComments = false;
        Assert.False(prefs.HexadecimalNumbers);

        var decimalText = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.ConsumerToken, DecompilerLanguage.CSharp);
        Assert.True(decimalText.Success, decimalText.Error);
        Assert.Contains("1234", decimalText.Text);
        Assert.Contains("-100", decimalText.Text);
        Assert.DoesNotContain("0x4D2", decimalText.Text);

        prefs.HexadecimalNumbers = true;
        var hexText = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.ConsumerToken, DecompilerLanguage.CSharp);
        Assert.True(hexText.Success, hexText.Error);
        Assert.NotEqual(decimalText.Text, hexText.Text);
        Assert.Contains("0x4D2", hexText.Text);
        Assert.Contains("-0x64", hexText.Text);
        Assert.DoesNotContain("1234", hexText.Text);
    }

    [Fact]
    public void CSharpForceShowAllMembers_ShowsCompilerGeneratedMembers()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var prefs = workspace.Decompiler.Preferences;
            prefs.ShowTokenAndRvaComments = false;
            Assert.False(prefs.ForceShowAllMembers);
            var token = TypeToken(assembly, "DnSpy.SampleLibrary.TaskBoard");
            var normal = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
            Assert.True(normal.Success, normal.Error);
            Assert.DoesNotContain("IAsyncStateMachine", normal.Text);

            prefs.ForceShowAllMembers = true;
            var allMembers = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
            Assert.True(allMembers.Success, allMembers.Error);
            Assert.NotEqual(normal.Text, allMembers.Text);
            Assert.Contains("IAsyncStateMachine", allMembers.Text);
            Assert.Contains("_003CImportAsync_003Ed__", allMembers.Text);
        }
        finally
        {
            workspace.Dispose();
        }
    }

    [Fact]
    public void CSharpSourceCodeOrderAndDecompilationOrder_ChangeOutput()
    {
        var (workspace, assembly) = LoadSample();
        try
        {
            var prefs = workspace.Decompiler.Preferences;
            prefs.ShowTokenAndRvaComments = false;
            Assert.True(prefs.UseSourceCodeOrder);
            var workItemToken = TypeToken(assembly, "DnSpy.SampleLibrary.WorkItem");
            var sourceOrder = workspace.Decompiler.Decompile(assembly, workItemToken, DecompilerLanguage.CSharp);
            Assert.True(sourceOrder.Success, sourceOrder.Error);
            Assert.True(
                sourceOrder.Text.IndexOf("public int Id", StringComparison.Ordinal) <
                sourceOrder.Text.IndexOf("public WorkItem(", StringComparison.Ordinal),
                "Source-code order should put properties before constructors when their tokens come first.");

            prefs.UseSourceCodeOrder = false;
            var grouped = workspace.Decompiler.Decompile(assembly, workItemToken, DecompilerLanguage.CSharp);
            Assert.True(grouped.Success, grouped.Error);
            Assert.NotEqual(sourceOrder.Text, grouped.Text);
            Assert.True(
                grouped.Text.IndexOf("public WorkItem(", StringComparison.Ordinal) <
                grouped.Text.IndexOf("public int Id", StringComparison.Ordinal),
                "Default decompilation order should put methods before properties.");

            var repoToken = TypeToken(assembly, "DnSpy.SampleLibrary.InMemoryTaskRepository");
            var methodsFirst = workspace.Decompiler.Decompile(assembly, repoToken, DecompilerLanguage.CSharp);
            Assert.True(methodsFirst.Success, methodsFirst.Error);
            Assert.True(
                methodsFirst.Text.IndexOf("GetAllAsync(", StringComparison.Ordinal) <
                methodsFirst.Text.IndexOf("ConcurrentDictionary<int, WorkItem> _items", StringComparison.Ordinal));

            prefs.SetDecompilationOrder([1, 4, 3, 2, 0]);
            var fieldsFirst = workspace.Decompiler.Decompile(assembly, repoToken, DecompilerLanguage.CSharp);
            Assert.True(fieldsFirst.Success, fieldsFirst.Error);
            Assert.NotEqual(methodsFirst.Text, fieldsFirst.Text);
            Assert.True(
                fieldsFirst.Text.IndexOf("ConcurrentDictionary<int, WorkItem> _items", StringComparison.Ordinal) <
                fieldsFirst.Text.IndexOf("GetAllAsync(", StringComparison.Ordinal));
        }
        finally
        {
            workspace.Dispose();
        }
    }

    private static (AssemblyWorkspace Workspace, LoadedAssembly Assembly) LoadSample()
    {
        var workspace = new AssemblyWorkspace();
        var assembly = workspace.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { LoadSymbols = false });
        return (workspace, assembly);
    }
}
