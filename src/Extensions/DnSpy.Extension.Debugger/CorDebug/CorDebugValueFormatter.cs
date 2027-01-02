#if WINDOWS
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using ClrDebug;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace DnSpy.Extension.Debugger;

public sealed partial class CorDebugDebuggerService
{
	private sealed class EvalException : Exception
	{
		public EvalException(string message) : base(message) { }
	}

	private sealed class EvalValue
	{
		public CorDebugValue? DebugValue;
		public object? Primitive;
		public bool HasPrimitive;
		public bool IsNull;
		public string TypeName = "";

		public static EvalValue FromPrimitive(object? value, string? typeName = null)
		{
			if (value is null)
				return new EvalValue { IsNull = true, HasPrimitive = true, Primitive = null, TypeName = typeName ?? "null" };
			return new EvalValue { HasPrimitive = true, Primitive = value, TypeName = typeName ?? InferTypeName(value) };
		}

		public static EvalValue FromDebugValue(CorDebugValue? value)
		{
			if (value is null)
				return new EvalValue { IsNull = true, TypeName = "null" };
			return new EvalValue { DebugValue = value };
		}
	}

	private struct ValueDescription
	{
		public readonly string Value;
		public readonly string Type;
		public readonly bool IsNull;
		public readonly bool HasChildren;
		public readonly string? MemoryReference;
		public readonly CorDebugValue? EffectiveValue;

		public ValueDescription(string value, string type, bool isNull = false, bool hasChildren = false, string? memoryReference = null, CorDebugValue? effectiveValue = null)
		{
			Value = value;
			Type = type;
			IsNull = isNull;
			HasChildren = hasChildren;
			MemoryReference = memoryReference;
			EffectiveValue = effectiveValue;
		}
	}

	// -----------------------------------------------------------------
	// Locals / arguments / children
	// -----------------------------------------------------------------
	private partial List<DebugVariableInfo> BuildVariableList(FrameHandle frame)
	{
		var result = BuildArgumentsList(frame);
		result.AddRange(BuildLocalsList(frame));
		return result;
	}

	private partial List<DebugVariableInfo> BuildArgumentsList(FrameHandle frame)
	{
		var result = new List<DebugVariableInfo>();
		if (frame.ILFrame is null)
			return result;
		CorDebugValue[] arguments;
		try
		{
			arguments = frame.ILFrame.Arguments;
		}
		catch (Exception ex)
		{
			result.Add(new DebugVariableInfo("<error>", ex.Message, "error", 0, false));
			return result;
		}
		var argumentNames = GetArgumentNames(frame);
		int argIndex = 0;
		foreach (var argument in arguments)
		{
			string name = argIndex < argumentNames.Count ? argumentNames[argIndex] : "arg" + argIndex;
			argIndex++;
			if (string.IsNullOrEmpty(name))
				continue;
			result.Add(CreateVariableInfo(name, argument));
		}
		return result;
	}

	private partial List<DebugVariableInfo> BuildLocalsList(FrameHandle frame)
	{
		var result = new List<DebugVariableInfo>();
		if (frame.ILFrame is null)
			return result;
		CorDebugValue[] locals;
		try
		{
			locals = frame.ILFrame.LocalVariables;
		}
		catch (Exception ex)
		{
			result.Add(new DebugVariableInfo("<error>", ex.Message, "error", 0, false));
			return result;
		}
		for (int i = 0; i < locals.Length; i++)
		{
			string? name = null;
			if (frame.ModuleToken != 0 && frame.ModulePath is not null && _symbolsByModule.TryGetValue(frame.ModulePath, out var symbols))
			{
				int offset = 0;
				try { offset = frame.ILFrame.IP.pnOffset; } catch { }
				name = symbols.GetLocalName(frame.ModuleToken, offset, i);
			}
			name ??= "local" + i;
			result.Add(CreateVariableInfo(name!, locals[i]));
		}
		return result;
	}

	private List<string> GetArgumentNames(FrameHandle frame)
	{
		var names = new List<string>();
		if (frame.ILFrame is null || frame.ModulePath is null)
			return names;
		var metaData = GetMetaDataForModule(frame.ModulePath);
		if (metaData is null)
			return names;
		try
		{
			var methodToken = frame.ILFrame.FunctionToken;
			var methodProps = metaData.GetMethodProps(methodToken);
			bool isStatic = (methodProps.pdwAttr & CorMethodAttr.mdStatic) != 0;
			int argCount = 0;
			try { argCount = frame.ILFrame.Arguments.Length; } catch { }
			var bySequence = new Dictionary<int, string>();
			nint enumHandle = 0;
			var buffer = new mdParamDef[64];
			while (true)
			{
				int count = metaData.EnumParams(ref enumHandle, methodToken, buffer);
				for (int i = 0; i < count; i++)
				{
					try
					{
						var props = metaData.GetParamProps(buffer[i]);
						if (!string.IsNullOrEmpty(props.szName))
							bySequence[props.pulSequence] = props.szName;
					}
					catch
					{
					}
				}
				if (count < buffer.Length)
					break;
			}
			int start = 0;
			if (!isStatic && argCount > 0)
			{
				names.Add("this");
				start = 1;
			}
			for (int i = start; i < argCount; i++)
			{
				// Explicit parameters have sequence numbers starting at 1, independent of the implicit this.
				int explicitIndex = isStatic ? i + 1 : i;
				names.Add(bySequence.TryGetValue(explicitIndex, out var name) ? name : "arg" + i);
			}
		}
		catch
		{
		}
		return names;
	}

	private partial DebugVariableInfo CreateVariableInfo(string name, CorDebugValue? value)
	{
		if (value is null)
			return new DebugVariableInfo(name, "<unavailable>", "", 0, false);
		ValueDescription desc;
		try
		{
			desc = DescribeValue(value);
		}
		catch (Exception ex)
		{
			return new DebugVariableInfo(name, "<error: " + ex.Message + ">", "", 0, false);
		}
		int reference = 0;
		if (desc.HasChildren && desc.EffectiveValue is not null)
		{
			var effective = desc.EffectiveValue;
			reference = _nextVariablesReference++;
			_variableReferences[reference] = () => BuildChildren(effective);
			_variableTargets[reference] = value;
		}
		else if (!desc.IsNull && value is CorDebugReferenceValue)
		{
			reference = _nextVariablesReference++;
			_variableReferences[reference] = () => BuildChildren(value);
			_variableTargets[reference] = value;
		}
		return new DebugVariableInfo(name, desc.Value, desc.Type, reference, desc.HasChildren, desc.MemoryReference);
	}

	private partial IReadOnlyList<DebugVariableInfo> BuildChildren(CorDebugValue value)
	{
		var list = new List<DebugVariableInfo>();
		try
		{
			var unwrapped = UnwrapValue(value);
			if (unwrapped is CorDebugArrayValue array)
			{
				int count = array.Count;
				for (int i = 0; i < count; i++)
				{
					CorDebugValue? element = null;
					try { element = array.GetElementAtPosition(i); } catch { }
					list.Add(CreateVariableInfo("[" + i.ToString(CultureInfo.InvariantCulture) + "]", element));
				}
				return list;
			}
			if (unwrapped is CorDebugObjectValue objectValue)
			{
				var classInfo = objectValue.Class;
				AddObjectFields(list, objectValue, classInfo, 0, new HashSet<string>(StringComparer.Ordinal));
				return list;
			}
			if (unwrapped is CorDebugBoxValue box)
			{
				var obj = box.Object;
				if (obj is not null)
				{
					var classInfo = obj.Class;
					AddObjectFields(list, obj, classInfo, 0, new HashSet<string>(StringComparer.Ordinal));
				}
			}
		}
		catch
		{
		}
		return list;
	}

	private void AddObjectFields(List<DebugVariableInfo> list, CorDebugObjectValue objectValue, CorDebugClass classInfo, int depth, HashSet<string> seen)
	{
		if (depth > 16)
			return;
		try
		{
			var module = classInfo.Module;
			var metaData = module.GetMetaDataInterface().MetaDataImport;
			var typeToken = classInfo.Token;
			nint enumHandle = 0;
			var buffer = new mdFieldDef[128];
			var fields = new List<mdFieldDef>();
			while (true)
			{
				int count = metaData.EnumFields(ref enumHandle, typeToken, buffer);
				for (int i = 0; i < count; i++)
					fields.Add(buffer[i]);
				if (count < buffer.Length)
					break;
			}
			foreach (var field in fields)
			{
				string name;
				try { name = metaData.GetFieldProps(field).szField; } catch { continue; }
				if (string.IsNullOrEmpty(name) || !seen.Add(name))
					continue;
				CorDebugValue? value = null;
				try { value = objectValue.GetFieldValue(classInfo.Raw, field); } catch { }
				list.Add(CreateVariableInfo(name, value));
			}
		}
		catch
		{
		}
	}

	private string? TryGetFieldName(MetaDataImport metaData, mdFieldDef field)
	{
		try
		{
			var props = metaData.GetFieldProps(field);
			return string.IsNullOrEmpty(props.szField) ? null : props.szField;
		}
		catch
		{
			return null;
		}
	}

	// -----------------------------------------------------------------
	// Value formatting
	// -----------------------------------------------------------------
	private partial (string Value, string Type) FormatValueDescriptor(CorDebugValue value)
	{
		var desc = DescribeValue(value);
		return (desc.Value, desc.Type);
	}

	private ValueDescription DescribeValue(CorDebugValue? value)
	{
		if (value is null)
			return new ValueDescription("<unavailable>", "", isNull: true);
		try
		{
			string? memoryReference = null;
			if (value is CorDebugReferenceValue reference)
			{
				memoryReference = "0x" + ((ulong)reference.Value).ToString("X", CultureInfo.InvariantCulture);
				if (reference.IsNull)
					return new ValueDescription("null", GetValueTypeName(value), isNull: true, memoryReference: memoryReference);
				var deref = reference.Dereference();
				if (deref is null)
					return new ValueDescription("null", GetValueTypeName(value), isNull: true, memoryReference: memoryReference);
				var inner = DescribeValueCore(deref, memoryReference);
				return new ValueDescription(inner.Value, inner.Type, inner.IsNull, inner.HasChildren, memoryReference, inner.EffectiveValue);
			}
			return DescribeValueCore(value, memoryReference);
		}
		catch (Exception ex)
		{
			return new ValueDescription("<error: " + ex.Message + ">", "");
		}
	}

	private ValueDescription DescribeValueCore(CorDebugValue value, string? memoryReference)
	{
		if (value is CorDebugStringValue stringValue)
		{
			string text = stringValue.GetString(stringValue.Length);
			return new ValueDescription(QuoteString(text), "string", memoryReference: memoryReference);
		}
		if (value is CorDebugArrayValue array)
		{
			string typeName = GetValueTypeName(value);
			if (string.IsNullOrEmpty(typeName) || typeName == "Array" || typeName == "Object")
				typeName = GetElementTypeName(array.ElementType) + "[]";
			return new ValueDescription(typeName, typeName, hasChildren: array.Count > 0, memoryReference: memoryReference, effectiveValue: value);
		}
		if (value is CorDebugBoxValue box)
		{
			var obj = box.Object;
			if (obj is not null)
				return DescribeValue(obj);
			return new ValueDescription("null", GetValueTypeName(value), isNull: true, memoryReference: memoryReference);
		}
		if (value is CorDebugObjectValue objectValue)
		{
			string typeName = GetValueTypeName(value);
			if (string.IsNullOrEmpty(typeName))
				typeName = objectValue.IsValueClass ? "struct" : "object";
			bool hasFields = HasAnyFields(objectValue);
			string display = "{" + typeName + "}";
			if (objectValue.IsValueClass)
			{
				if (TryReadPrimitive(value, out object? primitiveValue, out _) && primitiveValue is not null)
					display = FormatPrimitive(primitiveValue);
			}
			return new ValueDescription(display, typeName, hasChildren: hasFields, memoryReference: memoryReference, effectiveValue: value);
		}
		if (TryReadPrimitive(value, out object? primitive, out CorElementType elementType))
		{
			string typeName = GetElementTypeName(elementType);
			if (typeName == "Object" || typeName == "ValueType")
				typeName = GetValueTypeName(value);
			return new ValueDescription(FormatPrimitive(primitive), typeName, memoryReference: memoryReference);
		}
		string fallbackType = GetValueTypeName(value);
		return new ValueDescription("{" + (string.IsNullOrEmpty(fallbackType) ? value.Type.ToString() : fallbackType) + "}", fallbackType,
			hasChildren: value is CorDebugObjectValue, memoryReference: memoryReference, effectiveValue: value is CorDebugObjectValue ? value : null);
	}

	private bool HasAnyFields(CorDebugObjectValue objectValue)
	{
		try
		{
			var classInfo = objectValue.Class;
			var metaData = classInfo.Module.GetMetaDataInterface().MetaDataImport;
			nint enumHandle = 0;
			var buffer = new mdFieldDef[8];
			return metaData.EnumFields(ref enumHandle, classInfo.Token, buffer) > 0;
		}
		catch
		{
			return false;
		}
	}

	private CorDebugValue? UnwrapValue(CorDebugValue value)
	{
		try
		{
			if (value is CorDebugReferenceValue reference)
			{
				if (reference.IsNull)
					return null;
				return reference.Dereference();
			}
		}
		catch
		{
		}
		return value;
	}

	private string GetElementTypeName(CorElementType type) => type switch
	{
		CorElementType.Boolean => "bool",
		CorElementType.Char => "char",
		CorElementType.I1 => "sbyte",
		CorElementType.U1 => "byte",
		CorElementType.I2 => "short",
		CorElementType.U2 => "ushort",
		CorElementType.I4 => "int",
		CorElementType.U4 => "uint",
		CorElementType.I8 => "long",
		CorElementType.U8 => "ulong",
		CorElementType.R4 => "float",
		CorElementType.R8 => "double",
		CorElementType.String => "string",
		CorElementType.Object => "object",
		CorElementType.I => "nint",
		CorElementType.U => "nuint",
		CorElementType.Array => "Array",
		CorElementType.SZArray => "Array",
		CorElementType.Class => "object",
		CorElementType.ValueType => "struct",
		_ => type.ToString(),
	};

	private string GetValueTypeName(CorDebugValue value)
	{
		try
		{
			var exact = value.ExactType;
			if (exact is not null)
			{
				string name = GetCorTypeName(exact);
				if (!string.IsNullOrEmpty(name))
					return name;
			}
		}
		catch
		{
		}
		try
		{
			if (value is CorDebugReferenceValue reference && !reference.IsNull)
			{
				var deref = reference.Dereference();
				if (deref is not null)
					return GetValueTypeName(deref);
			}
		}
		catch
		{
		}
		return GetElementTypeName(value.Type);
	}

	private string GetCorTypeName(CorDebugType type)
	{
		try
		{
			var elementType = type.Type;
			if (elementType is CorElementType.Array or CorElementType.SZArray)
			{
				int rank = 0;
				try { rank = type.Rank; } catch { }
				return GetElementTypeName(elementType) + "[" + new string(',', Math.Max(0, rank - 1)) + "]";
			}
			if (elementType is CorElementType.Class or CorElementType.ValueType or CorElementType.Object)
			{
				var cls = type.Class;
				if (cls is not null)
				{
					try
					{
						var module = cls.Module;
						var metaData = module.GetMetaDataInterface().MetaDataImport;
						var props = metaData.GetTypeDefProps(cls.Token);
						if (!string.IsNullOrEmpty(props.szTypeDef))
							return props.szTypeDef;
					}
					catch
					{
					}
				}
			}
			return GetElementTypeName(elementType);
		}
		catch
		{
			return "";
		}
	}

	private static bool TryReadPrimitive(CorDebugValue value, out object? primitive, out CorElementType type)
	{
		primitive = null;
		type = CorElementType.End;
		try
		{
			if (value is CorDebugReferenceValue reference)
			{
				if (reference.IsNull)
				{
					type = CorElementType.Class;
					return true;
				}
				var deref = reference.Dereference();
				if (deref is null)
					return true;
				return TryReadPrimitive(deref, out primitive, out type);
			}
			if (value is CorDebugStringValue stringValue)
			{
				type = CorElementType.String;
				primitive = stringValue.GetString(stringValue.Length);
				return true;
			}
			if (value is CorDebugObjectValue)
				return false;
			type = value.Type;
			if (type is CorElementType.String)
				return false;
			if (!(value is CorDebugGenericValue generic))
				return false;
			int size = value.Size;
			if (size <= 0 || size > 32)
				return false;
			var buffer = new byte[size];
			nint ptr = Marshal.AllocHGlobal(size);
			try
			{
				generic.GetValue(ptr);
				Marshal.Copy(ptr, buffer, 0, size);
			}
			finally
			{
				Marshal.FreeHGlobal(ptr);
			}
			primitive = type switch
			{
				CorElementType.Boolean => buffer[0] != 0,
				CorElementType.Char => (char)BitConverter.ToUInt16(buffer, 0),
				CorElementType.I1 => (sbyte)buffer[0],
				CorElementType.U1 => buffer[0],
				CorElementType.I2 => BitConverter.ToInt16(buffer, 0),
				CorElementType.U2 => BitConverter.ToUInt16(buffer, 0),
				CorElementType.I4 => BitConverter.ToInt32(buffer, 0),
				CorElementType.U4 => BitConverter.ToUInt32(buffer, 0),
				CorElementType.I8 => BitConverter.ToInt64(buffer, 0),
				CorElementType.U8 => BitConverter.ToUInt64(buffer, 0),
				CorElementType.R4 => BitConverter.ToSingle(buffer, 0),
				CorElementType.R8 => BitConverter.ToDouble(buffer, 0),
				CorElementType.I => size >= 8 ? BitConverter.ToInt64(buffer, 0) : BitConverter.ToInt32(buffer, 0),
				CorElementType.U => size >= 8 ? BitConverter.ToUInt64(buffer, 0) : BitConverter.ToUInt32(buffer, 0),
				_ => null,
			};
			if (primitive is null && type is not (CorElementType.I or CorElementType.U))
				return false;
			return true;
		}
		catch
		{
			return false;
		}
	}

	private static bool TryReadInteger(CorDebugValue? value, out long number)
	{
		number = 0;
		if (value is null || !TryReadPrimitive(value, out object? primitive, out _) || primitive is null)
			return false;
		try
		{
			switch (primitive)
			{
				case sbyte sb: number = sb; return true;
				case byte b: number = b; return true;
				case short s: number = s; return true;
				case ushort us: number = us; return true;
				case int i: number = i; return true;
				case uint ui: number = ui; return true;
				case long l: number = l; return true;
				case ulong ul: number = unchecked((long)ul); return true;
				case bool bo: number = bo ? 1 : 0; return true;
				case char ch: number = ch; return true;
				case float f when !float.IsNaN(f): number = (long)f; return true;
				case double d when !double.IsNaN(d): number = (long)d; return true;
				default: return false;
			}
		}
		catch
		{
			return false;
		}
	}

	private static string FormatPrimitive(object? value)
	{
		if (value is null)
			return "null";
		return value switch
		{
			bool b => b ? "true" : "false",
			char c => "'" + EscapeChar(c) + "'",
			string s => QuoteString(s),
			float f => f.ToString("R", CultureInfo.InvariantCulture) + "f",
			double d => d.ToString("R", CultureInfo.InvariantCulture),
			decimal m => m.ToString(CultureInfo.InvariantCulture) + "m",
			sbyte or byte or short or ushort or int or uint or long or ulong or nint or nuint => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
			_ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "",
		};
	}

	private static string EscapeChar(char c) => c switch
	{
		'\n' => "\\n",
		'\r' => "\\r",
		'\t' => "\\t",
		'\\' => "\\\\",
		'\'' => "\\'",
		'\0' => "\\0",
		_ => c.ToString(),
	};

	private static string QuoteString(string value)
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

	private static string InferTypeName(object value) => value switch
	{
		bool => "bool",
		char => "char",
		sbyte => "sbyte",
		byte => "byte",
		short => "short",
		ushort => "ushort",
		int => "int",
		uint => "uint",
		long => "long",
		ulong => "ulong",
		float => "float",
		double => "double",
		decimal => "decimal",
		string => "string",
		_ => value.GetType().Name,
	};

	// -----------------------------------------------------------------
	// Variable lookup and assignment
	// -----------------------------------------------------------------
	private CorDebugValue? FindVariableInFrame(FrameHandle frame, string name)
	{
		if (frame.ILFrame is null)
			return null;
		var argumentNames = GetArgumentNames(frame);
		CorDebugValue[] arguments;
		try { arguments = frame.ILFrame.Arguments; } catch { arguments = Array.Empty<CorDebugValue>(); }
		for (int i = 0; i < arguments.Length && i < argumentNames.Count; i++)
		{
			if (string.Equals(argumentNames[i], name, StringComparison.Ordinal))
				return arguments[i];
		}
		CorDebugValue[] locals;
		try { locals = frame.ILFrame.LocalVariables; } catch { locals = Array.Empty<CorDebugValue>(); }
		int offset = 0;
		try { offset = frame.ILFrame.IP.pnOffset; } catch { }
		for (int i = 0; i < locals.Length; i++)
		{
			string? localName = null;
			if (frame.ModulePath is not null && _symbolsByModule.TryGetValue(frame.ModulePath, out var symbols))
				localName = symbols.GetLocalName(frame.ModuleToken, offset, i);
			localName ??= "local" + i;
			if (string.Equals(localName, name, StringComparison.Ordinal))
				return locals[i];
		}
		return null;
	}

	private partial bool TryFindVariableValue(int variablesReference, string name, out CorDebugValue? target, out string? error)
	{
		target = null;
		error = null;
		if (_variableTargets.TryGetValue(variablesReference, out var owner))
		{
			if (owner is FrameHandle frame)
			{
				target = FindVariableInFrame(frame, name);
				if (target is null)
					error = "Variable '" + name + "' was not found in scope.";
				return target is not null;
			}
			if (owner is CorDebugValue value)
			{
				var unwrapped = UnwrapValue(value);
				if (unwrapped is CorDebugObjectValue objectValue)
				{
					var classInfo = objectValue.Class;
					var metaData = classInfo.Module.GetMetaDataInterface().MetaDataImport;
					var field = FindFieldInHierarchy(metaData, classInfo.Token, name);
					if (field is { } f)
					{
						try
						{
							target = objectValue.GetFieldValue(classInfo.Raw, f.FieldDef);
							return target is not null;
						}
						catch (Exception ex)
						{
							error = ex.Message;
							return false;
						}
					}
				}
			}
		}
		error = "Variables reference is no longer valid.";
		return false;
	}

	private partial CorDebugValue? ResolveAssignableValue(FrameHandle frame, string text)
	{
		if (string.IsNullOrWhiteSpace(text))
			return null;
		try
		{
			var root = SyntaxFactory.ParseExpression(text);
			if (root.ContainsDiagnostics)
				return null;
			return ResolveAssignableNode(root, frame);
		}
		catch
		{
			return null;
		}
	}

	private CorDebugValue? ResolveAssignableNode(ExpressionSyntax node, FrameHandle frame)
	{
		switch (node)
		{
			case ParenthesizedExpressionSyntax paren:
				return ResolveAssignableNode(paren.Expression, frame);
			case IdentifierNameSyntax id:
				return FindVariableInFrame(frame, id.Identifier.ValueText);
			case MemberAccessExpressionSyntax member:
			{
				var left = EvaluateNode(member.Expression, frame);
				var target = UnwrapValue(left.DebugValue);
				if (target is CorDebugObjectValue objectValue)
				{
					var classInfo = objectValue.Class;
					var metaData = classInfo.Module.GetMetaDataInterface().MetaDataImport;
					var field = FindFieldInHierarchy(metaData, classInfo.Token, member.Name.Identifier.ValueText);
					if (field is { } f)
						return objectValue.GetFieldValue(classInfo.Raw, f.FieldDef);
				}
				return null;
			}
			case ElementAccessExpressionSyntax element:
			{
				var left = EvaluateNode(element.Expression, frame);
				var index = EvaluateNode(element.ArgumentList.Arguments[0].Expression, frame);
				return GetElementValue(left, index);
			}
			default:
				return null;
		}
	}

	private partial bool TrySetValueFromText(CorDebugValue target, string value, out string? error)
	{
		error = null;
		try
		{
			var type = target.Type;
			var unwrapped = target is CorDebugReferenceValue reference && reference.IsNull ? target : target;
			string text = value.Trim();
			if (target is CorDebugReferenceValue refValue)
			{
				if (text is "null")
				{
					refValue.Value = 0;
					return true;
				}
				error = "ICorDebug cannot synthesize a managed reference value; assign a field/local primitive or use a debuggee evaluation.";
				return false;
			}
			if (!(target is CorDebugGenericValue generic))
			{
				error = "Target is not a primitive value that ICorDebug can write directly.";
				return false;
			}
			byte[]? bytes = ParsePrimitiveText(type, target.Size, text);
			if (bytes is null)
			{
				error = "Cannot parse '" + value + "' as " + type + ".";
				return false;
			}
			nint ptr = Marshal.AllocHGlobal(bytes.Length);
			try
			{
				Marshal.Copy(bytes, 0, ptr, bytes.Length);
				generic.SetValue(ptr);
			}
			finally
			{
				Marshal.FreeHGlobal(ptr);
			}
			return true;
		}
		catch (Exception ex)
		{
			error = ex.Message;
			return false;
		}
	}

	private static byte[]? ParsePrimitiveText(CorElementType type, int size, string text)
	{
		try
		{
			switch (type)
			{
				case CorElementType.Boolean:
					bool b = text.Equals("true", StringComparison.OrdinalIgnoreCase) || text == "1";
					if (!b && !text.Equals("false", StringComparison.OrdinalIgnoreCase) && text != "0")
						return null;
					return new[] { b ? (byte)1 : (byte)0 };
				case CorElementType.Char:
				{
					if (text.Length >= 2 && text[0] == '\'' && text[^1] == '\'')
						text = text[1..^1];
					if (text.Length == 0) return null;
					return BitConverter.GetBytes(text[0]);
				}
				case CorElementType.I1:
					return new[] { unchecked((byte)sbyte.Parse(text, CultureInfo.InvariantCulture)) };
				case CorElementType.U1:
					return new[] { byte.Parse(text, CultureInfo.InvariantCulture) };
				case CorElementType.I2:
					return BitConverter.GetBytes(short.Parse(text, CultureInfo.InvariantCulture));
				case CorElementType.U2:
					return BitConverter.GetBytes(ushort.Parse(text, CultureInfo.InvariantCulture));
				case CorElementType.I4:
					return BitConverter.GetBytes(int.Parse(text, CultureInfo.InvariantCulture));
				case CorElementType.U4:
					return BitConverter.GetBytes(uint.Parse(text, CultureInfo.InvariantCulture));
				case CorElementType.I8:
					return BitConverter.GetBytes(long.Parse(text, CultureInfo.InvariantCulture));
				case CorElementType.U8:
					return BitConverter.GetBytes(ulong.Parse(text, CultureInfo.InvariantCulture));
				case CorElementType.R4:
					return BitConverter.GetBytes(float.Parse(text.TrimEnd('f', 'F'), CultureInfo.InvariantCulture));
				case CorElementType.R8:
					return BitConverter.GetBytes(double.Parse(text.TrimEnd('d', 'D'), CultureInfo.InvariantCulture));
				case CorElementType.I:
					return size >= 8
						? BitConverter.GetBytes(long.Parse(text, CultureInfo.InvariantCulture))
						: BitConverter.GetBytes(int.Parse(text, CultureInfo.InvariantCulture));
				case CorElementType.U:
					return size >= 8
						? BitConverter.GetBytes(ulong.Parse(text, CultureInfo.InvariantCulture))
						: BitConverter.GetBytes(uint.Parse(text, CultureInfo.InvariantCulture));
				default:
					return null;
			}
		}
		catch
		{
			return null;
		}
	}

	private partial bool TryApplyExpressionValue(CorDebugValue target, string expression, DebugEvaluateResult eval, out string? error)
	{
		error = null;
		if (!eval.Success)
		{
			error = eval.Error;
			return false;
		}
		if (eval.Result is null)
		{
			error = "Expression produced no value.";
			return false;
		}
		if (target is CorDebugReferenceValue refValue && eval.Result == "null")
		{
			try { refValue.Value = 0; return true; }
			catch (Exception ex) { error = ex.Message; return false; }
		}
		return TrySetValueFromText(target, eval.Result, out error);
	}

	// -----------------------------------------------------------------
	// Expression evaluator
	// -----------------------------------------------------------------
	private partial DebugEvaluateResult EvaluateForFrame(FrameHandle? frame, string expression, string language)
	{
		if (frame is null)
			return new DebugEvaluateResult(false, null, null, 0, "Stack frame is no longer available.");
		if (string.IsNullOrWhiteSpace(expression))
			return new DebugEvaluateResult(false, null, null, 0, "Enter an expression.");
		string csharp = expression.Trim();
		if (string.Equals(language, "Visual Basic", StringComparison.OrdinalIgnoreCase))
		{
			if (!VisualBasicExpressionTranslator.TryTranslate(expression, out string translated, out string? vbError))
				return new DebugEvaluateResult(false, null, null, 0, vbError ?? "Invalid Visual Basic expression.");
			csharp = translated;
		}
		else if (!string.Equals(language, "C#", StringComparison.OrdinalIgnoreCase) && !string.Equals(language, "C# 14", StringComparison.OrdinalIgnoreCase) &&
			!string.Equals(language, "IL", StringComparison.OrdinalIgnoreCase))
		{
			return new DebugEvaluateResult(false, null, null, 0, "Unsupported evaluator language: " + language);
		}
		var parsed = SyntaxFactory.ParseExpression(csharp);
		var diagnostics = parsed.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).ToList();
		if (diagnostics.Count > 0)
			return new DebugEvaluateResult(false, null, null, 0, "Invalid expression: " + diagnostics[0].GetMessage());
		if (parsed.ContainsDiagnostics && parsed is not ExpressionSyntax)
			return new DebugEvaluateResult(false, null, null, 0, "Expression could not be parsed.");
		if (parsed is not ExpressionSyntax root)
			return new DebugEvaluateResult(false, null, null, 0, "Expression could not be parsed.");
		try
		{
			var value = EvaluateNode(root, frame);
			if (value.IsNull || value.Primitive is null && value.HasPrimitive)
				return new DebugEvaluateResult(true, "null", value.TypeName ?? "null", 0, null);
			if (value.DebugValue is not null)
			{
				var desc = DescribeValue(value.DebugValue);
				int reference = 0;
				if (desc.HasChildren && desc.EffectiveValue is not null)
				{
					var effective = desc.EffectiveValue;
					reference = _nextVariablesReference++;
					_variableReferences[reference] = () => BuildChildren(effective);
					_variableTargets[reference] = value.DebugValue;
				}
				return new DebugEvaluateResult(true, desc.Value, desc.Type, reference, null, desc.MemoryReference);
			}
			string typeName = string.IsNullOrEmpty(value.TypeName) ? InferTypeName(value.Primitive!) : value.TypeName;
			return new DebugEvaluateResult(true, FormatPrimitive(value.Primitive), typeName, 0, null);
		}
		catch (EvalException ex)
		{
			return new DebugEvaluateResult(false, null, null, 0, ex.Message);
		}
		catch (Exception ex)
		{
			return new DebugEvaluateResult(false, null, null, 0, ex.Message);
		}
	}

	private EvalValue EvaluateNode(ExpressionSyntax node, FrameHandle frame)
	{
		switch (node)
		{
			case ParenthesizedExpressionSyntax paren:
				return EvaluateNode(paren.Expression, frame);
			case LiteralExpressionSyntax literal:
				return EvaluateLiteral(literal);
			case IdentifierNameSyntax identifier:
			{
				string name = identifier.Identifier.ValueText;
				if (name == "this")
				{
					var thisValue = FindVariableInFrame(frame, "this");
					if (thisValue is not null)
						return EvalValue.FromDebugValue(thisValue);
				}
				var variable = FindVariableInFrame(frame, name);
				if (variable is null)
					throw new EvalException("The name '" + name + "' does not exist in the current context.");
				return EvalValue.FromDebugValue(variable);
			}
			case MemberAccessExpressionSyntax member:
				return EvaluateMemberAccess(member, frame);
			case ElementAccessExpressionSyntax element:
			{
				var left = EvaluateNode(element.Expression, frame);
				if (element.ArgumentList.Arguments.Count != 1)
					throw new EvalException("Only single-dimensional array indexing is supported.");
				var index = EvaluateNode(element.ArgumentList.Arguments[0].Expression, frame);
				var result = GetElementValue(left, index);
				if (result is null)
					throw new EvalException("Indexer is out of range or unsupported.");
				return EvalValue.FromDebugValue(result);
			}
			case InvocationExpressionSyntax invocation:
				return EvaluateInvocation(invocation, frame);
			case BinaryExpressionSyntax binary:
				return EvaluateBinary(binary, frame);
			case PrefixUnaryExpressionSyntax prefix:
				return EvaluatePrefixUnary(prefix, frame);
			case PostfixUnaryExpressionSyntax postfix:
				return EvaluatePostfixUnary(postfix, frame);
			case CastExpressionSyntax cast:
				return EvaluateNode(cast.Expression, frame);
			case ConditionalExpressionSyntax conditional:
			{
				var condition = EvaluateNode(conditional.Condition, frame);
				if (ToBoolean(condition))
					return EvaluateNode(conditional.WhenTrue, frame);
				return EvaluateNode(conditional.WhenFalse, frame);
			}
			case AssignmentExpressionSyntax assignment:
				throw new EvalException("Assignment is only supported through Set Expression, not inside evaluation.");
			default:
				throw new EvalException("Unsupported expression node: " + node.Kind());
		}
	}

	private EvalValue EvaluateLiteral(LiteralExpressionSyntax literal)
	{
		var token = literal.Token;
		if (literal.IsKind(SyntaxKind.NullLiteralExpression) || literal.IsKind(SyntaxKind.DefaultLiteralExpression))
			return EvalValue.FromPrimitive(null);
		if (literal.IsKind(SyntaxKind.TrueLiteralExpression))
			return EvalValue.FromPrimitive(true);
		if (literal.IsKind(SyntaxKind.FalseLiteralExpression))
			return EvalValue.FromPrimitive(false);
		if (token.Value is string s)
			return EvalValue.FromPrimitive(s);
		if (token.Value is char c)
			return EvalValue.FromPrimitive(c);
		if (token.Value is bool b)
			return EvalValue.FromPrimitive(b);
		if (token.Value is not null && token.Value.GetType().IsPrimitive)
			return EvalValue.FromPrimitive(token.Value);
		// Fallback: parse numeric literal text.
		string text = token.Text.Replace("_", "");
		if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
		{
			if (ulong.TryParse(text[2..].TrimEnd('u', 'U', 'l', 'L'), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out ulong hex))
				return EvalValue.FromPrimitive(hex);
		}
		if (long.TryParse(text.TrimEnd('u', 'U', 'l', 'L'), NumberStyles.Integer, CultureInfo.InvariantCulture, out long integer))
			return EvalValue.FromPrimitive(integer);
		if (double.TryParse(text.TrimEnd('f', 'F', 'd', 'D', 'm', 'M'), NumberStyles.Float, CultureInfo.InvariantCulture, out double real))
			return EvalValue.FromPrimitive(real);
		throw new EvalException("Unsupported literal: " + text);
	}

	private EvalValue EvaluateMemberAccess(MemberAccessExpressionSyntax member, FrameHandle frame)
	{
		string memberName = member.Name.Identifier.ValueText;
		// Static field access: Type.Field or Namespace.Type.Field.
		if (member.Expression is IdentifierNameSyntax or MemberAccessExpressionSyntax or QualifiedNameSyntax)
		{
			string prefix = member.Expression.ToString();
			if (TryResolveStaticField(prefix, memberName, frame, out var staticValue))
				return EvalValue.FromDebugValue(staticValue);
		}
		var left = EvaluateNode(member.Expression, frame);
		if (left.IsNull)
			throw new EvalException("Cannot access member '" + memberName + "' on null.");
		var unwrapped = left.DebugValue is not null ? UnwrapValue(left.DebugValue) : null;
		if (unwrapped is null && left.IsNull)
			throw new EvalException("Cannot access member '" + memberName + "' on null.");
		if (unwrapped is CorDebugArrayValue array)
		{
			if (memberName == "Length" || memberName == "Count")
				return EvalValue.FromPrimitive(array.Count, "int");
			throw new EvalException("Array has no member '" + memberName + "'.");
		}
		if (left.HasPrimitive && left.Primitive is string text)
		{
			if (memberName == "Length")
				return EvalValue.FromPrimitive(text.Length, "int");
			throw new EvalException("String has no member '" + memberName + "'.");
		}
		if (unwrapped is CorDebugObjectValue objectValue)
		{
			var classInfo = objectValue.Class;
			var metaData = classInfo.Module.GetMetaDataInterface().MetaDataImport;
			var field = FindFieldInHierarchy(metaData, classInfo.Token, memberName);
			if (field is { } f)
			{
				var value = objectValue.GetFieldValue(classInfo.Raw, f.FieldDef);
				return EvalValue.FromDebugValue(value);
			}
			throw new EvalException("Type '" + GetValueTypeName(unwrapped) + "' has no field '" + memberName + "'.");
		}
		if (TryReadPrimitive(unwrapped!, out object? primitive, out _) && primitive is not null)
		{
			if (memberName == "Length" && primitive is string s)
				return EvalValue.FromPrimitive(s.Length, "int");
		}
		throw new EvalException("Member '" + memberName + "' could not be resolved.");
	}

	private bool TryResolveStaticField(string typeName, string fieldName, FrameHandle frame, out CorDebugValue? value)
	{
		value = null;
		if (frame.Frame is null)
			return false;
		string normalizedType = typeName.Trim();
		int dot = normalizedType.LastIndexOf('.');
		string simpleName = dot >= 0 ? normalizedType[(dot + 1)..] : normalizedType;
		foreach (var module in _modulesByPath.Values.ToList())
		{
			try
			{
				var metaData = GetMetaDataForModule(NormalizePath(module.Name));
				if (metaData is null)
					continue;
				nint enumHandle = 0;
				var buffer = new mdTypeDef[128];
				while (true)
				{
					int count = metaData.EnumTypeDefs(ref enumHandle, buffer);
					for (int i = 0; i < count; i++)
					{
						var props = metaData.GetTypeDefProps(buffer[i]);
						if (!string.Equals(props.szTypeDef, simpleName, StringComparison.Ordinal) &&
							!string.Equals(props.szTypeDef, normalizedType, StringComparison.Ordinal))
							continue;
						var field = FindFieldInHierarchy(metaData, buffer[i], fieldName);
						if (field is null)
							continue;
						try
						{
							var cls = module.GetClassFromToken(buffer[i]);
							value = cls.GetStaticFieldValue(field.Value.FieldDef, frame.Frame.Raw);
							if (value is not null)
								return true;
						}
						catch
						{
						}
					}
					if (count < buffer.Length)
						break;
				}
			}
			catch
			{
			}
		}
		return false;
	}

	private EvalValue EvaluateInvocation(InvocationExpressionSyntax invocation, FrameHandle frame)
	{
		string callee = invocation.Expression switch
		{
			MemberAccessExpressionSyntax ma => ma.Name.Identifier.ValueText,
			IdentifierNameSyntax id => id.Identifier.ValueText,
			_ => "",
		};
		if (string.Equals(callee, "ToString", StringComparison.Ordinal) && !_useStringConversionFunction)
			throw new EvalException("String conversion function calls are disabled in debugger settings.");
		if (!string.Equals(callee, "ToString", StringComparison.Ordinal) && !_propertyEvalAndFunctionCalls)
			throw new EvalException("Property evaluation and function calls are disabled in debugger settings.");
		if (invocation.ArgumentList.Arguments.Count == 0 && callee == "ToString")
		{
			EvalValue target;
			if (invocation.Expression is MemberAccessExpressionSyntax targetMember)
				target = EvaluateNode(targetMember.Expression, frame);
			else
				target = EvalValue.FromPrimitive("");
			if (target.HasPrimitive)
				return EvalValue.FromPrimitive(target.Primitive is null ? "" : Convert.ToString(target.Primitive, CultureInfo.InvariantCulture) ?? "", "string");
			if (target.DebugValue is not null)
				return EvalValue.FromPrimitive(DescribeValue(target.DebugValue).Value, "string");
			return EvalValue.FromPrimitive("null", "string");
		}
		if (invocation.Expression is IdentifierNameSyntax identName && identName.Identifier.ValueText == "IsNullOrEmpty" && invocation.ArgumentList.Arguments.Count == 1)
		{
			var arg = EvaluateNode(invocation.ArgumentList.Arguments[0].Expression, frame);
			if (arg.HasPrimitive && arg.Primitive is null)
				return EvalValue.FromPrimitive(true);
			if (arg.HasPrimitive)
			{
				string? text = arg.Primitive is string s ? s : UnquoteString(FormatPrimitive(arg.Primitive));
				return EvalValue.FromPrimitive(string.IsNullOrEmpty(text));
			}
		}
		if (invocation.Expression is MemberAccessExpressionSyntax memberCall && memberCall.Name.Identifier.ValueText == "IsNullOrEmpty" &&
			invocation.ArgumentList.Arguments.Count == 1 && memberCall.Expression.ToString().EndsWith("String", StringComparison.Ordinal))
		{
			var arg = EvaluateNode(invocation.ArgumentList.Arguments[0].Expression, frame);
			if (arg.HasPrimitive && arg.Primitive is null)
				return EvalValue.FromPrimitive(true);
			if (arg.HasPrimitive)
				return EvalValue.FromPrimitive(string.IsNullOrEmpty(UnquoteString(FormatPrimitive(arg.Primitive))));
		}
		return EvaluateMethodInvocation(frame, invocation, callee);
	}

	private sealed class PendingFuncEval
	{
		public readonly ManualResetEventSlim Done = new(false);
		public volatile bool IsException;
		public volatile string? Error;
	}

	private PendingFuncEval? _pendingFuncEval;

	private partial void CompletePendingFuncEval(string? error)
	{
		var pending = _pendingFuncEval;
		if (pending is null)
			return;
		pending.IsException = error is not null;
		pending.Error = error;
		pending.Done.Set();
	}

	private EvalValue EvaluateMethodInvocation(FrameHandle frame, InvocationExpressionSyntax invocation, string callee)
	{
		var args = invocation.ArgumentList.Arguments.Select(a => EvaluateNode(a.Expression, frame)).ToList();
		if (invocation.Expression is MemberAccessExpressionSyntax memberCall)
		{
			string leftText = memberCall.Expression.ToString();
			if (TryFindTypeByName(leftText, out var staticModule, out var staticType))
			{
				var function = FindMethodForCall(staticModule!, staticType, callee);
				return InvokeFunction(frame, null, function, args, isStatic: true);
			}
			var target = EvaluateNode(memberCall.Expression, frame);
			if (target.IsNull)
				throw new EvalException("Cannot call method '" + callee + "' on null.");
			if (target.DebugValue is not null)
			{
				var unwrapped = UnwrapValue(target.DebugValue);
				if (unwrapped is CorDebugObjectValue objectValue)
				{
					var function = FindMethodForCall(objectValue.Class.Module, objectValue.Class.Token, callee);
					return InvokeFunction(frame, target, function, args, isStatic: false);
				}
			}
			throw new EvalException("Method '" + callee + "' could not be resolved on this value.");
		}
		if (invocation.Expression is IdentifierNameSyntax && frame.ILFrame is not null && frame.ModulePath is not null)
		{
			if (_modulesByPath.TryGetValue(frame.ModulePath, out var module))
			{
				var metaData = GetMetaDataForModule(frame.ModulePath);
				if (metaData is not null)
				{
					var methodProps = metaData.GetMethodProps(frame.ILFrame.FunctionToken);
					var function = FindMethodForCall(module, unchecked((int)methodProps.pClass.Value), callee);
					var thisValue = FindVariableInFrame(frame, "this");
					bool isStatic = thisValue is null;
					return InvokeFunction(frame, isStatic ? null : EvalValue.FromDebugValue(thisValue), function, args, isStatic: isStatic);
				}
			}
		}
		throw new EvalException("Method call '" + callee + "' could not be resolved.");
	}

	private bool TryFindTypeByName(string typeName, out CorDebugModule? module, out int typeToken)
	{
		module = null;
		typeToken = 0;
		string normalizedType = (typeName ?? "").Trim();
		if (normalizedType.Length == 0)
			return false;
		int dot = normalizedType.LastIndexOf('.');
		string simpleName = dot >= 0 ? normalizedType[(dot + 1)..] : normalizedType;
		foreach (var candidate in _modulesByPath.Values.ToList())
		{
			try
			{
				var metaData = GetMetaDataForModule(NormalizePath(candidate.Name));
				if (metaData is null)
					continue;
				nint enumHandle = 0;
				var buffer = new mdTypeDef[128];
				while (true)
				{
					int count = metaData.EnumTypeDefs(ref enumHandle, buffer);
					for (int i = 0; i < count; i++)
					{
						var props = metaData.GetTypeDefProps(buffer[i]);
						if (string.Equals(props.szTypeDef, simpleName, StringComparison.Ordinal) ||
							string.Equals(props.szTypeDef, normalizedType, StringComparison.Ordinal) ||
							props.szTypeDef.EndsWith("." + normalizedType, StringComparison.Ordinal))
						{
							module = candidate;
							typeToken = buffer[i].Value > int.MaxValue ? unchecked((int)buffer[i].Value) : (int)buffer[i].Value;
							return true;
						}
					}
					if (count < buffer.Length)
						break;
				}
			}
			catch
			{
			}
		}
		return false;
	}

	private CorDebugFunction FindMethodForCall(CorDebugModule module, int typeToken, string methodName)
	{
		int depth = 0;
		int currentToken = typeToken;
		while (currentToken != 0 && depth++ < 16)
		{
			try
			{
				var metaData = module.GetMetaDataInterface().MetaDataImport;
				nint enumHandle = 0;
				var buffer = new mdMethodDef[128];
				while (true)
				{
					int count = metaData.EnumMethods(ref enumHandle, new mdTypeDef(currentToken), buffer);
					for (int i = 0; i < count; i++)
					{
						try
						{
							var props = metaData.GetMethodProps(buffer[i]);
							if (string.Equals(props.szMethod, methodName, StringComparison.Ordinal))
								return module.GetFunctionFromToken(buffer[i]);
						}
						catch
						{
						}
					}
					if (count < buffer.Length)
						break;
				}
				var typeProps = metaData.GetTypeDefProps(new mdTypeDef(currentToken));
				if (typeProps.ptkExtends.Type == CorTokenType.mdtTypeDef && typeProps.ptkExtends.Value != 0)
				{
					currentToken = (int)typeProps.ptkExtends.Value;
					continue;
				}
			}
			catch
			{
			}
			break;
		}
		throw new EvalException("Method '" + methodName + "' was not found on the target type.");
	}

	private EvalValue InvokeFunction(FrameHandle frame, EvalValue? target, CorDebugFunction function, List<EvalValue> args, bool isStatic)
	{
		if (_process is null)
			throw new EvalException("No active ICorDebug process.");
		var thread = frame.Thread ?? GetThreadById(frame.ThreadId) ?? _process.Threads.FirstOrDefault();
		if (thread is null)
			throw new EvalException("The stopped thread is not available for evaluation.");
		var eval = thread.CreateEval();
		var rawArgs = new List<ICorDebugValue>();
		if (!isStatic)
		{
			if (target?.DebugValue is null)
				throw new EvalException("Instance method invocation requires a target object.");
			rawArgs.Add(target.DebugValue.Raw);
		}
		foreach (var argument in args)
		{
			if (argument.DebugValue is not null)
			{
				rawArgs.Add(argument.DebugValue.Raw);
				continue;
			}
			if (argument.IsNull || (argument.HasPrimitive && argument.Primitive is null))
			{
				var nullValue = eval.CreateValue(CorElementType.Class, null!);
				rawArgs.Add(nullValue.Raw);
				continue;
			}
			if (argument.HasPrimitive && argument.Primitive is string text)
			{
				var stringValue = CreateStringValueForEval(thread, text);
				if (stringValue is null)
					throw new EvalException("Could not create a string argument for the method call.");
				rawArgs.Add(stringValue.Raw);
				continue;
			}
			if (argument.HasPrimitive && argument.Primitive is not null)
			{
				var created = eval.CreateValue(GetCorElementTypeForValue(argument.Primitive), null!);
				var bytes = ParsePrimitiveText(created.Type, created.Size, Convert.ToString(argument.Primitive, CultureInfo.InvariantCulture) ?? "");
				if (bytes is null && argument.Primitive is bool b)
					bytes = new[] { b ? (byte)1 : (byte)0 };
				if (bytes is null)
					throw new EvalException("Could not convert argument to " + created.Type + ".");
				if (created is CorDebugGenericValue generic)
				{
					nint ptr = Marshal.AllocHGlobal(bytes.Length);
					try
					{
						Marshal.Copy(bytes, 0, ptr, bytes.Length);
						generic.SetValue(ptr);
					}
					finally
					{
						Marshal.FreeHGlobal(ptr);
					}
				}
				rawArgs.Add(created.Raw);
				continue;
			}
			throw new EvalException("Unsupported argument value for method invocation.");
		}

		var pending = new PendingFuncEval();
		_pendingFuncEval = pending;
		List<CorDebugFunctionBreakpoint> suspendedBreakpoints;
		lock (_gate)
			suspendedBreakpoints = _activeBreakpoints.ToList();
		foreach (var bp in suspendedBreakpoints)
		{
			try { bp.Activate(false); } catch { }
		}
		try
		{
			eval.CallFunction(function.Raw, rawArgs.Count, rawArgs.ToArray());
			RequestContinue();
			if (!pending.Done.Wait(TimeSpan.FromSeconds(10)))
			{
				try { eval.Abort(); } catch { }
				throw new EvalException("Function evaluation timed out.");
			}
			if (pending.IsException)
				throw new EvalException(pending.Error ?? "Function evaluation threw an exception.");
			CorDebugValue? result = null;
			try { result = eval.Result; } catch { }
			return result is null ? EvalValue.FromPrimitive(null) : EvalValue.FromDebugValue(result);
		}
		catch (EvalException)
		{
			throw;
		}
		catch (Exception ex)
		{
			throw new EvalException(ex.Message);
		}
		finally
		{
			_pendingFuncEval = null;
			foreach (var bp in suspendedBreakpoints)
			{
				lock (_gate)
				{
					if (!_activeBreakpoints.Contains(bp))
						continue;
				}
				try { bp.Activate(true); } catch { }
			}
		}
	}

	private CorDebugValue? CreateStringValueForEval(CorDebugThread thread, string text)
	{
		if (_process is null)
			return null;
		var eval = thread.CreateEval();
		var pending = new PendingFuncEval();
		_pendingFuncEval = pending;
		try
		{
			eval.NewString(text);
			RequestContinue();
			if (!pending.Done.Wait(TimeSpan.FromSeconds(10)))
				return null;
			if (pending.IsException)
				return null;
			return eval.Result;
		}
		catch
		{
			return null;
		}
		finally
		{
			_pendingFuncEval = null;
		}
	}

	private static CorElementType GetCorElementTypeForValue(object value) => value switch
	{
		bool => CorElementType.Boolean,
		char => CorElementType.Char,
		sbyte => CorElementType.I1,
		byte => CorElementType.U1,
		short => CorElementType.I2,
		ushort => CorElementType.U2,
		int => CorElementType.I4,
		uint => CorElementType.U4,
		long => CorElementType.I8,
		ulong => CorElementType.U8,
		float => CorElementType.R4,
		double => CorElementType.R8,
		_ => CorElementType.I4,
	};

	private static string UnquoteString(string text)
	{
		if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
		{
			string inner = text[1..^1].Replace("\\n", "\n").Replace("\\r", "\r").Replace("\\t", "\t").Replace("\\\"", "\"").Replace("\\\\", "\\");
			return inner;
		}
		return text;
	}

	private EvalValue EvaluateBinary(BinaryExpressionSyntax binary, FrameHandle frame)
	{
		if (binary.IsKind(SyntaxKind.CoalesceExpression))
		{
			var leftCoalesce = EvaluateNode(binary.Left, frame);
			if (leftCoalesce.IsNull || leftCoalesce.DebugValue is CorDebugReferenceValue rv && rv.IsNull)
				return EvaluateNode(binary.Right, frame);
			return leftCoalesce;
		}
		if (binary.IsKind(SyntaxKind.LogicalAndExpression))
		{
			var leftAnd = EvaluateNode(binary.Left, frame);
			if (!ToBoolean(leftAnd))
				return EvalValue.FromPrimitive(false);
			return EvalValue.FromPrimitive(ToBoolean(EvaluateNode(binary.Right, frame)));
		}
		if (binary.IsKind(SyntaxKind.LogicalOrExpression))
		{
			var leftOr = EvaluateNode(binary.Left, frame);
			if (ToBoolean(leftOr))
				return EvalValue.FromPrimitive(true);
			return EvalValue.FromPrimitive(ToBoolean(EvaluateNode(binary.Right, frame)));
		}
		var left = EvaluateNode(binary.Left, frame);
		var right = EvaluateNode(binary.Right, frame);
		object? l = ToPrimitive(left);
		object? r = ToPrimitive(right);
		switch (binary.Kind())
		{
			case SyntaxKind.EqualsExpression:
				return EvalValue.FromPrimitive(AreEqual(left, right, l, r));
			case SyntaxKind.NotEqualsExpression:
				return EvalValue.FromPrimitive(!AreEqual(left, right, l, r));
			case SyntaxKind.AddExpression:
				if (l is string || r is string)
					return EvalValue.FromPrimitive(FormatConcatenated(left, l) + FormatConcatenated(right, r));
				return NumericBinary(l, r, (a, b) => a + b);
			case SyntaxKind.SubtractExpression:
				return NumericBinary(l, r, (a, b) => a - b);
			case SyntaxKind.MultiplyExpression:
				return NumericBinary(l, r, (a, b) => a * b);
			case SyntaxKind.DivideExpression:
				return NumericBinary(l, r, (a, b) => b == 0 ? throw new EvalException("Division by zero.") : a / b);
			case SyntaxKind.ModuloExpression:
				return NumericBinary(l, r, (a, b) => b == 0 ? throw new EvalException("Division by zero.") : a % b);
			case SyntaxKind.LessThanExpression:
				return EvalValue.FromPrimitive(Compare(l, r) < 0);
			case SyntaxKind.LessThanOrEqualExpression:
				return EvalValue.FromPrimitive(Compare(l, r) <= 0);
			case SyntaxKind.GreaterThanExpression:
				return EvalValue.FromPrimitive(Compare(l, r) > 0);
			case SyntaxKind.GreaterThanOrEqualExpression:
				return EvalValue.FromPrimitive(Compare(l, r) >= 0);
			case SyntaxKind.BitwiseAndExpression:
				return EvalValue.FromPrimitive((long)ToInt64(l) & ToInt64(r));
			case SyntaxKind.BitwiseOrExpression:
				return EvalValue.FromPrimitive((long)ToInt64(l) | ToInt64(r));
			case SyntaxKind.ExclusiveOrExpression:
				return EvalValue.FromPrimitive((long)ToInt64(l) ^ ToInt64(r));
			case SyntaxKind.LeftShiftExpression:
				return EvalValue.FromPrimitive(ToInt64(l) << (int)ToInt64(r));
			case SyntaxKind.RightShiftExpression:
				return EvalValue.FromPrimitive(ToInt64(l) >> (int)ToInt64(r));
			default:
				throw new EvalException("Unsupported binary operator: " + binary.Kind());
		}
	}

	private EvalValue EvaluatePrefixUnary(PrefixUnaryExpressionSyntax prefix, FrameHandle frame)
	{
		var operand = EvaluateNode(prefix.Operand, frame);
		switch (prefix.Kind())
		{
			case SyntaxKind.LogicalNotExpression:
				return EvalValue.FromPrimitive(!ToBoolean(operand));
			case SyntaxKind.UnaryMinusExpression:
				return NumericUnary(operand, v => -v);
			case SyntaxKind.UnaryPlusExpression:
				return EvalValue.FromPrimitive(ToPrimitive(operand));
			case SyntaxKind.BitwiseNotExpression:
				return EvalValue.FromPrimitive(~ToInt64(ToPrimitive(operand)));
			default:
				throw new EvalException("Unsupported unary operator: " + prefix.Kind());
		}
	}

	private EvalValue EvaluatePostfixUnary(PostfixUnaryExpressionSyntax postfix, FrameHandle frame)
	{
		throw new EvalException("Increment/decrement updates are not supported inside evaluation.");
	}

	private object? ToPrimitive(EvalValue value)
	{
		if (value.HasPrimitive)
			return value.Primitive;
		if (value.DebugValue is null)
			return null;
		if (TryReadPrimitive(value.DebugValue, out object? primitive, out _))
			return primitive;
		return DescribeValue(value.DebugValue).Value;
	}

	private static bool ToBoolean(EvalValue value)
	{
		if (value.IsNull)
			return false;
		object? primitive = value.HasPrimitive ? value.Primitive : null;
		if (!value.HasPrimitive && value.DebugValue is not null)
		{
			if (TryReadPrimitive(value.DebugValue, out primitive, out _) == false)
				return false;
		}
		return ToBooleanPrimitive(primitive);
	}

	private static bool ToBooleanPrimitive(object? value)
	{
		return value switch
		{
			null => false,
			bool b => b,
			string s => s.Length > 0,
			sbyte sb => sb != 0,
			byte b => b != 0,
			short s => s != 0,
			ushort us => us != 0,
			int i => i != 0,
			uint ui => ui != 0,
			long l => l != 0,
			ulong ul => ul != 0,
			float f => f != 0,
			double d => d != 0,
			decimal m => m != 0,
			char c => c != '\0',
			_ => true,
		};
	}

	private static bool AreEqual(EvalValue left, EvalValue right, object? l, object? r)
	{
		if (left.IsNull || right.IsNull || l is null || r is null)
			return (left.IsNull || l is null) && (right.IsNull || r is null);
		if (l is string || r is string)
			return string.Equals(l?.ToString(), r?.ToString(), StringComparison.Ordinal);
		if (IsNumeric(l) && IsNumeric(r))
			return Convert.ToDouble(l, CultureInfo.InvariantCulture) == Convert.ToDouble(r, CultureInfo.InvariantCulture);
		return Equals(l, r);
	}

	private static bool IsNumeric(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or decimal;

	private static int Compare(object? left, object? right)
	{
		if (left is null || right is null)
			throw new EvalException("Cannot compare null values.");
		if (left is string || right is string)
			return string.CompareOrdinal(Convert.ToString(left, CultureInfo.InvariantCulture), Convert.ToString(right, CultureInfo.InvariantCulture));
		return Convert.ToDouble(left, CultureInfo.InvariantCulture).CompareTo(Convert.ToDouble(right, CultureInfo.InvariantCulture));
	}

	private static long ToInt64(object? value)
	{
		if (value is null)
			throw new EvalException("Cannot convert null to an integer.");
		if (value is bool b)
			return b ? 1 : 0;
		return Convert.ToInt64(value, CultureInfo.InvariantCulture);
	}

	private EvalValue NumericBinary(object? left, object? right, Func<double, double, double> op)
	{
		if (left is null || right is null)
			throw new EvalException("Operator cannot be applied to null.");
		if (!IsNumeric(left) || !IsNumeric(right))
			throw new EvalException("Operator requires numeric operands.");
		bool integral = left is not (float or double or decimal) && right is not (float or double or decimal);
		double a = Convert.ToDouble(left, CultureInfo.InvariantCulture);
		double b = Convert.ToDouble(right, CultureInfo.InvariantCulture);
		double result = op(a, b);
		if (integral && result >= long.MinValue && result <= long.MaxValue)
			return EvalValue.FromPrimitive((long)result);
		return EvalValue.FromPrimitive(result);
	}

	private EvalValue NumericUnary(EvalValue operand, Func<double, double> op)
	{
		object? primitive = ToPrimitive(operand);
		if (primitive is null || !IsNumeric(primitive))
			throw new EvalException("Unary operator requires a numeric operand.");
		double result = op(Convert.ToDouble(primitive, CultureInfo.InvariantCulture));
		if (primitive is not (float or double or decimal))
			return EvalValue.FromPrimitive((long)result);
		return EvalValue.FromPrimitive(result);
	}

	private static string FormatConcatenated(EvalValue value, object? primitive)
	{
		if (value.HasPrimitive)
			return primitive is null ? "" : primitive is string s ? s : Convert.ToString(primitive, CultureInfo.InvariantCulture) ?? "";
		if (value.DebugValue is not null)
		{
			if (TryReadPrimitive(value.DebugValue, out object? p, out _) && p is not null)
				return p is string s ? s : FormatPrimitive(p);
		}
		return "";
	}

	private CorDebugValue? GetElementValue(EvalValue left, EvalValue index)
	{
		object? idx = ToPrimitive(index);
		long position = ToInt64(idx);
		var unwrapped = left.DebugValue is not null ? UnwrapValue(left.DebugValue) : null;
		if (unwrapped is CorDebugArrayValue array)
		{
			if (position < 0 || position >= array.Count)
				return null;
			return array.GetElementAtPosition((int)position);
		}
		if (left.HasPrimitive && left.Primitive is string text && position >= 0 && position < text.Length)
			return null;
		return null;
	}

	private partial bool IsTruthy(DebugEvaluateResult eval)
	{
		if (!eval.Success || eval.Result is null)
			return false;
		string result = eval.Result.Trim();
		if (bool.TryParse(result, out bool flag))
			return flag;
		if (result is "null")
			return false;
		if (double.TryParse(result.TrimEnd('f', 'F', 'd', 'D', 'm', 'M'), NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
			return number != 0;
		return true;
	}

	private partial string FormatTracepointMessage(string template, CorDebugThread? thread)
	{
		if (thread is null)
			return template;
		var frame = TryGetTopFrame(thread);
		if (frame is null)
			return template;
		FrameHandle? handle = null;
		try
		{
			// Build a frame handle without inserting it into the persistent stack-frame table.
			foreach (var chain in thread.Chains)
			{
				if (!chain.IsManaged)
					continue;
				foreach (var candidate in chain.Frames)
				{
					if (candidate is null)
						continue;
					BuildFrameInfo(candidate, out var created);
					created.Thread = thread;
					handle = created;
					break;
				}
				if (handle is not null)
					break;
			}
		}
		catch
		{
		}
		if (handle is null)
			return template;
		return Regex.Replace(template, @"\{([^{}]+)\}", match =>
		{
			var eval = EvaluateForFrame(handle, match.Groups[1].Value, _evaluatorLanguage);
			if (!eval.Success)
				return "<error: " + (eval.Error ?? "unknown") + ">";
			return eval.Result ?? "null";
		});
	}
}
#endif
