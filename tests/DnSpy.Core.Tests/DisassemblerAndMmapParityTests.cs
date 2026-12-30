using DnSpy.Core;
using Xunit;

namespace DnSpy.Core.Tests;

public sealed class DisassemblerAndMmapParityTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

    [Fact]
    public void AssemblyWorkspace_HonorsUseMemoryMappedIOOption()
    {
        var mapped = new AssemblyWorkspace();
        var inMemory = new AssemblyWorkspace();
        try
        {
            var a = mapped.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { UseMemoryMappedIO = true, LoadSymbols = false });
            var b = inMemory.LoadAssembly(SampleAssemblyPath, new AssemblyLoadOptions { UseMemoryMappedIO = false, LoadSymbols = false });
            Assert.True(a.LoadedWithMemoryMappedIO);
            Assert.False(b.LoadedWithMemoryMappedIO);
            Assert.Equal(a.Module.Name, b.Module.Name);
            Assert.Equal(a.Assembly!.FullName, b.Assembly!.FullName);
            var token = a.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.Token;
            Assert.Contains("class TaskBoard", mapped.Decompiler.Decompile(a, token, DecompilerLanguage.CSharp).Text);
            Assert.Contains("class TaskBoard", inMemory.Decompiler.Decompile(b, token, DecompilerLanguage.CSharp).Text);
        }
        finally
        {
            mapped.Dispose();
            inMemory.Dispose();
        }
    }

    [Fact]
    public void DisassemblerSettings_FullMasmNasmGasOptionsMapToIcedAndPreview()
    {
        byte[] code = { 0x55, 0x48, 0x89, 0xE5, 0xB8, 0x01, 0x00, 0x00, 0x00, 0xC3 };
        var settings = new DisassemblerSettings();
        var lines = X86DisassemblyFormatter.Decode(code, 0x1000, is64Bit: true, settings);
        Assert.Equal(4, lines.Count);
        Assert.Contains("push", lines[0].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("rbp", lines[1].Text, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ret", lines[3].Text, StringComparison.OrdinalIgnoreCase);

        settings.SyntaxStyle = DisassemblySyntaxStyle.Masm;
        settings.Masm.UppercaseMnemonics = true;
        settings.Masm.SpaceAfterOperandSeparator = true;
        lines = X86DisassemblyFormatter.Decode(code, 0x1000, true, settings);
        Assert.StartsWith("PUSH", lines[0].Text, StringComparison.Ordinal);
        Assert.Contains("mov", lines[1].Text, StringComparison.OrdinalIgnoreCase);

        settings.Masm.UppercaseAll = true;
        settings.ShowILCode = true;
        var sample = DisassemblyPreviewFormatter.FormatSample(settings);
        Assert.Contains("LOC_1000:", sample);
        Assert.Contains("LDLOc.0", sample, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("MOV", sample);

        settings.SyntaxStyle = DisassemblySyntaxStyle.Gas;
        settings.Gas.GasNakedRegisters = true;
        settings.Gas.UppercaseMnemonics = true;
        var gasSample = DisassemblyPreviewFormatter.FormatSample(settings);
        Assert.Contains("MOVL", gasSample);
        Assert.DoesNotContain("%eax", gasSample);

        settings.SyntaxStyle = DisassemblySyntaxStyle.Nasm;
        settings.Nasm.HexPrefix = "0x";
        settings.Nasm.UppercaseRegisters = true;
        var nasmSample = DisassemblyPreviewFormatter.FormatSample(settings);
        Assert.Contains("EAX", nasmSample);

        settings.ShowInstructionAddress = false;
        settings.ShowInstructionBytes = false;
        settings.ShowILCode = false;
        settings.AddLabels = false;
        var bare = DisassemblyPreviewFormatter.FormatSample(settings);
        Assert.DoesNotContain("loc_1000", bare);
        Assert.DoesNotContain("ldloc.0", bare);
        Assert.DoesNotContain("8B 45 F8", bare);

        var clone = settings.Clone();
        settings.Masm.UppercasePrefixes = true;
        settings.Gas.GasShowMnemonicSizeSuffix = true;
        Assert.False(clone.Masm.UppercasePrefixes);
        Assert.False(clone.Gas.GasShowMnemonicSizeSuffix);

        var normalized = new DisassemblerSettings
        {
            Masm = new DisassemblyCodeStyleSettings { FirstOperandCharIndex = 999, HexDigitGroupSize = -3, NumberBase = (DisassemblyNumberBase)99 },
        };
        normalized.Normalize();
        Assert.Equal(100, normalized.Masm.FirstOperandCharIndex);
        Assert.Equal(0, normalized.Masm.HexDigitGroupSize);
        Assert.Equal(DisassemblyNumberBase.Hexadecimal, normalized.Masm.NumberBase);
    }

    [Fact]
    public void DisassemblerSettingsStore_NotifiesAndSnapshots()
    {
        var changed = 0;
        DisassemblerSettings? last = null;
        EventHandler<DisassemblerSettings> handler = (_, s) => { changed++; last = s; };
        DisassemblerSettingsStore.Changed += handler;
        try
        {
            var update = new DisassemblerSettings
            {
                SyntaxStyle = DisassemblySyntaxStyle.Nasm,
                ShowCode = false,
                OpenNewTab = false,
            };
            update.Nasm.UppercaseMnemonics = true;
            DisassemblerSettingsStore.Update(update);
            Assert.Equal(1, changed);
            Assert.Equal(DisassemblySyntaxStyle.Nasm, last!.SyntaxStyle);
            Assert.True(last.Nasm.UppercaseMnemonics);
            Assert.False(last.ShowCode);
            Assert.False(last.OpenNewTab);
            var snapshot = DisassemblerSettingsStore.Current;
            snapshot.Nasm.UppercaseMnemonics = false;
            Assert.True(DisassemblerSettingsStore.Current.Nasm.UppercaseMnemonics);
        }
        finally
        {
            DisassemblerSettingsStore.Changed -= handler;
            DisassemblerSettingsStore.Reset();
        }
    }
}
