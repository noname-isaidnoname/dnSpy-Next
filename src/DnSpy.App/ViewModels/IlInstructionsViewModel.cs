using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.App.ViewModels;

public sealed record IlOpCodeChoice(OpCode OpCode)
{
	public string Name => OpCode.Name;
	public string OperandHint => OpCode.OperandType.ToString();
	public override string ToString() => Name;
}

public sealed record IlInstructionChoice(IlInstructionModel? Instruction)
{
	public string Display
	{
		get
		{
			if (Instruction is null)
				return Localization.T("(none)");
			var label = Instruction.Label ?? $"IL_{Instruction.Offset:X4}";
			return $"{Instruction.Index}: {label} ({Instruction.OpCode.Name})";
		}
	}
	public override string ToString() => Display;
}

public sealed record IlLocalChoice(IlLocalModel? Local)
{
	public string Display
	{
		get
		{
			if (Local is null)
				return Localization.T("(none)");
			var name = string.IsNullOrEmpty(Local.Name) ? $"V_{Local.Index}" : Local.Name;
			return $"{Local.Index}: {name} : {Local.TypeText}";
		}
	}
	public override string ToString() => Display;
}

public sealed record IlParameterChoice(IlParameterInfo Parameter)
{
	public string Display => Parameter.Display;
	public override string ToString() => Display;
}

public sealed record IlHandlerTypeChoice(ExceptionHandlerType HandlerType)
{
	public string Display => HandlerType.ToString();
	public override string ToString() => Display;
}

/// <summary>One editable instruction row in the IL Instructions dialog.</summary>
public sealed class IlInstructionRowViewModel : ObservableObject
{
	private readonly IlInstructionsViewModel _owner;
	private readonly IlInstructionModel _model;
	private bool _syncing;
	private string _operandText = "";
	private string _tokenInput = "";
	private string _operandError = "";
	private string _tokenError = "";
	private IlOpCodeChoice? _selectedOpCode;
	private IReadOnlyList<IlInstructionChoice> _branchTargetChoices = Array.Empty<IlInstructionChoice>();
	private IlInstructionChoice? _selectedBranchTarget;
	private IReadOnlyList<IlLocalChoice> _localChoices = Array.Empty<IlLocalChoice>();
	private IlLocalChoice? _selectedLocal;
	private IReadOnlyList<IlParameterChoice> _parameterChoices = Array.Empty<IlParameterChoice>();
	private IlParameterChoice? _selectedParameter;

	public IlInstructionRowViewModel(IlInstructionsViewModel owner, IlInstructionModel model)
	{
		_owner = owner;
		_model = model;
		EditOperandCommand = new AsyncRelayCommand(ExecuteEditOperandAsync, () => ShowEditButton);
		RefreshFromModel(updateOperandText: true, clearErrors: true);
	}

	public IlInstructionModel Model => _model;
	public IReadOnlyList<IlOpCodeChoice> OpCodeChoices => _owner.OpCodeChoices;
	public int Index => _model.Index;
	public string IndexText => _model.Index.ToString(CultureInfo.InvariantCulture);
	public string OffsetText => _model.Offset.ToString("X4", CultureInfo.InvariantCulture);
	public string Label => _model.Label ?? "";
	public string StackDepthText => _model.StackDepth < 0 ? "" : _model.StackDepth.ToString(CultureInfo.InvariantCulture);
	public string OperandHint => _model.OperandKind switch
	{
		IlOperandKind.None => "",
		IlOperandKind.SByte or IlOperandKind.Byte or IlOperandKind.Int32 or IlOperandKind.Int64 => Localization.T("integer"),
		IlOperandKind.Single or IlOperandKind.Double => Localization.T("float"),
		IlOperandKind.String => Localization.T("string"),
		IlOperandKind.Field => Localization.T("field token"),
		IlOperandKind.Method => Localization.T("method token"),
		IlOperandKind.Token => Localization.T("metadata token"),
		IlOperandKind.Type => Localization.T("type token"),
		IlOperandKind.MethodSig => Localization.T("call site sig token"),
		IlOperandKind.BranchTarget => Localization.T("target instruction"),
		IlOperandKind.SwitchTargets => Localization.T("target instructions"),
		IlOperandKind.Local => Localization.T("local"),
		IlOperandKind.Parameter => Localization.T("parameter"),
		_ => "",
	};

	public bool IsTextOperand => _model.OperandKind is IlOperandKind.SByte or IlOperandKind.Byte or IlOperandKind.Int32 or IlOperandKind.Int64 or IlOperandKind.Single or IlOperandKind.Double or IlOperandKind.String;
	public bool IsStringOperand => _model.OperandKind == IlOperandKind.String;
	public bool IsTokenOperand => _model.OperandKind is IlOperandKind.Field or IlOperandKind.Method or IlOperandKind.Token or IlOperandKind.Type or IlOperandKind.MethodSig;
	public bool IsBranchTargetOperand => _model.OperandKind == IlOperandKind.BranchTarget;
	public bool IsSwitchOperand => _model.OperandKind == IlOperandKind.SwitchTargets;
	public bool IsLocalOperand => _model.OperandKind == IlOperandKind.Local;
	public bool IsParameterOperand => _model.OperandKind == IlOperandKind.Parameter;
	public bool IsNoOperand => _model.OperandKind == IlOperandKind.None;

	public bool HasOperandError => !string.IsNullOrEmpty(_operandError) || !string.IsNullOrEmpty(_tokenError);
	public string OperandError => !string.IsNullOrEmpty(_operandError) ? _operandError : _tokenError;
	public string OperandErrorDisplay => OperandError;

	public AsyncRelayCommand EditOperandCommand { get; }
	public bool ShowEditButton => IsTokenOperand || IsSwitchOperand || IsStringOperand;
	public string EditOperandButtonText => IsSwitchOperand ? string.Format(CultureInfo.CurrentCulture, Localization.T("Edit ({0})"), _model.SwitchTargets.Count) : (IsStringOperand ? Localization.T("String…") : "…");
	public string SwitchTargetsSummary
	{
		get
		{
			if (_model.SwitchTargets.Count == 0)
				return "[]";
			return "[" + string.Join(", ", _model.SwitchTargets.Select(t =>
				t.Index < 0 ? Localization.T("removed") : (t.Label ?? $"IL_{t.Offset:X4}"))) + "]";
		}
	}

	public IlOpCodeChoice? SelectedOpCode
	{
		get => _selectedOpCode;
		set
		{
			if (ReferenceEquals(_selectedOpCode, value))
				return;
			_selectedOpCode = value;
			OnPropertyChanged();
			if (_syncing || value is null)
				return;
			if (value.OpCode.Code == _model.OpCode.Code)
				return;
			_owner.RecordUndo();
			_model.SetOpCode(value.OpCode);
			_operandError = "";
			_tokenError = "";
			OnPropertyChanged(nameof(OperandError));
			OnPropertyChanged(nameof(HasOperandError));
			OnPropertyChanged(nameof(OperandErrorDisplay));
			_owner.OnInstructionOpcodeEdited(this);
		}
	}

	public string OperandText
	{
		get => _operandText;
		set
		{
			var text = value ?? "";
			if (!SetProperty(ref _operandText, text))
				return;
			if (_syncing)
				return;
			if (TryApplyOperandText(text, out var error))
			{
				_operandError = "";
				OnPropertyChanged(nameof(OperandError));
				OnPropertyChanged(nameof(HasOperandError));
				OnPropertyChanged(nameof(OperandErrorDisplay));
				_owner.OnInstructionOperandEdited(this);
			}
			else
			{
				_operandError = error;
				OnPropertyChanged(nameof(OperandError));
				OnPropertyChanged(nameof(HasOperandError));
				OnPropertyChanged(nameof(OperandErrorDisplay));
				_owner.OnRowParseErrorChanged();
			}
		}
	}

	public string TokenInput
	{
		get => _tokenInput;
		set
		{
			var text = value ?? "";
			if (!SetProperty(ref _tokenInput, text))
				return;
			if (_syncing)
				return;
			if (TryApplyTokenInput(text, out var token, out var error))
			{
				_tokenError = "";
				OnPropertyChanged(nameof(TokenDisplay));
				OnPropertyChanged(nameof(OperandError));
				OnPropertyChanged(nameof(HasOperandError));
				OnPropertyChanged(nameof(OperandErrorDisplay));
				_owner.RecordUndo();
				_model.MetadataToken = token;
				_owner.OnInstructionOperandEdited(this);
			}
			else
			{
				_tokenError = error;
				OnPropertyChanged(nameof(OperandError));
				OnPropertyChanged(nameof(HasOperandError));
				OnPropertyChanged(nameof(OperandErrorDisplay));
				_owner.OnRowParseErrorChanged();
			}
		}
	}

	public string TokenDisplay => IlFormatter.FormatTokenOperand(_owner.Assembly.Module, _model.OperandKind, _model.MetadataToken);

	public IReadOnlyList<IlInstructionChoice> BranchTargetChoices
	{
		get => _branchTargetChoices;
		private set
		{
			_branchTargetChoices = value;
			OnPropertyChanged();
		}
	}

	public IlInstructionChoice? SelectedBranchTarget
	{
		get => _selectedBranchTarget;
		set
		{
			if (ReferenceEquals(_selectedBranchTarget, value))
				return;
			_selectedBranchTarget = value;
			OnPropertyChanged();
			if (_syncing || value is null)
				return;
			if (ReferenceEquals(_model.BranchTarget, value.Instruction))
				return;
			_owner.RecordUndo();
			_model.BranchTarget = value.Instruction;
			_owner.OnInstructionOperandEdited(this);
		}
	}

	public IReadOnlyList<IlLocalChoice> LocalChoices
	{
		get => _localChoices;
		private set
		{
			_localChoices = value;
			OnPropertyChanged();
		}
	}

	public IlLocalChoice? SelectedLocal
	{
		get => _selectedLocal;
		set
		{
			if (ReferenceEquals(_selectedLocal, value))
				return;
			_selectedLocal = value;
			OnPropertyChanged();
			if (_syncing || value is null)
				return;
			if (ReferenceEquals(_model.Local, value.Local))
				return;
			_owner.RecordUndo();
			_model.Local = value.Local;
			_owner.OnInstructionOperandEdited(this);
		}
	}

	public IReadOnlyList<IlParameterChoice> ParameterChoices
	{
		get => _parameterChoices;
		private set
		{
			_parameterChoices = value;
			OnPropertyChanged();
		}
	}

	public IlParameterChoice? SelectedParameter
	{
		get => _selectedParameter;
		set
		{
			if (ReferenceEquals(_selectedParameter, value))
				return;
			_selectedParameter = value;
			OnPropertyChanged();
			if (_syncing || value is null)
				return;
			if (_model.ParameterIndex == value.Parameter.Index)
				return;
			_owner.RecordUndo();
			_model.ParameterIndex = value.Parameter.Index;
			_owner.OnInstructionOperandEdited(this);
		}
	}

	private async Task ExecuteEditOperandAsync()
	{
		if (IsSwitchOperand)
			await _owner.EditSwitchTargetsAsync(this);
		else if (IsStringOperand)
			await _owner.EditUserStringOperandAsync(this);
		else if (IsTokenOperand)
			await _owner.EditTokenOperandAsync(this);
	}

	private bool TryApplyOperandText(string text, out string error)
	{
		error = "";
		try
		{
			switch (_model.OperandKind)
			{
				case IlOperandKind.SByte:
					if (!TryParseInteger(text, out var sb) || sb < sbyte.MinValue || sb > sbyte.MaxValue)
					{
						error = Localization.T("Expected an 8-bit signed integer (sbyte).");
						return false;
					}
					_owner.RecordUndo();
					_model.SByteValue = (sbyte)sb;
					return true;
				case IlOperandKind.Byte:
					if (!TryParseInteger(text, out var bv) || bv < byte.MinValue || bv > byte.MaxValue)
					{
						error = Localization.T("Expected an 8-bit unsigned integer (byte).");
						return false;
					}
					_owner.RecordUndo();
					_model.ByteValue = (byte)bv;
					return true;
				case IlOperandKind.Int32:
					if (!TryParseInteger(text, out var i32) || i32 < int.MinValue || i32 > uint.MaxValue)
					{
						error = Localization.T("Expected a 32-bit integer (int32/uint32).");
						return false;
					}
					_owner.RecordUndo();
					_model.Int32Value = unchecked((int)i32);
					return true;
				case IlOperandKind.Int64:
					if (!TryParseInteger64(text, out var i64))
					{
						error = Localization.T("Expected a 64-bit integer (int64/uint64).");
						return false;
					}
					_owner.RecordUndo();
					_model.Int64Value = unchecked((long)i64);
					return true;
				case IlOperandKind.Single:
					if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var f))
					{
						error = Localization.T("Expected a 32-bit floating point number.");
						return false;
					}
					_owner.RecordUndo();
					_model.SingleValue = f;
					return true;
				case IlOperandKind.Double:
					if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
					{
						error = Localization.T("Expected a 64-bit floating point number.");
						return false;
					}
					_owner.RecordUndo();
					_model.DoubleValue = d;
					return true;
				case IlOperandKind.String:
					_owner.RecordUndo();
					_model.StringValue = text;
					return true;
				default:
					error = Localization.T("This operand type is edited with the operand picker.");
					return false;
			}
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private bool TryApplyTokenInput(string text, out uint token, out string error)
	{
		token = 0;
		error = "";
		var trimmed = (text ?? "").Trim();
		if (trimmed.Length == 0)
		{
			error = Localization.T("Enter a metadata token (0x...) or member name.");
			return false;
		}
		if (TryParseTokenText(trimmed, out token))
		{
			if (_owner.ValidateTokenForKind(_model.OperandKind, token, out error))
				return true;
			return false;
		}
		// Resolve by member name against the module's token candidates.
		var candidates = IlMethodEditor.EnumerateTokenCandidates(_owner.Assembly, _model.OperandKind);
		var exact = candidates.Where(c =>
			string.Equals(c.Display, trimmed, StringComparison.OrdinalIgnoreCase) ||
			string.Equals(c.Display.Split(" /* ")[0].Trim(), trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
		var matches = exact.Count > 0
			? exact
			: candidates.Where(c => c.Display.Contains(trimmed, StringComparison.OrdinalIgnoreCase)).ToList();
		if (matches.Count == 0)
		{
			error = string.Format(CultureInfo.CurrentCulture, Localization.T("'{0}' is not a valid metadata token or member name."), trimmed);
			return false;
		}
		if (matches.Count > 1)
		{
			error = string.Format(CultureInfo.CurrentCulture, Localization.T("'{0}' matches {1} members; enter a token or use the picker."), trimmed, matches.Count);
			return false;
		}
		token = matches[0].Token;
		return _owner.ValidateTokenForKind(_model.OperandKind, token, out error);
	}

	private static bool TryParseTokenText(string text, out uint token)
	{
		token = 0;
		var m = Regex.Match(text, @"^0[xX]([0-9A-Fa-f]{1,8})$");
		if (m.Success)
			return uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out token);
		m = Regex.Match(text, @"\b0[xX]([0-9A-Fa-f]{1,8})\b");
		if (m.Success)
			return uint.TryParse(m.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out token);
		return uint.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out token);
	}

	private static bool TryParseInteger(string text, out long value)
	{
		text = (text ?? "").Trim();
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			if (uint.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
			{
				value = hex;
				return true;
			}
			value = 0;
			return false;
		}
		if (text.StartsWith("-0x", StringComparison.OrdinalIgnoreCase))
		{
			if (uint.TryParse(text[3..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var nhex))
			{
				value = -(long)nhex;
				return true;
			}
			value = 0;
			return false;
		}
		return long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}

	private static bool TryParseInteger64(string text, out ulong value)
	{
		text = (text ?? "").Trim();
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return ulong.TryParse(text[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
		if (text.StartsWith("-", StringComparison.Ordinal))
		{
			if (long.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var l))
			{
				value = unchecked((ulong)l);
				return true;
			}
			value = 0;
			return false;
		}
		return ulong.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}

	private string FormatEditableOperandText()
	{
		return _model.OperandKind switch
		{
			IlOperandKind.SByte => _model.SByteValue.ToString(CultureInfo.InvariantCulture),
			IlOperandKind.Byte => _model.ByteValue.ToString(CultureInfo.InvariantCulture),
			IlOperandKind.Int32 => _model.Int32Value.ToString(CultureInfo.InvariantCulture),
			IlOperandKind.Int64 => _model.Int64Value.ToString(CultureInfo.InvariantCulture),
			IlOperandKind.Single => _model.SingleValue.ToString("R", CultureInfo.InvariantCulture),
			IlOperandKind.Double => _model.DoubleValue.ToString("R", CultureInfo.InvariantCulture),
			IlOperandKind.String => _model.StringValue ?? "",
			_ => "",
		};
	}

	internal void RefreshFromModel(bool updateOperandText, bool clearErrors)
	{
		_syncing = true;
		try
		{
			OnPropertyChanged(nameof(Index));
			OnPropertyChanged(nameof(IndexText));
			OnPropertyChanged(nameof(OffsetText));
			OnPropertyChanged(nameof(Label));
			OnPropertyChanged(nameof(StackDepthText));
			OnPropertyChanged(nameof(OperandHint));
			OnPropertyChanged(nameof(IsTextOperand));
			OnPropertyChanged(nameof(IsStringOperand));
			OnPropertyChanged(nameof(IsTokenOperand));
			OnPropertyChanged(nameof(IsBranchTargetOperand));
			OnPropertyChanged(nameof(IsSwitchOperand));
			OnPropertyChanged(nameof(IsLocalOperand));
			OnPropertyChanged(nameof(IsParameterOperand));
			OnPropertyChanged(nameof(IsNoOperand));
			OnPropertyChanged(nameof(ShowEditButton));
			OnPropertyChanged(nameof(EditOperandButtonText));
			OnPropertyChanged(nameof(SwitchTargetsSummary));
			OnPropertyChanged(nameof(TokenDisplay));

			_selectedOpCode = _owner.GetOpCodeChoice(_model.OpCode);
			OnPropertyChanged(nameof(SelectedOpCode));

			if (clearErrors)
			{
				_operandError = "";
				_tokenError = "";
				OnPropertyChanged(nameof(OperandError));
				OnPropertyChanged(nameof(HasOperandError));
				OnPropertyChanged(nameof(OperandErrorDisplay));
			}

			if (updateOperandText && (clearErrors || !HasOperandError))
			{
				_operandText = FormatEditableOperandText();
				OnPropertyChanged(nameof(OperandText));
			}
			if (clearErrors || string.IsNullOrEmpty(_tokenError))
			{
				_tokenInput = _model.MetadataToken == 0 ? "" : $"0x{_model.MetadataToken:X8}";
				OnPropertyChanged(nameof(TokenInput));
			}

			RefreshChoices();
		}
		finally
		{
			_syncing = false;
		}
	}

	private void RefreshChoices()
	{
		if (_model.OperandKind == IlOperandKind.BranchTarget)
		{
			var branchChoices = new List<IlInstructionChoice> { new(null) };
			foreach (var instr in _owner.Model.Instructions)
				branchChoices.Add(new IlInstructionChoice(instr));
			BranchTargetChoices = branchChoices;
			_selectedBranchTarget = branchChoices.FirstOrDefault(c => ReferenceEquals(c.Instruction, _model.BranchTarget));
			OnPropertyChanged(nameof(SelectedBranchTarget));
		}
		else
		{
			_selectedBranchTarget = null;
		}

		if (_model.OperandKind == IlOperandKind.Local)
		{
			var localChoices = new List<IlLocalChoice> { new(null) };
			foreach (var local in _owner.Model.Locals)
				localChoices.Add(new IlLocalChoice(local));
			LocalChoices = localChoices;
			_selectedLocal = localChoices.FirstOrDefault(c => ReferenceEquals(c.Local, _model.Local));
			OnPropertyChanged(nameof(SelectedLocal));
		}
		else
		{
			_selectedLocal = null;
		}

		if (_model.OperandKind == IlOperandKind.Parameter)
		{
			var paramChoices = _owner.Model.Parameters.Select(p => new IlParameterChoice(p)).ToList();
			ParameterChoices = paramChoices;
			_selectedParameter = paramChoices.FirstOrDefault(p => p.Parameter.Index == _model.ParameterIndex);
			OnPropertyChanged(nameof(SelectedParameter));
		}
		else
		{
			_selectedParameter = null;
		}
	}

	public void ApplyOperandText(string text) => OperandText = text;
	public void SetToken(uint token)
	{
		if (!_owner.ValidateTokenForKind(_model.OperandKind, token, out var error))
		{
			_tokenError = error;
			OnPropertyChanged(nameof(OperandError));
			OnPropertyChanged(nameof(HasOperandError));
			return;
		}
		_owner.RecordUndo();
		_tokenError = "";
		_model.MetadataToken = token;
		_owner.OnInstructionOperandEdited(this);
	}

	public void SelectOpCode(Code code)
	{
		var choice = OpCodeChoices.FirstOrDefault(c => c.OpCode.Code == code);
		if (choice is not null)
			SelectedOpCode = choice;
	}

	public void SelectBranchTargetIndex(int index)
	{
		var choice = BranchTargetChoices.FirstOrDefault(c => c.Instruction?.Index == index && (index >= 0 || c.Instruction is null));
		SelectedBranchTarget = choice;
	}

	public void SelectLocalIndex(int index)
	{
		var choice = LocalChoices.FirstOrDefault(c => c.Local?.Index == index && (index >= 0 || c.Local is null));
		SelectedLocal = choice;
	}

	public void SelectParameterIndex(int index)
	{
		var choice = ParameterChoices.FirstOrDefault(c => c.Parameter.Index == index);
		if (choice is not null)
			SelectedParameter = choice;
	}

	public void SetSwitchTargetIndices(params int[] indices)
	{
		_owner.RecordUndo();
		_model.SetSwitchTargets(indices);
		_owner.OnInstructionOperandEdited(this);
	}
}

/// <summary>One editable local variable row.</summary>
public sealed class IlLocalRowViewModel : ObservableObject
{
	private readonly IlInstructionsViewModel _owner;
	private readonly IlLocalModel _model;

	public IlLocalRowViewModel(IlInstructionsViewModel owner, IlLocalModel model)
	{
		_owner = owner;
		_model = model;
	}

	public IlLocalModel Model => _model;
	public string IndexText => _model.Index.ToString(CultureInfo.InvariantCulture);

	public string Name
	{
		get => _model.Name ?? "";
		set
		{
			var text = value ?? "";
			if ((_model.Name ?? "") == text)
				return;
			_owner.RecordUndo();
			_model.Name = text;
			OnPropertyChanged();
			_owner.OnLocalEdited();
		}
	}

	public string TypeText
	{
		get => _model.TypeText ?? "";
		set
		{
			var text = value ?? "";
			if ((_model.TypeText ?? "") == text)
				return;
			_owner.RecordUndo();
			_model.TypeText = text;
			OnPropertyChanged();
			_owner.OnLocalEdited();
		}
	}

	public bool IsPinned
	{
		get => _model.IsPinned;
		set
		{
			if (_model.IsPinned == value)
				return;
			_owner.RecordUndo();
			_model.IsPinned = value;
			OnPropertyChanged();
			_owner.OnLocalEdited();
		}
	}

	public bool DebuggerHidden
	{
		get => _model.DebuggerHidden;
		set
		{
			if (_model.DebuggerHidden == value)
				return;
			_owner.RecordUndo();
			_model.DebuggerHidden = value;
			OnPropertyChanged();
			_owner.OnLocalEdited();
		}
	}

	internal void RefreshFromModel()
	{
		OnPropertyChanged(nameof(IndexText));
		OnPropertyChanged(nameof(Name));
		OnPropertyChanged(nameof(TypeText));
		OnPropertyChanged(nameof(IsPinned));
		OnPropertyChanged(nameof(DebuggerHidden));
	}
}

/// <summary>One editable exception handler row.</summary>
public sealed class IlExceptionHandlerRowViewModel : ObservableObject
{
	private readonly IlInstructionsViewModel _owner;
	private readonly IlExceptionHandlerModel _model;
	private bool _syncing;
	private IlInstructionChoice? _selectedTryStart;
	private IlInstructionChoice? _selectedTryEnd;
	private IlInstructionChoice? _selectedFilterStart;
	private IlInstructionChoice? _selectedHandlerStart;
	private IlInstructionChoice? _selectedHandlerEnd;
	private IlHandlerTypeChoice? _selectedHandlerType;

	public IlExceptionHandlerRowViewModel(IlInstructionsViewModel owner, IlExceptionHandlerModel model)
	{
		_owner = owner;
		_model = model;
		RefreshFromModel();
	}

	public IlExceptionHandlerModel Model => _model;
	public string IndexText => _owner.Model.ExceptionHandlers.IndexOf(_model).ToString(CultureInfo.InvariantCulture);
	public ObservableCollection<IlInstructionChoice> InstructionChoices => _owner.InstructionChoices;
	public IReadOnlyList<IlHandlerTypeChoice> HandlerTypeChoices => _owner.HandlerTypeChoices;

	public IlInstructionChoice? SelectedTryStart { get => _selectedTryStart; set => SetEndpoint(ref _selectedTryStart, value, (m, v) => m.TryStart = v, nameof(SelectedTryStart)); }
	public IlInstructionChoice? SelectedTryEnd { get => _selectedTryEnd; set => SetEndpoint(ref _selectedTryEnd, value, (m, v) => m.TryEnd = v, nameof(SelectedTryEnd)); }
	public IlInstructionChoice? SelectedFilterStart { get => _selectedFilterStart; set => SetEndpoint(ref _selectedFilterStart, value, (m, v) => m.FilterStart = v, nameof(SelectedFilterStart)); }
	public IlInstructionChoice? SelectedHandlerStart { get => _selectedHandlerStart; set => SetEndpoint(ref _selectedHandlerStart, value, (m, v) => m.HandlerStart = v, nameof(SelectedHandlerStart)); }
	public IlInstructionChoice? SelectedHandlerEnd { get => _selectedHandlerEnd; set => SetEndpoint(ref _selectedHandlerEnd, value, (m, v) => m.HandlerEnd = v, nameof(SelectedHandlerEnd)); }

	private void SetEndpoint(ref IlInstructionChoice? field, IlInstructionChoice? value, Action<IlExceptionHandlerModel, IlInstructionModel?> apply, string propertyName)
	{
		if (value is null || ReferenceEquals(field, value))
			return;
		field = value;
		OnPropertyChanged(propertyName);
		if (_syncing)
			return;
		_owner.RecordUndo();
		apply(_model, value.Instruction);
		_owner.OnExceptionHandlerEdited(this);
	}

	public IlHandlerTypeChoice? SelectedHandlerType
	{
		get => _selectedHandlerType;
		set
		{
			if (value is null || ReferenceEquals(_selectedHandlerType, value))
				return;
			_selectedHandlerType = value;
			OnPropertyChanged();
			if (_syncing)
				return;
			if (_model.HandlerType == value.HandlerType)
				return;
			_owner.RecordUndo();
			_model.HandlerType = value.HandlerType;
			OnPropertyChanged(nameof(CatchTypeEnabled));
			_owner.OnExceptionHandlerEdited(this);
		}
	}

	public bool CatchTypeEnabled => _model.HandlerType == ExceptionHandlerType.Catch;

	public string CatchTypeText
	{
		get => _model.CatchTypeText ?? "";
		set
		{
			var text = value ?? "";
			if ((_model.CatchTypeText ?? "") == text)
				return;
			_owner.RecordUndo();
			_model.CatchTypeText = text;
			OnPropertyChanged();
			_owner.OnExceptionHandlerEdited(this);
		}
	}

	internal void RefreshFromModel()
	{
		_syncing = true;
		try
		{
			OnPropertyChanged(nameof(IndexText));
			_selectedTryStart = InstructionChoices.FirstOrDefault(c => ReferenceEquals(c.Instruction, _model.TryStart));
			_selectedTryEnd = InstructionChoices.FirstOrDefault(c => ReferenceEquals(c.Instruction, _model.TryEnd));
			_selectedFilterStart = InstructionChoices.FirstOrDefault(c => ReferenceEquals(c.Instruction, _model.FilterStart));
			_selectedHandlerStart = InstructionChoices.FirstOrDefault(c => ReferenceEquals(c.Instruction, _model.HandlerStart));
			_selectedHandlerEnd = InstructionChoices.FirstOrDefault(c => ReferenceEquals(c.Instruction, _model.HandlerEnd));
			_selectedHandlerType = HandlerTypeChoices.FirstOrDefault(c => c.HandlerType == _model.HandlerType);
			OnPropertyChanged(nameof(SelectedTryStart));
			OnPropertyChanged(nameof(SelectedTryEnd));
			OnPropertyChanged(nameof(SelectedFilterStart));
			OnPropertyChanged(nameof(SelectedHandlerStart));
			OnPropertyChanged(nameof(SelectedHandlerEnd));
			OnPropertyChanged(nameof(SelectedHandlerType));
			OnPropertyChanged(nameof(CatchTypeEnabled));
			OnPropertyChanged(nameof(CatchTypeText));
		}
		finally
		{
			_syncing = false;
		}
	}
}

/// <summary>One validation issue row.</summary>
public sealed class IlValidationIssueRowViewModel : ObservableObject
{
	private readonly IlInstructionsViewModel _owner;

	public IlValidationIssueRowViewModel(IlInstructionsViewModel owner, IlValidationIssue issue)
	{
		_owner = owner;
		Issue = issue;
		GoToCommand = new RelayCommand(GoTo, () => Issue.InstructionIndex >= 0);
	}

	public IlValidationIssue Issue { get; }
	public int InstructionIndex => Issue.InstructionIndex;
	public string InstructionIndexText => Issue.InstructionIndex < 0 ? "" : Issue.InstructionIndex.ToString(CultureInfo.InvariantCulture);
	public string Message => Issue.Message;
	public string KindText => Issue.Kind.ToString();
	public string SeverityText => Issue.IsError ? Localization.T("Error") : Localization.T("Warning");
	public bool IsError => Issue.IsError;
	public bool IsWarning => !Issue.IsError;
	public RelayCommand GoToCommand { get; }

	private void GoTo() => _owner.SelectInstructionIndex(Issue.InstructionIndex, switchToInstructionsTab: true);
}

/// <summary>
/// View model behind the Avalonia IL Instructions dialog. Owns an editable
/// <see cref="IlMethodBodyModel"/>, exposes row view models and commands and applies edits through
/// <see cref="IlMethodEditor"/>.
/// </summary>
public sealed class IlInstructionsViewModel : ObservableObject
{
	private readonly IlMethodEditor _editor;
	private readonly LoadedAssembly _assembly;
	private readonly int _methodToken;
	private IlMethodBodyModel _body;
	private readonly List<IlMethodBodyModel> _undoStack = new();
	private readonly List<IlMethodBodyModel> _redoStack = new();
	private bool _suppressUndo;
	private bool _isApplying;
	private string _findText = "";
	private string _findStatus = "";
	private readonly List<int> _findMatches = new();
	private int _findMatchIndex = -1;
	private IlInstructionRowViewModel? _selectedInstruction;
	private IlLocalRowViewModel? _selectedLocal;
	private IlExceptionHandlerRowViewModel? _selectedExceptionHandler;
	private string _maxStackText = "";
	private string _maxStackError = "";
	private string _headerSizeText = "";
	private string _localVarSigTokText = "";
	private string _nativeRvaText = "";
	private string _headerFieldError = "";
	private string _lastCopiedText = "";
	private string _loadError = "";
	private string _applyError = "";
	private string _statusText = "";
	private int _selectedTabIndex;
	private int _choiceVersion;

	public IlInstructionsViewModel(LoadedAssembly assembly, int methodToken, IlMethodEditor? editor = null)
	{
		_assembly = assembly ?? throw new ArgumentNullException(nameof(assembly));
		_methodToken = methodToken;
		_editor = editor ?? new IlMethodEditor();
		OpCodeChoices = BuildOpCodeChoices();
		HandlerTypeChoices = new[]
		{
			ExceptionHandlerType.Catch,
			ExceptionHandlerType.Filter,
			ExceptionHandlerType.Finally,
			ExceptionHandlerType.Fault,
		}.Select(t => new IlHandlerTypeChoice(t)).ToArray();

		try
		{
			_body = _editor.Load(assembly, methodToken);
		}
		catch (Exception ex)
		{
			_loadError = ex.Message;
			_body = CreateEmptyModel(assembly, methodToken, ex.Message);
		}
		_maxStackText = _body.MaxStack.ToString(CultureInfo.InvariantCulture);
		SyncHeaderFieldsFromModel();

		AddInstructionCommand = new RelayCommand(AddInstruction, () => IsEditable);
		AddInstructionBeforeCommand = new RelayCommand(AddInstructionBefore, () => IsEditable);
		RemoveInstructionCommand = new RelayCommand(RemoveInstruction, () => IsEditable && GetTargetRows().Count > 0);
		MoveUpCommand = new RelayCommand(() => MoveInstruction(-1), () => IsEditable && GetTargetRows().Any(r => r.Index > 0));
		MoveDownCommand = new RelayCommand(() => MoveInstruction(1), () => IsEditable && GetTargetRows().Any(r => r.Index < _body.Instructions.Count - 1));
		DuplicateInstructionCommand = new RelayCommand(DuplicateInstruction, () => IsEditable && GetTargetRows().Count > 0);
		ReplaceWithNopCommand = new RelayCommand(ReplaceWithNop, () => IsEditable && GetTargetRows().Any(r => r.Model.OpCode.Code != Code.Nop));
		ReplaceWithMultipleNopsCommand = new RelayCommand(ReplaceWithMultipleNops, () => IsEditable && GetTargetRows().Any(r => r.Model.OpCode.Code != Code.Nop));
		InvertBranchCommand = new RelayCommand(InvertBranch, () => IsEditable && GetTargetRows().Any(r => InvertBcc(r.Model.OpCode.Code) is not null));
		ConvertBranchToUnconditionalCommand = new RelayCommand(ConvertBranchToUnconditional, () => IsEditable && GetTargetRows().Any(r => GetBccPopCount(r.Model.OpCode.Code) > 0));
		RemoveInstructionAndAddPopsCommand = new RelayCommand(RemoveInstructionAndAddPops, () => IsEditable && GetTargetRows().Any(r => IlMethodEditor.CanRemoveInstructionAndAddPops(_body, r.Model)));
		RecalculateMaxStackCommand = new RelayCommand(RecalculateMaxStack, () => IsEditable && _body.Instructions.Count > 0);
		FindNextCommand = new RelayCommand(() => Find(1), () => _findMatches.Count > 0);
		FindPreviousCommand = new RelayCommand(() => Find(-1), () => _findMatches.Count > 0);
		AddLocalCommand = new RelayCommand(AddLocal, () => IsEditable);
		RemoveLocalCommand = new RelayCommand(RemoveLocal, () => IsEditable && SelectedLocal is not null);
		AddExceptionHandlerCommand = new RelayCommand(AddExceptionHandler, () => IsEditable);
		RemoveExceptionHandlerCommand = new RelayCommand(RemoveExceptionHandler, () => IsEditable && SelectedExceptionHandler is not null);
		UndoCommand = new RelayCommand(Undo, () => CanUndo);
		RedoCommand = new RelayCommand(Redo, () => CanRedo);
		ResetCommand = new RelayCommand(Reset);
		SimplifyAllCommand = new RelayCommand(SimplifyAll, () => IsEditable && _body.Instructions.Count > 0);
		OptimizeAllCommand = new RelayCommand(OptimizeAll, () => IsEditable && _body.Instructions.Count > 0);
		CopyMetadataTokensCommand = new RelayCommand(() => _ = CopyMetadataTokensAsync(), () => GetTargetRows().Any(r => r.IsTokenOperand));
		CopyRvasCommand = new RelayCommand(() => _ = CopyRvasAsync(), () => GetTargetRows().Count > 0 || _body.Instructions.Count > 0);
		CopyFileOffsetsCommand = new RelayCommand(() => _ = CopyFileOffsetsAsync(), () => GetTargetRows().Count > 0 || _body.Instructions.Count > 0);

		RebuildRows();
		RecomputeValidation(updateInstructionText: true);
	}

	public event EventHandler<IlEditResult>? Applied;

	public LoadedAssembly Assembly => _assembly;
	public int MethodToken => _methodToken;
	public IlMethodBodyModel Model => _body;
	public bool IsEditable => _body.IsEditable;
	public string NotEditableReason => _body.NotEditableReason ?? "";
	public bool HasNotEditableMessage => !_body.IsEditable;
	public string MethodHeaderDisplay => _body.HeaderDisplay;
	public string MethodSignature => _body.MethodSignature;
	public string DeclaringTypeName => _body.DeclaringTypeName;
	public string MethodTokenText => $"0x{_methodToken:X8}";
	public string BodyKindText => _body.BodyKind switch
	{
		IlBodyKind.Cil => Localization.T("IL (CIL)"),
		IlBodyKind.Native => Localization.T("Native"),
		_ => Localization.T("None"),
	};
	public string CodeTypeText => _body.CodeTypeText;
	/// <summary>Computed from the loaded image; read-only. Header size/body edits are applied by the writer.</summary>
	public string HeaderRvaText => $"0x{_body.HeaderRva:X8}";
	public string HeaderFileOffsetText => $"0x{_body.HeaderFileOffset:X}";
	/// <summary>Computed body RVA; read-only.</summary>
	public string RvaText => $"0x{_body.Rva:X8}";
	/// <summary>Computed body file offset; read-only.</summary>
	public string FileOffsetText => $"0x{_body.FileOffset:X}";
	public string LocalVarSigTokText { get => _localVarSigTokText; set => SetHexUInt32Field(value, v => _body.LocalVarSigTok = v, ref _localVarSigTokText, nameof(LocalVarSigTokText)); }
	public string HeaderSizeText
	{
		get => _headerSizeText;
		set
		{
			var text = value ?? "";
			if (_headerSizeText == text) return;
			_headerSizeText = text;
			OnPropertyChanged();
			if (ushort.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) && v <= 255)
			{
				_headerFieldError = "";
				if (_body.HeaderSize != v) { RecordUndo(); _body.HeaderSize = v; }
			}
			else _headerFieldError = Localization.T("HeaderSize must be an integer between 0 and 255.");
			RecomputeValidation();
		}
	}
	public string NativeRvaText { get => _nativeRvaText; set => SetHexUInt32Field(value, v => _body.NativeRva = v, ref _nativeRvaText, nameof(NativeRvaText)); }
	public string HeaderFieldError => _headerFieldError;
	public bool HasHeaderFieldError => !string.IsNullOrEmpty(_headerFieldError);

	private void SetHexUInt32Field(string? value, Action<uint> apply, ref string field, string propertyName)
	{
		var text = value ?? "";
		if (field == text) return;
		field = text;
		OnPropertyChanged(propertyName);
		if (TryParseHexUInt32(text, out var v))
		{
			_headerFieldError = "";
			RecordUndo();
			apply(v);
		}
		else
			_headerFieldError = Localization.T("Value must be a hexadecimal (0x...) or decimal unsigned 32-bit integer.");
		RecomputeValidation();
	}

	private static bool TryParseHexUInt32(string? text, out uint value)
	{
		var t = (text ?? "").Trim();
		if (t.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			return uint.TryParse(t[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out value);
		return uint.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out value);
	}

	private void SyncHeaderFieldsFromModel()
	{
		_headerSizeText = _body.HeaderSize.ToString(CultureInfo.InvariantCulture);
		_localVarSigTokText = $"0x{_body.LocalVarSigTok:X8}";
		_nativeRvaText = $"0x{_body.NativeRva:X8}";
		_headerFieldError = "";
	}

	public IReadOnlyList<string> BodyKindItems { get; } = new[] { "None", "IL (CIL)", "Native" }.Select(Localization.T).ToArray();
	public bool IsNativeBody => _body.BodyKind == IlBodyKind.Native;
	public bool IsCilBody => _body.BodyKind == IlBodyKind.Cil;
	public bool IsNoneBody => _body.BodyKind == IlBodyKind.None;
	public bool CanSwitchBodyType => !HasLoadError;
	public int BodyKindIndex
	{
		get => (int)_body.BodyKind;
		set
		{
			var idx = Math.Clamp(value, 0, 2);
			if ((int)_body.BodyKind == idx)
				return;
			RecordUndo();
			_body.BodyKind = (IlBodyKind)idx;
			if (idx == 1 && _body.Instructions.Count == 0)
			{
				// Create a minimal valid CIL body for body-less methods.
				var retType = (_body.ReturnTypeText ?? "").Trim();
				if (retType is not ("void" or "System.Void"))
				{
					if (retType is "bool" or "System.Boolean" or "char" or "System.Char" or "sbyte" or "System.SByte" or
						"byte" or "System.Byte" or "short" or "System.Int16" or "ushort" or "System.UInt16" or
						"int" or "System.Int32" or "uint" or "System.UInt32" or "long" or "System.Int64" or
						"ulong" or "System.UInt64" or "float" or "System.Single" or "double" or "System.Double")
						_body.AddInstruction(OpCodes.Ldc_I4_0);
					else
						_body.AddInstruction(OpCodes.Ldnull);
				}
				_body.AddInstruction(OpCodes.Ret);
				_body.Renumber();
			}
			if (_body.BodyKind == IlBodyKind.Native && _body.NativeRva == 0)
				_body.NativeRva = 0;
			SyncHeaderFieldsFromModel();
			OnPropertyChanged(nameof(BodyKindIndex));
			OnPropertyChanged(nameof(BodyKindText));
			OnPropertyChanged(nameof(IsEditable));
			OnPropertyChanged(nameof(IsNativeBody));
			OnPropertyChanged(nameof(IsCilBody));
			OnPropertyChanged(nameof(IsNoneBody));
			OnPropertyChanged(nameof(HasNotEditableMessage));
			OnPropertyChanged(nameof(NotEditableReason));
			OnPropertyChanged(nameof(CanApply));
			OnPropertyChanged(nameof(HeaderSizeText));
			OnPropertyChanged(nameof(LocalVarSigTokText));
			OnPropertyChanged(nameof(HeaderRvaText));
			OnPropertyChanged(nameof(RvaText));
			OnPropertyChanged(nameof(FileOffsetText));
			OnPropertyChanged(nameof(NativeRvaText));
			RebuildRows();
			RecomputeValidation(updateInstructionText: true);
		}
	}
	public string LoadError => _loadError;
	public bool HasLoadError => !string.IsNullOrEmpty(_loadError);
	public string ApplyError { get => _applyError; private set { if (SetProperty(ref _applyError, value ?? "")) OnPropertyChanged(nameof(HasApplyError)); } }
	public bool HasApplyError => !string.IsNullOrEmpty(_applyError);
	public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value ?? ""); }
	public IlEditResult? LastApplyResult { get; private set; }
	public IReadOnlyList<IlValidationIssue> CurrentValidationIssues { get; private set; } = Array.Empty<IlValidationIssue>();

	public string ErrorSummary
	{
		get
		{
			if (!string.IsNullOrEmpty(LoadError))
				return LoadError;
			if (!string.IsNullOrEmpty(ApplyError))
				return ApplyError;
			return ErrorsSummary;
		}
	}
	public bool HasErrorSummary => !string.IsNullOrEmpty(ErrorSummary);

	public IReadOnlyList<IlOpCodeChoice> OpCodeChoices { get; }
	public IReadOnlyList<IlHandlerTypeChoice> HandlerTypeChoices { get; }
	public ObservableCollection<IlInstructionRowViewModel> Instructions { get; } = new();
	public ObservableCollection<IlLocalRowViewModel> Locals { get; } = new();
	public ObservableCollection<IlExceptionHandlerRowViewModel> ExceptionHandlers { get; } = new();
	public ObservableCollection<IlValidationIssueRowViewModel> ValidationIssues { get; } = new();
	public ObservableCollection<IlInstructionChoice> InstructionChoices { get; } = new();

	private readonly List<IlInstructionRowViewModel> _selectedInstructions = new();
	public IReadOnlyList<IlInstructionRowViewModel> SelectedInstructions => _selectedInstructions;

	/// <summary>Updates the multi-selection of instruction rows (used by the dialog ListBox).</summary>
	public void SetSelectedInstructions(IEnumerable<IlInstructionRowViewModel> rows)
	{
		_selectedInstructions.Clear();
		if (rows is not null)
		{
			foreach (var row in rows.Distinct())
			{
				if (Instructions.Contains(row))
					_selectedInstructions.Add(row);
			}
		}
		_selectedInstructions.Sort((a, b) => a.Index.CompareTo(b.Index));
		OnPropertyChanged(nameof(SelectedInstructions));
		RaiseCommands();
	}

	private List<IlInstructionRowViewModel> GetTargetRows()
	{
		var list = _selectedInstructions
			.Where(r => Instructions.Contains(r) && r.Index >= 0)
			.Distinct()
			.ToList();
		if (list.Count == 0 && SelectedInstruction is { } sel && Instructions.Contains(sel))
			list.Add(sel);
		list.Sort((a, b) => a.Index.CompareTo(b.Index));
		return list;
	}

	public IlInstructionRowViewModel? SelectedInstruction
	{
		get => _selectedInstruction;
		set
		{
			if (SetProperty(ref _selectedInstruction, value))
			{
				OnPropertyChanged(nameof(SelectedInstructionText));
				OnPropertyChanged(nameof(SelectedMemberRef));
				OnPropertyChanged(nameof(SelectedMethodSpec));
				OnPropertyChanged(nameof(CanEditSelectedSignature));
				RaiseCommands();
			}
		}
	}
	public string SelectedInstructionText => SelectedInstruction is null ? Localization.T("No instruction selected") : string.Format(CultureInfo.CurrentCulture, Localization.T("Instruction #{0} at IL_{1:X4}"), SelectedInstruction.Index, SelectedInstruction.Model.Offset);

	public IlLocalRowViewModel? SelectedLocal
	{
		get => _selectedLocal;
		set
		{
			if (SetProperty(ref _selectedLocal, value))
				RaiseCommands();
		}
	}

	public IlExceptionHandlerRowViewModel? SelectedExceptionHandler
	{
		get => _selectedExceptionHandler;
		set
		{
			if (SetProperty(ref _selectedExceptionHandler, value))
				RaiseCommands();
		}
	}

	public int SelectedTabIndex
	{
		get => _selectedTabIndex;
		set => SetProperty(ref _selectedTabIndex, Math.Clamp(value, 0, 3));
	}

	// Options ------------------------------------------------------------

	public bool KeepOldMaxStack
	{
		get => _body.KeepOldMaxStack;
		set
		{
			if (_body.KeepOldMaxStack == value)
				return;
			RecordUndo();
			_body.KeepOldMaxStack = value;
			OnPropertyChanged();
		}
	}

	public bool InitLocals
	{
		get => _body.InitLocals;
		set
		{
			if (_body.InitLocals == value)
				return;
			RecordUndo();
			_body.InitLocals = value;
			OnPropertyChanged();
		}
	}

	public bool OptimizeMacros
	{
		get => _body.OptimizeMacros;
		set
		{
			if (_body.OptimizeMacros == value)
				return;
			RecordUndo();
			_body.OptimizeMacros = value;
			OnPropertyChanged();
		}
	}

	public bool AutoRelaxBranches
	{
		get => _body.AutoRelaxBranches;
		set
		{
			if (_body.AutoRelaxBranches == value)
				return;
			RecordUndo();
			_body.AutoRelaxBranches = value;
			OnPropertyChanged();
			RecomputeValidation();
		}
	}

	public string MaxStackText
	{
		get => _maxStackText;
		set
		{
			var text = value ?? "";
			if (_maxStackText == text)
				return;
			_maxStackText = text;
			OnPropertyChanged();
			if (ushort.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
			{
				_maxStackError = "";
				if (_body.MaxStack != parsed)
				{
					RecordUndo();
					_body.MaxStack = parsed;
				}
			}
			else
			{
				_maxStackError = Localization.T("MaxStack must be an integer between 0 and 65535.");
			}
			OnPropertyChanged(nameof(MaxStackError));
			RecomputeValidation();
		}
	}
	public string MaxStackError => _maxStackError;
	public bool HasMaxStackError => !string.IsNullOrEmpty(_maxStackError);

	// Undo / redo state --------------------------------------------------

	public bool CanUndo => _undoStack.Count > 0;
	public bool CanRedo => _redoStack.Count > 0;

	// Validation / apply state ------------------------------------------

	public bool HasErrors { get; private set; }
	public bool IsApplying => _isApplying;
	public bool CanApply => (IsEditable || (_body.BodyKind == IlBodyKind.None && _body.BodyKindExplicitlySet)) && !HasErrors && !_isApplying && !HasLoadError;
	public string ErrorsSummary { get; private set; } = "";
	public string ValidationSummary
	{
		get
		{
			var errors = CurrentValidationIssues.Count(i => i.IsError);
			var warnings = CurrentValidationIssues.Count - errors;
			if (errors == 0 && warnings == 0)
				return Localization.T("No problems found.");
			return string.Format(CultureInfo.CurrentCulture, Localization.T("{0} error(s), {1} warning(s)"), errors, warnings);
		}
	}

	// Commands -----------------------------------------------------------

	public RelayCommand AddInstructionCommand { get; }
	public RelayCommand AddInstructionBeforeCommand { get; }
	public RelayCommand RemoveInstructionCommand { get; }
	public RelayCommand MoveUpCommand { get; }
	public RelayCommand MoveDownCommand { get; }
	public RelayCommand DuplicateInstructionCommand { get; }
	public RelayCommand ReplaceWithNopCommand { get; }
	public RelayCommand ReplaceWithMultipleNopsCommand { get; }
	public RelayCommand RemoveInstructionAndAddPopsCommand { get; }
	public RelayCommand InvertBranchCommand { get; }
	public RelayCommand ConvertBranchToUnconditionalCommand { get; }
	public RelayCommand RecalculateMaxStackCommand { get; }
	public RelayCommand FindNextCommand { get; }
	public RelayCommand FindPreviousCommand { get; }
	public RelayCommand AddLocalCommand { get; }
	public RelayCommand RemoveLocalCommand { get; }
	public RelayCommand AddExceptionHandlerCommand { get; }
	public RelayCommand RemoveExceptionHandlerCommand { get; }
	public RelayCommand UndoCommand { get; }
	public RelayCommand RedoCommand { get; }
	public RelayCommand ResetCommand { get; }
	public RelayCommand SimplifyAllCommand { get; }
	public RelayCommand OptimizeAllCommand { get; }
	public RelayCommand CopyMetadataTokensCommand { get; }
	public RelayCommand CopyRvasCommand { get; }
	public RelayCommand CopyFileOffsetsCommand { get; }
	public AssemblyWorkspace? Workspace { get; set; }
	public Func<string, Task>? ClipboardWriter { get; set; }
	public string LastCopiedText { get => _lastCopiedText; private set { if (SetProperty(ref _lastCopiedText, value ?? "")) OnPropertyChanged(nameof(HasLastCopiedText)); } }
	public bool HasLastCopiedText => !string.IsNullOrEmpty(_lastCopiedText);

	public MemberRef? SelectedMemberRef
	{
		get
		{
			if (SelectedInstruction is not { IsTokenOperand: true } row)
				return null;
			try { return _assembly.Module.ResolveToken((int)row.Model.MetadataToken) as MemberRef; }
			catch { return null; }
		}
	}

	public MethodSpec? SelectedMethodSpec
	{
		get
		{
			if (SelectedInstruction is not { IsTokenOperand: true } row)
				return null;
			try { return _assembly.Module.ResolveToken((int)row.Model.MetadataToken) as MethodSpec; }
			catch { return null; }
		}
	}

	public bool CanEditSelectedSignature => SelectedMemberRef is not null || SelectedMethodSpec is not null;

	public void ApplySignatureEditResult(IlInstructionRowViewModel row, IlTokenImportResult result)
	{
		if (!result.Success)
		{
			SetApplyError(result.Error ?? Localization.T("Signature edit failed."));
			return;
		}
		row.SetToken(result.Token);
		SetStatusMessage(string.Format(CultureInfo.CurrentCulture, Localization.T("Updated signature: {0}"), result.Display));
	}

	/// <summary>Applies a newly created metadata token from the New Operand / signature editor flows.</summary>
	public void ApplyCreatedTokenResult(IlInstructionRowViewModel row, IlTokenImportResult result, string what)
	{
		if (!result.Success)
		{
			SetApplyError(result.Error ?? string.Format(CultureInfo.CurrentCulture, Localization.T("Creating {0} failed."), what));
			return;
		}
		RecordUndo();
		row.SetToken(result.Token);
		SetStatusMessage(string.Format(CultureInfo.CurrentCulture, Localization.T("Created {0}: {1}"), what, result.Display));
	}

	/// <summary>Refreshes rows/validation after a cloned-module swap (new MemberRef/MethodSpec/TypeSpec row).</summary>
	public void RefreshAfterModuleTokenSwap()
	{
		// The edited method belongs to the live assembly module that was swapped by the core
		// helper; reload the body so offsets/labels reflect the new module state.
		try
		{
			var reloaded = _editor.Load(_assembly, _methodToken);
			var selectedIndex = SelectedInstruction?.Index ?? -1;
			_body = reloaded;
			_maxStackText = _body.MaxStack.ToString(CultureInfo.InvariantCulture);
			SyncHeaderFieldsFromModel();
			RebuildRows(selectInstruction: selectedIndex >= 0 && selectedIndex < _body.Instructions.Count ? _body.Instructions[selectedIndex] : null);
			RecomputeValidation(updateInstructionText: true);
		}
		catch
		{
			RefreshFromModel();
			RecomputeValidation(updateInstructionText: true);
		}
	}

	// Pickers (wired by the dialog view, overridable in tests) ----------

	public Func<IlOperandKind, IReadOnlyList<IlTokenCandidate>, uint?, Task<uint?>>? TokenPicker { get; set; }
	public Func<IlOperandKind, IReadOnlyList<IlTokenCandidate>, uint?, Task<IlTokenCandidate?>>? TokenCandidatePicker { get; set; }
	public Func<IReadOnlyList<IlUserStringCandidate>, string, Task<string?>>? UserStringPicker { get; set; }
	public Func<IReadOnlyList<IlInstructionChoice>, IReadOnlyList<int>, Task<IReadOnlyList<int>?>>? SwitchTargetPicker { get; set; }

	// Search -------------------------------------------------------------

	public string FindText
	{
		get => _findText;
		set
		{
			var text = value ?? "";
			if (SetProperty(ref _findText, text))
				UpdateFindMatches();
		}
	}

	public string FindStatus
	{
		get => _findStatus;
		private set => SetProperty(ref _findStatus, value);
	}

	// ---------------------------------------------------------------------
	// Model -> row sync
	// ---------------------------------------------------------------------

	private static IlMethodBodyModel CreateEmptyModel(LoadedAssembly assembly, int methodToken, string reason) => new()
	{
		MethodToken = methodToken,
		BodyKind = IlBodyKind.None,
		NotEditableReason = reason,
		MethodName = $"0x{methodToken:X8}",
		MethodSignature = $"0x{methodToken:X8}",
		CodeTypeText = "?",
		SourceModule = assembly.Module,
	};

	private static IReadOnlyList<IlOpCodeChoice> BuildOpCodeChoices()
	{
		var hash = new HashSet<OpCode>();
		foreach (var field in typeof(Code).GetFields())
		{
			if (!field.IsLiteral)
				continue;
			var code = (Code)field.GetValue(null)!;
			var op = code.ToOpCode();
			if (op is not null)
				hash.Add(op);
		}
		var remove = new List<OpCode> { OpCodes.UNKNOWN1, OpCodes.UNKNOWN2 };
		foreach (var r in remove)
			hash.Remove(r);
		var list = new List<OpCode>(hash);
		list.Sort((a, b) => StringComparer.InvariantCultureIgnoreCase.Compare(a.Name, b.Name));
		list.AddRange(remove);
		return list.Select(o => new IlOpCodeChoice(o)).ToArray();
	}

	public IlOpCodeChoice? GetOpCodeChoice(OpCode? opCode)
	{
		if (opCode is null)
			return OpCodeChoices[0];
		var code = opCode.Code;
		return OpCodeChoices.FirstOrDefault(c => c.OpCode.Code == code);
	}

	private void RebuildInstructionChoices()
	{
		InstructionChoices.Clear();
		InstructionChoices.Add(new IlInstructionChoice(null));
		foreach (var instr in _body.Instructions)
			InstructionChoices.Add(new IlInstructionChoice(instr));
		_choiceVersion++;
	}

	private void RebuildRows(IlInstructionModel? selectInstruction = null, IlLocalModel? selectLocal = null, IlExceptionHandlerModel? selectExceptionHandler = null)
	{
		_body.Renumber();
		Instructions.Clear();
		Locals.Clear();
		ExceptionHandlers.Clear();
		RebuildInstructionChoices();
		foreach (var instr in _body.Instructions)
			Instructions.Add(new IlInstructionRowViewModel(this, instr));
		foreach (var local in _body.Locals)
			Locals.Add(new IlLocalRowViewModel(this, local));
		foreach (var eh in _body.ExceptionHandlers)
			ExceptionHandlers.Add(new IlExceptionHandlerRowViewModel(this, eh));

		SelectedInstruction = selectInstruction is not null
			? Instructions.FirstOrDefault(r => ReferenceEquals(r.Model, selectInstruction))
			: null;
		_selectedInstructions.Clear();
		if (SelectedInstruction is { } selectedRow)
			_selectedInstructions.Add(selectedRow);
		OnPropertyChanged(nameof(SelectedInstructions));
		SelectedLocal = selectLocal is not null
			? Locals.FirstOrDefault(r => ReferenceEquals(r.Model, selectLocal))
			: null;
		SelectedExceptionHandler = selectExceptionHandler is not null
			? ExceptionHandlers.FirstOrDefault(r => ReferenceEquals(r.Model, selectExceptionHandler))
			: null;
		UpdateFindMatches();
	}

	/// <summary>Re-runs validation after external row/local edits.</summary>
	public void Revalidate() => RecomputeValidation(updateInstructionText: false);

	public void RefreshFromModel()
	{
		SyncHeaderFieldsFromModel();
		foreach (var row in Instructions)
			row.RefreshFromModel(updateOperandText: false, clearErrors: false);
		foreach (var row in ExceptionHandlers)
			row.RefreshFromModel();
		foreach (var row in Locals)
			row.RefreshFromModel();
	}

	private void RecomputeValidation(bool updateInstructionText = false, bool preserveApplyError = false)
	{
		// The live module object is replaced after signature/token creation swaps; keep the
		// editable body pointed at the current module so its tokens resolve during validation.
		_body.SourceModule = _assembly.Module;
		_body.Renumber();
		var issues = new List<IlValidationIssue>();
		if (_body.IsEditable || _body.BodyKind == IlBodyKind.None)
		{
			var core = _editor.Validate(_body);
			issues.AddRange(core.Issues);
			foreach (var row in Instructions)
			{
				if (row.HasOperandError)
					issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Operand,
						row.OperandError, row.Model.Index));
			}
			if (!string.IsNullOrEmpty(_maxStackError))
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.MaxStackTooSmall, _maxStackError));
			if (!string.IsNullOrEmpty(_headerFieldError))
				issues.Add(new IlValidationIssue(IlIssueSeverity.Error, IlIssueKind.Syntax, _headerFieldError));
		}
		CurrentValidationIssues = issues;
		ValidationIssues.Clear();
		foreach (var issue in issues)
			ValidationIssues.Add(new IlValidationIssueRowViewModel(this, issue));

		HasErrors = issues.Any(i => i.IsError) || !string.IsNullOrEmpty(_loadError);
		ErrorsSummary = HasErrors
			? (issues.FirstOrDefault(i => i.IsError)?.Message ?? _loadError)
			: "";
		if (!preserveApplyError && (!HasErrors || !_body.IsEditable))
			ApplyError = "";

		foreach (var row in Instructions)
			row.RefreshFromModel(updateOperandText: updateInstructionText, clearErrors: false);
		foreach (var row in Locals)
			row.RefreshFromModel();
		foreach (var row in ExceptionHandlers)
			row.RefreshFromModel();

		OnPropertyChanged(nameof(CurrentValidationIssues));
		OnPropertyChanged(nameof(HasErrors));
		OnPropertyChanged(nameof(CanApply));
		OnPropertyChanged(nameof(ErrorsSummary));
		OnPropertyChanged(nameof(ValidationSummary));
		OnPropertyChanged(nameof(HasErrorSummary));
		OnPropertyChanged(nameof(ErrorSummary));
		OnPropertyChanged(nameof(MaxStackError));
		OnPropertyChanged(nameof(HasMaxStackError));
		OnPropertyChanged(nameof(HeaderDisplayString));
		RaiseCommands();
	}

	public string HeaderDisplayString => _body.HeaderDisplay;

	private void RaiseCommands()
	{
		AddInstructionCommand?.RaiseCanExecuteChanged();
		AddInstructionBeforeCommand?.RaiseCanExecuteChanged();
		RemoveInstructionCommand?.RaiseCanExecuteChanged();
		MoveUpCommand?.RaiseCanExecuteChanged();
		MoveDownCommand?.RaiseCanExecuteChanged();
		DuplicateInstructionCommand?.RaiseCanExecuteChanged();
		ReplaceWithNopCommand?.RaiseCanExecuteChanged();
		ReplaceWithMultipleNopsCommand?.RaiseCanExecuteChanged();
		RemoveInstructionAndAddPopsCommand?.RaiseCanExecuteChanged();
		InvertBranchCommand?.RaiseCanExecuteChanged();
		ConvertBranchToUnconditionalCommand?.RaiseCanExecuteChanged();
		RecalculateMaxStackCommand?.RaiseCanExecuteChanged();
		FindNextCommand?.RaiseCanExecuteChanged();
		FindPreviousCommand?.RaiseCanExecuteChanged();
		AddLocalCommand?.RaiseCanExecuteChanged();
		RemoveLocalCommand?.RaiseCanExecuteChanged();
		AddExceptionHandlerCommand?.RaiseCanExecuteChanged();
		RemoveExceptionHandlerCommand?.RaiseCanExecuteChanged();
		UndoCommand?.RaiseCanExecuteChanged();
		RedoCommand?.RaiseCanExecuteChanged();
		SimplifyAllCommand?.RaiseCanExecuteChanged();
		OptimizeAllCommand?.RaiseCanExecuteChanged();
		CopyMetadataTokensCommand?.RaiseCanExecuteChanged();
		CopyRvasCommand?.RaiseCanExecuteChanged();
		CopyFileOffsetsCommand?.RaiseCanExecuteChanged();
		OnPropertyChanged(nameof(CanUndo));
		OnPropertyChanged(nameof(CanRedo));
	}

	// ---------------------------------------------------------------------
	// Undo / redo
	// ---------------------------------------------------------------------

	public void RecordUndo()
	{
		if (_suppressUndo)
			return;
		_undoStack.Add(_body.Clone());
		if (_undoStack.Count > 100)
			_undoStack.RemoveAt(0);
		_redoStack.Clear();
		OnPropertyChanged(nameof(CanUndo));
		OnPropertyChanged(nameof(CanRedo));
		UndoCommand?.RaiseCanExecuteChanged();
		RedoCommand?.RaiseCanExecuteChanged();
	}

	private void Undo()
	{
		if (_undoStack.Count == 0)
			return;
		var state = _undoStack[^1];
		_undoStack.RemoveAt(_undoStack.Count - 1);
		_redoStack.Add(_body.Clone());
		RestoreBody(state);
	}

	private void Redo()
	{
		if (_redoStack.Count == 0)
			return;
		var state = _redoStack[^1];
		_redoStack.RemoveAt(_redoStack.Count - 1);
		_undoStack.Add(_body.Clone());
		RestoreBody(state);
	}

	private void RestoreBody(IlMethodBodyModel state)
	{
		_suppressUndo = true;
		try
		{
			_body = state;
			_body.SourceModule = _assembly.Module;
			_maxStackText = _body.MaxStack.ToString(CultureInfo.InvariantCulture);
			_maxStackError = "";
			SyncHeaderFieldsFromModel();
			OnPropertyChanged(nameof(BodyKindIndex));
			OnPropertyChanged(nameof(IsNativeBody));
			OnPropertyChanged(nameof(IsCilBody));
			OnPropertyChanged(nameof(IsNoneBody));
			OnPropertyChanged(nameof(HeaderSizeText));
			OnPropertyChanged(nameof(LocalVarSigTokText));
			OnPropertyChanged(nameof(HeaderRvaText));
			OnPropertyChanged(nameof(RvaText));
			OnPropertyChanged(nameof(FileOffsetText));
			OnPropertyChanged(nameof(NativeRvaText));
			OnPropertyChanged(nameof(CanApply));
			OnPropertyChanged(nameof(KeepOldMaxStack));
			OnPropertyChanged(nameof(InitLocals));
			OnPropertyChanged(nameof(OptimizeMacros));
			OnPropertyChanged(nameof(AutoRelaxBranches));
			OnPropertyChanged(nameof(MaxStackText));
			OnPropertyChanged(nameof(CanUndo));
			OnPropertyChanged(nameof(CanRedo));
			RebuildRows();
			RecomputeValidation(updateInstructionText: true);
		}
		finally
		{
			_suppressUndo = false;
		}
		RaiseCommands();
	}

	public void Reset()
	{
		try
		{
			_body = _editor.Load(_assembly, _methodToken);
			_loadError = "";
		}
		catch (Exception ex)
		{
			_loadError = ex.Message;
			_body = CreateEmptyModel(_assembly, _methodToken, ex.Message);
		}
		_undoStack.Clear();
		_redoStack.Clear();
		_maxStackText = _body.MaxStack.ToString(CultureInfo.InvariantCulture);
		_maxStackError = "";
		SyncHeaderFieldsFromModel();
		ApplyError = "";
		_statusText = "";
		OnPropertyChanged(nameof(LoadError));
		OnPropertyChanged(nameof(HasLoadError));
		OnPropertyChanged(nameof(IsEditable));
		OnPropertyChanged(nameof(HasNotEditableMessage));
		OnPropertyChanged(nameof(NotEditableReason));
		OnPropertyChanged(nameof(KeepOldMaxStack));
		OnPropertyChanged(nameof(InitLocals));
		OnPropertyChanged(nameof(OptimizeMacros));
		OnPropertyChanged(nameof(AutoRelaxBranches));
		OnPropertyChanged(nameof(MaxStackText));
		OnPropertyChanged(nameof(MethodHeaderDisplay));
		OnPropertyChanged(nameof(MethodSignature));
		OnPropertyChanged(nameof(DeclaringTypeName));
		OnPropertyChanged(nameof(BodyKindText));
		OnPropertyChanged(nameof(BodyKindIndex));
		OnPropertyChanged(nameof(IsNativeBody));
		OnPropertyChanged(nameof(IsCilBody));
		OnPropertyChanged(nameof(IsNoneBody));
		OnPropertyChanged(nameof(CanSwitchBodyType));
		OnPropertyChanged(nameof(CodeTypeText));
		OnPropertyChanged(nameof(HeaderSizeText));
		OnPropertyChanged(nameof(NativeRvaText));
		OnPropertyChanged(nameof(HeaderRvaText));
		OnPropertyChanged(nameof(HeaderFileOffsetText));
		OnPropertyChanged(nameof(RvaText));
		OnPropertyChanged(nameof(FileOffsetText));
		OnPropertyChanged(nameof(LocalVarSigTokText));
		RebuildRows();
		RecomputeValidation(updateInstructionText: true);
	}

	// ---------------------------------------------------------------------
	// Row callbacks
	// ---------------------------------------------------------------------

	internal void OnInstructionOpcodeEdited(IlInstructionRowViewModel row)
	{
		RecomputeValidation(updateInstructionText: true);
	}

	internal void OnInstructionOperandEdited(IlInstructionRowViewModel row)
	{
		RecomputeValidation(updateInstructionText: false);
	}

	internal void OnRowParseErrorChanged()
	{
		RecomputeValidation(updateInstructionText: false);
	}

	internal void OnLocalEdited()
	{
		RecomputeValidation(updateInstructionText: false);
	}

	internal void OnExceptionHandlerEdited(IlExceptionHandlerRowViewModel row)
	{
		RecomputeValidation(updateInstructionText: false);
	}

	// ---------------------------------------------------------------------
	// Instruction commands
	// ---------------------------------------------------------------------

	private void AddInstruction() => InsertInstructionRelative(appendAfter: true, before: false);

	private void AddInstructionBefore() => InsertInstructionRelative(appendAfter: false, before: true);

	private void InsertInstructionRelative(bool appendAfter, bool before)
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows();
		RecordUndo();
		int index;
		if (rows.Count > 0)
			index = before ? rows[0].Index : rows[^1].Index + 1;
		else
			index = _body.Instructions.Count;
		var instr = _body.InsertInstruction(index, OpCodes.Nop);
		RebuildRows(selectInstruction: instr);
		RecomputeValidation(updateInstructionText: true);
	}

	private void RemoveInstruction()
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows();
		if (rows.Count == 0)
			return;
		var firstIndex = rows[0].Index;
		RecordUndo();
		foreach (var row in rows.OrderByDescending(r => r.Index))
			_body.RemoveInstruction(row.Model);
		var select = _body.GetInstruction(Math.Min(firstIndex, _body.Instructions.Count - 1));
		RebuildRows(selectInstruction: select);
		RecomputeValidation(updateInstructionText: true);
	}

	private void MoveInstruction(int delta)
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows();
		if (rows.Count == 0)
			return;
		var ordered = delta < 0 ? rows : rows.OrderByDescending(r => r.Index).ToList();
		var moved = false;
		var anchor = rows[0];
		RecordUndo();
		foreach (var row in ordered)
		{
			var from = row.Model.Index;
			var to = from + delta;
			if (from < 0 || to < 0 || to >= _body.Instructions.Count)
				continue;
			_body.MoveInstruction(from, to);
			moved = true;
		}
		if (!moved)
			return;
		RebuildRows(selectInstruction: anchor.Model);
		RecomputeValidation(updateInstructionText: true);
	}

	private void DuplicateInstruction()
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows();
		if (rows.Count == 0)
			return;
		RecordUndo();
		IlInstructionModel? lastCopy = null;
		foreach (var row in rows.OrderBy(r => r.Index))
		{
			var copy = _body.DuplicateInstruction(row.Model.Index);
			lastCopy = copy;
		}
		RebuildRows(selectInstruction: lastCopy);
		RecomputeValidation(updateInstructionText: true);
	}

	private void ReplaceWithNop()
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows();
		if (rows.Count == 0)
			return;
		RecordUndo();
		foreach (var row in rows)
			row.Model.SetOpCode(OpCodes.Nop);
		RebuildRows(selectInstruction: rows[0].Model);
		RecomputeValidation(updateInstructionText: true);
	}

	private void ReplaceWithMultipleNops()
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows();
		if (rows.Count == 0)
			return;
		RecordUndo();
		foreach (var row in rows.OrderByDescending(r => r.Index))
		{
			if (row.Model.OpCode.Code == Code.Nop)
				continue;
			var size = (int)row.Model.GetInstructionSize();
			var index = row.Model.Index;
			row.Model.SetOpCode(OpCodes.Nop);
			for (var i = 1; i < size; i++)
				_body.InsertInstruction(index + i, OpCodes.Nop);
		}
		RebuildRows(selectInstruction: rows[0].Model);
		RecomputeValidation(updateInstructionText: true);
	}

	private void RemoveInstructionAndAddPops()
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows();
		if (rows.Count == 0)
			return;
		RecordUndo();
		var anchor = rows[0].Model;
		var changed = IlMethodEditor.RemoveInstructionsAndAddPops(_body, rows.Select(r => r.Model));
		if (changed == 0)
			return;
		RebuildRows(selectInstruction: _body.Instructions.Contains(anchor) ? anchor : _body.Instructions.FirstOrDefault());
		RecomputeValidation(updateInstructionText: true);
		SetStatusMessage(changed == 1 ? Localization.T("Removed instruction and added pops.") : string.Format(CultureInfo.CurrentCulture, Localization.T("Removed {0} instructions and added pops."), changed));
	}

	private static Code? InvertBcc(Code code) => code switch
	{
		Code.Beq => Code.Bne_Un,
		Code.Beq_S => Code.Bne_Un_S,
		Code.Bge => Code.Blt,
		Code.Bge_S => Code.Blt_S,
		Code.Bge_Un => Code.Blt_Un,
		Code.Bge_Un_S => Code.Blt_Un_S,
		Code.Bgt => Code.Ble,
		Code.Bgt_S => Code.Ble_S,
		Code.Bgt_Un => Code.Ble_Un,
		Code.Bgt_Un_S => Code.Ble_Un_S,
		Code.Ble => Code.Bgt,
		Code.Ble_S => Code.Bgt_S,
		Code.Ble_Un => Code.Bgt_Un,
		Code.Ble_Un_S => Code.Bgt_Un_S,
		Code.Blt => Code.Bge,
		Code.Blt_S => Code.Bge_S,
		Code.Blt_Un => Code.Bge_Un,
		Code.Blt_Un_S => Code.Bge_Un_S,
		Code.Bne_Un => Code.Beq,
		Code.Bne_Un_S => Code.Beq_S,
		Code.Brfalse => Code.Brtrue,
		Code.Brfalse_S => Code.Brtrue_S,
		Code.Brtrue => Code.Brfalse,
		Code.Brtrue_S => Code.Brfalse_S,
		_ => null,
	};

	private void InvertBranch()
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows().Where(r => InvertBcc(r.Model.OpCode.Code) is not null).ToList();
		if (rows.Count == 0)
			return;
		RecordUndo();
		foreach (var row in rows)
		{
			var code = InvertBcc(row.Model.OpCode.Code);
			if (code is not null)
				row.Model.SetOpCode(code.Value.ToOpCode());
		}
		RebuildRows(selectInstruction: rows[0].Model);
		RecomputeValidation(updateInstructionText: true);
	}

	private static int GetBccPopCount(Code code) => code switch
	{
		Code.Beq or Code.Beq_S or Code.Bge or Code.Bge_S or Code.Bge_Un or Code.Bge_Un_S or
		Code.Bgt or Code.Bgt_S or Code.Bgt_Un or Code.Bgt_Un_S or Code.Ble or Code.Ble_S or
		Code.Ble_Un or Code.Ble_Un_S or Code.Blt or Code.Blt_S or Code.Blt_Un or Code.Blt_Un_S or
		Code.Bne_Un or Code.Bne_Un_S => 2,
		Code.Brfalse or Code.Brfalse_S or Code.Brtrue or Code.Brtrue_S => 1,
		_ => 0,
	};

	private void ConvertBranchToUnconditional()
	{
		if (!IsEditable)
			return;
		var rows = GetTargetRows().Where(r => GetBccPopCount(r.Model.OpCode.Code) > 0).ToList();
		if (rows.Count == 0)
			return;
		RecordUndo();
		IlInstructionModel? lastBr = null;
		foreach (var row in rows.OrderByDescending(r => r.Index))
		{
			var popCount = GetBccPopCount(row.Model.OpCode.Code);
			if (popCount <= 0)
				continue;
			var target = row.Model.BranchTarget;
			var index = row.Model.Index;
			row.Model.SetOpCode(OpCodes.Pop);
			for (var i = 1; i < popCount; i++)
				_body.InsertInstruction(index + i, OpCodes.Pop);
			var br = _body.InsertInstruction(index + popCount, OpCodes.Br);
			br.BranchTarget = target;
			lastBr = br;
		}
		_body.Renumber();
		RebuildRows(selectInstruction: lastBr ?? rows[0].Model);
		RecomputeValidation(updateInstructionText: true);
	}

	private void RecalculateMaxStack()
	{
		if (!IsEditable)
			return;
		var needed = _editor.ComputeRequiredMaxStack(_body);
		if (needed < 0)
			return;
		needed = Math.Min(needed, ushort.MaxValue);
		RecordUndo();
		_body.KeepOldMaxStack = false;
		_body.MaxStack = (ushort)needed;
		_maxStackText = needed.ToString(CultureInfo.InvariantCulture);
		_maxStackError = "";
		OnPropertyChanged(nameof(KeepOldMaxStack));
		OnPropertyChanged(nameof(MaxStackText));
		OnPropertyChanged(nameof(MaxStackError));
		OnPropertyChanged(nameof(HasMaxStackError));
		RecomputeValidation(updateInstructionText: false);
	}

	// ---------------------------------------------------------------------
	// Local / exception handler commands
	// ---------------------------------------------------------------------

	private void AddLocal()
	{
		if (!IsEditable)
			return;
		RecordUndo();
		var local = _body.AddLocal("int", "");
		RebuildRows(selectLocal: local);
		RecomputeValidation(updateInstructionText: false);
		SelectedTabIndex = 1;
	}

	private void RemoveLocal()
	{
		if (!IsEditable || SelectedLocal is not { } sel)
			return;
		RecordUndo();
		_body.RemoveLocal(sel.Model);
		RebuildRows();
		RecomputeValidation(updateInstructionText: false);
		if (Locals.Count > 0)
		{
			SelectedTabIndex = 1;
			SelectedLocal = Locals[0];
		}
	}

	private void AddExceptionHandler()
	{
		if (!IsEditable)
			return;
		RecordUndo();
		var eh = _body.AddExceptionHandler();
		if (_body.Instructions.Count > 0)
		{
			eh.TryStart = _body.Instructions[0];
			if (_body.Instructions.Count > 1)
			{
				eh.TryEnd = _body.Instructions[^1];
				eh.HandlerStart = _body.Instructions[^1];
			}
			else
			{
				eh.HandlerStart = _body.Instructions[0];
			}
		}
		_body.Renumber();
		RebuildRows(selectExceptionHandler: eh);
		RecomputeValidation(updateInstructionText: false);
		SelectedTabIndex = 2;
	}

	private void RemoveExceptionHandler()
	{
		if (!IsEditable || SelectedExceptionHandler is not { } sel)
			return;
		RecordUndo();
		_body.RemoveExceptionHandler(sel.Model);
		RebuildRows();
		RecomputeValidation(updateInstructionText: false);
		if (ExceptionHandlers.Count > 0)
		{
			SelectedTabIndex = 2;
			SelectedExceptionHandler = ExceptionHandlers[0];
		}
	}

	// ---------------------------------------------------------------------
	// Pickers / token helpers
	// ---------------------------------------------------------------------

	public bool ValidateTokenForKind(IlOperandKind kind, uint token, out string error)
	{
		error = "";
		if (token == 0)
		{
			error = ExpectedOperandMessage(kind);
			return false;
		}
		var module = _assembly.Module;
		object? resolved;
		try
		{
			resolved = module.ResolveToken(token);
		}
		catch
		{
			resolved = null;
		}
		if (resolved is null)
		{
			error = string.Format(CultureInfo.CurrentCulture, Localization.T("Metadata token 0x{0:X8} could not be resolved."), token);
			return false;
		}
		switch (kind)
		{
			case IlOperandKind.Field:
				if (resolved is not IField || (resolved is IMethod fm && fm.MethodSig is not null))
					error = Localization.T("Operand must be a field.");
				break;
			case IlOperandKind.Method:
				if (resolved is not IMethod || (resolved is IField mf && mf.FieldSig is not null))
					error = Localization.T("Operand must be a method.");
				break;
			case IlOperandKind.Token:
				if (resolved is not ITokenOperand)
					error = Localization.T("Operand must be a type, method or field.");
				break;
			case IlOperandKind.Type:
				if (resolved is not ITypeDefOrRef)
					error = Localization.T("Operand must be a type.");
				break;
			case IlOperandKind.MethodSig:
				if (resolved is not StandAloneSig sas || (sas.MethodSig ?? sas.Signature as MethodSig) is null)
					error = Localization.T("Operand must be a method signature (StandAloneSig token).");
				break;
		}
		return error.Length == 0;
	}

	private static string ExpectedOperandMessage(IlOperandKind kind) => kind switch
	{
		IlOperandKind.Field => Localization.T("Operand must be a field."),
		IlOperandKind.Method => Localization.T("Operand must be a method."),
		IlOperandKind.Token => Localization.T("Operand must be a type, method or field."),
		IlOperandKind.Type => Localization.T("Operand must be a type."),
		IlOperandKind.MethodSig => Localization.T("Operand must be a method signature."),
		_ => Localization.T("Operand is invalid."),
	};

	internal async Task EditTokenOperandAsync(IlInstructionRowViewModel row)
	{
		var kind = row.Model.OperandKind;
		IReadOnlyList<IlTokenCandidate> candidates = Workspace is not null
			? IlMethodEditor.EnumerateWorkspaceTokenCandidates(Workspace, _assembly, kind)
			: IlMethodEditor.EnumerateTokenCandidates(_assembly, kind);
		if (TokenCandidatePicker is not null)
		{
			var chosenCandidate = await TokenCandidatePicker(kind, candidates, row.Model.MetadataToken);
			if (chosenCandidate is null)
				return;
			var token = chosenCandidate.Token;
			if (chosenCandidate.SourceAssembly is { } sourceAssembly && !ReferenceEquals(sourceAssembly, _assembly))
			{
				var import = IlMethodEditor.ImportOperandToken(_assembly, kind, sourceAssembly, chosenCandidate.Token);
				if (!import.Success)
				{
					SetStatusMessage(import.Error ?? Localization.T("Token import failed."));
					return;
				}
				token = import.Token;
			}
			row.SetToken(token);
			return;
		}
		uint? chosen;
		if (TokenPicker is not null)
			chosen = await TokenPicker(kind, candidates, row.Model.MetadataToken);
		else
			chosen = row.Model.MetadataToken /* no picker attached: keep value */;
		if (chosen is { } selectedToken)
			row.SetToken(selectedToken);
	}

	internal async Task EditUserStringOperandAsync(IlInstructionRowViewModel row)
	{
		var candidates = IlMethodEditor.EnumerateUserStrings(_assembly);
		string? chosen;
		if (UserStringPicker is not null)
			chosen = await UserStringPicker(candidates, row.Model.StringValue);
		else
			chosen = null;
		if (chosen is not null)
		{
			RecordUndo();
			row.Model.StringValue = chosen;
			OnInstructionOperandEdited(row);
		}
	}

	internal async Task EditSwitchTargetsAsync(IlInstructionRowViewModel row)
	{
		var choices = InstructionChoices.ToList();
		var current = row.Model.SwitchTargets.Select(t => t.Index).ToList();
		if (SwitchTargetPicker is null)
			return;
		var result = await SwitchTargetPicker(choices, current);
		if (result is null)
			return;
		row.SetSwitchTargetIndices(result.Where(i => i >= 0 && i < _body.Instructions.Count).ToArray());
	}

	private void SimplifyAll()
	{
		if (!IsEditable || _body.Instructions.Count == 0) return;
		RecordUndo();
		_editor.SimplifyAll(_body);
		RebuildRows(selectInstruction: SelectedInstruction?.Model);
		RecomputeValidation(updateInstructionText: true);
	}

	private void OptimizeAll()
	{
		if (!IsEditable || _body.Instructions.Count == 0) return;
		RecordUndo();
		_editor.OptimizeAll(_body);
		RebuildRows(selectInstruction: SelectedInstruction?.Model);
		RecomputeValidation(updateInstructionText: true);
	}

	public string BuildMetadataTokensText(IEnumerable<int>? instructionIndices = null)
	{
		var indices = instructionIndices?.ToList() ?? (GetTargetRows() is { Count: > 0 } rows ? rows.Select(r => r.Index).ToList() : null);
		var tokens = IlMethodEditor.GetMetadataTokens(_body, indices);
		return string.Join(Environment.NewLine, tokens.Select(t => $"0x{t:X8}"));
	}

	public string BuildRvasText(IEnumerable<int>? instructionIndices = null)
	{
		var indices = instructionIndices?.ToList() ?? (GetTargetRows() is { Count: > 0 } rows ? rows.Select(r => r.Index).ToList() : null);
		return string.Join(Environment.NewLine, IlMethodEditor.GetInstructionRvas(_body, indices).Select(r => $"0x{r:X8}"));
	}

	public string BuildFileOffsetsText(IEnumerable<int>? instructionIndices = null)
	{
		var indices = instructionIndices?.ToList() ?? (GetTargetRows() is { Count: > 0 } rows ? rows.Select(r => r.Index).ToList() : null);
		return string.Join(Environment.NewLine, IlMethodEditor.GetInstructionFileOffsets(_body, indices).Select(o => $"0x{o:X8}"));
	}

	private async Task CopyTextAsync(string text, string what)
	{
		if (string.IsNullOrEmpty(text))
		{
			StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Nothing to copy ({0})."), what);
			return;
		}
		LastCopiedText = text;
		if (ClipboardWriter is not null)
			await ClipboardWriter(text);
		StatusText = string.Format(CultureInfo.CurrentCulture, Localization.T("Copied {0}."), what);
	}

	public Task CopyMetadataTokensAsync(IEnumerable<int>? indices = null) => CopyTextAsync(BuildMetadataTokensText(indices), Localization.T("metadata token(s)"));
	public Task CopyRvasAsync(IEnumerable<int>? indices = null) => CopyTextAsync(BuildRvasText(indices), Localization.T("instruction RVA(s)"));
	public Task CopyFileOffsetsAsync(IEnumerable<int>? indices = null) => CopyTextAsync(BuildFileOffsetsText(indices), Localization.T("instruction file offset(s)"));

	/// <summary>Selects the instruction nearest to a 1-based line offset from a method declaration.</summary>
	public void SelectInstructionForLineOffset(int lineOffset)
	{
		if (_body.Instructions.Count == 0)
			return;
		var index = Math.Clamp(lineOffset, 0, _body.Instructions.Count - 1);
		SelectInstructionIndex(index, switchToInstructionsTab: true);
	}

	// ---------------------------------------------------------------------
	// Search
	// ---------------------------------------------------------------------

	private void UpdateFindMatches()
	{
		_findMatches.Clear();
		_findMatchIndex = -1;
		var query = (_findText ?? "").Trim();
		if (query.Length > 0)
		{
			if (query.StartsWith("IL_", StringComparison.OrdinalIgnoreCase))
			{
				foreach (var row in Instructions)
					if (string.Equals(row.Model.Label, query, StringComparison.OrdinalIgnoreCase))
						_findMatches.Add(row.Model.Index);
			}
			else if (query.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
			{
				if (uint.TryParse(query[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var offset))
				{
					foreach (var row in Instructions)
						if (row.Model.Offset == offset)
							_findMatches.Add(row.Model.Index);
				}
			}
			else if (int.TryParse(query, NumberStyles.Integer, CultureInfo.InvariantCulture, out var index))
			{
				if (index >= 0 && index < Instructions.Count)
					_findMatches.Add(index);
			}
			else
			{
				foreach (var row in Instructions)
				{
					var opcodeName = row.Model.OpCode.Name;
					var operandText = IlFormatter.FormatOperand(_body, row.Model);
					var tokenDisplay = row.IsTokenOperand ? row.TokenDisplay : "";
					if (opcodeName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
						operandText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
						tokenDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) ||
						row.Model.StringValue.Contains(query, StringComparison.OrdinalIgnoreCase))
						_findMatches.Add(row.Model.Index);
				}
			}
		}
		if (_findMatches.Count == 0)
			FindStatus = query.Length == 0 ? "" : Localization.T("No matches");
		else
			FindStatus = string.Format(CultureInfo.CurrentCulture, Localization.T("{0} match(es)"), _findMatches.Count);
		FindNextCommand?.RaiseCanExecuteChanged();
		FindPreviousCommand?.RaiseCanExecuteChanged();
	}

	private void Find(int direction)
	{
		if (_findMatches.Count == 0)
			return;
		_findMatchIndex = (_findMatchIndex + direction + _findMatches.Count) % _findMatches.Count;
		var index = _findMatches[_findMatchIndex];
		if (index < 0 || index >= Instructions.Count)
			return;
		SelectedTabIndex = 0;
		SelectedInstruction = Instructions[index];
	}

	public void SelectInstructionIndex(int index, bool switchToInstructionsTab = false)
	{
		if (index < 0 || index >= Instructions.Count)
			return;
		if (switchToInstructionsTab)
			SelectedTabIndex = 0;
		SelectedInstruction = Instructions[index];
	}

	public void SetStatusMessage(string message)
	{
		StatusText = message;
	}

	public void SetApplyError(string message)
	{
		ApplyError = message ?? "";
		StatusText = ApplyError;
		SelectedTabIndex = 3;
		OnPropertyChanged(nameof(ErrorSummary));
		OnPropertyChanged(nameof(HasErrorSummary));
	}

	// ---------------------------------------------------------------------
	// Apply
	// ---------------------------------------------------------------------

	public IlEditResult Apply()
	{
		if (_isApplying)
			return IlEditResult.Fail(Localization.T("An apply operation is already running."));
		RecomputeValidation(updateInstructionText: false);
		if (!_body.IsEditable && !(_body.BodyKind == IlBodyKind.None && _body.BodyKindExplicitlySet))
		{
			_isApplying = true;
			OnPropertyChanged(nameof(IsApplying));
			OnPropertyChanged(nameof(CanApply));
			try
			{
				var failed = _editor.Apply(_assembly, _body);
				LastApplyResult = failed;
				ApplyError = failed.Error ?? Localization.T("This method cannot be edited.");
				StatusText = ApplyError;
				SelectedTabIndex = 3;
				OnPropertyChanged(nameof(ErrorSummary));
				OnPropertyChanged(nameof(HasErrorSummary));
				return failed;
			}
			finally
			{
				_isApplying = false;
				OnPropertyChanged(nameof(IsApplying));
				OnPropertyChanged(nameof(CanApply));
				RaiseCommands();
			}
		}
		if (HasErrors)
		{
			var first = CurrentValidationIssues.FirstOrDefault(i => i.IsError);
			var message = first is null ? Localization.T("Method body validation failed.") :
				first.InstructionIndex >= 0 ? string.Format(CultureInfo.CurrentCulture, Localization.T("Instruction {0}: {1}"), first.InstructionIndex, first.Message) : first.Message;
			LastApplyResult = IlEditResult.Fail(
				string.Format(CultureInfo.CurrentCulture, Localization.T("Method body validation failed: {0}"), message),
				CurrentValidationIssues,
				_methodToken,
				_body.MethodSignature,
				MetadataEditor.CaptureSnapshot(_assembly),
				_assembly.HasInMemoryEdits,
				_assembly.IsDirty);
			ApplyError = LastApplyResult.Error ?? message;
			StatusText = ApplyError;
			SelectedTabIndex = 3;
			OnPropertyChanged(nameof(ErrorSummary));
			OnPropertyChanged(nameof(HasErrorSummary));
			return LastApplyResult;
		}

		_isApplying = true;
		OnPropertyChanged(nameof(IsApplying));
		OnPropertyChanged(nameof(CanApply));
		RaiseCommands();
		try
		{
			var result = _editor.Apply(_assembly, _body);
			LastApplyResult = result;
			ApplyError = result.Success ? "" : (result.Error ?? Localization.T("Method body edit failed."));
			StatusText = result.Success ? string.Format(CultureInfo.CurrentCulture, Localization.T("Applied IL changes to {0}."), _body.MethodSignature) : ApplyError;
			if (!result.Success)
				SelectedTabIndex = 3;
			else
				Applied?.Invoke(this, result);
			OnPropertyChanged(nameof(ErrorSummary));
			OnPropertyChanged(nameof(HasErrorSummary));
			return result;
		}
		finally
		{
			_isApplying = false;
			OnPropertyChanged(nameof(IsApplying));
			OnPropertyChanged(nameof(CanApply));
			RaiseCommands();
		}
	}
}
