using DnSpy.Core;
using DnSpy.Extension.Debugger;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class DisassemblerSettingsConsumerTests
{
    [Fact]
    public void NativeDisassembler_UsesSharedDisassemblerSettingsStore()
    {
        byte[] code = { 0x55, 0x48, 0x89, 0xE5, 0xB8, 0x01, 0x00, 0x00, 0x00, 0xC3 };
        try
        {
            DisassemblerSettingsStore.Reset();
            var baseline = NativeDisassembler.Disassemble(code, 0x1000, 8, is64Bit: true);
            Assert.True(baseline.Success, baseline.Error);
            Assert.Contains("push", baseline.Instructions[0].Instruction, StringComparison.OrdinalIgnoreCase);

            var settings = new DisassemblerSettings { SyntaxStyle = DisassemblySyntaxStyle.Masm };
            settings.Masm.UppercaseMnemonics = true;
            settings.Masm.UppercaseRegisters = true;
            settings.Masm.SpaceAfterOperandSeparator = true;
            settings.Masm.HexSuffix = "h";
            DisassemblerSettingsStore.Update(settings);
            var formatted = NativeDisassembler.Disassemble(code, 0x1000, 8, is64Bit: true);
            Assert.True(formatted.Success, formatted.Error);
            Assert.StartsWith("PUSH", formatted.Instructions[0].Instruction);
            Assert.Contains("RBP", formatted.Instructions[1].Instruction);
            Assert.Contains("RSP", formatted.Instructions[1].Instruction);
            Assert.Contains("MOV", formatted.Instructions[2].Instruction);
            Assert.NotEqual(baseline.Instructions[0].Instruction, formatted.Instructions[0].Instruction);

            var gas = new DisassemblerSettings { SyntaxStyle = DisassemblySyntaxStyle.Gas };
            gas.Gas.GasNakedRegisters = true;
            gas.Gas.UppercaseMnemonics = true;
            DisassemblerSettingsStore.Update(gas);
            var gasResult = NativeDisassembler.Disassemble(code, 0x1000, 8, is64Bit: true);
            Assert.True(gasResult.Success, gasResult.Error);
            Assert.StartsWith("PUSH", gasResult.Instructions[0].Instruction);
            Assert.DoesNotContain("%rbp", gasResult.Instructions[1].Instruction);
        }
        finally
        {
            DisassemblerSettingsStore.Reset();
        }
    }
}
