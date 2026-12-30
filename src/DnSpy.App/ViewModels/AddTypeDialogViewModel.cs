using DnSpy.App.Services;
using System.Collections.ObjectModel;
using DnSpy.Extensions;

namespace DnSpy.App.ViewModels;

/// <summary>
/// View model for the baseline-style Add Type dialog (fmr. dnSpy.AsmEditor AddTypeDlgVM).
/// Validates the entered type name/namespace/base type and produces <see cref="NewTypeOptions"/>
/// consumed by the AsmEditor C# source generator.
/// </summary>
public sealed class AddTypeDialogViewModel : ObservableObject
{
    public static readonly string[] KindNames = ["Class", "Struct", "Interface", "Enum", "Delegate"];
    public static readonly string[] AccessibilityNames = ["Public", "Internal", "Protected", "Protected Internal", "Private"];

    private int _kindIndex;
    private int _accessibilityIndex;
    private string _name = "";
    private string _namespace = "";
    private string _baseType = "";
    private bool _isSealed;
    private bool _isStatic;
    private bool _isAbstract;
    private bool _isPartial;

    public AddTypeDialogViewModel(IEnumerable<string>? namespaces = null, string defaultNamespace = "", string suggestedName = "")
    {
        var all = (namespaces ?? Array.Empty<string>())
            .Where(n => n is not null)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        if (!all.Contains(""))
            all.Insert(0, "");
        foreach (var ns in all)
            Namespaces.Add(ns);
        _namespace = (defaultNamespace ?? "").Trim();
        if (_namespace.Length > 0 && !Namespaces.Contains(_namespace))
            Namespaces.Add(_namespace);
        _name = suggestedName ?? "";
    }

    public ObservableCollection<string> Namespaces { get; } = new();

    public int KindIndex
    {
        get => _kindIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, KindNames.Length - 1);
            if (!SetProperty(ref _kindIndex, clamped))
                return;
            OnPropertyChanged(nameof(Kind));
            OnPropertyChanged(nameof(HasBaseType));
            OnPropertyChanged(nameof(IsClass));
            Revalidate();
        }
    }

    public NewTypeKind Kind => (NewTypeKind)Math.Clamp(_kindIndex, 0, KindNames.Length - 1);
    public string KindName => Localization.T(KindNames[Math.Clamp(_kindIndex, 0, KindNames.Length - 1)]);
    public bool HasBaseType => Kind is NewTypeKind.Class or NewTypeKind.Struct;
    public bool IsClass => Kind == NewTypeKind.Class;

    public int AccessibilityIndex
    {
        get => _accessibilityIndex;
        set
        {
            var clamped = Math.Clamp(value, 0, AccessibilityNames.Length - 1);
            if (!SetProperty(ref _accessibilityIndex, clamped))
                return;
            OnPropertyChanged(nameof(Accessibility));
            OnPropertyChanged(nameof(AccessibilityName));
        }
    }

    public NewTypeAccessibility Accessibility =>
        (NewTypeAccessibility)Math.Clamp(_accessibilityIndex, 0, AccessibilityNames.Length - 1);
    public string AccessibilityName => Localization.T(AccessibilityNames[Math.Clamp(_accessibilityIndex, 0, AccessibilityNames.Length - 1)]);

    public string Name
    {
        get => _name;
        set
        {
            if (SetProperty(ref _name, value ?? ""))
                Revalidate();
        }
    }

    public string Namespace
    {
        get => _namespace;
        set
        {
            if (SetProperty(ref _namespace, value ?? ""))
                Revalidate();
        }
    }

    public string BaseType
    {
        get => _baseType;
        set
        {
            if (SetProperty(ref _baseType, value ?? ""))
                Revalidate();
        }
    }

    public bool IsSealed
    {
        get => _isSealed;
        set => SetProperty(ref _isSealed, value);
    }

    public bool IsStatic
    {
        get => _isStatic;
        set => SetProperty(ref _isStatic, value);
    }

    public bool IsAbstract
    {
        get => _isAbstract;
        set => SetProperty(ref _isAbstract, value);
    }

    public bool IsPartial
    {
        get => _isPartial;
        set => SetProperty(ref _isPartial, value);
    }

    public string? ValidationError => Validate();
    public bool HasError => ValidationError is not null;
    public bool CanConfirm => !HasError;

    public NewTypeOptions GetOptions() => new()
    {
        Kind = Kind,
        Accessibility = Accessibility,
        Name = Name.Trim(),
        Namespace = Namespace.Trim(),
        BaseType = HasBaseType ? BaseType.Trim() : "",
        IsSealed = IsSealed,
        IsStatic = IsStatic,
        IsAbstract = IsAbstract,
        IsPartial = IsPartial,
    };

    public void Revalidate()
    {
        OnPropertyChanged(nameof(ValidationError));
        OnPropertyChanged(nameof(HasError));
        OnPropertyChanged(nameof(CanConfirm));
    }

    private string? Validate()
    {
        var name = Name.Trim();
        if (name.Length == 0)
            return Localization.T("Name is required.");
        if (!IsValidIdentifier(name))
            return Localization.T("Name must be a valid C# identifier.");

        var ns = Namespace.Trim();
        if (ns.Length > 0)
        {
            foreach (var part in ns.Split('.'))
            {
                if (!IsValidIdentifier(part))
                    return Localization.T("Namespace must be a valid C# namespace.");
            }
        }

        if (HasBaseType)
        {
            var baseType = BaseType.Trim();
            if (baseType.Length > 0 && !IsValidTypeName(baseType))
                return Localization.T("Base type is not a valid type name.");
        }
        return null;
    }

    private static bool IsValidIdentifier(string value)
    {
        if (string.IsNullOrEmpty(value))
            return false;
        var start = value[0] == '@' ? 1 : 0;
        if (start >= value.Length)
            return false;
        if (!(char.IsLetter(value[start]) || value[start] == '_'))
            return false;
        for (int i = start + 1; i < value.Length; i++)
        {
            if (!(char.IsLetterOrDigit(value[i]) || value[i] == '_'))
                return false;
        }
        return true;
    }

    private static bool IsValidTypeName(string value)
    {
        foreach (var c in value)
        {
            if (char.IsLetterOrDigit(c) || c is '_' or '.' or '`' or '[' or ']' or ',' or '+' or '<' or '>' or '?' or '@')
                continue;
            return false;
        }
        return true;
    }
}
