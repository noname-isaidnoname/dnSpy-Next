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

    [Fact]
    public void DisassemblyPresentation_BuildHonorsDisplayOptions()
    {
        byte[] code = { 0x55, 0x48, 0x89, 0xE5, 0xB8, 0x01, 0x00, 0x00, 0x00, 0xC3 };
        try
        {
            DisassemblerSettingsStore.Reset();
            var result = NativeDisassembler.Disassemble(code, 0x1000, 8, is64Bit: true);
            Assert.True(result.Success, result.Error);
            var inputs = result.Instructions
                .Select(i => new DisassemblyInput(i.Address, i.Instruction, i.Bytes, i.Symbol, i.Location))
                .ToArray();
            var settings = new DisassemblerSettings
            {
                ShowInstructionAddress = true,
                ShowInstructionBytes = true,
                AddLabels = true,
                EmptyLineBetweenBasicBlocks = true,
                ShowILCode = true,
            };

            var rows = DisassemblyPresentation.Build(inputs, settings);
            var instructionRows = rows.Where(r => r.Kind == DisassemblyRowKind.Instruction).ToList();
            Assert.Equal(inputs.Length, instructionRows.Count);
            Assert.All(instructionRows, r =>
            {
                Assert.StartsWith("0x", r.AddressText);
                Assert.NotEmpty(r.BytesText);
                Assert.True(r.ShowAddressColumn);
                Assert.True(r.ShowBytesColumn);
            });
            Assert.Contains(rows, r => r.Kind == DisassemblyRowKind.Label && r.LabelText.StartsWith("loc_", StringComparison.Ordinal));
            // The ret instruction ends a block; if further instructions existed a Blank row separates them.
            Assert.True(DisassemblyPresentation.IsBasicBlockTerminator("ret"));
            Assert.True(DisassemblyPresentation.IsBasicBlockTerminator("jne 0x1000"));

            settings.ShowInstructionAddress = false;
            settings.ShowInstructionBytes = false;
            settings.AddLabels = false;
            settings.ShowILCode = false;
            var compact = DisassemblyPresentation.Build(inputs, settings);
            Assert.DoesNotContain(compact, r => r.Kind == DisassemblyRowKind.Label);
            Assert.All(compact.Where(r => r.Kind == DisassemblyRowKind.Instruction), r =>
            {
                Assert.Equal("", r.AddressText);
                Assert.Equal("", r.BytesText);
                Assert.False(r.ShowAddressColumn);
                Assert.False(r.ShowBytesColumn);
                Assert.Equal(r.InstructionText, r.DisplayText);
            });

            // IL comments on native rows are emitted only when Show IL code is enabled.
            var withIl = new[] { new DisassemblyInput(0x1000, "mov eax, 1", new byte[] { 0xB8, 1, 0, 0, 0 }, IlInstruction: "ldc.i4.1") };
            var ilOn = DisassemblyPresentation.Build(withIl, new DisassemblerSettings { ShowILCode = true });
            Assert.Contains("// ldc.i4.1", ilOn.Last().InstructionText);
            var ilOff = DisassemblyPresentation.Build(withIl, new DisassemblerSettings { ShowILCode = false });
            Assert.DoesNotContain("// ldc.i4.1", ilOff.Last().InstructionText);
        }
        finally
        {
            DisassemblerSettingsStore.Reset();
        }
    }

    [Fact]
    public void DisassemblyPresentation_BuildManagedIlHonorsLabelsAndBlockSeparators()
    {
        string il = "IL_0000: ldarg.0\nIL_0001: brtrue.s IL_0008\nIL_0003: ldc.i4.0\nIL_0004: ret\nIL_0008: ldc.i4.1\nIL_0009: ret";
        var settings = new DisassemblerSettings
        {
            AddLabels = true,
            EmptyLineBetweenBasicBlocks = true,
            ShowInstructionAddress = false,
            ShowInstructionBytes = false,
        };
        var rows = DisassemblyPresentation.BuildManagedIL(il, settings);
        Assert.Contains(rows, r => r.Kind == DisassemblyRowKind.Label && r.LabelText == "IL_0000");
        Assert.Contains(rows, r => r.Kind == DisassemblyRowKind.Blank);
        Assert.DoesNotContain(rows.Where(r => r.Kind == DisassemblyRowKind.Instruction), r => r.InstructionText.StartsWith("IL_", StringComparison.Ordinal));

        settings.AddLabels = false;
        settings.EmptyLineBetweenBasicBlocks = false;
        var compact = DisassemblyPresentation.BuildManagedIL(il, settings);
        Assert.DoesNotContain(compact, r => r.Kind == DisassemblyRowKind.Label);
        Assert.DoesNotContain(compact, r => r.Kind == DisassemblyRowKind.Blank);
        Assert.Equal(6, compact.Count(r => r.Kind == DisassemblyRowKind.Instruction));
    }
}
