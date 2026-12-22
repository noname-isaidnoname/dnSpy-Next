using System.Diagnostics;
using System.Reflection;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

/// <summary>Computes callers, callees, field/type references and member summaries for a tree node.</summary>
public sealed partial class AssemblyAnalyzer
{
	private const int MaxTypeReferences = 200;
	private const int MaxTypeReferencedBy = 300;

	/// <summary>
	/// Analyzes a tree node. The group set preserves the legacy UI contract (notably an event
	/// target keeps its single Callers group); use <see cref="AnalyzeDetailed"/> or
	/// <see cref="AnalyzeReport"/> for all baseline-like sections including event accessors/raising.
	/// </summary>
	public AnalysisResult Analyze(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(node);
		return BuildResultFromReport(AnalyzeReportCore(workspace, node, detailed: false, cancellationToken));
	}

	/// <summary>Like <see cref="Analyze"/>, but includes event accessor/raised-by/override sections.</summary>
	public AnalysisResult AnalyzeDetailed(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(node);
		return BuildResultFromReport(AnalyzeReportCore(workspace, node, detailed: true, cancellationToken));
	}

	/// <summary>Full report with section/category metadata for tree-expansion and context menus.</summary>
	public AnalysisReport AnalyzeReport(AssemblyWorkspace workspace, AssemblyTreeNode node, CancellationToken cancellationToken = default)
	{
		ArgumentNullException.ThrowIfNull(workspace);
		ArgumentNullException.ThrowIfNull(node);
		return AnalyzeReportCore(workspace, node, detailed: true, cancellationToken);
	}

	private static (string Title, string Summary, List<AnalysisGroup> Groups) AnalyzeMethod(
		MethodDef target,
		LoadedAssembly assembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var callers = CollectMethodCallers(assemblies, index, new[] { target }, cancellationToken);

		var callees = new List<AnalysisItem>();
		var fields = new List<AnalysisItem>();
		var types = new List<AnalysisItem>();
		var seenCallees = new HashSet<string>(StringComparer.Ordinal);
		var seenFields = new HashSet<string>(StringComparer.Ordinal);
		var seenTypes = new HashSet<string>(StringComparer.Ordinal);

		CilBody? body;
		try
		{
			body = target.Body;
		}
		catch
		{
			body = null;
		}

		if (body is not null)
		{
			try
			{
				foreach (var local in body.Variables)
				{
					cancellationToken.ThrowIfCancellationRequested();
					AddReferencedTypeSig(local.Type, assembly, index, types, seenTypes, MaxTypeReferences);
				}

				var counter = 0;
				foreach (var instruction in body.Instructions)
				{
					if ((++counter & 0xFF) == 0)
						cancellationToken.ThrowIfCancellationRequested();

					var code = instruction.OpCode.Code;
					if (IsMethodCallCode(code))
						AddCallee(instruction.Operand, assembly, index, callees, seenCallees);
					if (IsFieldAccessCode(code))
						AddFieldAccess(instruction.Operand, assembly, index, fields, seenFields);
					CollectInstructionTypeReferences(instruction.Operand, assembly, index, types, seenTypes, MaxTypeReferences);
				}
			}
			catch (OperationCanceledException)
			{
				throw;
			}
			catch
			{
				// A malformed body only drops the remaining scan for this method.
			}
		}

		var groups = new List<AnalysisGroup>
		{
			new($"Callers ({callers.Count})", callers),
			new($"Callees ({callees.Count})", callees),
			new($"Fields Accessed ({fields.Count})", fields),
			new($"Types Referenced ({types.Count})", types),
		};
		var summary = $"{callers.Count} callers · {callees.Count} callees · {fields.Count} fields · {types.Count} types";
		return (FormatMethodTitle(target), summary, groups);
	}

	private static (string Title, string Summary, List<AnalysisGroup> Groups) AnalyzeType(
		TypeDef target,
		LoadedAssembly targetAssembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var groups = new List<AnalysisGroup>();
		var baseAndInterfaceCount = 0;

		var baseItems = new List<AnalysisItem>();
		if (target.BaseType is { } baseType)
		{
			var baseKey = AnalysisWorkspaceIndex.NormalizeTypeName(AnalysisWorkspaceIndex.GetTypeName(baseType));
			if (baseKey.Length > 0 && baseKey != "System.Object")
			{
				baseItems.Add(DescribeTypeItem(AnalysisItemKind.BaseType, baseType, targetAssembly, index));
				groups.Add(new AnalysisGroup("Base Type", baseItems));
				baseAndInterfaceCount += baseItems.Count;
			}
		}

		var interfaceItems = new List<AnalysisItem>();
		foreach (var impl in target.Interfaces)
		{
			cancellationToken.ThrowIfCancellationRequested();
			if (impl.Interface is { } iface)
				interfaceItems.Add(DescribeTypeItem(AnalysisItemKind.Interface, iface, targetAssembly, index));
		}
		groups.Add(new AnalysisGroup("Interfaces", interfaceItems));
		baseAndInterfaceCount += interfaceItems.Count;

		var targetKey = AnalysisWorkspaceIndex.NormalizeTypeName(target.FullName);
		var derivedItems = new List<AnalysisItem>();
		if (targetKey.Length > 0)
		{
			foreach (var assembly in assemblies)
			{
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var type in assembly.Module.GetTypes())
				{
					cancellationToken.ThrowIfCancellationRequested();
					if (ReferenceEquals(type, target) || type.Module == target.Module && type.MDToken.Raw == target.MDToken.Raw)
						continue;
					if (!TypeMatches(type.BaseType, targetKey) && !type.Interfaces.Any(i => TypeMatches(i.Interface, targetKey)))
						continue;

					derivedItems.Add(new AnalysisItem(
						AnalysisItemKind.DerivedType,
						assembly,
						unchecked((int)type.MDToken.Raw),
						DisplayFormatter.FormatTypeDefFullName(type),
						$"in {assembly.Name}",
						true));
				}
			}
		}
		groups.Add(new AnalysisGroup("Derived Types", derivedItems));

		var members = new List<AnalysisItem>();
		foreach (var field in target.Fields)
		{
			members.Add(new AnalysisItem(
				AnalysisItemKind.Member,
				targetAssembly,
				unchecked((int)field.MDToken.Raw),
				$"{ShortTypeName(target)}.{DisplayFormatter.FormatField(field)}",
				"field",
				true));
		}
		foreach (var method in target.Methods)
		{
			members.Add(new AnalysisItem(
				AnalysisItemKind.Member,
				targetAssembly,
				unchecked((int)method.MDToken.Raw),
				FormatMethodTitle(method),
				"method",
				true));
		}
		foreach (var property in target.Properties)
		{
			members.Add(new AnalysisItem(
				AnalysisItemKind.Member,
				targetAssembly,
				unchecked((int)property.MDToken.Raw),
				$"{ShortTypeName(target)}.{DisplayFormatter.FormatProperty(property)}",
				"property",
				true));
		}
		foreach (var evt in target.Events)
		{
			members.Add(new AnalysisItem(
				AnalysisItemKind.Member,
				targetAssembly,
				unchecked((int)evt.MDToken.Raw),
				$"{ShortTypeName(target)}.{DisplayFormatter.FormatEvent(evt)}",
				"event",
				true));
		}
		groups.Add(new AnalysisGroup($"Members ({members.Count})", members));

		var referencedBy = CollectMethodsReferencingType(assemblies, target, targetKey, index, cancellationToken);
		groups.Add(new AnalysisGroup($"Referenced By ({referencedBy.Count})", referencedBy));

		var summary = $"{baseAndInterfaceCount} base/interfaces · {derivedItems.Count} derived · {members.Count} members · {referencedBy.Count} references";
		return (DisplayFormatter.FormatTypeDefFullName(target), summary, groups);
	}

	private static (string Title, string Summary, List<AnalysisGroup> Groups) AnalyzeField(
		FieldDef target,
		LoadedAssembly assembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var callers = CollectFieldCallers(assemblies, index, target, cancellationToken);
		var groups = new List<AnalysisGroup>
		{
			new($"Callers ({callers.Count})", callers),
		};
		var title = $"{ShortTypeName(target.DeclaringType)}.{target.Name}";
		return (title, $"{callers.Count} callers", groups);
	}

	private static (string Title, string Summary, List<AnalysisGroup> Groups) AnalyzeAccessorTarget(
		string title,
		IReadOnlyList<MethodDef> accessors,
		LoadedAssembly assembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var callers = accessors.Count == 0
			? new List<AnalysisItem>()
			: CollectMethodCallers(assemblies, index, accessors, cancellationToken);
		var groups = new List<AnalysisGroup>
		{
			new($"Callers ({callers.Count})", callers),
		};
		return (title, $"{callers.Count} callers", groups);
	}

	private static void AddIfNotNull(List<MethodDef> accessors, HashSet<int> seenTokens, MethodDef? method)
	{
		if (method is not null && seenTokens.Add(unchecked((int)method.MDToken.Raw)))
			accessors.Add(method);
	}

	private static List<MethodDef> CollectPropertyAccessors(PropertyDef property)
	{
		var result = new List<MethodDef>();
		var seen = new HashSet<int>();
		AddIfNotNull(result, seen, property.GetMethod);
		AddIfNotNull(result, seen, property.SetMethod);
		foreach (var method in property.GetMethods)
			AddIfNotNull(result, seen, method);
		foreach (var method in property.SetMethods)
			AddIfNotNull(result, seen, method);
		foreach (var method in property.OtherMethods)
			AddIfNotNull(result, seen, method);
		return result;
	}

	private static List<MethodDef> CollectEventAccessors(EventDef evt)
	{
		var result = new List<MethodDef>();
		var seen = new HashSet<int>();
		AddIfNotNull(result, seen, evt.AddMethod);
		AddIfNotNull(result, seen, evt.RemoveMethod);
		AddIfNotNull(result, seen, evt.InvokeMethod);
		foreach (var method in evt.OtherMethods)
			AddIfNotNull(result, seen, method);
		return result;
	}

	private static List<AnalysisItem> CollectMethodCallers(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		IReadOnlyList<MethodDef> targets,
		CancellationToken cancellationToken)
	{
		var results = new List<AnalysisItem>();
		var seen = new HashSet<(LoadedAssembly, int)>();
		var expandedTargets = ExpandMethodTargets(targets, index);
		foreach (var assembly in assemblies)
		{
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var type in assembly.Module.GetTypes())
			{
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var method in type.Methods)
				{
					cancellationToken.ThrowIfCancellationRequested();
					CilBody? body;
					try
					{
						body = method.Body;
					}
					catch
					{
						continue;
					}
					if (body is null)
						continue;

					var isCaller = false;
					var matchOffset = 0;
					var matchToken = 0;
					try
					{
						var counter = 0;
						foreach (var instruction in body.Instructions)
						{
							if ((++counter & 0x3FF) == 0)
								cancellationToken.ThrowIfCancellationRequested();
							if (!IsMethodCallCode(instruction.OpCode.Code))
								continue;
							if (OperandMatchesAnyMethod(instruction.Operand, expandedTargets, index))
							{
								isCaller = true;
								matchOffset = unchecked((int)instruction.Offset);
								matchToken = GetOperandToken(instruction.Operand);
								break;
							}
						}
					}
					catch (OperationCanceledException)
					{
						throw;
					}
					catch
					{
						continue;
					}

					if (!isCaller)
						continue;
					var token = unchecked((int)method.MDToken.Raw);
					if (!seen.Add((assembly, token)))
						continue;
					results.Add(AnalysisPdbSourceMap.WithSource(assembly, new AnalysisItem(
						AnalysisItemKind.Caller,
						assembly,
						token,
						FormatMethodTitle(method),
						$"in {assembly.Name}",
						true,
						ILOffset: matchOffset,
						ReferenceToken: matchToken), token, matchOffset));
				}
			}
		}
		return results;
	}

	private static List<AnalysisItem> CollectFieldCallers(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		FieldDef target,
		CancellationToken cancellationToken)
	{
		var results = new List<AnalysisItem>();
		var seen = new HashSet<(LoadedAssembly, int)>();
		foreach (var assembly in assemblies)
		{
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var type in assembly.Module.GetTypes())
			{
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var method in type.Methods)
				{
					cancellationToken.ThrowIfCancellationRequested();
					CilBody? body;
					try
					{
						body = method.Body;
					}
					catch
					{
						continue;
					}
					if (body is null)
						continue;

					var isCaller = false;
					var matchOffset = 0;
					var matchToken = 0;
					try
					{
						var counter = 0;
						foreach (var instruction in body.Instructions)
						{
							if ((++counter & 0x3FF) == 0)
								cancellationToken.ThrowIfCancellationRequested();
							if (!IsFieldAccessCode(instruction.OpCode.Code))
								continue;
							if (OperandMatchesField(instruction.Operand, target, index))
							{
								isCaller = true;
								matchOffset = unchecked((int)instruction.Offset);
								matchToken = GetOperandToken(instruction.Operand);
								break;
							}
						}
					}
					catch (OperationCanceledException)
					{
						throw;
					}
					catch
					{
						continue;
					}

					if (!isCaller)
						continue;
					var token = unchecked((int)method.MDToken.Raw);
					if (!seen.Add((assembly, token)))
						continue;
					results.Add(AnalysisPdbSourceMap.WithSource(assembly, new AnalysisItem(
						AnalysisItemKind.Caller,
						assembly,
						token,
						FormatMethodTitle(method),
						$"in {assembly.Name}",
						true,
						ILOffset: matchOffset,
						ReferenceToken: matchToken), token, matchOffset));
				}
			}
		}
		return results;
	}

	private static List<AnalysisItem> CollectMethodsReferencingType(
		IReadOnlyList<LoadedAssembly> assemblies,
		TypeDef target,
		string targetKey,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		var results = new List<AnalysisItem>();
		var seen = new HashSet<(LoadedAssembly, int)>();
		if (targetKey.Length == 0)
			return results;

		foreach (var assembly in assemblies)
		{
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var type in assembly.Module.GetTypes())
			{
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var method in type.Methods)
				{
					cancellationToken.ThrowIfCancellationRequested();
					if (ReferenceEquals(method.DeclaringType, target) ||
						method.DeclaringType is { } decl && decl.Module == target.Module && decl.MDToken.Raw == target.MDToken.Raw)
						continue;

					CilBody? body;
					try
					{
						body = method.Body;
					}
					catch
					{
						continue;
					}
					if (body is null)
						continue;

					var matcher = new TypeReferenceMatcher(targetKey);
					var referencesTarget = false;
					var matchOffset = 0;
					try
					{
						var counter = 0;
						foreach (var instruction in body.Instructions)
						{
							if ((++counter & 0x3FF) == 0)
								cancellationToken.ThrowIfCancellationRequested();
							if (matcher.OperandMatches(instruction.Operand))
							{
								referencesTarget = true;
								matchOffset = unchecked((int)instruction.Offset);
								break;
							}
						}
					}
					catch (OperationCanceledException)
					{
						throw;
					}
					catch
					{
						continue;
					}

					if (!referencesTarget)
						continue;
					if (results.Count >= MaxTypeReferencedBy)
						return results;
					var token = unchecked((int)method.MDToken.Raw);
					if (!seen.Add((assembly, token)))
						continue;
					results.Add(AnalysisPdbSourceMap.WithSource(assembly, new AnalysisItem(
						AnalysisItemKind.TypeReference,
						assembly,
						token,
						FormatMethodTitle(method),
						$"in {assembly.Name}",
						true,
						ILOffset: matchOffset,
						ReferenceToken: unchecked((int)target.MDToken.Raw)), token, matchOffset));
				}
			}
		}
		return results;
	}

	private static AnalysisItem DescribeTypeItem(
		AnalysisItemKind kind,
		ITypeDefOrRef typeRef,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index)
	{
		var resolved = index.ResolveType(typeRef);
		if (resolved is { } local)
		{
			return new AnalysisItem(
				kind,
				local.Assembly,
				unchecked((int)local.Type.MDToken.Raw),
				DisplayFormatter.FormatTypeDefFullName(local.Type),
				$"in {local.Assembly.Name}",
				true);
		}
		var name = AnalysisWorkspaceIndex.GetDisplayTypeName(typeRef);
		return new AnalysisItem(
			kind,
			contextAssembly,
			0,
			string.IsNullOrEmpty(name) ? "?" : name,
			"external",
			false);
	}

	private static int GetOperandToken(object? operand)
	{
		if (operand is MethodSpec ms)
			operand = ms.Method;
		if (operand is IMemberRef mr)
		{
			try { return unchecked((int)mr.MDToken.Raw); } catch { }
		}
		if (operand is IMDTokenProvider tok)
		{
			try { return unchecked((int)tok.MDToken.Raw); } catch { }
		}
		return 0;
	}

	private static void AddCallee(
		object? operand,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index,
		List<AnalysisItem> items,
		HashSet<string> seen)
	{
		if (operand is MethodSpec ms)
			operand = ms.Method;

		switch (operand)
		{
			case MethodDef methodDef:
			{
				if (index.GetAssembly(methodDef.Module) is { } localAssembly)
				{
					var token = unchecked((int)methodDef.MDToken.Raw);
					var key = $"L:{localAssembly.Id}:{token:X8}";
					if (!seen.Add(key))
						return;
					items.Add(new AnalysisItem(
						AnalysisItemKind.Callee,
						localAssembly,
						token,
						FormatMethodTitle(methodDef),
						$"in {localAssembly.Name}",
						true));
				}
				else
				{
					var declaringName = methodDef.DeclaringType is { } decl
						? DisplayFormatter.FormatTypeDefFullName(decl)
						: "?";
					var title = $"{declaringName}.{methodDef.Name?.String ?? "?"}";
					var key = $"E:{title}";
					if (!seen.Add(key))
						return;
					items.Add(new AnalysisItem(
						AnalysisItemKind.Callee,
						contextAssembly,
						0,
						title,
						"external",
						false));
				}
				return;
			}
			case MemberRef memberRef:
			{
				var declaringName = AnalysisWorkspaceIndex.GetDisplayTypeName(memberRef.DeclaringType);
				var name = memberRef.Name?.String ?? "?";
				var paramCount = memberRef.MethodSig?.Params.Count ?? -1;
				var normalizedDeclaring = AnalysisWorkspaceIndex.NormalizeTypeName(declaringName);
				if (index.ResolveMethod(normalizedDeclaring, name, paramCount) is { } resolved)
				{
					var token = unchecked((int)resolved.Method.MDToken.Raw);
					var key = $"L:{resolved.Assembly.Id}:{token:X8}";
					if (!seen.Add(key))
						return;
					items.Add(new AnalysisItem(
						AnalysisItemKind.Callee,
						resolved.Assembly,
						token,
						FormatMethodTitle(resolved.Method),
						$"in {resolved.Assembly.Name}",
						true));
				}
				else
				{
					var title = string.IsNullOrEmpty(declaringName) ? name : $"{declaringName}.{name}";
					var key = $"E:{normalizedDeclaring}::{name}({paramCount})";
					if (!seen.Add(key))
						return;
					items.Add(new AnalysisItem(
						AnalysisItemKind.Callee,
						contextAssembly,
						0,
						title,
						"external",
						false));
				}
				return;
			}
		}
	}

	private static void AddFieldAccess(
		object? operand,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index,
		List<AnalysisItem> items,
		HashSet<string> seen)
	{
		switch (operand)
		{
			case FieldDef fieldDef:
			{
				if (index.GetAssembly(fieldDef.Module) is { } localAssembly)
				{
					var token = unchecked((int)fieldDef.MDToken.Raw);
					var key = $"L:{localAssembly.Id}:{token:X8}";
					if (!seen.Add(key))
						return;
					items.Add(new AnalysisItem(
						AnalysisItemKind.FieldAccess,
						localAssembly,
						token,
						$"{ShortTypeName(fieldDef.DeclaringType)}.{fieldDef.Name}",
						$"in {localAssembly.Name}",
						true));
				}
				else
				{
					var declaringName = fieldDef.DeclaringType is { } decl
						? DisplayFormatter.FormatTypeDefFullName(decl)
						: "?";
					var title = $"{declaringName}.{fieldDef.Name?.String ?? "?"}";
					var key = $"E:{title}";
					if (!seen.Add(key))
						return;
					items.Add(new AnalysisItem(
						AnalysisItemKind.FieldAccess,
						contextAssembly,
						0,
						title,
						"external",
						false));
				}
				return;
			}
			case MemberRef memberRef:
			{
				var declaringName = AnalysisWorkspaceIndex.GetDisplayTypeName(memberRef.DeclaringType);
				var name = memberRef.Name?.String ?? "?";
				var normalizedDeclaring = AnalysisWorkspaceIndex.NormalizeTypeName(declaringName);
				if (index.ResolveField(normalizedDeclaring, name) is { } resolved)
				{
					var token = unchecked((int)resolved.Field.MDToken.Raw);
					var key = $"L:{resolved.Assembly.Id}:{token:X8}";
					if (!seen.Add(key))
						return;
					items.Add(new AnalysisItem(
						AnalysisItemKind.FieldAccess,
						resolved.Assembly,
						token,
						$"{ShortTypeName(resolved.Field.DeclaringType)}.{resolved.Field.Name}",
						$"in {resolved.Assembly.Name}",
						true));
				}
				else
				{
					var title = string.IsNullOrEmpty(declaringName) ? name : $"{declaringName}.{name}";
					var key = $"E:{normalizedDeclaring}::{name}";
					if (!seen.Add(key))
						return;
					items.Add(new AnalysisItem(
						AnalysisItemKind.FieldAccess,
						contextAssembly,
						0,
						title,
						"external",
						false));
				}
				return;
			}
		}
	}

	private static void CollectInstructionTypeReferences(
		object? operand,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index,
		List<AnalysisItem> items,
		HashSet<string> seen,
		int limit)
	{
		switch (operand)
		{
			case TypeSpec typeSpec:
				AddReferencedTypeSig(typeSpec.TypeSig, contextAssembly, index, items, seen, limit);
				break;
			case ITypeDefOrRef typeDefOrRef:
				AddReferencedType(typeDefOrRef, contextAssembly, index, items, seen, limit);
				break;
			case MethodSpec methodSpec:
				AddMethodOperandTypeReferences(methodSpec.Method, contextAssembly, index, items, seen, limit);
				if (methodSpec.Instantiation is GenericInstMethodSig genericInst)
				{
					foreach (var arg in genericInst.GenericArguments)
						AddReferencedTypeSig(arg, contextAssembly, index, items, seen, limit);
				}
				break;
			case MethodDef methodDef:
				AddReferencedType(methodDef.DeclaringType, contextAssembly, index, items, seen, limit);
				AddMethodSigTypeReferences(methodDef.MethodSig, contextAssembly, index, items, seen, limit);
				break;
			case FieldDef fieldDef:
				AddReferencedType(fieldDef.DeclaringType, contextAssembly, index, items, seen, limit);
				AddReferencedTypeSig(fieldDef.FieldType, contextAssembly, index, items, seen, limit);
				break;
			case MemberRef memberRef:
				if (memberRef.MethodSig is { } methodSig)
				{
					AddReferencedType(memberRef.DeclaringType, contextAssembly, index, items, seen, limit);
					AddMethodSigTypeReferences(methodSig, contextAssembly, index, items, seen, limit);
				}
				else if (memberRef.FieldSig is { } fieldSig)
				{
					AddReferencedType(memberRef.DeclaringType, contextAssembly, index, items, seen, limit);
					AddReferencedTypeSig(fieldSig.Type, contextAssembly, index, items, seen, limit);
				}
				else
				{
					AddReferencedType(memberRef.DeclaringType, contextAssembly, index, items, seen, limit);
				}
				break;
		}
	}

	private static void AddMethodOperandTypeReferences(
		IMethodDefOrRef? method,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index,
		List<AnalysisItem> items,
		HashSet<string> seen,
		int limit)
	{
		switch (method)
		{
			case MethodDef methodDef:
				AddReferencedType(methodDef.DeclaringType, contextAssembly, index, items, seen, limit);
				AddMethodSigTypeReferences(methodDef.MethodSig, contextAssembly, index, items, seen, limit);
				break;
			case MemberRef memberRef:
				AddReferencedType(memberRef.DeclaringType, contextAssembly, index, items, seen, limit);
				AddMethodSigTypeReferences(memberRef.MethodSig, contextAssembly, index, items, seen, limit);
				break;
		}
	}

	private static void AddMethodSigTypeReferences(
		MethodSig? signature,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index,
		List<AnalysisItem> items,
		HashSet<string> seen,
		int limit)
	{
		if (signature is null)
			return;
		AddReferencedTypeSig(signature.RetType, contextAssembly, index, items, seen, limit);
		if (signature.Params is not null)
		{
			foreach (var parameter in signature.Params)
				AddReferencedTypeSig(parameter, contextAssembly, index, items, seen, limit);
		}
	}

	private static void AddReferencedType(
		ITypeDefOrRef? typeRef,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index,
		List<AnalysisItem> items,
		HashSet<string> seen,
		int limit)
	{
		if (typeRef is null || items.Count >= limit)
			return;
		if (typeRef is TypeSpec typeSpec)
		{
			AddReferencedTypeSig(typeSpec.TypeSig, contextAssembly, index, items, seen, limit);
			return;
		}
		var name = AnalysisWorkspaceIndex.GetTypeName(typeRef);
		AddReferencedTypeByName(name, contextAssembly, index, items, seen, limit);
	}

	private static void AddReferencedTypeSig(
		TypeSig? signature,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index,
		List<AnalysisItem> items,
		HashSet<string> seen,
		int limit)
	{
		if (signature is null || items.Count >= limit)
			return;

		var sig = signature.RemovePinnedAndModifiers();
		if (sig is null)
			return;
		if (sig is ByRefSig byRef)
		{
			AddReferencedTypeSig(byRef.Next, contextAssembly, index, items, seen, limit);
			return;
		}
		if (sig is PtrSig ptr)
		{
			AddReferencedTypeSig(ptr.Next, contextAssembly, index, items, seen, limit);
			return;
		}
		if (sig is SZArraySig szArray)
		{
			AddReferencedTypeSig(szArray.Next, contextAssembly, index, items, seen, limit);
			return;
		}
		if (sig is ArraySig array)
		{
			AddReferencedTypeSig(array.Next, contextAssembly, index, items, seen, limit);
			return;
		}
		if (sig is GenericInstSig genericInst)
		{
			AddReferencedTypeSig(genericInst.GenericType, contextAssembly, index, items, seen, limit);
			foreach (var argument in genericInst.GenericArguments)
				AddReferencedTypeSig(argument, contextAssembly, index, items, seen, limit);
			return;
		}
		if (sig.IsGenericParameter || sig.IsFunctionPointer || sig is FnPtrSig)
			return;

		AddReferencedTypeByName(sig.FullName, contextAssembly, index, items, seen, limit);
	}

	private static void AddReferencedTypeByName(
		string? rawName,
		LoadedAssembly contextAssembly,
		AnalysisWorkspaceIndex index,
		List<AnalysisItem> items,
		HashSet<string> seen,
		int limit)
	{
		if (string.IsNullOrWhiteSpace(rawName) || items.Count >= limit)
			return;
		var key = AnalysisWorkspaceIndex.NormalizeTypeName(rawName);
		if (key.Length == 0 || !seen.Add(key))
			return;

		if (index.FindType(key) is { } local)
		{
			items.Add(new AnalysisItem(
				AnalysisItemKind.TypeReference,
				local.Assembly,
				unchecked((int)local.Type.MDToken.Raw),
				DisplayFormatter.FormatTypeDefFullName(local.Type),
				$"in {local.Assembly.Name}",
				true));
		}
		else
		{
			items.Add(new AnalysisItem(
				AnalysisItemKind.TypeReference,
				contextAssembly,
				0,
				rawName,
				"external",
				false));
		}
	}

	/// <summary>
	/// Expands a target method with the interface/base methods it implements, so calls made through
	/// an interface or base type (for example <c>callvirt ITaskRepository::AddAsync</c>) count as callers.
	/// </summary>
	private static List<MethodDef> ExpandMethodTargets(IReadOnlyList<MethodDef> targets, AnalysisWorkspaceIndex index)
	{
		if (targets.Count == 0)
			return new List<MethodDef>();
		var expanded = new List<MethodDef>(targets);
		var seen = new HashSet<(ModuleDef, uint)>();
		foreach (var target in targets)
			seen.Add((target.Module, target.MDToken.Raw));

		void AddRelated(MethodDef target, TypeDef relatedType)
		{
			var name = target.Name?.String ?? "";
			var parameterCount = target.MethodSig?.Params.Count ?? -1;
			foreach (var candidate in relatedType.Methods)
			{
				if (!string.Equals(candidate.Name?.String ?? "", name, StringComparison.Ordinal))
					continue;
				if ((candidate.MethodSig?.Params.Count ?? -1) != parameterCount)
					continue;
				if (seen.Add((candidate.Module, candidate.MDToken.Raw)))
					expanded.Add(candidate);
			}
		}

		foreach (var target in targets)
		{
			var declaring = target.DeclaringType;
			if (declaring is null)
				continue;

			// Interfaces implemented directly or transitively.
			var interfaceQueue = new Queue<TypeDef>();
			var seenInterfaces = new HashSet<(ModuleDef, uint)>();
			foreach (var impl in declaring.Interfaces)
			{
				if (index.ResolveType(impl.Interface) is { } resolvedInterface &&
					seenInterfaces.Add((resolvedInterface.Type.Module, resolvedInterface.Type.MDToken.Raw)))
					interfaceQueue.Enqueue(resolvedInterface.Type);
			}
			while (interfaceQueue.Count > 0)
			{
				var iface = interfaceQueue.Dequeue();
				AddRelated(target, iface);
				foreach (var impl in iface.Interfaces)
				{
					if (index.ResolveType(impl.Interface) is { } resolvedInterface &&
						seenInterfaces.Add((resolvedInterface.Type.Module, resolvedInterface.Type.MDToken.Raw)))
						interfaceQueue.Enqueue(resolvedInterface.Type);
				}
			}

			// Base class chain (virtual/override dispatch).
			var baseRef = declaring.BaseType;
			var guard = 0;
			while (baseRef is not null && guard++ < 64)
			{
				if (index.ResolveType(baseRef) is not { } resolvedBase)
					break;
				AddRelated(target, resolvedBase.Type);
				baseRef = resolvedBase.Type.BaseType;
			}
		}
		return expanded;
	}

	private static bool OperandMatchesAnyMethod(
		object? operand,
		IReadOnlyList<MethodDef> targets,
		AnalysisWorkspaceIndex index)
	{
		if (operand is MethodSpec methodSpec)
			operand = methodSpec.Method;

		switch (operand)
		{
			case MethodDef methodDef:
				foreach (var target in targets)
				{
					if (ReferenceEquals(methodDef, target) ||
						methodDef.Module == target.Module && methodDef.MDToken.Raw == target.MDToken.Raw)
						return true;
				}
				return false;

			case MemberRef memberRef:
			{
				var name = memberRef.Name?.String ?? "";
				var paramCount = memberRef.MethodSig?.Params.Count ?? -1;
				var declaringKey = AnalysisWorkspaceIndex.NormalizeTypeName(
					AnalysisWorkspaceIndex.GetTypeName(memberRef.DeclaringType));
				foreach (var target in targets)
				{
					if (!string.Equals(name, target.Name?.String ?? "", StringComparison.Ordinal))
						continue;
					if (paramCount != (target.MethodSig?.Params.Count ?? -1))
						continue;
					var targetDeclaring = AnalysisWorkspaceIndex.NormalizeTypeName(target.DeclaringType?.FullName);
					if (declaringKey.Length > 0 && declaringKey == targetDeclaring)
						return true;
				}

				if (index.ResolveMethod(declaringKey, name, paramCount) is { } resolved)
				{
					foreach (var target in targets)
					{
						if (resolved.Method.Module == target.Module &&
							resolved.Method.MDToken.Raw == target.MDToken.Raw)
							return true;
					}
				}
				return false;
			}
		}
		return false;
	}

	private static bool OperandMatchesField(object? operand, FieldDef target, AnalysisWorkspaceIndex index)
	{
		switch (operand)
		{
			case FieldDef fieldDef:
				return ReferenceEquals(fieldDef, target) ||
					fieldDef.Module == target.Module && fieldDef.MDToken.Raw == target.MDToken.Raw;

			case MemberRef memberRef:
			{
				var name = memberRef.Name?.String ?? "";
				if (!string.Equals(name, target.Name?.String ?? "", StringComparison.Ordinal))
					return false;
				var declaringKey = AnalysisWorkspaceIndex.NormalizeTypeName(
					AnalysisWorkspaceIndex.GetTypeName(memberRef.DeclaringType));
				var targetDeclaring = AnalysisWorkspaceIndex.NormalizeTypeName(target.DeclaringType?.FullName);
				if (declaringKey.Length > 0 && declaringKey == targetDeclaring)
					return true;
				if (index.ResolveField(declaringKey, name) is { } resolved)
				{
					return resolved.Field.Module == target.Module &&
						resolved.Field.MDToken.Raw == target.MDToken.Raw;
				}
				return false;
			}
		}
		return false;
	}

	private static bool TypeMatches(ITypeDefOrRef? typeRef, string targetKey)
	{
		if (typeRef is null)
			return false;
		if (typeRef is TypeSpec typeSpec)
			return SigMatches(typeSpec.TypeSig, targetKey);
		return AnalysisWorkspaceIndex.NormalizeTypeName(AnalysisWorkspaceIndex.GetTypeName(typeRef)) == targetKey;
	}

	private static bool SigMatches(TypeSig? signature, string targetKey)
	{
		if (signature is null)
			return false;
		var sig = signature.RemovePinnedAndModifiers();
		if (sig is null)
			return false;
		if (sig is ByRefSig byRef)
			return SigMatches(byRef.Next, targetKey);
		if (sig is PtrSig ptr)
			return SigMatches(ptr.Next, targetKey);
		if (sig is SZArraySig szArray)
			return SigMatches(szArray.Next, targetKey);
		if (sig is ArraySig array)
			return SigMatches(array.Next, targetKey);
		if (sig is GenericInstSig genericInst)
		{
			if (SigMatches(genericInst.GenericType, targetKey))
				return true;
			foreach (var argument in genericInst.GenericArguments)
			{
				if (SigMatches(argument, targetKey))
					return true;
			}
			return false;
		}
		if (sig.IsGenericParameter || sig.IsFunctionPointer || sig is FnPtrSig)
			return false;
		return AnalysisWorkspaceIndex.NormalizeTypeName(sig.FullName) == targetKey;
	}

	private static bool IsMethodCallCode(Code code) =>
		code is Code.Call or Code.Callvirt or Code.Newobj or Code.Ldftn or Code.Ldvirtftn or Code.Jmp;

	private static bool IsFieldAccessCode(Code code) =>
		code is Code.Ldfld or Code.Stfld or Code.Ldsfld or Code.Stsfld or Code.Ldflda or Code.Ldsflda;

	private static string ShortTypeName(TypeDef? type) =>
		type is null ? "" : DisplayFormatter.FormatTypeDefName(type);

	private static string FormatMethodTitle(MethodDef method)
	{
		var signature = DisplayFormatter.FormatMethodSignature(method);
		var typeName = ShortTypeName(method.DeclaringType);
		return string.IsNullOrEmpty(typeName) ? signature : $"{typeName}.{signature}";
	}

	/// <summary>Checks whether a single IL operand references a given type.</summary>
	private sealed class TypeReferenceMatcher
	{
		private readonly string _targetKey;

		public TypeReferenceMatcher(string targetKey)
		{
			_targetKey = targetKey;
		}

		public bool OperandMatches(object? operand)
		{
			switch (operand)
			{
				case TypeSpec typeSpec:
					return SigMatches(typeSpec.TypeSig);
				case ITypeDefOrRef typeDefOrRef:
					return NameMatches(AnalysisWorkspaceIndex.GetTypeName(typeDefOrRef));
				case MethodSpec methodSpec:
					if (MethodOperandMatches(methodSpec.Method))
						return true;
					if (methodSpec.Instantiation is GenericInstMethodSig genericInst)
					{
						foreach (var argument in genericInst.GenericArguments)
						{
							if (SigMatches(argument))
								return true;
						}
					}
					return false;
				case MethodDef methodDef:
					return NameMatches(AnalysisWorkspaceIndex.GetTypeName(methodDef.DeclaringType)) ||
						MethodSigMatches(methodDef.MethodSig);
				case FieldDef fieldDef:
					return NameMatches(fieldDef.DeclaringType?.FullName) ||
						SigMatches(fieldDef.FieldType);
				case MemberRef memberRef:
					return NameMatches(AnalysisWorkspaceIndex.GetTypeName(memberRef.DeclaringType)) ||
						MethodSigMatches(memberRef.MethodSig) ||
						FieldSigMatches(memberRef.FieldSig);
			}
			return false;
		}

		private bool MethodOperandMatches(IMethodDefOrRef? method)
		{
			switch (method)
			{
				case MethodDef methodDef:
					return NameMatches(AnalysisWorkspaceIndex.GetTypeName(methodDef.DeclaringType)) ||
						MethodSigMatches(methodDef.MethodSig);
				case MemberRef memberRef:
					return NameMatches(AnalysisWorkspaceIndex.GetTypeName(memberRef.DeclaringType)) ||
						MethodSigMatches(memberRef.MethodSig);
			}
			return false;
		}

		private bool MethodSigMatches(MethodSig? signature)
		{
			if (signature is null)
				return false;
			if (SigMatches(signature.RetType))
				return true;
			if (signature.Params is not null)
			{
				foreach (var parameter in signature.Params)
				{
					if (SigMatches(parameter))
						return true;
				}
			}
			return false;
		}

		private bool FieldSigMatches(FieldSig? signature) => signature is not null && SigMatches(signature.Type);

		private bool SigMatches(TypeSig? signature)
		{
			if (signature is null)
				return false;
			var sig = signature.RemovePinnedAndModifiers();
			if (sig is null)
				return false;
			if (sig is ByRefSig byRef)
				return SigMatches(byRef.Next);
			if (sig is PtrSig ptr)
				return SigMatches(ptr.Next);
			if (sig is SZArraySig szArray)
				return SigMatches(szArray.Next);
			if (sig is ArraySig array)
				return SigMatches(array.Next);
			if (sig is GenericInstSig genericInst)
			{
				if (SigMatches(genericInst.GenericType))
					return true;
				foreach (var argument in genericInst.GenericArguments)
				{
					if (SigMatches(argument))
						return true;
				}
				return false;
			}
			if (sig.IsGenericParameter || sig.IsFunctionPointer || sig is FnPtrSig)
				return false;
			return NameMatches(sig.FullName);
		}

		private bool NameMatches(string? name)
		{
			if (string.IsNullOrWhiteSpace(name))
				return false;
			return AnalysisWorkspaceIndex.NormalizeTypeName(name) == _targetKey;
		}
	}
}

/// <summary>Type/member lookup across all workspace assemblies by normalized metadata name.</summary>
internal sealed class AnalysisWorkspaceIndex
{
	private readonly Dictionary<ModuleDef, LoadedAssembly> _byModule =
		new(ReferenceEqualityComparer.Instance);
	private readonly Dictionary<string, List<(LoadedAssembly Assembly, TypeDef Type)>> _types =
		new(StringComparer.Ordinal);
	private readonly List<(LoadedAssembly Assembly, TypeDef Type)> _allTypes = new();

	public AnalysisWorkspaceIndex(AssemblyWorkspace workspace)
	{
		foreach (var assembly in workspace.Assemblies)
		{
			_byModule[assembly.Module] = assembly;
			foreach (var type in assembly.Module.GetTypes())
			{
				_allTypes.Add((assembly, type));
				var key = NormalizeTypeName(type.FullName);
				if (key.Length == 0)
					continue;
				if (!_types.TryGetValue(key, out var list))
				{
					list = new List<(LoadedAssembly, TypeDef)>();
					_types[key] = list;
				}
				list.Add((assembly, type));
			}
		}
	}

	public IReadOnlyList<(LoadedAssembly Assembly, TypeDef Type)> AllTypes => _allTypes;
	public IReadOnlyList<ModuleDef> Modules => _byModule.Keys.ToList();

	public LoadedAssembly? GetAssembly(ModuleDef? module)
	{
		if (module is null)
			return null;
		return _byModule.TryGetValue(module, out var assembly) ? assembly : null;
	}

	public (LoadedAssembly Assembly, TypeDef Type)? FindType(string? normalizedName)
	{
		if (string.IsNullOrEmpty(normalizedName))
			return null;
		return _types.TryGetValue(normalizedName, out var list) && list.Count > 0
			? list[0]
			: null;
	}

	public (LoadedAssembly Assembly, TypeDef Type)? ResolveType(ITypeDefOrRef? typeRef)
	{
		if (typeRef is null)
			return null;
		if (typeRef is TypeDef typeDef)
		{
			if (_byModule.TryGetValue(typeDef.Module, out var assembly))
				return (assembly, typeDef);
			return FindType(NormalizeTypeName(typeDef.FullName));
		}
		var name = NormalizeTypeName(GetTypeName(typeRef));
		return FindType(name);
	}

	public (LoadedAssembly Assembly, MethodDef Method)? ResolveMethod(string? declaringTypeName, string name, int parameterCount)
	{
		var key = NormalizeTypeName(declaringTypeName);
		if (key.Length == 0 || !_types.TryGetValue(key, out var list))
			return null;
		foreach (var entry in list)
		{
			foreach (var method in entry.Type.Methods)
			{
				if (!string.Equals(method.Name?.String ?? "", name, StringComparison.Ordinal))
					continue;
				if ((method.MethodSig?.Params.Count ?? -1) != parameterCount)
					continue;
				return (entry.Assembly, method);
			}
		}
		return null;
	}

	public (LoadedAssembly Assembly, FieldDef Field)? ResolveField(string? declaringTypeName, string name)
	{
		var key = NormalizeTypeName(declaringTypeName);
		if (key.Length == 0 || !_types.TryGetValue(key, out var list))
			return null;
		foreach (var entry in list)
		{
			foreach (var field in entry.Type.Fields)
			{
				if (string.Equals(field.Name?.String ?? "", name, StringComparison.Ordinal))
					return (entry.Assembly, field);
			}
		}
		return null;
	}

	/// <summary>Normalizes nested separators, generic instantiations and arrays to a lookup key.</summary>
	public static string NormalizeTypeName(string? name)
	{
		if (string.IsNullOrWhiteSpace(name))
			return "";
		var value = name.Trim();
		var genericStart = value.IndexOf('<');
		if (genericStart >= 0)
			value = value[..genericStart];
		var arrayStart = value.IndexOf('[');
		if (arrayStart >= 0)
			value = value[..arrayStart];
		return value.Replace('/', '.').Replace('+', '.');
	}

	public static string GetTypeName(ITypeDefOrRef? typeRef)
	{
		switch (typeRef)
		{
			case null:
				return "";
			case TypeDef typeDef:
				return typeDef.FullName;
			case TypeRef typeRefValue:
				return typeRefValue.FullName;
			case TypeSpec typeSpec:
				return GetTypeSigName(typeSpec.TypeSig) ?? typeSpec.FullName;
			default:
				return typeRef.FullName ?? "";
		}
	}

	public static string GetDisplayTypeName(ITypeDefOrRef? typeRef)
	{
		if (typeRef is null)
			return "";
		if (typeRef is TypeDef typeDef)
			return DisplayFormatter.FormatTypeDefFullName(typeDef);
		if (typeRef is TypeSpec typeSpec)
			return GetTypeSigName(typeSpec.TypeSig) ?? typeSpec.FullName ?? "";
		return typeRef.FullName ?? "";
	}

	private static string? GetTypeSigName(TypeSig? signature)
	{
		if (signature is null)
			return null;
		var sig = signature.RemovePinnedAndModifiers();
		while (sig is not null)
		{
			if (sig is ByRefSig byRef)
			{
				sig = byRef.Next?.RemovePinnedAndModifiers();
				continue;
			}
			if (sig is PtrSig ptr)
			{
				sig = ptr.Next?.RemovePinnedAndModifiers();
				continue;
			}
			if (sig is SZArraySig szArray)
			{
				sig = szArray.Next?.RemovePinnedAndModifiers();
				continue;
			}
			if (sig is ArraySig array)
			{
				sig = array.Next?.RemovePinnedAndModifiers();
				continue;
			}
			if (sig is GenericInstSig genericInst)
				return genericInst.GenericType?.FullName ?? genericInst.GenericType?.TypeName ?? genericInst.FullName;
			if (sig.IsGenericParameter || sig.IsFunctionPointer || sig is FnPtrSig)
				return null;
			return sig.FullName ?? sig.TypeName;
		}
		return null;
	}
}
