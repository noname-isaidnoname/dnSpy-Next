// GPLv3-compatible classic dnSpy disassembly contracts (adapted from dnSpy, Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Code kind
	/// </summary>
	public enum NativeCodeKind {
		/// <summary>
		/// 16-bit x86 code
		/// </summary>
		X86_16,

		/// <summary>
		/// 32-bit x86 code
		/// </summary>
		X86_32,

		/// <summary>
		/// 64-bit x86 code
		/// </summary>
		X86_64,

		/// <summary>
		/// 32-bit ARM (thumb)
		/// </summary>
		ArmThumb,

		/// <summary>
		/// 32-bit ARM
		/// </summary>
		Arm,

		/// <summary>
		/// 64-bit ARM
		/// </summary>
		Arm64,
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Code optimization
	/// </summary>
	public enum NativeCodeOptimization {
		/// <summary>
		/// It's not known whether the code is optimized or not
		/// </summary>
		Unknown,

		/// <summary>
		/// The code wasn't optimized, eg. it's a debug build
		/// </summary>
		Unoptimized,

		/// <summary>
		/// Optimized code
		/// </summary>
		Optimized,
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Code block kind
	/// </summary>
	public enum NativeCodeBlockKind {
		/// <summary>
		/// Unknown code kind
		/// </summary>
		Unknown,

		/// <summary>
		/// It's the prolog
		/// </summary>
		Prolog,

		/// <summary>
		/// It's the epilog
		/// </summary>
		Epilog,

		/// <summary>
		/// Normal code (not prolog/epilog)
		/// </summary>
		Code,
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// A block of native code
	/// </summary>
	public readonly struct NativeCodeBlock {
		/// <summary>
		/// Gets the kind
		/// </summary>
		public NativeCodeBlockKind Kind { get; }

		/// <summary>
		/// Gets the address of the code
		/// </summary>
		public ulong Address { get; }

		/// <summary>
		/// Gets the raw code
		/// </summary>
		public ArraySegment<byte> Code { get; }

		/// <summary>
		/// Block comment or null. It can contain multiple lines
		/// </summary>
		public string? Comment { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="kind">Code kind</param>
		/// <param name="address">Address of block</param>
		/// <param name="code">Raw code</param>
		/// <param name="comment">Block comment or null. It can contain multiple lines</param>
		public NativeCodeBlock(NativeCodeBlockKind kind, ulong address, ArraySegment<byte> code, string? comment) {
			Kind = kind;
			Address = address;
			Code = code;
			Comment = comment;
		}
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Variable info
	/// </summary>
	public readonly struct NativeVariableInfo {
		/// <summary>
		/// true if it's a local, false if it's an argument
		/// </summary>
		public bool IsLocal { get; }

		/// <summary>
		/// Local/argument index
		/// </summary>
		public int Index { get; }

		/// <summary>
		/// Name of local/argument
		/// </summary>
		public string Name { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="isLocal">true if it's a local, false if it's an argument</param>
		/// <param name="index">Local/argument index</param>
		/// <param name="name">Name of local/argument</param>
		public NativeVariableInfo(bool isLocal, int index, string name) {
			IsLocal = isLocal;
			Index = index;
			Name = name ?? throw new ArgumentNullException(nameof(name));
		}
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Contains the code that will be disassembled
	/// </summary>
	public readonly struct NativeCode {
		/// <summary>
		/// Gets the code kind
		/// </summary>
		public NativeCodeKind Kind { get; }

		/// <summary>
		/// Gets the optimization kind
		/// </summary>
		public NativeCodeOptimization Optimization { get; }

		/// <summary>
		/// All blocks to disassemble
		/// </summary>
		public NativeCodeBlock[] Blocks { get; }

		/// <summary>
		/// Extra optional info, or null if none
		/// </summary>
		public NativeCodeInfo? CodeInfo { get; }

		/// <summary>
		/// Variable info or null
		/// </summary>
		public NativeVariableInfo[]? VariableInfo { get; }

		/// <summary>
		/// Method name or null
		/// </summary>
		public string? MethodName { get; }

		/// <summary>
		/// Short method name or null
		/// </summary>
		public string? ShortMethodName { get; }

		/// <summary>
		/// Module name or null
		/// </summary>
		public string? ModuleName { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="kind">Code kind</param>
		/// <param name="optimization">Optimization kind</param>
		/// <param name="blocks">All blocks to disassemble</param>
		/// <param name="codeInfo">Extra code info or null</param>
		/// <param name="variableInfo">Variable info or null</param>
		/// <param name="methodName">Method name or null</param>
		/// <param name="shortMethodName">Short method name or null</param>
		/// <param name="moduleName">Module name or null</param>
		public NativeCode(NativeCodeKind kind, NativeCodeOptimization optimization, NativeCodeBlock[] blocks, NativeCodeInfo? codeInfo, NativeVariableInfo[]? variableInfo, string? methodName, string? shortMethodName, string? moduleName) {
			Kind = kind;
			Optimization = optimization;
			Blocks = blocks ?? throw new ArgumentNullException(nameof(blocks));
			CodeInfo = codeInfo;
			VariableInfo = variableInfo;
			MethodName = methodName;
			ShortMethodName = shortMethodName;
			ModuleName = moduleName;
		}
	}

	/// <summary>
	/// Base class of extra info a disassembler can use
	/// </summary>
	public abstract class NativeCodeInfo {
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Resolves symbols
	/// </summary>
	public interface ISymbolResolver {
		/// <summary>
		/// Tries to get symbols
		/// </summary>
		/// <param name="addresses">Addresses</param>
		/// <param name="result">Elements that were resolved get updated, the other elements aren't touched.
		/// It has the same number of elements as <paramref name="addresses"/></param>
		void Resolve(ulong[] addresses, SymbolResolverResult[] result);
	}

	/// <summary>
	/// Symbol kind
	/// </summary>
	public enum SymbolKind {
		/// <summary>
		/// Unknown kind
		/// </summary>
		Unknown,

		/// <summary>
		/// Code label
		/// </summary>
		Label,

		/// <summary>
		/// Function
		/// </summary>
		Function,

		/// <summary>
		/// Data
		/// </summary>
		Data,
	}

	/// <summary>
	/// Symbol resolver result
	/// </summary>
	public readonly struct SymbolResolverResult {
		/// <summary>
		/// Checks if this is the default instance
		/// </summary>
		public bool IsDefault => Symbol is null;

		/// <summary>
		/// Symbol kind
		/// </summary>
		public SymbolKind Kind { get; }

		/// <summary>
		/// Symbol name
		/// </summary>
		public string Symbol { get; }

		/// <summary>
		/// Address of the symbol, usually identical to the address passed to <see cref="ISymbolResolver.Resolve(ulong[], SymbolResolverResult[])"/>
		/// </summary>
		public ulong Address { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="kind">Symbol kind</param>
		/// <param name="symbol">Symbol name</param>
		/// <param name="address">Address of symbol, usually the same as the address passed to <see cref="ISymbolResolver.Resolve(ulong[], SymbolResolverResult[])"/></param>
		public SymbolResolverResult(SymbolKind kind, string symbol, ulong address) {
			Kind = kind;
			Symbol = symbol ?? throw new ArgumentNullException(nameof(symbol));
			Address = address;
		}
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// A variable (argument or local) in a function
	/// </summary>
	public readonly struct X86Variable {
		/// <summary>
		/// Name or null
		/// </summary>
		public string? Name { get; }

		/// <summary>
		/// Argument/local index or &lt; 0
		/// </summary>
		public int Index { get; }

		/// <summary>
		/// true if it's a local variable
		/// </summary>
		public bool IsLocal { get; }

		/// <summary>
		/// true if it's an argument
		/// </summary>
		public bool IsArgument => !IsLocal;

		/// <summary>
		/// Start address in the code where this variable is live
		/// </summary>
		public ulong LiveAddress { get; }

		/// <summary>
		/// Length of the live range
		/// </summary>
		public uint LiveLength { get; }

		/// <summary>
		/// Variable location kind
		/// </summary>
		public X86VariableLocationKind LocationKind { get; }

		/// <summary>
		/// Register or memory base register
		/// </summary>
		public X86Register Register { get; }

		/// <summary>
		/// Offset relative to <see cref="Register"/> if it's a memory location (<see cref="X86VariableLocationKind.Memory"/>)
		/// </summary>
		public int MemoryOffset { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="name">Name or null</param>
		/// <param name="index">Argument/local index or &lt; 0</param>
		/// <param name="isLocal">true if it's a local, false if it's an argument</param>
		/// <param name="liveAddress">Start address in the code where this variable is live</param>
		/// <param name="liveLength">Length of the live range</param>
		/// <param name="locationKind">Variable kind</param>
		/// <param name="register">Register or memory base register</param>
		/// <param name="memoryOffset">Offset relative to <paramref name="register"/> if it's a memory location (<see cref="X86VariableLocationKind.Memory"/>)</param>
		public X86Variable(string? name, int index, bool isLocal, ulong liveAddress, uint liveLength, X86VariableLocationKind locationKind, X86Register register, int memoryOffset) {
			Name = name;
			Index = index;
			IsLocal = isLocal;
			LiveAddress = liveAddress;
			LiveLength = liveLength;
			LocationKind = locationKind;
			Register = register;
			MemoryOffset = memoryOffset;
		}
	}

	/// <summary>
	/// Variable location kind
	/// </summary>
	public enum X86VariableLocationKind {
		/// <summary>
		/// The variable is stored somewhere else
		/// </summary>
		Other,

		/// <summary>
		/// The variable is stored in a register
		/// </summary>
		Register,

		/// <summary>
		/// The variable is stored in a memory location (register + offset)
		/// </summary>
		Memory,
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Extra x86 (16/32/64-bit) info that can be used by a disassembler to show more info to the user
	/// </summary>
	public sealed class X86NativeCodeInfo : NativeCodeInfo {
		/// <summary>
		/// All known variables. Can be empty.
		/// </summary>
		public X86Variable[] Variables { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="variables">Variables or null</param>
		public X86NativeCodeInfo(X86Variable[]? variables) =>
			Variables = variables ?? Array.Empty<X86Variable>();
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// x86 register
	/// </summary>
	public enum X86Register {
#pragma warning disable CS1591 // Missing XML comment for publicly visible type or member
		None,
		AL,
		CL,
		DL,
		BL,
		AH,
		CH,
		DH,
		BH,
		SPL,
		BPL,
		SIL,
		DIL,
		R8L,
		R9L,
		R10L,
		R11L,
		R12L,
		R13L,
		R14L,
		R15L,
		AX,
		CX,
		DX,
		BX,
		SP,
		BP,
		SI,
		DI,
		R8W,
		R9W,
		R10W,
		R11W,
		R12W,
		R13W,
		R14W,
		R15W,
		EAX,
		ECX,
		EDX,
		EBX,
		ESP,
		EBP,
		ESI,
		EDI,
		R8D,
		R9D,
		R10D,
		R11D,
		R12D,
		R13D,
		R14D,
		R15D,
		RAX,
		RCX,
		RDX,
		RBX,
		RSP,
		RBP,
		RSI,
		RDI,
		R8,
		R9,
		R10,
		R11,
		R12,
		R13,
		R14,
		R15,
		EIP,
		RIP,
		ES,
		CS,
		SS,
		DS,
		FS,
		GS,
		XMM0,
		XMM1,
		XMM2,
		XMM3,
		XMM4,
		XMM5,
		XMM6,
		XMM7,
		XMM8,
		XMM9,
		XMM10,
		XMM11,
		XMM12,
		XMM13,
		XMM14,
		XMM15,
		XMM16,
		XMM17,
		XMM18,
		XMM19,
		XMM20,
		XMM21,
		XMM22,
		XMM23,
		XMM24,
		XMM25,
		XMM26,
		XMM27,
		XMM28,
		XMM29,
		XMM30,
		XMM31,
		YMM0,
		YMM1,
		YMM2,
		YMM3,
		YMM4,
		YMM5,
		YMM6,
		YMM7,
		YMM8,
		YMM9,
		YMM10,
		YMM11,
		YMM12,
		YMM13,
		YMM14,
		YMM15,
		YMM16,
		YMM17,
		YMM18,
		YMM19,
		YMM20,
		YMM21,
		YMM22,
		YMM23,
		YMM24,
		YMM25,
		YMM26,
		YMM27,
		YMM28,
		YMM29,
		YMM30,
		YMM31,
		ZMM0,
		ZMM1,
		ZMM2,
		ZMM3,
		ZMM4,
		ZMM5,
		ZMM6,
		ZMM7,
		ZMM8,
		ZMM9,
		ZMM10,
		ZMM11,
		ZMM12,
		ZMM13,
		ZMM14,
		ZMM15,
		ZMM16,
		ZMM17,
		ZMM18,
		ZMM19,
		ZMM20,
		ZMM21,
		ZMM22,
		ZMM23,
		ZMM24,
		ZMM25,
		ZMM26,
		ZMM27,
		ZMM28,
		ZMM29,
		ZMM30,
		ZMM31,
		K0,
		K1,
		K2,
		K3,
		K4,
		K5,
		K6,
		K7,
		BND0,
		BND1,
		BND2,
		BND3,
		CR0,
		CR1,
		CR2,
		CR3,
		CR4,
		CR5,
		CR6,
		CR7,
		CR8,
		CR9,
		CR10,
		CR11,
		CR12,
		CR13,
		CR14,
		CR15,
		DR0,
		DR1,
		DR2,
		DR3,
		DR4,
		DR5,
		DR6,
		DR7,
		DR8,
		DR9,
		DR10,
		DR11,
		DR12,
		DR13,
		DR14,
		DR15,
		ST0,
		ST1,
		ST2,
		ST3,
		ST4,
		ST5,
		ST6,
		ST7,
		MM0,
		MM1,
		MM2,
		MM3,
		MM4,
		MM5,
		MM6,
		MM7,
		TR0,
		TR1,
		TR2,
		TR3,
		TR4,
		TR5,
		TR6,
		TR7,
#pragma warning restore CS1591 // Missing XML comment for publicly visible type or member
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Memory size options used by the formatters
	/// </summary>
	public enum MemorySizeOptions {
		/// <summary>
		/// Show memory size if the assembler requires it, else don't show any
		/// </summary>
		Default,

		/// <summary>
		/// Always show the memory size, even if the assembler doesn't need it
		/// </summary>
		Always,

		/// <summary>
		/// Show memory size if a human can't figure out the size of the operand
		/// </summary>
		Minimum,

		/// <summary>
		/// Never show memory size
		/// </summary>
		Never,
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// Number base
	/// </summary>
	public enum NumberBase {
		/// <summary>
		/// Hex numbers (base 16)
		/// </summary>
		Hexadecimal,

		/// <summary>
		/// Decimal numbers (base 10)
		/// </summary>
		Decimal,

		/// <summary>
		/// Octal numbers (base 8)
		/// </summary>
		Octal,

		/// <summary>
		/// Binary numbers (base 2)
		/// </summary>
		Binary,
	}
}

namespace dnSpy.Contracts.Disassembly {
	/// <summary>
	/// x86/x64 disassembly settings
	/// </summary>
	public interface IX86DisassemblySettings : INotifyPropertyChanged {
		/// <summary>
		/// Prefixes are upper cased
		/// </summary>
		bool UppercasePrefixes { get; set; }

		/// <summary>
		/// Mnemonics are upper cased
		/// </summary>
		bool UppercaseMnemonics { get; set; }

		/// <summary>
		/// Registers are upper cased
		/// </summary>
		bool UppercaseRegisters { get; set; }

		/// <summary>
		/// Keywords are upper cased (eg. BYTE PTR, SHORT)
		/// </summary>
		bool UppercaseKeywords { get; set; }

		/// <summary>
		/// Upper case decorators, eg. {z}, {sae}, {rd-sae}
		/// </summary>
		bool UppercaseDecorators { get; set; }

		/// <summary>
		/// Everything is upper cased, except numbers and their prefixes/suffixes
		/// </summary>
		bool UppercaseAll { get; set; }

		/// <summary>
		/// Character index (0-based) where the first operand is formatted. Can be set to 0 to format it immediately after the mnemonic.
		/// At least one space or tab is always added betewen the mnemonic and the first operand.
		/// </summary>
		int FirstOperandCharIndex { get; set; }

		/// <summary>
		/// Size of a tab character or &lt;= 0 to use spaces
		/// </summary>
		int TabSize { get; set; }

		/// <summary>
		/// Add a space after the operand separator, eg. "rax, rcx" vs "rax,rcx"
		/// </summary>
		bool SpaceAfterOperandSeparator { get; set; }

		/// <summary>
		/// Add a space between the memory expression and the brackets, eg. "[ rax ]" vs "[rax]"
		/// </summary>
		bool SpaceAfterMemoryBracket { get; set; }

		/// <summary>
		/// Add spaces between memory operand "+" and "-" operators, eg. "[rax + rcx]" vs "[rax+rcx]"
		/// </summary>
		bool SpaceBetweenMemoryAddOperators { get; set; }

		/// <summary>
		/// Add spaces between memory operand "*" operator, eg. "[rax * 4]" vs "[rax*4]"
		/// </summary>
		bool SpaceBetweenMemoryMulOperators { get; set; }

		/// <summary>
		/// Show memory operand scale value before the index register, eg. "[4*rax]" vs "[rax*4]"
		/// </summary>
		bool ScaleBeforeIndex { get; set; }

		/// <summary>
		/// Always show the scale value even if it's *1, eg. "[rax+rcx*1]" vs "[rax+rcx]"
		/// </summary>
		bool AlwaysShowScale { get; set; }

		/// <summary>
		/// Always show the effective segment register. If the option is false, only show the segment register if
		/// there's a segment override prefix. Eg. "ds:[rax]" vs "[rax]"
		/// </summary>
		bool AlwaysShowSegmentRegister { get; set; }

		/// <summary>
		/// Show zero displacements, eg. '[rcx*2+0]' vs '[rcx*2]'
		/// </summary>
		bool ShowZeroDisplacements { get; set; }

		/// <summary>
		/// Hex number prefix or null/empty string, eg. "0x"
		/// </summary>
		string? HexPrefix { get; set; }

		/// <summary>
		/// Hex number suffix or null/empty string, eg. "h"
		/// </summary>
		string? HexSuffix { get; set; }

		/// <summary>
		/// Size of a digit group
		/// </summary>
		int HexDigitGroupSize { get; set; }

		/// <summary>
		/// Decimal number prefix or null/empty string
		/// </summary>
		string? DecimalPrefix { get; set; }

		/// <summary>
		/// Decimal number suffix or null/empty string
		/// </summary>
		string? DecimalSuffix { get; set; }

		/// <summary>
		/// Size of a digit group
		/// </summary>
		int DecimalDigitGroupSize { get; set; }

		/// <summary>
		/// Octal number prefix or null/empty string
		/// </summary>
		string? OctalPrefix { get; set; }

		/// <summary>
		/// Octal number suffix or null/empty string
		/// </summary>
		string? OctalSuffix { get; set; }

		/// <summary>
		/// Size of a digit group
		/// </summary>
		int OctalDigitGroupSize { get; set; }

		/// <summary>
		/// Binary number prefix or null/empty string
		/// </summary>
		string? BinaryPrefix { get; set; }

		/// <summary>
		/// Binary number suffix or null/empty string
		/// </summary>
		string? BinarySuffix { get; set; }

		/// <summary>
		/// Size of a digit group
		/// </summary>
		int BinaryDigitGroupSize { get; set; }

		/// <summary>
		/// Digit separator or null/empty string
		/// </summary>
		string? DigitSeparator { get; set; }

		/// <summary>
		/// Add leading zeroes to hexadecimal/octal/binary numbers, eg. 0x0000000A/0000000Ah vs 0xA/0Ah.
		/// This option has no effect on branch targets, use <see cref="BranchLeadingZeroes"/>.
		/// </summary>
		bool LeadingZeroes { get; set; }

		/// <summary>
		/// Use upper case hex digits
		/// </summary>
		bool UppercaseHex { get; set; }

		/// <summary>
		/// Small hex numbers (-9 .. 9) are shown in decimal
		/// </summary>
		bool SmallHexNumbersInDecimal { get; set; }

		/// <summary>
		/// Add a leading zero to numbers if there's no prefix and the number starts with hex digits A-F, eg. Ah vs 0Ah
		/// </summary>
		bool AddLeadingZeroToHexNumbers { get; set; }

		/// <summary>
		/// Number base
		/// </summary>
		NumberBase NumberBase { get; set; }

		/// <summary>
		/// Add leading zeroes to branch offsets, eg. 'je 00000123h' vs 'je 123h'. Used by call near, call far, jmp near, jmp far, jcc, loop, loopcc, xbegin
		/// </summary>
		bool BranchLeadingZeroes { get; set; }

		/// <summary>
		/// Show immediate operands as signed numbers, eg. 'mov eax,FFFFFFFF' vs 'mov eax,-1'
		/// </summary>
		bool SignedImmediateOperands { get; set; }

		/// <summary>
		/// Displacements are signed numbers, eg. 'mov al,[eax-2000h]' vs 'mov al,[eax+0FFFFE000h]'
		/// </summary>
		bool SignedMemoryDisplacements { get; set; }

		/// <summary>
		/// Sign extend memory displacements to the address size (16-bit, 32-bit, 64-bit), eg. 'mov al,[eax+12h]' vs 'mov al,[eax+00000012h]'
		/// </summary>
		bool DisplacementLeadingZeroes { get; set; }

		/// <summary>
		/// Options that control if the memory size (eg. dword ptr) is shown or not.
		/// This is ignored by the GAS (AT&amp;T) formatter.
		/// </summary>
		MemorySizeOptions MemorySizeOptions { get; set; }

		/// <summary>
		/// true to show RIP relative addresses as '[rip+12345678h]', false to show RIP relative addresses as '[1029384756AFBECDh]'
		/// </summary>
		bool RipRelativeAddresses { get; set; }

		/// <summary>
		/// Shows near, short, etc if it's a branch instruction, eg. 'je short 1234h' vs 'je 1234h'
		/// </summary>
		bool ShowBranchSize { get; set; }

		/// <summary>
		/// Use pseudo instructions, eg. vcmpngesd vs vcmpsd+imm8
		/// </summary>
		bool UsePseudoOps { get; set; }

		/// <summary>
		/// Show the original value after the symbol name, eg. 'mov eax,[myfield (12345678)]' vs 'mov eax,[myfield]'
		/// </summary>
		bool ShowSymbolAddress { get; set; }

		/// <summary>
		/// If true, the formatter doesn't add '%' to registers, eg. %eax vs eax
		/// </summary>
		bool GasNakedRegisters { get; set; }

		/// <summary>
		/// Shows the mnemonic size suffix, eg. 'mov %eax,%ecx' vs 'movl %eax,%ecx'
		/// </summary>
		bool GasShowMnemonicSizeSuffix { get; set; }

		/// <summary>
		/// Add a space after the comma if it's a memory operand, eg. '(%eax,%ecx,2)' vs '(%eax, %ecx, 2)'
		/// </summary>
		bool GasSpaceAfterMemoryOperandComma { get; set; }

		/// <summary>
		/// Add a DS segment override even if it's not present. Used if it's 16/32-bit code and mem op is a displ, eg. 'mov eax,[12345678]' vs 'mov eax,ds:[12345678]'
		/// </summary>
		bool MasmAddDsPrefix32 { get; set; }

		/// <summary>
		/// Show symbols in brackets, eg. '[ecx+symbol]' vs 'symbol[ecx]' and '[symbol]' vs 'symbol'
		/// </summary>
		bool MasmSymbolDisplInBrackets { get; set; }

		/// <summary>
		/// Show displacements in brackets, eg. '[ecx+1234h]' vs '1234h[ecx]'
		/// </summary>
		bool MasmDisplInBrackets { get; set; }

		/// <summary>
		/// Shows byte, word, dword or qword if it's a sign extended immediate operand value, eg. 'or rcx,-1' vs 'or rcx,byte -1'
		/// </summary>
		bool NasmShowSignExtendedImmediateSize { get; set; }
	}
}

namespace dnSpy.Contracts.Disassembly.Viewer {
	/// <summary>
	/// Disassembly options
	/// </summary>
	[Flags]
	public enum DisassemblyContentFormatterOptions : uint {
		/// <summary>
		/// No option is enabled
		/// </summary>
		None							= 0,

		/// <summary>
		/// Add an empty line between basic blocks (overrides global options)
		/// </summary>
		EmptyLineBetweenBasicBlocks		= 0x00000001,

		/// <summary>
		/// Don't add an empty line between basic blocks (overrides global options)
		/// </summary>
		NoEmptyLineBetweenBasicBlocks	= 0x00000002,

		/// <summary>
		/// Show instruction addresses (overrides global options)
		/// </summary>
		InstructionAddresses			= 0x00000004,

		/// <summary>
		/// Don't show instruction addresses (overrides global options)
		/// </summary>
		NoInstructionAddresses			= 0x00000008,

		/// <summary>
		/// Show instruction bytes (overrides global options)
		/// </summary>
		InstructionBytes				= 0x00000010,

		/// <summary>
		/// Don't show instruction bytes (overrides global options)
		/// </summary>
		NoInstructionBytes				= 0x00000020,

		/// <summary>
		/// Add labels to the disassembled code (overrides global options)
		/// </summary>
		AddLabels						= 0x00000040,

		/// <summary>
		/// Don't add labels to the disassembled code (overrides global options)
		/// </summary>
		NoAddLabels						= 0x00000080,
	}
}

namespace dnSpy.Contracts.Disassembly.Viewer {
	/// <summary>
	/// Disassembled content shown in the disassembly viewer
	/// </summary>
	public readonly struct DisassemblyContent {
		/// <summary>
		/// Gets the content kind
		/// </summary>
		public DisassemblyContentKind Kind { get; }

		/// <summary>
		/// Gets the text
		/// </summary>
		public DisassemblyText[] Text { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="kind">Content kind</param>
		/// <param name="text">Disassembly</param>
		public DisassemblyContent(DisassemblyContentKind kind, DisassemblyText[] text) {
			Kind = kind;
			Text = text ?? throw new ArgumentNullException(nameof(text));
		}
	}

	/// <summary>
	/// Content kind
	/// </summary>
	public enum DisassemblyContentKind {
		/// <summary>
		/// Some other unknown kind
		/// </summary>
		Unknown,

		/// <summary>
		/// x86 masm syntax
		/// </summary>
		Masm,

		/// <summary>
		/// x86 nasm syntax
		/// </summary>
		Nasm,

		/// <summary>
		/// x86 AT&amp;T syntax
		/// </summary>
		ATT,
	}
}

namespace dnSpy.Contracts.Disassembly.Viewer {
	/// <summary>
	/// Text and color
	/// </summary>
	public readonly struct DisassemblyText {
		/// <summary>
		/// Text
		/// </summary>
		public string Text { get; }

		/// <summary>
		/// Color
		/// </summary>
		public object Color { get; }

		/// <summary>
		/// Gets the reference or null
		/// </summary>
		public object? Reference { get; }

		/// <summary>
		/// Gets the flags
		/// </summary>
		public DisassemblyReferenceFlags ReferenceFlags { get; }

		/// <summary>
		/// Constructor
		/// </summary>
		/// <param name="color">Color</param>
		/// <param name="text">Text</param>
		/// <param name="reference">Reference or null</param>
		/// <param name="referenceFlags">Reference flags</param>
		public DisassemblyText(object color, string text, object? reference, DisassemblyReferenceFlags referenceFlags) {
			Color = color ?? throw new ArgumentNullException(nameof(color));
			Text = text ?? throw new ArgumentNullException(nameof(text));
			Reference = reference;
			ReferenceFlags = referenceFlags;
		}
	}

	/// <summary>
	/// <see cref="DisassemblyText"/> reference flags
	/// </summary>
	[Flags]
	public enum DisassemblyReferenceFlags {
		/// <summary>
		/// No bit is set
		/// </summary>
		None						= 0,

		/// <summary>
		/// It's a definition if set, else it's a reference to the definition
		/// </summary>
		Definition					= 0x00000001,

		/// <summary>
		/// It's a local definition or reference, eg. a label
		/// </summary>
		Local						= 0x00000002,

		/// <summary>
		/// The code writes to the reference
		/// </summary>
		IsWrite						= 0x00000004,

		/// <summary>
		/// Reference shouldn't be highlighted
		/// </summary>
		Hidden						= 0x00000008,

		/// <summary>
		/// Don't allow to follow the reference
		/// </summary>
		NoFollow					= 0x00000010,
	}
}

namespace dnSpy.Contracts.Disassembly.Viewer {
	/// <summary>
	/// Creates the text shown in the disassembly window and notifies listeners when the text is changed.
	/// Created by <see cref="DisassemblyContentProviderFactory"/>
	/// </summary>
	public abstract class DisassemblyContentProvider {
		/// <summary>
		/// Gets the title or null. This can be shown in the UI
		/// </summary>
		public virtual string? Title => null;

		/// <summary>
		/// Gets a few lines that can be shown in a UI tooltip or null to not show anything
		/// </summary>
		public virtual string? Description => null;

		/// <summary>
		/// Raised when the content is changed
		/// </summary>
		public abstract event EventHandler? OnContentChanged;

		/// <summary>
		/// Gets the content
		/// </summary>
		/// <returns></returns>
		public abstract DisassemblyContent GetContent();

		/// <summary>
		/// Called when it's no longer used by a view
		/// </summary>
		public abstract void Dispose();

		/// <summary>
		/// Clones this instance so it can be shown in a new tab
		/// </summary>
		/// <returns></returns>
		public abstract DisassemblyContentProvider Clone();
	}
}

namespace dnSpy.Contracts.Disassembly.Viewer {
	/// <summary>
	/// Creates <see cref="DisassemblyContentProvider"/>s
	/// </summary>
	public abstract class DisassemblyContentProviderFactory {
		/// <summary>
		/// Creates a <see cref="DisassemblyContentProvider"/> that can be passed to <see cref="DisassemblyViewerService.Show(DisassemblyContentProvider)"/>
		/// </summary>
		/// <param name="code">Native code</param>
		/// <param name="formatterOptions">Options</param>
		/// <param name="symbolResolver">Symbol resolver or null</param>
		/// <param name="header">Header comment added at the top of the document or null. This can contain multiple lines</param>
		/// <returns></returns>
		public abstract DisassemblyContentProvider Create(NativeCode code, DisassemblyContentFormatterOptions formatterOptions, ISymbolResolver? symbolResolver, string? header);
	}
}

namespace dnSpy.Contracts.Disassembly.Viewer {
	/// <summary>
	/// Disassembly content settings
	/// </summary>
	public abstract class DisassemblyContentSettings : INotifyPropertyChanged {
		/// <summary>
		/// Raised when a property is changed
		/// </summary>
		public event PropertyChangedEventHandler? PropertyChanged;

		/// <summary>
		/// Raises <see cref="PropertyChanged"/>
		/// </summary>
		/// <param name="propName">Name of property that changed</param>
		protected void OnPropertyChanged(string propName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));

		/// <summary>
		/// Show instruction address
		/// </summary>
		public abstract bool ShowInstructionAddress { get; set; }

		/// <summary>
		/// Show instruction bytes
		/// </summary>
		public abstract bool ShowInstructionBytes { get; set; }

		/// <summary>
		/// Add an empty line between basic blocks
		/// </summary>
		public abstract bool EmptyLineBetweenBasicBlocks { get; set; }

		/// <summary>
		/// Add labels to the disassembled code
		/// </summary>
		public abstract bool AddLabels { get; set; }

		/// <summary>
		/// Show IL code, if available
		/// </summary>
		public abstract bool ShowILCode { get; set; }

		/// <summary>
		/// Show source code or decompiled code, if available
		/// </summary>
		public abstract bool ShowCode { get; set; }

		/// <summary>
		/// x86 disassembler
		/// </summary>
		public abstract X86Disassembler X86Disassembler { get; set; }
	}

	/// <summary>
	/// x86 disassembler
	/// </summary>
	public enum X86Disassembler {
		/// <summary>
		/// masm disassembler
		/// </summary>
		Masm,

		/// <summary>
		/// nasm disassembler
		/// </summary>
		Nasm,

		/// <summary>
		/// GNU assembler (AT&amp;T) disassembler
		/// </summary>
		Gas,
	}
}

namespace dnSpy.Contracts.Disassembly.Viewer {
	/// <summary>
	/// <see cref="DisassemblyViewerService"/> settings
	/// </summary>
	public abstract class DisassemblyViewerServiceSettings : INotifyPropertyChanged {
		/// <summary>
		/// Raised when a property is changed
		/// </summary>
		public event PropertyChangedEventHandler? PropertyChanged;

		/// <summary>
		/// Raises <see cref="PropertyChanged"/>
		/// </summary>
		/// <param name="propName">Name of property that changed</param>
		protected void OnPropertyChanged(string propName) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propName));

		/// <summary>
		/// Open a new tab instead of reusing the current tab
		/// </summary>
		public abstract bool OpenNewTab { get; set; }
	}
}

namespace dnSpy.Contracts.Disassembly.Viewer {
	/// <summary>
	/// Shows disassembled code in a disassembly viewer
	/// </summary>
	public abstract class DisassemblyViewerService {
		/// <summary>
		/// Gets the settings
		/// </summary>
		public abstract DisassemblyViewerServiceSettings Settings { get; }

		/// <summary>
		/// Shows the disassembly in a viewer
		/// </summary>
		/// <param name="contentProvider">Content provider</param>
		public void Show(DisassemblyContentProvider contentProvider) => Show(contentProvider, Settings.OpenNewTab);

		/// <summary>
		/// Shows the disassembly in a viewer
		/// </summary>
		/// <param name="contentProvider">Content provider</param>
		/// <param name="newTab">true to always create a new tab, false to re-use an existing disassembly viewer</param>
		public abstract void Show(DisassemblyContentProvider contentProvider, bool newTab);
	}
}
