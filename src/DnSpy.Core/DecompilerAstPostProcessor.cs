using System.Globalization;
using System.Text;
using ICSharpCode.Decompiler;
using ICSharpCode.Decompiler.CSharp;
using ICSharpCode.Decompiler.CSharp.OutputVisitor;
using ICSharpCode.Decompiler.CSharp.Resolver;
using ICSharpCode.Decompiler.CSharp.Syntax;
using ICSharpCode.Decompiler.Semantics;
using ICSharpCode.Decompiler.TypeSystem;

namespace DnSpy.Core;

/// <summary>
/// Applies the baseline dnSpy C# output options that ICSharpCode.Decompiler 11.3 does not
/// expose as settings. Works on the final syntax tree before it is rendered.
/// </summary>
public static class DecompilerAstPostProcessor
{
    public static void Apply(SyntaxTree tree, DecompilerPreferences preferences, DecompilerSettings settings)
    {
        ArgumentNullException.ThrowIfNull(tree);
        ArgumentNullException.ThrowIfNull(preferences);
        ArgumentNullException.ThrowIfNull(settings);

        if (!preferences.OneCustomAttributePerLine)
            MergeAttributeSections(tree);

        if (preferences.FullyQualifyAllTypes)
            QualifyTypeNames(tree, fullyQualifyAll: true);
        else if (!preferences.FullyQualifyAmbiguousTypeNames)
            QualifyTypeNames(tree, fullyQualifyAll: false);

        if (preferences.HexadecimalNumbers)
            MarkIntegralLiteralsAsHex(tree);

        if (!preferences.InsertParenthesesForReadability)
        {
            StripParentheses(tree);
            tree.AcceptVisitor(new InsertParenthesesVisitor { InsertParenthesesForReadability = false });
            GenericGrammarAmbiguityResolver.ResolveAmbiguities(tree);
        }

        if (preferences.ForceShowAllMembers)
            SanitizeIdentifiers(tree);

        if (!preferences.EmitCalliAsInvocationExpression)
            RewriteCalliInvocations(tree);

        if (preferences.AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject)
            EnsureCatchVariables(tree);

        if (preferences.RemoveNewDelegateClass)
            RemoveNewDelegateClasses(tree);

        if (preferences.MaxStringLength > 0)
            LimitStringLengths(tree, preferences.MaxStringLength);

        if (preferences.MaxArrayElements > 0)
            DecomposeLongArrayInitializers(tree, preferences.MaxArrayElements);
    }

    // ---- AlwaysGenerateExceptionVariableForCatchBlocksUnlessTypeIsObject ----
    private static void EnsureCatchVariables(SyntaxTree tree)
    {
        foreach (var clause in tree.DescendantsAndSelf.OfType<CatchClause>().ToList())
        {
            if (clause.Type is null || !string.IsNullOrEmpty(clause.VariableName))
                continue;
            var typeName = clause.Type.ToString();
            if (typeName is "object" or "Object" or "System.Object" or "dynamic")
                continue;
            clause.VariableName = "ex";
        }
    }

    // ---- RemoveNewDelegateClass ----
    private static void RemoveNewDelegateClasses(SyntaxTree tree)
    {
        foreach (var assignment in tree.DescendantsAndSelf.OfType<AssignmentExpression>().ToList())
        {
            if (assignment.Operator is not (AssignmentOperatorType.Add or AssignmentOperatorType.Subtract))
                continue;
            if (assignment.Right is not ObjectCreateExpression oc || oc.Arguments.Count != 1 || oc.Initializer is not null)
                continue;
            if (!IsDelegateType(oc.Type))
                continue;
            assignment.Right = (Expression)oc.Arguments.First().Clone();
        }
    }

    private static bool IsDelegateType(AstType type)
    {
        if (type.GetResolveResult() is TypeResolveResult resolve && resolve.Type.Kind == TypeKind.Delegate)
            return true;
        var name = type.ToString();
        return name is "Action" or "Func" or "EventHandler" or "Predicate" or "Comparison"
            || name.StartsWith("Action<", StringComparison.Ordinal)
            || name.StartsWith("Func<", StringComparison.Ordinal)
            || name.StartsWith("EventHandler<", StringComparison.Ordinal);
    }

    // ---- MaxStringLength ----
    private const string TruncatedStringMarker = "[...string is too long...]";

    private static void LimitStringLengths(SyntaxTree tree, int maxLength)
    {
        foreach (var primitive in tree.DescendantsAndSelf.OfType<PrimitiveExpression>().ToList())
        {
            if (primitive.Value is string value && value.Length > maxLength)
                primitive.Value = value[..maxLength] + TruncatedStringMarker;
        }
    }

    // ---- MaxArrayElements ----
    private static void DecomposeLongArrayInitializers(SyntaxTree tree, int maxElements)
    {
        foreach (var statement in tree.DescendantsAndSelf.OfType<VariableDeclarationStatement>().ToList())
        {
            if (statement.Variables.Count != 1)
                continue;
            var variable = statement.Variables.First();
            if (variable.Initializer is not ArrayCreateExpression arrayCreate ||
                arrayCreate.Initializer is not ArrayInitializerExpression initializer)
                continue;
            var elements = initializer.Elements.ToList();
            if (elements.Count <= maxElements)
                continue;
            if (statement.Parent is not BlockStatement block)
                continue;
            var identifier = variable.Name;
            if (string.IsNullOrWhiteSpace(identifier))
                continue;

            var sized = (ArrayCreateExpression)arrayCreate.Clone();
            sized.Initializer = null;
            sized.AdditionalArraySpecifiers.Clear();
            sized.Arguments.Clear();
            sized.Arguments.Add(new PrimitiveExpression(elements.Count));
            variable.Initializer = sized;

            Statement previous = statement;
            for (var i = 0; i < elements.Count; i++)
            {
                var target = new IndexerExpression(new IdentifierExpression(identifier), new PrimitiveExpression(i));
                var assignment = new ExpressionStatement(new AssignmentExpression(target, (Expression)elements[i].Clone()));
                block.Statements.InsertAfter(previous, assignment);
                previous = assignment;
            }
        }
    }

    // ---- EmitCalliAsInvocationExpression ----
    private static void RewriteCalliInvocations(SyntaxTree tree)
    {
        var invocations = tree.DescendantsAndSelf
            .OfType<InvocationExpression>()
            .Where(inv => GetFunctionPointerCast(inv.Target) is not null)
            .ToList();
        foreach (var invocation in invocations)
        {
            if (GetFunctionPointerCast(invocation.Target) is not { } cast)
                continue;
            var pointerType = cast.Type as FunctionPointerAstType;
            if (pointerType is null)
                continue;
            string signature = FormatFunctionPointerSignature(pointerType);
            var arguments = new List<Expression>
            {
                new PrimitiveExpression(signature),
            };
            foreach (var argument in invocation.Arguments)
                arguments.Add((Expression)argument.Clone());
            if (cast.Expression is not null)
                arguments.Add((Expression)cast.Expression.Clone());
            var replacement = new InvocationExpression(new IdentifierExpression("calli"), arguments);
            invocation.ReplaceWith(replacement);
        }
    }

    private static CastExpression? GetFunctionPointerCast(Expression target)
    {
        while (target is ParenthesizedExpression parenthesized && parenthesized.Expression is not null)
            target = parenthesized.Expression;
        return target is CastExpression { Type: FunctionPointerAstType } cast ? cast : null;
    }

    private static string FormatFunctionPointerSignature(FunctionPointerAstType type)
    {
        var returnType = type.ReturnType?.ToString() ?? "void";
        var parameters = string.Join(", ", type.Parameters.Select(p => p.Type?.ToString() ?? "object"));
        return $"{returnType}({parameters})";
    }

    public static string Render(SyntaxTree tree, DecompilerPreferences preferences, DecompilerSettings settings)
    {
        using var writer = new StringWriter(CultureInfo.InvariantCulture);
        var tokenWriter = new DecompilerTokenWriter(writer)
        {
            IndentationString = settings.CSharpFormattingOptions.IndentationString,
        };
        var outputVisitor = new CSharpOutputVisitor(tokenWriter, settings.CSharpFormattingOptions);
        tree.AcceptVisitor(outputVisitor);
        return writer.ToString();
    }

    // ---- OneCustomAttributePerLine ----

    private static void MergeAttributeSections(SyntaxTree tree)
    {
        foreach (var parent in tree.DescendantsAndSelf.OfType<AstNode>().ToList())
        {
            // Parameters and assembly/module attributes are always one per line in baseline dnSpy.
            if (parent is ParameterDeclaration || parent is SyntaxTree)
                continue;
            var sections = parent.Children.OfType<AttributeSection>().ToList();
            if (sections.Count < 2)
                continue;
            if (sections.Any(s => s.AttributeTarget is "assembly" or "module"))
                continue;

            AttributeSection? current = null;
            foreach (var section in sections)
            {
                if (current is null || !string.Equals(current.AttributeTarget ?? "", section.AttributeTarget ?? "", StringComparison.Ordinal))
                {
                    current = section;
                    continue;
                }
                foreach (var attribute in section.Attributes.ToList())
                {
                    attribute.Remove();
                    current.Attributes.Add(attribute);
                }
                section.Remove();
            }
        }
    }

    // ---- FullyQualifyAmbiguousTypeNames / FullyQualifyAllTypes ----

    private static void QualifyTypeNames(SyntaxTree tree, bool fullyQualifyAll)
    {
        tree.AcceptVisitor(new TypeNameQualifier(fullyQualifyAll));
    }

    private sealed class TypeNameQualifier : DepthFirstAstVisitor
    {
        private readonly bool _fullyQualifyAll;
        private readonly TypeSystemAstBuilder _fullBuilder;
        private readonly TypeSystemAstBuilder _keywordBuilder;

        public TypeNameQualifier(bool fullyQualifyAll)
        {
            _fullyQualifyAll = fullyQualifyAll;
            _fullBuilder = new TypeSystemAstBuilder
            {
                AddResolveResultAnnotations = true,
                AlwaysUseShortTypeNames = false,
                UseKeywordsForBuiltinTypes = true,
                UseAliases = false,
                UseSpecialConstants = false,
                NameLookupMode = NameLookupMode.Type,
            };
            _keywordBuilder = new TypeSystemAstBuilder
            {
                AddResolveResultAnnotations = true,
                AlwaysUseShortTypeNames = true,
                UseKeywordsForBuiltinTypes = true,
                UseAliases = false,
                UseSpecialConstants = false,
                NameLookupMode = NameLookupMode.Type,
            };
        }

        public override void VisitSimpleType(SimpleType simpleType)
        {
            if (!_fullyQualifyAll)
            {
                // Keep short references as-is and still visit their type arguments.
                base.VisitSimpleType(simpleType);
                return;
            }
            if (TryReplace(simpleType, simpleType.GetResolveResult() as TypeResolveResult))
                return;
            base.VisitSimpleType(simpleType);
        }

        public override void VisitMemberType(MemberType memberType)
        {
            if (TryReplace(memberType, memberType.GetResolveResult() as TypeResolveResult))
                return;
            base.VisitMemberType(memberType);
        }

        private bool TryReplace(AstType node, TypeResolveResult? resolveResult)
        {
            if (resolveResult?.Type is not { } type)
                return false;
            if (type.Kind == TypeKind.TypeParameter || type.Kind == TypeKind.Unknown)
                return false;
            if (node is PrimitiveType)
                return false;

            AstType replacement;
            if (_fullyQualifyAll)
            {
                replacement = _fullBuilder.ConvertType(type);
            }
            else
            {
                // Only namespace-qualified type names need shortening; simple names are already short.
                if (node is SimpleType)
                    return false;
                replacement = BuildShortType(type, _keywordBuilder);
            }

            CopyTrivia(node, replacement);
            node.ReplaceWith(replacement);
            return true;
        }

        private static AstType BuildShortType(IType type, TypeSystemAstBuilder keywordBuilder)
        {
            if (type.Kind == TypeKind.TypeParameter)
                return new SimpleType(type.Name);

            var definition = type.GetDefinition();
            if (definition is not null && type.DeclaringType is null && IsPrimitiveKeyword(definition))
                return keywordBuilder.ConvertType(type);

            AstType result;
            if (type.DeclaringType is not null)
            {
                result = new MemberType
                {
                    Target = BuildShortType(type.DeclaringType, keywordBuilder),
                    MemberName = type.Name,
                };
            }
            else
            {
                result = new SimpleType(type.Name);
            }
            foreach (var argument in type.TypeArguments)
                result.AddChild(BuildShortType(argument, keywordBuilder), Slots.TypeArgument);
            return result;
        }

        private static bool IsPrimitiveKeyword(ITypeDefinition definition)
        {
            var keyword = definition.KnownTypeCode switch
            {
                KnownTypeCode.Boolean => true,
                KnownTypeCode.Char => true,
                KnownTypeCode.SByte => true,
                KnownTypeCode.Byte => true,
                KnownTypeCode.Int16 => true,
                KnownTypeCode.UInt16 => true,
                KnownTypeCode.Int32 => true,
                KnownTypeCode.UInt32 => true,
                KnownTypeCode.Int64 => true,
                KnownTypeCode.UInt64 => true,
                KnownTypeCode.Single => true,
                KnownTypeCode.Double => true,
                KnownTypeCode.Decimal => true,
                KnownTypeCode.String => true,
                KnownTypeCode.Object => true,
                _ => false,
            };
            return keyword;
        }

        private static void CopyTrivia(AstNode source, AstNode target)
        {
            foreach (var trivia in source.LeadingTrivia)
                target.AddLeadingTrivia(trivia);
            foreach (var trivia in source.TrailingTrivia)
                target.AddTrailingTrivia(trivia);
        }
    }

    // ---- HexadecimalNumbers ----

    private static void MarkIntegralLiteralsAsHex(SyntaxTree tree)
    {
        foreach (var literal in tree.DescendantsAndSelf.OfType<PrimitiveExpression>())
        {
            if (literal.Value is sbyte or byte or short or ushort or int or uint or long or ulong)
                literal.Format = LiteralFormat.HexadecimalNumber;
        }
    }

    // ---- InsertParenthesesForReadability = false ----

    private static void StripParentheses(SyntaxTree tree)
    {
        var parentheses = tree.DescendantsAndSelf.OfType<ParenthesizedExpression>().ToList();
        for (var i = parentheses.Count - 1; i >= 0; i--)
        {
            var parenthesized = parentheses[i];
            if (parenthesized.Parent is null)
                continue;
            var inner = parenthesized.Expression;
            if (inner is null || ReferenceEquals(inner, parenthesized))
                continue;
            inner.Remove();
            parenthesized.ReplaceWith(inner);
        }
    }

    /// <summary>
    /// Port of ICSharpCode.Decompiler's internal GenericGrammarAmbiguityVisitor (MIT licensed) so the
    /// ambiguity parentheses can be restored after re-running InsertParenthesesVisitor.
    /// </summary>
    private sealed class GenericGrammarAmbiguityResolver : DepthFirstAstVisitor<bool>
    {
        private int _genericNestingLevel;
        private bool _ambiguityFound;

        public static void ResolveAmbiguities(AstNode rootNode)
        {
            foreach (var expression in rootNode.Descendants.OfType<BinaryOperatorExpression>())
            {
                if (CausesAmbiguityWithGenerics(expression))
                    expression.ReplaceWith((Expression n) => new ParenthesizedExpression(n));
            }
        }

        private static bool CausesAmbiguityWithGenerics(BinaryOperatorExpression expression)
        {
            if (expression.Operator != BinaryOperatorType.LessThan)
                return false;
            var visitor = new GenericGrammarAmbiguityResolver { _genericNestingLevel = 1 };
            for (AstNode? node = expression.Right; node is not null; node = node.GetNextNode())
            {
                if (node.AcceptVisitor(visitor))
                    return visitor._ambiguityFound;
            }
            return false;
        }

        protected override bool VisitChildren(AstNode node) => true;

        public override bool VisitBinaryOperatorExpression(BinaryOperatorExpression expression)
        {
            if (expression.Left?.AcceptVisitor(this) == true)
                return true;
            switch (expression.Operator)
            {
                case BinaryOperatorType.LessThan:
                    _genericNestingLevel++;
                    break;
                case BinaryOperatorType.GreaterThan:
                    _genericNestingLevel--;
                    break;
                case BinaryOperatorType.ShiftRight:
                    if (_genericNestingLevel < 2)
                        return true;
                    _genericNestingLevel -= 2;
                    break;
                case BinaryOperatorType.UnsignedShiftRight:
                    if (_genericNestingLevel < 3)
                        return true;
                    _genericNestingLevel -= 3;
                    break;
                default:
                    return true;
            }
            if (_genericNestingLevel == 0)
            {
                _ambiguityFound = expression.Right is ParenthesizedExpression;
                return true;
            }
            return expression.Right?.AcceptVisitor(this) == true;
        }

        public override bool VisitIdentifierExpression(IdentifierExpression expression) => false;

        public override bool VisitTypeReferenceExpression(TypeReferenceExpression expression) => false;

        public override bool VisitMemberReferenceExpression(MemberReferenceExpression expression) =>
            expression.Target.AcceptVisitor(this);
    }

    // ---- ForceShowAllMembers identifier sanitization ----

    private static void SanitizeIdentifiers(SyntaxTree tree)
    {
        foreach (var identifier in tree.DescendantsAndSelf.OfType<Identifier>())
        {
            var name = identifier.Name;
            if (string.IsNullOrEmpty(name))
                continue;
            var sanitized = MakeValidIdentifier(name);
            if (!string.Equals(sanitized, name, StringComparison.Ordinal))
                identifier.Name = sanitized;
        }
    }

    private static string MakeValidIdentifier(string name)
    {
        if (IsValidIdentifier(name))
            return name;
        var builder = new StringBuilder(name.Length + 8);
        foreach (var c in name)
        {
            if (IsValidIdentifierChar(c))
                builder.Append(c);
            else
            {
                builder.Append('_');
                builder.Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
            }
        }
        var result = builder.ToString();
        if (result.Length > 0 && char.IsDigit(result[0]))
            result = "_" + result;
        return result;
    }

    private static bool IsValidIdentifier(string name)
    {
        if (name.Length == 0 || !IsValidIdentifierStart(name[0]))
            return false;
        for (var i = 1; i < name.Length; i++)
        {
            if (!IsValidIdentifierChar(name[i]))
                return false;
        }
        return true;
    }

    private static bool IsValidIdentifierStart(char c) =>
        c == '_' || char.IsLetter(c) || (c < 128 && (char.IsUpper(c) || char.IsLower(c)));

    private static bool IsValidIdentifierChar(char c) =>
        c == '_' || char.IsLetterOrDigit(c) || (c < 128 && (char.IsUpper(c) || char.IsLower(c)));
}

/// <summary>
/// Renders C# with baseline-style safe hexadecimal integer formatting (values &lt;= 9 stay
/// decimal, negative values print as <c>-0x...</c>, and suffixes match the literal type).
/// </summary>
internal sealed class DecompilerTokenWriter : TextWriterTokenWriter
{
    public DecompilerTokenWriter(TextWriter writer) : base(writer)
    {
    }

    public override void WritePrimitiveValue(object? value, LiteralFormat format = LiteralFormat.None)
    {
        if (format == LiteralFormat.HexadecimalNumber && TryFormatHex(value, out var text))
        {
            WriteToken(text);
            return;
        }
        base.WritePrimitiveValue(value, format);
    }

    private static bool TryFormatHex(object? value, out string text)
    {
        switch (value)
        {
            case sbyte v:
                text = FormatSigned(v < 0, v < 0 ? unchecked((byte)(-v)) : (ulong)v, "");
                return true;
            case byte v:
                text = FormatUnsigned(v, "");
                return true;
            case short v:
                text = FormatSigned(v < 0, v < 0 ? unchecked((ushort)(-v)) : (ulong)v, "");
                return true;
            case ushort v:
                text = FormatUnsigned(v, "");
                return true;
            case int v:
                text = FormatSigned(v < 0, v < 0 ? unchecked((uint)(-v)) : (ulong)v, "");
                return true;
            case uint v:
                text = FormatUnsigned(v, "U");
                return true;
            case long v:
                text = FormatSigned(v < 0, v < 0 ? unchecked((ulong)(-v)) : (ulong)v, "L");
                return true;
            case ulong v:
                text = FormatUnsigned(v, "UL");
                return true;
            default:
                text = "";
                return false;
        }
    }

    private static string FormatSigned(bool negative, ulong magnitude, string suffix) =>
        FormatMagnitude(magnitude, negative, suffix);

    private static string FormatUnsigned(ulong magnitude, string suffix) =>
        FormatMagnitude(magnitude, false, suffix);

    private static string FormatMagnitude(ulong magnitude, bool negative, string suffix)
    {
        if (magnitude <= 9)
            return (negative ? "-" : "") + magnitude.ToString(CultureInfo.InvariantCulture) + suffix;
        var digits = magnitude.ToString("X", CultureInfo.InvariantCulture);
        return (negative ? "-0x" : "0x") + digits + suffix;
    }
}
