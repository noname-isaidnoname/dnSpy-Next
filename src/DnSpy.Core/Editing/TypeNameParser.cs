using System.Text;
using dnlib.DotNet;

namespace DnSpy.Core;

/// <summary>Thrown when a type name entered as text cannot be parsed or resolved.</summary>
public sealed class TypeNameParseException : Exception
{
	public TypeNameParseException(string message) : base(message) { }
}

/// <summary>
/// Resolves C#-style type names and signature text (primitives, <c>System.Int32</c>, arrays,
/// pointers, byrefs, nullable value types, generic instances, generic parameters, nested types
/// and <c>Namespace.Type, Assembly</c>) into dnlib signatures for a module.
/// </summary>
public sealed class TypeNameParserContext
{
	private static readonly Dictionary<string, string> NonGenericAliases = new(StringComparer.Ordinal)
	{
		["System.EventArgs"] = "System.EventArgs",
		["EventHandler"] = "System.EventHandler",
		["EventArgs"] = "System.EventArgs",
		["Type"] = "System.Type",
		["Attribute"] = "System.Attribute",
		["Exception"] = "System.Exception",
		["IDisposable"] = "System.IDisposable",
		["Array"] = "System.Array",
		["Delegate"] = "System.Delegate",
		["MulticastDelegate"] = "System.MulticastDelegate",
		["ValueType"] = "System.ValueType",
		["Enum"] = "System.Enum",
		["Uri"] = "System.Uri",
		["Version"] = "System.Version",
		["DateTime"] = "System.DateTime",
		["DateTimeOffset"] = "System.DateTimeOffset",
		["TimeSpan"] = "System.TimeSpan",
		["Guid"] = "System.Guid",
		["Decimal"] = "System.Decimal",
		["StringBuilder"] = "System.Text.StringBuilder",
		["CultureInfo"] = "System.Globalization.CultureInfo",
		["Stream"] = "System.IO.Stream",
		["MemoryStream"] = "System.IO.MemoryStream",
		["CancellationToken"] = "System.Threading.CancellationToken",
		["Task"] = "System.Threading.Tasks.Task",
		["ValueTask"] = "System.Threading.Tasks.ValueTask",
		["Object"] = "System.Object",
		["String"] = "System.String",
		["Int32"] = "System.Int32",
		["Int64"] = "System.Int64",
		["Boolean"] = "System.Boolean",
		["Double"] = "System.Double",
		["Single"] = "System.Single",
		["Byte"] = "System.Byte",
		["Char"] = "System.Char",
		["Void"] = "System.Void",
	};

	private static readonly Dictionary<string, (string Namespace, int Arity, bool IsValueType)> GenericAliases = new(StringComparer.Ordinal)
	{
		["Nullable"] = ("System", 1, true),
		["Action"] = ("System", 1, false),
		["Action`1"] = ("System", 1, false),
		["Action`2"] = ("System", 2, false),
		["Action`3"] = ("System", 3, false),
		["Action`4"] = ("System", 4, false),
		["Func"] = ("System", 1, false),
		["Func`1"] = ("System", 1, false),
		["Func`2"] = ("System", 2, false),
		["Func`3"] = ("System", 3, false),
		["Func`4"] = ("System", 4, false),
		["Predicate"] = ("System", 1, false),
		["Comparison"] = ("System", 1, false),
		["EventHandler"] = ("System", 1, false),
		["EventHandler`1"] = ("System", 1, false),
		["IEnumerable"] = ("System.Collections.Generic", 1, false),
		["IEnumerator"] = ("System.Collections.Generic", 1, false),
		["IReadOnlyList"] = ("System.Collections.Generic", 1, false),
		["IReadOnlyCollection"] = ("System.Collections.Generic", 1, false),
		["IList"] = ("System.Collections.Generic", 1, false),
		["ICollection"] = ("System.Collections.Generic", 1, false),
		["IAsyncEnumerable"] = ("System.Collections.Generic", 1, false),
		["IAsyncEnumerator"] = ("System.Collections.Generic", 1, false),
		["List"] = ("System.Collections.Generic", 1, false),
		["Dictionary"] = ("System.Collections.Generic", 2, false),
		["IDictionary"] = ("System.Collections.Generic", 2, false),
		["HashSet"] = ("System.Collections.Generic", 1, false),
		["Queue"] = ("System.Collections.Generic", 1, false),
		["Stack"] = ("System.Collections.Generic", 1, false),
		["KeyValuePair"] = ("System.Collections.Generic", 2, true),
		["Task"] = ("System.Threading.Tasks", 1, false),
		["ValueTask"] = ("System.Threading.Tasks", 1, true),
		["ConcurrentDictionary"] = ("System.Collections.Concurrent", 2, false),
		["List`1"] = ("System.Collections.Generic", 1, false),
		["Dictionary`2"] = ("System.Collections.Generic", 2, false),
		["IEnumerable`1"] = ("System.Collections.Generic", 1, false),
		["Task`1"] = ("System.Threading.Tasks", 1, false),
	};

	private static readonly HashSet<string> KnownValueTypeFullNames = new(StringComparer.Ordinal)
	{
		"System.ValueType", "System.Enum", "System.Boolean", "System.Char", "System.SByte", "System.Byte",
		"System.Int16", "System.UInt16", "System.Int32", "System.UInt32", "System.Int64", "System.UInt64",
		"System.Single", "System.Double", "System.Decimal", "System.IntPtr", "System.UIntPtr",
		"System.DateTime", "System.DateTimeOffset", "System.TimeSpan", "System.Guid", "System.Nullable`1",
		"System.TypedReference", "System.RuntimeTypeHandle", "System.RuntimeMethodHandle",
		"System.RuntimeFieldHandle", "System.Threading.CancellationToken", "System.Threading.Tasks.ValueTask",
		"System.Threading.Tasks.ValueTask`1", "System.Collections.Generic.KeyValuePair`2", "System.Index",
		"System.Range", "System.Half", "System.Int128", "System.UInt128",
	};

	private readonly Dictionary<string, TypeDef> _typeDefsByFull = new(StringComparer.Ordinal);
	private readonly Dictionary<string, ITypeDefOrRef> _typeRefsByFull = new(StringComparer.Ordinal);
	private readonly Dictionary<string, List<ITypeDefOrRef>> _bySimpleName = new(StringComparer.Ordinal);

	public ModuleDef Module { get; }
	public TypeDef? OwnerType { get; set; }
	public MethodDef? OwnerMethod { get; set; }

	public TypeNameParserContext(ModuleDef module, TypeDef? ownerType = null, MethodDef? ownerMethod = null)
	{
		Module = module ?? throw new ArgumentNullException(nameof(module));
		OwnerType = ownerType;
		OwnerMethod = ownerMethod;
		BuildLookups();
	}

	private void BuildLookups()
	{
		foreach (var td in Module.GetTypes())
		{
			var full = GetTypeDefFullName(td);
			AddTypeDefKey(full, td);
			AddTypeDefKey(full.Replace('.', '/'), td);
			if (td.DeclaringType is not null)
				AddTypeDefKey(GetTypeDefFullName(td, withNamespace: false), td);
			var simple = td.Name?.String ?? "";
			AddSimple(simple, td);
		}
		foreach (var tr in Module.GetTypeRefs())
		{
			var full = GetTypeRefFullName(tr);
			_typeRefsByFull.TryAdd(full, tr);
			_typeRefsByFull.TryAdd(full.Replace('.', '/'), tr);
			var simple = tr.Name?.String ?? "";
			AddSimple(simple, tr);
		}
	}

	private void AddTypeDefKey(string key, TypeDef td)
	{
		if (key.Length == 0)
			return;
		_typeDefsByFull.TryAdd(key, td);
		_typeDefsByFull.TryAdd(key.Replace('/', '.'), td);
	}

	private void AddSimple(string name, ITypeDefOrRef tdr)
	{
		if (name.Length == 0)
			return;
		if (!_bySimpleName.TryGetValue(name, out var list))
			_bySimpleName[name] = list = new List<ITypeDefOrRef>();
		list.Add(tdr);
	}

	private static string GetTypeDefFullName(TypeDef td, bool withNamespace = true)
	{
		var sb = new StringBuilder();
		AppendTypeDefName(sb, td, withNamespace);
		return sb.ToString();
	}

	private static void AppendTypeDefName(StringBuilder sb, TypeDef td, bool withNamespace)
	{
		if (td.DeclaringType is not null)
		{
			AppendTypeDefName(sb, td.DeclaringType, withNamespace: false);
			sb.Append('.');
			sb.Append(td.Name?.String ?? "");
			return;
		}
		if (withNamespace && td.Namespace is { } ns && ns.String.Length > 0)
		{
			sb.Append(ns.String);
			sb.Append('.');
		}
		sb.Append(td.Name?.String ?? "");
	}

	private static string GetTypeRefFullName(TypeRef tr)
	{
		if (tr.DeclaringType is not null)
			return GetTypeRefFullName(tr.DeclaringType) + "." + (tr.Name?.String ?? "");
		var ns = tr.Namespace?.String ?? "";
		return ns.Length == 0 ? tr.Name?.String ?? "" : ns + "." + (tr.Name?.String ?? "");
	}

	public TypeSig ParseTypeSig(string? text, bool allowVoid = false)
	{
		if (string.IsNullOrWhiteSpace(text))
			throw new TypeNameParseException("A type name is required.");
		SplitAssemblyQualifier(text.Trim(), out var typeText, out var assemblyName);
		var parser = new Parser(this, typeText, assemblyName);
		var sig = parser.ParseType(allowVoid);
		parser.EnsureEnd();
		if (!allowVoid && sig.RemovePinnedAndModifiers() is CorLibTypeSig { ElementType: ElementType.Void })
			throw new TypeNameParseException("System.Void is only valid as a return type.");
		return sig;
	}

	public bool TryParseTypeSig(string? text, bool allowVoid, out TypeSig? sig, out string? error)
	{
		try
		{
			sig = ParseTypeSig(text, allowVoid);
			error = null;
			return true;
		}
		catch (TypeNameParseException ex)
		{
			sig = null;
			error = ex.Message;
			return false;
		}
	}

	public ITypeDefOrRef ParseTypeDefOrRef(string? text)
	{
		var sig = ParseTypeSig(text, allowVoid: false);
		var tdr = ToTypeDefOrRef(sig);
		if (tdr is null)
			throw new TypeNameParseException($"'{text}' cannot be used as a type reference.");
		return tdr;
	}

	private ITypeDefOrRef? ToTypeDefOrRef(TypeSig sig)
	{
		sig = sig.RemovePinnedAndModifiers();
		if (sig is TypeDefOrRefSig tdrSig)
			return tdrSig.TypeDefOrRef;
		if (sig is GenericInstSig gi)
			return new TypeSpecUser(sig);
		if (sig is ArraySigBase or PtrSig or FnPtrSig)
			return new TypeSpecUser(sig);
		return sig is GenericVar or GenericMVar ? new TypeSpecUser(sig) : null;
	}

	private static void SplitAssemblyQualifier(string text, out string typeText, out string? assemblyName)
	{
		var depth = 0;
		for (var i = 0; i < text.Length; i++)
		{
			var ch = text[i];
			if (ch is '<' or '[' or '(') depth++;
			else if (ch is '>' or ']' or ')') depth = Math.Max(0, depth - 1);
			else if (ch == ',' && depth == 0)
			{
				typeText = text[..i].Trim();
				assemblyName = text[(i + 1)..].Trim();
				if (assemblyName.Length == 0)
					assemblyName = null;
				// Strip optional Version/Culture/PublicKeyToken qualifiers after the assembly name.
				var comma = assemblyName?.IndexOf(',') ?? -1;
				if (comma >= 0)
					assemblyName = assemblyName![..comma].Trim();
				return;
			}
		}
		typeText = text;
		assemblyName = null;
	}

	private sealed class Segment
	{
		public string Name = "";
		public List<TypeSig> Args = new();
	}

	private sealed class Parser
	{
		private readonly TypeNameParserContext _ctx;
		private readonly string _text;
		private readonly string? _assemblyName;
		private int _pos;

		public Parser(TypeNameParserContext ctx, string text, string? assemblyName)
		{
			_ctx = ctx;
			_text = text;
			_assemblyName = assemblyName;
		}

		public void EnsureEnd()
		{
			SkipWs();
			if (_pos < _text.Length)
				throw Error($"Unexpected text '{_text[_pos..]}'.");
		}

		private TypeNameParseException Error(string message)
		{
			if (message.StartsWith("Unexpected", StringComparison.Ordinal))
				return new TypeNameParseException($"Invalid type name '{_text}': {message}");
			return new TypeNameParseException(message);
		}

		private char Peek => _pos < _text.Length ? _text[_pos] : '\0';

		private void SkipWs()
		{
			while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos]))
				_pos++;
		}

		private bool ConsumeKeyword(string keyword)
		{
			SkipWs();
			if (_pos + keyword.Length > _text.Length)
				return false;
			if (!string.Equals(_text.Substring(_pos, keyword.Length), keyword, StringComparison.Ordinal))
				return false;
			var end = _pos + keyword.Length;
			if (end < _text.Length && IsIdentPart(_text[end]))
				return false;
			_pos = end;
			SkipWs();
			return true;
		}

		private bool TryConsumeKeyword(string keyword)
		{
			var save = _pos;
			if (ConsumeKeyword(keyword))
				return true;
			_pos = save;
			return false;
		}

		private ITypeDefOrRef ToTypeDefOrRef(TypeSig sig)
		{
			sig = sig.RemovePinnedAndModifiers();
			if (sig is TypeDefOrRefSig tdrSig)
				return tdrSig.TypeDefOrRef;
			return new TypeSpecUser(sig);
		}

		private ITypeDefOrRef ParseModifierType()
		{
			SkipWs();
			if (Peek != '(')
				throw Error("Expected '(' after modifier keyword.");
			_pos++;
			var modSig = ParseType(allowVoid: false);
			SkipWs();
			if (Peek != ')')
				throw Error("Expected ')' after modifier type.");
			_pos++;
			return ToTypeDefOrRef(modSig);
		}

		public TypeSig ParseType(bool allowVoid)
		{
			SkipWs();
			if (ConsumeKeyword("pinned"))
			{
				var inner = ParseType(allowVoid);
				return new PinnedSig(inner);
			}
			if (ConsumeKeyword("modreq"))
			{
				var mod = ParseModifierType();
				var inner = ParseType(allowVoid);
				return new CModReqdSig(mod, inner);
			}
			if (ConsumeKeyword("modopt"))
			{
				var mod = ParseModifierType();
				var inner = ParseType(allowVoid);
				return new CModOptSig(mod, inner);
			}
			if (ConsumeKeyword("ref") || ConsumeKeyword("out") || ConsumeKeyword("in"))
			{
				var inner = ParseType(allowVoid: false);
				return new ByRefSig(inner);
			}
			if (ConsumeKeyword("params"))
				return ParseType(allowVoid);
			SkipWs();
			TypeSig sig;
			if (TryParseDelegatePointer(out var fnPtrSig))
			{
				sig = fnPtrSig;
			}
			else if (TryParseFnPtr(out var explicitFnPtr))
			{
				sig = explicitFnPtr;
			}
			else if (Peek == '!')
			{
				sig = ParseBangGeneric();
			}
			else
			{
				sig = ParseNamedType(allowVoid);
			}
			while (true)
			{
				SkipWs();
				if (Peek == '*')
				{
					_pos++;
					sig = new PtrSig(sig);
					continue;
				}
				if (Peek == '&')
				{
					_pos++;
					sig = new ByRefSig(sig);
					continue;
				}
				if (Peek == '?')
				{
					_pos++;
					sig = MakeNullable(sig);
					continue;
				}
				if (Peek == '[')
				{
					sig = ParseArraySuffix(sig);
					continue;
				}
				if (TryConsumeKeyword("pinned"))
				{
					sig = new PinnedSig(sig);
					continue;
				}
				if (TryConsumeKeyword("modreq"))
				{
					SkipWs();
					if (Peek != '(')
						throw Error("Expected '(' after modifier keyword.");
					_pos++;
					var modSig = ParseType(allowVoid: false);
					SkipWs();
					if (Peek != ')')
						throw Error("Expected ')' after modifier type.");
					_pos++;
					sig = new CModReqdSig(ToTypeDefOrRef(modSig), sig);
					continue;
				}
				if (TryConsumeKeyword("modopt"))
				{
					SkipWs();
					if (Peek != '(')
						throw Error("Expected '(' after modifier keyword.");
					_pos++;
					var modSig = ParseType(allowVoid: false);
					SkipWs();
					if (Peek != ')')
						throw Error("Expected ')' after modifier type.");
					_pos++;
					sig = new CModOptSig(ToTypeDefOrRef(modSig), sig);
					continue;
				}
				break;
			}
			return sig;
		}

		private void Expect(char ch)
		{
			SkipWs();
			if (Peek != ch)
				throw Error($"Expected '{ch}' at position {_pos}.");
			_pos++;
		}

		private static CallingConvention ParseCallingConventionName(string name) => name.Trim().ToLowerInvariant() switch
		{
			"" or "default" or "managed" => CallingConvention.Default,
			"c" or "cdecl" => CallingConvention.C,
			"stdcall" => CallingConvention.StdCall,
			"thiscall" => CallingConvention.ThisCall,
			"fastcall" => CallingConvention.FastCall,
			"vararg" => CallingConvention.VarArg,
			"unmanaged" => CallingConvention.Unmanaged,
			"nativevararg" => CallingConvention.NativeVarArg,
			_ => throw new TypeNameParseException($"Unknown calling convention '{name}'."),
		};

		private bool TryParseDelegatePointer(out TypeSig sig)
		{
			sig = null!;
			var save = _pos;
			if (!ConsumeKeyword("delegate"))
			{
				_pos = save;
				return false;
			}
			SkipWs();
			if (Peek != '*')
			{
				_pos = save;
				return false;
			}
			_pos++;
			SkipWs();
			var convStart = _pos;
			while (_pos < _text.Length && _text[_pos] != '<')
				_pos++;
			if (_pos >= _text.Length)
				throw Error("Expected '<' after delegate*.");
			var convSpec = _text[convStart.._pos].Trim();
			var conv = CallingConvention.Default;
			if (convSpec.Length > 0)
			{
				var bracket = convSpec.IndexOf('[');
				var name = bracket >= 0 ? convSpec[..bracket].Trim() : convSpec;
				if (name.Equals("unmanaged", StringComparison.OrdinalIgnoreCase))
				{
					conv = CallingConvention.C;
					if (bracket >= 0)
					{
						var end = convSpec.IndexOf(']', bracket);
						if (end < 0)
							throw Error("Unterminated unmanaged calling convention.");
						var inner = convSpec[(bracket + 1)..end];
						var first = inner.Split(',')[0].Trim();
						conv = ParseCallingConventionName(first) == CallingConvention.Unmanaged ? CallingConvention.C : ParseCallingConventionName(first);
					}
				}
				else
				{
					conv = ParseCallingConventionName(name);
				}
			}
			_pos++; // '<'
			var types = new List<TypeSig>();
			while (true)
			{
				SkipWs();
				if (Peek == '>')
					throw Error("Empty delegate* type list.");
				types.Add(ParseType(allowVoid: true));
				SkipWs();
				if (Peek == ',')
				{
					_pos++;
					continue;
				}
				if (Peek == '>')
				{
					_pos++;
					break;
				}
				throw Error($"Expected ',' or '>' in delegate* type list at position {_pos}.");
			}
			if (types.Count == 0)
				throw Error("A delegate* type requires a return type.");
			var msig = new MethodSig(conv);
			msig.RetType = types[^1];
			for (var i = 0; i < types.Count - 1; i++)
				msig.Params.Add(types[i]);
			sig = new FnPtrSig(msig);
			return true;
		}

		private bool TryParseFnPtr(out TypeSig sig)
		{
			sig = null!;
			var save = _pos;
			if (!ConsumeKeyword("fnptr"))
			{
				_pos = save;
				return false;
			}
			var conv = (CallingConvention)0;
			var hasConv = false;
			uint? genCount = null;
			var hasThis = false;
			var explicitThis = false;
			int? sentinel = null;
			SkipWs();
			if (Peek == '[')
			{
				_pos++;
				var flagsStart = _pos;
				var depth = 1;
				while (_pos < _text.Length && depth > 0)
				{
					if (_text[_pos] == '[') depth++;
					else if (_text[_pos] == ']') depth--;
					if (depth == 0)
						break;
					_pos++;
				}
				if (depth != 0)
					throw Error("Unterminated fnptr flag list.");
				var flagsText = _text[flagsStart.._pos];
				_pos++; // ']'
				foreach (var rawFlag in flagsText.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
				{
					var flag = rawFlag.Trim();
					if (flag.Length == 0)
						continue;
					var eq = flag.IndexOf('=');
					var key = (eq >= 0 ? flag[..eq] : flag).Trim();
					var val = eq >= 0 ? flag[(eq + 1)..].Trim() : "";
					if (key.Equals("HasThis", StringComparison.OrdinalIgnoreCase))
						hasThis = true;
					else if (key.Equals("ExplicitThis", StringComparison.OrdinalIgnoreCase))
						explicitThis = true;
					else if (key.Equals("Generic", StringComparison.OrdinalIgnoreCase))
					{
						hasConv = true;
						conv |= CallingConvention.Generic;
						if (val.Length > 0)
						{
							if (!uint.TryParse(val, out var parsedGen))
								throw Error($"Invalid generic parameter count '{val}'.");
							genCount = parsedGen;
						}
					}
					else if (key.Equals("Sentinel", StringComparison.OrdinalIgnoreCase))
					{
						if (!int.TryParse(val, out var s))
							throw Error($"Invalid sentinel index '{val}'.");
						sentinel = s;
						hasConv = true;
					}
					else
					{
						var parsed = ParseCallingConventionName(key);
						conv = (conv & ~CallingConvention.Mask) | parsed;
						hasConv = true;
					}
				}
			}
			Expect('(');
			var all = new List<TypeSig>();
			SkipWs();
			if (Peek != ')')
			{
				while (true)
				{
					all.Add(ParseType(allowVoid: true));
					SkipWs();
					if (Peek == ',')
					{
						_pos++;
						continue;
					}
					if (Peek == ')')
						break;
					throw Error($"Expected ',' or ')' in function pointer signature at position {_pos}.");
				}
			}
			Expect(')');
			if (all.Count == 0)
				throw Error("A function pointer signature requires a return type.");
			var finalConv = (conv & CallingConvention.Mask) != 0 ? (conv & CallingConvention.Mask) : CallingConvention.Default;
			if (hasThis)
				finalConv |= CallingConvention.HasThis;
			if (explicitThis)
				finalConv |= CallingConvention.ExplicitThis;
			if (hasConv && (conv & CallingConvention.Generic) != 0)
				finalConv |= CallingConvention.Generic;
			else if (genCount is > 0)
				finalConv |= CallingConvention.Generic;
			// A sentinel is recorded by ParamsAfterSentinel; VarArg shares the low calling-convention
			// field with StdCall/etc. and must not be OR'ed on top of another convention.
			var msig = new MethodSig(finalConv);
			msig.RetType = all[0];
			var paramList = all.Skip(1).ToList();
			msig.GenParamCount = genCount ?? 0;
			if (sentinel is { } sent)
			{
				if (sent < 0 || sent > paramList.Count)
					throw Error($"Sentinel index {sent} is outside the parameter list.");
				foreach (var p in paramList.Take(sent))
					msig.Params.Add(p);
				msig.ParamsAfterSentinel = new List<TypeSig>(paramList.Skip(sent));
			}
			else
			{
				foreach (var p in paramList)
					msig.Params.Add(p);
			}
			sig = new FnPtrSig(msig);
			return true;
		}

		private TypeSig ParseBangGeneric()
		{
			// Accept both !0/!!0 numeric syntax and !Name/!!Name syntax.
			_pos++;
			var isMethod = false;
			if (Peek == '!')
			{
				isMethod = true;
				_pos++;
			}
			SkipWs();
			if (_pos < _text.Length && char.IsDigit(_text[_pos]))
			{
				var start = _pos;
				while (_pos < _text.Length && char.IsDigit(_text[_pos]))
					_pos++;
				var number = int.Parse(_text[start.._pos], System.Globalization.CultureInfo.InvariantCulture);
				if (isMethod)
				{
					if (_ctx.OwnerMethod is null || number >= _ctx.OwnerMethod.GenericParameters.Count)
						throw Error($"Method generic parameter !!{number} is not declared by the owner method.");
					return new GenericMVar((uint)number, _ctx.OwnerMethod);
				}
				if (_ctx.OwnerType is null || number >= _ctx.OwnerType.GenericParameters.Count)
					throw Error($"Type generic parameter !{number} is not declared by the owner type.");
				return new GenericVar((uint)number, _ctx.OwnerType);
			}
			var name = ReadIdentifier();
			if (name.Length == 0)
				throw Error("Expected a generic parameter number or name after '!'.");
			return ResolveGenericParamByName(name, isMethod) ?? throw Error($"Unknown generic parameter '{(isMethod ? "!!" : "!")}{name}'.");
		}

		private TypeSig ParseNamedType(bool allowVoid)
		{
			var segments = new List<Segment>();
			while (true)
			{
				SkipWs();
				var name = ReadIdentifier();
				if (name.Length == 0)
					throw Error(_pos >= _text.Length ? "Expected a type name." : $"Expected a type name at position {_pos}.");
				var seg = new Segment { Name = name };
				SkipWs();
				if (Peek == '<')
				{
					_pos++;
					while (true)
					{
						SkipWs();
						if (Peek == '>')
							throw Error("Empty generic argument list.");
						seg.Args.Add(ParseType(allowVoid: false));
						SkipWs();
						if (Peek == ',')
						{
							_pos++;
							continue;
						}
						if (Peek == '>')
						{
							_pos++;
							break;
						}
						throw Error($"Expected ',' or '>' in generic argument list at position {_pos}.");
					}
				}
				segments.Add(seg);
				SkipWs();
				if (Peek is '.' or '/' or '+')
				{
					_pos++;
					continue;
				}
				break;
			}

			if (segments.Count == 1 && segments[0].Args.Count == 0)
			{
				var raw = segments[0].Name;
				var fullAlias = ExpandAlias(raw);
				if (TryGetCorLibSig(fullAlias, out var prim))
				{
					if (!allowVoid && prim.ElementType == ElementType.Void)
						throw Error("System.Void is only valid as a return type.");
					return prim;
				}
				if (TryResolveGenericParam(raw, out var gpSig))
					return gpSig;
				return ResolveOrCreateTypeSig(fullAlias ?? raw, null, raw, 0, allowVoid);
			}

			var combined = new StringBuilder();
			for (var i = 0; i < segments.Count; i++)
			{
				if (i > 0)
					combined.Append('.');
				combined.Append(segments[i].Name);
				if (segments[i].Args.Count > 0)
					combined.Append('`').Append(segments[i].Args.Count);
			}
			var full = combined.ToString();
			var args = segments[^1].Args;
			if (args.Count == 0 && segments.Count == 1)
				full = ExpandAlias(segments[0].Name) ?? segments[0].Name;
			else if (segments.Count > 1 && segments.All(s => s.Args.Count == 0 || s == segments[^1]))
			{
				// Namespace-qualified generic like System.Collections.Generic.List<string>:
				// expand simple BCL aliases when the resolved name is not found.
				var simpleWithArity = segments[^1].Name + (args.Count > 0 ? "`" + args.Count : "");
				var nsPart = string.Join('.', segments.Take(segments.Count - 1).Select(s => s.Name));
				full = nsPart + "." + simpleWithArity;
			}
			return ResolveOrCreateTypeSig(full, args, segments[^1].Name, args.Count, allowVoid);
		}

		private TypeSig ParseArraySuffix(TypeSig elem)
		{
			_pos++; // '['
			SkipWs();
			if (Peek == ']')
			{
				_pos++;
				return new SZArraySig(elem);
			}
			var entries = new List<string>();
			var current = new StringBuilder();
			while (_pos < _text.Length)
			{
				var ch = _text[_pos++];
				if (ch == ',')
				{
					entries.Add(current.ToString().Trim());
					current.Clear();
					continue;
				}
				if (ch == ']')
				{
					entries.Add(current.ToString().Trim());
					break;
				}
				if (ch == '[')
					throw Error($"Invalid array suffix at position {_pos}.");
				current.Append(ch);
			}
			if (_pos > _text.Length || _text[_pos - 1] != ']')
				throw Error("Unterminated array suffix.");
			if (entries.Count == 1 && entries[0].Length == 0)
				return new SZArraySig(elem);
			var sizes = new List<uint>();
			var lowerBounds = new List<int>();
			var hasSizeOrBound = entries.Any(e => e.Length > 0);
			if (!hasSizeOrBound)
				return new ArraySig(elem, (uint)entries.Count);
			var hasExplicitLowerBound = entries.Any(e => e.Contains(':', StringComparison.Ordinal));
			foreach (var entry in entries)
			{
				if (entry.Length == 0)
				{
					sizes.Add(0);
					lowerBounds.Add(0);
					continue;
				}
				var colon = entry.IndexOf(':');
				if (colon < 0)
				{
					if (!uint.TryParse(entry, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var size))
						throw Error($"Invalid array size '{entry}'.");
					sizes.Add(size);
					lowerBounds.Add(0);
				}
				else
				{
					var lbText = entry[..colon].Trim();
					var sizeText = entry[(colon + 1)..].Trim();
					var lb = lbText.Length == 0 ? 0 : int.Parse(lbText, System.Globalization.CultureInfo.InvariantCulture);
					uint size = 0;
					if (sizeText.Length > 0 && !uint.TryParse(sizeText, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out size))
						throw Error($"Invalid array size '{sizeText}'.");
					sizes.Add(size);
					lowerBounds.Add(lb);
				}
			}
			var arraySig = new ArraySig(elem, (uint)entries.Count);
			foreach (var s in sizes)
				arraySig.Sizes.Add(s);
			if (hasExplicitLowerBound)
			{
				foreach (var lb in lowerBounds)
					arraySig.LowerBounds.Add(lb);
			}
			return arraySig;
		}

		private TypeSig MakeNullable(TypeSig inner)
		{
			var core = inner.RemovePinnedAndModifiers();
			if (core is ClassSig or SZArraySig or ArraySig)
				return inner;
			if (core is GenericInstSig gi && gi.GenericType?.TypeDefOrRef is { } gt && IsReferenceTypeInstance(gt))
				return inner;
			if (core is GenericVar or GenericMVar)
				return inner; // unconstrained T? is a nullable annotation, not Nullable<T> in metadata
			if (core is TypeDefOrRefSig tdrSig && !_ctx.IsValueType(tdrSig.TypeDefOrRef))
				return inner;
			var nullableRef = ResolveNullableDefinition();
			var nullableSig = new ValueTypeSig(nullableRef);
			return new GenericInstSig(nullableSig, inner);
		}

		private bool IsReferenceTypeInstance(ITypeDefOrRef? def)
		{
			if (def is null)
				return false;
			return !_ctx.IsValueType(def);
		}

		private ITypeDefOrRef ResolveNullableDefinition()
		{
			if (_ctx.FindByFullName("System.Nullable`1") is { } existing)
				return existing;
			return new TypeRefUser(_ctx.Module, "System", "Nullable`1", _ctx.Module.CorLibTypes.AssemblyRef);
		}

		private string ReadIdentifier()
		{
			SkipWs();
			var start = _pos;
			while (_pos < _text.Length)
			{
				var ch = _text[_pos];
				if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '`' || ch == '$')
				{
					_pos++;
					continue;
				}
				break;
			}
			// Reject identifiers that start with a digit unless part of handled generic syntax.
			if (_pos == start)
				return "";
			var ident = _text[start.._pos];
			if (char.IsDigit(ident[0]))
				throw Error($"Invalid identifier '{ident}'.");
			return ident;
		}

		private TypeSig? ResolveGenericParamByName(string name, bool? methodOnly = null)
		{
			if (methodOnly != false && _ctx.OwnerMethod is not null)
			{
				for (var i = 0; i < _ctx.OwnerMethod.GenericParameters.Count; i++)
				{
					var gp = _ctx.OwnerMethod.GenericParameters[i];
					if (string.Equals(gp.Name?.String, name, StringComparison.Ordinal))
						return new GenericMVar((uint)i, _ctx.OwnerMethod);
				}
			}
			if (methodOnly != true && _ctx.OwnerType is not null)
			{
				for (var i = 0; i < _ctx.OwnerType.GenericParameters.Count; i++)
				{
					var gp = _ctx.OwnerType.GenericParameters[i];
					if (string.Equals(gp.Name?.String, name, StringComparison.Ordinal))
						return new GenericVar((uint)i, _ctx.OwnerType);
				}
			}
			return null;
		}

		private bool TryResolveGenericParam(string name, out TypeSig sig)
		{
			var found = ResolveGenericParamByName(name);
			if (found is not null)
			{
				sig = found;
				return true;
			}
			sig = null!;
			return false;
		}

		private string? ExpandAlias(string raw)
		{
			var alias = raw switch
			{
				"bool" => "System.Boolean",
				"char" => "System.Char",
				"sbyte" => "System.SByte",
				"byte" => "System.Byte",
				"short" => "System.Int16",
				"ushort" => "System.UInt16",
				"int" => "System.Int32",
				"uint" => "System.UInt32",
				"long" => "System.Int64",
				"ulong" => "System.UInt64",
				"float" => "System.Single",
				"double" => "System.Double",
				"string" => "System.String",
				"object" => "System.Object",
				"void" => "System.Void",
				"nint" => "System.IntPtr",
				"nuint" => "System.UIntPtr",
				"decimal" => "System.Decimal",
				_ => null,
			};
			if (alias is not null)
				return alias;
			return null;
		}

		private bool TryGetCorLibSig(string? fullName, out CorLibTypeSig sig)
		{
			sig = null!;
			if (fullName is null)
				return false;
			var ct = _ctx.Module.CorLibTypes;
			switch (fullName)
			{
			case "System.Void": sig = ct.Void; return true;
			case "System.Boolean": sig = ct.Boolean; return true;
			case "System.Char": sig = ct.Char; return true;
			case "System.SByte": sig = ct.SByte; return true;
			case "System.Byte": sig = ct.Byte; return true;
			case "System.Int16": sig = ct.Int16; return true;
			case "System.UInt16": sig = ct.UInt16; return true;
			case "System.Int32": sig = ct.Int32; return true;
			case "System.UInt32": sig = ct.UInt32; return true;
			case "System.Int64": sig = ct.Int64; return true;
			case "System.UInt64": sig = ct.UInt64; return true;
			case "System.Single": sig = ct.Single; return true;
			case "System.Double": sig = ct.Double; return true;
			case "System.String": sig = ct.String; return true;
			case "System.Object": sig = ct.Object; return true;
			case "System.TypedReference": sig = ct.TypedReference; return true;
			case "System.IntPtr": sig = ct.IntPtr; return true;
			case "System.UIntPtr": sig = ct.UIntPtr; return true;
			default: return false;
			}
		}

		private TypeSig ResolveOrCreateTypeSig(string fullName, List<TypeSig>? args, string simpleName, int arity, bool allowVoid)
		{
			args ??= new List<TypeSig>();
			fullName = NormalizePath(fullName);
			if (args.Count == 0 && TryGetCorLibSig(fullName, out var corLibSig))
			{
				if (!allowVoid && corLibSig.ElementType == ElementType.Void)
					throw Error("System.Void is only valid as a return type.");
				return corLibSig;
			}
			ITypeDefOrRef? tdr = _ctx.FindType(fullName, simpleName, arity, _assemblyName);

			if (tdr is null && arity == 0 && !fullName.Contains('.'))
			{
				// Last-chance well-known non-generic simple name mapping.
				if (NonGenericAliases.TryGetValue(fullName, out var mapped))
				{
					fullName = mapped;
					tdr = _ctx.FindType(fullName, simpleName, 0, _assemblyName);
				}
			}
			if (tdr is null && arity > 0)
			{
				var lastSegment = fullName.Contains('.') ? fullName[(fullName.LastIndexOf('.') + 1)..] : fullName;
				var baseName = StripArity(lastSegment);
				if (!fullName.Contains('.') && GenericAliases.TryGetValue(baseName, out var mappedInfo) && mappedInfo.Arity == arity)
				{
					fullName = mappedInfo.Namespace + "." + baseName + "`" + arity;
					tdr = _ctx.FindType(fullName, baseName, arity, _assemblyName);
				}
			}

			if (tdr is null)
			{
				if (fullName.Contains('.'))
				{
					var lastDot = fullName.LastIndexOf('.');
					var ns = fullName[..lastDot];
					var name = fullName[(lastDot + 1)..];
					tdr = CreateTypeRef(ns, name, parent: null);
				}
				else if (TryGetCorLibSig("System." + fullName, out var sysPrim) && false)
				{
					return sysPrim;
				}
				else
				{
					tdr = CreateTypeRef("", fullName, parent: null);
				}
			}

			TypeSig leaf;
			if (tdr is TypeDef def)
			{
				if (def.IsEnum && def.IsValueType)
					leaf = new ValueTypeSig(def);
				else if (def.IsValueType)
					leaf = new ValueTypeSig(def);
				else
					leaf = new ClassSig(def);
			}
			else
			{
				var isValue = _ctx.IsValueType(tdr);
				leaf = isValue ? new ValueTypeSig(tdr) : new ClassSig(tdr);
			}

			if (args.Count == 0)
			{
				if (leaf is CorLibTypeSig { ElementType: ElementType.Void } && !allowVoid)
					throw Error("System.Void is only valid as a return type.");
				return leaf;
			}

			if (leaf is not ClassOrValueTypeSig clsOrValue)
				clsOrValue = new ClassSig(tdr);
			return new GenericInstSig(clsOrValue, args);
		}

		private ITypeDefOrRef CreateTypeRef(string ns, string name, TypeRef? parent)
		{
			var module = _ctx.Module;
			IResolutionScope scope;
			if (parent is not null)
				scope = parent;
			else if (!string.IsNullOrWhiteSpace(_assemblyName))
			{
				var existing = module.GetAssemblyRefs().FirstOrDefault(r =>
					string.Equals(r.Name?.String, _assemblyName, StringComparison.OrdinalIgnoreCase));
				if (existing is not null)
					scope = existing;
				else if (IsCorLibName(_assemblyName!))
					scope = module.CorLibTypes.AssemblyRef;
				else
					scope = new AssemblyRefUser(_assemblyName!);
			}
			else
			{
				scope = module.CorLibTypes.AssemblyRef;
			}
			return new TypeRefUser(module, ns, name, scope);
		}

		private static bool IsCorLibName(string name) =>
			name.Equals("mscorlib", StringComparison.OrdinalIgnoreCase) ||
			name.Equals("System.Runtime", StringComparison.OrdinalIgnoreCase) ||
			name.Equals("System.Private.CoreLib", StringComparison.OrdinalIgnoreCase) ||
			name.Equals("netstandard", StringComparison.OrdinalIgnoreCase);
	}

	private static string NormalizePath(string name) => name.Replace('/', '.').Replace('+', '.');

	private static string StripArity(string name)
	{
		var tick = name.IndexOf('`');
		return tick >= 0 ? name[..tick] : name;
	}

	private bool IsValueType(ITypeDefOrRef tdr)
	{
		if (tdr is TypeDef td)
			return td.IsValueType;
		if (tdr is TypeRef tr)
		{
			try
			{
				var resolved = tr.ResolveTypeDef();
				if (resolved is not null)
					return resolved.IsValueType;
			}
			catch
			{
				// resolution failures fall through to name-based heuristics
			}
			var full = GetTypeRefFullName(tr);
			if (KnownValueTypeFullNames.Contains(full))
				return true;
			if (string.Equals(tr.Namespace?.String, "System", StringComparison.Ordinal) &&
				tr.Name?.String is "Decimal" or "DateTime" or "DateTimeOffset" or "TimeSpan" or "Guid" or "ValueType" or "Enum" or "IntPtr" or "UIntPtr" or "TypedReference")
				return true;
			return false;
		}
		return false;
	}

	private ITypeDefOrRef? FindType(string fullName, string simpleName, int arity, string? assemblyName)
	{
		var normalized = NormalizePath(fullName);
		if (_typeDefsByFull.TryGetValue(normalized, out var td))
			return td;
		if (_typeRefsByFull.TryGetValue(normalized, out var tr))
			return tr;

		// If a namespace wasn't supplied and the owner lives in a namespace, prefer a type there.
		if (!normalized.Contains('.') && OwnerType is not null)
		{
			var ownerNs = OwnerType.Namespace?.String ?? "";
			if (ownerNs.Length > 0)
			{
				var candidate = ownerNs + "." + normalized;
				if (_typeDefsByFull.TryGetValue(candidate, out td))
					return td;
				if (_typeRefsByFull.TryGetValue(candidate, out tr))
					return tr;
			}
			// Nested type in the owner type?
			var ownerFull = GetTypeDefFullName(OwnerType);
			if (_typeDefsByFull.TryGetValue(ownerFull + "." + normalized, out td))
				return td;
		}

		// Look up by simple metadata name only for unqualified names; a dotted name must resolve
		// exactly or be created as a TypeRef in that namespace.
		if (normalized.Contains('.'))
			return null;
		var metadataSimple = arity > 0 && !simpleName.Contains('`') ? simpleName + "`" + arity : simpleName;
		if (_bySimpleName.TryGetValue(metadataSimple, out var candidates))
		{
			var defs = candidates.OfType<TypeDef>().ToList();
			if (defs.Count == 1)
				return defs[0];
			if (defs.Count > 1 && OwnerType is not null)
			{
				var ownerFull = GetTypeDefFullName(OwnerType);
				var ownerTypeDef = OwnerType;
				while (ownerTypeDef.DeclaringType is not null)
					ownerTypeDef = ownerTypeDef.DeclaringType;
				var ns = ownerTypeDef.Namespace?.String ?? "";
				var inNs = defs.FirstOrDefault(d => d.DeclaringType is null && string.Equals(d.Namespace?.String, ns, StringComparison.Ordinal));
				if (inNs is not null)
					return inNs;
			}
			if (defs.Count > 0 && assemblyName is null && normalized.Contains('.'))
				return defs[0];
			if (candidates.Count == 1)
				return candidates[0];
			if (defs.Count == 0 && candidates.Count > 0)
			{
				// Prefer corlib reference if all match.
				return candidates[0];
			}
		}
		return null;
	}

	public ITypeDefOrRef? FindByFullName(string fullName)
	{
		var normalized = NormalizePath(fullName);
		if (_typeDefsByFull.TryGetValue(normalized, out var td))
			return td;
		if (_typeRefsByFull.TryGetValue(normalized, out var tr))
			return tr;
		return null;
	}

	private static bool IsIdentPart(char ch) => char.IsLetterOrDigit(ch) || ch == '_';
}

/// <summary>Static convenience wrappers around <see cref="TypeNameParserContext"/>.</summary>
public static class TypeNameParser
{
	public static TypeSig ParseTypeSig(string? text, ModuleDef module, TypeDef? ownerType = null, MethodDef? ownerMethod = null, bool allowVoid = false) =>
		new TypeNameParserContext(module, ownerType, ownerMethod).ParseTypeSig(text, allowVoid);

	public static bool TryParseTypeSig(string? text, ModuleDef module, TypeDef? ownerType, MethodDef? ownerMethod, bool allowVoid, out TypeSig? sig, out string? error) =>
		new TypeNameParserContext(module, ownerType, ownerMethod).TryParseTypeSig(text, allowVoid, out sig, out error);

	public static ITypeDefOrRef ParseTypeDefOrRef(string? text, ModuleDef module, TypeDef? ownerType = null, MethodDef? ownerMethod = null) =>
		new TypeNameParserContext(module, ownerType, ownerMethod).ParseTypeDefOrRef(text);
}
