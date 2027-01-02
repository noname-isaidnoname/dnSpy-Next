// Adapted from dnSpy AsmEditor (Copyright (C) 2014-2019 de4dot@gmail.com, GPLv3); rewritten for Avalonia/.NET 11.
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using DnSpy.App.Services;
using DnSpy.Core;
using dnlib.DotNet;
using dnlib.PE;

namespace DnSpy.App.ViewModels;

/// <summary>Base class for rows in the metadata editor that tracks whether an existing row was edited.</summary>
public abstract class MetadataRowViewModel : ObservableObject
{
	private bool _loading;
	private bool _isUnchanged;

	public bool IsUnchanged
	{
		get => _isUnchanged;
		set => SetProperty(ref _isUnchanged, value);
	}

	public void LoadUnchangedValues(Action populate) => LoadUnchanged(populate);

	protected void LoadUnchanged(Action populate)
	{
		_loading = true;
		try
		{
			populate();
		}
		finally
		{
			_loading = false;
		}
		IsUnchanged = true;
	}

	protected bool SetRowField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
	{
		if (EqualityComparer<T>.Default.Equals(field, value))
			return false;
		field = value;
		OnPropertyChanged(propertyName);
		if (!_loading && _isUnchanged)
			IsUnchanged = false;
		return true;
	}

	protected void MarkDirtyFromChild()
	{
		if (_loading)
			return;
		if (_isUnchanged)
			IsUnchanged = false;
		else
			OnPropertyChanged(nameof(IsUnchanged));
	}
}

public sealed class CustomAttributeArgumentRowViewModel : MetadataRowViewModel
{
	public object? Owner { get; set; }
	private string _type = "System.String";
	private string _value = "";

	public string Type
	{
		get => _type;
		set => SetRowField(ref _type, value ?? "");
	}

	public string Value
	{
		get => _value;
		set => SetRowField(ref _value, value ?? "");
	}

	public CustomAttributeArgumentOptions BuildOptions() => new()
	{
		Type = string.IsNullOrWhiteSpace(Type) ? "System.String" : Type.Trim(),
		Value = Value ?? "",
	};
}

public sealed class CustomAttributeNamedArgumentRowViewModel : MetadataRowViewModel
{
	public object? Owner { get; set; }
	private bool _isField;
	private string _name = "";
	private string _type = "System.String";
	private string _value = "";

	public bool IsField
	{
		get => _isField;
		set => SetRowField(ref _isField, value);
	}

	public string Name
	{
		get => _name;
		set => SetRowField(ref _name, value ?? "");
	}

	public string Type
	{
		get => _type;
		set => SetRowField(ref _type, value ?? "");
	}

	public string Value
	{
		get => _value;
		set => SetRowField(ref _value, value ?? "");
	}

	public CustomAttributeNamedArgumentOptions BuildOptions() => new()
	{
		IsField = IsField,
		Name = (Name ?? "").Trim(),
		Type = string.IsNullOrWhiteSpace(Type) ? "System.String" : Type.Trim(),
		Value = Value ?? "",
	};
}

public sealed class CustomAttributeRowViewModel : MetadataRowViewModel
{
	private string _constructorType = "";
	private bool _isRawData;
	private string _rawDataHex = "";
	private string _displayText = "";

	public int? ExistingIndex { get; set; }
	public List<string> ConstructorParameterTypes { get; } = new();

	public ObservableCollection<CustomAttributeArgumentRowViewModel> ConstructorArguments { get; } = new();
	public ObservableCollection<CustomAttributeNamedArgumentRowViewModel> NamedArguments { get; } = new();

	public CustomAttributeRowViewModel()
	{
		ConstructorArguments.CollectionChanged += OnChildCollectionChanged;
		NamedArguments.CollectionChanged += OnChildCollectionChanged;
	}

	private void OnChildCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
	{
		if (e.OldItems is not null)
		{
			foreach (INotifyPropertyChanged item in e.OldItems)
				item.PropertyChanged -= OnChildPropertyChanged;
		}
		if (e.NewItems is not null)
		{
			foreach (INotifyPropertyChanged item in e.NewItems)
			{
				item.PropertyChanged += OnChildPropertyChanged;
				if (item is CustomAttributeArgumentRowViewModel arg)
					arg.Owner = this;
				else if (item is CustomAttributeNamedArgumentRowViewModel named)
					named.Owner = this;
			}
		}
		MarkDirtyFromChild();
	}

	private void OnChildPropertyChanged(object? sender, PropertyChangedEventArgs e) => MarkDirtyFromChild();

	public string ConstructorType
	{
		get => _constructorType;
		set
		{
			if (SetRowField(ref _constructorType, value ?? ""))
				UpdateDisplayText();
		}
	}

	public bool IsRawData
	{
		get => _isRawData;
		set
		{
			if (SetRowField(ref _isRawData, value))
				UpdateDisplayText();
		}
	}

	public bool IsNotRawData
	{
		get => !IsRawData;
		set => IsRawData = !value;
	}

	public string RawDataHex
	{
		get => _rawDataHex;
		set => SetRowField(ref _rawDataHex, value ?? "");
	}

	public string DisplayText
	{
		get => _displayText;
		set => SetProperty(ref _displayText, value ?? "");
	}

	public void UpdateDisplayText()
	{
		if (IsRawData)
		{
			DisplayText = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} (raw)"), ConstructorType);
			return;
		}
		var args = ConstructorArguments.Select(a => a.Value);
		var named = NamedArguments.Select(a => $"{a.Name}={a.Value}");
		var all = args.Concat(named).ToList();
		DisplayText = all.Count == 0 ? $"{ConstructorType}()" : $"{ConstructorType}({string.Join(", ", all)})";
	}

	public void RefreshDisplayText() => UpdateDisplayText();

	public void AddArgument() => ConstructorArguments.Add(new CustomAttributeArgumentRowViewModel());

	public void AddNamedArgument() => NamedArguments.Add(new CustomAttributeNamedArgumentRowViewModel());

	public void RemoveArgument(CustomAttributeArgumentRowViewModel row) => ConstructorArguments.Remove(row);

	public void RemoveNamedArgument(CustomAttributeNamedArgumentRowViewModel row) => NamedArguments.Remove(row);

	public AsyncRelayCommand? PickConstructorCommand { get; set; }

	public CustomAttributeOptions BuildOptions()
	{
		var opt = new CustomAttributeOptions
		{
			ConstructorType = (ConstructorType ?? "").Trim(),
			RawData = IsRawData && MetadataOptionParsing.TryParseHex(RawDataHex, out var raw, out _) ? raw : null,
			ExistingIndex = ExistingIndex,
			IsUnchanged = IsUnchanged,
			DisplayText = DisplayText,
		};
		opt.ConstructorParameterTypes.AddRange(ConstructorParameterTypes);
		if (!IsRawData)
		{
			foreach (var arg in ConstructorArguments)
				opt.ConstructorArguments.Add(arg.BuildOptions());
			foreach (var named in NamedArguments)
				opt.NamedArguments.Add(named.BuildOptions());
		}
		return opt;
	}
}

public sealed class SecurityAttributeRowViewModel : MetadataRowViewModel
{
	private string _type = "";
	private string _displayText = "";

	public int? ExistingIndex { get; set; }
	public ObservableCollection<CustomAttributeNamedArgumentRowViewModel> NamedArguments { get; } = new();

	public SecurityAttributeRowViewModel()
	{
		NamedArguments.CollectionChanged += (_, e) =>
		{
			if (e.OldItems is not null)
				foreach (INotifyPropertyChanged item in e.OldItems)
					item.PropertyChanged -= OnChildChanged;
			if (e.NewItems is not null)
				foreach (INotifyPropertyChanged item in e.NewItems)
				{
					item.PropertyChanged += OnChildChanged;
					if (item is CustomAttributeNamedArgumentRowViewModel named)
						named.Owner = this;
				}
			MarkDirtyFromChild();
		};
	}

	private void OnChildChanged(object? sender, PropertyChangedEventArgs e) => MarkDirtyFromChild();

	public string Type
	{
		get => _type;
		set
		{
			if (SetRowField(ref _type, value ?? ""))
				UpdateDisplayText();
		}
	}

	public string DisplayText
	{
		get => string.IsNullOrEmpty(_displayText) ? Type : _displayText;
		set => SetProperty(ref _displayText, value ?? "");
	}

	public void UpdateDisplayText()
	{
		var args = NamedArguments.Select(a => $"{a.Name}={a.Value}").ToList();
		DisplayText = args.Count == 0 ? Type : $"{Type}({string.Join(", ", args)})";
	}

	public void AddNamedArgument() => NamedArguments.Add(new CustomAttributeNamedArgumentRowViewModel());

	public void RemoveNamedArgument(CustomAttributeNamedArgumentRowViewModel row) => NamedArguments.Remove(row);

	public SecurityAttributeOptions BuildOptions()
	{
		var opt = new SecurityAttributeOptions
		{
			Type = (Type ?? "").Trim(),
			ExistingIndex = ExistingIndex,
			IsUnchanged = IsUnchanged,
			DisplayText = DisplayText,
		};
		foreach (var na in NamedArguments)
			opt.NamedArguments.Add(na.BuildOptions());
		return opt;
	}
}

public sealed class DeclSecurityRowViewModel : MetadataRowViewModel
{
	private int _actionIndex;
	private bool _useXml;
	private string _xml = "";
	private string _displayText = "";

	public int? ExistingIndex { get; set; }
	public IReadOnlyList<string> ActionItems => MetadataEditorViewModel.SecurityActionItemsStatic;
	public ObservableCollection<SecurityAttributeRowViewModel> SecurityAttributes { get; } = new();
	public List<CustomAttributeOptions> PreservedCustomAttributes { get; } = new();
	public bool HasPreservedCustomAttributes { get; set; }

	public DeclSecurityRowViewModel()
	{
		SecurityAttributes.CollectionChanged += (_, e) =>
		{
			if (e.OldItems is not null)
				foreach (INotifyPropertyChanged item in e.OldItems)
					item.PropertyChanged -= OnChildChanged;
			if (e.NewItems is not null)
				foreach (INotifyPropertyChanged item in e.NewItems)
					item.PropertyChanged += OnChildChanged;
			MarkDirtyFromChild();
		};
	}

	private void OnChildChanged(object? sender, PropertyChangedEventArgs e) => MarkDirtyFromChild();

	public int ActionIndex
	{
		get => _actionIndex;
		set
		{
			if (SetRowField(ref _actionIndex, Math.Clamp(value, 0, MetadataEditorViewModel.SecurityActionItemsStatic.Count - 1)))
				UpdateDisplayText();
		}
	}

	public bool UseXml
	{
		get => _useXml;
		set
		{
			if (SetRowField(ref _useXml, value))
				UpdateDisplayText();
		}
	}

	public bool UseAttributes
	{
		get => !UseXml;
		set => UseXml = !value;
	}

	public string Xml
	{
		get => _xml;
		set => SetRowField(ref _xml, value ?? "");
	}

	public string DisplayText
	{
		get => string.IsNullOrEmpty(_displayText) ? MetadataEditorViewModel.SecurityActionItemsStatic[Math.Clamp(_actionIndex, 0, MetadataEditorViewModel.SecurityActionItemsStatic.Count - 1)] : _displayText;
		set => SetProperty(ref _displayText, value ?? "");
	}

	public void AddSecurityAttribute()
	{
		SecurityAttributes.Add(new SecurityAttributeRowViewModel { Type = "System.Security.Permissions.SecurityPermissionAttribute" });
		UpdateDisplayText();
	}

	public void RemoveSecurityAttribute(SecurityAttributeRowViewModel row) => SecurityAttributes.Remove(row);

	public void UpdateDisplayText()
	{
		var action = MetadataEditorViewModel.SecurityActionItemsStatic[Math.Clamp(_actionIndex, 0, MetadataEditorViewModel.SecurityActionItemsStatic.Count - 1)];
		if (UseXml)
			DisplayText = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("{0} (XML)"), action);
		else
			DisplayText = SecurityAttributes.Count == 0 ? $"{action} ()" : $"{action} ({string.Join(", ", SecurityAttributes.Select(a => a.Type))})";
	}

	public DeclSecurityOptions BuildOptions()
	{
		var action = MetadataEditorViewModel.SecurityActionValues[Math.Clamp(ActionIndex, 0, MetadataEditorViewModel.SecurityActionValues.Length - 1)];
		var opt = new DeclSecurityOptions
		{
			Action = action,
			Xml = UseXml ? Xml : null,
			ExistingIndex = ExistingIndex,
			IsUnchanged = IsUnchanged,
			DisplayText = DisplayText,
		};
		if (!UseXml)
		{
			foreach (var sa in SecurityAttributes)
				opt.SecurityAttributes.Add(sa.BuildOptions());
		}
		if (HasPreservedCustomAttributes)
			opt.CustomAttributes.AddRange(PreservedCustomAttributes);
		return opt;
	}
}

public sealed class InterfaceRowViewModel : MetadataRowViewModel
{
	private string _typeName = "";
	private string _displayText = "";

	public int? ExistingIndex { get; set; }
	public ObservableCollection<CustomAttributeRowViewModel> CustomAttributes { get; } = new();

	public InterfaceRowViewModel()
	{
		CustomAttributes.CollectionChanged += (_, e) =>
		{
			if (e.OldItems is not null)
				foreach (INotifyPropertyChanged item in e.OldItems)
					item.PropertyChanged -= OnChildChanged;
			if (e.NewItems is not null)
				foreach (INotifyPropertyChanged item in e.NewItems)
					item.PropertyChanged += OnChildChanged;
			MarkDirtyFromChild();
		};
	}

	private void OnChildChanged(object? sender, PropertyChangedEventArgs e) => MarkDirtyFromChild();

	public string TypeName
	{
		get => _typeName;
		set
		{
			if (SetRowField(ref _typeName, value ?? ""))
				DisplayText = TypeName;
		}
	}

	public string DisplayText
	{
		get => string.IsNullOrEmpty(_displayText) ? TypeName : _displayText;
		set => SetProperty(ref _displayText, value ?? "");
	}

	public void AddCustomAttribute() => CustomAttributes.Add(new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" });

	public InterfaceImplOptions BuildOptions()
	{
		var opt = new InterfaceImplOptions
		{
			TypeName = (TypeName ?? "").Trim(),
			ExistingIndex = ExistingIndex,
			IsUnchanged = IsUnchanged,
			DisplayText = DisplayText,
		};
		opt.CustomAttributes = new List<CustomAttributeOptions>();
		foreach (var ca in CustomAttributes)
			opt.CustomAttributes.Add(ca.BuildOptions());
		return opt;
	}
}

public sealed class MethodSelectionRowViewModel : ObservableObject
{
	private MethodChoice? _selectedMethod;

	public MethodSelectionRowViewModel(ObservableCollection<MethodChoice> choices)
	{
		Choices = choices;
	}

	public ObservableCollection<MethodChoice> Choices { get; }

	public MethodChoice? SelectedMethod
	{
		get => _selectedMethod;
		set
		{
			if (SetProperty(ref _selectedMethod, value))
				OnPropertyChanged(nameof(Token));
		}
	}

	public int? Token => SelectedMethod?.Token;
}

public sealed class MethodOverrideRowViewModel : MetadataRowViewModel
{
	private MethodChoice? _declaration;
	private MethodChoice? _body;
	private string _displayText = "";

	public int? ExistingIndex { get; set; }
	public ObservableCollection<MethodChoice> DeclarationChoices { get; }
	public ObservableCollection<MethodChoice> BodyChoices { get; }

	public MethodOverrideRowViewModel(ObservableCollection<MethodChoice> declarationChoices, ObservableCollection<MethodChoice> bodyChoices)
	{
		DeclarationChoices = declarationChoices;
		BodyChoices = bodyChoices;
		_body = bodyChoices.FirstOrDefault();
		_declaration = declarationChoices.FirstOrDefault();
	}

	public MethodChoice? Declaration
	{
		get => _declaration;
		set => SetRowField(ref _declaration, value);
	}

	public MethodChoice? Body
	{
		get => _body;
		set => SetRowField(ref _body, value);
	}

	public string DisplayText
	{
		get => string.IsNullOrEmpty(_displayText)
			? (Declaration is null ? "" : $"{Declaration.Display} <- {(Body?.Token is null ? Localization.T("(this method)") : Body.Display)}")
			: _displayText;
		set => SetProperty(ref _displayText, value ?? "");
	}

	public MethodOverrideOptions BuildOptions()
	{
		var decl = Declaration;
		var body = Body;
		return new MethodOverrideOptions
		{
			MethodDeclarationToken = decl?.IsLocalToken == true ? decl.Token : null,
			MethodBodyToken = body?.IsLocalToken == true ? body.Token : null,
			MethodDeclarationName = decl?.Display,
			MethodBodyName = body?.Display,
			MethodDeclarationParentType = decl?.IsExternal == true ? decl.ParentType : null,
			MethodDeclarationParentAssembly = decl?.IsExternal == true ? decl.ParentAssemblyName : null,
			MethodDeclarationMemberName = decl?.IsExternal == true ? decl.MemberName : null,
			MethodDeclarationReturnType = decl?.IsExternal == true ? decl.ReturnType : null,
			MethodDeclarationParameterTypes = decl?.IsExternal == true ? decl.ParameterTypes.ToList() : null,
			MethodDeclarationHasThis = decl?.IsExternal == true ? decl.HasThis : true,
			MethodDeclarationCallingConvention = decl?.IsExternal == true ? decl.CallingConvention : null,
			ExistingIndex = ExistingIndex,
			IsUnchanged = IsUnchanged,
		};
	}
}

public static class MetadataOptionParsing
{
	public static bool TryParseHex(string? text, out byte[] bytes, out string? error)
	{
		bytes = Array.Empty<byte>();
		error = null;
		var hex = (text ?? "").Trim().Replace(" ", "").Replace("-", "").Replace("\r", "").Replace("\n", "");
		if (hex.Length == 0)
			return true;
		if (hex.Length % 2 != 0)
		{
			error = Localization.T("Hex data must have an even number of digits.");
			return false;
		}
		foreach (var ch in hex)
		{
			if (!Uri.IsHexDigit(ch))
			{
				error = string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.T("Invalid hex character '{0}'."), ch);
				return false;
			}
		}
		try
		{
			bytes = Convert.FromHexString(hex);
			return true;
		}
		catch (FormatException ex)
		{
			error = ex.Message;
			return false;
		}
	}

	public static string FormatHex(byte[]? bytes) => bytes is null || bytes.Length == 0 ? "" : Convert.ToHexString(bytes).ToLowerInvariant();

	public static string FormatAttributeValue(TypeSig? type, object? value)
	{
		if (value is null)
			return "null";
		if (value is string s)
			return s;
		if (value is UTF8String utf8)
			return utf8.String;
		if (value is TypeSig ts)
			return TypeNameFormatter.FormatEditable(ts);
		if (value is ITypeDefOrRef tdr)
			return TypeNameFormatter.FormatTypeDefOrRef(tdr);
		if (value is bool b)
			return b ? "true" : "false";
		if (value is char c)
			return c == '\0' ? "\\0" : c.ToString();
		if (value is IList<CAArgument> list)
		{
			var elemType = (type?.RemovePinnedAndModifiers() as SZArraySig)?.Next;
			return "[" + string.Join(", ", list.Select(a => FormatAttributeValue(elemType ?? a.Type, a.Value))) + "]";
		}
		return ConstantValueParser.FormatConstant(value);
	}
}
