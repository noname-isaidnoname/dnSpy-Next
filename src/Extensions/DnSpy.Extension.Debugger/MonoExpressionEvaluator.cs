using System.Globalization;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Mono.Debugger.Soft;
using Thread = Mono.Debugger.Soft.ThreadMirror;

namespace DnSpy.Extension.Debugger;

/// <summary>
/// Expression evaluator over Mono soft-debugger values. Parses a C# expression with Roslyn and
/// evaluates literals, identifiers (locals/arguments/this), field/property access, method
/// invocation (including ToString), casts, unary/binary operators and conditional expressions
/// against the stopped Mono stack frame. VB expressions are translated to C# first by
/// <see cref="VisualBasicExpressionTranslator"/>.
/// </summary>
internal sealed class MonoExpressionEvaluator
{
	private readonly VirtualMachine? _vm;
	private readonly ThreadMirror? _thread;
	private readonly bool _allowPropertyEval;
	private readonly bool _useStringConversion;
	private readonly Func<Value, string> _format;
	private readonly Func<Value, string> _typeName;
	private readonly Func<string, Value?> _lookupVariable;

	public MonoExpressionEvaluator(VirtualMachine? vm, ThreadMirror? thread, bool allowPropertyEval, bool useStringConversion,
		Func<Value, string> format, Func<Value, string> typeName, Func<string, Value?> lookupVariable)
	{
		_vm = vm;
		_thread = thread;
		_allowPropertyEval = allowPropertyEval;
		_useStringConversion = useStringConversion;
		_format = format;
		_typeName = typeName;
		_lookupVariable = lookupVariable;
	}

	public DebugEvaluateResult Evaluate(string expression)
	{
		if (string.IsNullOrWhiteSpace(expression))
			return new DebugEvaluateResult(false, null, null, 0, "An expression is required.");
		var parsed = SyntaxFactory.ParseExpression(expression);
		if (parsed.ContainsDiagnostics)
		{
			var diag = parsed.GetDiagnostics().FirstOrDefault(d => d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error);
			return new DebugEvaluateResult(false, null, null, 0, diag?.GetMessage(CultureInfo.InvariantCulture) ?? "Invalid expression.");
		}
		try
		{
			var result = Eval(parsed);
			if (result.IsNull && result.Value is null && !result.HasValue)
				return new DebugEvaluateResult(false, null, null, 0, "The expression could not be evaluated.");
			return result.ToResult(_format, _typeName, 0);
		}
		catch (Exception ex)
		{
			return new DebugEvaluateResult(false, null, null, 0, ex.Message);
		}
	}

	public Value? ParseLiteral(string value)
	{
		try
		{
			var parsed = SyntaxFactory.ParseExpression(value);
			if (parsed.ContainsDiagnostics || parsed is not LiteralExpressionSyntax && parsed is not PrefixUnaryExpressionSyntax)
				return null;
			var result = Eval(parsed);
			if (_vm is null)
				return result.Value;
			if (result.IsNull && result.Value is null)
				return new PrimitiveValue(_vm, ElementType.I4, null);
			if (result.Value is PrimitiveValue pv)
			{
				object? raw = pv.VirtualMachine is null ? pv.Value : pv.Value;
				ElementType elementType = raw switch
				{
					bool => ElementType.Boolean,
					char => ElementType.Char,
					sbyte => ElementType.I1,
					byte => ElementType.U1,
					short => ElementType.I2,
					ushort => ElementType.U2,
					int => ElementType.I4,
					uint => ElementType.U4,
					long => ElementType.I8,
					ulong => ElementType.U8,
					float => ElementType.R4,
					double => ElementType.R8,
					string => ElementType.String,
					_ => ElementType.I4,
				};
				return new PrimitiveValue(_vm, elementType, raw!);
			}
			return result.Value;
		}
		catch
		{
			return null;
		}
	}

	private EvalResult Eval(ExpressionSyntax expr)
	{
		switch (expr)
		{
			case ParenthesizedExpressionSyntax paren:
				return Eval(paren.Expression);
			case LiteralExpressionSyntax literal:
				return EvalLiteral(literal);
			case IdentifierNameSyntax ident:
				return EvalIdentifier(ident.Identifier.ValueText);
			case MemberAccessExpressionSyntax member:
				return EvalMember(member);
			case InvocationExpressionSyntax invocation:
				return EvalInvocation(invocation);
			case ElementAccessExpressionSyntax elementAccess:
				return EvalElementAccess(elementAccess);
			case BinaryExpressionSyntax binary:
				return EvalBinary(binary);
			case PrefixUnaryExpressionSyntax unary:
				return EvalUnary(unary);
			case CastExpressionSyntax cast:
				return EvalCast(cast);
			case ConditionalExpressionSyntax conditional:
			{
				var cond = Eval(conditional.Condition);
				bool truthy = ToBool(cond);
				return truthy ? Eval(conditional.WhenTrue) : Eval(conditional.WhenFalse);
			}
			case ThisExpressionSyntax:
			{
				var value = _lookupVariable("this");
				return value is null ? EvalResult.Null : EvalResult.FromValue(value, _typeName(value));
			}
			default:
				throw new InvalidOperationException($"Unsupported expression node: {expr.Kind()}.");
		}
	}

	private EvalResult EvalLiteral(LiteralExpressionSyntax literal)
	{
		if (literal.IsKind(SyntaxKind.NullLiteralExpression))
			return EvalResult.Null;
		object? value = literal.Token.Value;
		if (literal.IsKind(SyntaxKind.NullLiteralExpression))
			return EvalResult.Null;
		if (value is bool b)
			return EvalResult.FromPrimitive(b, "bool");
		if (value is string s)
			return EvalResult.FromPrimitive(s, "string");
		if (value is char c)
			return EvalResult.FromPrimitive(c, "char");
		if (value is double d)
			return EvalResult.FromPrimitive(d, "double");
		if (value is float f)
			return EvalResult.FromPrimitive(f, "float");
		if (value is decimal m)
			return EvalResult.FromPrimitive(m, "decimal");
		if (value is int i)
			return EvalResult.FromPrimitive(i, "int");
		if (value is uint ui)
			return EvalResult.FromPrimitive(ui, "uint");
		if (value is long l)
			return EvalResult.FromPrimitive(l, "long");
		if (value is ulong ul)
			return EvalResult.FromPrimitive(ul, "ulong");
		if (value is short sh)
			return EvalResult.FromPrimitive(sh, "short");
		if (value is ushort ush)
			return EvalResult.FromPrimitive(ush, "ushort");
		if (value is byte by)
			return EvalResult.FromPrimitive(by, "byte");
		if (value is sbyte sb)
			return EvalResult.FromPrimitive(sb, "sbyte");
		return EvalResult.FromPrimitive(value ?? "", literal.Token.ValueText);
	}

	private EvalResult EvalIdentifier(string name)
	{
		var value = _lookupVariable(name);
		if (value is not null)
			return EvalResult.FromValue(value, _typeName(value));
		// Static type access (e.g. MyClass.Field or System.Environment.NewLine).
		if (TryFindType(name, out var type) && type is not null)
			return EvalResult.FromStaticType(type, name);
		throw new InvalidOperationException($"Unknown identifier '{name}'.");
	}

	private bool TryFindType(string name, out TypeMirror? type)
	{
		type = null;
		var vm = _vm;
		if (vm is null)
			return false;
		try
		{
			var types = vm.GetTypes(name, true);
			if (types is not null && types.Count > 0)
			{
				type = types[0];
				return true;
			}
			// Try replacing '.' with '+' for nested types.
			types = vm.GetTypes(name.Replace('.', '+'), true);
			if (types is not null && types.Count > 0)
			{
				type = types[0];
				return true;
			}
		}
		catch
		{
		}
		return false;
	}

	private EvalResult EvalMember(MemberAccessExpressionSyntax member)
	{
		string name = member.Name.Identifier.ValueText;
		// Try type qualified name first when left is a dotted name (e.g. System.Math).
		if (member.Expression is NameSyntax nameSyntax && TryGetDottedName(nameSyntax, out string fullName))
		{
			if (TryFindType(fullName + "." + name, out var fullType) && fullType is not null)
				return EvalResult.FromStaticType(fullType, fullName + "." + name);
		}
		var left = Eval(member.Expression);
		if (left.StaticType is not null)
			return GetStaticMember(left.StaticType, name);
		if (left.Value is null)
			throw new InvalidOperationException($"Cannot access member '{name}' on null.");
		return GetInstanceMember(left.Value, name, left.TypeName);
	}

	private EvalResult GetStaticMember(TypeMirror type, string name)
	{
		for (var t = type; t is not null; t = t.BaseType)
		{
			try
			{
				var field = t.GetFields().FirstOrDefault(f => string.Equals(f.Name, name, StringComparison.Ordinal));
				if (field is not null)
				{
					Value value;
					try { value = t.GetValue(field); }
					catch { value = _thread is { } th ? t.GetValue(field, th) : throw new InvalidOperationException("No stopped thread is available."); }
					return EvalResult.FromValue(value, field.FieldType?.Name ?? _typeName(value));
				}
				if (_allowPropertyEval)
				{
					var prop = t.GetProperties().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
					var getter = prop?.GetGetMethod(true);
					if (prop is not null && getter is not null)
					{
						var result = InvokeMethod(null, type, getter, Array.Empty<Value>());
						return result is null ? EvalResult.Null : EvalResult.FromValue(result, prop.PropertyType?.Name ?? _typeName(result));
					}
				}
				var method = t.GetMethods().FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.Ordinal) && m.GetParameters().Length == 0 && m.IsStatic);
				if (method is not null)
				{
					var result = InvokeMethod(null, type, method, Array.Empty<Value>());
					return result is null ? EvalResult.Null : EvalResult.FromValue(result, method.ReturnType?.Name ?? _typeName(result));
				}
			}
			catch (Exception ex) when (ex is not InvalidOperationException)
			{
				throw new InvalidOperationException($"Could not access static member '{name}': {ex.Message}", ex);
			}
		}
		throw new InvalidOperationException($"Static member '{name}' was not found on type '{type.FullName}'.");
	}

	private EvalResult GetInstanceMember(Value target, string name, string? typeName)
	{
		if (target is StringMirror sm)
		{
			if (name == "Length")
				return EvalResult.FromPrimitive(sm.Length, "int");
			if (name is "ToUpper" or "ToLower" or "Trim" or "ToString")
			{
				var method = sm.Type?.GetMethods().FirstOrDefault(m => m.Name == name && m.GetParameters().Length == 0);
				if (method is not null)
				{
					var result = InvokeMethod(target, sm.Type!, method, Array.Empty<Value>());
					return result is null ? EvalResult.Null : EvalResult.FromValue(result, method.ReturnType?.Name ?? _typeName(result));
				}
			}
		}
		if (target is ArrayMirror arr)
		{
			if (name == "Length")
				return EvalResult.FromPrimitive(arr.Length, "int");
			if (name == "LongLength")
				return EvalResult.FromPrimitive((long)arr.Length, "long");
		}
		if (target is StructMirror structMirror)
		{
			var fields = structMirror.Type?.GetFields() ?? Array.Empty<FieldInfoMirror>();
			int index = Array.FindIndex(fields, f => string.Equals(f.Name, name, StringComparison.Ordinal));
			if (index >= 0 && index < structMirror.Fields.Length)
				return EvalResult.FromValue(structMirror.Fields[index], fields[index].FieldType?.Name ?? _typeName(structMirror.Fields[index]));
		}
		TypeMirror? type = target switch
		{
			EnumMirror em => em.Type,
			ArrayMirror ar => ar.Type,
			StructMirror sm2 => sm2.Type,
			ObjectMirror om => om.Type,
			PointerValue pv => pv.Type,
			_ => null,
		};
		for (var t = type; t is not null; t = t.BaseType)
		{
			var field = t.GetFields().FirstOrDefault(f => !f.IsStatic && string.Equals(f.Name, name, StringComparison.Ordinal));
			if (field is not null)
			{
				Value value = target switch
				{
					ObjectMirror om => om.GetValue(field),
					StructMirror sm3 => sm3[field.Name ?? ""],
					_ => throw new InvalidOperationException($"Member '{name}' is not readable on {_typeName(target)}.")
				};
				return EvalResult.FromValue(value, field.FieldType?.Name ?? _typeName(value));
			}
			if (_allowPropertyEval)
			{
				var prop = t.GetProperties().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.Ordinal));
				var getter = prop?.GetGetMethod(true);
				if (prop is not null && getter is not null)
				{
					var result = InvokeMethod(target, t, getter, Array.Empty<Value>());
					return result is null ? EvalResult.Null : EvalResult.FromValue(result, prop.PropertyType?.Name ?? _typeName(result));
				}
			}
			var method = t.GetMethods().FirstOrDefault(m => !m.IsStatic && string.Equals(m.Name, name, StringComparison.Ordinal) &&
				m.GetParameters().Length == 0 && !m.IsSpecialName);
			if (method is not null)
			{
				var result = InvokeMethod(target, t, method, Array.Empty<Value>());
				return result is null ? EvalResult.Null : EvalResult.FromValue(result, method.ReturnType?.Name ?? _typeName(result));
			}
		}
		throw new InvalidOperationException($"Member '{name}' was not found on value of type '{typeName ?? "object"}'.");
	}

	private EvalResult EvalElementAccess(ElementAccessExpressionSyntax elementAccess)
	{
		var target = Eval(elementAccess.Expression);
		if (target.Value is null)
			throw new InvalidOperationException("Cannot index a null value.");
		var indices = new List<int>();
		foreach (var argument in elementAccess.ArgumentList.Arguments)
		{
			var indexValue = Eval(argument.Expression);
			object? raw = indexValue.Value is PrimitiveValue pv ? pv.Value : indexValue.Value;
			if (raw is null)
				throw new InvalidOperationException("Array index cannot be null.");
			try
			{
				indices.Add(Convert.ToInt32(raw, CultureInfo.InvariantCulture));
			}
			catch (Exception ex) when (ex is InvalidCastException or FormatException or OverflowException)
			{
				throw new InvalidOperationException("Array index must be an integer.", ex);
			}
		}
		if (target.Value is ArrayMirror array)
		{
			try
			{
				Value value = array.GetValue(indices.ToArray());
				return EvalResult.FromValue(value, _typeName(value));
			}
			catch (Exception ex) when (ex is IndexOutOfRangeException or ArgumentException)
			{
				throw new InvalidOperationException("Array index is out of range: " + ex.Message, ex);
			}
		}
		if (target.Value is StringMirror str && indices.Count == 1)
		{
			string text = str.Value ?? "";
			int index = indices[0];
			if (index < 0 || index >= text.Length)
				throw new InvalidOperationException("String index is out of range.");
			return EvalResult.FromPrimitive(text[index], "char");
		}
		throw new InvalidOperationException($"Cannot index a value of type '{target.TypeName ?? "unknown"}'.");
	}

	private EvalResult EvalInvocation(InvocationExpressionSyntax invocation)
	{
		if (invocation.Expression is MemberAccessExpressionSyntax member)
		{
			string methodName = member.Name.Identifier.ValueText;
			// Type-qualified invocation (e.g. System.Math.Abs(1)).
			if (member.Expression is NameSyntax nameSyntax && TryGetDottedName(nameSyntax, out string typeName) &&
				TryFindType(typeName, out var staticType) && staticType is not null)
			{
				return InvokeNamedMethod(null, staticType, methodName, invocation.ArgumentList);
			}
			var left = Eval(member.Expression);
			if (left.StaticType is not null)
				return InvokeNamedMethod(null, left.StaticType, methodName, invocation.ArgumentList);
			if (left.Value is null)
				throw new InvalidOperationException($"Cannot call '{methodName}' on null.");
			TypeMirror? type = left.Value switch
			{
				EnumMirror em => em.Type,
				ArrayMirror ar => ar.Type,
				StructMirror st => st.Type,
				ObjectMirror om => om.Type,
				_ => null,
			};
			if (left.Value is StringMirror && methodName == "ToString")
				return EvalResult.FromPrimitive(left.Value is StringMirror sm2 ? sm2.Value : _format(left.Value), "string");
			if (type is null)
				throw new InvalidOperationException($"Cannot invoke '{methodName}' on value of type '{left.TypeName}'.");
			return InvokeNamedMethod(left.Value, type, methodName, invocation.ArgumentList);
		}
		if (invocation.Expression is IdentifierNameSyntax ident)
		{
			string name = ident.Identifier.ValueText;
			// Try locals/values as delegates: not supported; try type static method call or known helper.
			var value = _lookupVariable(name);
			if (value is null && TryFindType(name, out var type) && type is not null)
				return InvokeNamedMethod(null, type, "ToString", invocation.ArgumentList);
		}
		throw new InvalidOperationException("The invocation target could not be resolved.");
	}

	private EvalResult InvokeNamedMethod(Value? target, TypeMirror type, string methodName, ArgumentListSyntax argumentList)
	{
		var args = argumentList.Arguments.Select(a => Eval(a.Expression).Value).ToList();
		for (var t = type; t is not null; t = t.BaseType)
		{
			MethodMirror[] methods;
			try { methods = t.GetMethods(); } catch { break; }
			foreach (var method in methods)
			{
				if (!string.Equals(method.Name, methodName, StringComparison.Ordinal))
					continue;
				if (method.GetParameters().Length != args.Count)
					continue;
				if (target is null && !method.IsStatic)
					continue;
				if (target is not null && method.IsStatic)
					continue;
				var result = InvokeMethod(target, t, method, args);
				return result is null ? EvalResult.Null : EvalResult.FromValue(result, method.ReturnType?.Name ?? _typeName(result));
			}
		}
		throw new InvalidOperationException($"Method '{methodName}' was not found on type '{type.FullName}'.");
	}

	private Value? InvokeMethod(Value? target, TypeMirror type, MethodMirror method, IList<Value> args)
	{
		if (!_allowPropertyEval)
			throw new InvalidOperationException("Property evaluation and function calls are disabled in debugger settings.");
		if (method.Name == "ToString" && method.GetParameters().Length == 0 && target is not null && !_useStringConversion)
			return null;
		var thread = _thread;
		var vm = _vm;
		if (thread is null || vm is null)
			throw new InvalidOperationException("Method invocation requires an active debugging session.");
		lock (vm)
		{
			try
			{
				if (target is null)
				{
					var typeObject = type.GetTypeObject();
					var async = typeObject.BeginInvokeMethod(thread, method, args, InvokeOptions.DisableBreakpoints | InvokeOptions.SingleThreaded, null, null);
					var result = typeObject.EndInvokeMethodWithResult(async);
					if (result.Exception is not null)
						throw new InvalidOperationException("Invocation threw an exception.");
					return result.Result;
				}
				else
				{
					var async = target.BeginInvokeMethod(thread, method, args, InvokeOptions.DisableBreakpoints | InvokeOptions.SingleThreaded, null, null);
					var result = target.EndInvokeMethodWithResult(async);
					if (result.Exception is not null)
						throw new InvalidOperationException("Invocation threw an exception.");
					return result.Result;
				}
			}
			catch (Exception ex) when (ex is CommandException or VMNotSuspendedException or InvalidOperationException)
			{
				throw new InvalidOperationException($"Method invocation '{method.Name}' failed: {ex.Message}", ex);
			}
		}
	}

	private EvalResult EvalUnary(PrefixUnaryExpressionSyntax unary)
	{
		var value = Eval(unary.Operand);
		if (value.Value is null)
			throw new InvalidOperationException("Unary operator applied to null.");
		object operand = value.Value is PrimitiveValue pv ? pv.Value : value.Value;
		if (unary.IsKind(SyntaxKind.LogicalNotExpression))
			return EvalResult.FromPrimitive(!ToBool(value), "bool");
		if (unary.IsKind(SyntaxKind.UnaryMinusExpression))
			return EvalResult.FromPrimitive(-ToDouble(operand), "double");
		if (unary.IsKind(SyntaxKind.UnaryPlusExpression))
			return EvalResult.FromPrimitive(+ToDouble(operand), "double");
		if (unary.IsKind(SyntaxKind.BitwiseNotExpression))
			return EvalResult.FromPrimitive(~ToLong(operand), "long");
		throw new InvalidOperationException($"Unsupported unary operator: {unary.Kind()}.");
	}

	private EvalResult EvalBinary(BinaryExpressionSyntax binary)
	{
		var left = Eval(binary.Left);
		var right = Eval(binary.Right);
		if (binary.IsKind(SyntaxKind.LogicalAndExpression))
			return EvalResult.FromPrimitive(ToBool(left) && ToBool(right), "bool");
		if (binary.IsKind(SyntaxKind.LogicalOrExpression))
			return EvalResult.FromPrimitive(ToBool(left) || ToBool(right), "bool");
		if (binary.IsKind(SyntaxKind.EqualsExpression) || binary.IsKind(SyntaxKind.NotEqualsExpression))
		{
			bool equal = AreEqual(left, right);
			return EvalResult.FromPrimitive(binary.IsKind(SyntaxKind.EqualsExpression) ? equal : !equal, "bool");
		}
		object? lo = left.Value is PrimitiveValue lp ? lp.Value : left.Value;
		object? ro = right.Value is PrimitiveValue rp ? rp.Value : right.Value;
		if (binary.IsKind(SyntaxKind.AddExpression) && (lo is string || ro is string))
			return EvalResult.FromPrimitive(ToStringValue(left) + ToStringValue(right), "string");
		if (binary.IsKind(SyntaxKind.LessThanExpression) || binary.IsKind(SyntaxKind.LessThanOrEqualExpression) ||
			binary.IsKind(SyntaxKind.GreaterThanExpression) || binary.IsKind(SyntaxKind.GreaterThanOrEqualExpression))
		{
			int cmp = Compare(lo, ro);
			return EvalResult.FromPrimitive(binary.Kind() switch
			{
				SyntaxKind.LessThanExpression => cmp < 0,
				SyntaxKind.LessThanOrEqualExpression => cmp <= 0,
				SyntaxKind.GreaterThanExpression => cmp > 0,
				_ => cmp >= 0,
			}, "bool");
		}
		double ld = ToDouble(lo), rd = ToDouble(ro);
		double result = binary.Kind() switch
		{
			SyntaxKind.AddExpression => ld + rd,
			SyntaxKind.SubtractExpression => ld - rd,
			SyntaxKind.MultiplyExpression => ld * rd,
			SyntaxKind.DivideExpression => rd == 0 ? throw new InvalidOperationException("Division by zero.") : ld / rd,
			SyntaxKind.ModuloExpression => ld % rd,
			SyntaxKind.BitwiseAndExpression => ToLong(ld) & ToLong(rd),
			SyntaxKind.BitwiseOrExpression => ToLong(ld) | ToLong(rd),
			SyntaxKind.ExclusiveOrExpression => ToLong(ld) ^ ToLong(rd),
			SyntaxKind.LeftShiftExpression => ToLong(ld) << (int)ToLong(rd),
			SyntaxKind.RightShiftExpression => ToLong(ld) >> (int)ToLong(rd),
			_ => throw new InvalidOperationException($"Unsupported operator: {binary.Kind()}.")
		};
		if (binary.IsKind(SyntaxKind.BitwiseAndExpression) || binary.IsKind(SyntaxKind.BitwiseOrExpression) ||
			binary.IsKind(SyntaxKind.ExclusiveOrExpression) || binary.IsKind(SyntaxKind.LeftShiftExpression) || binary.IsKind(SyntaxKind.RightShiftExpression))
			return EvalResult.FromPrimitive((long)result, "long");
		if (Math.Abs(result - Math.Truncate(result)) < double.Epsilon && binary.Kind() is not SyntaxKind.DivideExpression)
			return EvalResult.FromPrimitive((long)result, "long");
		return EvalResult.FromPrimitive(result, "double");
	}

	private EvalResult EvalCast(CastExpressionSyntax cast)
	{
		var value = Eval(cast.Expression);
		string typeName = cast.Type.ToString();
		object? raw = value.Value is PrimitiveValue pv ? pv.Value : value.Value;
		if (typeName is "int" or "Int32") return EvalResult.FromPrimitive(Convert.ToInt32(raw, CultureInfo.InvariantCulture), "int");
		if (typeName is "long" or "Int64") return EvalResult.FromPrimitive(Convert.ToInt64(raw, CultureInfo.InvariantCulture), "long");
		if (typeName is "short" or "Int16") return EvalResult.FromPrimitive(Convert.ToInt16(raw, CultureInfo.InvariantCulture), "short");
		if (typeName is "byte" or "Byte") return EvalResult.FromPrimitive(Convert.ToByte(raw, CultureInfo.InvariantCulture), "byte");
		if (typeName is "double" or "Double") return EvalResult.FromPrimitive(Convert.ToDouble(raw, CultureInfo.InvariantCulture), "double");
		if (typeName is "float" or "Single") return EvalResult.FromPrimitive(Convert.ToSingle(raw, CultureInfo.InvariantCulture), "float");
		if (typeName is "decimal" or "Decimal") return EvalResult.FromPrimitive(Convert.ToDecimal(raw, CultureInfo.InvariantCulture), "decimal");
		if (typeName is "bool" or "Boolean") return EvalResult.FromPrimitive(Convert.ToBoolean(raw, CultureInfo.InvariantCulture), "bool");
		if (typeName is "string" or "String") return EvalResult.FromPrimitive(raw?.ToString() ?? "", "string");
		return EvalResult.FromPrimitive(raw ?? 0, typeName);
	}

	private static bool AreEqual(EvalResult left, EvalResult right)
	{
		if (left.Value is null && right.Value is null)
			return true;
		if (left.Value is null || right.Value is null)
			return false;
		if (left.Value is PrimitiveValue lp && right.Value is PrimitiveValue rp)
		{
			if (lp.Value is string ls && rp.Value is string rs)
				return ls == rs;
			if (IsNumeric(lp.Value) && IsNumeric(rp.Value))
				return Math.Abs(ToDouble(lp.Value) - ToDouble(rp.Value)) < double.Epsilon;
			return Equals(lp.Value, rp.Value);
		}
		if (left.Value is StringMirror lsm && right.Value is StringMirror rsm)
			return lsm.Value == rsm.Value;
		if (left.Value is PrimitiveValue lpv && right.PrimitiveText is not null)
			return string.Equals(lpv.Value?.ToString(), right.PrimitiveText, StringComparison.Ordinal);
		return ReferenceEquals(left.Value, right.Value);
	}

	private static int Compare(object? left, object? right)
	{
		if (left is string ls && right is string rs)
			return string.CompareOrdinal(ls, rs);
		return ToDouble(left).CompareTo(ToDouble(right));
	}

	private static bool IsNumeric(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

	private static bool ToBool(EvalResult value)
	{
		if (value.Value is PrimitiveValue pv)
		{
			if (pv.Value is bool b)
				return b;
			if (IsNumeric(pv.Value))
				return ToDouble(pv.Value) != 0;
			if (pv.Value is string s)
				return s.Length > 0;
		}
		if (value.Value is StringMirror sm)
			return sm.Length > 0;
		return value.Value is not null;
	}

	private static double ToDouble(object? value)
	{
		if (value is PrimitiveValue pv)
			value = pv.Value;
		if (value is bool b)
			return b ? 1 : 0;
		if (value is string s && double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
			return parsed;
		if (value is IConvertible conv)
			return conv.ToDouble(CultureInfo.InvariantCulture);
		throw new InvalidOperationException("Expected a numeric value.");
	}

	private static long ToLong(object? value)
	{
		if (value is PrimitiveValue pv)
			value = pv.Value;
		if (value is bool b)
			return b ? 1 : 0;
		if (value is IConvertible conv)
			return conv.ToInt64(CultureInfo.InvariantCulture);
		throw new InvalidOperationException("Expected an integer value.");
	}

	private string ToStringValue(EvalResult value)
	{
		if (value.Value is PrimitiveValue pv)
			return pv.Value is bool b ? (b ? "True" : "False") : Convert.ToString(pv.Value, CultureInfo.InvariantCulture) ?? "";
		if (value.Value is StringMirror sm)
			return sm.Value ?? "";
		if (value.Value is not null)
			return _format(value.Value);
		return value.PrimitiveText ?? "";
	}

	private static bool TryGetDottedName(NameSyntax name, out string value)
	{
		if (name is IdentifierNameSyntax id)
		{
			value = id.Identifier.ValueText;
			return true;
		}
		if (name is QualifiedNameSyntax q)
		{
			if (TryGetDottedName(q.Left, out string left) && q.Right is IdentifierNameSyntax right)
			{
				value = left + "." + right.Identifier.ValueText;
				return true;
			}
		}
		value = "";
		return false;
	}

	private readonly struct EvalResult
	{
		public Value? Value { get; }
		public TypeMirror? StaticType { get; }
		public string? TypeName { get; }
		public bool HasValue { get; }
		public bool IsNull { get; }
		public string? PrimitiveText { get; }

		private EvalResult(Value? value, TypeMirror? staticType, string? typeName, bool hasValue, bool isNull, string? primitiveText)
		{
			Value = value; StaticType = staticType; TypeName = typeName; HasValue = hasValue; IsNull = isNull; PrimitiveText = primitiveText;
		}

		public static EvalResult Null => new(null, null, "null", true, true, null);
		public static EvalResult FromValue(Value value, string? typeName) => new(value, null, typeName, true, false, null);
		public static EvalResult FromStaticType(TypeMirror type, string typeName) => new(null, type, typeName, true, false, null);
		public static EvalResult FromPrimitive(object value, string typeName)
		{
			// Primitive results are kept as boxed values; Convert to a Mono PrimitiveValue only when a real mirror is needed.
			return new EvalResult(new PrimitiveValue(null!, ElementType.I4, value), null, typeName, true, false, Convert.ToString(value, CultureInfo.InvariantCulture));
		}
		public static EvalResult FromPrimitiveMirror(PrimitiveValue value, string typeName) => new(value, null, typeName, true, false, Convert.ToString(value.Value, CultureInfo.InvariantCulture));

		public DebugEvaluateResult ToResult(Func<Value, string> format, Func<Value, string> typeName, int variablesReference)
		{
			if (StaticType is not null)
				return new DebugEvaluateResult(true, StaticType.FullName, "Type", 0, null);
			if (IsNull)
				return new DebugEvaluateResult(true, "null", TypeName ?? "object", 0, null);
			if (Value is PrimitiveValue pv && pv.VirtualMachine is null)
			{
				// Synthetic primitive result (literals/arithmetic) not backed by a Mono mirror.
				string text = pv.Value is bool b ? (b ? "true" : "false") : pv.Value is string s ? "\"" + s + "\"" :
					Convert.ToString(pv.Value, CultureInfo.InvariantCulture) ?? "null";
				return new DebugEvaluateResult(true, text, TypeName, 0, null);
			}
			if (Value is not null)
				return new DebugEvaluateResult(true, format(Value), TypeName ?? typeName(Value), variablesReference, null);
			return new DebugEvaluateResult(true, PrimitiveText ?? "", TypeName, 0, null);
		}
	}
}
