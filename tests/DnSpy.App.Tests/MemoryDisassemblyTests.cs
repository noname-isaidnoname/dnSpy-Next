using DnSpy.App.ViewModels;
using DnSpy.Core;
using DnSpy.Extension.Debugger;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class MemoryDisassemblyTests
{
    [Fact]
    public void DebuggerDisassemblyRows_HonorGeneralDisplayOptions()
    {
        byte[] code = { 0x55, 0x48, 0x89, 0xE5, 0xB8, 0x01, 0x00, 0x00, 0x00, 0xC3 };
        try
        {
            DisassemblerSettingsStore.Reset();
            var result = NativeDisassembler.Disassemble(code, 0x1000, 8, is64Bit: true);
            Assert.True(result.Success, result.Error);
            var inputs = result.Instructions
                .Select(i => new DisassemblyInput(i.Address, i.Instruction, i.Bytes, i.Symbol, i.Location))
                .ToList();
            var settings = new DisassemblerSettings
            {
                ShowInstructionAddress = true,
                ShowInstructionBytes = true,
                AddLabels = true,
                EmptyLineBetweenBasicBlocks = true,
            };
            var rows = DisassemblyPresentation.Build(inputs, settings)
                .Select(r => new DisassemblyLineViewModel(r))
                .ToList();
            Assert.Contains(rows, r => r.IsLabelRow);
            Assert.All(rows.Where(r => r.IsInstructionRow), r =>
            {
                Assert.True(r.ShowAddress);
                Assert.True(r.ShowBytes);
                Assert.StartsWith("0x", r.AddressText);
                Assert.NotEmpty(r.BytesText);
            });

            settings.ShowInstructionAddress = false;
            settings.ShowInstructionBytes = false;
            settings.AddLabels = false;
            var compact = DisassemblyPresentation.Build(inputs, settings)
                .Select(r => new DisassemblyLineViewModel(r))
                .ToList();
            Assert.DoesNotContain(compact, r => r.IsLabelRow);
            Assert.All(compact.Where(r => r.IsInstructionRow), r =>
            {
                Assert.False(r.ShowAddress);
                Assert.False(r.ShowBytes);
                Assert.Equal("", r.AddressText);
                Assert.Equal("", r.BytesText);
            });
        }
        finally
        {
            DisassemblerSettingsStore.Reset();
        }
    }

    [Fact]
    public void ManagedIlDisassemblyRows_HonorLabelsBlocksAndShowILCode()
    {
        string il = "IL_0000: ldarg.0\nIL_0001: brtrue.s IL_0008\nIL_0003: ldc.i4.0\nIL_0004: ret\nIL_0008: ldc.i4.1\nIL_0009: ret";
        var settings = new DisassemblerSettings
        {
            ShowInstructionAddress = true,
            ShowInstructionBytes = false,
            AddLabels = true,
            EmptyLineBetweenBasicBlocks = true,
            ShowILCode = true,
        };
        var rows = DisassemblyPresentation.BuildManagedIL(il, settings)
            .Select(r => new DisassemblyLineViewModel(r))
            .ToList();
        Assert.Contains(rows, r => r.IsLabelRow && r.LabelText == "IL_0000");
        Assert.Contains(rows, r => r.IsBlankRow);
        Assert.All(rows.Where(r => r.IsLabelRow), r => Assert.False(r.ShowBytes));

        settings.AddLabels = false;
        settings.EmptyLineBetweenBasicBlocks = false;
        var compact = DisassemblyPresentation.BuildManagedIL(il, settings)
            .Select(r => new DisassemblyLineViewModel(r))
            .ToList();
        Assert.DoesNotContain(compact, r => r.IsLabelRow);
        Assert.DoesNotContain(compact, r => r.IsBlankRow);
        Assert.Equal(6, compact.Count(r => r.IsInstructionRow));
        Assert.All(compact.Where(r => r.IsInstructionRow), r => Assert.False(r.InstructionText.StartsWith("IL_", StringComparison.Ordinal), r.InstructionText));
    }
}
