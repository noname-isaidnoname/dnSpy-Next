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
    private int _indent;
    private int _tempCounter;
    private readonly Stack<LoopContext> _breakStack = new();
    private readonly Stack<LoopContext> _continueStack = new();
    private TypeContext? _typeContext;
    private MethodContext? _methodContext;

    private enum LoopKind { For, While, Do, Select }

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
    }

    private VisualBasicAstPrinter(
        SyntaxTree tree,
        ModuleDef? module,
        bool includeTokenComments,
        Func<AstNode, string?>? fallbackMember,
        CancellationToken cancellationToken)
    {
        _module = module;
        _includeTokenComments = includeTokenComments;
        _fallbackMember = fallbackMember;
        _cancellationToken = cancellationToken;
        _ = tree;
    }

    public static VisualBasicPrintResult Print(
        SyntaxTree tree,
        ModuleDef? module = null,
        bool includeTokenComments = true,
        Func<AstNode, string?>? fallbackMember = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(tree);
        var printer = new VisualBasicAstPrinter(tree, module, includeTokenComments, fallbackMember, cancellationToken);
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
        foreach (var import in imports)
            WriteLine(import);
        if (imports.Count > 0 && (assemblyAttributes.Count > 0 || topMembers.Count > 0))
            WriteLine();
        foreach (var section in assemblyAttributes)
            PrintAttributeSection(section, currentIndent: true);
        if (assemblyAttributes.Count > 0 && topMembers.Count > 0)
            WriteLine();
        foreach (var member in topMembers)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            PrintTopMember(member);
        }
        return new VisualBasicPrintResult(_sb.ToString().TrimEnd() + "\n");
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
                lines.Add("Inherits " + string.Join(", ", allInterfaces.Select(EscapeQualifiedName)));
            else
                lines.Add("Implements " + string.Join(", ", allInterfaces.Select(EscapeQualifiedName)));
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
            var name = type.Name;
            if (type.Namespace is { Length: > 0 } ns && !string.IsNullOrEmpty(ns) && type.DeclaringType is null)
            {
                // Prefer simple names just like the decompiled C# AST uses imports.
            }
            var sb = new StringBuilder(name);
            if (type.TypeArguments.Count > 0)
                sb.Append("(Of ").Append(string.Join(", ", type.TypeArguments.Select(FormatTypeSystemName))).Append(')');
            return sb.ToString();
        }
        catch
        {
            return type.Name;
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
            line.Append(EscapeIdentifier(property.Name)).Append(" As ").Append(FormatType(property.ReturnType));
            if (property.Initializer is not null)
                line.Append(" = ").Append(FormatInitializerExpression(property.Initializer, property.ReturnType));
            line.Append(ImplementsClauses(property, property.Name));
            WriteLine(line.ToString());
            return;
        }

        var header = new StringBuilder();
        header.Append(modifiers).Append(readonlyPrefix).Append("Property ").Append(EscapeIdentifier(property.Name));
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
        var line = $"{modifiers}Default Property Item({parameters}) As {FormatType(indexer.ReturnType)}{ImplementsClauses(indexer, indexer.Name)}";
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
            line.Append(modifiers).Append("Event ").Append(EscapeIdentifier(variable.Name));
            line.Append(" As ").Append(FormatType(ev.ReturnType));
            line.Append(ImplementsClauses(ev, variable.Name));
            WriteLine(line.ToString());
        }
    }

    private void PrintCustomEvent(CustomEventDeclaration ev)
    {
        throw Unsupported(ev, "Custom events are handled by fallback conversion.");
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
            if (method.IsExtensionMethod && !modifiers.Contains("Extension", StringComparison.Ordinal))
                WriteLine("<Extension>");
            var sb = new StringBuilder();
            sb.Append(modifiers);
            if ((method.Modifiers & Modifiers.Async) != 0)
                sb.Append("Async ");
            if (hasYield)
                sb.Append("Iterator ");
            sb.Append(isSub ? "Sub " : "Function ");
            sb.Append(EscapeIdentifier(method.Name)).Append(FormatTypeParameters(method.TypeParameters, method.Constraints));
            sb.Append('(').Append(FormatParameters(method.Parameters)).Append(')');
            if (!isSub)
                sb.Append(" As ").Append(FormatType(method.ReturnType));
            sb.Append(ImplementsClauses(method, method.Name));
            WriteLine(sb.ToString());
            if (_typeContext?.IsInterface == true || method.Body is null)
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

    private void PrintOperator(OperatorDeclaration op)
    {
        throw Unsupported(op, "VB operator declarations require shared operator name mapping.");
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

    private string ImplementsClauses(EntityDeclaration member, string memberName)
    {
        if (_typeContext is null || _typeContext.IsInterface || _typeContext.InterfaceMembers.Count == 0)
            return "";
        var sym = AnnotationExtensions.GetSymbol(member) as IMember;
        if (sym is null)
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
            var clause = $"{EscapeQualifiedName(impl.InterfaceName)}.{EscapeIdentifier(impl.MemberName)}";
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
                WriteLine(returnStatement.Expression is null ? "Return" : "Return " + FormatExpression(returnStatement.Expression));
                break;
            case YieldReturnStatement yieldReturn:
                WriteLine("Yield " + FormatExpression(yieldReturn.Expression));
                break;
            case YieldBreakStatement:
                WriteLine("Return");
                break;
            case ThrowStatement throwStatement:
                WriteLine(throwStatement.Expression is null ? "Throw" : "Throw " + FormatExpression(throwStatement.Expression));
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
            case GotoStatement gotoStatement:
                WriteLine("GoTo " + EscapeIdentifier(gotoStatement.Label));
                break;
            case CheckedStatement checkedStatement:
                PrintBlockStatements(checkedStatement.Body);
                break;
            case UncheckedStatement uncheckedStatement:
                PrintBlockStatements(uncheckedStatement.Body);
                break;
            case EmptyStatement:
                break;
            case LocalFunctionDeclarationStatement localFunction:
                if (localFunction.Declaration.Body is not null && !localFunction.Declaration.Body.DescendantsAndSelf.Any(n => n is YieldReturnStatement or YieldBreakStatement))
                {
                    // VB has no local functions; emit as a lambda assigned to a local.
                    var name = EscapeIdentifier(localFunction.Declaration.Name);
                    var isSub = IsVoidType(localFunction.Declaration.ReturnType);
                    WriteLine($"Dim {name} = {FormatMethodLambda(localFunction.Declaration, isSub)}");
                }
                else
                    throw Unsupported(statement, "Local functions with iterators are unsupported.");
                break;
            default:
                throw Unsupported(statement, $"Unsupported statement {statement.GetType().Name}");
        }
    }

    private string BreakStatementText()
    {
        if (_breakStack.Count == 0)
            return "Exit Sub";
        var ctx = _breakStack.Peek();
        return ctx.Kind switch
        {
            LoopKind.For => "Exit For",
            LoopKind.While => "Exit While",
            LoopKind.Do => "Exit Do",
            LoopKind.Select => "Exit Select",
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
        // Out variables and throw-expressions need statement lowering before the declaration.
        var type = FormatType(decl.Type);
        foreach (var variable in decl.Variables)
        {
            if (variable.Initializer is null)
            {
                WriteLine($"Dim {EscapeIdentifier(variable.Name)} As {type}");
                continue;
            }
            if (variable.Initializer is ObjectCreateExpression { Initializer: { } init } objCreate &&
                init.Elements.Any(e => e is NamedExpression { Expression: ArrayInitializerExpression }))
            {
                var name = EscapeIdentifier(variable.Name);
                WriteLine($"Dim {name} As {type} = {FormatObjectCreate(objCreate, includeInitializer: false)}");
                EmitObjectInitializerStatements(name, init, objCreate.Type);
                continue;
            }
            if (TryPrintThrowExpressionDeclaration(variable.Name, type, variable.Initializer))
                continue;
            var outVars = new List<OutVarDescription>();
            CollectOutVars(variable.Initializer, outVars);
            foreach (var ov in outVars)
                WriteLine($"Dim {EscapeIdentifier(ov.Name)} As {ov.Type} = Nothing");
            WriteLine($"Dim {EscapeIdentifier(variable.Name)} As {type} = {FormatExpression(variable.Initializer)}");
        }
    }

    private bool TryPrintThrowExpressionDeclaration(string name, string type, Expression initializer)
    {
        if (initializer is BinaryOperatorExpression { Operator: BinaryOperatorType.NullCoalescing, Right: ThrowExpression throwExpr } coalesce)
        {
            WriteLine($"If {FormatExpression(coalesce.Left)} IsNot Nothing Then");
            _indent++;
            WriteLine($"Dim {EscapeIdentifier(name)} As {type} = {FormatExpression(coalesce.Left)}");
            _indent--;
            WriteLine("Else");
            _indent++;
            WriteLine("Throw " + FormatExpression(throwExpr.Expression));
            _indent--;
            WriteLine("End If");
            return true;
        }
        return false;
    }

    private void EmitObjectInitializerStatements(string target, ArrayInitializerExpression init, AstType createdType)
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
                            WriteLine($"{target}.{EscapeIdentifier(named.Name)}.Add({args})");
                        }
                        else
                        {
                            WriteLine($"{target}.{EscapeIdentifier(named.Name)}.Add({FormatExpression(item)})");
                        }
                    }
                }
                else
                {
                    WriteLine($"{target}.{EscapeIdentifier(named.Name)} = {FormatExpression(named.Expression)}");
                }
            }
            else
            {
                WriteLine($"{target}.Add({FormatExpression(element)})");
            }
        }
    }

    private void PrintExpressionStatement(ExpressionStatement statement)
    {
        var expr = statement.Expression;
        AssignmentExpression? assign = expr as AssignmentExpression;
        if (assign is not null)
        {
            if (TryPrintThrowExpressionAssignment(assign))
                return;
        }
        var outVars = new List<OutVarDescription>();
        CollectOutVars(expr, outVars);
        foreach (var ov in outVars)
            WriteLine($"Dim {EscapeIdentifier(ov.Name)} As {ov.Type} = Nothing");

        if (IsEventHandlerAssignment(assign, out var eventAction, out var eventExpression, out var handlerExpression))
        {
            WriteLine($"{eventAction} {FormatExpression(eventExpression)}, {FormatExpression(handlerExpression)}");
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
        WriteLine(FormatExpression(expr));
    }

    private void PrintIfElse(IfElseStatement ifElse)
    {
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
        var inExpression = FormatExpressionPrepared(foreachStatement.InExpression);
        if (foreachStatement.IsAsync && !(foreachStatement.InExpression is UnaryOperatorExpression { Operator: UnaryOperatorType.Await }))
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

    private string FormatExpressionPrepared(Expression expression)
    {
        var outVars = new List<OutVarDescription>();
        CollectOutVars(expression, outVars);
        return FormatExpression(expression);
    }

    private void PrintSwitchStatement(SwitchStatement switchStatement)
    {
        WriteLine("Select Case " + FormatExpression(switchStatement.Expression));
        _indent++;
        _breakStack.Push(new LoopContext(LoopKind.Select, true));
        foreach (var section in switchStatement.SwitchSections)
        {
            var labels = section.CaseLabels.ToList();
            if (labels.Count == 0 || labels.Any(l => l.Expression is null))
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
                    line.Append(" As ").Append(FormatType(catchClause.Type));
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
            throw Unsupported(usingStatement, "Await Using requires fallback.");
        var resource = usingStatement.ResourceAcquisition;
        string header;
        if (resource is VariableDeclarationStatement vd)
        {
            var type = FormatType(vd.Type);
            if (vd.Variables.Count == 1)
            {
                var v = vd.Variables[0];
                header = $"Using {EscapeIdentifier(v.Name)} As {type}";
                if (v.Initializer is not null)
                    header += " = " + FormatInitializerExpression(v.Initializer, vd.Type);
            }
            else
            {
                var resources = new List<string>();
                foreach (var v in vd.Variables)
                {
                    var one = $"{EscapeIdentifier(v.Name)} As {type}";
                    if (v.Initializer is not null)
                        one += " = " + FormatInitializerExpression(v.Initializer, vd.Type);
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
        else if (resource is VariableDeclarationStatement)
        {
            header = "Using";
        }
        else
            throw Unsupported(usingStatement, "Unsupported using resource.");
        WriteLine(header);
        _indent++;
        PrintEmbeddedStatement(usingStatement.EmbeddedStatement);
        _indent--;
        WriteLine("End Using");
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
            WriteLine("Throw " + FormatExpression(directThrow.Expression));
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

    private string FormatIsPatternCondition(Expression? left, Expression? pattern, List<string>? bindings)
    {
        var leftText = FormatExpression(left);
        if (pattern is DeclarationExpression decl)
        {
            var type = FormatType(decl.Type);
            var condition = $"TypeOf {leftText} Is {type}";
            if (decl.Designation is SingleVariableDesignation single && bindings is not null)
                bindings.Add($"Dim {EscapeIdentifier(single.Identifier)} As {type} = DirectCast({leftText}, {type})");
            return condition;
        }
        if (pattern is RecursivePatternExpression recursive)
        {
            var type = recursive.Type is not null ? FormatType(recursive.Type) : "Object";
            var cast = $"DirectCast({leftText}, {type})";
            var parts = new List<string> { $"TypeOf {leftText} Is {type}" };
            if (recursive.SubPatterns is not null)
            {
                foreach (var sub in recursive.SubPatterns)
                {
                    if (sub is NamedArgumentExpression named)
                    {
                        var property = EscapeIdentifier(named.Name);
                        if (named.Expression is DeclarationExpression declExpr)
                        {
                            if (declExpr.Designation is SingleVariableDesignation sv && bindings is not null)
                                bindings.Add($"Dim {EscapeIdentifier(sv.Identifier)} = {cast}.{property}");
                        }
                        else
                        {
                            parts.Add($"{cast}.{property} = {FormatExpression(named.Expression)}");
                        }
                    }
                    else if (sub is DeclarationExpression positional && positional.Designation is SingleVariableDesignation psv && bindings is not null)
                    {
                        bindings.Add($"Dim {EscapeIdentifier(psv.Identifier)} = {cast}.Item{recursive.SubPatterns.IndexOf(sub) + 1}");
                    }
                    else
                    {
                        parts.Add(FormatPatternConstraint(cast, sub));
                    }
                }
            }
            if (recursive.Designation is SingleVariableDesignation desig && bindings is not null)
                bindings.Add($"Dim {EscapeIdentifier(desig.Identifier)} As {type} = {cast}");
            return "(" + string.Join(" AndAlso ", parts) + ")";
        }
        return $"(TypeOf {leftText} Is {FormatExpression(pattern)})";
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
                return EscapeIdentifier(id.Identifier) + FormatTypeArgumentList(id.TypeArguments);
            case TypeReferenceExpression tr:
                return FormatType(tr.Type);
            case MemberReferenceExpression mr:
                return FormatMemberReference(mr);
            case PointerReferenceExpression ptr:
                throw Unsupported(ptr, "Pointer member reference requires fallback.");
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
                throw Unsupported(sizeOfExpr, "sizeof requires fallback.");
            case DefaultValueExpression:
                return "Nothing";
            case ThrowExpression throwExpr:
                throw Unsupported(throwExpr, "Throw expressions require statement lowering.");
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
                throw Unsupported(stackAlloc, "stackalloc requires fallback.");
            case SwitchExpression switchExpr:
                throw Unsupported(switchExpr, "Switch expressions require fallback.");
            case WithInitializerExpression withInit:
                return FormatExpression(withInit.Expression) + " With { " + string.Join(", ", withInit.Initializer.Elements.Select(FormatExpression)) + " }";
            case UndocumentedExpression undoc:
                throw Unsupported(undoc, "Undocumented expression requires fallback.");
            case ErrorExpression error:
                throw Unsupported(error, "Decompiler error expression.");
            case RecursivePatternExpression:
                throw Unsupported(expression, "Standalone recursive pattern requires fallback.");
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
            return $"{EscapeIdentifier(named.Name)}:={FormatExpression(named.Expression)}";
        if (argument is DirectionExpression direction)
            return FormatExpression(direction.Expression);
        if (argument is OutVarDeclarationExpression outVar)
            return FormatExpression(outVar);
        return FormatExpression(argument);
    }

    private string FormatObjectCreate(ObjectCreateExpression oc, bool includeInitializer)
    {
        var sb = new StringBuilder();
        sb.Append("New ").Append(FormatType(oc.Type)).Append('(');
        sb.Append(string.Join(", ", oc.Arguments.Select(FormatArgument)));
        sb.Append(')');
        if (includeInitializer && oc.Initializer is { Elements.Count: > 0 } init)
        {
            if (init.Elements.All(e => e is NamedExpression or ArrayInitializerExpression))
            {
                if (init.Elements.All(e => e is NamedExpression))
                {
                    sb.Append(" With { ");
                    var members = new List<string>();
                    foreach (var element in init.Elements)
                    {
                        if (element is NamedExpression named)
                        {
                            if (named.Expression is ArrayInitializerExpression)
                                throw Unsupported(oc, "Collection member initializer requires statement lowering.");
                            members.Add($".{EscapeIdentifier(named.Name)} = {FormatExpression(named.Expression)}");
                        }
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
            if (bin.Right is ThrowExpression)
                throw Unsupported(bin, "Null-coalescing throw expression requires statement lowering.");
            return $"If({FormatExpression(bin.Left)}, {FormatExpression(bin.Right)})";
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
                throw Unsupported(unary, "Increment/decrement in expression context requires fallback.");
            case UnaryOperatorType.Dereference:
                throw Unsupported(unary, "Dereference requires fallback.");
            default:
                throw Unsupported(unary, $"Unsupported unary operator {unary.Operator}");
        }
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
            throw Unsupported(cond, "Throw expression in conditional requires fallback.");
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
        if (lambda.Body is BlockStatement block)
        {
            var isSub = !block.DescendantsAndSelf.OfType<ReturnStatement>().Any(r => r.Expression is not null);
            return FormatMultilineLambda(isSub ? "Sub" : "Function", parameters, block, isSub ? null : "Object");
        }
        var isVoidExpression = lambda.Body is InvocationExpression or AssignmentExpression or ThrowExpression;
        return isVoidExpression
            ? $"Sub({parameters}) {FormatLambdaBody(lambda.Body)}"
            : $"Function({parameters}) {FormatLambdaBody(lambda.Body)}";
    }

    private string FormatLambdaBody(AstNode body)
    {
        if (body is Expression expr)
            return FormatExpression(expr);
        if (body is BlockStatement block)
            return FormatLambda(new LambdaExpression { Body = block });
        throw Unsupported(body, "Unsupported lambda body.");
    }

    private string FormatMethodLambda(MethodDeclaration method, bool isSub)
    {
        var parameters = FormatLambdaParameters(method.Parameters);
        var keyword = isSub ? "Sub" : "Function";
        if (method.Body is null)
            return keyword + "(" + parameters + ")";
        return FormatMultilineLambda(keyword, parameters, method.Body, isSub ? null : FormatType(method.ReturnType));
    }

    private string FormatAnonymousMethod(AnonymousMethodExpression method)
    {
        var parameters = FormatLambdaParameters(method.Parameters);
        var isSub = !method.Body.DescendantsAndSelf.OfType<ReturnStatement>().Any(r => r.Expression is not null);
        return FormatMultilineLambda(isSub ? "Sub" : "Function", parameters, method.Body, isSub ? null : "Object");
    }

    private string FormatMultilineLambda(string keyword, string parameters, BlockStatement body, string? returnType)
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
        sb.Append(keyword).Append('(').Append(parameters).Append(')');
        if (!string.IsNullOrEmpty(returnType))
            sb.Append(" As ").Append(returnType);
        sb.Append('\n');
        sb.Append(bodyText.TrimEnd('\n'));
        sb.Append('\n');
        sb.Append(new string(' ', savedIndent * 4)).Append("End ").Append(keyword);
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
        var clauses = new List<string>();
        var list = query.Clauses.ToList();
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
                    var projection = FormatExpression(group.Projection);
                    var key = FormatExpression(group.Key);
                    var text = $"Group {projection} By {key}";
                    if (!string.IsNullOrEmpty(groupContinuation))
                        text += $" Into {EscapeIdentifier(groupContinuation)} = Group";
                    return text;
                }
            case QuerySelectClause select:
                return "Select " + FormatExpression(select.Expression);
            default:
                throw Unsupported(clause, $"Unsupported query clause {clause.GetType().Name}");
        }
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
            return double.IsNaN(d) ? "Double.NaN" : double.IsInfinity(d) ? (d < 0 ? "Double.NegativeInfinity" : "Double.PositiveInfinity") : d.ToString("R", CultureInfo.InvariantCulture);
        if (value is float f)
            return float.IsNaN(f) ? "Single.NaN" : float.IsInfinity(f) ? (f < 0 ? "Single.NegativeInfinity" : "Single.PositiveInfinity") : f.ToString("R", CultureInfo.InvariantCulture) + "F";
        if (value is decimal m)
            return m.ToString(CultureInfo.InvariantCulture) + "D";
        if (value is ulong ul)
            return ul.ToString(CultureInfo.InvariantCulture) + "UL";
        if (value is uint ui)
            return ui.ToString(CultureInfo.InvariantCulture) + "UI";
        if (value is long l)
            return l.ToString(CultureInfo.InvariantCulture) + "L";
        if (value is ushort us)
            return us.ToString(CultureInfo.InvariantCulture) + "US";
        if (value is short sh)
            return sh.ToString(CultureInfo.InvariantCulture) + "S";
        if (value is byte or sbyte or int)
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0";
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
                    var baseName = FormatType(ct.BaseType);
                    var sb = new StringBuilder(baseName);
                    if (ct.HasNullableSpecifier)
                        sb.Append('?');
                    foreach (var spec in ct.ArraySpecifiers)
                        sb.Append('(').Append(new string(',', Math.Max(0, spec.Dimensions - 1))).Append(')');
                    for (int i = 0; i < ct.PointerRank; i++)
                        sb.Insert(0, "IntPtr(").Append(')');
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
        return "[" + identifier + "]";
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
            _sb.Append("    ");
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
