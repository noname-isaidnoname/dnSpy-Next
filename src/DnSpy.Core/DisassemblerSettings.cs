using System.ComponentModel;
using System.Text;
using Iced.Intel;

namespace DnSpy.Core;

/// <summary>x86 disassembler syntax style (baseline Masm/Nasm/Gas code styles).</summary>
public enum DisassemblySyntaxStyle
{
    Masm,
    Nasm,
    Gas,
}

public enum DisassemblyNumberBase
{
    Hexadecimal,
    Decimal,
    Octal,
    Binary,
}

public enum DisassemblyMemorySizeOptions
{
    Default,
    Always,
    Minimum,
    Never,
}

/// <summary>
/// Full per-syntax x86 formatter options matching dnSpy's Masm/Nasm/Gas code style pages.
/// </summary>
public sealed class DisassemblyCodeStyleSettings : INotifyPropertyChanged
{
    private bool _uppercasePrefixes;
    private bool _uppercaseMnemonics;
    private bool _uppercaseRegisters;
    private bool _uppercaseKeywords;
    private bool _uppercaseDecorators;
    private bool _uppercaseAll;
    private int _firstOperandCharIndex = 8;
    private int _tabSize;
    private bool _spaceAfterOperandSeparator = true;
    private bool _spaceAfterMemoryBracket;
    private bool _spaceBetweenMemoryAddOperators;
    private bool _spaceBetweenMemoryMulOperators;
    private bool _scaleBeforeIndex;
    private bool _alwaysShowScale;
    private bool _alwaysShowSegmentRegister;
    private bool _showZeroDisplacements;
    private string _hexPrefix = "";
    private string _hexSuffix = "";
    private int _hexDigitGroupSize = 4;
    private string _decimalPrefix = "";
    private string _decimalSuffix = "";
    private int _decimalDigitGroupSize = 3;
    private string _octalPrefix = "";
    private string _octalSuffix = "";
    private int _octalDigitGroupSize = 4;
    private string _binaryPrefix = "";
    private string _binarySuffix = "";
    private int _binaryDigitGroupSize = 4;
    private string _digitSeparator = "";
    private bool _leadingZeroes;
    private bool _uppercaseHex = true;
    private bool _smallHexNumbersInDecimal = true;
    private bool _addLeadingZeroToHexNumbers = true;
    private DisassemblyNumberBase _numberBase = DisassemblyNumberBase.Hexadecimal;
    private bool _branchLeadingZeroes;
    private bool _signedImmediateOperands;
    private bool _signedMemoryDisplacements = true;
    private bool _displacementLeadingZeroes;
    private DisassemblyMemorySizeOptions _memorySizeOptions = DisassemblyMemorySizeOptions.Minimum;
    private bool _ripRelativeAddresses;
    private bool _showBranchSize = true;
    private bool _usePseudoOps = true;
    private bool _showSymbolAddress = true;
    private bool _gasNakedRegisters;
    private bool _gasShowMnemonicSizeSuffix;
    private bool _gasSpaceAfterMemoryOperandComma;
    private bool _masmAddDsPrefix32 = true;
    private bool _masmSymbolDisplInBrackets = true;
    private bool _masmDisplInBrackets = true;
    private bool _nasmShowSignExtendedImmediateSize;

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public bool UppercasePrefixes { get => _uppercasePrefixes; set => Set(ref _uppercasePrefixes, value, nameof(UppercasePrefixes)); }
    public bool UppercaseMnemonics { get => _uppercaseMnemonics; set => Set(ref _uppercaseMnemonics, value, nameof(UppercaseMnemonics)); }
    public bool UppercaseRegisters { get => _uppercaseRegisters; set => Set(ref _uppercaseRegisters, value, nameof(UppercaseRegisters)); }
    public bool UppercaseKeywords { get => _uppercaseKeywords; set => Set(ref _uppercaseKeywords, value, nameof(UppercaseKeywords)); }
    public bool UppercaseDecorators { get => _uppercaseDecorators; set => Set(ref _uppercaseDecorators, value, nameof(UppercaseDecorators)); }
    public bool UppercaseAll { get => _uppercaseAll; set => Set(ref _uppercaseAll, value, nameof(UppercaseAll)); }
    public int FirstOperandCharIndex { get => _firstOperandCharIndex; set => Set(ref _firstOperandCharIndex, Math.Clamp(value, 0, 100), nameof(FirstOperandCharIndex)); }
    public int TabSize { get => _tabSize; set => Set(ref _tabSize, Math.Clamp(value, 0, 60), nameof(TabSize)); }
    public bool SpaceAfterOperandSeparator { get => _spaceAfterOperandSeparator; set => Set(ref _spaceAfterOperandSeparator, value, nameof(SpaceAfterOperandSeparator)); }
    public bool SpaceAfterMemoryBracket { get => _spaceAfterMemoryBracket; set => Set(ref _spaceAfterMemoryBracket, value, nameof(SpaceAfterMemoryBracket)); }
    public bool SpaceBetweenMemoryAddOperators { get => _spaceBetweenMemoryAddOperators; set => Set(ref _spaceBetweenMemoryAddOperators, value, nameof(SpaceBetweenMemoryAddOperators)); }
    public bool SpaceBetweenMemoryMulOperators { get => _spaceBetweenMemoryMulOperators; set => Set(ref _spaceBetweenMemoryMulOperators, value, nameof(SpaceBetweenMemoryMulOperators)); }
    public bool ScaleBeforeIndex { get => _scaleBeforeIndex; set => Set(ref _scaleBeforeIndex, value, nameof(ScaleBeforeIndex)); }
    public bool AlwaysShowScale { get => _alwaysShowScale; set => Set(ref _alwaysShowScale, value, nameof(AlwaysShowScale)); }
    public bool AlwaysShowSegmentRegister { get => _alwaysShowSegmentRegister; set => Set(ref _alwaysShowSegmentRegister, value, nameof(AlwaysShowSegmentRegister)); }
    public bool ShowZeroDisplacements { get => _showZeroDisplacements; set => Set(ref _showZeroDisplacements, value, nameof(ShowZeroDisplacements)); }
    public string HexPrefix { get => _hexPrefix; set => Set(ref _hexPrefix, value ?? "", nameof(HexPrefix)); }
    public string HexSuffix { get => _hexSuffix; set => Set(ref _hexSuffix, value ?? "", nameof(HexSuffix)); }
    public int HexDigitGroupSize { get => _hexDigitGroupSize; set => Set(ref _hexDigitGroupSize, Math.Clamp(value, 0, 16), nameof(HexDigitGroupSize)); }
    public string DecimalPrefix { get => _decimalPrefix; set => Set(ref _decimalPrefix, value ?? "", nameof(DecimalPrefix)); }
    public string DecimalSuffix { get => _decimalSuffix; set => Set(ref _decimalSuffix, value ?? "", nameof(DecimalSuffix)); }
    public int DecimalDigitGroupSize { get => _decimalDigitGroupSize; set => Set(ref _decimalDigitGroupSize, Math.Clamp(value, 0, 16), nameof(DecimalDigitGroupSize)); }
    public string OctalPrefix { get => _octalPrefix; set => Set(ref _octalPrefix, value ?? "", nameof(OctalPrefix)); }
    public string OctalSuffix { get => _octalSuffix; set => Set(ref _octalSuffix, value ?? "", nameof(OctalSuffix)); }
    public int OctalDigitGroupSize { get => _octalDigitGroupSize; set => Set(ref _octalDigitGroupSize, Math.Clamp(value, 0, 16), nameof(OctalDigitGroupSize)); }
    public string BinaryPrefix { get => _binaryPrefix; set => Set(ref _binaryPrefix, value ?? "", nameof(BinaryPrefix)); }
    public string BinarySuffix { get => _binarySuffix; set => Set(ref _binarySuffix, value ?? "", nameof(BinarySuffix)); }
    public int BinaryDigitGroupSize { get => _binaryDigitGroupSize; set => Set(ref _binaryDigitGroupSize, Math.Clamp(value, 0, 16), nameof(BinaryDigitGroupSize)); }
    public string DigitSeparator { get => _digitSeparator; set => Set(ref _digitSeparator, value ?? "", nameof(DigitSeparator)); }
    public bool LeadingZeroes { get => _leadingZeroes; set => Set(ref _leadingZeroes, value, nameof(LeadingZeroes)); }
    public bool UppercaseHex { get => _uppercaseHex; set => Set(ref _uppercaseHex, value, nameof(UppercaseHex)); }
    public bool SmallHexNumbersInDecimal { get => _smallHexNumbersInDecimal; set => Set(ref _smallHexNumbersInDecimal, value, nameof(SmallHexNumbersInDecimal)); }
    public bool AddLeadingZeroToHexNumbers { get => _addLeadingZeroToHexNumbers; set => Set(ref _addLeadingZeroToHexNumbers, value, nameof(AddLeadingZeroToHexNumbers)); }
    public DisassemblyNumberBase NumberBase { get => _numberBase; set => Set(ref _numberBase, value, nameof(NumberBase)); }
    public bool BranchLeadingZeroes { get => _branchLeadingZeroes; set => Set(ref _branchLeadingZeroes, value, nameof(BranchLeadingZeroes)); }
    public bool SignedImmediateOperands { get => _signedImmediateOperands; set => Set(ref _signedImmediateOperands, value, nameof(SignedImmediateOperands)); }
    public bool SignedMemoryDisplacements { get => _signedMemoryDisplacements; set => Set(ref _signedMemoryDisplacements, value, nameof(SignedMemoryDisplacements)); }
    public bool DisplacementLeadingZeroes { get => _displacementLeadingZeroes; set => Set(ref _displacementLeadingZeroes, value, nameof(DisplacementLeadingZeroes)); }
    public DisassemblyMemorySizeOptions MemorySizeOptions { get => _memorySizeOptions; set => Set(ref _memorySizeOptions, value, nameof(MemorySizeOptions)); }
    public bool RipRelativeAddresses { get => _ripRelativeAddresses; set => Set(ref _ripRelativeAddresses, value, nameof(RipRelativeAddresses)); }
    public bool ShowBranchSize { get => _showBranchSize; set => Set(ref _showBranchSize, value, nameof(ShowBranchSize)); }
    public bool UsePseudoOps { get => _usePseudoOps; set => Set(ref _usePseudoOps, value, nameof(UsePseudoOps)); }
    public bool ShowSymbolAddress { get => _showSymbolAddress; set => Set(ref _showSymbolAddress, value, nameof(ShowSymbolAddress)); }
    public bool GasNakedRegisters { get => _gasNakedRegisters; set => Set(ref _gasNakedRegisters, value, nameof(GasNakedRegisters)); }
    public bool GasShowMnemonicSizeSuffix { get => _gasShowMnemonicSizeSuffix; set => Set(ref _gasShowMnemonicSizeSuffix, value, nameof(GasShowMnemonicSizeSuffix)); }
    public bool GasSpaceAfterMemoryOperandComma { get => _gasSpaceAfterMemoryOperandComma; set => Set(ref _gasSpaceAfterMemoryOperandComma, value, nameof(GasSpaceAfterMemoryOperandComma)); }
    public bool MasmAddDsPrefix32 { get => _masmAddDsPrefix32; set => Set(ref _masmAddDsPrefix32, value, nameof(MasmAddDsPrefix32)); }
    public bool MasmSymbolDisplInBrackets { get => _masmSymbolDisplInBrackets; set => Set(ref _masmSymbolDisplInBrackets, value, nameof(MasmSymbolDisplInBrackets)); }
    public bool MasmDisplInBrackets { get => _masmDisplInBrackets; set => Set(ref _masmDisplInBrackets, value, nameof(MasmDisplInBrackets)); }
    public bool NasmShowSignExtendedImmediateSize { get => _nasmShowSignExtendedImmediateSize; set => Set(ref _nasmShowSignExtendedImmediateSize, value, nameof(NasmShowSignExtendedImmediateSize)); }

    [System.Text.Json.Serialization.JsonIgnore]
    public int NumberBaseIndex
    {
        get => (int)NumberBase;
        set => NumberBase = value switch
        {
            1 => DisassemblyNumberBase.Decimal,
            2 => DisassemblyNumberBase.Octal,
            3 => DisassemblyNumberBase.Binary,
            _ => DisassemblyNumberBase.Hexadecimal,
        };
    }

    [System.Text.Json.Serialization.JsonIgnore]
    public int MemorySizeOptionsIndex
    {
        get => (int)MemorySizeOptions;
        set => MemorySizeOptions = value switch
        {
            1 => DisassemblyMemorySizeOptions.Always,
            2 => DisassemblyMemorySizeOptions.Minimum,
            3 => DisassemblyMemorySizeOptions.Never,
            _ => DisassemblyMemorySizeOptions.Default,
        };
    }

    public DisassemblyCodeStyleSettings Clone()
    {
        var copy = new DisassemblyCodeStyleSettings();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(DisassemblyCodeStyleSettings? other)
    {
        if (other is null)
            return;
        UppercasePrefixes = other.UppercasePrefixes;
        UppercaseMnemonics = other.UppercaseMnemonics;
        UppercaseRegisters = other.UppercaseRegisters;
        UppercaseKeywords = other.UppercaseKeywords;
        UppercaseDecorators = other.UppercaseDecorators;
        UppercaseAll = other.UppercaseAll;
        FirstOperandCharIndex = other.FirstOperandCharIndex;
        TabSize = other.TabSize;
        SpaceAfterOperandSeparator = other.SpaceAfterOperandSeparator;
        SpaceAfterMemoryBracket = other.SpaceAfterMemoryBracket;
        SpaceBetweenMemoryAddOperators = other.SpaceBetweenMemoryAddOperators;
        SpaceBetweenMemoryMulOperators = other.SpaceBetweenMemoryMulOperators;
        ScaleBeforeIndex = other.ScaleBeforeIndex;
        AlwaysShowScale = other.AlwaysShowScale;
        AlwaysShowSegmentRegister = other.AlwaysShowSegmentRegister;
        ShowZeroDisplacements = other.ShowZeroDisplacements;
        HexPrefix = other.HexPrefix;
        HexSuffix = other.HexSuffix;
        HexDigitGroupSize = other.HexDigitGroupSize;
        DecimalPrefix = other.DecimalPrefix;
        DecimalSuffix = other.DecimalSuffix;
        DecimalDigitGroupSize = other.DecimalDigitGroupSize;
        OctalPrefix = other.OctalPrefix;
        OctalSuffix = other.OctalSuffix;
        OctalDigitGroupSize = other.OctalDigitGroupSize;
        BinaryPrefix = other.BinaryPrefix;
        BinarySuffix = other.BinarySuffix;
        BinaryDigitGroupSize = other.BinaryDigitGroupSize;
        DigitSeparator = other.DigitSeparator;
        LeadingZeroes = other.LeadingZeroes;
        UppercaseHex = other.UppercaseHex;
        SmallHexNumbersInDecimal = other.SmallHexNumbersInDecimal;
        AddLeadingZeroToHexNumbers = other.AddLeadingZeroToHexNumbers;
        NumberBase = other.NumberBase;
        BranchLeadingZeroes = other.BranchLeadingZeroes;
        SignedImmediateOperands = other.SignedImmediateOperands;
        SignedMemoryDisplacements = other.SignedMemoryDisplacements;
        DisplacementLeadingZeroes = other.DisplacementLeadingZeroes;
        MemorySizeOptions = other.MemorySizeOptions;
        RipRelativeAddresses = other.RipRelativeAddresses;
        ShowBranchSize = other.ShowBranchSize;
        UsePseudoOps = other.UsePseudoOps;
        ShowSymbolAddress = other.ShowSymbolAddress;
        GasNakedRegisters = other.GasNakedRegisters;
        GasShowMnemonicSizeSuffix = other.GasShowMnemonicSizeSuffix;
        GasSpaceAfterMemoryOperandComma = other.GasSpaceAfterMemoryOperandComma;
        MasmAddDsPrefix32 = other.MasmAddDsPrefix32;
        MasmSymbolDisplInBrackets = other.MasmSymbolDisplInBrackets;
        MasmDisplInBrackets = other.MasmDisplInBrackets;
        NasmShowSignExtendedImmediateSize = other.NasmShowSignExtendedImmediateSize;
    }

    public static DisassemblyCodeStyleSettings CreateMasmDefaults() => new() { HexSuffix = "h", OctalSuffix = "o", BinarySuffix = "b" };
    public static DisassemblyCodeStyleSettings CreateNasmDefaults() => new() { HexSuffix = "h", OctalSuffix = "o", BinarySuffix = "b" };
    public static DisassemblyCodeStyleSettings CreateGasDefaults() => new() { HexPrefix = "0x", OctalPrefix = "0", BinaryPrefix = "0b" };

    public void Normalize()
    {
        _firstOperandCharIndex = Math.Clamp(_firstOperandCharIndex, 0, 100);
        _tabSize = Math.Clamp(_tabSize, 0, 60);
        _hexPrefix ??= ""; _hexSuffix ??= "";
        _decimalPrefix ??= ""; _decimalSuffix ??= "";
        _octalPrefix ??= ""; _octalSuffix ??= "";
        _binaryPrefix ??= ""; _binarySuffix ??= "";
        _digitSeparator ??= "";
        if (!Enum.IsDefined(_numberBase))
            _numberBase = DisassemblyNumberBase.Hexadecimal;
        if (!Enum.IsDefined(_memorySizeOptions))
            _memorySizeOptions = DisassemblyMemorySizeOptions.Minimum;
    }

    internal FormatterOptions ToIcedFormatterOptions()
    {
        var options = new FormatterOptions
        {
            UppercasePrefixes = UppercasePrefixes,
            UppercaseMnemonics = UppercaseMnemonics,
            UppercaseRegisters = UppercaseRegisters,
            UppercaseKeywords = UppercaseKeywords,
            UppercaseDecorators = UppercaseDecorators,
            UppercaseAll = UppercaseAll,
            FirstOperandCharIndex = FirstOperandCharIndex,
            TabSize = TabSize,
            SpaceAfterOperandSeparator = SpaceAfterOperandSeparator,
            SpaceAfterMemoryBracket = SpaceAfterMemoryBracket,
            SpaceBetweenMemoryAddOperators = SpaceBetweenMemoryAddOperators,
            SpaceBetweenMemoryMulOperators = SpaceBetweenMemoryMulOperators,
            ScaleBeforeIndex = ScaleBeforeIndex,
            AlwaysShowScale = AlwaysShowScale,
            AlwaysShowSegmentRegister = AlwaysShowSegmentRegister,
            ShowZeroDisplacements = ShowZeroDisplacements,
            HexPrefix = HexPrefix,
            HexSuffix = HexSuffix,
            HexDigitGroupSize = HexDigitGroupSize,
            DecimalPrefix = DecimalPrefix,
            DecimalSuffix = DecimalSuffix,
            DecimalDigitGroupSize = DecimalDigitGroupSize,
            OctalPrefix = OctalPrefix,
            OctalSuffix = OctalSuffix,
            OctalDigitGroupSize = OctalDigitGroupSize,
            BinaryPrefix = BinaryPrefix,
            BinarySuffix = BinarySuffix,
            BinaryDigitGroupSize = BinaryDigitGroupSize,
            DigitSeparator = DigitSeparator,
            LeadingZeroes = LeadingZeroes,
            UppercaseHex = UppercaseHex,
            SmallHexNumbersInDecimal = SmallHexNumbersInDecimal,
            AddLeadingZeroToHexNumbers = AddLeadingZeroToHexNumbers,
            NumberBase = NumberBase switch
            {
                DisassemblyNumberBase.Decimal => Iced.Intel.NumberBase.Decimal,
                DisassemblyNumberBase.Octal => Iced.Intel.NumberBase.Octal,
                DisassemblyNumberBase.Binary => Iced.Intel.NumberBase.Binary,
                _ => Iced.Intel.NumberBase.Hexadecimal,
            },
            BranchLeadingZeroes = BranchLeadingZeroes,
            SignedImmediateOperands = SignedImmediateOperands,
            SignedMemoryDisplacements = SignedMemoryDisplacements,
            DisplacementLeadingZeroes = DisplacementLeadingZeroes,
            MemorySizeOptions = MemorySizeOptions switch
            {
                DisassemblyMemorySizeOptions.Always => Iced.Intel.MemorySizeOptions.Always,
                DisassemblyMemorySizeOptions.Never => Iced.Intel.MemorySizeOptions.Never,
                DisassemblyMemorySizeOptions.Default => Iced.Intel.MemorySizeOptions.Default,
                _ => Iced.Intel.MemorySizeOptions.Minimal,
            },
            RipRelativeAddresses = RipRelativeAddresses,
            ShowBranchSize = ShowBranchSize,
            UsePseudoOps = UsePseudoOps,
            ShowSymbolAddress = ShowSymbolAddress,
            GasNakedRegisters = GasNakedRegisters,
            GasShowMnemonicSizeSuffix = GasShowMnemonicSizeSuffix,
            GasSpaceAfterMemoryOperandComma = GasSpaceAfterMemoryOperandComma,
            MasmAddDsPrefix32 = MasmAddDsPrefix32,
            MasmSymbolDisplInBrackets = MasmSymbolDisplInBrackets,
            MasmDisplInBrackets = MasmDisplInBrackets,
            NasmShowSignExtendedImmediateSize = NasmShowSignExtendedImmediateSize,
        };
        return options;
    }
}

/// <summary>
/// Shared disassembler settings consumed by the settings page, preview formatter, debugger
/// disassembly pane and Go To Disassembly. The Masm/Nasm/Gas code style settings map directly
/// to Iced's MasmFormatter/NasmFormatter/GasFormatter options.
/// </summary>
public sealed class DisassemblerSettings : INotifyPropertyChanged
{
    private DisassemblySyntaxStyle _syntaxStyle = DisassemblySyntaxStyle.Masm;
    private bool _showInstructionAddress = true;
    private bool _showInstructionBytes = true;
    private bool _showILCode;
    private bool _showCode = true;
    private bool _emptyLineBetweenBasicBlocks = true;
    private bool _addLabels = true;
    private bool _openNewTab = true;
    private DisassemblyCodeStyleSettings _masm = DisassemblyCodeStyleSettings.CreateMasmDefaults();
    private DisassemblyCodeStyleSettings _nasm = DisassemblyCodeStyleSettings.CreateNasmDefaults();
    private DisassemblyCodeStyleSettings _gas = DisassemblyCodeStyleSettings.CreateGasDefaults();

    public DisassemblySyntaxStyle SyntaxStyle
    {
        get => _syntaxStyle;
        set { if (_syntaxStyle != value) { _syntaxStyle = value; OnChanged(nameof(SyntaxStyle)); OnChanged(nameof(ActiveStyle)); } }
    }

    public bool ShowInstructionAddress { get => _showInstructionAddress; set => Set(ref _showInstructionAddress, value, nameof(ShowInstructionAddress)); }
    public bool ShowInstructionBytes { get => _showInstructionBytes; set => Set(ref _showInstructionBytes, value, nameof(ShowInstructionBytes)); }
    public bool ShowILCode { get => _showILCode; set => Set(ref _showILCode, value, nameof(ShowILCode)); }
    public bool ShowCode { get => _showCode; set => Set(ref _showCode, value, nameof(ShowCode)); }
    public bool EmptyLineBetweenBasicBlocks { get => _emptyLineBetweenBasicBlocks; set => Set(ref _emptyLineBetweenBasicBlocks, value, nameof(EmptyLineBetweenBasicBlocks)); }
    public bool AddLabels { get => _addLabels; set => Set(ref _addLabels, value, nameof(AddLabels)); }
    public bool OpenNewTab { get => _openNewTab; set => Set(ref _openNewTab, value, nameof(OpenNewTab)); }

    public DisassemblyCodeStyleSettings Masm { get => _masm; set => _masm = value ?? DisassemblyCodeStyleSettings.CreateMasmDefaults(); }
    public DisassemblyCodeStyleSettings Nasm { get => _nasm; set => _nasm = value ?? DisassemblyCodeStyleSettings.CreateNasmDefaults(); }
    public DisassemblyCodeStyleSettings Gas { get => _gas; set => _gas = value ?? DisassemblyCodeStyleSettings.CreateGasDefaults(); }

    public DisassemblyCodeStyleSettings ActiveStyle => SyntaxStyle switch
    {
        DisassemblySyntaxStyle.Nasm => Nasm,
        DisassemblySyntaxStyle.Gas => Gas,
        _ => Masm,
    };

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Set<T>(ref T field, T value, string name)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        OnChanged(name);
    }

    private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    public DisassemblerSettings Clone()
    {
        var copy = new DisassemblerSettings();
        copy.CopyFrom(this);
        return copy;
    }

    public void CopyFrom(DisassemblerSettings? other)
    {
        if (other is null)
            return;
        SyntaxStyle = other.SyntaxStyle;
        ShowInstructionAddress = other.ShowInstructionAddress;
        ShowInstructionBytes = other.ShowInstructionBytes;
        ShowILCode = other.ShowILCode;
        ShowCode = other.ShowCode;
        EmptyLineBetweenBasicBlocks = other.EmptyLineBetweenBasicBlocks;
        AddLabels = other.AddLabels;
        OpenNewTab = other.OpenNewTab;
        Masm = other.Masm.Clone();
        Nasm = other.Nasm.Clone();
        Gas = other.Gas.Clone();
    }

    public void Normalize()
    {
        if (!Enum.IsDefined(_syntaxStyle))
            _syntaxStyle = DisassemblySyntaxStyle.Masm;
        (_masm = _masm?.Clone() ?? DisassemblyCodeStyleSettings.CreateMasmDefaults()).Normalize();
        (_nasm = _nasm?.Clone() ?? DisassemblyCodeStyleSettings.CreateNasmDefaults()).Normalize();
        (_gas = _gas?.Clone() ?? DisassemblyCodeStyleSettings.CreateGasDefaults()).Normalize();
    }
}

/// <summary>Process-wide shared disassembler settings + change notification for disassembly consumers.</summary>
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

/// <summary>Formats real Iced instructions with the active Masm/Nasm/Gas code style settings.</summary>
public static class X86DisassemblyFormatter
{
    public static Formatter CreateFormatter(DisassemblySyntaxStyle style, DisassemblyCodeStyleSettings settings)
    {
        settings ??= new DisassemblyCodeStyleSettings();
        var options = settings.ToIcedFormatterOptions();
        return style switch
        {
            DisassemblySyntaxStyle.Nasm => new NasmFormatter(options),
            DisassemblySyntaxStyle.Gas => new GasFormatter(options),
            _ => new MasmFormatter(options),
        };
    }

    public static string FormatInstruction(Instruction instruction, DisassemblySyntaxStyle style, DisassemblyCodeStyleSettings settings)
    {
        var formatter = CreateFormatter(style, settings);
        var output = new StringOutput();
        formatter.Format(in instruction, output);
        return output.ToString();
    }

    public static string FormatInstruction(Instruction instruction, DisassemblerSettings settings)
    {
        settings ??= new DisassemblerSettings();
        return FormatInstruction(instruction, settings.SyntaxStyle, settings.ActiveStyle);
    }

    public static IReadOnlyList<(ulong Address, byte[] Bytes, string Text)> Decode(byte[] bytes, ulong address, bool is64Bit, DisassemblerSettings settings, int maxInstructions = 256)
    {
        settings ??= new DisassemblerSettings();
        var result = new List<(ulong, byte[], string)>();
        if (bytes is null || bytes.Length == 0)
            return result;
        var codeReader = new ByteArrayCodeReader(bytes);
        var decoder = Iced.Intel.Decoder.Create(is64Bit ? 64 : 32, codeReader, address);
        var formatter = CreateFormatter(settings.SyntaxStyle, settings.ActiveStyle);
        while (result.Count < maxInstructions && decoder.IP < address + (ulong)bytes.Length)
        {
            var instruction = decoder.Decode();
            if (instruction.IsInvalid && instruction.Length == 0)
                break;
            int offset = (int)(instruction.IP - address);
            int length = Math.Max(0, Math.Min(instruction.Length, bytes.Length - offset));
            if (length <= 0)
                break;
            var instructionBytes = new byte[length];
            Buffer.BlockCopy(bytes, offset, instructionBytes, 0, length);
            var output = new StringOutput();
            formatter.Format(in instruction, output);
            result.Add((instruction.IP, instructionBytes, output.ToString()));
            if (instruction.IsInvalid)
                break;
        }
        return result;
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
        {
            var labelText = label ?? $"loc_{address:X8}";
            if (settings.ActiveStyle.UppercaseAll)
                labelText = labelText.ToUpperInvariant();
            sb.Append(labelText).Append(':').Append('\n');
        }
        if (settings.ShowInstructionAddress)
            sb.Append(address.ToString(settings.ActiveStyle.UppercaseHex ? "X8" : "x8")).Append("  ");
        if (settings.ShowInstructionBytes)
        {
            if (bytes is { Length: > 0 })
                sb.Append(string.Join(" ", bytes.Select(b => b.ToString(settings.ActiveStyle.UppercaseHex ? "X2" : "x2")))).Append("  ");
            else
                sb.Append("-- -- -- --  ");
        }
        string opText = FormatOperation(settings.SyntaxStyle, mnemonic, operands, settings.ActiveStyle);
        var activeStyle = settings.ActiveStyle;
        if (activeStyle.UppercaseAll)
            opText = opText.ToUpperInvariant();
        else if (activeStyle.UppercaseRegisters)
        {
            foreach (var reg in new[] { "rax", "rbx", "rcx", "rdx", "rsi", "rdi", "rbp", "rsp", "eax", "ebx", "ecx", "edx", "esi", "edi", "ebp", "esp" })
                opText = opText.Replace(reg, reg.ToUpperInvariant(), StringComparison.Ordinal);
        }
        sb.Append(opText);
        if (settings.ShowILCode && !string.IsNullOrWhiteSpace(ilInstruction))
            sb.Append("  // ").Append(ilInstruction);
        if (appendBlockSeparator && settings.EmptyLineBetweenBasicBlocks)
            sb.Append('\n');
        return sb.ToString();
    }

    /// <summary>Converts a simple Intel mnemonic/operand pair into the selected syntax style.</summary>
    public static string FormatOperation(DisassemblySyntaxStyle style, string mnemonic, string operands, DisassemblyCodeStyleSettings? codeStyle = null)
    {
        var op = (operands ?? "").Trim();
        var m = mnemonic ?? "";
        var cs = codeStyle ?? new DisassemblyCodeStyleSettings();
        string ApplyCase(string text, bool upper) => upper ? text.ToUpperInvariant() : text;
        string FormatNumber(string number)
        {
            if (int.TryParse(number, out var value) && cs.SmallHexNumbersInDecimal && value is >= -9 and <= 9)
                return value.ToString();
            if (cs.UppercaseHex)
                number = number.ToUpperInvariant();
            return number;
        }
        if (style == DisassemblySyntaxStyle.Nasm)
        {
            var formatted = op.Replace("ptr ", "", StringComparison.OrdinalIgnoreCase);
            return Join(ApplyCase(m, cs.UppercaseMnemonics), ApplySpace(cs, formatted));
        }
        if (style == DisassemblySyntaxStyle.Gas)
        {
            var lowerMnemonic = m.Trim().ToLowerInvariant();
            bool longSuffix = op.Contains("eax", StringComparison.OrdinalIgnoreCase) ||
                              op.Contains("rax", StringComparison.OrdinalIgnoreCase) ||
                              op.Contains("ebx", StringComparison.OrdinalIgnoreCase) ||
                              op.Contains("ecx", StringComparison.OrdinalIgnoreCase) ||
                              op.Contains("edx", StringComparison.OrdinalIgnoreCase);
            var gasMnemonic = lowerMnemonic switch
            {
                "mov" => longSuffix ? "movl" : "mov",
                "add" => longSuffix ? "addl" : "add",
                "sub" => longSuffix ? "subl" : "sub",
                _ => lowerMnemonic,
            };
            if (cs.GasShowMnemonicSizeSuffix && longSuffix && !gasMnemonic.EndsWith('l') && gasMnemonic is "push" or "pop")
                gasMnemonic += "q";
            if (string.IsNullOrWhiteSpace(op))
                return ApplyCase(gasMnemonic, cs.UppercaseMnemonics);
            var parts = op.Split(',', 2, StringSplitOptions.TrimEntries);
            string ConvertOperand(string operand)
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
                    return cs.GasNakedRegisters ? o[1..] : o;
                if (o.All(c => char.IsDigit(c) || c == '-'))
                    return "$" + FormatNumber(o);
                if (o.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
                    return "$" + FormatNumber(o[2..]);
                return cs.GasNakedRegisters ? o : "%" + o;
            }
            if (parts.Length == 2)
            {
                string operand = cs.SpaceAfterOperandSeparator ? ", " : ",";
                return $"{ApplyCase(gasMnemonic, cs.UppercaseMnemonics)} {ConvertOperand(parts[1])}{operand}{ConvertOperand(parts[0])}";
            }
            return $"{ApplyCase(gasMnemonic, cs.UppercaseMnemonics)} {ConvertOperand(parts[0])}";
        }
        var masm = op.Replace("[rbp-8]", "dword ptr [rbp-8]", StringComparison.OrdinalIgnoreCase)
                     .Replace("[rbp-4]", "dword ptr [rbp-4]", StringComparison.OrdinalIgnoreCase);
        if (!cs.SpaceAfterOperandSeparator && masm.Contains(", ", StringComparison.Ordinal))
            masm = masm.Replace(", ", ",", StringComparison.Ordinal);
        return Join(ApplyCase(m, cs.UppercaseMnemonics), ApplySpace(cs, masm));
    }

    private static string ApplySpace(DisassemblyCodeStyleSettings cs, string text) =>
        cs.SpaceAfterOperandSeparator ? text : text.Replace(", ", ",", StringComparison.Ordinal);

    private static string Join(string mnemonic, string operands) =>
        string.IsNullOrEmpty(operands) ? mnemonic : $"{mnemonic} {operands}";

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

/// <summary>Kind of a row produced by <see cref="DisassemblyPresentation"/>.</summary>
public enum DisassemblyRowKind
{
    Instruction,
    Label,
    Blank,
}

/// <summary>Raw disassembly instruction input for <see cref="DisassemblyPresentation.Build"/>.</summary>
public sealed record DisassemblyInput(
    ulong Address,
    string Instruction,
    byte[]? Bytes = null,
    string? Symbol = null,
    string? Location = null,
    string? IlInstruction = null,
    bool IsManagedIL = false);

/// <summary>One rendered row for a real disassembly pane/list.</summary>
public sealed record DisassemblyRow(
    DisassemblyRowKind Kind,
    string AddressText,
    string BytesText,
    string InstructionText,
    string SymbolText,
    string LabelText,
    string DisplayText,
    bool ShowAddressColumn,
    bool ShowBytesColumn);

/// <summary>
/// Turns real decoded instructions (native or managed IL) into display rows honoring every
/// Disassembler General display option: address/bytes columns, labels, empty lines between basic
/// blocks and optional IL-code comments.
/// </summary>
public static class DisassemblyPresentation
{
    /// <summary>True when the mnemonic ends a basic block so the next instruction starts a new one.</summary>
    public static bool IsBasicBlockTerminator(string? instructionText)
    {
        if (string.IsNullOrWhiteSpace(instructionText))
            return false;
        var text = instructionText.TrimStart();
        int end = 0;
        while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
            end++;
        if (end == 0)
            return false;
        var mnemonic = text[..end].ToLowerInvariant();
        if (mnemonic.StartsWith('j') && mnemonic != "jecxz" && mnemonic != "jrcxz")
            return true;
        return mnemonic is "jecxz" or "jrcxz" or "ret" or "retq" or "retn" or "retf" or "call" or "callq"
            or "loop" or "loope" or "loopne" or "loopz" or "loopnz" or "syscall" or "sysenter" or "int"
            or "int3" or "hlt" or "ud2" or "iret" or "iretd" or "iretq" or "br" or "brtrue" or "brfalse"
            or "switch" or "leave" or "throw" or "endfinally" or "endfilter" or "rethrow" or "tail.";
    }

    private static string FormatAddress(ulong address, DisassemblerSettings settings)
    {
        var style = settings.ActiveStyle;
        if (style.NumberBase != DisassemblyNumberBase.Hexadecimal)
        {
            try
            {
                return address.ToString();
            }
            catch
            {
                // fall through to hex
            }
        }
        return (style.UppercaseHex ? "0x" + address.ToString("X") : "0x" + address.ToString("x"));
    }

    private static string FormatBytes(byte[]? bytes, DisassemblerSettings settings)
    {
        if (bytes is null || bytes.Length == 0)
            return "";
        var upper = settings.ActiveStyle.UppercaseHex;
        var sb = new StringBuilder(bytes.Length * 3);
        for (int i = 0; i < bytes.Length; i++)
        {
            if (i > 0)
                sb.Append(' ');
            sb.Append(bytes[i].ToString(upper ? "X2" : "x2"));
        }
        return sb.ToString();
    }

    private static string ComposeDisplay(string address, string bytes, string instruction, string symbol)
    {
        if (address.Length == 0 && bytes.Length == 0)
            return symbol.Length == 0 ? instruction : instruction + "  " + symbol;
        var sb = new StringBuilder();
        if (address.Length > 0)
            sb.Append(address).Append("  ");
        if (bytes.Length > 0)
            sb.Append(bytes.PadRight(24)).Append("  ");
        sb.Append(instruction);
        if (symbol.Length > 0)
            sb.Append("  ").Append(symbol);
        return sb.ToString();
    }

    /// <summary>Builds display rows for native instructions from a disassembler consumer.</summary>
    public static IReadOnlyList<DisassemblyRow> Build(IEnumerable<DisassemblyInput> instructions, DisassemblerSettings? settings = null)
    {
        settings ??= new DisassemblerSettings();
        var rows = new List<DisassemblyRow>();
        if (instructions is null)
            return rows;
        bool showAddress = settings.ShowInstructionAddress;
        bool showBytes = settings.ShowInstructionBytes;
        bool first = true;
        string? previousInstruction = null;
        foreach (var instruction in instructions)
        {
            if (instruction is null)
                continue;
            if (instruction.IsManagedIL)
            {
                AppendManagedIlRows(rows, instruction, settings);
                first = false;
                continue;
            }
            bool startsBlock = first || IsBasicBlockTerminator(previousInstruction);
            if (!first && startsBlock && settings.EmptyLineBetweenBasicBlocks)
                rows.Add(new DisassemblyRow(DisassemblyRowKind.Blank, "", "", "", "", "", "", showAddress, showBytes));
            if (settings.AddLabels && (startsBlock || !string.IsNullOrWhiteSpace(instruction.Symbol)))
            {
                var label = !string.IsNullOrWhiteSpace(instruction.Symbol)
                    ? instruction.Symbol!
                    : $"loc_{instruction.Address:X}";
                rows.Add(new DisassemblyRow(DisassemblyRowKind.Label, "", "", "", "", label, label + ":", showAddress, showBytes));
            }
            var address = showAddress ? FormatAddress(instruction.Address, settings) : "";
            var bytes = showBytes ? FormatBytes(instruction.Bytes, settings) : "";
            var instructionText = instruction.Instruction ?? "";
            if (settings.ShowILCode && !string.IsNullOrWhiteSpace(instruction.IlInstruction))
                instructionText += "  // " + instruction.IlInstruction;
            var symbol = instruction.Symbol ?? instruction.Location ?? "";
            if (string.IsNullOrWhiteSpace(symbol))
                symbol = "";
            rows.Add(new DisassemblyRow(
                DisassemblyRowKind.Instruction,
                address,
                bytes,
                instructionText,
                symbol,
                "",
                ComposeDisplay(address, bytes, instructionText, symbol),
                showAddress,
                showBytes));
            previousInstruction = instructionText;
            first = false;
        }
        return rows;
    }

    private static void AppendManagedIlRows(List<DisassemblyRow> rows, DisassemblyInput input, DisassemblerSettings settings)
    {
        var raw = input.Instruction ?? "";
        if (string.IsNullOrWhiteSpace(raw))
        {
            rows.Add(new DisassemblyRow(DisassemblyRowKind.Blank, "", "", "", "", "", "", settings.ShowInstructionAddress, settings.ShowInstructionBytes));
            return;
        }
        string? label = null;
        string instruction = raw.Trim();
        if (instruction.StartsWith("IL_", StringComparison.OrdinalIgnoreCase))
        {
            int colon = instruction.IndexOf(':');
            if (colon > 3)
            {
                label = instruction[..colon];
                instruction = instruction[(colon + 1)..].TrimStart();
            }
        }
        bool startsBlock = input.Address == 0 || IsBasicBlockTerminator(input.IlInstruction);
        if (startsBlock && settings.AddLabels && label is not null)
            rows.Add(new DisassemblyRow(DisassemblyRowKind.Label, "", "", "", "", label, label + ":", settings.ShowInstructionAddress, settings.ShowInstructionBytes));
        var address = "";
        if (settings.ShowInstructionAddress)
            address = label ?? (input.Address != 0 ? FormatAddress(input.Address, settings) : "");
        var bytes = settings.ShowInstructionBytes ? FormatBytes(input.Bytes, settings) : "";
        var text = instruction;
        if (settings.ShowILCode && !string.IsNullOrWhiteSpace(input.IlInstruction))
            text += "  // " + input.IlInstruction;
        rows.Add(new DisassemblyRow(
            DisassemblyRowKind.Instruction,
            address,
            bytes,
            text,
            input.Symbol ?? "",
            "",
            ComposeDisplay(address, bytes, text, input.Symbol ?? ""),
            settings.ShowInstructionAddress,
            settings.ShowInstructionBytes));
    }

    /// <summary>Builds display rows for managed IL disassembly text, honoring labels/blocks options.</summary>
    public static IReadOnlyList<DisassemblyRow> BuildManagedIL(string ilText, DisassemblerSettings? settings = null)
    {
        settings ??= new DisassemblerSettings();
        var rows = new List<DisassemblyRow>();
        if (string.IsNullOrEmpty(ilText))
            return rows;
        var lines = ilText.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        bool first = true;
        string? previousInstruction = null;
        foreach (var line in lines)
        {
            if (line.Length == 0 && first)
                continue;
            bool blockStart = first || IsBasicBlockTerminator(previousInstruction);
            if (!first && blockStart && settings.EmptyLineBetweenBasicBlocks && line.Trim().Length > 0)
                rows.Add(new DisassemblyRow(DisassemblyRowKind.Blank, "", "", "", "", "", "", settings.ShowInstructionAddress, settings.ShowInstructionBytes));
            AppendManagedIlRows(rows, new DisassemblyInput(0, line, IsManagedIL: true), settings);
            var trimmed = line.TrimStart();
            int colon = trimmed.IndexOf(':');
            previousInstruction = colon >= 0 && trimmed.StartsWith("IL_", StringComparison.OrdinalIgnoreCase)
                ? trimmed[(colon + 1)..].TrimStart()
                : trimmed;
            first = false;
        }
        return rows;
    }
}
