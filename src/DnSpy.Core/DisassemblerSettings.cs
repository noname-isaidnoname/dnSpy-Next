using System.ComponentModel;
using System.Text;

namespace DnSpy.Core;

/// <summary>x86 disassembler syntax style (baseline Masm/Nasm/Gas code styles).</summary>
public enum DisassemblySyntaxStyle
{
    Masm,
    Nasm,
    Gas,
}

/// <summary>
/// Shared disassembler display settings consumed by the settings page, preview formatter and
/// (post-merge) the Debugger disassembly pane. The pane should map
/// <see cref="SyntaxStyle"/> to Iced's FormatterSyntax (Masm/Nasm/Gas) and honor the Show*/
/// flags when rendering address/byte/IL/label rows.
/// </summary>
public sealed class DisassemblerSettings : INotifyPropertyChanged
{
    private DisassemblySyntaxStyle _syntaxStyle = DisassemblySyntaxStyle.Masm;
    private bool _showInstructionAddress = true;
    private bool _showInstructionBytes = true;
    private bool _showILCode = true;
    private bool _emptyLineBetweenBasicBlocks = true;
    private bool _addLabels = true;

    public DisassemblySyntaxStyle SyntaxStyle
    {
        get => _syntaxStyle;
        set { if (_syntaxStyle != value) { _syntaxStyle = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SyntaxStyle))); } }
    }

    public bool ShowInstructionAddress
    {
        get => _showInstructionAddress;
        set { if (_showInstructionAddress != value) { _showInstructionAddress = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowInstructionAddress))); } }
    }

    public bool ShowInstructionBytes
    {
        get => _showInstructionBytes;
        set { if (_showInstructionBytes != value) { _showInstructionBytes = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowInstructionBytes))); } }
    }

    public bool ShowILCode
    {
        get => _showILCode;
        set { if (_showILCode != value) { _showILCode = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowILCode))); } }
    }

    public bool EmptyLineBetweenBasicBlocks
    {
        get => _emptyLineBetweenBasicBlocks;
        set { if (_emptyLineBetweenBasicBlocks != value) { _emptyLineBetweenBasicBlocks = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EmptyLineBetweenBasicBlocks))); } }
    }

    public bool AddLabels
    {
        get => _addLabels;
        set { if (_addLabels != value) { _addLabels = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AddLabels))); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public DisassemblerSettings Clone() => new()
    {
        SyntaxStyle = SyntaxStyle,
        ShowInstructionAddress = ShowInstructionAddress,
        ShowInstructionBytes = ShowInstructionBytes,
        ShowILCode = ShowILCode,
        EmptyLineBetweenBasicBlocks = EmptyLineBetweenBasicBlocks,
        AddLabels = AddLabels,
    };

    public void CopyFrom(DisassemblerSettings? other)
    {
        if (other is null)
            return;
        SyntaxStyle = other.SyntaxStyle;
        ShowInstructionAddress = other.ShowInstructionAddress;
        ShowInstructionBytes = other.ShowInstructionBytes;
        ShowILCode = other.ShowILCode;
        EmptyLineBetweenBasicBlocks = other.EmptyLineBetweenBasicBlocks;
        AddLabels = other.AddLabels;
    }
}

/// <summary>Process-wide shared disassembler settings + change notification for the disassembly pane.</summary>
public static class DisassemblerSettingsStore
{
    private static readonly object Sync = new();
    private static DisassemblerSettings _current = new();

    /// <summary>Current settings snapshot. Consumers must treat this as read-only and use Update to change it.</summary>
    public static DisassemblerSettings Current
    {
        get { lock (Sync) return _current.Clone(); }
    }

    public static event EventHandler<DisassemblerSettings>? Changed;

    public static void Update(DisassemblerSettings settings)
    {
        if (settings is null)
            return;
        DisassemblerSettings snapshot;
        lock (Sync)
        {
            _current.CopyFrom(settings);
            snapshot = _current.Clone();
        }
        Changed?.Invoke(null, snapshot);
    }

    public static void Reset()
    {
        Update(new DisassemblerSettings());
    }
}

/// <summary>Formats sample/instruction rows using the selected Masm/Nasm/Gas syntax and display flags.</summary>
public static class DisassemblyPreviewFormatter
{
    /// <summary>Formats one instruction row according to the shared settings.</summary>
    public static string FormatInstruction(DisassemblerSettings settings, ulong address, byte[]? bytes,
        string mnemonic, string operands, string? ilInstruction = null)
        => FormatInstruction(settings, address, bytes, mnemonic, operands, ilInstruction, includeLabel: false, label: null, appendBlockSeparator: false);

    public static string FormatInstruction(DisassemblerSettings settings, ulong address, byte[]? bytes,
        string mnemonic, string operands, string? ilInstruction, bool includeLabel, string? label, bool appendBlockSeparator)
    {
        settings ??= new DisassemblerSettings();
        var sb = new StringBuilder();
        if (includeLabel && settings.AddLabels)
            sb.Append(label ?? $"loc_{address:X8}").Append(':').Append('\n');
        if (settings.ShowInstructionAddress)
            sb.Append(address.ToString("X8")).Append("  ");
        if (settings.ShowInstructionBytes)
        {
            if (bytes is { Length: > 0 })
                sb.Append(string.Join(" ", bytes.Select(b => b.ToString("X2")))).Append("  ");
            else
                sb.Append("-- -- -- --  ");
        }
        sb.Append(FormatOperation(settings.SyntaxStyle, mnemonic, operands));
        if (settings.ShowILCode && !string.IsNullOrWhiteSpace(ilInstruction))
            sb.Append("  // ").Append(ilInstruction);
        if (appendBlockSeparator && settings.EmptyLineBetweenBasicBlocks)
            sb.Append('\n');
        return sb.ToString();
    }

    /// <summary>Converts a simple Intel mnemonic/operand pair into the selected syntax style.</summary>
    public static string FormatOperation(DisassemblySyntaxStyle style, string mnemonic, string operands)
    {
        var op = (operands ?? "").Trim();
        return style switch
        {
            DisassemblySyntaxStyle.Nasm => FormatNasm(mnemonic, op),
            DisassemblySyntaxStyle.Gas => FormatGas(mnemonic, op),
            _ => FormatMasm(mnemonic, op),
        };
    }

    private static string FormatMasm(string mnemonic, string operands)
    {
        // MASM-style explicit size specifiers.
        var formatted = operands.Replace("[rbp-8]", "dword ptr [rbp-8]", StringComparison.OrdinalIgnoreCase)
                                .Replace("[rbp-4]", "dword ptr [rbp-4]", StringComparison.OrdinalIgnoreCase);
        return string.IsNullOrEmpty(formatted) ? mnemonic : $"{mnemonic} {formatted}";
    }

    private static string FormatNasm(string mnemonic, string operands)
    {
        var formatted = operands.Replace("ptr ", "", StringComparison.OrdinalIgnoreCase);
        return string.IsNullOrEmpty(formatted) ? mnemonic : $"{mnemonic} {formatted}";
    }

    private static string FormatGas(string mnemonic, string operands)
    {
        var m = mnemonic.Trim().ToLowerInvariant();
        bool longSuffix = operands.Contains("eax", StringComparison.OrdinalIgnoreCase) ||
                          operands.Contains("rax", StringComparison.OrdinalIgnoreCase) ||
                          operands.Contains("ebx", StringComparison.OrdinalIgnoreCase) ||
                          operands.Contains("ecx", StringComparison.OrdinalIgnoreCase) ||
                          operands.Contains("edx", StringComparison.OrdinalIgnoreCase);
        var gasMnemonic = m switch
        {
            "mov" => longSuffix ? "movl" : "mov",
            "add" => longSuffix ? "addl" : "add",
            "sub" => longSuffix ? "subl" : "sub",
            "push" => "push",
            "pop" => "pop",
            "ret" => "ret",
            "nop" => "nop",
            _ => m,
        };
        if (string.IsNullOrWhiteSpace(operands))
            return gasMnemonic;
        var parts = operands.Split(',', 2, StringSplitOptions.TrimEntries);
        string ConvertOperand(string operand, bool isSource)
        {
            var o = operand.Trim();
            if (o.StartsWith("[rbp-", StringComparison.OrdinalIgnoreCase) && o.EndsWith(']'))
            {
                var disp = o[5..^1];
                return disp.StartsWith('-') ? $"{disp}(%rbp)" : $"-{disp}(%rbp)";
            }
            if (o.Contains('[') && o.EndsWith(']'))
                return o;
            if (o.StartsWith('%'))
                return o;
            if (o.All(c => char.IsDigit(c) || c == '-'))
                return "$" + o;
            if (o.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                return "$" + o;
            return "%" + o;
        }
        if (parts.Length == 2)
            return $"{gasMnemonic} {ConvertOperand(parts[1], true)}, {ConvertOperand(parts[0], false)}";
        return $"{gasMnemonic} {ConvertOperand(parts[0], false)}";
    }

    /// <summary>Renders the live two-instruction preview shown on the Disassembler settings page.</summary>
    public static string FormatSample(DisassemblerSettings settings)
    {
        settings ??= new DisassemblerSettings();
        var first = FormatInstruction(settings, 0x00007FF000001000UL, new byte[] { 0x8B, 0x45, 0xF8 },
            "mov", "eax, [rbp-8]", "ldloc.0", includeLabel: true, label: "loc_1000", appendBlockSeparator: true);
        var second = FormatInstruction(settings, 0x00007FF000001003UL, new byte[] { 0x83, 0xC0, 0x01 },
            "add", "eax, 1", "ldc.i4.1", includeLabel: false, label: null, appendBlockSeparator: false);
        return first + "\n" + second;
    }
}
