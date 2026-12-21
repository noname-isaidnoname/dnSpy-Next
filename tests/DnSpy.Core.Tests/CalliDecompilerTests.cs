using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class CalliDecompilerTests
{
    private static string CreateCalliAssembly(string directory)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "CalliTest.dll");
        var module = new ModuleDefUser("CalliTest") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
        var asm = new AssemblyDefUser("CalliTest");
        asm.Modules.Add(module);
        module.Types.Add(new TypeDefUser("<Module>"));
        var cor = module.CorLibTypes;
        var type = new TypeDefUser("CalliTest", "C", new TypeRefUser(module, "System", "Object", cor.AssemblyRef))
        {
            Attributes = TypeAttributes.Public | TypeAttributes.Abstract | TypeAttributes.Sealed | TypeAttributes.BeforeFieldInit,
        };
        module.Types.Add(type);
        var method = new MethodDefUser(
            "Call",
            MethodSig.CreateStatic(cor.Int32, cor.Int32),
            MethodImplAttributes.IL,
            MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig | MethodAttributes.PinvokeImpl);
        method.Attributes &= ~MethodAttributes.PinvokeImpl;
        type.Methods.Add(method);
        var body = new CilBody();
        body.Instructions.Add(OpCodes.Ldnull.ToInstruction());
        body.Instructions.Add(OpCodes.Ldc_I4_1.ToInstruction());
        body.Instructions.Add(OpCodes.Calli.ToInstruction(MethodSig.CreateStatic(cor.Int32, cor.Int32)));
        body.Instructions.Add(OpCodes.Ret.ToInstruction());
        method.Body = body;
        module.UpdateRowId(method);
        module.Write(path, new ModuleWriterOptions(module) { Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance });
        return path;
    }

    [Fact]
    public void EmitCalliAsInvocationExpression_TogglesPseudoCalliAndFunctionPointerInvocation()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dnspy-calli-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var path = CreateCalliAssembly(dir);
            using var workspace = new AssemblyWorkspace();
            var assembly = workspace.LoadAssembly(path);
            var type = assembly.FindTypeDefByFullName("CalliTest.C")!;
            var token = unchecked((int)type.MDToken.Raw);

            workspace.Decompiler.Preferences.EmitCalliAsInvocationExpression = false;
            var pseudo = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
            Assert.True(pseudo.Success, pseudo.Error);
            Assert.Contains("calli(\"int(int)\"", pseudo.Text);

            workspace.Decompiler.Preferences.EmitCalliAsInvocationExpression = true;
            var invocation = workspace.Decompiler.Decompile(assembly, token, DecompilerLanguage.CSharp);
            Assert.True(invocation.Success, invocation.Error);
            Assert.DoesNotContain("calli(\"", invocation.Text);
            Assert.Contains("delegate*<int, int>", invocation.Text);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
