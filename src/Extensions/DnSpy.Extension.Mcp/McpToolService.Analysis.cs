using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using DnSpy.Core;

namespace DnSpy.Extension.Mcp;

public sealed partial class McpToolService
{
	// ---------------------------------------------------------------------
	// Loading
	// ---------------------------------------------------------------------

	private string OpenFiles(JsonObject args)
	{
		var paths = GetOptionalStringArrayOrSingle(args, "paths").ToList();
		if (paths.Count == 0)
			throw new McpToolException("paths is required (array of file and/or directory paths).");
		var recursive = GetOptionalBool(args, "recursive", false);
		var pattern = GetOptionalSpecString(args, "pattern") ?? "*.dll";

		var failed = new List<object>();
		var files = new List<string>();
		var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
		foreach (var raw in paths)
		{
			if (string.IsNullOrWhiteSpace(raw))
				continue;
			string full;
			try
			{
				full = Path.GetFullPath(raw);
			}
			catch (Exception ex)
			{
				failed.Add(new { path = raw, error = $"invalid path: {ex.Message}" });
				continue;
			}

			if (Directory.Exists(full))
			{
				string[] found;
				try
				{
					found = Directory.GetFiles(full, pattern,
						recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly);
				}
				catch (Exception ex)
				{
					failed.Add(new { path = full, error = $"directory scan failed: {ex.Message}" });
					continue;
				}
				Array.Sort(found, StringComparer.OrdinalIgnoreCase);
				foreach (var f in found)
				{
					if (seenFiles.Add(f))
						files.Add(f);
				}
			}
			else if (File.Exists(full))
			{
				if (seenFiles.Add(full))
					files.Add(full);
			}
			else
			{
				failed.Add(new { path = full, error = "not found (no such file or directory)" });
			}
		}

		var loaded = new List<object>();
		var newCount = 0;
		var alreadyCount = 0;
		foreach (var file in files)
		{
			var wasLoaded = _workspace.FindByPath(file) is not null;
			try
			{
				var assembly = wasLoaded
					? _workspace.FindByPath(file)!
					: (_appHost?.OpenDocument(file) ?? _workspace.LoadAssembly(file));
				if (wasLoaded)
					alreadyCount++;
				else
					newCount++;
				loaded.Add(new Dictionary<string, object?>
				{
					["name"] = assembly.Name,
					["path"] = assembly.Path,
					["already_loaded"] = wasLoaded,
				});
			}
			catch (Exception ex)
			{
				failed.Add(new { path = file, error = ex.Message });
			}
		}

		const int cap = 100;
		var shown = loaded.Count > cap ? loaded.GetRange(0, cap) : loaded;
		var response = new Dictionary<string, object?>
		{
			["loaded_count"] = newCount,
			["already_loaded_count"] = alreadyCount,
			["failed_count"] = failed.Count,
			["loaded"] = shown,
			["failed"] = failed,
		};
		if (loaded.Count > cap)
			response["note"] = $"loaded list truncated to first {cap} of {loaded.Count}; use list_assemblies to enumerate.";
		return SerializePretty(response);
	}

	private string OpenAssembly(JsonObject args)
	{
		var path = GetRequiredSpecString(args, "path");
		if (!Path.IsPathRooted(path))
			path = Path.GetFullPath(path);
		var assembly = LoadAssemblyFile(path);
		var summary = _workspace.Metadata.GetSummary(assembly);
		return $"Loaded {assembly.Name} ({assembly.Version}) from {assembly.Path} — {summary.TypeCount} types, {summary.MethodCount} methods, {summary.FieldCount} fields, {summary.PropertyCount} properties, {summary.EventCount} events.";
	}

	// ---------------------------------------------------------------------
	// Assembly / type / member inspection
	// ---------------------------------------------------------------------

	private string GetAssemblyInfo(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var cursor = GetOptionalSpecString(args, "cursor");
		var (offset, pageSize) = ResolvePageSize(args, cursor);

		var module = assembly.Module;
		var modules = new List<object>
		{
			new Dictionary<string, object?>
			{
				["Name"] = module.Name?.String ?? assembly.ModuleName,
				["Kind"] = module.Kind.ToString(),
				["Architecture"] = module.Machine.ToString(),
				["RuntimeVersion"] = assembly.RuntimeVersion,
			},
		};

		var allNamespaces = module.Types
			.Select(t => t.Namespace?.String ?? "")
			.Distinct()
			.OrderBy(ns => ns, StringComparer.Ordinal)
			.ToList();
		var namespacesToReturn = allNamespaces.Skip(offset).Take(pageSize).ToList();
		var hasMore = offset + pageSize < allNamespaces.Count;

		var info = new Dictionary<string, object?>
		{
			["Name"] = assembly.Name,
			["Version"] = assembly.Version,
			["FullName"] = assembly.FullAssemblyName,
			["Culture"] = string.IsNullOrEmpty(assembly.Assembly?.Culture?.String) ? "neutral" : assembly.Assembly!.Culture.String,
			["PublicKeyToken"] = assembly.Assembly?.PublicKeyToken?.ToString() ?? "null",
			["Path"] = assembly.Path,
			["Modules"] = modules,
			["Namespaces"] = namespacesToReturn,
			["NamespacesTotalCount"] = allNamespaces.Count,
			["NamespacesReturnedCount"] = namespacesToReturn.Count,
			["TypeCount"] = module.Types.Count,
			["AllTypeCount"] = module.GetTypes().Count(),
		};
		if (hasMore)
			info["nextCursor"] = EncodeCursor(offset + pageSize, pageSize);
		return SerializePretty(info);
	}

	private string GetTypeInfo(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var cursor = GetOptionalSpecString(args, "cursor");
		var (offset, pageSize) = ResolvePageSize(args, cursor);

		var compact = GetOptionalBool(args, "compact", false);
		var memberFilter = GetOptionalSpecString(args, "members_filter");
		var memberMatch = memberFilter is null ? (_ => true) : BuildStringMatcher(memberFilter);

		var allMethods = type.Methods.Where(m => memberMatch(m.Name?.String ?? "")).ToList();
		var methodRows = allMethods.Select(m =>
		{
			var row = new Dictionary<string, object?>
			{
				["Name"] = m.Name?.String ?? "",
				["Token"] = m.MDToken.Raw,
				["Signature"] = m.FullName,
			};
			if (!compact)
			{
				row["IsPublic"] = m.IsPublic;
				row["IsStatic"] = m.IsStatic;
				row["IsVirtual"] = m.IsVirtual;
				row["IsAbstract"] = m.IsAbstract;
				row["ReturnType"] = m.ReturnType?.FullName ?? "void";
				row["ParameterTypes"] = m.MethodSig is null
					? new List<string>()
					: m.MethodSig.Params.Select(p => p?.FullName ?? "?").ToList();
				row["Parameters"] = m.Parameters
					.Where(p => p.IsNormalMethodParameter)
					.Select(p => new Dictionary<string, object?>
					{
						["Name"] = p.Name,
						["Type"] = p.Type?.FullName ?? "?",
						["Token"] = p.ParamDef?.MDToken.Raw,
					})
					.ToList();
				row["GenericParameters"] = m.GenericParameters
					.Select(p => new Dictionary<string, object?>
					{
						["Name"] = p.Name,
						["Token"] = p.MDToken.Raw,
						["Number"] = p.Number,
					})
					.ToList();
			}
			return (object)row;
		}).ToList();

		var fields = type.Fields.Where(f => memberMatch(f.Name?.String ?? "")).Select(f =>
		{
			var row = new Dictionary<string, object?>
			{
				["Token"] = f.MDToken.Raw,
				["Name"] = f.Name?.String ?? "",
				["Type"] = f.FieldType?.FullName ?? "?",
			};
			if (!compact)
			{
				row["IsPublic"] = f.IsPublic;
				row["IsStatic"] = f.IsStatic;
				row["IsLiteral"] = f.IsLiteral;
			}
			if (f.HasConstant && f.Constant?.Value is not null)
				row["Constant"] = f.Constant.Value;
			ReadFieldOffsetInfo(f, out var off, out var src, out var tok);
			if (off is not null) row["Offset"] = off;
			if (src is not null) row["OffsetSource"] = src;
			if (tok is not null) row["Il2CppToken"] = tok;
			return (object)row;
		}).ToList();

		var properties = type.Properties.Where(p => memberMatch(p.Name ?? "")).Select(p => compact
			? (object)new Dictionary<string, object?>
			{
				["Token"] = p.MDToken.Raw,
				["Name"] = p.Name ?? "",
				["Type"] = p.PropertySig?.RetType?.FullName ?? "unknown",
			}
			: new Dictionary<string, object?>
			{
				["Token"] = p.MDToken.Raw,
				["Name"] = p.Name ?? "",
				["Type"] = p.PropertySig?.RetType?.FullName ?? "unknown",
				["CanRead"] = p.GetMethod is not null,
				["CanWrite"] = p.SetMethod is not null,
			}).ToList();

		var events = type.Events.Where(e => memberMatch(e.Name?.String ?? "")).Select(e => compact
			? (object)new Dictionary<string, object?>
			{
				["Token"] = e.MDToken.Raw,
				["Name"] = e.Name?.String ?? "",
				["Type"] = e.EventType?.FullName ?? "unknown",
			}
			: new Dictionary<string, object?>
			{
				["Token"] = e.MDToken.Raw,
				["Name"] = e.Name?.String ?? "",
				["Type"] = e.EventType?.FullName ?? "unknown",
				["HasAdd"] = e.AddMethod is not null,
				["HasRemove"] = e.RemoveMethod is not null,
				["HasInvoke"] = e.InvokeMethod is not null,
			}).ToList();

		var methodsToReturn = methodRows.Skip(offset).Take(pageSize).ToList();
		var hasMore = offset + pageSize < allMethods.Count;
		var isFirstRequest = string.IsNullOrEmpty(cursor);

		var info = new Dictionary<string, object?>
		{
			["Token"] = type.MDToken.Raw,
			["FullName"] = type.FullName,
			["Namespace"] = type.Namespace?.String ?? "",
			["Name"] = type.Name?.String ?? "",
			["IsPublic"] = type.IsPublic,
			["IsClass"] = type.IsClass,
			["IsInterface"] = type.IsInterface,
			["IsEnum"] = type.IsEnum,
			["IsValueType"] = type.IsValueType,
			["IsAbstract"] = type.IsAbstract,
			["IsSealed"] = type.IsSealed,
			["BaseType"] = type.BaseType?.FullName ?? "None",
			["Interfaces"] = type.Interfaces.Select(i => i.Interface?.FullName ?? "?").ToList(),
			["GenericParameters"] = type.GenericParameters.Select(p => new Dictionary<string, object?>
			{
				["Name"] = p.Name,
				["Token"] = p.MDToken.Raw,
				["Number"] = p.Number,
			}).ToList(),
			["Methods"] = methodsToReturn,
			["MethodsTotalCount"] = allMethods.Count,
			["MethodsReturnedCount"] = methodsToReturn.Count,
		};

		if (isFirstRequest)
		{
			info["Fields"] = fields;
			info["FieldsCount"] = fields.Count;
			info["Properties"] = properties;
			info["PropertiesCount"] = properties.Count;
			info["Events"] = events;
			info["EventsCount"] = events.Count;
		}
		else
		{
			info["FieldsCount"] = fields.Count;
			info["PropertiesCount"] = properties.Count;
			info["EventsCount"] = events.Count;
		}

		if (hasMore)
			info["nextCursor"] = EncodeCursor(offset + pageSize, pageSize);
		return SerializePretty(info);
	}

	private string GetTypeFields(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var typeName = GetTypeSpec(args);
		var pattern = GetRequiredSpecString(args, "pattern");
		var type = FindTypeInAssembly(assembly, typeName);
		var cursor = GetOptionalSpecString(args, "cursor");
		var (offset, pageSize) = ResolvePageSize(args, cursor);

		var regex = new Regex("^" + Regex.Escape(pattern).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase);
		var matching = type.Fields.Where(f => regex.IsMatch(f.Name?.String ?? "")).ToList();
		var rows = matching.Skip(offset).Take(pageSize).Select(f =>
		{
			var row = new Dictionary<string, object?>
			{
				["Token"] = f.MDToken.Raw,
				["Name"] = f.Name?.String ?? "",
				["Type"] = f.FieldType?.FullName ?? "?",
				["IsPublic"] = f.IsPublic,
				["IsStatic"] = f.IsStatic,
				["IsLiteral"] = f.IsLiteral,
				["IsReadOnly"] = f.IsInitOnly,
				["Attributes"] = f.Attributes.ToString(),
			};
			ReadFieldOffsetInfo(f, out var off, out var src, out var tok);
			if (off is not null) row["Offset"] = off;
			if (src is not null) row["OffsetSource"] = src;
			if (tok is not null) row["Il2CppToken"] = tok;
			return row;
		}).ToList();

		var response = new Dictionary<string, object?>
		{
			["Type"] = typeName,
			["Pattern"] = pattern,
			["MatchCount"] = matching.Count,
			["ReturnedCount"] = rows.Count,
			["Fields"] = rows,
		};
		if (offset + pageSize < matching.Count)
			response["nextCursor"] = EncodeCursor(offset + pageSize, pageSize);
		return SerializePretty(response);
	}

	private string GetTypeProperty(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var propertyName = GetRequiredSpecString(args, "property_name");
		var property = type.Properties.FirstOrDefault(p =>
			string.Equals(p.Name, propertyName, StringComparison.OrdinalIgnoreCase));
		if (property is null)
			throw new McpToolException($"Property not found: {propertyName}");

		object? MethodInfo(MethodDef? method) => method is null
			? null
			: new Dictionary<string, object?>
			{
				["Name"] = method.Name?.String ?? "",
				["IsPublic"] = method.IsPublic,
				["IsStatic"] = method.IsStatic,
			};

		var info = new Dictionary<string, object?>
		{
			["Name"] = property.Name?.String ?? "",
			["Type"] = property.PropertySig?.RetType?.FullName ?? "unknown",
			["CanRead"] = property.GetMethod is not null,
			["CanWrite"] = property.SetMethod is not null,
			["GetMethod"] = MethodInfo(property.GetMethod),
			["SetMethod"] = MethodInfo(property.SetMethod),
			["Attributes"] = property.Attributes.ToString(),
			["CustomAttributes"] = property.CustomAttributes.Select(a => a.AttributeType?.FullName ?? "?").ToList(),
		};
		return SerializePretty(info);
	}

	private string ListMethods(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		var items = type.Methods.Select(m => new Dictionary<string, object?>
		{
			["name"] = m.Name?.String ?? "",
			["token"] = m.MDToken.Raw,
			["signature"] = m.FullName,
			["return_type"] = m.ReturnType?.FullName ?? "void",
			["parameter_types"] = m.MethodSig is null
				? new List<string>()
				: m.MethodSig.Params.Select(p => p?.FullName ?? "?").ToList(),
			["parameters"] = m.Parameters
				.Where(p => p.IsNormalMethodParameter)
				.Select(p => new Dictionary<string, object?>
				{
					["name"] = p.Name,
					["type"] = p.Type?.FullName ?? "?",
					["token"] = p.ParamDef?.MDToken.Raw,
				})
				.ToList(),
			["generic_parameters"] = m.GenericParameters
				.Select(p => new Dictionary<string, object?>
				{
					["name"] = p.Name,
					["token"] = p.MDToken.Raw,
					["number"] = p.Number,
				})
				.ToList(),
			["is_static"] = m.IsStatic,
			["is_virtual"] = m.IsVirtual,
			["is_abstract"] = m.IsAbstract,
			["has_body"] = m.HasBody,
		}).ToList();
		return CreatePaginatedResponse(args, items);
	}

	private string DecompileByToken(JsonObject args, CancellationToken cancellationToken)
	{
		var token = GetRequiredUInt(args, "token");
		var assembly = ResolveOptionalAssembly(args);
		var includeStateMachine = GetOptionalBool(args, "include_state_machine", true);
		var language = ParseLanguage(GetOptionalString(args, "language"));

		var assemblies = assembly is not null ? new[] { assembly } : _workspace.Assemblies.ToArray();
		if (assemblies.Length == 0)
			throw new McpToolException("No assemblies loaded. Load one with open_files or load_assembly first.");

		var hits = new List<(LoadedAssembly Assembly, MethodDef? Method, TypeDef? Type)>();
		foreach (var asm in assemblies)
		{
			var resolved = ResolveTokenInModule(asm.Module, token);
			if (resolved.Method is not null || resolved.Type is not null)
				hits.Add((asm, resolved.Method, resolved.Type));
		}

		if (hits.Count == 0)
			throw new McpToolException(
				$"No method or type with MDToken 0x{token:X8} in {(assembly?.Name ?? "any loaded assembly")}. Pass assembly_name if the token came from a specific module.");
		if (hits.Count > 1)
			throw new McpToolException(
				$"MDToken 0x{token:X8} is ambiguous across {hits.Count} assemblies ({string.Join(", ", hits.Select(h => h.Assembly.Name))}). Pass assembly_name to disambiguate.");

		var hit = hits[0];
		if (hit.Method is { } method)
			return DecompileMethodText(hit.Assembly, method, includeStateMachine, language, cancellationToken);

		var type = hit.Type!;
		var result = _workspace.Decompiler.Decompile(hit.Assembly, unchecked((int)type.MDToken.Raw), language, cancellationToken);
		if (result.Error is not null)
			throw new McpToolException(result.Error);
		return result.Text;
	}

	private static (MethodDef? Method, TypeDef? Type) ResolveTokenInModule(ModuleDef module, uint token)
	{
		var table = token >> 24;
		if (table == 0x02)
		{
			var type = module.GetTypes().FirstOrDefault(t => t.MDToken.Raw == token);
			if (type is not null)
				return (null, type);
		}
		else if (table == 0x06)
		{
			var method = module.GetTypes().SelectMany(t => t.Methods).FirstOrDefault(m => m.MDToken.Raw == token);
			if (method is not null)
				return (method, null);
		}
		object? resolved = null;
		try
		{
			resolved = module.ResolveToken(token);
		}
		catch
		{
			// ignore invalid tokens
		}
		return resolved switch
		{
			MethodDef md => (md, null),
			TypeDef td => (null, td),
			_ => (null, null),
		};
	}

	private string DecompileMethodText(
		LoadedAssembly assembly,
		MethodDef method,
		bool includeStateMachine,
		DecompilerLanguage language,
		CancellationToken cancellationToken)
	{
		var result = _workspace.Decompiler.Decompile(assembly, unchecked((int)method.MDToken.Raw), language, cancellationToken);
		if (result.Error is not null)
			throw new McpToolException(result.Error);
		var text = result.Text;
		if (!includeStateMachine || language != DecompilerLanguage.CSharp)
			return text;
		var alreadyReconstructed = text.Contains("await ", StringComparison.Ordinal) ||
			text.Contains("yield return", StringComparison.Ordinal) ||
			text.Contains("yield break", StringComparison.Ordinal);
		if (alreadyReconstructed)
			return text;
		var stateMachineType = GetStateMachineType(method);
		var moveNext = stateMachineType?.Methods.FirstOrDefault(m =>
			string.Equals(m.Name?.String, "MoveNext", StringComparison.Ordinal) && m.HasBody);
		if (moveNext is null)
			return text;
		var moveNextResult = _workspace.Decompiler.Decompile(
			assembly,
			unchecked((int)moveNext.MDToken.Raw),
			DecompilerLanguage.CSharp,
			cancellationToken);
		if (moveNextResult.Error is not null)
			return text;
		return text +
			"\n\n// ===================================================================\n" +
			"// Kickoff reconstruction unavailable for this compiler's output.\n" +
			$"// Raw compiler-generated state machine body: {stateMachineType!.FullName}::MoveNext\n" +
			"// ===================================================================\n" +
			moveNextResult.Text;
	}

	private static TypeDef? GetStateMachineType(MethodDef method)
	{
		foreach (var ca in method.CustomAttributes)
		{
			var fullName = ca.AttributeType?.FullName;
			if (fullName != "System.Runtime.CompilerServices.AsyncStateMachineAttribute" &&
				fullName != "System.Runtime.CompilerServices.IteratorStateMachineAttribute" &&
				fullName != "System.Runtime.CompilerServices.AsyncIteratorStateMachineAttribute")
				continue;
			if (ca.ConstructorArguments.Count == 0)
				continue;
			var value = ca.ConstructorArguments[0].Value;
			if (value is TypeSig ts)
				return TryResolve(() => ts.ToTypeDefOrRef()?.ResolveTypeDef());
			if (value is ITypeDefOrRef tdr)
				return TryResolve(() => tdr.ResolveTypeDef());
		}
		return null;
	}

	// ---------------------------------------------------------------------
	// Search tools
	// ---------------------------------------------------------------------

	private string SearchTypes(JsonObject args)
	{
		var query = GetRequiredString(args, "query");
		var assembly = ResolveOptionalAssembly(args);
		var namesOnly = GetOptionalBool(args, "names_only", false);
		var (offset, pageSize) = ResolvePageSize(args);

		IEnumerable<LoadedAssembly> assemblies = assembly is not null ? [assembly] : _workspace.Assemblies;
		var universe = assemblies.SelectMany(a => a.Module.GetTypes()).ToList();
		var queryLower = query.ToLowerInvariant();
		bool hasWildcard = query.Contains('*');
		Regex? regex = hasWildcard
			? new Regex("^" + Regex.Escape(queryLower).Replace("\\*", ".*") + "$", RegexOptions.IgnoreCase)
			: null;
		var matched = universe
			.Where(t => hasWildcard ? regex!.IsMatch(t.FullName) : t.FullName.ToLowerInvariant().Contains(queryLower))
			.ToList();

		if (namesOnly)
			return CreatePaginatedResponse(matched.Select(t => t.FullName).ToList(), offset, pageSize);

		var results = matched.Select(t => new Dictionary<string, object?>
		{
			["AssemblyName"] = GetModuleAssemblyName(t.Module),
			["Token"] = t.MDToken.Raw,
			["FullName"] = t.FullName,
			["Namespace"] = t.Namespace?.String ?? "",
			["Name"] = t.Name?.String ?? "",
			["IsPublic"] = t.IsPublic,
			["IsNested"] = t.IsNested,
			["IsCompilerGenerated"] = IsCompilerGeneratedType(t),
			["DeclaringType"] = t.DeclaringType?.FullName,
		}).ToList();
		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private static readonly HashSet<string> MemberKindNames = new(StringComparer.OrdinalIgnoreCase)
	{
		"method", "field", "property", "event",
	};

	private string SearchMembers(JsonObject args)
	{
		var query = GetRequiredString(args, "query");
		var matches = BuildStringMatcher(query);
		var kindsRaw = GetOptionalStringArray(args, "kinds");
		HashSet<string> kinds;
		if (kindsRaw is null || kindsRaw.Count == 0)
		{
			kinds = MemberKindNames;
		}
		else
		{
			kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var raw in kindsRaw)
			{
				var kind = (raw ?? "").Trim();
				if (!MemberKindNames.Contains(kind))
					throw new McpToolException($"unknown member kind '{raw}' (expected any of: method, field, property, event)");
				kinds.Add(kind);
			}
		}

		var assembly = ResolveOptionalAssembly(args);
		var namesOnly = GetOptionalBool(args, "names_only", false);
		var (offset, pageSize) = ResolvePageSize(args);
		IEnumerable<LoadedAssembly> assemblies = assembly is not null ? [assembly] : _workspace.Assemblies;
		var types = assemblies.SelectMany(a => a.Module.GetTypes()).ToList();

		var hits = new List<Dictionary<string, object?>>();
		var wantMethods = kinds.Contains("method");
		var wantFields = kinds.Contains("field");
		var wantProperties = kinds.Contains("property");
		var wantEvents = kinds.Contains("event");
		foreach (var type in types)
		{
			var assemblyDisplay = GetModuleAssemblyName(type.Module);
			var typeFullName = type.FullName;
			if (wantMethods)
			{
				foreach (var m in type.Methods.Where(m => matches(m.Name?.String ?? "")))
				{
					hits.Add(new Dictionary<string, object?>
					{
						["assembly"] = assemblyDisplay,
						["declaring_type"] = typeFullName,
						["member_kind"] = "method",
						["name"] = m.Name?.String ?? "",
						["signature"] = m.FullName,
						["token"] = m.MDToken.Raw,
						["is_static"] = m.IsStatic,
						["is_public"] = m.IsPublic,
					});
				}
			}
			if (wantFields)
			{
				foreach (var f in type.Fields.Where(f => matches(f.Name?.String ?? "")))
				{
					ReadFieldOffsetInfo(f, out var off, out var src, out var tok);
					var row = new Dictionary<string, object?>
					{
						["assembly"] = assemblyDisplay,
						["declaring_type"] = typeFullName,
						["member_kind"] = "field",
						["name"] = f.Name?.String ?? "",
						["signature"] = f.FullName,
						["token"] = f.MDToken.Raw,
						["is_static"] = f.IsStatic,
						["is_public"] = f.IsPublic,
					};
					if (off is not null) row["offset"] = off;
					if (src is not null) row["offset_source"] = src;
					if (tok is not null) row["il2cpp_token"] = tok;
					hits.Add(row);
				}
			}
			if (wantProperties)
			{
				foreach (var p in type.Properties.Where(p => matches(p.Name ?? "")))
				{
					var accessor = p.GetMethod ?? p.SetMethod;
					hits.Add(new Dictionary<string, object?>
					{
						["assembly"] = assemblyDisplay,
						["declaring_type"] = typeFullName,
						["member_kind"] = "property",
						["name"] = p.Name ?? "",
						["signature"] = p.FullName,
						["token"] = p.MDToken.Raw,
						["is_static"] = accessor?.IsStatic ?? false,
						["is_public"] = accessor?.IsPublic ?? false,
					});
				}
			}
			if (wantEvents)
			{
				foreach (var e in type.Events.Where(e => matches(e.Name?.String ?? "")))
				{
					var accessor = e.AddMethod ?? e.RemoveMethod ?? e.InvokeMethod;
					hits.Add(new Dictionary<string, object?>
					{
						["assembly"] = assemblyDisplay,
						["declaring_type"] = typeFullName,
						["member_kind"] = "event",
						["name"] = e.Name?.String ?? "",
						["signature"] = e.FullName,
						["token"] = e.MDToken.Raw,
						["is_static"] = accessor?.IsStatic ?? false,
						["is_public"] = accessor?.IsPublic ?? false,
					});
				}
			}
		}

		if (namesOnly)
			return CreatePaginatedResponse(hits.Select(h => (string)h["signature"]!).ToList(), offset, pageSize);
		return CreatePaginatedResponse(hits, offset, pageSize);
	}

	private static readonly HashSet<string> AttributeTargetKinds = new(StringComparer.OrdinalIgnoreCase)
	{
		"type", "method", "field", "property", "event",
	};

	private string FindByAttribute(JsonObject args)
	{
		var attrQuery = GetRequiredSpecString(args, "attribute_name");
		var matches = BuildStringMatcher(attrQuery);
		var kindsRaw = GetOptionalStringArray(args, "targets");
		HashSet<string> kinds;
		if (kindsRaw is null || kindsRaw.Count == 0)
		{
			kinds = AttributeTargetKinds;
		}
		else
		{
			kinds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
			foreach (var raw in kindsRaw)
			{
				var kind = (raw ?? "").Trim();
				if (!AttributeTargetKinds.Contains(kind))
					throw new McpToolException($"unknown target '{raw}' (expected any of: type, method, field, property, event)");
				kinds.Add(kind);
			}
		}

		var assembly = ResolveOptionalAssembly(args);
		var (offset, pageSize) = ResolvePageSize(args);
		IEnumerable<LoadedAssembly> assemblies = assembly is not null ? [assembly] : _workspace.Assemblies;
		var types = assemblies.SelectMany(a => a.Module.GetTypes()).ToList();

		var results = new List<Dictionary<string, object?>>();
		var wantType = kinds.Contains("type");
		var wantMethod = kinds.Contains("method");
		var wantField = kinds.Contains("field");
		var wantProperty = kinds.Contains("property");
		var wantEvent = kinds.Contains("event");

		void AddHit(string asm, string targetKind, string declaringType, string name, string signature, uint token, string? attribute)
		{
			if (attribute is null)
				return;
			results.Add(new Dictionary<string, object?>
			{
				["assembly"] = asm,
				["target_kind"] = targetKind,
				["declaring_type"] = declaringType,
				["name"] = name,
				["signature"] = signature,
				["token"] = token,
				["attribute"] = attribute,
			});
		}

		foreach (var type in types)
		{
			var asm = GetModuleAssemblyName(type.Module);
			if (wantType)
				AddHit(asm, "type", type.FullName, type.Name?.String ?? "", type.FullName, type.MDToken.Raw,
					MatchedAttribute(type.CustomAttributes, matches));
			if (wantMethod)
			{
				foreach (var method in type.Methods)
					AddHit(asm, "method", type.FullName, method.Name?.String ?? "", method.FullName, method.MDToken.Raw,
						MatchedAttribute(method.CustomAttributes, matches));
			}
			if (wantField)
			{
				foreach (var field in type.Fields)
					AddHit(asm, "field", type.FullName, field.Name?.String ?? "", field.FullName, field.MDToken.Raw,
						MatchedAttribute(field.CustomAttributes, matches));
			}
			if (wantProperty)
			{
				foreach (var property in type.Properties)
					AddHit(asm, "property", type.FullName, property.Name?.String ?? "", property.FullName, property.MDToken.Raw,
						MatchedAttribute(property.CustomAttributes, matches));
			}
			if (wantEvent)
			{
				foreach (var evt in type.Events)
					AddHit(asm, "event", type.FullName, evt.Name?.String ?? "", evt.FullName, evt.MDToken.Raw,
						MatchedAttribute(evt.CustomAttributes, matches));
			}
		}
		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private static string? MatchedAttribute(IEnumerable<CustomAttribute> attributes, Func<string, bool> matches)
	{
		foreach (var ca in attributes)
		{
			var type = ca.AttributeType;
			if (type is null)
				continue;
			if (matches(type.Name?.String ?? "") || matches(type.FullName ?? ""))
				return type.FullName;
		}
		return null;
	}

	private static readonly HashSet<string> UnityMessageNames = new(StringComparer.Ordinal)
	{
		"Awake", "OnEnable", "Reset", "Start", "FixedUpdate", "Update", "LateUpdate", "OnGUI",
		"OnDisable", "OnDestroy", "OnApplicationQuit", "OnApplicationPause", "OnApplicationFocus",
		"OnBecameVisible", "OnBecameInvisible", "OnPreCull", "OnPreRender", "OnPostRender",
		"OnRenderObject", "OnWillRenderObject", "OnRenderImage", "OnDrawGizmos", "OnDrawGizmosSelected",
		"OnValidate", "OnAnimatorMove", "OnAnimatorIK", "OnAudioFilterRead",
		"OnCollisionEnter", "OnCollisionStay", "OnCollisionExit",
		"OnCollisionEnter2D", "OnCollisionStay2D", "OnCollisionExit2D",
		"OnTriggerEnter", "OnTriggerStay", "OnTriggerExit",
		"OnTriggerEnter2D", "OnTriggerStay2D", "OnTriggerExit2D",
		"OnControllerColliderHit", "OnJointBreak", "OnJointBreak2D",
		"OnParticleCollision", "OnParticleTrigger", "OnParticleSystemStopped",
		"OnMouseDown", "OnMouseUp", "OnMouseUpAsButton", "OnMouseEnter", "OnMouseExit", "OnMouseOver", "OnMouseDrag",
		"OnTransformChildrenChanged", "OnTransformParentChanged", "OnBeforeTransformParentChanged",
		"OnRectTransformDimensionsChange", "OnCanvasGroupChanged", "OnCanvasHierarchyChanged",
		"OnServerInitialized", "OnConnectedToServer", "OnDisconnectedFromServer", "OnPlayerConnected",
		"OnPlayerDisconnected", "OnNetworkInstantiate", "OnSerializeNetworkView", "OnLevelWasLoaded",
	};

	private string FindUnityMessages(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var typeFullName = GetOptionalSpecString(args, "type_full_name", "type");
		IEnumerable<TypeDef> types;
		if (typeFullName is not null)
			types = [FindTypeInAssembly(assembly, typeFullName)];
		else
			types = assembly.Module.GetTypes();

		var results = new List<Dictionary<string, object?>>();
		foreach (var type in types)
		{
			foreach (var method in type.Methods)
			{
				if (!UnityMessageNames.Contains(method.Name?.String ?? ""))
					continue;
				results.Add(new Dictionary<string, object?>
				{
					["assembly"] = GetModuleAssemblyName(type.Module, assembly.Name),
					["type"] = type.FullName,
					["message"] = method.Name?.String ?? "",
					["signature"] = method.FullName,
					["token"] = method.MDToken.Raw,
					["parameter_types"] = method.Parameters
						.Where(p => p.IsNormalMethodParameter)
						.Select(p => p.Type?.FullName ?? "?")
						.ToList(),
					["is_static"] = method.IsStatic,
				});
			}
		}
		return CreatePaginatedResponse(args, results);
	}

	private string FindPathToType(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var fromTypeName = GetRequiredSpecString(args, "from_type");
		var toTypeName = GetRequiredSpecString(args, "to_type");
		var maxDepth = GetOptionalInt(args, "max_depth", 5);
		if (maxDepth < 0)
			throw new McpToolException("max_depth must be zero or positive.");

		var fromType = FindTypeInAssembly(assembly, fromTypeName);
		var toLower = toTypeName.ToLowerInvariant();
		var targetTypes = assembly.Module.GetTypes()
			.Where(t => t.FullName.ToLowerInvariant().Contains(toLower) ||
						(t.Name?.String ?? "").ToLowerInvariant().Contains(toLower))
			.ToList();
		if (targetTypes.Count == 0)
			throw new McpToolException($"Target type not found: {toTypeName}");

		var paths = new List<object>();
		foreach (var targetType in targetTypes)
		{
			var path = FindPathBfs(fromType, targetType, maxDepth);
			if (path is not null)
				paths.Add(path);
		}

		if (paths.Count == 0)
			return $"No path found from {fromTypeName} to {toTypeName} within depth {maxDepth}";

		return SerializePretty(new Dictionary<string, object?>
		{
			["FromType"] = fromTypeName,
			["ToType"] = toTypeName,
			["PathsFound"] = paths.Count,
			["Paths"] = paths,
		});
	}

	private object? FindPathBfs(TypeDef fromType, TypeDef toType, int maxDepth)
	{
		var queue = new Queue<(TypeDef Type, List<string> Path)>();
		var visited = new HashSet<string>(StringComparer.Ordinal);
		queue.Enqueue((fromType, [fromType.Name?.String ?? ""]));
		visited.Add(fromType.FullName);
		while (queue.Count > 0)
		{
			var (currentType, currentPath) = queue.Dequeue();
			if (currentPath.Count - 1 > maxDepth)
				continue;
			if (currentType.FullName == toType.FullName)
			{
				return new Dictionary<string, object?>
				{
					["Path"] = string.Join(" -> ", currentPath),
					["Depth"] = currentPath.Count - 1,
					["Steps"] = currentPath,
				};
			}
			if (currentPath.Count - 1 >= maxDepth)
				continue;

			foreach (var property in currentType.Properties)
			{
				foreach (var next in ResolvePathTypes(property.PropertySig?.RetType))
				{
					if (!visited.Add(next.FullName))
						continue;
					var newPath = new List<string>(currentPath) { property.Name?.String ?? "?" };
					queue.Enqueue((next, newPath));
				}
			}
			foreach (var field in currentType.Fields)
			{
				foreach (var next in ResolvePathTypes(field.FieldType))
				{
					if (!visited.Add(next.FullName))
						continue;
					var newPath = new List<string>(currentPath) { field.Name?.String ?? "?" };
					queue.Enqueue((next, newPath));
				}
			}
		}
		return null;
	}

	private static IEnumerable<TypeDef> ResolvePathTypes(TypeSig? sig)
	{
		if (sig is null)
			yield break;
		var unwrapped = sig.RemovePinnedAndModifiers();
		if (unwrapped is ByRefSig byRef)
		{
			foreach (var t in ResolvePathTypes(byRef.Next)) yield return t;
			yield break;
		}
		if (unwrapped is SZArraySig sz)
		{
			foreach (var t in ResolvePathTypes(sz.Next)) yield return t;
			yield break;
		}
		if (unwrapped is ArraySig array)
		{
			foreach (var t in ResolvePathTypes(array.Next)) yield return t;
			yield break;
		}
		if (unwrapped is PtrSig ptr)
		{
			foreach (var t in ResolvePathTypes(ptr.Next)) yield return t;
			yield break;
		}
		if (unwrapped is GenericInstSig generic)
		{
			var def = TryResolve(() => generic.GenericType?.ToTypeDefOrRef()?.ResolveTypeDef());
			if (def is not null)
				yield return def;
			foreach (var arg in generic.GenericArguments)
			{
				foreach (var t in ResolvePathTypes(arg)) yield return t;
			}
			yield break;
		}
		if (unwrapped.IsGenericParameter || unwrapped.IsFunctionPointer || unwrapped is FnPtrSig)
			yield break;
		var resolved = TryResolve(() => unwrapped.ToTypeDefOrRef()?.ResolveTypeDef());
		if (resolved is not null)
			yield return resolved;
	}

	// ---------------------------------------------------------------------
	// Cross-reference tools
	// ---------------------------------------------------------------------

	private static readonly HashSet<Code> InvokeCodes = new()
	{
		Code.Call, Code.Callvirt, Code.Newobj, Code.Ldftn, Code.Ldvirtftn,
	};

	private MethodDef ResolveTargetMethod(JsonObject args)
	{
		var assembly = ResolveAssemblyByArgs(args);
		var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
		return ResolveMethodForArgs(args, assembly, type);
	}

	private string FindCallers(JsonObject args)
	{
		var target = ResolveTargetMethod(args);
		var (offset, pageSize) = ResolvePageSize(args);
		var results = ScanForReferences(ins =>
		{
			if (!InvokeCodes.Contains(ins.OpCode.Code))
				return null;
			return ins.Operand is IMethod method && IsSameMethod(method, target) ? method.FullName : null;
		});
		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private sealed class CalleeAggregate
	{
		public string RefKind { get; }
		public string Signature { get; }
		public uint? Token { get; }
		public string? TargetAssembly { get; }
		public int FirstIlIndex { get; }
		public int Occurrences { get; set; }
		public HashSet<string> Opcodes { get; } = new(StringComparer.Ordinal);

		public CalleeAggregate(string refKind, string signature, uint? token, string? targetAssembly, int firstIlIndex)
		{
			RefKind = refKind;
			Signature = signature;
			Token = token;
			TargetAssembly = targetAssembly;
			FirstIlIndex = firstIlIndex;
		}
	}

	private string FindCallees(JsonObject args)
	{
		var target = ResolveTargetMethod(args);
		var (offset, pageSize) = ResolvePageSize(args);
		var ordered = new List<string>();
		var agg = new Dictionary<string, CalleeAggregate>(StringComparer.Ordinal);
		if (target.HasBody && target.Body is not null)
		{
			IList<Instruction>? instructions = null;
			try
			{
				target.Body.UpdateInstructionOffsets();
				instructions = target.Body.Instructions;
			}
			catch
			{
				instructions = null;
			}
			if (instructions is not null)
			{
				for (var i = 0; i < instructions.Count; i++)
				{
					var ins = instructions[i];
					var classified = ClassifyOperand(ins.Operand);
					if (classified is null)
						continue;
					var (kind, signature, token, asm) = classified.Value;
					if (!agg.TryGetValue(signature, out var entry))
					{
						entry = new CalleeAggregate(kind, signature, token, asm, i);
						agg[signature] = entry;
						ordered.Add(signature);
					}
					entry.Opcodes.Add(ins.OpCode.Name);
					entry.Occurrences++;
				}
			}
		}

		var results = ordered.Select(signature =>
		{
			var entry = agg[signature];
			return new Dictionary<string, object?>
			{
				["ref_kind"] = entry.RefKind,
				["signature"] = entry.Signature,
				["token"] = entry.Token,
				["target_assembly"] = entry.TargetAssembly,
				["opcodes"] = entry.Opcodes.OrderBy(o => o, StringComparer.Ordinal).ToList(),
				["occurrences"] = entry.Occurrences,
				["first_il_index"] = entry.FirstIlIndex,
			};
		}).ToList();
		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private (string Kind, string Signature, uint? Token, string? TargetAssembly)? ClassifyOperand(object? operand)
	{
		switch (operand)
		{
			case MethodDef md:
				return ("method", md.FullName, LoadedToken(md.Module, md.MDToken.Raw), LoadedAssemblyName(md.Module));
			case FieldDef fd:
				return ("field", fd.FullName, LoadedToken(fd.Module, fd.MDToken.Raw), LoadedAssemblyName(fd.Module));
			case TypeDef td:
				return ("type", td.FullName, LoadedToken(td.Module, td.MDToken.Raw), LoadedAssemblyName(td.Module));
			case MethodSpec ms:
			{
				var def = TryResolve(() => ms.ResolveMethodDef());
				return ("method", ms.FullName, def is null ? null : LoadedToken(def.Module, def.MDToken.Raw), def is null ? null : LoadedAssemblyName(def.Module));
			}
			case MemberRef mr when mr.IsMethodRef:
			{
				var def = TryResolve(() => mr.ResolveMethodDef());
				return ("method", mr.FullName, def is null ? null : LoadedToken(def.Module, def.MDToken.Raw), def is null ? null : LoadedAssemblyName(def.Module));
			}
			case MemberRef mr when mr.IsFieldRef:
			{
				var def = TryResolve(() => mr.ResolveFieldDef());
				return ("field", mr.FullName, def is null ? null : LoadedToken(def.Module, def.MDToken.Raw), def is null ? null : LoadedAssemblyName(def.Module));
			}
			case TypeRef tr:
			{
				var def = TryResolve(() => tr.ResolveTypeDef());
				return ("type", tr.FullName, def is null ? null : LoadedToken(def.Module, def.MDToken.Raw), def is null ? null : LoadedAssemblyName(def.Module));
			}
			case TypeSpec ts:
			{
				var def = TryResolve(() => ts.ResolveTypeDef());
				return ("type", ts.FullName, def is null ? null : LoadedToken(def.Module, def.MDToken.Raw), def is null ? null : LoadedAssemblyName(def.Module));
			}
			default:
				return null;
		}
	}

	private LoadedAssembly? FindLoadedAssembly(ModuleDef? module)
	{
		if (module is null)
			return null;
		foreach (var assembly in _workspace.Assemblies)
		{
			if (ReferenceEquals(assembly.Module, module))
				return assembly;
		}
		return null;
	}

	private string? LoadedAssemblyName(ModuleDef? module) => FindLoadedAssembly(module)?.Name;

	private uint? LoadedToken(ModuleDef? module, uint rawToken) =>
		FindLoadedAssembly(module) is not null ? rawToken : null;

	private string FindReferences(JsonObject args)
	{
		var kind = GetRequiredSpecString(args, "target_kind").Trim().ToLowerInvariant();
		var (offset, pageSize) = ResolvePageSize(args);
		List<Dictionary<string, object?>> results;
		switch (kind)
		{
			case "method":
			{
				var target = ResolveTargetMethod(args);
				results = ScanForReferences(ins =>
					ins.Operand is IMethod method && IsSameMethod(method, target) ? method.FullName : null);
				break;
			}
			case "field":
			{
				var assembly = ResolveAssemblyByArgs(args);
				var type = FindTypeInAssembly(assembly, GetTypeSpec(args));
				var fieldName = GetRequiredSpecString(args, "field_name");
				var field = type.Fields.FirstOrDefault(f => string.Equals(f.Name?.String, fieldName, StringComparison.Ordinal))
					?? throw new McpToolException(
						$"Field not found: {type.FullName}::{fieldName}. Candidates: {string.Join(", ", type.Fields.Select(f => f.Name?.String))}");
				results = ScanForReferences(ins =>
					ins.Operand is IField f && IsSameField(f, field) ? f.FullName : null);
				break;
			}
			case "type":
			{
				var assembly = ResolveAssemblyByArgs(args);
				var targetType = FindTypeInAssembly(assembly, GetTypeSpec(args));
				results = ScanForReferences(ins =>
					ins.Operand is ITypeDefOrRef t && IsSameType(t, targetType) ? t.FullName : null);
				break;
			}
			case "string":
			{
				var query = GetRequiredString(args, "query");
				var matches = BuildStringMatcher(query);
				results = ScanForReferences(ins =>
					ins.OpCode.Code == Code.Ldstr && ins.Operand is string s && matches(s) ? s : null);
				break;
			}
			default:
				throw new McpToolException($"unknown target_kind '{kind}' (expected method, field, type, or string)");
		}
		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private List<Dictionary<string, object?>> ScanForReferences(Func<Instruction, string?> probe)
	{
		var results = new List<Dictionary<string, object?>>();
		foreach (var assembly in _workspace.Assemblies)
		{
			foreach (var type in assembly.Module.GetTypes())
			{
				foreach (var method in type.Methods)
				{
					if (!method.HasBody || method.Body is null)
						continue;
					IList<Instruction> instructions;
					try
					{
						var body = method.Body;
						body.UpdateInstructionOffsets();
						instructions = body.Instructions;
					}
					catch
					{
						continue;
					}
					for (var i = 0; i < instructions.Count; i++)
					{
						var ins = instructions[i];
						var reference = probe(ins);
						if (reference is null)
							continue;
						results.Add(new Dictionary<string, object?>
						{
							["caller_assembly"] = assembly.Name,
							["caller_type"] = type.FullName,
							["caller_method"] = method.Name?.String ?? "",
							["caller_token"] = method.MDToken.Raw,
							["signature"] = method.FullName,
							["opcode"] = ins.OpCode.Name,
							["reference"] = reference,
							["il_index"] = i,
							["il_offset"] = (int)ins.Offset,
						});
					}
				}
			}
		}
		return results;
	}

	private string FindOverrides(JsonObject args)
	{
		var direction = (GetOptionalSpecString(args, "direction") ?? "overridden_by").Trim().ToLowerInvariant();
		var target = ResolveTargetMethod(args);
		var (offset, pageSize) = ResolvePageSize(args);
		var results = new List<Dictionary<string, object?>>();
		var seen = new HashSet<string>(StringComparer.Ordinal);

		if (direction == "overridden_by")
		{
			var targetType = target.DeclaringType ?? throw new McpToolException("target method has no declaring type");
			var targetIsInterface = targetType.IsInterface;
			foreach (var assembly in _workspace.Assemblies)
			{
				foreach (var type in assembly.Module.GetTypes())
				{
					if (SameTypeDef(type, targetType))
						continue;
					if (!HasOverrideCandidate(type, target))
						continue;
					var related = targetIsInterface
						? ImplementsInterface(type, targetType)
						: InheritsFromType(type, targetType);
					if (!related)
						continue;
					foreach (var method in type.Methods)
					{
						var match = targetIsInterface
							? ImplementsInterfaceMethod(method, target)
							: (method.IsVirtual && OverridesTarget(method, target));
						if (!match || !seen.Add(method.FullName))
							continue;
						results.Add(new Dictionary<string, object?>
						{
							["type"] = type.FullName,
							["method"] = method.Name?.String ?? "",
							["signature"] = method.FullName,
							["token"] = method.MDToken.Raw,
							["assembly"] = assembly.Name,
							["is_abstract"] = method.IsAbstract,
							["is_interface_impl"] = targetIsInterface,
						});
					}
				}
			}
		}
		else if (direction == "overrides")
		{
			var baseRef = target.DeclaringType?.BaseType;
			var guard = 0;
			while (baseRef is not null && guard++ < 50)
			{
				var baseDef = TryResolve(() => baseRef.ResolveTypeDef());
				if (baseDef is null)
					break;
				foreach (var method in baseDef.Methods)
				{
					if (!method.IsVirtual || !SameOverrideSignature(method, target) || !seen.Add(method.FullName))
						continue;
					results.Add(new Dictionary<string, object?>
					{
						["type"] = baseDef.FullName,
						["method"] = method.Name?.String ?? "",
						["signature"] = method.FullName,
						["token"] = method.MDToken.Raw,
						["assembly"] = GetModuleAssemblyName(baseDef.Module),
						["is_abstract"] = method.IsAbstract,
						["is_interface_impl"] = false,
					});
				}
				baseRef = baseDef.BaseType;
			}
			foreach (var mo in target.Overrides)
			{
				var decl = TryResolve(() => mo.MethodDeclaration?.ResolveMethodDef());
				if (decl is null || !seen.Add(decl.FullName))
					continue;
				results.Add(new Dictionary<string, object?>
				{
					["type"] = decl.DeclaringType?.FullName ?? "Unknown",
					["method"] = decl.Name?.String ?? "",
					["signature"] = decl.FullName,
					["token"] = decl.MDToken.Raw,
					["assembly"] = GetModuleAssemblyName(decl.Module),
					["is_abstract"] = decl.IsAbstract,
					["is_interface_impl"] = false,
				});
			}
		}
		else
		{
			throw new McpToolException($"unknown direction '{direction}' (expected overridden_by or overrides)");
		}

		return CreatePaginatedResponse(results, offset, pageSize);
	}

	private static bool SameTypeDef(TypeDef a, TypeDef b) =>
		ReferenceEquals(a, b) || (a.MDToken.Raw == b.MDToken.Raw && ReferenceEquals(a.Module, b.Module));

	private static bool InheritsFromType(TypeDef type, TypeDef ancestor)
	{
		var current = type.BaseType;
		var guard = 0;
		while (current is not null && guard++ < 50)
		{
			var def = TryResolve(() => current.ResolveTypeDef());
			if (def is null)
				break;
			if (SameTypeDef(def, ancestor))
				return true;
			current = def.BaseType;
		}
		return false;
	}

	private static bool SameOverrideSignature(MethodDef a, MethodDef b) =>
		a.Name == b.Name && a.MethodSig is not null && b.MethodSig is not null &&
		new SigComparer().Equals(a.MethodSig, b.MethodSig);

	private static bool HasOverrideCandidate(TypeDef type, MethodDef target)
	{
		foreach (var method in type.Methods)
		{
			if (method.HasOverrides || method.Name == target.Name)
				return true;
		}
		return false;
	}

	private static bool ImplementsInterface(TypeDef type, TypeDef iface)
	{
		var visited = new HashSet<TypeDef>();
		TypeDef? current = type;
		var guard = 0;
		while (current is not null && guard++ < 100)
		{
			foreach (var impl in current.Interfaces)
			{
				var idef = TryResolve(() => impl.Interface?.ResolveTypeDef());
				if (idef is not null && InterfaceMatchesOrExtends(idef, iface, visited))
					return true;
			}
			current = TryResolve(() => current.BaseType?.ResolveTypeDef());
		}
		return false;
	}

	private static bool InterfaceMatchesOrExtends(TypeDef candidate, TypeDef iface, HashSet<TypeDef> visited)
	{
		if (!visited.Add(candidate))
			return false;
		if (SameTypeDef(candidate, iface))
			return true;
		foreach (var impl in candidate.Interfaces)
		{
			var idef = TryResolve(() => impl.Interface?.ResolveTypeDef());
			if (idef is not null && InterfaceMatchesOrExtends(idef, iface, visited))
				return true;
		}
		return false;
	}

	private static bool ImplementsInterfaceMethod(MethodDef method, MethodDef ifaceMethod)
	{
		foreach (var mo in method.Overrides)
		{
			var decl = TryResolve(() => mo.MethodDeclaration?.ResolveMethodDef());
			if (decl is not null && ReferenceEquals(decl, ifaceMethod))
				return true;
		}
		return !method.IsStatic && method.Name == ifaceMethod.Name && SameOverrideSignature(method, ifaceMethod);
	}

	private static bool OverridesTarget(MethodDef method, MethodDef target)
	{
		if (method.IsReuseSlot && SameOverrideSignature(method, target))
			return true;
		foreach (var mo in method.Overrides)
		{
			var decl = TryResolve(() => mo.MethodDeclaration?.ResolveMethodDef());
			if (decl is not null && ReferenceEquals(decl, target))
				return true;
		}
		return false;
	}

	private static bool IsSameMethod(IMethod candidate, MethodDef target)
	{
		var def = TryResolve(() => candidate.ResolveMethodDef());
		if (def is not null)
			return ReferenceEquals(def, target) || (def.MDToken.Raw == target.MDToken.Raw && ReferenceEquals(def.Module, target.Module));
		return string.Equals(candidate.FullName, target.FullName, StringComparison.Ordinal);
	}

	private static bool IsSameField(IField candidate, FieldDef target)
	{
		var def = TryResolve(() => candidate.ResolveFieldDef());
		if (def is not null)
			return ReferenceEquals(def, target) || (def.MDToken.Raw == target.MDToken.Raw && ReferenceEquals(def.Module, target.Module));
		return string.Equals(candidate.FullName, target.FullName, StringComparison.Ordinal);
	}

	private static bool IsSameType(ITypeDefOrRef candidate, TypeDef target)
	{
		var def = TryResolve(() => candidate.ResolveTypeDef());
		if (def is not null)
			return ReferenceEquals(def, target) || (def.MDToken.Raw == target.MDToken.Raw && ReferenceEquals(def.Module, target.Module));
		return string.Equals(candidate.FullName, target.FullName, StringComparison.Ordinal);
	}
}
