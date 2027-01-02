using System;
using System.IO;
using System.Linq;
using DnSpy.Cli;
using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class DecompilerBaselineOptionsCoreTests
{
    private sealed class Fixture : IDisposable
    {
        public string Directory { get; }
        public AssemblyWorkspace Workspace { get; }
        public LoadedAssembly Assembly { get; }
        public int OptionsTypeToken { get; }

        public Fixture()
        {
            Directory = Path.Combine(Path.GetTempPath(), "dnspy-baseline-options-" + Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(Directory);
            var path = Path.Combine(Directory, "Options.dll");

            var module = new ModuleDefUser("Options") { Mvid = Guid.NewGuid(), Kind = ModuleKind.Dll };
            var asm = new AssemblyDefUser("Options");
            asm.Modules.Add(module);
            module.Types.Add(new TypeDefUser("<Module>"));
            var cor = module.CorLibTypes;
            var objectRef = new TypeRefUser(module, "System", "Object", cor.AssemblyRef);
            var options = new TypeDefUser("", "Options", objectRef)
            {
                Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
            };
            module.Types.Add(options);

            // static void CatchIt() { try { } catch (System.Exception) { } }
            var exRef = new TypeRefUser(module, "System", "Exception", cor.AssemblyRef);
            var catchMethod = new MethodDefUser("CatchIt", MethodSig.CreateStatic(cor.Void),
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) { Body = new CilBody() };
            var tryStart = Instruction.Create(OpCodes.Nop);
            var handlerStart = Instruction.Create(OpCodes.Pop);
            var ret = Instruction.Create(OpCodes.Ret);
            var leave = Instruction.Create(OpCodes.Leave_S, ret);
            var handlerLeave = Instruction.Create(OpCodes.Leave_S, ret);
            catchMethod.Body.Instructions.Add(tryStart);
            catchMethod.Body.Instructions.Add(leave);
            catchMethod.Body.Instructions.Add(handlerStart);
            catchMethod.Body.Instructions.Add(handlerLeave);
            catchMethod.Body.Instructions.Add(ret);
            catchMethod.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
            {
                TryStart = tryStart,
                TryEnd = handlerStart,
                HandlerStart = handlerStart,
                HandlerEnd = ret,
                CatchType = exRef,
            });
            options.Methods.Add(catchMethod);

            // static string LongString() => "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ012345";
            var longString = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ012345";
            var stringMethod = new MethodDefUser("LongString", MethodSig.CreateStatic(cor.String),
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) { Body = new CilBody() };
            stringMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ldstr, longString));
            stringMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            options.Methods.Add(stringMethod);

            // static int ArrayInit() { int[] a = new int[5] { 1, 2, 3, 4, 5 }; return a.Length; }
            var arrayMethod = new MethodDefUser("ArrayInit", MethodSig.CreateStatic(cor.Int32),
                MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig) { Body = new CilBody() };
            var arrayLocal = new Local(new SZArraySig(cor.Int32));
            arrayMethod.Body.Variables.Add(arrayLocal);
            arrayMethod.Body.InitLocals = true;
            arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, 5));
            arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Newarr, cor.Int32));
            for (var i = 0; i < 5; i++)
            {
                arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Dup));
                arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, i));
                arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4, i + 1));
                arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Stelem_I4));
            }
            arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Stloc, arrayLocal));
            arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ldloc, arrayLocal));
            arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ldlen));
            arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Conv_I4));
            arrayMethod.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));
            options.Methods.Add(arrayMethod);

            module.Write(path, new ModuleWriterOptions(module));
            Workspace = new AssemblyWorkspace();
            Assembly = Workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
            OptionsTypeToken = Assembly.FindTypeNode("Options")!.Token;
        }

        public void Dispose()
        {
            Workspace.Dispose();
            try { System.IO.Directory.Delete(Directory, recursive: true); } catch { }
        }
    }

    [Fact]
    public void AlwaysGenerateExceptionVariable_AddsTypedCatchVariable()
    {
        using var fixture = new Fixture();
        var prefs = fixture.Workspace.Decompiler.Preferences;
        prefs.ShowTokenAndRvaComments = false;
        prefs.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject = false;
        var without = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.OptionsTypeToken, DecompilerLanguage.CSharp);
        Assert.True(without.Success, without.Error);
        Assert.DoesNotContain("catch (Exception ex)", without.Text);

        prefs.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject = true;
        var with = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.OptionsTypeToken, DecompilerLanguage.CSharp);
        Assert.True(with.Success, with.Error);
        Assert.Contains("catch (Exception ex)", with.Text);
    }

    [Fact]
    public void MaxStringLength_TruncatesCSharpAndILStringLiterals()
    {
        using var fixture = new Fixture();
        var prefs = fixture.Workspace.Decompiler.Preferences;
        prefs.ShowTokenAndRvaComments = false;
        prefs.ILShowILComments = false;
        const string longString = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ012345";
        var defaults = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.OptionsTypeToken, DecompilerLanguage.CSharp);
        Assert.True(defaults.Success, defaults.Error);
        Assert.Contains(longString, defaults.Text);

        prefs.MaxStringLength = 8;
        var truncated = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.OptionsTypeToken, DecompilerLanguage.CSharp);
        Assert.True(truncated.Success, truncated.Error);
        Assert.Contains("01234567[...string is too long...]", truncated.Text);
        Assert.DoesNotContain(longString, truncated.Text);

        var ilDefault = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.OptionsTypeToken, DecompilerLanguage.IL);
        Assert.True(ilDefault.Success, ilDefault.Error);
        Assert.Contains(longString, ilDefault.Text);
        prefs.ILMaxStringLength = 8;
        var ilTruncated = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.OptionsTypeToken, DecompilerLanguage.IL);
        Assert.True(ilTruncated.Success, ilTruncated.Error);
        Assert.Contains("01234567[...string is too long...]", ilTruncated.Text);
        Assert.DoesNotContain(longString, ilTruncated.Text);
    }

    [Fact]
    public void CliLegacyFlagsMapAllNewBaselineOptions()
    {
        var options = new List<(string Key, string Value)>();
        LegacyDecompilerOptions.Resolve(DecompilerLanguage.CSharp, new[]
        {
            ("obj-inits", "false"),
            ("inc-dec", "false"),
            ("make-assign-expr", "false"),
            ("always-create-ex-var", "true"),
            ("remove-new-delegate-class", "false"),
            ("max-array-elems", "17"),
            ("max-string-length", "23"),
        }, options);
        Assert.Contains((nameof(DecompilerPreferences.ObjectOrCollectionInitializers), "false"), options);
        Assert.Contains((nameof(DecompilerPreferences.IntroduceIncrementAndDecrement), "false"), options);
        Assert.Contains((nameof(DecompilerPreferences.MakeAssignmentExpressions), "false"), options);
        Assert.Contains((nameof(DecompilerPreferences.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject), "true"), options);
        Assert.Contains((nameof(DecompilerPreferences.RemoveNewDelegateClass), "false"), options);
        Assert.Contains((nameof(DecompilerPreferences.MaxArrayElements), "17"), options);
        Assert.Contains((nameof(DecompilerPreferences.MaxStringLength), "23"), options);

        var ilOptions = new List<(string Key, string Value)>();
        LegacyDecompilerOptions.Resolve(DecompilerLanguage.IL, new[] { ("max-string-length", "31") }, ilOptions);
        Assert.Contains((nameof(DecompilerPreferences.ILMaxStringLength), "31"), ilOptions);
    }

    [Fact]
    public void MaxArrayElements_DecomposesLongArrayInitializerIntoAssignments()
    {
        using var fixture = new Fixture();
        var prefs = fixture.Workspace.Decompiler.Preferences;
        prefs.ShowTokenAndRvaComments = false;
        prefs.MaxArrayElements = 10000;
        var defaults = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.OptionsTypeToken, DecompilerLanguage.CSharp);
        Assert.True(defaults.Success, defaults.Error);
        Assert.Contains("new int[5]", defaults.Text);
        Assert.Contains("1, 2, 3, 4, 5", defaults.Text);

        prefs.MaxArrayElements = 2;
        var decomposed = fixture.Workspace.Decompiler.Decompile(fixture.Assembly, fixture.OptionsTypeToken, DecompilerLanguage.CSharp);
        Assert.True(decomposed.Success, decomposed.Error);
        Assert.Contains("new int[5]", decomposed.Text);
        Assert.DoesNotContain("1, 2, 3, 4, 5", decomposed.Text);
        Assert.Contains("[0] = 1;", decomposed.Text);
        Assert.Contains("[4] = 5;", decomposed.Text);
    }

    [Fact]
    public void CliLegacyFlagsCoverEveryBaselineDecompilerOption()
    {
        var csharpFlags = new (string Flag, string Value)[]
        {
            ("anon-methods", "false"),
            ("expr-trees", "false"),
            ("yield", "false"),
            ("async", "false"),
            ("auto-props", "false"),
            ("auto-events", "false"),
            ("using-stmt", "false"),
            ("foreach-stmt", "false"),
            ("lock-stmt", "false"),
            ("switch-string", "false"),
            ("using-decl", "false"),
            ("query-expr", "false"),
            ("ambig-full-names", "false"),
            ("full-names", "true"),
            ("use-debug-syms", "false"),
            ("obj-inits", "false"),
            ("xml-doc", "false"),
            ("remove-emtpy-ctors", "false"),
            ("inc-dec", "false"),
            ("make-assign-expr", "false"),
            ("always-create-ex-var", "true"),
            ("tokens", "false"),
            ("sort-members", "true"),
            ("show-all", "true"),
            ("system-first", "false"),
            ("sort-custom-attrs", "true"),
            ("src-order", "false"),
            ("field-initializers", "false"),
            ("one-ca-per-line", "false"),
            ("internal-modifier-type", "false"),
            ("private-modifier-member", "false"),
            ("remove-new-delegate-class", "false"),
            ("hex", "true"),
            ("emit-calli-as-invoke", "true"),
            ("insert-parentheses-for-readability", "false"),
        };
        var writableProperties = typeof(DecompilerPreferences)
            .GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
            .Where(p => p.CanWrite)
            .Select(p => p.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (flag, value) in csharpFlags)
        {
            var mapped = new List<(string Key, string Value)>();
            LegacyDecompilerOptions.Resolve(DecompilerLanguage.CSharp, new[] { (flag, value) }, mapped);
            var entry = Assert.Single(mapped);
            Assert.True(writableProperties.Contains(entry.Key), $"Flag --{flag} mapped to unknown preference {entry.Key}");
            Assert.Equal(value, entry.Value);

            var negatedArgs = new[] { "--no-" + flag };
            var index = 0;
            Assert.True(LegacyDecompilerOptions.TryParseArgument(negatedArgs, ref index, negatedArgs[0], null, out var negatedParsed));
            Assert.Equal(flag, negatedParsed.Name);
            Assert.Equal("false", negatedParsed.Value);
            var negated = new List<(string Key, string Value)>();
            LegacyDecompilerOptions.Resolve(DecompilerLanguage.CSharp, new[] { negatedParsed }, negated);
            Assert.Equal("false", Assert.Single(negated).Value);
        }
        foreach (var (flag, value, expected) in new[]
        {
            ("member-order", "pmef t".Replace(" ", ""), "member-order"),
            ("max-array-elems", "12", nameof(DecompilerPreferences.MaxArrayElements)),
            ("max-string-length", "34", nameof(DecompilerPreferences.MaxStringLength)),
        })
        {
            var mapped = new List<(string Key, string Value)>();
            LegacyDecompilerOptions.Resolve(DecompilerLanguage.CSharp, new[] { (flag, value) }, mapped);
            Assert.Equal(expected, Assert.Single(mapped).Key);
        }

        var ilFlags = new (string Flag, string Value)[]
        {
            ("comments", "false"),
            ("xml-doc", "false"),
            ("tokens", "false"),
            ("sort-members", "true"),
            ("hex", "true"),
            ("bytes", "false"),
            ("pdb-info", "false"),
        };
        foreach (var (flag, value) in ilFlags)
        {
            var mapped = new List<(string Key, string Value)>();
            LegacyDecompilerOptions.Resolve(DecompilerLanguage.IL, new[] { (flag, value) }, mapped);
            Assert.NotEmpty(mapped);
            Assert.All(mapped, entry => Assert.True(writableProperties.Contains(entry.Key), $"IL flag --{flag} mapped to unknown preference {entry.Key}"));
        }
        var ilMaxString = new List<(string Key, string Value)>();
        LegacyDecompilerOptions.Resolve(DecompilerLanguage.IL, new[] { ("max-string-length", "77") }, ilMaxString);
        Assert.Equal(nameof(DecompilerPreferences.ILMaxStringLength), Assert.Single(ilMaxString).Key);
    }
}
