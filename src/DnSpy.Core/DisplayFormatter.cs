using System.Text;
using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>Small helpers for turning dnlib signatures into compact C#-style display strings.</summary>
public static class DisplayFormatter
{
    public static string FormatTypeDefName(TypeDef type)
    {
        var name = StripArity(type.Name?.String ?? "");
        var arity = type.GenericParameters.Count;
        if (arity > 0)
            name += "<" + string.Join(", ", type.GenericParameters.Select(p => p.Name?.String ?? "T")) + ">";
        return name;
    }

    public static string FormatTypeDefFullName(TypeDef type)
    {
        var sb = new StringBuilder();
        AppendTypeDefFullName(sb, type);
        return sb.ToString();
    }

    private static void AppendTypeDefFullName(StringBuilder sb, TypeDef type)
    {
        if (type.DeclaringType is { } declaring)
        {
            AppendTypeDefFullName(sb, declaring);
            sb.Append('/');
            sb.Append(type.Name?.String ?? "");
            return;
        }
        if (!string.IsNullOrEmpty(type.Namespace))
        {
            sb.Append(type.Namespace);
            sb.Append('.');
        }
        sb.Append(type.Name?.String ?? "");
    }

    public static string FormatMethodSignature(MethodDef method)
    {
        var sb = new StringBuilder();
        sb.Append(StripArity(method.Name?.String ?? ""));
        AppendGenericParams(sb, method);
        sb.Append('(');
        sb.Append(string.Join(", ", method.Parameters.Where(p => !p.IsHiddenThisParameter).Select(p => FormatType(p.Type))));
        sb.Append(')');
        return sb.ToString();
    }

    /// <summary>Explorer label for a method/accessor: <c>Name(params) : ReturnType</c> (constructors use the type name and void).</summary>
    public static string FormatMethodTreeNodeLabel(MethodDef method)
    {
        var name = StripArity(method.Name?.String ?? "");
        if (method.IsConstructor)
            name = FormatTypeDefName(method.DeclaringType);
        var returnType = FormatType(method.ReturnType);
        var sb = new StringBuilder();
        sb.Append(name);
        AppendGenericParams(sb, method);
        sb.Append('(');
        sb.Append(string.Join(", ", method.Parameters.Where(p => !p.IsHiddenThisParameter).Select(p => FormatType(p.Type))));
        sb.Append(") : ");
        sb.Append(string.IsNullOrEmpty(returnType) ? "void" : returnType);
        return sb.ToString();
    }

    /// <summary>Full namespace-qualified name for an ITypeDefOrRef (nested types use '.') as shown in explorer links.</summary>
    public static string FormatTypeDefOrRefName(ITypeDefOrRef? type)
    {
        if (type is null)
            return "";
        try
        {
            if (type is TypeDef td)
                return FormatTypeDefFullName(td).Replace('/', '.');
            var full = type.FullName;
            if (!string.IsNullOrEmpty(full))
                return full.Replace('/', '.');
            return type.Name?.String ?? "?";
        }
        catch
        {
            return type.Name?.String ?? "?";
        }
    }

    public static string FormatMethodName(MethodDef method)
    {
        var sb = new StringBuilder(StripArity(method.Name?.String ?? ""));
        AppendGenericParams(sb, method);
        return sb.ToString();
    }

    private static void AppendGenericParams(StringBuilder sb, MethodDef method)
    {
        if (method.GenericParameters.Count > 0)
            sb.Append('<').Append(string.Join(", ", method.GenericParameters.Select(p => p.Name?.String ?? "T"))).Append('>');
    }

    public static string FormatType(TypeSig? type, bool isHiddenThis = false)
    {
        if (isHiddenThis || type is null)
            return "";
        try
        {
            return FormatTypeCore(type, 0);
        }
        catch
        {
            return type.TypeName ?? "?";
        }
    }

    private static string FormatTypeCore(TypeSig type, int depth)
    {
        if (depth > 8)
            return "…";
        var sig = type.RemovePinnedAndModifiers();
        if (sig is ByRefSig byRef)
            return "ref " + FormatTypeCore(byRef.Next, depth + 1);
        if (sig is PtrSig ptr)
            return FormatTypeCore(ptr.Next, depth + 1) + "*";
        if (sig is SZArraySig szArray)
            return FormatTypeCore(szArray.Next, depth + 1) + "[]";
        if (sig is ArraySig array)
            return FormatTypeCore(array.Next, depth + 1) + "[" + new string(',', Math.Max(0, (int)array.Rank - 1)) + "]";
        if (sig is GenericInstSig genericInst)
        {
            var definition = genericInst.GenericType?.TypeDef;
            var name = definition is not null ? FormatTypeDefName(definition) : StripArity(genericInst.GenericType?.TypeName ?? "?");
            var args = string.Join(", ", genericInst.GenericArguments.Select(a => FormatTypeCore(a, depth + 1)));
            return $"{name}<{args}>";
        }
        if (sig is GenericVar genericVar)
            return "!" + genericVar.GenericParam?.Name?.String;
        if (sig is GenericMVar genericMVar)
            return "!!" + genericMVar.GenericParam?.Name?.String;
        if (sig is FnPtrSig fnPtr)
            return "delegate*" + (fnPtr.Signature is MethodSig ms ? "<" + string.Join(", ", ms.Params.Select(p => FormatType(p))) + ">" : "");
        if (sig is CorLibTypeSig corLib)
            return FormatElementType(corLib.ElementType, corLib.TypeName);
        if (sig is ClassSig or ValueTypeSig)
            return SimplifyTypeName(sig.TypeName);
        return SimplifyTypeName(sig.TypeName ?? "?");
    }

    private static string FormatElementType(ElementType elementType, string? fallback) => elementType switch
    {
        ElementType.Void => "void",
        ElementType.Boolean => "bool",
        ElementType.Char => "char",
        ElementType.I1 => "sbyte",
        ElementType.U1 => "byte",
        ElementType.I2 => "short",
        ElementType.U2 => "ushort",
        ElementType.I4 => "int",
        ElementType.U4 => "uint",
        ElementType.I8 => "long",
        ElementType.U8 => "ulong",
        ElementType.R4 => "float",
        ElementType.R8 => "double",
        ElementType.String => "string",
        ElementType.Object => "object",
        ElementType.I => "nint",
        ElementType.U => "nuint",
        ElementType.TypedByRef => "TypedReference",
        _ => SimplifyTypeName(fallback ?? elementType.ToString()),
    };

    private static string SimplifyTypeName(string name)
    {
        name = name.Replace('+', '.');
        // Strip a leading namespace, keeping generic arguments intact.
        var lt = name.IndexOf('<');
        var prefix = lt >= 0 ? name[..lt] : name;
        var suffix = lt >= 0 ? name[lt..] : "";
        var lastDot = prefix.LastIndexOf('.');
        if (lastDot >= 0)
            prefix = prefix[(lastDot + 1)..];
        var tick = prefix.IndexOf('`');
        if (tick >= 0)
            prefix = prefix[..tick];
        return prefix + suffix;
    }

    public static string StripArity(string name)
    {
        var tick = name.IndexOf('`');
        return tick >= 0 ? name[..tick] : name;
    }

    public static string FormatField(FieldDef field) => $"{field.Name?.String} : {FormatType(field.FieldType)}";

    public static string FormatProperty(PropertyDef property) =>
        $"{property.Name?.String} : {FormatType(property.PropertySig?.RetType)}";

    public static string FormatEvent(EventDef evt) =>
        $"{evt.Name?.String} : {FormatType(evt.EventType?.ToTypeSig())}";
}
