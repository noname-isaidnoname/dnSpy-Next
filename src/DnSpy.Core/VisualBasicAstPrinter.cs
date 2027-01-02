using System.Globalization;
using System.Reflection.Metadata.Ecma335;
using System.Text;
using dnlib.DotNet;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.TypeSystem;
using CSharpAttribute = ICSharpCode.Decompiler.CSharp.Syntax.Attribute;
using CSharpReferenceKind = ICSharpCode.Decompiler.TypeSystem.ReferenceKind;

namespace DnSpy.Core;

/// <summary>Thrown when the native AST-to-VB printer encounters a construct it cannot emit.</summary>
public sealed class VisualBasicPrinterUnsupportedException : Exception
{
    public AstNode? Node { get; }

    public VisualBasicPrinterUnsupportedException(string message, AstNode? node = null)
        : base(message)
    {
        Node = node;
    }
}

/// <summary>
/// Prints Visual Basic source directly from the ICSharpCode.Decompiler C# syntax tree. The
/// formatter/printing rules are adapted from dnSpy's GPLv3-compatible VB decompiler formatter
/// and NRefactory VB output conventions, targeting the ICSharpCode.Decompiler 11.x AST.
/// </summary>
public sealed class VisualBasicAstPrinter
{
    private static readonly HashSet<string> VbKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "AddHandler", "AddressOf", "Alias", "And", "AndAlso", "As", "Boolean", "ByRef", "Byte",
        "ByVal", "Call", "Case", "Catch", "CBool", "CByte", "CChar", "CDate", "CDbl", "CDec",
        "Char", "CInt", "Class", "CLng", "CObj", "Const", "Continue", "CSByte", "CShort", "CSng",
        "CStr", "CType", "CUInt", "CULng", "CUShort", "Date", "Decimal", "Declare", "Default",
        "Delegate", "Dim", "DirectCast", "Do", "Double", "Each", "Else", "ElseIf", "End", "EndIf",
        "Enum", "Erase", "Error", "Event", "Exit", "False", "Finally", "For", "Friend", "Function",
        "Get", "GetType", "GetXmlNamespace", "Global", "GoSub", "GoTo", "Handles", "If", "Implements",
        "Imports", "In", "Inherits", "Integer", "Interface", "Is", "IsNot", "Let", "Lib", "Like",
        "Long", "Loop", "Me", "Mod", "Module", "MustInherit", "MustOverride", "MyBase", "MyClass",
        "Namespace", "Narrowing", "New", "Next", "Not", "Nothing", "NotInheritable", "NotOverridable",
        "Object", "Of", "On", "Operator", "Option", "Optional", "Or", "OrElse", "Out", "Overloads",
        "Overridable", "Overrides", "ParamArray", "Partial", "Private", "Property", "Protected",
        "Public", "RaiseEvent", "ReadOnly", "ReDim", "REM", "RemoveHandler", "Resume", "Return",
        "SByte", "Select", "Set", "Shadows", "Shared", "Short", "Single", "Static", "Step", "Stop",
        "String", "Structure", "Sub", "SyncLock", "Then", "Throw", "To", "True", "Try", "TryCast",
        "TypeOf", "UInteger", "ULong", "UShort", "Using", "Variant", "Wend", "When", "While",
        "Widening", "With", "WithEvents", "WriteOnly", "Xor",
    };

    private readonly StringBuilder _sb = new();
    private readonly ModuleDef? _module;
    private readonly bool _includeTokenComments;
    private readonly Func<AstNode, string?>? _fallbackMember;
    private readonly CancellationToken _cancellationToken;
    private readonly string _indentString;
    private readonly bool _hexadecimalNumbers;
    private int _indent;
    private int _tempCounter;
    private readonly Stack<LoopContext> _breakStack = new();
    private readonly Stack<LoopContext> _continueStack = new();
    private TypeContext? _typeContext;
    private MethodContext? _methodContext;
    private Dictionary<string, string>? _patternBindings;
    private readonly Stack<SwitchLowering?> _switchLowerings = new();

    private enum LoopKind { For, While, Do, Select, LoweredSwitch }

    private sealed record LoopContext(LoopKind Kind, bool IsBreak, string? DiscardVariable = null);

    private sealed class InterfaceImplementation
    {
        public required string InterfaceName { get; init; }
        public required IMember Member { get; init; }
        public required string MemberName { get; init; }
    }

    private sealed class TypeContext
    {
        public required TypeDeclaration Declaration { get; init; }
        public required bool IsInterface { get; init; }
        public required bool IsModule { get; init; }
        public List<InterfaceImplementation> InterfaceMembers { get; } = new();
        public HashSet<string> EventNames { get; } = new(StringComparer.Ordinal);
    }

    private sealed class MethodContext
    {
        public bool HasYield { get; set; }
        public HashSet<string> DeclaredDiscards { get; } = new(StringComparer.Ordinal);
        public Dictionary<OutVarDeclarationExpression, string> OutVarNames { get; } = new();
        public Dictionary<string, string>? PatternBindings { get; set; }
    }

    private sealed class SwitchLowering
    {
        public Dictionary<string, string> LabelsByCaseKey { get; } = new(StringComparer.Ordinal);
        public string DefaultLabel { get; set; } = "";
        public string EndLabel { get; set; } = "";
        public int LabelCounter { get; set; }
    }

    private VisualBasicAstPrinter(
        SyntaxTree tree,
        ModuleDef? module,
        bool includeTokenComments,
        Func<AstNode, string?>? fallbackMember,
        CancellationToken cancellationToken,
        string indentString = "    ",
        bool hexadecimalNumbers = false)
    {
        _module = module;
        _includeTokenComments = includeTokenComments;
        _fallbackMember = fallbackMember;
        _cancellationToken = cancellationToken;
        _indentString = string.IsNullOrEmpty(indentString) ? "    " : indentString;
        _hexadecimalNumbers = hexadecimalNumbers;
        _ = tree;
    }

    public static VisualBasicPrintResult Print(
        SyntaxTree tree,
        ModuleDef? module = null,
        bool includeTokenComments = true,
        Func<AstNode, string?>? fallbackMember = null,
        CancellationToken cancellationToken = default,
        string indentString = "    ",
        bool hexadecimalNumbers = false)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var printer = new VisualBasicAstPrinter(tree, module, includeTokenComments, fallbackMember, cancellationToken, indentString, hexadecimalNumbers);
        return printer.PrintTree(tree);
    }

    private VisualBasicPrintResult PrintTree(SyntaxTree tree)
    {
        var imports = new List<string>();
        var assemblyAttributes = new List<AttributeSection>();
        var topMembers = new List<AstNode>();
        foreach (var member in tree.Members)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            if (member is UsingDeclaration usingDecl)
            {
                imports.Add("Imports " + FormatDottedType(usingDecl.Import));
            }
            else if (member is UsingAliasDeclaration usingAlias)
            {
                imports.Add($"Imports {EscapeIdentifier(usingAlias.Alias)} = {FormatType(usingAlias.Import)}");
            }
            else if (member is ExternAliasDeclaration externAlias)
            {
                imports.Add($"' extern alias {externAlias.Name}");
            }
            else if (member is AttributeSection section && section.AttributeTarget is "assembly" or "module")
            {
                assemblyAttributes.Add(section);
            }
            else
            {
                topMembers.Add(member);
            }
        }
        if (tree.DescendantsAndSelf.OfType<MethodDeclaration>().Any(m => m.IsExtensionMethod) &&
            !imports.Any(i => i.Contains("System.Runtime.CompilerServices", StringComparison.Ordinal)))
            imports.Insert(0, "Imports System.Runtime.CompilerServices");
        foreach (var import in imports)
            WriteLine(import);
        if (imports.Count > 0 && (assemblyAttributes.Count > 0 || topMembers.Count > 0))
            WriteLine();
        foreach (var section in assemblyAttributes)
            PrintAttributeSection(section, currentIndent: true);
        if (assemblyAttributes.Count > 0 && topMembers.Count > 0)
            WriteLine();
        if (!topMembers.Any(m => m is NamespaceDeclaration) &&
            TryGetDeclaringNamespace(topMembers, out var singleNamespace))
        {
            WriteLine("Namespace " + EscapeQualifiedName(singleNamespace));
            _indent++;
            foreach (var member in topMembers)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                PrintTopMember(member);
            }
            _indent--;
            WriteLine("End Namespace");
        }
        else
        {
            foreach (var member in topMembers)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                PrintTopMember(member);
            }
        }
        return new VisualBasicPrintResult(_sb.ToString().TrimEnd() + "\n");
    }

    private static bool TryGetDeclaringNamespace(List<AstNode> topMembers, out string @namespace)
    {
        @namespace = "";
        if (topMembers.Count == 0)
            return false;
        string? found = null;
        foreach (var member in topMembers)
        {
            ITypeDefinition? typeDef = member switch
            {
                TypeDeclaration type => AnnotationExtensions.GetSymbol(type) as ITypeDefinition,
                DelegateDeclaration del => AnnotationExtensions.GetSymbol(del) as ITypeDefinition,
                _ => null,
            };
            if (typeDef is null)
                continue;
            var ns = typeDef.Namespace ?? "";
            if (string.IsNullOrEmpty(ns))
                return false;
            if (found is null)
                found = ns;
            else if (!string.Equals(found, ns, StringComparison.Ordinal))
                return false;
        }
        if (string.IsNullOrEmpty(found))
            return false;
        @namespace = found!;
        return true;
    }

    private void PrintTopMember(AstNode member)
    {
        switch (member)
        {
            case NamespaceDeclaration ns:
                WriteLeadingTrivia(ns);
                WriteLine($"Namespace {FormatDottedType(ns.NamespaceName)}");
                _indent++;
                foreach (var child in ns.Members)
                    PrintTopMember(child);
                _indent--;
                WriteLine("End Namespace");
                WriteLine();
                break;
            case TypeDeclaration type:
                PrintType(type);
                break;
            case DelegateDeclaration del:
                PrintMemberWithFallback(del);
                break;
            case EntityDeclaration entity:
                PrintMemberWithFallback(entity);
                break;
            default:
                throw Unsupported(member, $"Unsupported top-level node {member.GetType().Name}");
        }
    }

    private void PrintType(TypeDeclaration type)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        WriteLeadingTrivia(type);
        PrintTokenComment(type);
        PrintAttributes(type.Attributes);

        var symbol = AnnotationExtensions.GetSymbol(type) as ITypeDefinition;
        var context = BuildTypeContext(type, symbol);
        var previous = _typeContext;
        _typeContext = context;

        var classKind = type.ClassType;
        if (classKind == ClassType.RecordClass) classKind = ClassType.Class;
        if (classKind == ClassType.RecordStruct) classKind = ClassType.Struct;
        var isStatic = (type.Modifiers & Modifiers.Static) != 0;
        var isModule = isStatic && type.Parent is not TypeDeclaration;
        var keyword = classKind switch
        {
            ClassType.Enum => "Enum",
            ClassType.Interface => "Interface",
            ClassType.Struct => "Structure",
            _ => isModule ? "Module" : "Class",
        };

        var header = new StringBuilder();
        header.Append(GetVisibility(type.Modifiers));
        if (classKind is ClassType.Class or ClassType.Struct)
        {
            if (!isModule)
            {
                if ((type.Modifiers & Modifiers.Abstract) != 0 && (type.Modifiers & Modifiers.Static) == 0)
                    AppendWord(header, "MustInherit");
                if ((type.Modifiers & Modifiers.Sealed) != 0 && !isModule)
                    AppendWord(header, "NotInheritable");
                if ((type.Modifiers & Modifiers.Partial) != 0)
                    AppendWord(header, "Partial");
            }
        }
        else if ((type.Modifiers & Modifiers.Partial) != 0)
            AppendWord(header, "Partial");
        AppendWord(header, keyword);
        header.Append(EscapeIdentifier(type.Name));
        header.Append(FormatTypeParameters(type.TypeParameters, type.Constraints));
        if (classKind == ClassType.Enum && type.BaseTypes.Count > 0)
            header.Append(" As ").Append(FormatType(type.BaseTypes.First()));
        WriteLine(header.ToString());

        _indent++;
        if (classKind != ClassType.Enum)
        {
            var baseTypes = GetBaseTypeLines(type, symbol);
            foreach (var baseLine in baseTypes)
                WriteLine(baseLine);
        }
        if (classKind != ClassType.Enum && (classKind != ClassType.Class || type.BaseTypes.Count > 0 || context.InterfaceMembers.Count > 0))
        {
            if (type.Members.Count > 0)
                WriteLine();
        }

        if (classKind == ClassType.Enum)
        {
            foreach (var member in type.Members.OfType<EnumMemberDeclaration>())
            {
                WriteLeadingTrivia(member);
                PrintTokenComment(member);
                PrintAttributes(member.Attributes);
                var line = EscapeIdentifier(member.Name);
                if (member.Initializer is not null)
                    line += " = " + FormatExpression(member.Initializer);
                WriteLine(line);
            }
        }
        else
        {
            foreach (var member in type.Members)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                if (member is TypeDeclaration nested)
                {
                    PrintType(nested);
                    continue;
                }
                if (member is EnumMemberDeclaration enumMember)
                {
                    PrintMemberWithFallback(enumMember);
                    continue;
                }
                if (member is DelegateDeclaration del)
                {
                    PrintMemberWithFallback(del);
                    continue;
                }
                if (member is EntityDeclaration)
                {
                    PrintMemberWithFallback(member);
                    continue;
                }
                throw Unsupported(member, $"Unsupported type member {member.GetType().Name}");
            }
        }
        _indent--;
        WriteLine($"End {keyword}");
        WriteLine();
        _typeContext = previous;
    }

    private TypeContext BuildTypeContext(TypeDeclaration type, ITypeDefinition? symbol)
    {
        var isStatic = (type.Modifiers & Modifiers.Static) != 0;
        var context = new TypeContext
        {
            Declaration = type,
            IsInterface = type.ClassType == ClassType.Interface,
            IsModule = isStatic && type.Parent is not TypeDeclaration,
        };
        foreach (var member in type.Members)
        {
            if (member is EventDeclaration ev)
            {
                foreach (var v in ev.Variables)
                    if (!string.IsNullOrEmpty(v.Name)) context.EventNames.Add(v.Name);
            }
            else if (member is CustomEventDeclaration cev && !string.IsNullOrEmpty(cev.Name))
            {
                context.EventNames.Add(cev.Name);
            }
        }
        if (symbol is not null)
        {
            foreach (var iface in symbol.DirectBaseTypes.Where(t => t.Kind == TypeKind.Interface))
            {
                var ifaceName = FormatTypeSystemName(iface);
                IEnumerable<IMember> members;
                try { members = iface.GetMembers(null, GetMemberOptions.IgnoreInheritedMembers); }
                catch { members = Array.Empty<IMember>(); }
                foreach (var m in members)
                    context.InterfaceMembers.Add(new InterfaceImplementation { InterfaceName = ifaceName, Member = m, MemberName = m.Name });
            }
        }
        return context;
    }

    private List<string> GetBaseTypeLines(TypeDeclaration type, ITypeDefinition? symbol)
    {
        var lines = new List<string>();
        var interfaceNames = new HashSet<string>(StringComparer.Ordinal);
        string? baseClass = null;
        if (symbol is not null)
        {
            foreach (var baseType in symbol.DirectBaseTypes)
            {
                if (baseType.Kind == TypeKind.Interface)
                    interfaceNames.Add(FormatTypeSystemName(baseType));
                else if (baseClass is null && baseType.FullName is not "System.Object" and not "System.ValueType")
                    baseClass = FormatTypeSystemName(baseType);
            }
        }
        var interfaceList = new List<string>();
        foreach (var astBase in type.BaseTypes)
        {
            var name = FormatType(astBase);
            if (interfaceNames.Contains(name) || interfaceNames.Contains(StripGenericArity(name)) ||
                (symbol is null && astBase is SimpleType st && st.Identifier is { } stIdentifier && stIdentifier.StartsWith("I", StringComparison.Ordinal) && stIdentifier.Length > 1 && char.IsUpper(stIdentifier[1])))
            {
                if (!interfaceList.Contains(name))
                    interfaceList.Add(name);
            }
            else if (baseClass is null && symbol is null && name is not "Object" and not "ValueType")
            {
                baseClass = name;
            }
        }
        if (baseClass is not null)
            lines.Add("Inherits " + baseClass);
        var allInterfaces = new List<string>();
        if (symbol is not null)
        {
            foreach (var name in interfaceNames)
                if (!allInterfaces.Contains(name)) allInterfaces.Add(name);
        }
        foreach (var name in interfaceList)
            if (!allInterfaces.Contains(name)) allInterfaces.Add(name);
        if (allInterfaces.Count > 0)
        {
            if (type.ClassType == ClassType.Interface)
                lines.Add("Inherits " + string.Join(", ", allInterfaces));
            else
                lines.Add("Implements " + string.Join(", ", allInterfaces));
        }
        return lines;
    }

    private static string StripGenericArity(string name)
    {
        var idx = name.IndexOf('(');
        return idx >= 0 ? name[..idx] : name;
    }

    private string FormatTypeSystemName(ICSharpCode.Decompiler.TypeSystem.IType type)
    {
        try
        {
            var typeName = VbIntrinsicTypes.Contains(type.Name) ? type.Name : EscapeIdentifier(type.Name);
            var sb = new StringBuilder(typeName);
            if (type.TypeArguments.Count > 0)
                sb.Append("(Of ").Append(string.Join(", ", type.TypeArguments.Select(FormatTypeSystemName))).Append(')');
            var text = sb.ToString();
            if (type.DeclaringType is not null)
                return FormatTypeSystemName(type.DeclaringType) + "." + text;
            return text;
        }
        catch
        {
            return EscapeIdentifier(type.Name);
        }
    }

    private void PrintMemberWithFallback(AstNode member)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var startLength = _sb.Length;
        try
        {
            WriteLeadingTrivia(member);
            if (member is EntityDeclaration entity)
            {
                if (entity is not EnumMemberDeclaration)
                {
                    PrintTokenComment(entity);
                    PrintAttributesForMember(entity);
                }
                else
                {
                    PrintTokenComment(entity);
                    PrintAttributes(entity.Attributes);
                }
            }
            else if (member is DelegateDeclaration del)
            {
                PrintTokenComment(del);
                PrintAttributes(del.Attributes);
            }
            switch (member)
            {
                case FieldDeclaration field:
                    PrintField(field);
                    break;
                case PropertyDeclaration property:
                    PrintProperty(property);
                    break;
                case IndexerDeclaration indexer:
                    PrintIndexer(indexer);
                    break;
                case EventDeclaration ev:
                    PrintEvent(ev);
                    break;
                case CustomEventDeclaration customEvent:
                    PrintCustomEvent(customEvent);
                    break;
                case ConstructorDeclaration ctor:
                    PrintConstructor(ctor);
                    break;
                case DestructorDeclaration dtor:
                    PrintDestructor(dtor);
                    break;
                case MethodDeclaration method:
                    PrintMethod(method);
                    break;
                case OperatorDeclaration op:
                    PrintOperator(op);
                    break;
                case DelegateDeclaration del2:
                    PrintDelegate(del2);
                    break;
                case EnumMemberDeclaration enumMember:
                    PrintEnumMember(enumMember);
                    break;
                default:
                    throw Unsupported(member, $"Unsupported member {member.GetType().Name}");
            }
            WriteLine();
        }
        catch (VisualBasicPrinterUnsupportedException)
        {
            _sb.Length = startLength;
            if (_fallbackMember is null)
                throw;
            var fallback = _fallbackMember(member);
            if (string.IsNullOrWhiteSpace(fallback))
                throw;
            PrintTokenCommentForFallback(member);
            WriteIndentedRaw(fallback);
            WriteLine();
        }
    }

    private void PrintTokenCommentForFallback(AstNode member)
    {
        if (member is EntityDeclaration entity)
            PrintTokenComment(entity);
        else if (member is AstNode node)
            PrintTokenComment(node);
    }

    private void WriteIndentedRaw(string text)
    {
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.TrimEnd();
            if (line.Length == 0)
                WriteLine();
            else
            {
                AppendIndent();
                _sb.Append(line);
                _sb.Append('\n');
            }
        }
    }

    private void PrintAttributesForMember(EntityDeclaration entity)
    {
        var attributes = entity.Attributes.Where(a => a.AttributeTarget is not ("return" or "param")).ToList();
        PrintAttributes(attributes);
        var returnAttrs = entity.Attributes.Where(a => a.AttributeTarget == "return").ToList();
        if (returnAttrs.Count > 0)
            PrintAttributeSection(returnAttrs[0], currentIndent: true);
    }

    private void PrintAttributes(IEnumerable<AttributeSection> sections)
    {
        foreach (var section in sections)
            PrintAttributeSection(section, currentIndent: true);
    }

    private void PrintAttributeSection(AttributeSection section, bool currentIndent)
    {
        var text = FormatAttributeSection(section);
        if (text.Length == 0) return;
        if (currentIndent)
            WriteLine(text);
        else
            _sb.Append(text);
    }

    private static string FormatAttributeSection(AttributeSection section)
    {
        var attrs = section.Attributes.Select(FormatAttribute).Where(s => s.Length > 0).ToList();
        if (attrs.Count == 0) return "";
        var target = (section.AttributeTarget ?? "").Trim();
        var prefix = target.Length == 0 ? "" :
            target.ToLowerInvariant() == "assembly" ? "Assembly: " :
            target.ToLowerInvariant() == "module" ? "Module: " :
            target.ToLowerInvariant() == "return" ? "return: " : target + ": ";
        return "<" + prefix + string.Join(", ", attrs) + ">";
    }

    private static string FormatAttributesInline(IEnumerable<AttributeSection> sections)
    {
        var parts = new List<string>();
        foreach (var section in sections)
        {
            var attrs = section.Attributes.Select(FormatAttribute).Where(s => s.Length > 0).ToList();
            if (attrs.Count == 0) continue;
            parts.Add("<" + string.Join(", ", attrs) + ">");
        }
        return parts.Count == 0 ? "" : string.Join(" ", parts) + " ";
    }

    private static string FormatAttribute(CSharpAttribute attribute)
    {
        var sb = new StringBuilder();
        sb.Append(FormatTypeStatic(attribute.Type));
        if (attribute.HasArgumentList || attribute.Arguments.Count > 0)
        {
            sb.Append('(');
            var args = new List<string>();
            foreach (var arg in attribute.Arguments)
            {
                if (arg is NamedArgumentExpression named)
                    args.Add($"{EscapeIdentifier(named.Name)}:={FormatExpressionStatic(named.Expression)}");
                else if (arg is NamedExpression namedExpr)
                    args.Add($"{EscapeIdentifier(namedExpr.Name)}:={FormatExpressionStatic(namedExpr.Expression)}");
                else
                    args.Add(FormatExpressionStatic(arg));
            }
            sb.Append(string.Join(", ", args));
            sb.Append(')');
        }
        return sb.ToString();
    }

    private void PrintEnumMember(EnumMemberDeclaration member)
    {
        var line = EscapeIdentifier(member.Name);
        if (member.Initializer is not null)
            line += " = " + FormatExpression(member.Initializer);
        WriteLine(line);
    }

    private void PrintField(FieldDeclaration field)
    {
        var sb = new StringBuilder();
        sb.Append(FormatMemberModifiers(field, isField: true));
        var fieldType = FormatType(field.ReturnType);
        var variables = new List<string>();
        foreach (var variable in field.Variables)
        {
            var part = EscapeIdentifier(variable.Name) + " As " + fieldType;
            if (variable.Initializer is not null)
                part += " = " + FormatInitializerExpression(variable.Initializer, field.ReturnType);
            variables.Add(part);
        }
        sb.Append(string.Join(", ", variables));
        WriteLine(sb.ToString());
    }

    private void PrintProperty(PropertyDeclaration property)
    {
        var modifiers = FormatMemberModifiers(property, isField: false);
        var hasGetter = property.Getter is not null;
        var hasSetter = property.Setter is not null;
        var isExpressionBodied = property.ExpressionBody is not null;
        var isAuto = property.IsAutomaticProperty ||
                     (hasGetter && property.Getter!.Body is null && !isExpressionBodied) ||
                     (!hasGetter && !hasSetter && !isExpressionBodied);
        var readonlyPrefix = !hasSetter && (hasGetter || isAuto || isExpressionBodied) ? "ReadOnly " : (!hasGetter && hasSetter ? "WriteOnly " : "");
        if (isAuto && !isExpressionBodied)
        {
            var line = new StringBuilder();
            line.Append(modifiers).Append(readonlyPrefix).Append("Property ");
            line.Append(GetDeclarationName(property, property.Name)).Append(" As ").Append(FormatType(property.ReturnType));
            if (property.Initializer is not null)
                line.Append(" = ").Append(FormatInitializerExpression(property.Initializer, property.ReturnType));
            line.Append(ImplementsClauses(property, property.Name));
            WriteLine(line.ToString());
            return;
        }

        var header = new StringBuilder();
        header.Append(modifiers).Append(readonlyPrefix).Append("Property ").Append(GetDeclarationName(property, property.Name));
        if (property.PrivateImplementationType is not null)
            header.Append(" As ").Append(FormatType(property.ReturnType));
        else
            header.Append(" As ").Append(FormatType(property.ReturnType));
        header.Append(ImplementsClauses(property, property.Name));
        WriteLine(header.ToString());
        _indent++;
        if (property.Getter is not null || isExpressionBodied)
        {
            WriteLine("Get");
            _indent++;
            if (property.Getter?.Body is not null)
                PrintBlockStatements(property.Getter.Body);
            else if (property.ExpressionBody is not null)
                WriteLine("Return " + FormatExpression(property.ExpressionBody));
            _indent--;
            WriteLine("End Get");
        }
        if (property.Setter is not null)
        {
            var setMods = GetAccessorAccessModifier(property.Setter);
            WriteLine(string.IsNullOrEmpty(setMods) ? "Set" : setMods + " Set");
            _indent++;
            if (property.Setter.Body is not null)
                PrintBlockStatements(property.Setter.Body);
            _indent--;
            WriteLine("End Set");
        }
        _indent--;
        WriteLine("End Property");
    }

    private void PrintIndexer(IndexerDeclaration indexer)
    {
        var modifiers = FormatMemberModifiers(indexer, isField: false);
        var parameters = FormatParameters(indexer.Parameters);
        var propertyName = string.IsNullOrWhiteSpace(indexer.Name) ? "Item" : GetDeclarationName(indexer, indexer.Name);
        var line = $"{modifiers}Default Property {propertyName}({parameters}) As {FormatType(indexer.ReturnType)}{ImplementsClauses(indexer, indexer.Name)}";
        WriteLine(line);
        _indent++;
        if (indexer.Getter is not null || indexer.ExpressionBody is not null)
        {
            WriteLine("Get");
            _indent++;
            if (indexer.Getter?.Body is not null)
                PrintBlockStatements(indexer.Getter.Body);
            else if (indexer.ExpressionBody is not null)
                WriteLine("Return " + FormatExpression(indexer.ExpressionBody));
            _indent--;
            WriteLine("End Get");
        }
        if (indexer.Setter is not null)
        {
            WriteLine("Set");
            _indent++;
            if (indexer.Setter.Body is not null)
                PrintBlockStatements(indexer.Setter.Body);
            _indent--;
            WriteLine("End Set");
        }
        _indent--;
        WriteLine("End Property");
    }

    private void PrintEvent(EventDeclaration ev)
    {
        var modifiers = FormatMemberModifiers(ev, isField: false);
        foreach (var variable in ev.Variables)
        {
            var line = new StringBuilder();
            line.Append(modifiers).Append("Event ").Append(GetDeclarationName(ev, variable.Name));
            line.Append(" As ").Append(FormatType(ev.ReturnType));
            line.Append(ImplementsClauses(ev, variable.Name));
            WriteLine(line.ToString());
        }
    }

    private void PrintCustomEvent(CustomEventDeclaration ev)
    {
        var modifiers = FormatMemberModifiers(ev, isField: false);
        var eventType = FormatType(ev.ReturnType);
        var header = new StringBuilder();
        header.Append(modifiers).Append("Custom Event ").Append(GetDeclarationName(ev, ev.Name));
        header.Append(" As ").Append(eventType);
        header.Append(ImplementsClauses(ev, ev.Name));
        WriteLine(header.ToString());
        _indent++;
        PrintEventAccessor("AddHandler", ev.AddAccessor, eventType);
        PrintEventAccessor("RemoveHandler", ev.RemoveAccessor, eventType);
        PrintRaiseEventAccessor(ev, eventType);
        _indent--;
        WriteLine("End Event");
    }

    private void PrintEventAccessor(string keyword, Accessor? accessor, string eventType)
    {
        if (accessor is null)
        {
            WriteLine($"{keyword}(value As {eventType})");
            WriteLine($"End {keyword}");
            return;
        }
        WriteLine($"{keyword}(value As {eventType})");
        _indent++;
        if (accessor.Body is not null)
            PrintBlockStatements(accessor.Body);
        _indent--;
        WriteLine($"End {keyword}");
    }

    private void PrintRaiseEventAccessor(CustomEventDeclaration ev, string eventType)
    {
        ICSharpCode.Decompiler.TypeSystem.IMethod? invoke = null;
        try
        {
            if (AnnotationExtensions.GetSymbol(ev) is IEvent evtSymbol)
                invoke = evtSymbol.InvokeAccessor;
        }
        catch
        {
            invoke = null;
        }
        if (invoke is null || invoke.IsAccessor)
        {
            // VB allows a custom event without a RaiseEvent block; C# custom events have no
            // explicit raise accessor, so only emit one when the metadata carries it.
            var delegateInvoke = TryResolveDelegateInvoke(ev.ReturnType);
            if (delegateInvoke is null)
                return;
            invoke = delegateInvoke;
        }
        var parameters = new List<string>();
        foreach (var p in invoke.Parameters)
            parameters.Add($"{EscapeIdentifier(p.Name)} As {FormatTypeSystemType(p.Type)}");
        WriteLine($"RaiseEvent({string.Join(", ", parameters)})");
        _indent++;
        _indent--;
        WriteLine("End RaiseEvent");
    }

    private ICSharpCode.Decompiler.TypeSystem.IMethod? TryResolveDelegateInvoke(AstType? delegateType)
    {
        try
        {
            if (delegateType?.GetSymbol() is ITypeDefinition typeDef)
                return typeDef.Methods.FirstOrDefault(m => m.Name == "Invoke");
        }
        catch
        {
            // Best effort; a missing delegate symbol simply omits the optional block.
        }
        return null;
    }

    private void PrintDelegate(DelegateDeclaration del)
    {
        var modifiers = FormatMemberModifiers(del, isField: false);
        var isSub = IsVoidType(del.ReturnType);
        var sb = new StringBuilder();
        sb.Append(modifiers).Append(isSub ? "Delegate Sub " : "Delegate Function ");
        sb.Append(EscapeIdentifier(del.Name)).Append(FormatTypeParameters(del.TypeParameters, del.Constraints));
        sb.Append('(').Append(FormatParameters(del.Parameters)).Append(')');
        if (!isSub)
            sb.Append(" As ").Append(FormatType(del.ReturnType));
        WriteLine(sb.ToString());
    }

    private void PrintConstructor(ConstructorDeclaration ctor)
    {
        var modifiers = FormatMemberModifiers(ctor, isField: false);
        var line = new StringBuilder();
        line.Append(modifiers).Append("Sub New(").Append(FormatParameters(ctor.Parameters)).Append(')');
        WriteLine(line.ToString());
        _indent++;
        if (ctor.Initializer is not null)
        {
            var target = ctor.Initializer.ConstructorInitializerType == ConstructorInitializerType.Base ? "MyBase.New" : "Me.New";
            var args = string.Join(", ", ctor.Initializer.Arguments.Select(FormatArgument));
            WriteLine($"{target}({args})");
        }
        if (ctor.Body is not null)
            PrintBlockStatements(ctor.Body);
        _indent--;
        WriteLine("End Sub");
    }

    private void PrintDestructor(DestructorDeclaration dtor)
    {
        WriteLine("Protected Overrides Sub Finalize()");
        _indent++;
        if (dtor.Body is not null)
            PrintBlockStatements(dtor.Body);
        WriteLine("MyBase.Finalize()");
        _indent--;
        WriteLine("End Sub");
    }

    private void PrintMethod(MethodDeclaration method)
    {
        var body = method.Body;
        var hasYield = body?.DescendantsAndSelf.Any(n => n is YieldReturnStatement or YieldBreakStatement) == true;
        var previousMethod = _methodContext;
        _methodContext = new MethodContext { HasYield = hasYield };
        try
        {
            var isSub = IsVoidType(method.ReturnType);
            var modifiers = FormatMemberModifiers(method, isField: false);
            if (IsDllImportMethod(method))
            {
                PrintDllImportMethod(method, modifiers, isSub);
                return;
            }
            if (method.IsExtensionMethod && !modifiers.Contains("Extension", StringComparison.Ordinal))
                WriteLine("<Extension>");
            var sb = new StringBuilder();
            sb.Append(modifiers);
            if ((method.Modifiers & Modifiers.Async) != 0)
                sb.Append("Async ");
            if (hasYield)
                sb.Append("Iterator ");
            sb.Append(isSub ? "Sub " : "Function ");
            sb.Append(GetDeclarationName(method, method.Name)).Append(FormatTypeParameters(method.TypeParameters, method.Constraints));
            sb.Append('(').Append(FormatParameters(method.Parameters)).Append(')');
            if (!isSub)
                sb.Append(" As ").Append(FormatType(method.ReturnType));
            sb.Append(ImplementsClauses(method, method.Name));
            WriteLine(sb.ToString());
            if (_typeContext?.IsInterface == true || method.Body is null || (method.Modifiers & Modifiers.Abstract) != 0)
            {
                // Interface and MustOverride members are declarations without a body/End block.
            }
            else
            {
                _indent++;
                if (body is not null)
                    PrintBlockStatements(body);
                _indent--;
                WriteLine(isSub ? "End Sub" : "End Function");
            }
        }
        finally
        {
            _methodContext = previousMethod;
        }
    }

    private static bool IsDllImportMethod(MethodDeclaration method) =>
        (method.Modifiers & Modifiers.Extern) != 0 &&
        method.Attributes.SelectMany(s => s.Attributes).Any(a =>
            FormatTypeStatic(a.Type).EndsWith("DllImport", StringComparison.Ordinal) ||
            FormatTypeStatic(a.Type).Contains("DllImportAttribute", StringComparison.Ordinal));

    private void PrintDllImportMethod(MethodDeclaration method, string modifiers, bool isSub)
    {
        string lib = "";
        string? alias = null;
        var extraArgs = new List<string>();
        foreach (var attribute in method.Attributes.SelectMany(s => s.Attributes))
        {
            var typeName = FormatTypeStatic(attribute.Type);
            if (!typeName.EndsWith("DllImport", StringComparison.Ordinal) && !typeName.Contains("DllImportAttribute", StringComparison.Ordinal))
                continue;
            var args = attribute.Arguments.ToList();
            if (args.Count > 0 && args[0] is PrimitiveExpression { Value: string s })
                lib = s;
            for (var i = 1; i < args.Count; i++)
            {
                if (args[i] is NamedArgumentExpression named)
                {
                    if (named.Name == "EntryPoint" && named.Expression is PrimitiveExpression { Value: string entry })
                        alias = entry;
                    else if (named.Name is "CharSet" or "CallingConvention" or "SetLastError" or "ExactSpelling")
                        extraArgs.Add($"{named.Name}:={FormatExpression(named.Expression)}");
                }
            }
        }
        var sb = new StringBuilder();
        sb.Append(StripSharedFromModifiers(modifiers));
        sb.Append("Declare ").Append(isSub ? "Sub " : "Function ");
        sb.Append(EscapeIdentifier(method.Name));
        sb.Append(" Lib ").Append(FormatStringLiteral(lib));
        if (!string.IsNullOrEmpty(alias) && alias != method.Name)
            sb.Append(" Alias ").Append(FormatStringLiteral(alias!));
        if (extraArgs.Count > 0)
            sb.Append(" (").Append(string.Join(", ", extraArgs)).Append(')');
        sb.Append('(').Append(FormatParameters(method.Parameters)).Append(')');
        if (!isSub)
            sb.Append(" As ").Append(FormatType(method.ReturnType));
        WriteLine(sb.ToString());
    }

    private static string StripSharedFromModifiers(string modifiers) =>
        string.Join(" ", modifiers.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(m => !string.Equals(m, "Shared", StringComparison.Ordinal))).TrimEnd() + (string.IsNullOrWhiteSpace(modifiers) ? "" : " ");

    private void PrintOperator(OperatorDeclaration op)
    {
        var modifiers = FormatMemberModifiers(op, isField: false);
        var operatorType = op.OperatorType;
        if (operatorType is OperatorType.Increment or OperatorType.CheckedIncrement or OperatorType.Decrement or OperatorType.CheckedDecrement)
        {
            var methodName = operatorType is OperatorType.Increment or OperatorType.CheckedIncrement ? "op_Increment" : "op_Decrement";
            var header = new StringBuilder();
            header.Append(modifiers).Append("Function ").Append(methodName);
            header.Append('(').Append(FormatParameters(op.Parameters)).Append(')');
            header.Append(" As ").Append(FormatType(op.ReturnType));
            WriteLine(header.ToString());
            if (op.Body is not null && (op.Modifiers & Modifiers.Abstract) == 0 && _typeContext?.IsInterface != true)
            {
                _indent++;
                PrintBlockStatements(op.Body);
                _indent--;
                WriteLine("End Function");
            }
            return;
        }
        var keyword = new StringBuilder();
        if (operatorType is OperatorType.Implicit)
            keyword.Append("Widening ");
        else if (operatorType is OperatorType.Explicit or OperatorType.CheckedExplicit)
            keyword.Append("Narrowing ");
        var opText = operatorType switch
        {
            OperatorType.LogicalNot or OperatorType.OnesComplement => "Not",
            OperatorType.True => "IsTrue",
            OperatorType.False => "IsFalse",
            OperatorType.Implicit or OperatorType.Explicit or OperatorType.CheckedExplicit => "CType",
            OperatorType.Addition or OperatorType.CheckedAddition or OperatorType.UnaryPlus => "+",
            OperatorType.Subtraction or OperatorType.CheckedSubtraction or OperatorType.UnaryNegation or OperatorType.CheckedUnaryNegation => "-",
            OperatorType.Multiply or OperatorType.CheckedMultiply => "*",
            OperatorType.Division or OperatorType.CheckedDivision => "/",
            OperatorType.Modulus => "Mod",
            OperatorType.BitwiseAnd => "And",
            OperatorType.BitwiseOr => "Or",
            OperatorType.ExclusiveOr => "Xor",
            OperatorType.LeftShift => "<<",
            OperatorType.RightShift or OperatorType.UnsignedRightShift => ">>",
            OperatorType.Equality => "=",
            OperatorType.Inequality => "<>",
            OperatorType.GreaterThan => ">",
            OperatorType.LessThan => "<",
            OperatorType.GreaterThanOrEqual => ">=",
            OperatorType.LessThanOrEqual => "<=",
            _ => "Not",
        };
        var line = new StringBuilder();
        line.Append(modifiers).Append(keyword).Append("Operator ").Append(opText);
        line.Append('(').Append(FormatParameters(op.Parameters)).Append(')');
        if (!IsVoidType(op.ReturnType))
            line.Append(" As ").Append(FormatType(op.ReturnType));
        WriteLine(line.ToString());
        if (op.Body is not null && (op.Modifiers & Modifiers.Abstract) == 0 && _typeContext?.IsInterface != true)
        {
            _indent++;
            PrintBlockStatements(op.Body);
            _indent--;
            WriteLine("End Operator");
        }
    }

    private string FormatMemberModifiers(EntityDeclaration entity, bool isField)
    {
        var mods = entity.Modifiers;
        var sb = new StringBuilder();
        var visibility = GetVisibility(mods);
        if (!string.IsNullOrEmpty(visibility))
            sb.Append(visibility);
        var isModule = _typeContext?.IsModule == true;
        if ((mods & Modifiers.Static) != 0 && !isModule)
            AppendWord(sb, "Shared");
        if ((mods & Modifiers.Readonly) != 0)
            AppendWord(sb, isField ? "ReadOnly" : "ReadOnly");
        if ((mods & Modifiers.Const) != 0)
            AppendWord(sb, "Const");
        if ((mods & Modifiers.Abstract) != 0)
            AppendWord(sb, "MustOverride");
        if ((mods & Modifiers.Virtual) != 0)
            AppendWord(sb, "Overridable");
        if ((mods & Modifiers.Override) != 0)
            AppendWord(sb, "Overrides");
        if ((mods & Modifiers.Sealed) != 0 && (mods & Modifiers.Override) != 0)
            AppendWord(sb, "NotOverridable");
        if ((mods & Modifiers.New) != 0)
            AppendWord(sb, "Shadows");
        if ((mods & Modifiers.Partial) != 0)
            AppendWord(sb, "Partial");
        if ((mods & Modifiers.Async) != 0 && entity is not MethodDeclaration)
            AppendWord(sb, "Async");
        if (entity is PropertyDeclaration prop)
        {
            var getter = prop.Getter;
            var setter = prop.Setter;
            if (getter is not null && setter is not null)
            {
                if (getter.Modifiers.HasFlag(Modifiers.Private) || setter.Modifiers.HasFlag(Modifiers.Private))
                    sb.Append("Public ");
            }
        }
        return sb.ToString();
    }

    private string GetAccessorAccessModifier(Accessor accessor)
    {
        if ((accessor.Modifiers & Modifiers.Private) != 0 && _typeContext?.IsInterface != true)
            return "Private";
        if ((accessor.Modifiers & Modifiers.Protected) != 0)
            return "Protected";
        if ((accessor.Modifiers & Modifiers.Internal) != 0)
            return "Friend";
        return "";
    }

    private static string GetVisibility(Modifiers mods)
    {
        var visibility = mods & Modifiers.VisibilityMask;
        if ((visibility & Modifiers.Public) != 0)
            return "Public ";
        if ((visibility & Modifiers.Protected) != 0 && (visibility & Modifiers.Internal) != 0)
            return "Protected Friend ";
        if ((visibility & Modifiers.Protected) != 0)
            return "Protected ";
        if ((visibility & Modifiers.Internal) != 0)
            return "Friend ";
        if ((visibility & Modifiers.Private) != 0)
            return "Private ";
        return "";
    }

    private static AstType? GetPrivateImplementationType(EntityDeclaration member) => member switch
    {
        MethodDeclaration method => method.PrivateImplementationType,
        PropertyDeclaration property => property.PrivateImplementationType,
        IndexerDeclaration indexer => indexer.PrivateImplementationType,
        CustomEventDeclaration customEvent => customEvent.PrivateImplementationType,
        _ => null,
    };

    private string GetDeclarationName(EntityDeclaration member, string memberName)
    {
        var privateType = GetPrivateImplementationType(member);
        if (privateType is null)
            return EscapeIdentifier(memberName);
        var interfaceName = FormatType(privateType);
        var sanitized = new string(interfaceName.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray());
        if (string.IsNullOrEmpty(sanitized))
            sanitized = "Interface";
        return EscapeIdentifier(sanitized + "_" + memberName);
    }

    private string ImplementsClauses(EntityDeclaration member, string memberName)
    {
        if (_typeContext is null || _typeContext.IsInterface)
            return "";
        var privateType = GetPrivateImplementationType(member);
        if (privateType is not null)
            return $" Implements {FormatType(privateType)}.{EscapeIdentifier(memberName)}";
        if (_typeContext.InterfaceMembers.Count == 0)
            return "";
        var sym = AnnotationExtensions.GetSymbol(member) as IMember;
        if (sym is null)
            return "";
        if ((member.Modifiers & Modifiers.Public) == 0)
            return "";
        List<string>? clauses = null;
        foreach (var impl in _typeContext.InterfaceMembers)
        {
            if (!string.Equals(impl.MemberName, memberName, StringComparison.Ordinal))
                continue;
            if (sym is ICSharpCode.Decompiler.TypeSystem.IMethod method && impl.Member is ICSharpCode.Decompiler.TypeSystem.IMethod ifaceMethod)
            {
                if (method.Parameters.Count != ifaceMethod.Parameters.Count || method.TypeParameters.Count != ifaceMethod.TypeParameters.Count)
                    continue;
            }
            clauses ??= new List<string>();
            var clause = $"{impl.InterfaceName}.{EscapeIdentifier(impl.MemberName)}";
            if (!clauses.Contains(clause))
                clauses.Add(clause);
        }
        return clauses is { Count: > 0 } ? " Implements " + string.Join(", ", clauses) : "";
    }

    private string FormatParameters(IEnumerable<ParameterDeclaration> parameters)
    {
        var list = new List<string>();
        foreach (var parameter in parameters)
        {
            var sb = new StringBuilder();
            var inlineAttrs = FormatAttributesInline(parameter.Attributes);
            if (inlineAttrs.Length > 0)
                sb.Append(inlineAttrs);
            if (parameter.IsParams)
                sb.Append("ParamArray ");
            if ((parameter.ParameterModifier is CSharpReferenceKind.Ref or CSharpReferenceKind.Out) && !parameter.IsParams)
                sb.Append("ByRef ");
            if (parameter.DefaultExpression is not null)
                sb.Append("Optional ");
            sb.Append(EscapeIdentifier(parameter.Name));
            sb.Append(" As ").Append(FormatType(parameter.Type));
            if (parameter.DefaultExpression is not null)
                sb.Append(" = ").Append(FormatExpression(parameter.DefaultExpression));
            list.Add(sb.ToString());
        }
        return string.Join(", ", list);
    }

    private string FormatTypeParameters(IEnumerable<TypeParameterDeclaration> typeParameters, IEnumerable<Constraint>? constraints = null)
    {
        var list = typeParameters.ToList();
        if (list.Count == 0) return "";
        var constraintMap = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        if (constraints is not null)
        {
            foreach (var constraint in constraints)
            {
                var parts = new List<string>();
                foreach (var baseType in constraint.BaseTypes)
                    parts.Add(FormatConstraintType(baseType));
                if (parts.Count > 0)
                    constraintMap[constraint.TypeParameter?.Identifier ?? ""] = parts;
            }
        }
        return "(Of " + string.Join(", ", list.Select(tp =>
        {
            var name = EscapeIdentifier(tp.Name);
            if (constraintMap.TryGetValue(tp.Name, out var parts) && parts.Count > 0)
            {
                var constraintText = parts.Count == 1 ? parts[0] : "{" + string.Join(", ", parts) + "}";
                return name + " As " + constraintText;
            }
            return name;
        })) + ")";
    }

    private static string FormatConstraintType(AstType baseType)
    {
        string raw = baseType switch
        {
            SimpleType st => st.Identifier ?? "",
            PrimitiveType pt => pt.Keyword ?? "",
            _ => baseType.ToString() ?? "",
        };
        return raw.ToLowerInvariant() switch
        {
            "class" => "Class",
            "struct" or "valuetype" or "system.valuetype" or "unmanaged" => "Structure",
            "new" or "new()" => "New",
            "notnull" => "Class",
            _ => FormatTypeStatic(baseType),
        };
    }

    private void WriteTypeConstraints(IEnumerable<Constraint> constraints)
    {
        foreach (var constraint in constraints)
        {
            var parts = new List<string>();
            foreach (var baseType in constraint.BaseTypes)
            {
                var name = FormatType(baseType);
                if (name == "ValueType") parts.Add("Structure");
                else if (name == "Object") parts.Add("Class");
                else parts.Add(name);
            }
            if (parts.Count > 1)
                WriteLine($"Where {EscapeIdentifier(constraint.TypeParameter.Identifier)} As {{{string.Join(", ", parts)}}}");
            else if (parts.Count == 1)
                WriteLine($"Where {EscapeIdentifier(constraint.TypeParameter.Identifier)} As {parts[0]}");
        }
    }

    private void PrintTypeConstraints(IEnumerable<Constraint> constraints)
    {
        foreach (var constraint in constraints)
        {
            var parts = new List<string>();
            foreach (var baseType in constraint.BaseTypes)
            {
                var name = FormatType(baseType);
                if (name == "ValueType") parts.Add("Structure");
                else if (name == "Object") parts.Add("Class");
                else parts.Add(name);
            }
            if (parts.Count > 1)
                WriteLine($"Where {EscapeIdentifier(constraint.TypeParameter.Identifier)} As {{{string.Join(", ", parts)}}}");
            else if (parts.Count == 1)
                WriteLine($"Where {EscapeIdentifier(constraint.TypeParameter.Identifier)} As {parts[0]}");
        }
    }

    // ---------------------------------------------------------------------
    // Statements
    // ---------------------------------------------------------------------

    private void PrintBlockStatements(BlockStatement block)
    {
        foreach (var statement in block.Statements)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            PrintStatement(statement);
        }
    }

    private void PrintStatement(Statement statement)
    {
        WriteLeadingTrivia(statement);
        switch (statement)
        {
            case BlockStatement block:
                PrintBlockStatements(block);
                break;
            case ExpressionStatement expr:
                PrintExpressionStatement(expr);
                break;
            case VariableDeclarationStatement decl:
                PrintVariableDeclaration(decl);
                break;
            case IfElseStatement ifElse:
                PrintIfElse(ifElse);
                break;
            case ForStatement forStatement:
                PrintForStatement(forStatement);
                break;
            case ForeachStatement foreachStatement:
                PrintForeachStatement(foreachStatement);
                break;
            case WhileStatement whileStatement:
                WriteLine("While " + FormatCondition(whileStatement.Condition, null));
                _breakStack.Push(new LoopContext(LoopKind.While, true));
                _continueStack.Push(new LoopContext(LoopKind.While, false));
                _indent++;
                PrintEmbeddedStatement(whileStatement.EmbeddedStatement);
                _indent--;
                _breakStack.Pop();
                _continueStack.Pop();
                WriteLine("End While");
                break;
            case DoWhileStatement doWhile:
                WriteLine("Do");
                _breakStack.Push(new LoopContext(LoopKind.Do, true));
                _continueStack.Push(new LoopContext(LoopKind.Do, false));
                _indent++;
                PrintEmbeddedStatement(doWhile.EmbeddedStatement);
                _indent--;
                _breakStack.Pop();
                _continueStack.Pop();
                WriteLine("Loop While " + FormatCondition(doWhile.Condition, null));
                break;
            case SwitchStatement switchStatement:
                PrintSwitchStatement(switchStatement);
                break;
            case TryCatchStatement tryCatch:
                PrintTryCatch(tryCatch);
                break;
            case UsingStatement usingStatement:
                PrintUsingStatement(usingStatement);
                break;
            case LockStatement lockStatement:
                WriteLine("SyncLock " + FormatExpression(lockStatement.Expression));
                _indent++;
                PrintEmbeddedStatement(lockStatement.EmbeddedStatement);
                _indent--;
                WriteLine("End SyncLock");
                break;
            case ReturnStatement returnStatement:
                PrintReturnStatement(returnStatement);
                break;
            case YieldReturnStatement yieldReturn:
                WriteLine("Yield " + FormatExpression(yieldReturn.Expression));
                break;
            case YieldBreakStatement:
                WriteLine("Return");
                break;
            case ThrowStatement throwStatement:
                WriteLine(throwStatement.Expression is null ? "Throw" : "Throw " + FormatThrowOperand(throwStatement.Expression));
                break;
            case BreakStatement:
                WriteLine(BreakStatementText());
                break;
            case ContinueStatement:
                WriteLine(ContinueStatementText());
                break;
            case LabelStatement label:
                WriteLine(EscapeIdentifier(label.Label) + ":");
                break;
            case GotoCaseStatement gotoCase:
                WriteLine("GoTo " + CurrentCaseLabel(gotoCase.LabelExpression));
                break;
            case GotoDefaultStatement:
                WriteLine("GoTo " + CurrentDefaultLabel());
                break;
            case GotoStatement gotoStatement:
                WriteLine("GoTo " + EscapeIdentifier(gotoStatement.Label));
                break;
            case CheckedStatement checkedStatement:
                PrintBlockStatements(checkedStatement.Body);
                break;
            case UncheckedStatement uncheckedStatement:
                PrintBlockStatements(uncheckedStatement.Body);
                break;
            case UnsafeStatement unsafeStatement:
                PrintBlockStatements(unsafeStatement.Body);
                break;
            case FixedStatement fixedStatement:
                PrintFixedStatement(fixedStatement);
                break;
            case EmptyStatement:
                break;
            case LocalFunctionDeclarationStatement localFunction:
                PrintLocalFunction(localFunction);
                break;
            default:
                throw Unsupported(statement, $"Unsupported statement {statement.GetType().Name}");
        }
    }

    private void PrintFixedStatement(FixedStatement fixedStatement)
    {
        var type = FormatType(fixedStatement.Type);
        foreach (var variable in fixedStatement.Variables)
        {
            var name = EscapeIdentifier(variable.Name);
            if (variable.Initializer is not null)
                WriteLine($"Dim {name} As {type} = {FormatExpression(variable.Initializer)}");
            else
                WriteLine($"Dim {name} As {type}");
        }
        PrintEmbeddedStatement(fixedStatement.EmbeddedStatement);
    }

    private void PrintLocalFunction(LocalFunctionDeclarationStatement localFunction)
    {
        var decl = localFunction.Declaration;
        var name = EscapeIdentifier(decl.Name);
        var isSub = IsVoidType(decl.ReturnType);
        var hasYield = decl.Body?.DescendantsAndSelf.Any(n => n is YieldReturnStatement or YieldBreakStatement) == true;
        var isAsync = (decl.Modifiers & Modifiers.Async) != 0;
        _methodContext ??= new MethodContext();
        var previousBindings = _methodContext.PatternBindings;
        _methodContext.PatternBindings = null;
        try
        {
            var lambda = FormatMethodLambda(decl, isSub, isAsync, hasYield);
            WriteLine($"Dim {name} = {lambda}");
        }
        finally
        {
            if (_methodContext is not null)
                _methodContext.PatternBindings = previousBindings;
        }
    }

    private string CurrentCaseLabel(Expression labelExpression)
    {
        if (_switchLowerings.Count > 0 && _switchLowerings.Peek() is { } lowering)
        {
            var key = CaseKey(labelExpression);
            if (lowering.LabelsByCaseKey.TryGetValue(key, out var label))
                return label;
            var generated = "__case_" + (++lowering.LabelCounter);
            lowering.LabelsByCaseKey[key] = generated;
            return generated;
        }
        return "case";
    }

    private string CurrentDefaultLabel()
    {
        if (_switchLowerings.Count > 0 && _switchLowerings.Peek() is { } lowering)
        {
            if (string.IsNullOrEmpty(lowering.DefaultLabel))
                lowering.DefaultLabel = "__case_else";
            return lowering.DefaultLabel;
        }
        return "case_else";
    }

    private static string CaseKey(Expression expression) => expression.ToString();

    private string BreakStatementText()
    {
        if (_breakStack.Count == 0)
            return "Exit Sub";
        var ctx = _breakStack.Peek();
        if (ctx.Kind == LoopKind.LoweredSwitch && _switchLowerings.Count > 0 && _switchLowerings.Peek() is { } lowering)
            return "GoTo " + lowering.EndLabel;
        return ctx.Kind switch
        {
            LoopKind.For => "Exit For",
            LoopKind.While => "Exit While",
            LoopKind.Do => "Exit Do",
            LoopKind.Select => "Exit Select",
            LoopKind.LoweredSwitch => "Exit Select",
            _ => "Exit Sub",
        };
    }

    private string ContinueStatementText()
    {
        if (_continueStack.Count == 0)
            return "Continue";
        var ctx = _continueStack.Peek();
        return ctx.Kind switch
        {
            LoopKind.For => "Continue For",
            LoopKind.While => "Continue While",
            LoopKind.Do => "Continue Do",
            _ => "Continue",
        };
    }

    private void PrintEmbeddedStatement(Statement statement)
    {
        if (statement is BlockStatement block)
            PrintBlockStatements(block);
        else
            PrintStatement(statement);
    }

    private void PrintVariableDeclaration(VariableDeclarationStatement decl)
    {
        var type = FormatType(decl.Type);
        foreach (var variable in decl.Variables)
        {
            var name = EscapeIdentifier(variable.Name);
            if (variable.Initializer is null)
            {
                WriteLine($"Dim {name} As {type}");
                continue;
            }
            if (variable.Initializer is ObjectCreateExpression { Initializer: { } init } objCreate &&
                init.Elements.Any(e => e is NamedExpression { Expression: ArrayInitializerExpression }))
            {
                WriteLine($"Dim {name} As {type} = {FormatObjectCreateWithSimpleInitializers(objCreate)}");
                EmitObjectInitializerStatements(name, init, objCreate.Type);
                continue;
            }
            var unwrappedInitializer = UnwrapParentheses(variable.Initializer);
            if (unwrappedInitializer is AssignmentExpression nestedAssign)
            {
                var nestedValue = EmitNestedAssignment(nestedAssign);
                WriteLine($"Dim {name} As {type} = {nestedValue}");
                continue;
            }
            if (ContainsThrowExpression(variable.Initializer))
            {
                WriteLine($"Dim {name} As {type} = Nothing");
                if (TryPrintThrowExpression(variable.Initializer, name))
                    continue;
            }
            var outVars = new List<OutVarDescription>();
            CollectOutVars(variable.Initializer, outVars);
            foreach (var ov in outVars)
                WriteLine($"Dim {EscapeIdentifier(ov.Name)} As {ov.Type} = Nothing");
            WriteLine($"Dim {name} As {type} = {FormatExpression(variable.Initializer)}");
        }
    }

    private static bool ContainsThrowExpression(Expression expression) =>
        expression.DescendantsAndSelf.Any(n => n is ThrowExpression);

    private void PrintReturnStatement(ReturnStatement returnStatement)
    {
        if (returnStatement.Expression is null)
        {
            WriteLine("Return");
            return;
        }
        if (ContainsThrowExpression(returnStatement.Expression) && TryPrintThrowExpression(returnStatement.Expression, null))
            return;
        WriteLine("Return " + FormatExpression(returnStatement.Expression));
    }

    private bool TryPrintThrowExpression(Expression value, string? assignTarget)
    {
        if (value is ThrowExpression directThrow)
        {
            WriteLine("Throw " + FormatThrowOperand(directThrow.Expression));
            return true;
        }
        if (value is ParenthesizedExpression paren)
            return TryPrintThrowExpression(paren.Expression, assignTarget);
        if (value is BinaryOperatorExpression { Operator: BinaryOperatorType.NullCoalescing, Right: ThrowExpression throwExpr } coalesce)
        {
            var temp = "__coalesce" + (++_tempCounter);
            WriteLine($"Dim {temp} = {FormatExpression(coalesce.Left)}");
            WriteLine($"If {temp} IsNot Nothing Then");
            _indent++;
            EmitThrowAwareBranchText(temp, assignTarget);
            _indent--;
            WriteLine("Else");
            _indent++;
            WriteLine("Throw " + FormatExpression(throwExpr.Expression));
            _indent--;
            WriteLine("End If");
            return true;
        }
        if (value is ConditionalExpression cond)
        {
            WriteLine($"If {FormatCondition(cond.Condition, null)} Then");
            _indent++;
            if (!TryPrintThrowExpression(cond.TrueExpression, assignTarget))
                EmitThrowAwareBranch(cond.TrueExpression, assignTarget);
            _indent--;
            WriteLine("Else");
            _indent++;
            if (!TryPrintThrowExpression(cond.FalseExpression, assignTarget))
                EmitThrowAwareBranch(cond.FalseExpression, assignTarget);
            _indent--;
            WriteLine("End If");
            return true;
        }
        return false;
    }

    private void EmitThrowAwareBranch(Expression branch, string? assignTarget)
    {
        var text = FormatExpression(branch);
        EmitThrowAwareBranchText(text, assignTarget);
    }

    private void EmitThrowAwareBranchText(string text, string? assignTarget)
    {
        if (assignTarget is null)
            WriteLine("Return " + text);
        else
            WriteLine($"{assignTarget} = {text}");
    }

    private void EmitObjectInitializerStatements(string target, ArrayInitializerExpression init, AstType createdType)
    {
        // Simple named properties are emitted in the object's With { ... } initializer so init-only
        // properties stay legal in VB; only collection-member initializers are added as statements.
        foreach (var element in init.Elements)
        {
            if (element is NamedExpression named)
            {
                if (named.Expression is ArrayInitializerExpression collection)
                {
                    foreach (var item in collection.Elements)
                    {
                        if (item is ArrayInitializerExpression pair)
                        {
                            var args = string.Join(", ", pair.Elements.Select(FormatExpression));
                            WriteLine($"{target}.{EscapeIdentifier(named.Name)}.Add({args})");
                        }
                        else
                        {
                            WriteLine($"{target}.{EscapeIdentifier(named.Name)}.Add({FormatExpression(item)})");
                        }
                    }
                }
            }
            else
            {
                WriteLine($"{target}.Add({FormatExpression(element)})");
            }
        }
    }

    private string FormatObjectCreateWithSimpleInitializers(ObjectCreateExpression oc)
    {
        var sb = new StringBuilder();
        sb.Append("New ").Append(FormatType(oc.Type)).Append('(');
        sb.Append(string.Join(", ", oc.Arguments.Select(FormatArgument)));
        sb.Append(')');
        if (oc.Initializer is { Elements.Count: > 0 } init)
        {
            var simple = init.Elements.OfType<NamedExpression>()
                .Where(e => e.Expression is not ArrayInitializerExpression)
                .ToList();
            if (simple.Count > 0)
            {
                sb.Append(" With { ");
                sb.Append(string.Join(", ", simple.Select(e => $".{EscapeIdentifier(e.Name)} = {FormatExpression(e.Expression)}")));
                sb.Append(" }");
            }
        }
        return sb.ToString();
    }

    private void PrintExpressionStatement(ExpressionStatement statement)
    {
        var expr = statement.Expression;
        AssignmentExpression? assign = expr as AssignmentExpression;
        if (expr is ThrowExpression directThrow)
        {
            WriteLine("Throw " + FormatThrowOperand(directThrow.Expression));
            return;
        }
        if (TryPrintEventInvocation(expr))
            return;
        if (assign is not null && assign.Operator == AssignmentOperatorType.Assign &&
            assign.Left is IdentifierExpression { Identifier: "_" })
        {
            WriteLine($"Dim __discard{++_tempCounter} = {FormatExpression(assign.Right)}");
            return;
        }
        if (assign is not null)
        {
            if (assign.Operator == AssignmentOperatorType.Assign && ContainsThrowExpression(assign.Right) &&
                TryPrintThrowExpression(assign.Right, FormatExpression(assign.Left)))
                return;
            if (assign.Operator == AssignmentOperatorType.Assign && UnwrapParentheses(assign.Right) is AssignmentExpression nestedAssign)
            {
                var nestedValue = EmitNestedAssignment(nestedAssign);
                WriteLine($"{FormatExpression(assign.Left)} = {nestedValue}");
                return;
            }
        }
        var outVars = new List<OutVarDescription>();
        CollectOutVars(expr, outVars);
        foreach (var ov in outVars)
            WriteLine($"Dim {EscapeIdentifier(ov.Name)} As {ov.Type} = Nothing");

        if (IsEventHandlerAssignment(assign, out var eventAction, out var eventExpression, out var handlerExpression))
        {
            WriteLine($"{eventAction} {FormatExpression(eventExpression)}, {FormatMethodGroup(handlerExpression)}");
            return;
        }
        if (expr is UnaryOperatorExpression unary && TryFormatIncrementAssignment(unary, out var incrementStatement))
        {
            WriteLine(incrementStatement);
            return;
        }
        if (expr is UnaryOperatorExpression { Operator: UnaryOperatorType.NullConditionalRewrap } rewrap)
        {
            WriteLine(FormatExpression(rewrap.Expression));
            return;
        }
        if (expr is not InvocationExpression and not AssignmentExpression and not UnaryOperatorExpression and not NamedExpression)
        {
            WriteLine($"Dim __discard{++_tempCounter} = {FormatExpression(expr)}");
            return;
        }
        WriteLine(FormatExpression(expr));
    }

    private bool TryPrintEventInvocation(Expression expression)
    {
        while (expression is UnaryOperatorExpression { Operator: UnaryOperatorType.NullConditional or UnaryOperatorType.NullConditionalRewrap } wrapper)
            expression = wrapper.Expression;
        if (expression is not InvocationExpression invocation)
            return false;
        var args = string.Join(", ", invocation.Arguments.Select(FormatArgument));
        Expression? target = invocation.Target;
        if (target is MemberReferenceExpression { MemberName: "Invoke" } invokeRef)
            target = invokeRef.Target;
        while (target is UnaryOperatorExpression { Operator: UnaryOperatorType.NullConditional or UnaryOperatorType.NullConditionalRewrap } nullable)
            target = nullable.Expression;
        if (target is null)
            return false;
        var name = target switch
        {
            IdentifierExpression id => id.Identifier,
            MemberReferenceExpression mr => mr.MemberName,
            _ => null,
        };
        if (string.IsNullOrEmpty(name))
            return false;
        var isEvent = _typeContext?.EventNames.Contains(name) == true;
        if (!isEvent)
        {
            try
            {
                var symbol = AnnotationExtensions.GetSymbol(target);
                isEvent = symbol is IEvent || symbol?.GetType().Name.Contains("Event", StringComparison.Ordinal) == true;
            }
            catch
            {
                isEvent = false;
            }
        }
        if (!isEvent)
            return false;
        WriteLine($"RaiseEvent {FormatExpression(target)}({args})");
        return true;
    }

    private string EmitNestedAssignment(AssignmentExpression assign)
    {
        if (assign.Operator != AssignmentOperatorType.Assign)
        {
            WriteLine(FormatAssignment(assign));
            return FormatExpression(assign.Left);
        }
        var left = FormatExpression(assign.Left);
        var right = UnwrapParentheses(assign.Right);
        if (right is AssignmentExpression nested)
        {
            var nestedValue = EmitNestedAssignment(nested);
            WriteLine($"{left} = {nestedValue}");
            return left;
        }
        if (ContainsThrowExpression(right))
        {
            if (TryPrintThrowExpression(right, left))
                return left;
        }
        WriteLine($"{left} = {FormatExpression(right)}");
        return left;
    }

    private string FormatMethodGroup(Expression expression)
    {
        if (expression is not (IdentifierExpression or MemberReferenceExpression))
            return FormatExpression(expression);
        try
        {
            var resolved = AnnotationExtensions.GetSymbol(expression);
            if (resolved is ICSharpCode.Decompiler.TypeSystem.IMethod && resolved is not IProperty and not IEvent)
                return "AddressOf " + FormatExpression(expression);
        }
        catch
        {
            // Keep the plain expression when symbols are unavailable.
        }
        return FormatExpression(expression);
    }

    private void PrintIfElse(IfElseStatement ifElse)
    {
        if (TryGetNegatedPatternBindings(ifElse.Condition, out var conditionText, out var preDeclarations, out var matchedAssignments))
        {
            foreach (var declaration in preDeclarations)
                WriteLine("Dim " + declaration + " = Nothing");
            WriteLine("If " + conditionText + " Then");
            _indent++;
            PrintEmbeddedStatement(ifElse.TrueStatement);
            _indent--;
            WriteLine("Else");
            _indent++;
            foreach (var assignment in matchedAssignments)
                WriteLine(assignment);
            if (ifElse.FalseStatement is not null && ifElse.FalseStatement is not BlockStatement { Statements.Count: 0 })
                PrintEmbeddedStatement(ifElse.FalseStatement!);
            _indent--;
            WriteLine("End If");
            return;
        }
        PrintIfBlock(ifElse, "If", "ElseIf");
        if (ifElse.FalseStatement is not null && ifElse.FalseStatement is not BlockStatement { Statements.Count: 0 })
        {
            WriteLine("Else");
            _indent++;
            PrintEmbeddedStatement(ifElse.FalseStatement!);
            _indent--;
        }
        WriteLine("End If");
    }

    private bool TryGetNegatedPatternBindings(Expression condition, out string conditionText, out List<string> declarations, out List<string> assignments)
    {
        conditionText = "";
        declarations = new List<string>();
        assignments = new List<string>();
        var unwrapped = UnwrapParentheses(condition);
        if (unwrapped is not UnaryOperatorExpression { Expression: { } inner } unary ||
            unary.Operator is not (UnaryOperatorType.PatternNot or UnaryOperatorType.Not))
            return false;
        var patternCore = UnwrapParentheses(inner);
        if (patternCore is not (DeclarationExpression or RecursivePatternExpression or BinaryOperatorExpression { Operator: BinaryOperatorType.IsPattern }))
            return false;
        var bindings = new List<string>();
        var positive = FormatCondition(inner, bindings);
        if (bindings.Count == 0)
            return false;
        foreach (var binding in bindings)
        {
            if (!binding.StartsWith("Dim ", StringComparison.Ordinal))
                continue;
            var rest = binding[4..];
            var eq = rest.IndexOf(" = ", StringComparison.Ordinal);
            if (eq <= 0)
                continue;
            var declaration = rest[..eq];
            var rhs = rest[(eq + 3)..];
            var name = declaration.Split(" As ", 2, StringSplitOptions.None)[0].Trim();
            declarations.Add(declaration);
            assignments.Add($"{name} = {rhs}");
        }
        if (declarations.Count == 0)
            return false;
        conditionText = "Not (" + positive + ")";
        return true;
    }

    private void PrintIfBlock(IfElseStatement ifElse, string keyword, string elseIfKeyword)
    {
        var bindings = new List<string>();
        var condition = FormatCondition(ifElse.Condition, bindings);
        WriteLine($"{keyword} {condition} Then");
        _indent++;
        foreach (var binding in bindings)
            WriteLine(binding);
        PrintEmbeddedStatement(ifElse.TrueStatement);
        _indent--;
    }

    private void PrintForStatement(ForStatement forStatement)
    {
        if (TryPrintSimpleFor(forStatement))
            return;
        // General for loop: emit initializers, then While condition with iterators appended.
        foreach (var init in forStatement.Initializers)
        {
            if (init is VariableDeclarationStatement v)
                PrintVariableDeclaration(v);
            else if (init is ExpressionStatement es)
                PrintExpressionStatement(es);
            else if (init is Statement st)
                PrintStatement(st);
        }
        var cond = forStatement.Condition is null ? "True" : FormatCondition(forStatement.Condition, null);
        WriteLine("While " + cond);
        _breakStack.Push(new LoopContext(LoopKind.While, true));
        _continueStack.Push(new LoopContext(LoopKind.While, false));
        _indent++;
        if (forStatement.EmbeddedStatement is not null)
            PrintEmbeddedStatement(forStatement.EmbeddedStatement);
        foreach (var iter in forStatement.Iterators)
        {
            if (iter is ExpressionStatement es)
                PrintExpressionStatement(es);
            else if (iter is Statement st)
                PrintStatement(st);
        }
        _indent--;
        _breakStack.Pop();
        _continueStack.Pop();
        WriteLine("End While");
    }

    private bool TryPrintSimpleFor(ForStatement forStatement)
    {
        if (forStatement.Initializers.Count != 1 || forStatement.Iterators.Count != 1 || forStatement.Condition is null)
            return false;
        string? varName = null;
        string? startExpr = null;
        var init = forStatement.Initializers[0];
        if (init is VariableDeclarationStatement vd && vd.Variables.Count == 1 && vd.Variables[0].Initializer is { } initExpr)
        {
            varName = vd.Variables[0].Name;
            startExpr = FormatExpression(initExpr);
        }
        else if (init is ExpressionStatement { Expression: AssignmentExpression { Operator: AssignmentOperatorType.Assign } initAssign })
        {
            varName = FormatExpression(initAssign.Left);
            startExpr = FormatExpression(initAssign.Right);
        }
        if (varName is null || startExpr is null)
            return false;
        if (forStatement.Condition is not BinaryOperatorExpression cond || cond.Left is not IdentifierExpression condId || condId.Identifier != StripMe(varName))
            return false;
        string toExpr;
        var right = FormatExpression(cond.Right);
        switch (cond.Operator)
        {
            case BinaryOperatorType.LessThanOrEqual:
            case BinaryOperatorType.GreaterThanOrEqual:
                toExpr = right;
                break;
            case BinaryOperatorType.LessThan:
                toExpr = IsZeroOrOne(cond.Right) ? right : $"({right}) - 1";
                break;
            case BinaryOperatorType.GreaterThan:
                toExpr = IsZeroOrOne(cond.Right) ? right : $"({right}) + 1";
                break;
            default:
                return false;
        }
        string? step = null;
        if (forStatement.Iterators[0] is ExpressionStatement { Expression: AssignmentExpression itAssign } &&
            itAssign.Left is IdentifierExpression itId && itId.Identifier == condId.Identifier)
        {
            if (itAssign.Operator == AssignmentOperatorType.Add && !IsLiteralOne(itAssign.Right))
                step = FormatExpression(itAssign.Right);
            else if (itAssign.Operator == AssignmentOperatorType.Subtract)
                step = "-(" + FormatExpression(itAssign.Right) + ")";
        }
        else if (forStatement.Iterators[0] is ExpressionStatement { Expression: UnaryOperatorExpression itUnary })
        {
            if (itUnary.Operator == UnaryOperatorType.Increment || itUnary.Operator == UnaryOperatorType.PostIncrement)
                step = null;
            else if (itUnary.Operator == UnaryOperatorType.Decrement || itUnary.Operator == UnaryOperatorType.PostDecrement)
                step = "-1";
            else return false;
        }
        else
            return false;
        var header = $"For {varName} = {startExpr} To {toExpr}";
        if (step is not null)
            header += " Step " + step;
        WriteLine(header);
        _breakStack.Push(new LoopContext(LoopKind.For, true));
        _continueStack.Push(new LoopContext(LoopKind.For, false));
        _indent++;
        PrintEmbeddedStatement(forStatement.EmbeddedStatement);
        _indent--;
        _breakStack.Pop();
        _continueStack.Pop();
        WriteLine("Next");
        return true;
    }

    private static string StripMe(string name) => name.StartsWith("Me.", StringComparison.Ordinal) ? name[3..] : name;

    private static bool IsZeroOrOne(Expression? expr) => expr is PrimitiveExpression p && p.Value is int i && (i == 0 || i == 1);
    private static bool IsLiteralOne(Expression expr) => expr is PrimitiveExpression p && p.Value is int i && i == 1;

    private void PrintForeachStatement(ForeachStatement foreachStatement)
    {
        if (foreachStatement.IsAsync)
        {
            PrintAsyncForeachStatement(foreachStatement);
            return;
        }
        if (foreachStatement.VariableDesignation is ParenthesizedVariableDesignation pvd)
        {
            var temp = "__item" + (++_tempCounter);
            var inExpr = FormatExpressionPrepared(foreachStatement.InExpression);
            WriteLine($"For Each {temp} In {inExpr}");
            _breakStack.Push(new LoopContext(LoopKind.For, true));
            _continueStack.Push(new LoopContext(LoopKind.For, false));
            _indent++;
            int index = 1;
            foreach (var designation in pvd.VariableDesignations)
            {
                if (designation is SingleVariableDesignation single)
                    WriteLine($"Dim {EscapeIdentifier(single.Identifier)} = {temp}.Item{index}");
                index++;
            }
            PrintEmbeddedStatement(foreachStatement.EmbeddedStatement);
            _indent--;
            _breakStack.Pop();
            _continueStack.Pop();
            WriteLine("Next");
            return;
        }
        var name = foreachStatement.VariableDesignation switch
        {
            SingleVariableDesignation s => EscapeIdentifier(s.Identifier),
            _ => "__item" + (++_tempCounter),
        };
        var type = FormatType(foreachStatement.VariableType);
        var typeSuffix = type is "Object" or "var" or "" ? "" : " As " + type;
        var foreachSource = foreachStatement.InExpression;
        if (foreachStatement.IsAsync && TryStripConfigureAwait(foreachSource, out var unwrappedAwait))
            foreachSource = unwrappedAwait;
        var inExpression = FormatExpressionPrepared(foreachSource);
        if (foreachStatement.IsAsync && !(foreachSource is UnaryOperatorExpression { Operator: UnaryOperatorType.Await }))
            inExpression = "Await " + inExpression;
        WriteLine($"For Each {name}{typeSuffix} In {inExpression}");
        _breakStack.Push(new LoopContext(LoopKind.For, true));
        _continueStack.Push(new LoopContext(LoopKind.For, false));
        _indent++;
        PrintEmbeddedStatement(foreachStatement.EmbeddedStatement);
        _indent--;
        _breakStack.Pop();
        _continueStack.Pop();
        WriteLine("Next");
    }

    private void PrintAsyncForeachStatement(ForeachStatement foreachStatement)
    {
        var source = foreachStatement.InExpression;
        if (source is UnaryOperatorExpression { Operator: UnaryOperatorType.Await } awaited)
            source = awaited.Expression;
        if (TryStripConfigureAwait(source, out var stripped))
            source = stripped;
        var sourceText = FormatExpressionPrepared(source);
        var enumerator = "__enumerator" + (++_tempCounter);
        WriteLine($"Dim {enumerator} = {sourceText}.GetAsyncEnumerator()");
        WriteLine("Try");
        _indent++;
        WriteLine($"While Await {enumerator}.MoveNextAsync()");
        _breakStack.Push(new LoopContext(LoopKind.While, true));
        _continueStack.Push(new LoopContext(LoopKind.While, false));
        _indent++;
        if (foreachStatement.VariableDesignation is ParenthesizedVariableDesignation pvd)
        {
            var temp = "__item" + (++_tempCounter);
            WriteLine($"Dim {temp} = {enumerator}.Current");
            int index = 1;
            foreach (var designation in pvd.VariableDesignations)
            {
                if (designation is SingleVariableDesignation single)
                    WriteLine($"Dim {EscapeIdentifier(single.Identifier)} = {temp}.Item{index}");
                index++;
            }
        }
        else if (foreachStatement.VariableDesignation is SingleVariableDesignation singleVar)
        {
            var type = FormatType(foreachStatement.VariableType);
            var suffix = type is "Object" or "var" or "" ? "" : " As " + type;
            WriteLine($"Dim {EscapeIdentifier(singleVar.Identifier)}{suffix} = {enumerator}.Current");
        }
        PrintEmbeddedStatement(foreachStatement.EmbeddedStatement);
        _indent--;
        _breakStack.Pop();
        _continueStack.Pop();
        WriteLine("End While");
        _indent--;
        WriteLine("Finally");
        _indent++;
        // Visual Basic forbids Await in Finally blocks; dispose synchronously while still
        // preserving disposal on return/break/exception paths.
        WriteLine($"{enumerator}.DisposeAsync().AsTask().GetAwaiter().GetResult()");
        _indent--;
        WriteLine("End Try");
    }

    private string FormatExpressionPrepared(Expression expression)
    {
        var outVars = new List<OutVarDescription>();
        CollectOutVars(expression, outVars);
        return FormatExpression(expression);
    }

    private static bool TryStripConfigureAwait(Expression expression, out Expression replacement)
    {
        replacement = expression;
        if (expression is ParenthesizedExpression paren)
            return TryStripConfigureAwait(paren.Expression, out replacement);
        if (expression is InvocationExpression
            {
                Target: MemberReferenceExpression { MemberName: "ConfigureAwait", Target: { } target }
            })
        {
            replacement = target;
            return true;
        }
        return false;
    }

    private void PrintSwitchStatement(SwitchStatement switchStatement)
    {
        var sections = switchStatement.SwitchSections.ToList();
        var needsLowering = sections.Any(s =>
            s.Statements.SelectMany(st => st.DescendantsAndSelf).Any(n => n is GotoCaseStatement or GotoDefaultStatement) ||
            s.CaseLabels.Any(l => l.Expression is not null && l.Expression is not PrimitiveExpression and not IdentifierExpression and not MemberReferenceExpression and not UnaryOperatorExpression and not BinaryOperatorExpression and not NullReferenceExpression));
        if (needsLowering)
        {
            PrintLoweredSwitch(switchStatement, sections);
            return;
        }
        WriteLine("Select Case " + FormatExpression(switchStatement.Expression));
        _indent++;
        _breakStack.Push(new LoopContext(LoopKind.Select, true));
        var orderedSections = sections
            .OrderBy(s => IsDefaultSwitchSection(s) ? 1 : 0)
            .ToList();
        foreach (var section in orderedSections)
        {
            var labels = section.CaseLabels.ToList();
            if (labels.Count == 0 || IsDefaultSwitchSection(section))
                WriteLine("Case Else");
            else
                WriteLine("Case " + string.Join(", ", labels.Select(l => FormatExpression(l.Expression))));
            _indent++;
            foreach (var stmt in section.Statements)
                PrintStatement(stmt);
            _indent--;
        }
        _breakStack.Pop();
        _indent--;
        WriteLine("End Select");
    }

    private static bool IsDefaultSwitchSection(SwitchSection section)
    {
        var labels = section.CaseLabels.ToList();
        return labels.Count == 0 || labels.Any(l => l.Expression is null or NullReferenceExpression);
    }

    private void PrintLoweredSwitch(SwitchStatement switchStatement, List<SwitchSection> sections)
    {
        var selectorTemp = "__switch" + (++_tempCounter);
        var lowering = new SwitchLowering
        {
            EndLabel = "__switch_end_" + selectorTemp,
        };
        WriteLine($"Dim {selectorTemp} = {FormatExpression(switchStatement.Expression)}");
        var orderedSections = sections
            .OrderBy(s => IsDefaultSwitchSection(s) ? 1 : 0)
            .ToList();
        foreach (var section in orderedSections)
        {
            foreach (var label in section.CaseLabels)
            {
                if (label.Expression is null)
                    continue;
                var key = CaseKey(label.Expression);
                if (!lowering.LabelsByCaseKey.ContainsKey(key))
                    lowering.LabelsByCaseKey[key] = "__" + key.GetHashCode().ToString("X8", CultureInfo.InvariantCulture) + "_" + (++lowering.LabelCounter);
            }
        }
        lowering.DefaultLabel = "__case_else_" + selectorTemp;
        foreach (var section in orderedSections)
        {
            if (IsDefaultSwitchSection(section))
                continue;
            var labels = section.CaseLabels.ToList();
            var conditions = new List<string>();
            foreach (var label in labels)
            {
                if (label.Expression is null or NullReferenceExpression)
                    continue;
                var condition = FormatCaseCondition(selectorTemp, label.Expression!);
                if (!string.IsNullOrEmpty(condition) && !conditions.Contains(condition))
                    conditions.Add(condition);
            }
            if (conditions.Count == 0)
                continue;
            WriteLine($"If {string.Join(" OrElse ", conditions)} Then GoTo {lowering.LabelsByCaseKey[CaseKey(labels.First(l => l.Expression is not null).Expression!)]}");
        }
        if (orderedSections.Any(IsDefaultSwitchSection))
            WriteLine("GoTo " + lowering.DefaultLabel);
        else
            WriteLine("GoTo " + lowering.EndLabel);
        _switchLowerings.Push(lowering);
        _breakStack.Push(new LoopContext(LoopKind.LoweredSwitch, true));
        foreach (var section in orderedSections)
        {
            var labels = section.CaseLabels.ToList();
            var isDefault = IsDefaultSwitchSection(section);
            if (isDefault)
                WriteLine(lowering.DefaultLabel + ":");
            foreach (var label in labels)
            {
                if (label.Expression is null)
                    continue;
                if (isDefault && label.Expression is NullReferenceExpression)
                    continue;
                WriteLine(lowering.LabelsByCaseKey[CaseKey(label.Expression)] + ":");
            }
            foreach (var stmt in section.Statements)
                PrintStatement(stmt);
            if (section.Statements.Count == 0 || !EndsWithUnconditionalTransfer(section.Statements[^1]))
                WriteLine("GoTo " + lowering.EndLabel);
        }
        _breakStack.Pop();
        _switchLowerings.Pop();
        WriteLine(lowering.EndLabel + ":");
    }

    private static bool EndsWithUnconditionalTransfer(Statement statement)
    {
        if (statement is ReturnStatement or ThrowStatement or BreakStatement or ContinueStatement or GotoStatement or GotoCaseStatement or GotoDefaultStatement or YieldBreakStatement)
            return true;
        return statement is BlockStatement { Statements.Count: > 0 } block && EndsWithUnconditionalTransfer(block.Statements[^1]);
    }

    private string FormatCaseCondition(string selectorText, Expression condition)
    {
        if (condition is NullReferenceExpression)
            return $"{selectorText} Is Nothing";
        if (condition is BinaryOperatorExpression { Operator: BinaryOperatorType.IsPattern } isPattern)
            return FormatIsPatternCondition(selectorText, isPattern.Left, isPattern.Right, null);
        if (condition is IdentifierExpression { Identifier: "_" })
            return "True";
        if (condition is RecursivePatternExpression or DeclarationExpression or UnaryOperatorExpression { Operator: UnaryOperatorType.PatternRelationalGreaterThan or UnaryOperatorType.PatternRelationalGreaterThanOrEqual or UnaryOperatorType.PatternRelationalLessThan or UnaryOperatorType.PatternRelationalLessThanOrEqual or UnaryOperatorType.PatternNot })
            return FormatPatternAsCondition(selectorText, condition, null);
        var valueText = FormatExpression(condition);
        return $"{selectorText} = {valueText}";
    }

    private void PrintTryCatch(TryCatchStatement tryCatch)
    {
        WriteLine("Try");
        _indent++;
        PrintBlockStatements(tryCatch.TryBlock);
        _indent--;
        foreach (var catchClause in tryCatch.CatchClauses)
        {
            var line = new StringBuilder("Catch");
            if (catchClause.Type is not null || !string.IsNullOrEmpty(catchClause.VariableName))
            {
                var catchVar = catchClause.VariableName;
                if (string.IsNullOrEmpty(catchVar))
                    catchVar = "__ex" + (++_tempCounter);
                line.Append(' ').Append(EscapeIdentifier(catchVar));
                if (catchClause.Type is not null)
                {
                    var catchType = FormatType(catchClause.Type);
                    if (catchType is "Object" or "System.Object")
                        catchType = "Exception";
                    line.Append(" As ").Append(catchType);
                }
            }
            if (catchClause.Condition is not null)
                line.Append(" When ").Append(FormatExpression(catchClause.Condition));
            WriteLine(line.ToString());
            _indent++;
            if (catchClause.Body is not null)
                PrintBlockStatements(catchClause.Body);
            _indent--;
        }
        if (tryCatch.FinallyBlock is not null)
        {
            WriteLine("Finally");
            _indent++;
            PrintBlockStatements(tryCatch.FinallyBlock);
            _indent--;
        }
        WriteLine("End Try");
    }

    private void PrintUsingStatement(UsingStatement usingStatement)
    {
        if (usingStatement.IsAsync)
        {
            PrintAsyncUsingStatement(usingStatement);
            return;
        }
        var resource = usingStatement.ResourceAcquisition;
        string header;
        if (resource is VariableDeclarationStatement vd)
        {
            var type = FormatType(vd.Type);
            if (vd.Variables.Count == 1)
            {
                var v = vd.Variables[0];
                var typeSuffix = type is "Object" or "var" or "" ? "" : " As " + type;
                header = $"Using {EscapeIdentifier(v.Name)}{typeSuffix}";
                if (v.Initializer is not null)
                {
                    EmitOutVarDeclarations(v.Initializer);
                    header += " = " + FormatInitializerExpression(v.Initializer, vd.Type);
                }
            }
            else
            {
                var resources = new List<string>();
                foreach (var v in vd.Variables)
                {
                    var typeSuffix = type is "Object" or "var" or "" ? "" : " As " + type;
                    var one = $"{EscapeIdentifier(v.Name)}{typeSuffix}";
                    if (v.Initializer is not null)
                    {
                        EmitOutVarDeclarations(v.Initializer);
                        one += " = " + FormatInitializerExpression(v.Initializer, vd.Type);
                    }
                    resources.Add(one);
                }
                header = "Using " + string.Join(", ", resources);
            }
        }
        else if (resource is ExpressionStatement es)
        {
            header = "Using " + FormatExpression(es.Expression);
        }
        else if (resource is Expression ex)
        {
            header = "Using " + FormatExpression(ex);
        }
        else
        {
            header = "Using " + FormatExpression(null);
        }
        WriteLine(header);
        _indent++;
        PrintEmbeddedStatement(usingStatement.EmbeddedStatement);
        _indent--;
        WriteLine("End Using");
    }

    private void EmitOutVarDeclarations(Expression expression)
    {
        var outVars = new List<OutVarDescription>();
        CollectOutVars(expression, outVars);
        foreach (var ov in outVars)
            WriteLine($"Dim {EscapeIdentifier(ov.Name)} As {ov.Type} = Nothing");
    }

    private void PrintAsyncUsingStatement(UsingStatement usingStatement)
    {
        var resource = usingStatement.ResourceAcquisition;
        var resources = new List<string>();
        if (resource is VariableDeclarationStatement vd)
        {
            var type = FormatType(vd.Type);
            foreach (var v in vd.Variables)
            {
                var name = EscapeIdentifier(v.Name);
                var suffix = type is "Object" or "var" or "" ? "" : " As " + type;
                if (v.Initializer is not null)
                {
                    EmitOutVarDeclarations(v.Initializer);
                    WriteLine($"Dim {name}{suffix} = {FormatInitializerExpression(v.Initializer, vd.Type)}");
                }
                else
                {
                    WriteLine($"Dim {name}{suffix}");
                }
                resources.Add(name);
            }
        }
        else
        {
            var expression = resource switch
            {
                ExpressionStatement es => es.Expression,
                Expression ex => ex,
                _ => null,
            };
            var temp = "__using" + (++_tempCounter);
            WriteLine($"Dim {temp} = {FormatExpression(expression)}");
            resources.Add(temp);
        }
        WriteLine("Try");
        _indent++;
        PrintEmbeddedStatement(usingStatement.EmbeddedStatement);
        _indent--;
        WriteLine("Finally");
        _indent++;
        foreach (var resourceName in Enumerable.Reverse(resources))
        {
            WriteLine($"If CType({resourceName}, Object) IsNot Nothing Then");
            _indent++;
            WriteLine($"Await {resourceName}.DisposeAsync()");
            _indent--;
            WriteLine("End If");
        }
        _indent--;
        WriteLine("End Try");
    }

    private bool TryPrintThrowExpressionAssignment(AssignmentExpression assign)
    {
        if (assign.Operator != AssignmentOperatorType.Assign)
            return false;
        if (assign.Right is BinaryOperatorExpression { Operator: BinaryOperatorType.NullCoalescing, Right: ThrowExpression throwExpr } coalesce)
        {
            WriteLine($"If {FormatExpression(coalesce.Left)} IsNot Nothing Then");
            _indent++;
            WriteLine($"{FormatExpression(assign.Left)} = {FormatExpression(coalesce.Left)}");
            _indent--;
            WriteLine("Else");
            _indent++;
            WriteLine("Throw " + FormatExpression(throwExpr.Expression));
            _indent--;
            WriteLine("End If");
            return true;
        }
        if (assign.Right is ThrowExpression directThrow)
        {
            WriteLine("Throw " + FormatThrowOperand(directThrow.Expression));
            return true;
        }
        return false;
    }

    private bool IsEventHandlerAssignment(AssignmentExpression? assign, out string action, out Expression eventTarget, out Expression delegateExpr)
    {
        action = "";
        eventTarget = null!;
        delegateExpr = null!;
        if (assign is null || assign.Operator is not (AssignmentOperatorType.Add or AssignmentOperatorType.Subtract))
            return false;
        if (assign.Left is not (IdentifierExpression or MemberReferenceExpression))
            return false;
        var name = assign.Left switch
        {
            IdentifierExpression id => id.Identifier,
            MemberReferenceExpression mr => mr.MemberName,
            _ => "",
        };
        if (string.IsNullOrEmpty(name))
            return false;
        var belongsToEvent = _typeContext?.EventNames.Contains(name) == true;
        if (!belongsToEvent)
        {
            try
            {
                var sym = AnnotationExtensions.GetSymbol(assign.Left);
                belongsToEvent = sym is IEvent || sym?.GetType().Name.Contains("Event", StringComparison.Ordinal) == true;
                if (!belongsToEvent && assign.Left is MemberReferenceExpression mre)
                {
                    var tSym = AnnotationExtensions.GetSymbol(mre.Target);
                    belongsToEvent = tSym is ITypeDefinition td && td.Events.Any(e => e.Name == mre.MemberName);
                }
            }
            catch
            {
                belongsToEvent = false;
            }
        }
        if (!belongsToEvent)
            return false;
        action = assign.Operator == AssignmentOperatorType.Add ? "AddHandler" : "RemoveHandler";
        eventTarget = assign.Left;
        delegateExpr = assign.Right;
        return true;
    }

    private static bool TryFormatIncrementAssignment(UnaryOperatorExpression unary, out string line)
    {
        line = "";
        if (unary.Operator is not (UnaryOperatorType.Increment or UnaryOperatorType.Decrement or UnaryOperatorType.PostIncrement or UnaryOperatorType.PostDecrement))
            return false;
        var op = unary.Operator is UnaryOperatorType.Increment or UnaryOperatorType.PostIncrement ? "+=" : "-=";
        line = FormatExpressionStatic(unary.Expression) + " " + op + " 1";
        return true;
    }

    // ---------------------------------------------------------------------
    // Conditions and patterns
    // ---------------------------------------------------------------------

    private string FormatCondition(Expression? condition, List<string>? bindings)
    {
        if (condition is null)
            return "Nothing";
        if (condition is ParenthesizedExpression p)
            return "(" + FormatCondition(p.Expression, bindings) + ")";
        if (condition is BinaryOperatorExpression bin && bin.Operator == BinaryOperatorType.IsPattern)
            return FormatIsPatternCondition(bin.Left, bin.Right, bindings);
        if (condition is BinaryOperatorExpression bin2 && bin2.Operator == BinaryOperatorType.ConditionalAnd)
        {
            var left = FormatCondition(bin2.Left, bindings);
            var right = FormatCondition(bin2.Right, bindings);
            return $"({left} AndAlso {right})";
        }
        if (condition is BinaryOperatorExpression bin3 && bin3.Operator == BinaryOperatorType.ConditionalOr)
        {
            var left = FormatCondition(bin3.Left, bindings);
            var right = FormatCondition(bin3.Right, bindings);
            return $"({left} OrElse {right})";
        }
        if (condition is UnaryOperatorExpression unary && unary.Operator == UnaryOperatorType.Not)
            return "Not (" + FormatCondition(unary.Expression, bindings) + ")";
        if (condition is UnaryOperatorExpression unaryPattern && unaryPattern.Operator == UnaryOperatorType.PatternNot)
            return "Not (" + FormatCondition(unaryPattern.Expression, bindings) + ")";
        return FormatExpression(condition);
    }

    private string FormatIsPatternCondition(Expression? left, Expression? pattern, List<string>? bindings) =>
        FormatIsPatternCondition(FormatExpression(left), left, pattern, bindings);

    private string FormatIsPatternCondition(string leftText, Expression? left, Expression? pattern, List<string>? bindings)
    {
        if (pattern is null)
            return $"{leftText} Is Nothing";
        if (pattern is DeclarationExpression decl)
        {
            var type = FormatType(decl.Type);
            var condition = $"TypeOf {leftText} Is {type}";
            if (decl.Designation is SingleVariableDesignation single)
            {
                if (bindings is not null)
                    bindings.Add($"Dim {EscapeIdentifier(single.Identifier)} As {type} = DirectCast({leftText}, {type})");
                else
                    AddPatternBinding(single.Identifier, $"DirectCast({leftText}, {type})");
            }
            return condition;
        }
        if (pattern is RecursivePatternExpression recursive)
        {
            var type = recursive.Type is not null ? FormatType(recursive.Type) : "Object";
            var cast = $"DirectCast({leftText}, {type})";
            var parts = new List<string>();
            if (recursive.Type is not null)
                parts.Add($"TypeOf {leftText} Is {type}");
            if (recursive.SubPatterns is not null)
            {
                foreach (var sub in recursive.SubPatterns)
                {
                    if (sub is NamedArgumentExpression named)
                    {
                        var property = EscapeIdentifier(named.Name);
                        if (named.Expression is DeclarationExpression declExpr)
                        {
                            if (declExpr.Designation is SingleVariableDesignation sv)
                            {
                                var expr = $"{cast}.{property}";
                                if (bindings is not null)
                                    bindings.Add($"Dim {EscapeIdentifier(sv.Identifier)} = {expr}");
                                else
                                    AddPatternBinding(sv.Identifier, expr);
                            }
                            else if (named.Expression is not null)
                                parts.Add($"{cast}.{property} = {FormatExpression(named.Expression)}");
                        }
                        else if (named.Expression is not null)
                            parts.Add($"{cast}.{property} = {FormatExpression(named.Expression)}");
                    }
                    else if (sub is DeclarationExpression positional)
                    {
                        var expr = $"{cast}.Item{recursive.SubPatterns.IndexOf(sub) + 1}";
                        if (positional.Designation is SingleVariableDesignation psv)
                        {
                            if (bindings is not null)
                                bindings.Add($"Dim {EscapeIdentifier(psv.Identifier)} = {expr}");
                            else
                                AddPatternBinding(psv.Identifier, expr);
                        }
                    }
                    else
                    {
                        parts.Add(FormatPatternConstraint(cast, sub));
                    }
                }
            }
            if (recursive.Designation is SingleVariableDesignation desig)
            {
                if (bindings is not null)
                    bindings.Add($"Dim {EscapeIdentifier(desig.Identifier)} As {type} = {cast}");
                else
                    AddPatternBinding(desig.Identifier, cast);
            }
            if (parts.Count == 0)
                parts.Add($"{leftText} IsNot Nothing");
            return "(" + string.Join(" AndAlso ", parts) + ")";
        }
        if (pattern is UnaryOperatorExpression unaryPattern && unaryPattern.Operator == UnaryOperatorType.PatternNot)
            return "Not (" + FormatIsPatternCondition(leftText, left, unaryPattern.Expression, bindings) + ")";
        if (pattern is UnaryOperatorExpression relational)
            return FormatPatternConstraint(leftText, relational);
        if (pattern is BinaryOperatorExpression { Operator: BinaryOperatorType.ConditionalAnd } andBin)
            return "(" + FormatIsPatternCondition(leftText, left, andBin.Left, bindings) + " AndAlso " + FormatIsPatternCondition(leftText, left, andBin.Right, bindings) + ")";
        if (pattern is BinaryOperatorExpression { Operator: BinaryOperatorType.ConditionalOr } orBin)
            return "(" + FormatIsPatternCondition(leftText, left, orBin.Left, bindings) + " OrElse " + FormatIsPatternCondition(leftText, left, orBin.Right, bindings) + ")";
        if (pattern is NullReferenceExpression)
            return $"{leftText} Is Nothing";
        if (pattern is IdentifierExpression { Identifier: "_" })
            return "True";
        return $"({leftText} = {FormatExpression(pattern)})";
    }

    private string FormatPatternAsCondition(string leftText, Expression pattern, List<string>? bindings) =>
        FormatIsPatternCondition(leftText, null, pattern, bindings);

    private void AddPatternBinding(string name, string expression)
    {
        _patternBindings ??= new Dictionary<string, string>(StringComparer.Ordinal);
        _patternBindings[name] = expression;
        if (_methodContext is not null)
            _methodContext.PatternBindings = _patternBindings;
    }

    private string FormatPatternConstraint(string cast, AstNode? pattern)
    {
        if (pattern is UnaryOperatorExpression u)
        {
            if (u.Operator == UnaryOperatorType.PatternRelationalGreaterThan)
                return $"{cast} > {FormatExpression(u.Expression)}";
            if (u.Operator == UnaryOperatorType.PatternRelationalGreaterThanOrEqual)
                return $"{cast} >= {FormatExpression(u.Expression)}";
            if (u.Operator == UnaryOperatorType.PatternRelationalLessThan)
                return $"{cast} < {FormatExpression(u.Expression)}";
            if (u.Operator == UnaryOperatorType.PatternRelationalLessThanOrEqual)
                return $"{cast} <= {FormatExpression(u.Expression)}";
        }
        if (pattern is BinaryOperatorExpression bin && bin.Operator == BinaryOperatorType.ConditionalAnd)
            return $"({FormatPatternConstraint(cast, bin.Left)} AndAlso {FormatPatternConstraint(cast, bin.Right)})";
        return FormatExpression(pattern as Expression ?? new PrimitiveExpression(false));
    }

    // ---------------------------------------------------------------------
    // Expressions
    // ---------------------------------------------------------------------

    private string FormatExpression(Expression? expression)
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (expression is null)
            return "Nothing";
        switch (expression)
        {
            case ParenthesizedExpression p:
                return "(" + FormatExpression(p.Expression) + ")";
            case PrimitiveExpression pe:
                return FormatPrimitive(pe);
            case NullReferenceExpression:
                return "Nothing";
            case ThisReferenceExpression:
                return "Me";
            case BaseReferenceExpression:
                return "MyBase";
            case IdentifierExpression id:
                if (_patternBindings is not null && _patternBindings.TryGetValue(id.Identifier, out var bound))
                    return bound;
                if (_methodContext?.PatternBindings is not null && _methodContext.PatternBindings.TryGetValue(id.Identifier, out bound))
                    return bound;
                return EscapeIdentifier(id.Identifier) + FormatTypeArgumentList(id.TypeArguments);
            case TypeReferenceExpression tr:
                return FormatType(tr.Type);
            case MemberReferenceExpression mr:
                return FormatMemberReference(mr);
            case PointerReferenceExpression ptr:
                return "CType(" + FormatTargetExpression(ptr.Target) + ", Object)." + EscapeIdentifier(ptr.MemberName) + FormatTypeArgumentList(ptr.TypeArguments);
            case InvocationExpression inv:
                return FormatInvocation(inv);
            case IndexerExpression idx:
                return FormatExpression(idx.Target) + "(" + string.Join(", ", idx.Arguments.Select(FormatArgument)) + ")";
            case ObjectCreateExpression oc:
                return FormatObjectCreate(oc, includeInitializer: true);
            case ArrayCreateExpression ac:
                return FormatArrayCreate(ac);
            case ArrayInitializerExpression ai:
                return "{ " + string.Join(", ", ai.Elements.Select(FormatExpression)) + " }";
            case AnonymousTypeCreateExpression anon:
                return "New With { " + string.Join(", ", anon.Initializers.Select(e => e is NamedExpression n ? $".{EscapeIdentifier(n.Name)} = {FormatExpression(n.Expression)}" : $".Item = {FormatExpression(e)}")) + " }";
            case BinaryOperatorExpression bin:
                return FormatBinary(bin);
            case UnaryOperatorExpression unary:
                return FormatUnary(unary);
            case AssignmentExpression assign:
                return FormatAssignment(assign);
            case ConditionalExpression cond:
                return FormatConditional(cond);
            case CastExpression cast:
                return FormatCast(cast);
            case AsExpression asExpr:
                return $"TryCast({FormatExpression(asExpr.Expression)}, {FormatType(asExpr.Type)})";
            case IsExpression isExpr:
                return $"TypeOf {FormatExpression(isExpr.Expression)} Is {FormatType(isExpr.Type)}";
            case TypeOfExpression typeOfExpr:
                return $"GetType({FormatType(typeOfExpr.Type)})";
            case SizeOfExpression sizeOfExpr:
                return FormatSizeOf(sizeOfExpr);
            case DefaultValueExpression defaultValue:
                return FormatDefaultValue(defaultValue);
            case ThrowExpression throwExpr:
                return FormatThrowExpressionLambda(throwExpr);
            case LambdaExpression lambda:
                return FormatLambda(lambda);
            case AnonymousMethodExpression anonMethod:
                return FormatAnonymousMethod(anonMethod);
            case InterpolatedStringExpression interpolated:
                return FormatInterpolatedString(interpolated);
            case QueryExpression query:
                return FormatQuery(query, null);
            case NamedArgumentExpression namedArg:
                return $"{EscapeIdentifier(namedArg.Name)}:={FormatExpression(namedArg.Expression)}";
            case NamedExpression namedExpr:
                return $".{EscapeIdentifier(namedExpr.Name)} = {FormatExpression(namedExpr.Expression)}";
            case DirectionExpression direction:
                return FormatExpression(direction.Expression);
            case TupleExpression tuple:
                return "(" + string.Join(", ", tuple.Elements.Select(FormatExpression)) + ")";
            case DeclarationExpression decl:
                return decl.Designation is SingleVariableDesignation s ? EscapeIdentifier(s.Identifier) : "__pattern";
            case OutVarDeclarationExpression outVar:
                if (_methodContext?.OutVarNames.TryGetValue(outVar, out var mappedName) == true)
                    return EscapeIdentifier(mappedName);
                return EscapeIdentifier(outVar.Variable?.Name ?? "_");
            case CheckedExpression checkedExpr:
                return FormatExpression(checkedExpr.Expression);
            case UncheckedExpression uncheckedExpr:
                return FormatExpression(uncheckedExpr.Expression);
            case StackAllocExpression stackAlloc:
                return FormatStackAlloc(stackAlloc);
            case SwitchExpression switchExpr:
                return FormatSwitchExpression(switchExpr);
            case WithInitializerExpression withInit:
                return FormatWithInitializer(withInit);
            case UndocumentedExpression undoc:
                return FormatUndocumented(undoc);
            case ErrorExpression:
                return "Nothing";
            case RecursivePatternExpression recursive:
                return FormatPatternAsCondition("Nothing", recursive, null);
            default:
                throw Unsupported(expression, $"Unsupported expression {expression.GetType().Name}");
        }
    }

    private string FormatMemberReference(MemberReferenceExpression mr)
    {
        var target = mr.Target;
        var nullable = false;
        if (target is UnaryOperatorExpression { Operator: UnaryOperatorType.NullConditional or UnaryOperatorType.NullConditionalRewrap } nc)
        {
            nullable = nc.Operator == UnaryOperatorType.NullConditional;
            target = nc.Expression;
        }
        var targetText = FormatTargetExpression(target);
        var member = EscapeIdentifier(mr.MemberName) + FormatTypeArgumentList(mr.TypeArguments);
        return targetText + (nullable ? "?." : ".") + member;
    }

    private string FormatTargetExpression(Expression target)
    {
        var text = FormatExpression(target);
        if (target is BinaryOperatorExpression or ConditionalExpression or AssignmentExpression or LambdaExpression or CastExpression or AsExpression)
            return "(" + text + ")";
        return text;
    }

    private string FormatInvocation(InvocationExpression inv)
    {
        var target = inv.Target;
        if (target is UnaryOperatorExpression { Operator: UnaryOperatorType.NullConditionalRewrap })
            target = ((UnaryOperatorExpression)target).Expression;
        var callee = FormatExpression(target);
        return callee + "(" + string.Join(", ", inv.Arguments.Select(FormatArgument)) + ")";
    }

    private string FormatArgument(Expression argument)
    {
        if (argument is NamedArgumentExpression named)
            return $"{EscapeIdentifier(named.Name)}:={FormatMethodGroup(named.Expression)}";
        if (argument is DirectionExpression direction)
            return FormatExpression(direction.Expression);
        if (argument is OutVarDeclarationExpression outVar)
            return FormatExpression(outVar);
        return FormatMethodGroup(argument);
    }

    private string FormatObjectCreate(ObjectCreateExpression oc, bool includeInitializer)
    {
        var sb = new StringBuilder();
        sb.Append("New ").Append(FormatType(oc.Type)).Append('(');
        sb.Append(string.Join(", ", oc.Arguments.Select(FormatArgument)));
        sb.Append(')');
        if (includeInitializer && oc.Initializer is { Elements.Count: > 0 } init)
        {
            var hasCollectionMember = init.Elements.Any(e => e is NamedExpression { Expression: ArrayInitializerExpression });
            if (hasCollectionMember)
            {
                var temp = "__obj" + (++_tempCounter);
                var baseCreate = FormatObjectCreateWithSimpleInitializers(oc);
                var lines = new List<string> { $"Dim {temp} = {baseCreate}" };
                AppendObjectInitializerCollectionLines(lines, temp, init);
                lines.Add($"Return {temp}");
                return BuildFunctionLambda(lines);
            }
            if (init.Elements.All(e => e is NamedExpression or ArrayInitializerExpression))
            {
                if (init.Elements.All(e => e is NamedExpression))
                {
                    sb.Append(" With { ");
                    var members = new List<string>();
                    foreach (var element in init.Elements)
                    {
                        if (element is NamedExpression named)
                            members.Add($".{EscapeIdentifier(named.Name)} = {FormatExpression(named.Expression)}");
                    }
                    sb.Append(string.Join(", ", members)).Append(" }");
                }
                else
                {
                    sb.Append(" From { ").Append(string.Join(", ", init.Elements.Select(FormatExpression))).Append(" }");
                }
            }
            else
            {
                sb.Append(" From { ").Append(string.Join(", ", init.Elements.Select(FormatExpression))).Append(" }");
            }
        }
        return sb.ToString();
    }

    private void AppendObjectInitializerCollectionLines(List<string> lines, string target, ArrayInitializerExpression init)
    {
        foreach (var element in init.Elements)
        {
            if (element is NamedExpression named)
            {
                if (named.Expression is ArrayInitializerExpression collection)
                {
                    foreach (var item in collection.Elements)
                    {
                        if (item is ArrayInitializerExpression pair)
                        {
                            var args = string.Join(", ", pair.Elements.Select(FormatExpression));
                            lines.Add($"{target}.{EscapeIdentifier(named.Name)}.Add({args})");
                        }
                        else
                        {
                            lines.Add($"{target}.{EscapeIdentifier(named.Name)}.Add({FormatExpression(item)})");
                        }
                    }
                }
            }
            else
            {
                lines.Add($"{target}.Add({FormatExpression(element)})");
            }
        }
    }

    private string FormatArrayCreate(ArrayCreateExpression ac)
    {
        var type = FormatType(ac.Type);
        var sb = new StringBuilder("New ").Append(type).Append('(');
        if (ac.Arguments.Count > 0)
        {
            var args = new List<string>();
            foreach (var arg in ac.Arguments)
            {
                if (arg is PrimitiveExpression { Value: int n })
                    args.Add((n - 1).ToString(CultureInfo.InvariantCulture));
                else
                    args.Add("(" + FormatExpression(arg) + ") - 1");
            }
            sb.Append(string.Join(", ", args));
        }
        sb.Append(')');
        if (ac.Initializer is not null)
            sb.Append(" ").Append(FormatExpression(ac.Initializer));
        return sb.ToString();
    }

    private string FormatBinary(BinaryOperatorExpression bin)
    {
        if (bin.Operator == BinaryOperatorType.IsPattern)
            return FormatIsPatternCondition(bin.Left, bin.Right, null);
        if (bin.Operator == BinaryOperatorType.NullCoalescing)
        {
            if (bin.Right is ThrowExpression throwExpr)
            {
                var leftText = FormatExpression(bin.Left);
                return BuildFunctionLambda(new[]
                {
                    $"If {leftText} IsNot Nothing Then",
                    $"Return {leftText}",
                    "End If",
                    $"Throw {FormatExpression(throwExpr.Expression)}",
                });
            }
            return $"If({FormatExpression(bin.Left)}, {FormatExpression(bin.Right)})";
        }
        if (bin.Operator == BinaryOperatorType.Range)
        {
            return $"New System.Range({FormatExpression(bin.Left)}, {FormatExpression(bin.Right)})";
        }
        if (bin.Operator is BinaryOperatorType.Equality or BinaryOperatorType.InEquality && IsReferenceEquality(bin))
        {
            var refOp = bin.Operator == BinaryOperatorType.Equality ? "Is" : "IsNot";
            return $"({FormatExpression(bin.Left)} {refOp} {FormatExpression(bin.Right)})";
        }
        string op = bin.Operator switch
        {
            BinaryOperatorType.ConditionalAnd => "AndAlso",
            BinaryOperatorType.ConditionalOr => "OrElse",
            BinaryOperatorType.BitwiseAnd => "And",
            BinaryOperatorType.BitwiseOr => "Or",
            BinaryOperatorType.ExclusiveOr => "Xor",
            BinaryOperatorType.GreaterThan => ">",
            BinaryOperatorType.GreaterThanOrEqual => ">=",
            BinaryOperatorType.Equality => "=",
            BinaryOperatorType.InEquality => "<>",
            BinaryOperatorType.LessThan => "<",
            BinaryOperatorType.LessThanOrEqual => "<=",
            BinaryOperatorType.Subtract => "-",
            BinaryOperatorType.Multiply => "*",
            BinaryOperatorType.Divide => "/",
            BinaryOperatorType.Modulus => "Mod",
            BinaryOperatorType.ShiftLeft => "<<",
            BinaryOperatorType.ShiftRight => ">>",
            BinaryOperatorType.UnsignedShiftRight => ">>",
            BinaryOperatorType.Add => IsStringLike(bin.Left) || IsStringLike(bin.Right) ? "&" : "+",
            _ => throw Unsupported(bin, $"Unsupported binary operator {bin.Operator}"),
        };
        if (bin.Operator == BinaryOperatorType.Divide && !IsFloatingExpression(bin.Left) && !IsFloatingExpression(bin.Right))
            op = "\\";
        return $"({FormatExpression(bin.Left)} {op} {FormatExpression(bin.Right)})";
    }

    private static Expression UnwrapParentheses(Expression expression)
    {
        while (expression is ParenthesizedExpression paren && paren.Expression is not null)
            expression = paren.Expression;
        return expression;
    }

    private static bool IsNullLiteral(Expression expression) => UnwrapParentheses(expression) is NullReferenceExpression;

    private static bool IsReferenceEquality(BinaryOperatorExpression bin)
    {
        var left = UnwrapParentheses(bin.Left!);
        var right = UnwrapParentheses(bin.Right!);
        if (IsNullLiteral(left) || IsNullLiteral(right))
        {
            var other = IsNullLiteral(left) ? right : left;
            return other is NullReferenceExpression || IsReferenceTypeExpression(other);
        }
        try
        {
            if (AnnotationExtensions.GetSymbol(bin) is ICSharpCode.Decompiler.TypeSystem.IMethod)
                return false;
        }
        catch
        {
            // Fall through to the type check.
        }
        if (IsStringExpression(left) || IsStringExpression(right))
            return false;
        return IsReferenceTypeExpression(left) && IsReferenceTypeExpression(right);
    }

    private static bool IsStringExpression(Expression expression)
    {
        try
        {
            var type = AnnotationExtensions.GetResolveResult(expression)?.Type;
            if (type is not null && type.FullName == "System.String")
                return true;
        }
        catch
        {
            // Fall through.
        }
        return expression is PrimitiveExpression { Value: string };
    }

    private static bool IsReferenceTypeExpression(Expression expression)
    {
        try
        {
            var type = AnnotationExtensions.GetResolveResult(expression)?.Type;
            if (type?.IsReferenceType is { } isRef)
                return isRef;
        }
        catch
        {
            // Fall through.
        }
        return expression switch
        {
            NullReferenceExpression => true,
            PrimitiveExpression { Value: string } => true,
            _ => false,
        };
    }

    private static bool IsStringLike(Expression? expr) => expr switch
    {
        PrimitiveExpression { Value: string or char } => true,
        InterpolatedStringExpression => true,
        BinaryOperatorExpression { Operator: BinaryOperatorType.Add } b => IsStringLike(b.Left) || IsStringLike(b.Right),
        InvocationExpression inv => inv.Target is MemberReferenceExpression { MemberName: "Join" or "Format" or "Concat" } ||
                                    inv.Target is IdentifierExpression { Identifier: "ChrW" },
        _ => false,
    };

    private static bool IsFloatingExpression(Expression? expr) => expr switch
    {
        PrimitiveExpression p => p.Value is double or float or decimal,
        CastExpression c => IsFloatingType(c.Type),
        ParenthesizedExpression p => IsFloatingExpression(p.Expression),
        UnaryOperatorExpression u => IsFloatingExpression(u.Expression),
        BinaryOperatorExpression b => IsFloatingExpression(b.Left) || IsFloatingExpression(b.Right),
        InvocationExpression inv => inv.Target is MemberReferenceExpression { MemberName: "CompletionRatio" },
        _ => false,
    };

    private static bool IsFloatingType(AstType? type) => type switch
    {
        PrimitiveType pt => pt.Keyword is "double" or "float" or "decimal",
        SimpleType st => st.Identifier is "double" or "float" or "decimal" or "Double" or "Single" or "Decimal",
        _ => false,
    };

    private string FormatUnary(UnaryOperatorExpression unary)
    {
        switch (unary.Operator)
        {
            case UnaryOperatorType.Not:
            case UnaryOperatorType.BitNot:
                return "Not (" + FormatExpression(unary.Expression) + ")";
            case UnaryOperatorType.Minus:
                return "-(" + FormatExpression(unary.Expression) + ")";
            case UnaryOperatorType.Plus:
                return "+(" + FormatExpression(unary.Expression) + ")";
            case UnaryOperatorType.Await:
                return "Await " + FormatExpression(unary.Expression);
            case UnaryOperatorType.NullConditional:
            case UnaryOperatorType.NullConditionalRewrap:
                return FormatExpression(unary.Expression);
            case UnaryOperatorType.SuppressNullableWarning:
                return FormatExpression(unary.Expression);
            case UnaryOperatorType.AddressOf:
                return "AddressOf " + FormatExpression(unary.Expression);
            case UnaryOperatorType.Increment:
            case UnaryOperatorType.Decrement:
            case UnaryOperatorType.PostIncrement:
            case UnaryOperatorType.PostDecrement:
                return FormatIncrementExpression(unary);
            case UnaryOperatorType.Dereference:
                return "CType(" + FormatExpression(unary.Expression) + ", Object)";
            case UnaryOperatorType.IndexFromEnd:
                return $"New System.Index({FormatExpression(unary.Expression)}, True)";
            case UnaryOperatorType.PatternRelationalLessThan:
                return "< " + FormatExpression(unary.Expression);
            case UnaryOperatorType.PatternRelationalLessThanOrEqual:
                return "<= " + FormatExpression(unary.Expression);
            case UnaryOperatorType.PatternRelationalGreaterThan:
                return "> " + FormatExpression(unary.Expression);
            case UnaryOperatorType.PatternRelationalGreaterThanOrEqual:
                return ">= " + FormatExpression(unary.Expression);
            case UnaryOperatorType.PatternNot:
                return "Not (" + FormatExpression(unary.Expression) + ")";
            case UnaryOperatorType.IsTrue:
                return FormatExpression(unary.Expression);
            default:
                throw Unsupported(unary, $"Unsupported unary operator {unary.Operator}");
        }
    }

    private string FormatIncrementExpression(UnaryOperatorExpression unary)
    {
        var target = FormatExpression(unary.Expression);
        var isIncrement = unary.Operator is UnaryOperatorType.Increment or UnaryOperatorType.PostIncrement;
        var isPost = unary.Operator is UnaryOperatorType.PostIncrement or UnaryOperatorType.PostDecrement;
        var op = isIncrement ? "+=" : "-=";
        var lines = new List<string>();
        if (isPost)
        {
            var temp = "__old" + (++_tempCounter);
            lines.Add($"Dim {temp} = {target}");
            lines.Add($"{target} {op} 1");
            lines.Add($"Return {temp}");
        }
        else
        {
            lines.Add($"{target} {op} 1");
            lines.Add($"Return {target}");
        }
        return BuildFunctionLambda(lines);
    }

    private string FormatSizeOf(SizeOfExpression sizeOfExpr)
    {
        var type = sizeOfExpr.Type;
        var typeName = FormatType(type);
        var size = type switch
        {
            PrimitiveType pt => pt.Keyword switch
            {
                "bool" or "sbyte" or "byte" => 1,
                "char" or "short" or "ushort" => 2,
                "int" or "uint" or "float" => 4,
                "long" or "ulong" or "double" => 8,
                "decimal" => 16,
                "nint" or "nuint" => null,
                _ => (int?)null,
            },
            SimpleType st => st.Identifier switch
            {
                "IntPtr" or "UIntPtr" or "nint" or "nuint" => null,
                _ => (int?)null,
            },
            _ => null,
        };
        if (size is not null)
            return FormatIntegerLiteral(size.Value);
        if (typeName is "IntPtr" or "UIntPtr")
            return "IntPtr.Size";
        return $"System.Runtime.InteropServices.Marshal.SizeOf(Of {typeName})()";
    }

    private string FormatDefaultValue(DefaultValueExpression defaultValue) => "Nothing";

    private string FormatThrowOperand(Expression expression)
    {
        var text = FormatExpression(expression);
        try
        {
            var type = AnnotationExtensions.GetResolveResult(expression)?.Type;
            if (type is not null)
            {
                if (string.Equals(type.FullName, "System.Object", StringComparison.Ordinal) ||
                    (type.Kind != TypeKind.Class && type.Kind != TypeKind.Struct && type.Kind != TypeKind.Interface && type.Kind != TypeKind.Unknown))
                    return $"CType({text}, Exception)";
                var isException = type.FullName is "System.Exception" or "System.SystemException" or "System.ApplicationException" ||
                    type.GetNonInterfaceBaseTypes().Any(b => b.FullName == "System.Exception");
                if (!isException && type.Kind is TypeKind.Class or TypeKind.Unknown)
                    return $"CType({text}, Exception)";
            }
            if (expression is IdentifierExpression or MemberReferenceExpression)
                return $"CType({text}, Exception)";
        }
        catch
        {
            // Best effort; direct output is still valid for Exception-typed operands.
        }
        return text;
    }

    private string FormatThrowExpressionLambda(ThrowExpression throwExpr)
    {
        var expression = FormatThrowOperand(throwExpr.Expression);
        return BuildFunctionLambda([$"Throw {expression}"]);
    }

    private string BuildFunctionLambda(IReadOnlyList<string> bodyLines, string? returnType = null)
    {
        var sb = new StringBuilder();
        sb.Append("(Function()");
        if (!string.IsNullOrEmpty(returnType))
            sb.Append(" As ").Append(returnType);
        sb.Append('\n');
        var childIndent = IndentString(_indent + 1);
        foreach (var line in bodyLines)
        {
            foreach (var raw in line.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
            {
                if (raw.Length > 0)
                    sb.Append(childIndent).Append(raw);
                sb.Append('\n');
            }
        }
        sb.Append(IndentString(_indent)).Append("End Function)()");
        return sb.ToString();
    }

    private string FormatStackAlloc(StackAllocExpression stackAlloc)
    {
        var typeName = FormatType(stackAlloc.Type);
        if (stackAlloc.Initializer is { } initializer)
            return $"New {typeName}() {FormatExpression(initializer)}";
        var count = stackAlloc.CountExpression;
        var upper = count is PrimitiveExpression { Value: int n }
            ? FormatIntegerLiteral(n - 1)
            : $"({FormatExpression(count)}) - 1";
        return $"New {typeName}({upper}) {{}}";
    }

    private string FormatUndocumented(UndocumentedExpression undoc)
    {
        var args = string.Join(", ", undoc.Arguments.Select(FormatArgument));
        return undoc.UndocumentedExpressionType switch
        {
            UndocumentedExpressionType.ArgListAccess => "__ArgList",
            UndocumentedExpressionType.ArgList => $"__ArgList({args})",
            UndocumentedExpressionType.RefValue => $"__RefValue({args})",
            UndocumentedExpressionType.RefType => "__RefType",
            UndocumentedExpressionType.MakeRef => $"__MakeRef({args})",
            _ => $"__ArgList({args})",
        };
    }

    private string FormatWithInitializer(WithInitializerExpression withInit)
    {
        var expressions = new List<string>();
        foreach (var element in withInit.Initializer.Elements)
        {
            if (element is NamedExpression named)
                expressions.Add($".{EscapeIdentifier(named.Name)} = {FormatExpression(named.Expression)}");
            else
                expressions.Add(FormatExpression(element));
        }
        return $"New {FormatExpression(withInit.Expression)} With {{ {string.Join(", ", expressions)} }}";
    }

    private string FormatSwitchExpression(SwitchExpression switchExpr)
    {
        var sections = switchExpr.SwitchSections.ToList();
        if (sections.Count == 0)
            return "Nothing";
        var selectorText = FormatExpression(switchExpr.Expression);
        string? elseExpr = null;
        for (var i = sections.Count - 1; i >= 0; i--)
        {
            var section = sections[i];
            var bodyExpr = FormatSwitchArmBody(selectorText, section.Pattern, section.Body);
            if (IsDiscardPattern(section.Pattern))
            {
                elseExpr = bodyExpr;
                continue;
            }
            var condition = FormatSwitchArmCondition(selectorText, section.Pattern);
            elseExpr = $"If({condition}, {bodyExpr}, {(elseExpr ?? "Nothing")})";
        }
        return elseExpr ?? "Nothing";
    }

    private string FormatSwitchArmBody(string selectorTemp, Expression pattern, Expression body)
    {
        var previous = _patternBindings;
        var previousMethod = _methodContext?.PatternBindings;
        _patternBindings = new Dictionary<string, string>(StringComparer.Ordinal);
        if (_methodContext is not null)
            _methodContext.PatternBindings = _patternBindings;
        try
        {
            _ = FormatSwitchArmCondition(selectorTemp, pattern);
            return FormatExpression(body);
        }
        finally
        {
            _patternBindings = previous;
            if (_methodContext is not null)
                _methodContext.PatternBindings = previousMethod;
        }
    }

    private static bool IsDiscardPattern(Expression? pattern) =>
        pattern is null or IdentifierExpression { Identifier: "_" } or ErrorExpression;

    private string FormatSwitchArmCondition(string selectorTemp, Expression? pattern)
    {
        if (IsDiscardPattern(pattern))
            return "True";
        if (pattern is null)
            return "True";
        if (pattern is NullReferenceExpression)
            return $"{selectorTemp} Is Nothing";
        if (pattern is UnaryOperatorExpression relational)
        {
            return relational.Operator switch
            {
                UnaryOperatorType.PatternRelationalLessThan => $"{selectorTemp} < {FormatExpression(relational.Expression)}",
                UnaryOperatorType.PatternRelationalLessThanOrEqual => $"{selectorTemp} <= {FormatExpression(relational.Expression)}",
                UnaryOperatorType.PatternRelationalGreaterThan => $"{selectorTemp} > {FormatExpression(relational.Expression)}",
                UnaryOperatorType.PatternRelationalGreaterThanOrEqual => $"{selectorTemp} >= {FormatExpression(relational.Expression)}",
                _ => FormatIsPatternCondition(selectorTemp, null, relational, null),
            };
        }
        if (pattern is RecursivePatternExpression or DeclarationExpression)
            return FormatIsPatternCondition(selectorTemp, null, pattern, null);
        if (pattern is BinaryOperatorExpression { Operator: BinaryOperatorType.ConditionalAnd } andBin)
            return $"({FormatSwitchArmCondition(selectorTemp, andBin.Left)} AndAlso {FormatSwitchArmCondition(selectorTemp, andBin.Right)})";
        if (pattern is BinaryOperatorExpression { Operator: BinaryOperatorType.ConditionalOr } orBin)
            return $"({FormatSwitchArmCondition(selectorTemp, orBin.Left)} OrElse {FormatSwitchArmCondition(selectorTemp, orBin.Right)})";
        if (pattern is BinaryOperatorExpression { Operator: BinaryOperatorType.IsPattern } isPat)
            return FormatIsPatternCondition(selectorTemp, null, isPat.Right, null);
        return $"{selectorTemp} = {FormatExpression(pattern)}";
    }

    private string FormatAssignment(AssignmentExpression assign)
    {
        if (assign.Operator == AssignmentOperatorType.Assign)
            return $"{FormatExpression(assign.Left)} = {FormatExpression(assign.Right)}";
        string op = assign.Operator switch
        {
            AssignmentOperatorType.Add => IsStringLike(assign.Left) || IsStringLike(assign.Right) ? "&=" : "+=",
            AssignmentOperatorType.Subtract => "-=",
            AssignmentOperatorType.Multiply => "*=",
            AssignmentOperatorType.Divide => "/=",
            AssignmentOperatorType.ShiftLeft => "<<=",
            AssignmentOperatorType.ShiftRight => ">>=",
            AssignmentOperatorType.UnsignedShiftRight => ">>=",
            AssignmentOperatorType.Modulus => "=",
            AssignmentOperatorType.BitwiseAnd => "=",
            AssignmentOperatorType.BitwiseOr => "=",
            AssignmentOperatorType.ExclusiveOr => "=",
            _ => throw Unsupported(assign, $"Unsupported assignment operator {assign.Operator}"),
        };
        if (assign.Operator == AssignmentOperatorType.Modulus)
            return $"{FormatExpression(assign.Left)} = ({FormatExpression(assign.Left)} Mod {FormatExpression(assign.Right)})";
        if (assign.Operator == AssignmentOperatorType.BitwiseAnd)
            return $"{FormatExpression(assign.Left)} = ({FormatExpression(assign.Left)} And {FormatExpression(assign.Right)})";
        if (assign.Operator == AssignmentOperatorType.BitwiseOr)
            return $"{FormatExpression(assign.Left)} = ({FormatExpression(assign.Left)} Or {FormatExpression(assign.Right)})";
        if (assign.Operator == AssignmentOperatorType.ExclusiveOr)
            return $"{FormatExpression(assign.Left)} = ({FormatExpression(assign.Left)} Xor {FormatExpression(assign.Right)})";
        return $"{FormatExpression(assign.Left)} {op} {FormatExpression(assign.Right)}";
    }

    private string FormatConditional(ConditionalExpression cond)
    {
        if (cond.TrueExpression is ThrowExpression || cond.FalseExpression is ThrowExpression)
        {
            var lines = new List<string> { $"If {FormatCondition(cond.Condition, null)} Then" };
            lines.Add(cond.TrueExpression is ThrowExpression trueThrow
                ? $"Throw {FormatExpression(trueThrow.Expression)}"
                : $"Return {FormatExpression(cond.TrueExpression)}");
            lines.Add("Else");
            lines.Add(cond.FalseExpression is ThrowExpression falseThrow
                ? $"Throw {FormatExpression(falseThrow.Expression)}"
                : $"Return {FormatExpression(cond.FalseExpression)}");
            lines.Add("End If");
            return BuildFunctionLambda(lines);
        }
        return $"If({FormatExpression(cond.Condition)}, {FormatExpression(cond.TrueExpression)}, {FormatExpression(cond.FalseExpression)})";
    }

    private string FormatCast(CastExpression cast)
    {
        var type = FormatType(cast.Type);
        var primitiveCast = cast.Type switch
        {
            PrimitiveType pt => pt.Keyword switch
            {
                "bool" => "CBool",
                "byte" => "CByte",
                "sbyte" => "CSByte",
                "short" => "CShort",
                "ushort" => "CUShort",
                "int" => "CInt",
                "uint" => "CUInt",
                "long" => "CLng",
                "ulong" => "CULng",
                "float" => "CSng",
                "double" => "CDbl",
                "decimal" => "CDec",
                "char" => "CChar",
                "string" => "CStr",
                "object" => "CObj",
                _ => null,
            },
            SimpleType st when st.Identifier == "DateTime" => "CDate",
            _ => null,
        };
        if (primitiveCast is not null && cast.Type is PrimitiveType)
            return $"{primitiveCast}({FormatExpression(cast.Expression)})";
        if (type == "Date")
            return $"CDate({FormatExpression(cast.Expression)})";
        return $"CType({FormatExpression(cast.Expression)}, {type})";
    }

    private string FormatLambda(LambdaExpression lambda)
    {
        var parameters = FormatLambdaParameters(lambda.Parameters);
        var isSub = lambda.Body is BlockStatement block
            ? !block.DescendantsAndSelf.OfType<ReturnStatement>().Any(r => r.Expression is not null)
            : lambda.Body is InvocationExpression or AssignmentExpression or ThrowExpression;
        if (lambda.Body is BlockStatement blockBody)
        {
            var keyword = isSub ? "Sub" : "Function";
            var prefix = lambda.IsAsync ? "Async " : "";
            return FormatMultilineLambda(prefix + keyword, keyword, parameters, blockBody, isSub ? null : "Object");
        }
        var singleKeyword = (lambda.IsAsync ? "Async " : "") + (isSub ? "Sub" : "Function");
        return $"{singleKeyword}({parameters}) {FormatLambdaBody(lambda.Body)}";
    }

    private string FormatLambdaBody(AstNode body)
    {
        if (body is Expression expr)
            return FormatExpression(expr);
        if (body is BlockStatement block)
            return FormatLambda(new LambdaExpression { Body = block });
        throw Unsupported(body, "Unsupported lambda body.");
    }

    private string FormatMethodLambda(MethodDeclaration method, bool isSub, bool isAsync = false, bool isIterator = false)
    {
        var parameters = FormatLambdaParameters(method.Parameters);
        var keyword = isSub ? "Sub" : "Function";
        var prefix = "";
        if (isAsync) prefix += "Async ";
        if (isIterator) prefix += "Iterator ";
        if (method.Body is null)
            return prefix + keyword + "(" + parameters + ")";
        return FormatMultilineLambda(prefix + keyword, keyword, parameters, method.Body, isSub ? null : FormatType(method.ReturnType));
    }

    private string FormatAnonymousMethod(AnonymousMethodExpression method)
    {
        var parameters = FormatLambdaParameters(method.Parameters);
        var isSub = !method.Body.DescendantsAndSelf.OfType<ReturnStatement>().Any(r => r.Expression is not null);
        var keyword = isSub ? "Sub" : "Function";
        var prefix = method.IsAsync ? "Async " : "";
        return FormatMultilineLambda(prefix + keyword, keyword, parameters, method.Body, isSub ? null : "Object");
    }

    private string FormatMultilineLambda(string headerKeyword, string endKeyword, string parameters, BlockStatement body, string? returnType)
    {
        var savedLength = _sb.Length;
        var savedIndent = _indent;
        _indent++;
        PrintBlockStatements(body);
        _indent--;
        var bodyText = _sb.ToString(savedLength, _sb.Length - savedLength);
        _sb.Length = savedLength;
        _indent = savedIndent;
        var sb = new StringBuilder();
        sb.Append(headerKeyword).Append('(').Append(parameters).Append(')');
        if (!string.IsNullOrEmpty(returnType))
            sb.Append(" As ").Append(returnType);
        sb.Append('\n');
        sb.Append(bodyText.TrimEnd('\n'));
        sb.Append('\n');
        sb.Append(IndentString(savedIndent)).Append("End ").Append(endKeyword);
        return sb.ToString();
    }

    private string FormatLambdaParameters(IEnumerable<ParameterDeclaration> parameters)
    {
        var list = new List<string>();
        foreach (var p in parameters)
        {
            var name = EscapeIdentifier(p.Name);
            var type = FormatType(p.Type);
            if (type is "Object" or "var" or "")
                list.Add(name);
            else
                list.Add(name + " As " + type);
        }
        return string.Join(", ", list);
    }

    private string FormatInterpolatedString(InterpolatedStringExpression interpolated)
    {
        var format = new StringBuilder();
        var args = new List<string>();
        foreach (var content in interpolated.Content)
        {
            if (content is InterpolatedStringText text)
            {
                format.Append((text.Text ?? "").Replace("{", "{{").Replace("}", "}}"));
            }
            else if (content is Interpolation interpolation)
            {
                format.Append('{').Append(args.Count);
                if (interpolation.Alignment != 0)
                    format.Append(',').Append(interpolation.Alignment.ToString(CultureInfo.InvariantCulture));
                if (!string.IsNullOrEmpty(interpolation.Suffix))
                    format.Append(':').Append(interpolation.Suffix);
                format.Append('}');
                args.Add(FormatExpression(interpolation.Expression));
            }
        }
        var formatText = format.ToString();
        if (args.Count == 0)
            return FormatStringLiteral(formatText);
        var all = new List<string> { FormatStringLiteral(formatText) };
        all.AddRange(args);
        return "String.Format(" + string.Join(", ", all) + ")";
    }

    private string FormatQuery(QueryExpression query, string? groupContinuation)
    {
        var list = query.Clauses.ToList();
        if (TryFormatGroupQueryAsMethods(list, out var grouped))
            return grouped;
        var clauses = new List<string>();
        for (int i = 0; i < list.Count; i++)
        {
            var clause = list[i];
            if (clause is QueryContinuationClause continuation)
            {
                var preceding = FormatQuery(continuation.PrecedingQuery, continuation.Identifier);
                clauses.Add(preceding);
                continue;
            }
            clauses.Add(FormatQueryClause(clause, groupContinuation));
        }
        return string.Join(" ", clauses);
    }

    private bool TryFormatGroupQueryAsMethods(List<QueryClause> clauses, out string result)
    {
        result = "";
        if (clauses.Count == 0)
            return false;
        if (clauses[0] is QueryContinuationClause continuation && continuation.PrecedingQuery is not null)
        {
            var preceding = continuation.PrecedingQuery.Clauses.ToList();
            if (!preceding.Any(c => c is QueryGroupClause))
                return false;
            var groupExpr = BuildGroupedQueryExpression(preceding, continuation.Identifier, out var rangeVar);
            if (groupExpr is null)
                return false;
            var applied = ApplyPostGroupClauses(groupExpr, continuation.Identifier, clauses.Skip(1).ToList());
            if (applied is null)
                return false;
            result = applied;
            return true;
        }
        var groupIndex = clauses.FindIndex(c => c is QueryGroupClause);
        if (groupIndex < 0)
            return false;
        var groupBuilt = BuildGroupedQueryExpression(clauses.Take(groupIndex + 1).ToList(), "", out var range);
        if (groupBuilt is null)
            return false;
        var post = ApplyPostGroupClauses(groupBuilt, range, clauses.Skip(groupIndex + 1).ToList());
        if (post is null)
            return false;
        result = post;
        return true;
    }

    private string? BuildGroupedQueryExpression(List<QueryClause> clauses, string continuationName, out string rangeVariable)
    {
        rangeVariable = "";
        QueryFromClause? from = null;
        QueryGroupClause? group = null;
        var filters = new List<Expression>();
        foreach (var clause in clauses)
        {
            if (clause is QueryFromClause f && from is null)
                from = f;
            else if (clause is QueryWhereClause w)
                filters.Add(w.Condition);
            else if (clause is QueryGroupClause g)
                group = g;
            else if (clause is QueryOrderClause or QuerySelectClause)
                continue;
            else
                return null;
        }
        if (from is null || group is null)
            return null;
        rangeVariable = string.IsNullOrEmpty(continuationName) ? "g" : continuationName;
        var source = FormatExpression(from.Expression);
        var range = EscapeIdentifier(from.Identifier);
        foreach (var filter in filters)
            source = $"System.Linq.Enumerable.Where({source}, Function({range}) {FormatCondition(filter, null)})";
        var key = FormatExpression(group.Key);
        var projection = UnwrapParentheses(group.Projection);
        var isIdentity = projection is IdentifierExpression id && string.Equals(id.Identifier, from.Identifier, StringComparison.Ordinal);
        var grouped = isIdentity
            ? $"System.Linq.Enumerable.GroupBy({source}, Function({range}) {key})"
            : $"System.Linq.Enumerable.GroupBy({source}, Function({range}) {key}, Function({range}) {FormatExpression(projection)})";
        if (string.IsNullOrEmpty(continuationName))
        {
            // The continuation variable name used by later clauses in the same clause list is the
            // group clause's continuation when present; otherwise use Group.
            var groupClause = clauses.OfType<QueryGroupClause>().LastOrDefault();
            _ = groupClause;
            rangeVariable = "g";
        }
        return grouped;
    }

    private string? ApplyPostGroupClauses(string expression, string continuationVariable, List<QueryClause> clauses)
    {
        var current = expression;
        var variable = EscapeIdentifier(string.IsNullOrEmpty(continuationVariable) ? "g" : continuationVariable);
        foreach (var clause in clauses)
        {
            switch (clause)
            {
                case QueryOrderClause order:
                    {
                        var first = true;
                        foreach (var ordering in order.Orderings)
                        {
                            var descending = ordering.Direction == QueryOrderingDirection.Descending;
                            var method = first
                                ? (descending ? "OrderByDescending" : "OrderBy")
                                : (descending ? "ThenByDescending" : "ThenBy");
                            current = $"System.Linq.Enumerable.{method}({current}, Function({variable}) {FormatExpression(ordering.Expression)})";
                            first = false;
                        }
                        break;
                    }
                case QuerySelectClause select:
                    {
                        var expr = UnwrapParentheses(select.Expression);
                        if (expr is IdentifierExpression id && string.Equals(id.Identifier, continuationVariable, StringComparison.Ordinal))
                            break;
                        current = $"System.Linq.Enumerable.Select({current}, Function({variable}) {FormatExpression(expr)})";
                        break;
                    }
                case QueryWhereClause where:
                    current = $"System.Linq.Enumerable.Where({current}, Function({variable}) {FormatCondition(where.Condition, null)})";
                    break;
                default:
                    return null;
            }
        }
        return current;
    }

    private string FormatQueryClause(QueryClause clause, string? groupContinuation = null)
    {
        switch (clause)
        {
            case QueryFromClause from:
                {
                    var sb = new StringBuilder("From ");
                    sb.Append(EscapeIdentifier(from.Identifier));
                    var type = FormatType(from.Type);
                    if (type is not ("Object" or "var" or "")) sb.Append(" As ").Append(type);
                    sb.Append(" In ").Append(FormatExpression(from.Expression));
                    return sb.ToString();
                }
            case QueryLetClause let:
                return $"Let {EscapeIdentifier(let.Identifier)} = {FormatExpression(let.Expression)}";
            case QueryWhereClause where:
                return "Where " + FormatCondition(where.Condition, null);
            case QueryJoinClause join:
                {
                    var sb = new StringBuilder(join.IsGroupJoin ? "Group Join " : "Join ");
                    sb.Append(EscapeIdentifier(join.JoinIdentifier)).Append(" In ").Append(FormatExpression(join.InExpression));
                    sb.Append(" On ").Append(FormatExpression(join.OnExpression)).Append(" Equals ").Append(FormatExpression(join.EqualsExpression));
                    if (!string.IsNullOrEmpty(join.IntoIdentifier))
                        sb.Append(" Into ").Append(EscapeIdentifier(join.IntoIdentifier)).Append(" = Group");
                    return sb.ToString();
                }
            case QueryOrderClause order:
                {
                    var orderings = new List<string>();
                    foreach (var ordering in order.Orderings)
                    {
                        var text = FormatExpression(ordering.Expression);
                        if (ordering.Direction == QueryOrderingDirection.Descending) text += " Descending";
                        else if (ordering.Direction == QueryOrderingDirection.Ascending) text += " Ascending";
                        orderings.Add(text);
                    }
                    return "Order By " + string.Join(", ", orderings);
                }
            case QueryGroupClause group:
                {
                    var key = FormatExpression(group.Key);
                    var intoName = string.IsNullOrEmpty(groupContinuation) ? "Group" : EscapeIdentifier(groupContinuation) + " = Group";
                    return $"Group By {key} Into {intoName}";
                }
            case QuerySelectClause select:
                return "Select " + FormatExpression(select.Expression);
            default:
                throw Unsupported(clause, $"Unsupported query clause {clause.GetType().Name}");
        }
    }

    private string IndentString(int level)
    {
        if (level <= 0)
            return string.Empty;
        var sb = new StringBuilder(_indentString.Length * level);
        for (var i = 0; i < level; i++)
            sb.Append(_indentString);
        return sb.ToString();
    }

    private string FormatIntegerLiteral(long value, string suffix = "")
    {
        if (_hexadecimalNumbers)
        {
            if (value < 0)
                return "-" + FormatUnsignedLiteral(unchecked((ulong)(-value)), suffix);
            if (value > 9)
                return "&H" + value.ToString("X", CultureInfo.InvariantCulture) + suffix;
            return value.ToString(CultureInfo.InvariantCulture) + suffix;
        }
        return value.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    private string FormatUnsignedLiteral(ulong value, string suffix)
    {
        if (_hexadecimalNumbers)
        {
            if (value > 9)
                return "&H" + value.ToString("X", CultureInfo.InvariantCulture) + suffix;
            return value.ToString(CultureInfo.InvariantCulture) + suffix;
        }
        return value.ToString(CultureInfo.InvariantCulture) + suffix;
    }

    private string FormatPrimitive(PrimitiveExpression expr)
    {
        var value = expr.Value;
        if (value is null)
            return "Nothing";
        if (value is string s)
            return FormatStringLiteral(s);
        if (value is char c)
            return FormatCharLiteral(c);
        if (value is bool b)
            return b ? "True" : "False";
        if (value is double d)
        {
            if (double.IsNaN(d)) return "Double.NaN";
            if (double.IsInfinity(d)) return d < 0 ? "Double.NegativeInfinity" : "Double.PositiveInfinity";
            var text = d.ToString("R", CultureInfo.InvariantCulture);
            if (!text.Contains('.') && !text.Contains('E') && !text.Contains('e'))
                text += ".0";
            return text;
        }
        if (value is float f)
        {
            if (float.IsNaN(f)) return "Single.NaN";
            if (float.IsInfinity(f)) return f < 0 ? "Single.NegativeInfinity" : "Single.PositiveInfinity";
            var text = f.ToString("R", CultureInfo.InvariantCulture);
            if (!text.Contains('.') && !text.Contains('E') && !text.Contains('e'))
                text += ".0";
            return text + "F";
        }
        if (value is decimal m)
            return m.ToString(CultureInfo.InvariantCulture) + "D";
        if (value is ulong ul)
            return FormatUnsignedLiteral(ul, "UL");
        if (value is uint ui)
            return FormatUnsignedLiteral(ui, "UI");
        if (value is long l)
            return FormatIntegerLiteral(l, "L");
        if (value is ushort us)
            return FormatUnsignedLiteral(us, "US");
        if (value is short sh)
            return FormatIntegerLiteral(sh, "S");
        if (value is byte or sbyte or int)
            return FormatIntegerLiteral(Convert.ToInt64(value, CultureInfo.InvariantCulture));
        return FormatStringLiteral(value.ToString() ?? "");
    }

    private static string FormatStringLiteral(string text)
    {
        if (text.Length == 0)
            return "\"\"";
        bool needsConcat = text.Any(c => c is '\n' or '\r' or '\0' or '\b' or '\f' or '\t' or '\v');
        if (!needsConcat)
            return "\"" + text.Replace("\"", "\"\"") + "\"";
        var parts = new List<string>();
        var current = new StringBuilder();
        void Flush()
        {
            if (current.Length > 0)
            {
                parts.Add("\"" + current.ToString().Replace("\"", "\"\"") + "\"");
                current.Clear();
            }
        }
        foreach (var c in text)
        {
            switch (c)
            {
                case '\n': Flush(); parts.Add("vbLf"); break;
                case '\r': Flush(); parts.Add("vbCr"); break;
                case '\t': Flush(); parts.Add("vbTab"); break;
                case '\0': Flush(); parts.Add("vbNullChar"); break;
                case '\b': Flush(); parts.Add("vbBack"); break;
                case '\f': Flush(); parts.Add("vbFormFeed"); break;
                case '\v': Flush(); parts.Add("vbVerticalTab"); break;
                default: current.Append(c); break;
            }
        }
        Flush();
        if (parts.Count == 0) return "\"\"";
        return "(" + string.Join(" & ", parts) + ")";
    }

    private static string FormatCharLiteral(char c)
    {
        if (c == '"') return "\"\"\"\"c";
        if (c == '\n') return "ChrW(10)";
        if (c == '\r') return "ChrW(13)";
        if (c == '\t') return "ChrW(9)";
        if (char.IsControl(c)) return $"ChrW({(int)c})";
        return "\"" + c + "\"c";
    }

    // ---------------------------------------------------------------------
    // Types / identifiers / helpers
    // ---------------------------------------------------------------------

    private string FormatType(AstType? type)
    {
        if (type is null)
            return "Object";
        switch (type)
        {
            case PrimitiveType pt:
                return MapPrimitiveType(pt.Keyword);
            case SimpleType st:
                {
                    var mapped = MapSimpleTypeName(st.Identifier);
                    var args = st.TypeArguments.Count > 0 ? "(Of " + string.Join(", ", st.TypeArguments.Select(FormatType)) + ")" : "";
                    return EscapeTypeParts(mapped) + args;
                }
            case MemberType mt:
                {
                    var target = mt.Target is SimpleType { Identifier: "global" } ? "Global" : FormatType(mt.Target);
                    var name = MapSimpleTypeName(mt.MemberName);
                    var args = mt.TypeArguments.Count > 0 ? "(Of " + string.Join(", ", mt.TypeArguments.Select(FormatType)) + ")" : "";
                    if (target is "System" or "Global.System" or "Global")
                    {
                        var mapped = MapSystemTypeName(name);
                        if (mapped != name) return mapped;
                        if (target == "Global" && mapped != name) return mapped;
                    }
                    return target + "." + EscapeTypeParts(name) + args;
                }
            case ComposedType ct:
                {
                    if (ct.PointerRank > 0)
                        return "IntPtr";
                    var baseName = FormatType(ct.BaseType);
                    var sb = new StringBuilder(baseName);
                    if (ct.HasNullableSpecifier && IsValueTypeAstType(ct.BaseType))
                        sb.Append('?');
                    foreach (var spec in ct.ArraySpecifiers)
                        sb.Append('(').Append(new string(',', Math.Max(0, spec.Dimensions - 1))).Append(')');
                    return sb.ToString();
                }
            case TupleAstType tuple:
                return "(" + string.Join(", ", tuple.Elements.Select(e => FormatType(e.Type))) + ")";
            case FunctionPointerAstType:
                return "IntPtr";
            default:
                return type.ToString();
        }
    }

    private static string FormatTypeStatic(AstType? type) => new VisualBasicAstPrinter(new SyntaxTree(), null, false, null, default).FormatType(type);

    private static string FormatExpressionStatic(Expression expression) =>
        new VisualBasicAstPrinter(new SyntaxTree(), null, false, null, default).FormatExpression(expression);

    private string FormatDottedType(AstType? type)
    {
        if (type is null) return "";
        return FormatType(type).Replace("(Of ", "(Of ");
    }

    private static string MapPrimitiveType(string keyword) => keyword switch
    {
        "void" => "Object",
        "bool" => "Boolean",
        "object" => "Object",
        "string" => "String",
        "char" => "Char",
        "sbyte" => "SByte",
        "byte" => "Byte",
        "short" => "Short",
        "ushort" => "UShort",
        "int" => "Integer",
        "uint" => "UInteger",
        "long" => "Long",
        "ulong" => "ULong",
        "float" => "Single",
        "double" => "Double",
        "decimal" => "Decimal",
        "dynamic" => "Object",
        "nint" => "IntPtr",
        "nuint" => "UIntPtr",
        _ => keyword,
    };

    private static string MapSimpleTypeName(string? name) => name switch
    {
        "Boolean" => "Boolean",
        "Object" => "Object",
        "String" => "String",
        "Char" => "Char",
        "SByte" => "SByte",
        "Byte" => "Byte",
        "Int16" => "Short",
        "UInt16" => "UShort",
        "Int32" => "Integer",
        "UInt32" => "UInteger",
        "Int64" => "Long",
        "UInt64" => "ULong",
        "Single" => "Single",
        "Double" => "Double",
        "Decimal" => "Decimal",
        "DateTime" => "Date",
        "Void" => "Object",
        _ => name ?? "",
    };

    private static string MapSystemTypeName(string name) => name switch
    {
        "Boolean" => "Boolean",
        "Object" => "Object",
        "String" => "String",
        "Char" => "Char",
        "Int32" => "Integer",
        "Int64" => "Long",
        "UInt32" => "UInteger",
        "UInt64" => "ULong",
        "Int16" => "Short",
        "UInt16" => "UShort",
        "Byte" => "Byte",
        "SByte" => "SByte",
        "Single" => "Single",
        "Double" => "Double",
        "Decimal" => "Decimal",
        "DateTime" => "Date",
        _ => name,
    };

    private static bool IsVoidType(AstType? type) => type is PrimitiveType { Keyword: "void" };

    private static bool IsValueTypeAstType(AstType? type)
    {
        switch (type)
        {
            case null:
                return false;
            case PrimitiveType pt:
                return pt.Keyword is not ("string" or "object" or "void" or "dynamic");
            case SimpleType st:
                try
                {
                    var symbol = AnnotationExtensions.GetSymbol(st);
                    if (symbol is ICSharpCode.Decompiler.TypeSystem.IType t && t.IsReferenceType is { } isRef)
                        return !isRef;
                    if (symbol is ITypeDefinition td)
                        return td.IsReferenceType == false;
                }
                catch
                {
                    // Fall through to the keyword guess.
                }
                return st.Identifier is "Boolean" or "Byte" or "SByte" or "Int16" or "UInt16" or "Int32" or "UInt32"
                    or "Int64" or "UInt64" or "Single" or "Double" or "Decimal" or "Char" or "Date" or "DateTime"
                    or "IntPtr" or "UIntPtr";
            case MemberType mt:
                return mt.GetSymbol() is ICSharpCode.Decompiler.TypeSystem.IType mtType && mtType.IsReferenceType == false;
            case TupleAstType:
                return true;
            default:
                return false;
        }
    }

    private static readonly HashSet<string> VbIntrinsicTypes = new(StringComparer.Ordinal)
    {
        "Boolean", "Byte", "SByte", "Short", "UShort", "Integer", "UInteger", "Long", "ULong",
        "Single", "Double", "Decimal", "Char", "String", "Object", "Date", "IntPtr", "UIntPtr",
    };

    private static string EscapeTypeParts(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var parts = name.Split('.');
        for (int i = 0; i < parts.Length; i++)
            parts[i] = VbIntrinsicTypes.Contains(parts[i]) ? parts[i] : EscapeIdentifier(parts[i]);
        return string.Join(".", parts);
    }

    private static string EscapeQualifiedName(string name)
    {
        if (string.IsNullOrEmpty(name)) return "";
        var parts = name.Split('.');
        for (int i = 0; i < parts.Length; i++)
            parts[i] = EscapeIdentifier(parts[i]);
        return string.Join(".", parts);
    }

    public static string EscapeIdentifier(string? identifier)
    {
        if (string.IsNullOrEmpty(identifier))
            return identifier ?? "";
        if (identifier.StartsWith("[", StringComparison.Ordinal) && identifier.EndsWith("]", StringComparison.Ordinal))
            return identifier;
        if (!VbKeywords.Contains(identifier) && identifier.All(c => char.IsLetterOrDigit(c) || c == '_') && !char.IsDigit(identifier[0]))
            return identifier;
        if (VbKeywords.Contains(identifier))
            return "[" + identifier + "]";
        if (identifier.All(c => char.IsLetterOrDigit(c) || c == '_' || c == ' '))
        {
            var keywordCandidate = "[" + identifier + "]";
            return keywordCandidate;
        }
        // Compiler-generated names such as <Method>d__1 or <>c cannot be written as VB
        // bracketed identifiers (angle brackets are invalid even inside brackets). Replace
        // invalid characters consistently so declarations and references still match.
        var chars = identifier.Select(c => char.IsLetterOrDigit(c) || c == '_' ? c : '_').ToArray();
        var sanitized = new string(chars);
        if (sanitized.Length == 0)
            sanitized = "_";
        if (char.IsDigit(sanitized[0]))
            sanitized = "_" + sanitized;
        if (VbKeywords.Contains(sanitized))
            sanitized = "_" + sanitized;
        return sanitized;
    }

    private static string FormatTypeArgumentList(IEnumerable<AstType> typeArguments)
    {
        var list = typeArguments.ToList();
        if (list.Count == 0) return "";
        return "(Of " + string.Join(", ", list.Select(t => FormatTypeStatic(t))) + ")";
    }

    private static void AppendWord(StringBuilder sb, string word)
    {
        if (sb.Length > 0 && sb[^1] != ' ')
            sb.Append(' ');
        sb.Append(word).Append(' ');
    }

    private void WriteLine(string text = "")
    {
        if (text.Length == 0)
        {
            _sb.Append('\n');
            return;
        }
        AppendIndent();
        _sb.Append(text);
        _sb.Append('\n');
    }

    private void AppendIndent()
    {
        for (int i = 0; i < _indent; i++)
            _sb.Append(_indentString);
    }

    private void WriteLeadingTrivia(AstNode node)
    {
        foreach (var trivia in node.LeadingTrivia)
        {
            if (trivia is Comment comment)
            {
                var content = comment.Content ?? "";
                if (comment.CommentType is CommentType.Documentation or CommentType.MultiLineDocumentation)
                {
                    var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    foreach (var line in lines)
                        WriteLine("'''" + line);
                }
                else
                {
                    var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
                    foreach (var line in lines)
                        WriteLine("'" + line);
                }
            }
            else if (trivia is PreProcessorDirective directive)
            {
                WriteLine("' " + directive.ToString().Trim());
            }
        }
    }

    private void PrintTokenComment(AstNode node)
    {
        if (!_includeTokenComments || _module is null)
            return;
        try
        {
            var symbol = AnnotationExtensions.GetSymbol(node);
            if (symbol is not IEntity entity)
                return;
            int token = MetadataTokens.GetToken(entity.MetadataToken);
            if (token == 0)
                return;
            var def = _module.ResolveToken(token) as IMemberDef;
            var comment = DecompilerTokenComments.FormatMemberComment(def);
            if (string.IsNullOrEmpty(comment))
                return;
            var text = comment.StartsWith("// ", StringComparison.Ordinal) ? comment[3..] : comment;
            WriteLine("' " + text);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Token comments are best effort.
        }
    }

    private static string FormatInitializerExpressionStatic(Expression expression) => FormatExpressionStatic(expression);

    private string FormatInitializerExpression(Expression expression, AstType? type) => FormatExpression(expression);

    private static VisualBasicPrinterUnsupportedException Unsupported(AstNode? node, string message) =>
        new(message, node);

    private string InferOutVarType(OutVarDeclarationExpression outVar)
    {
        var declared = FormatType(outVar.Type);
        if (declared is "var" or "Object" or "var?")
        {
            try
            {
                var invocation = outVar.Ancestors.OfType<InvocationExpression>().FirstOrDefault();
                if (invocation is not null)
                {
                    int index = -1;
                    for (int i = 0; i < invocation.Arguments.Count; i++)
                    {
                        var arg = invocation.Arguments.ElementAt(i);
                        if (ReferenceEquals(arg, outVar) || arg.DescendantsAndSelf.Contains(outVar))
                        {
                            index = i;
                            break;
                        }
                    }
                    var method = (AnnotationExtensions.GetSymbol(invocation.Target) ?? AnnotationExtensions.GetSymbol(invocation)) as ICSharpCode.Decompiler.TypeSystem.IMethod;
                    if (index >= 0 && method is not null && index < method.Parameters.Count)
                        return FormatTypeSystemType(method.Parameters[index].Type);
                }
            }
            catch
            {
                // fall back to Object below
            }
        }
        return declared == "var" ? "Object" : declared;
    }

    private static string FormatTypeSystemType(ICSharpCode.Decompiler.TypeSystem.IType type)
    {
        try
        {
            if (type.Kind == TypeKind.ByReference && type.TypeArguments.Count == 1)
                return FormatTypeSystemType(type.TypeArguments[0]);
            var fullName = type.FullName ?? type.Name;
            if (fullName.EndsWith("&", StringComparison.Ordinal))
            {
                var elem = fullName[..^1];
                var lastSegment = elem.Contains('.') ? elem[(elem.LastIndexOf('.') + 1)..] : elem;
                var mappedByRef = MapSystemTypeName(lastSegment);
                if (mappedByRef != lastSegment)
                    return mappedByRef;
                return EscapeTypeParts(elem);
            }
            var rawName = type.Name;
            var mapped = MapSystemTypeName(rawName);
            if (mapped != rawName && (type.Namespace == "System" || string.IsNullOrEmpty(type.Namespace)))
                return mapped;
            if (fullName.StartsWith("System.", StringComparison.Ordinal) && !fullName.Contains('`'))
            {
                var last = fullName[(fullName.LastIndexOf('.') + 1)..];
                var mappedFull = MapSystemTypeName(last);
                if (mappedFull != last)
                    return mappedFull;
            }
            var name = EscapeTypeParts(rawName);
            if (type.TypeArguments.Count > 0)
                name += "(Of " + string.Join(", ", type.TypeArguments.Select(FormatTypeSystemType)) + ")";
            if (type.DeclaringType is not null)
                name = FormatTypeSystemType(type.DeclaringType) + "." + name;
            else if (type.Namespace is { Length: > 0 } ns && ns != "System")
                name = EscapeQualifiedName(ns) + "." + name;
            return name;
        }
        catch
        {
            return "Object";
        }
    }

    private void CollectOutVars(Expression expression, List<OutVarDescription> results)
    {
        foreach (var node in expression.DescendantsAndSelf)
        {
            if (node is OutVarDeclarationExpression outVar && outVar.Variable is not null)
            {
                var name = outVar.Variable.Name;
                if (name == "_")
                {
                    name = "__discard" + (++_tempCounter);
                }
                _methodContext?.OutVarNames[outVar] = name;
                results.Add(new OutVarDescription(name, InferOutVarType(outVar)));
            }
        }
    }

    private sealed record OutVarDescription(string Name, string Type);

}

/// <summary>Result of printing VB from an AST.</summary>
public sealed record VisualBasicPrintResult(string Text);
