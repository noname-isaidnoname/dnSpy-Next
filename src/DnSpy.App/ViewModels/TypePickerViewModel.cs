// Adapted from dnSpy AsmEditor (Copyright (C) 2014-2019 de4dot@gmail.com, GPLv3); rewritten for Avalonia/.NET 11.
using DnSpy.App.Services;
using System.Collections.ObjectModel;
using DnSpy.Core;
using dnlib.DotNet;

namespace DnSpy.App.ViewModels;

/// <summary>
/// Type picker / type-sig builder view model. Lists module TypeDefs, TypeRefs and common System
/// types, filters them, and builds array/pointer/byref/generic signatures accepted by
/// <see cref="TypeNameParser"/>.
/// </summary>
public sealed class TypePickerViewModel : ObservableObject
{
	private static readonly string[] SystemTypes =
	{
		"System.Object", "System.String", "System.Boolean", "System.Char", "System.SByte", "System.Byte",
		"System.Int16", "System.UInt16", "System.Int32", "System.UInt32", "System.Int64", "System.UInt64",
		"System.Single", "System.Double", "System.Decimal", "System.Void", "System.IntPtr", "System.UIntPtr",
		"System.Type", "System.Array", "System.Enum", "System.ValueType", "System.IDisposable", "System.Exception",
		"System.Attribute", "System.EventHandler", "System.EventArgs", "System.Threading.Tasks.Task",
		"System.Threading.Tasks.Task`1", "System.Nullable`1", "System.Collections.Generic.List`1",
		"System.Collections.Generic.IEnumerable`1", "System.Collections.Generic.IDictionary`2",
		"System.Collections.Generic.Dictionary`2",
	};

	private readonly ModuleDef _module;
	private readonly bool _allowVoid;
	private readonly List<string> _allTypes;
	private string _searchText = "";
	private string? _selectedType;
	private string _baseTypeText = "";
	private string _genericArgumentsText = "";
	private int _arraySuffixIndex;
	private bool _isPointer;
	private bool _isByRef;

	public ObservableCollection<string> FilteredTypes { get; } = new();

	public static readonly IReadOnlyList<string> ArraySuffixItems = new[] { "None", "[]", "[,]", "[,,]" };

	public TypePickerViewModel(ModuleDef module, string? initial = null, bool allowVoid = true)
	{
		_module = module ?? throw new ArgumentNullException(nameof(module));
		_allowVoid = allowVoid;
		_allTypes = BuildTypeList(module);
		_baseTypeText = StripModifiers(initial ?? "");
		RefreshFilter();
		if (!string.IsNullOrWhiteSpace(_baseTypeText))
			SelectedType = _allTypes.FirstOrDefault(t => string.Equals(t, _baseTypeText, StringComparison.Ordinal));
	}

	private static List<string> BuildTypeList(ModuleDef module)
	{
		var names = new HashSet<string>(StringComparer.Ordinal);
		foreach (var type in module.GetTypes())
		{
			var name = TypeNameFormatter.FormatTypeDefOrRef(type);
			if (!string.IsNullOrEmpty(name))
				names.Add(name);
		}
		foreach (var tr in module.GetTypeRefs())
		{
			var name = TypeNameFormatter.FormatTypeDefOrRef(tr);
			if (!string.IsNullOrEmpty(name))
				names.Add(name);
		}
		foreach (var name in SystemTypes)
			names.Add(name);
		return names.OrderBy(n => n.StartsWith("System.", StringComparison.Ordinal) ? 1 : 0).ThenBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
	}

	private static string StripModifiers(string text)
	{
		text = text.Trim();
		if (text.StartsWith("ref ", StringComparison.Ordinal))
			text = text[4..].Trim();
		while (text.EndsWith("*", StringComparison.Ordinal))
			text = text[..^1];
		while (text.EndsWith("]", StringComparison.Ordinal))
		{
			var open = text.LastIndexOf('[');
			if (open < 0)
				break;
			text = text[..open];
		}
		return text;
	}

	public string SearchText
	{
		get => _searchText;
		set
		{
			if (SetProperty(ref _searchText, value ?? ""))
				RefreshFilter();
		}
	}

	private void RefreshFilter()
	{
		FilteredTypes.Clear();
		var filter = (SearchText ?? "").Trim();
		foreach (var type in _allTypes)
		{
			if (filter.Length == 0 || type.Contains(filter, StringComparison.OrdinalIgnoreCase))
				FilteredTypes.Add(type);
		}
		OnPropertyChanged(nameof(CanPick));
	}

	public string? SelectedType
	{
		get => _selectedType;
		set
		{
			if (!SetProperty(ref _selectedType, value))
				return;
			if (!string.IsNullOrWhiteSpace(value))
				BaseTypeText = value!;
			OnPropertyChanged(nameof(PreviewText));
			OnPropertyChanged(nameof(ValidationError));
			OnPropertyChanged(nameof(CanPick));
		}
	}

	public string BaseTypeText
	{
		get => _baseTypeText;
		set
		{
			if (!SetProperty(ref _baseTypeText, value ?? ""))
				return;
			OnPropertyChanged(nameof(PreviewText));
			OnPropertyChanged(nameof(ValidationError));
			OnPropertyChanged(nameof(CanPick));
		}
	}

	public string GenericArgumentsText
	{
		get => _genericArgumentsText;
		set
		{
			if (!SetProperty(ref _genericArgumentsText, value ?? ""))
				return;
			OnPropertyChanged(nameof(PreviewText));
			OnPropertyChanged(nameof(ValidationError));
			OnPropertyChanged(nameof(CanPick));
		}
	}

	public int ArraySuffixIndex
	{
		get => _arraySuffixIndex;
		set
		{
			if (!SetProperty(ref _arraySuffixIndex, Math.Clamp(value, 0, ArraySuffixItems.Count - 1)))
				return;
			OnPropertyChanged(nameof(PreviewText));
			OnPropertyChanged(nameof(ValidationError));
			OnPropertyChanged(nameof(CanPick));
		}
	}

	public bool IsPointer
	{
		get => _isPointer;
		set
		{
			if (!SetProperty(ref _isPointer, value))
				return;
			OnPropertyChanged(nameof(PreviewText));
			OnPropertyChanged(nameof(ValidationError));
			OnPropertyChanged(nameof(CanPick));
		}
	}

	public bool IsByRef
	{
		get => _isByRef;
		set
		{
			if (!SetProperty(ref _isByRef, value))
				return;
			OnPropertyChanged(nameof(PreviewText));
			OnPropertyChanged(nameof(ValidationError));
			OnPropertyChanged(nameof(CanPick));
		}
	}

	public IReadOnlyList<string> ArraySuffixOptions => ArraySuffixItems.Select(s => s == "None" ? Localization.T("None") : s).ToArray();

	public string PreviewText
	{
		get
		{
			var type = (BaseTypeText ?? "").Trim();
			if (type.Length == 0)
				return "";
			var args = (GenericArgumentsText ?? "").Trim();
			if (args.Length > 0 && !type.Contains('<') && !type.EndsWith("`1", StringComparison.Ordinal) &&
				!type.EndsWith("`2", StringComparison.Ordinal) && !type.EndsWith("`3", StringComparison.Ordinal) &&
				!type.EndsWith("`4", StringComparison.Ordinal))
			{
				// Strip generic arity suffix from common reflection names.
				var tick = type.IndexOf('`');
				if (tick > 0)
					type = type[..tick];
				type += "<" + args + ">";
			}
			else if (type.EndsWith("`1", StringComparison.Ordinal) || type.EndsWith("`2", StringComparison.Ordinal) ||
				type.EndsWith("`3", StringComparison.Ordinal) || type.EndsWith("`4", StringComparison.Ordinal))
			{
				var tick = type.IndexOf('`');
				type = type[..tick];
			}
			if (ArraySuffixIndex > 0 && ArraySuffixIndex < ArraySuffixItems.Count)
				type += ArraySuffixItems[ArraySuffixIndex];
			if (IsPointer)
				type += "*";
			while (type.EndsWith("**", StringComparison.Ordinal))
				type = type[..^1];
			if (IsByRef)
				type = "ref " + type;
			return type;
		}
	}

	public string? ValidationError
	{
		get
		{
			var text = PreviewText;
			if (text.Length == 0)
				return Localization.T("Select or enter a type name.");
			var allow = _allowVoid || text.Contains('*') || text.StartsWith("ref ", StringComparison.Ordinal) || text.EndsWith("]", StringComparison.Ordinal);
			if (!DnSpy.Core.TypeNameParser.TryParseTypeSig(text, _module, null, null, allowVoid: allow, out _, out var error))
				return error;
			if (!_allowVoid && (text == "void" || text == "System.Void"))
				return Localization.T("System.Void is only valid as a return type.");
			return null;
		}
	}

	public bool CanPick => ValidationError is null;
}
