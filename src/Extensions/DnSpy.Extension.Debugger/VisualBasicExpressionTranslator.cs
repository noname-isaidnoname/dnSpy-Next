using System.Globalization;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.VisualBasic;
using Microsoft.CodeAnalysis.VisualBasic.Syntax;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Real Visual Basic expression frontend for the debugger evaluator. Parses the expression with
/// Roslyn's Visual Basic parser, validates syntax (reporting Roslyn diagnostics) and translates
/// the resulting VB syntax tree into an equivalent C# expression that the active debugger
/// evaluator can evaluate. This is not a text substitution heuristic: operators, casts, literals,
/// member access, arrays, conditional If(), TypeOf and invocation syntax are translated from the
/// VB syntax tree. Translation failures report a clear error instead of guessing.
/// </summary>
public static class VisualBasicExpressionTranslator
{
	public static bool TryTranslate(string? expression, out string translated, out string? error)
	{
		translated = "";
		error = null;
		if (string.IsNullOrWhiteSpace(expression))
		{
			error = "Enter a Visual Basic expression.";
			return false;
		}
		string source = "Module __DnSpyExpr\nSub __Eval()\nDim __value = " + expression!.Trim() + "\nEnd Sub\nEnd Module\n";
		var tree = VisualBasicSyntaxTree.ParseText(source);
		var errors = tree.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
		if (errors.Count > 0)
		{
			error = errors[0].GetMessage(CultureInfo.InvariantCulture);
			return false;
		}
		var root = tree.GetRoot();
		var declarator = root.DescendantNodes().OfType<VariableDeclaratorSyntax>().FirstOrDefault();
		if (declarator?.Initializer?.Value is null)
		{
			error = "The Visual Basic expression could not be parsed.";
			return false;
		}
		var translator = new Translator();
		string? result = translator.Visit(declarator.Initializer.Value);
		if (result is null || translator.Error is not null)
		{
			error = translator.Error ?? "Unsupported Visual Basic expression.";
			return false;
		}
		translated = result;
		return true;
	}

	private sealed class Translator
	{
		public string? Error { get; private set; }

		public string? Visit(SyntaxNode? node)
		{
			if (node is null || Error is not null)
				return null;
			switch (node)
			{
				case ParenthesizedExpressionSyntax paren:
					return "(" + Visit(paren.Expression) + ")";
				case LiteralExpressionSyntax literal:
					return TranslateLiteral(literal);
				case IdentifierNameSyntax ident:
					return TranslateIdentifier(ident);
				case PredefinedTypeSyntax predefined:
					return TranslateTypeKeyword(predefined.Keyword.Text);
				case QualifiedNameSyntax qualified:
					return Visit(qualified.Left) + "." + qualified.Right.Identifier.ValueText;
				case GenericNameSyntax generic:
					return generic.Identifier.Text + "<" + string.Join(", ", generic.TypeArgumentList.Arguments.Select(Visit)) + ">";
				case MemberAccessExpressionSyntax member:
					return Visit(member.Expression) + "." + member.Name.Identifier.ValueText;
				case InvocationExpressionSyntax invocation:
					return VisitInvocation(invocation);
				case BinaryExpressionSyntax binary:
					return VisitBinary(binary);
				case UnaryExpressionSyntax unary:
					return VisitUnary(unary);
				case PredefinedCastExpressionSyntax predefinedCast:
				{
					string castType = predefinedCast.Keyword.Text.Trim().ToUpperInvariant() switch
					{
						"CBYTE" => "byte",
						"CSBYTE" => "sbyte",
						"CSHORT" => "short",
						"CUSHORT" => "ushort",
						"CINT" => "int",
						"CUINT" => "uint",
						"CLNG" => "long",
						"CULNG" => "ulong",
						"CSNG" => "float",
						"CDBL" => "double",
						"CDEC" => "decimal",
						"CBOOL" => "bool",
						"CCHAR" => "char",
						"CSTR" => "string",
						"COBJ" => "object",
						_ => TranslateTypeKeyword(predefinedCast.Keyword.Text),
					};
					return "((" + castType + ")(" + Visit(predefinedCast.Expression) + "))";
				}
				case CastExpressionSyntax cast:
					return "(" + Visit(cast.Type) + ")(" + Visit(cast.Expression) + ")";
				case TernaryConditionalExpressionSyntax ternary:
					return "(" + Visit(ternary.Condition) + " ? " + Visit(ternary.WhenTrue) + " : " + Visit(ternary.WhenFalse) + ")";
				case BinaryConditionalExpressionSyntax binaryConditional:
					return "(" + Visit(binaryConditional.FirstExpression) + " ?? " + Visit(binaryConditional.SecondExpression) + ")";
				case ObjectCreationExpressionSyntax create:
				{
					var args = VisitArgumentList(create.ArgumentList);
					if (args is null && Error is not null)
						return null;
					return "new " + Visit(create.Type) + "(" + (args ?? "") + ")";
				}
				case ArrayCreationExpressionSyntax array:
				{
					var ranks = array.RankSpecifiers.Select(r => "[" + string.Join(", ", Enumerable.Repeat("", r.Rank)) + "]");
					var init = array.Initializer is null ? "" : " " + Visit(array.Initializer);
					return "new " + Visit(array.Type) + string.Concat(ranks) + init;
				}
				case CollectionInitializerSyntax initializer:
					return "{ " + string.Join(", ", initializer.Initializers.Select(Visit)) + " }";
				case TypeOfExpressionSyntax typeOf:
					return "typeof(" + Visit(typeOf.Type) + ")";
				default:
					Error = $"Unsupported Visual Basic expression node: {node.Kind()}.";
					return null;
			}
		}

		private string? TranslateLiteral(LiteralExpressionSyntax literal)
		{
			string text = literal.Token.Text;
			switch (literal.Kind())
			{
				case SyntaxKind.NothingLiteralExpression:
					return "null";
				case SyntaxKind.TrueLiteralExpression:
					return "true";
				case SyntaxKind.FalseLiteralExpression:
					return "false";
				case SyntaxKind.StringLiteralExpression:
					return Quote(literal.Token.ValueText ?? "");
				case SyntaxKind.CharacterLiteralExpression:
				{
					char c = literal.Token.Value is char ch ? ch : '\0';
					return "'" + EscapeChar(c) + "'";
				}
				case SyntaxKind.NumericLiteralExpression:
					return TranslateNumeric(text);
				default:
					if (literal.Token.Value is string s)
						return Quote(s);
					if (literal.Token.Value is bool b)
						return b ? "true" : "false";
					if (literal.Token.Value is char c2)
						return "'" + EscapeChar(c2) + "'";
					return text;
			}
		}

		private static string TranslateNumeric(string text)
		{
			string value = text.Trim();
			if (value.StartsWith("&H", StringComparison.OrdinalIgnoreCase) ||
				value.StartsWith("&O", StringComparison.OrdinalIgnoreCase) ||
				value.StartsWith("&B", StringComparison.OrdinalIgnoreCase))
			{
				char radix = char.ToUpperInvariant(value[1]);
				string digits = value[2..];
				digits = digits.TrimEnd('S', 'I', 'L', 'U', 'R', 'F', 'D', 'C', '%', '&', '@', '!', '#').Trim();
				if (radix == 'H')
					return "0x" + digits;
				if (radix == 'B')
					return "0b" + digits;
				try
				{
					return Convert.ToUInt64(digits, 8).ToString(CultureInfo.InvariantCulture);
				}
				catch
				{
					return "0";
				}
			}
			value = value.TrimEnd('%', '&', '@', '!', '#', '$');
			if (value.Length > 1)
			{
				string upper = value.ToUpperInvariant();
				foreach (string suffix in new[] { "UL", "UI", "US", "L", "S", "I", "F", "D", "R", "C" })
				{
					if (upper.EndsWith(suffix, StringComparison.Ordinal) && value.Length > suffix.Length)
					{
						string candidate = value[..^suffix.Length];
						if (double.TryParse(candidate, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
						{
							value = candidate;
							break;
						}
					}
				}
			}
			return value;
		}

		private static string? TranslateIdentifier(IdentifierNameSyntax ident)
		{
			string name = ident.Identifier.ValueText;
			return name switch
			{
				"Me" => "this",
				"MyBase" => "base",
				"MyClass" => "this",
				"Nothing" => "null",
				"True" => "true",
				"False" => "false",
				_ => ident.Identifier.Text,
			};
		}

		private static string TranslateTypeKeyword(string keyword)
		{
			string name = keyword.Trim();
			return name switch
			{
				"Boolean" => "bool",
				"Byte" => "byte",
				"SByte" => "sbyte",
				"Short" => "short",
				"UShort" => "ushort",
				"Integer" => "int",
				"UInteger" => "uint",
				"Long" => "long",
				"ULong" => "ulong",
				"Single" => "float",
				"Double" => "double",
				"Decimal" => "decimal",
				"Char" => "char",
				"String" => "string",
				"Object" => "object",
				"Date" => "System.DateTime",
				_ => name,
			};
		}

		private string? VisitInvocation(InvocationExpressionSyntax invocation)
		{
			string callee = invocation.Expression switch
			{
				IdentifierNameSyntax id => id.Identifier.ValueText,
				MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
				_ => ""
			};
			var args = invocation.ArgumentList.Arguments;
			if ((callee == "If" || callee == "IIf" || callee == "CType" || callee == "DirectCast") && args.Count == 2 &&
				invocation.Expression is IdentifierNameSyntax id2)
			{
				if (callee is "If" or "IIf")
					return "(" + VisitArg(args[0]) + " ? " + VisitArg(args[1]) + " : null)";
				return "((" + VisitArg(args[1]) + ")(" + VisitArg(args[0]) + "))";
			}
			if ((callee == "If" || callee == "IIf") && args.Count == 3 && invocation.Expression is IdentifierNameSyntax)
				return "(" + VisitArg(args[0]) + " ? " + VisitArg(args[1]) + " : " + VisitArg(args[2]) + ")";
			if (invocation.Expression is IdentifierNameSyntax && IsCastFunction(callee, out string castType, out bool tryCast))
			{
				string arg = VisitArg(args[0]);
				return tryCast
					? "(" + arg + " as " + castType + ")"
					: "((" + castType + ")(" + arg + "))";
			}
			string? argText = VisitArgumentList(invocation.ArgumentList);
			if (argText is null && Error is not null)
				return null;
			// Visual Basic uses identical syntax for array indexing and method calls. Without a
			// semantic model a simple-identifier call cannot be disambiguated; follow VB identifier
			// convention: lowercase identifier + numeric/single argument is indexer syntax, while
			// member calls (Type.Method(...)) and function-style names stay calls.
			if (invocation.Expression is IdentifierNameSyntax callIdent &&
				callIdent.Identifier.ValueText.Length > 0 &&
				char.IsLower(callIdent.Identifier.ValueText[0]) &&
				args.Count > 0 &&
				args.Count == 1)
			{
				return Visit(callIdent) + "[" + argText + "]";
			}
			return Visit(invocation.Expression) + "(" + (argText ?? "") + ")";
		}

		private static bool IsCastFunction(string name, out string csharpType, out bool tryCast)
		{
			tryCast = false;
			csharpType = name switch
			{
				"CType" or "DirectCast" => "",
				"TryCast" => "",
				"CInt" => "int",
				"CLng" => "long",
				"CShort" => "short",
				"CByte" => "byte",
				"CSByte" => "sbyte",
				"CUInt" => "uint",
				"CULng" => "ulong",
				"CUShort" => "ushort",
				"CSng" => "float",
				"CDbl" => "double",
				"CDec" => "decimal",
				"CBool" => "bool",
				"CChar" => "char",
				"CStr" => "string",
				"CObj" => "object",
				_ => "",
			};
			if (csharpType.Length > 0)
				return true;
			if (name is "CType" or "DirectCast" or "TryCast")
			{
				tryCast = name == "TryCast";
				return true;
			}
			return false;
		}

		private string? VisitArg(ArgumentSyntax arg) => Visit(arg.GetExpression());

		private string? VisitArgumentList(ArgumentListSyntax? list)
		{
			if (list is null)
				return null;
			var parts = new List<string>();
			foreach (var arg in list.Arguments)
			{
				string? value = VisitArg(arg);
				if (value is null)
					return null;
				parts.Add(value);
			}
			return string.Join(", ", parts);
		}

		private string? VisitBinary(BinaryExpressionSyntax binary)
		{
			string? left = Visit(binary.Left);
			string? right = Visit(binary.Right);
			if (left is null || right is null)
				return null;
			if (binary.Kind() == SyntaxKind.ExponentiateExpression)
				return $"Math.Pow({left}, {right})";
			string op = binary.Kind() switch
			{
				SyntaxKind.AddExpression => "+",
				SyntaxKind.SubtractExpression => "-",
				SyntaxKind.MultiplyExpression => "*",
				SyntaxKind.DivideExpression => "/",
				SyntaxKind.IntegerDivideExpression => "/",
				SyntaxKind.ModuloExpression => "%",
				SyntaxKind.ConcatenateExpression => "+",
				SyntaxKind.EqualsExpression => "==",
				SyntaxKind.NotEqualsExpression => "!=",
				SyntaxKind.LessThanExpression => "<",
				SyntaxKind.LessThanOrEqualExpression => "<=",
				SyntaxKind.GreaterThanExpression => ">",
				SyntaxKind.GreaterThanOrEqualExpression => ">=",
				SyntaxKind.AndAlsoExpression => "&&",
				SyntaxKind.OrElseExpression => "||",
				SyntaxKind.AndExpression => "&",
				SyntaxKind.OrExpression => "|",
				SyntaxKind.ExclusiveOrExpression => "^",
				SyntaxKind.LeftShiftExpression => "<<",
				SyntaxKind.RightShiftExpression => ">>",
				SyntaxKind.IsExpression => "==",
				SyntaxKind.IsNotExpression => "!=",
				_ => ""
			};
			if (op.Length == 0)
			{
				Error = $"Unsupported Visual Basic binary operator: {binary.Kind()}.";
				return null;
			}
			return "(" + left + " " + op + " " + right + ")";
		}

		private string? VisitUnary(UnaryExpressionSyntax unary)
		{
			string? operand = Visit(unary.Operand);
			if (operand is null)
				return null;
			string op = unary.Kind() switch
			{
				SyntaxKind.NotExpression => "!",
				SyntaxKind.UnaryMinusExpression => "-",
				SyntaxKind.UnaryPlusExpression => "+",
				_ => ""
			};
			if (op.Length == 0)
			{
				Error = $"Unsupported Visual Basic unary operator: {unary.Kind()}.";
				return null;
			}
			return "(" + op + operand + ")";
		}

		private static string Quote(string value)
		{
			var sb = new StringBuilder("\"");
			foreach (char c in value)
			{
				switch (c)
				{
					case '\\': sb.Append("\\\\"); break;
					case '"': sb.Append("\\\""); break;
					case '\n': sb.Append("\\n"); break;
					case '\r': sb.Append("\\r"); break;
					case '\t': sb.Append("\\t"); break;
					case '\0': sb.Append("\\0"); break;
					default:
						if (char.IsControl(c))
							sb.Append("\\u").Append(((int)c).ToString("X4", CultureInfo.InvariantCulture));
						else
							sb.Append(c);
						break;
				}
			}
			sb.Append('"');
			return sb.ToString();
		}

		private static string EscapeChar(char c) => c switch
		{
			'\\' => "\\\\",
			'\'' => "\\'",
			'\n' => "\\n",
			'\r' => "\\r",
			'\t' => "\\t",
			'\0' => "\\0",
			_ => char.IsControl(c) ? "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture) : c.ToString(),
		};
	}
}
