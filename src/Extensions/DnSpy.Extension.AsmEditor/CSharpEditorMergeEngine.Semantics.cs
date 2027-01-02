using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Extension.AsmEditor;

// Member matching/replacement, member + nested-type deletion, dangling-reference cleanup and
// metadata RID compaction. Kept in a partial file so CSharpEditorMergeEngine.cs stays focused on
// import/body cloning. Concepts follow baseline dnSpy ModuleImporter's Field/Method/Property/Event
// member diff (new / existing / deleted) with additional in-place signature-change matching so a
// changed method keeps its original MethodDef token.
internal sealed partial class CSharpEditorMergeEngine
{
	private void RegisterTypePair(TypeDef source, TypeDef target, bool replaceMembers, bool isRoot, bool allowMemberDeletion)
	{
		if (!_visitedSourceTypes.Add(source))
			return;

		_sourceTypeToTarget[source] = target;
		_typePairs.Add(new TypePair(source, target, replaceMembers, allowMemberDeletion));

		var matchedTargetNested = new HashSet<TypeDef>();
		var unmatchedSourceNested = new List<TypeDef>();
		foreach (var sourceNested in source.NestedTypes)
		{
			var sourceNestedName = sourceNested.Name?.String ?? "";
			TypeDef? existing = null;
			foreach (var candidate in target.NestedTypes)
			{
				if (matchedTargetNested.Contains(candidate))
					continue;
				if (string.Equals(candidate.Name?.String, sourceNestedName, StringComparison.Ordinal))
				{
					existing = candidate;
					break;
				}
			}
			if (existing is not null)
			{
				matchedTargetNested.Add(existing);
				var replace = CSharpEditorMetadataHelpers.IsCompilerGeneratedName(sourceNestedName);
				RegisterTypePair(sourceNested, existing, replaceMembers: replace, isRoot: false, allowMemberDeletion);
			}
			else
			{
				unmatchedSourceNested.Add(sourceNested);
			}
		}

		// Roslyn renames compiler-generated nested types when line numbers / method order change
		// (for example <>c__DisplayClass38_0 -> <>c__DisplayClass38_1 or <M>d__3 -> <M>d__4).
		// Reuse the old nested TypeDef for the new generated type of the same family by renaming it
		// in place. This keeps the TypeDef RID stable and avoids leaving a stale shell behind.
		var availableGeneratedTargets = new List<TypeDef>();
		foreach (var candidate in target.NestedTypes)
		{
			if (matchedTargetNested.Contains(candidate))
				continue;
			if (CSharpEditorMetadataHelpers.IsCompilerGeneratedName(candidate.Name?.String))
				availableGeneratedTargets.Add(candidate);
		}
		var stillUnmatchedSourceNested = new List<TypeDef>();
		foreach (var sourceNested in unmatchedSourceNested)
		{
			TypeDef? pairedTarget = null;
			var family = GetGeneratedFamilyKey(sourceNested.Name?.String);
			if (family is not null)
			{
				foreach (var candidate in availableGeneratedTargets)
				{
					if (!matchedTargetNested.Contains(candidate) &&
						string.Equals(GetGeneratedFamilyKey(candidate.Name?.String), family, StringComparison.Ordinal))
					{
						pairedTarget = candidate;
						break;
					}
				}
			}
			if (pairedTarget is not null)
			{
				matchedTargetNested.Add(pairedTarget);
				RenameTargetType(pairedTarget, sourceNested);
				RegisterTypePair(sourceNested, pairedTarget, replaceMembers: true, isRoot: false, allowMemberDeletion);
			}
			else
			{
				stillUnmatchedSourceNested.Add(sourceNested);
			}
		}

		foreach (var sourceNested in stillUnmatchedSourceNested)
		{
			var created = CreateNestedType(sourceNested, target);
			matchedTargetNested.Add(created);
			RegisterTypePair(sourceNested, created, replaceMembers: false, isRoot: false, allowMemberDeletion);
		}

		if (allowMemberDeletion)
		{
			foreach (var candidate in target.NestedTypes.ToList())
			{
				if (matchedTargetNested.Contains(candidate))
					continue;
				if (_sourceTypeToTarget.ContainsValue(candidate))
					continue;
				_pendingDeletedNestedTypes.Add(candidate);
			}
		}
	}

	private static string? GetGeneratedFamilyKey(string? name)
	{
		if (!CSharpEditorMetadataHelpers.IsCompilerGeneratedName(name))
			return null;
		var value = name!;
		var displayIndex = value.IndexOf("__DisplayClass", StringComparison.Ordinal);
		if (displayIndex >= 0)
			return value[..(displayIndex + "__DisplayClass".Length)];
		var stateIndex = value.LastIndexOf(">d__", StringComparison.Ordinal);
		if (stateIndex >= 0)
			return value[..(stateIndex + 4)];
		var end = value.Length;
		while (end > 0 && (char.IsDigit(value[end - 1]) || value[end - 1] == '_'))
			end--;
		return value[..end];
	}

	private void RenameTargetType(TypeDef target, TypeDef source)
	{
		var oldFullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(target);
		if (!string.IsNullOrEmpty(oldFullName) &&
			_targetTypesByName.TryGetValue(oldFullName, out var mapped) &&
			ReferenceEquals(mapped, target))
		{
			_targetTypesByName.Remove(oldFullName);
		}
		target.Name = source.Name;
		if (source.Namespace is not null)
			target.Namespace = source.Namespace;
		var newFullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(target);
		if (!string.IsNullOrEmpty(newFullName))
			_targetTypesByName[newFullName] = target;
	}

	private void CreateMemberShells(TypePair pair)
	{
		MatchFields(pair);
		MatchMethods(pair);
		MatchProperties(pair);
		MatchEvents(pair);
	}

	private void MatchFields(TypePair pair)
	{
		var existingTargetFields = pair.Target.Fields.ToList();
		var targetFieldsByName = new Dictionary<string, List<FieldDef>>(StringComparer.Ordinal);
		foreach (var field in existingTargetFields)
		{
			var name = field.Name?.String ?? "";
			if (!targetFieldsByName.TryGetValue(name, out var list))
				targetFieldsByName[name] = list = new List<FieldDef>();
			list.Add(field);
		}
		var used = new HashSet<FieldDef>();
		foreach (var sourceField in pair.Source.Fields)
		{
			var name = sourceField.Name?.String ?? "";
			FieldDef? matched = null;
			if (targetFieldsByName.TryGetValue(name, out var candidates))
			{
				foreach (var candidate in candidates)
				{
					if (!used.Contains(candidate))
					{
						matched = candidate;
						break;
					}
				}
			}
			if (matched is not null)
			{
				used.Add(matched);
				_sourceFieldToTarget[sourceField] = matched;
			}
			else
			{
				var sig = _importer.Import(sourceField.FieldSig);
				var newField = new FieldDefUser(sourceField.Name, sig, sourceField.Attributes);
				pair.Target.Fields.Add(newField);
				_sourceFieldToTarget[sourceField] = newField;
			}
		}
		if (pair.AllowMemberDeletion)
		{
			foreach (var targetField in existingTargetFields)
			{
				if (used.Contains(targetField))
					continue;
				if (pair.Target.Fields.Remove(targetField))
				{
					_deletedFields.Add(targetField);
					_rowsRemoved = true;
				}
			}
		}
	}

	private void MatchMethods(TypePair pair)
	{
		var existingTargetMethods = pair.Target.Methods.ToList();
		var used = new HashSet<MethodDef>();
		var matchedSource = new HashSet<MethodDef>();

		// Pass 1: exact signature match (name + generic arity + calling convention + params + return).
		foreach (var sourceMethod in pair.Source.Methods)
		{
			var fullKey = CSharpEditorMetadataHelpers.GetMethodKey(sourceMethod, includeReturn: true);
			foreach (var targetMethod in existingTargetMethods)
			{
				if (used.Contains(targetMethod))
					continue;
				if (CSharpEditorMetadataHelpers.GetMethodKey(targetMethod, includeReturn: true) == fullKey)
				{
					MapMethod(sourceMethod, targetMethod, used, matchedSource);
					break;
				}
			}
		}

		// Pass 2: same name/params/generic arity/static-ness, different return type.
		foreach (var sourceMethod in pair.Source.Methods)
		{
			if (matchedSource.Contains(sourceMethod))
				continue;
			var key = CSharpEditorMetadataHelpers.GetMethodKey(sourceMethod);
			foreach (var targetMethod in existingTargetMethods)
			{
				if (used.Contains(targetMethod))
					continue;
				if (CSharpEditorMetadataHelpers.GetMethodKey(targetMethod) == key)
				{
					MapMethod(sourceMethod, targetMethod, used, matchedSource);
					break;
				}
			}
		}

		// Pass 3: signature changed (parameter list / parameter types / static-ness / generic arity /
		// accessibility / return type). Remaining source/target methods with the same name are
		// paired by similarity and merged in place, preserving the original MethodDef token. True
		// overloads that still exist were already consumed by pass 1, so a genuinely added overload
		// has no same-name target left and becomes a new method below.
		var remainingSources = pair.Source.Methods.Where(m => !matchedSource.Contains(m)).ToList();
		foreach (var group in remainingSources.GroupBy(m => m.Name?.String ?? "", StringComparer.Ordinal))
		{
			var sourceGroup = group.ToList();
			var targetGroup = existingTargetMethods
				.Where(m => !used.Contains(m) && string.Equals(m.Name?.String ?? "", group.Key, StringComparison.Ordinal))
				.ToList();
			while (sourceGroup.Count > 0 && targetGroup.Count > 0)
			{
				MethodDef? bestSource = null;
				MethodDef? bestTarget = null;
				var bestScore = int.MinValue;
				foreach (var sourceMethod in sourceGroup)
				{
					foreach (var targetMethod in targetGroup)
					{
						var score = ScoreMethodPair(sourceMethod, targetMethod);
						if (score > bestScore)
						{
							bestScore = score;
							bestSource = sourceMethod;
							bestTarget = targetMethod;
						}
					}
				}
				if (bestSource is null || bestTarget is null)
					break;
				MapMethod(bestSource, bestTarget, used, matchedSource);
				sourceGroup.Remove(bestSource);
				targetGroup.Remove(bestTarget);
			}
		}

		foreach (var sourceMethod in pair.Source.Methods)
		{
			if (matchedSource.Contains(sourceMethod))
				continue;
			var sig = _importer.Import(sourceMethod.MethodSig);
			var newMethod = new MethodDefUser(sourceMethod.Name, sig, sourceMethod.ImplAttributes, sourceMethod.Attributes);
			pair.Target.Methods.Add(newMethod);
			_sourceMethodToTarget[sourceMethod] = newMethod;
		}

		if (pair.AllowMemberDeletion)
		{
			foreach (var targetMethod in existingTargetMethods)
			{
				if (used.Contains(targetMethod))
					continue;
				if (pair.Target.Methods.Remove(targetMethod))
				{
					_deletedMethods.Add(targetMethod);
					_rowsRemoved = true;
				}
			}
		}
	}

	private void MapMethod(MethodDef source, MethodDef target, HashSet<MethodDef> used, HashSet<MethodDef> matchedSource)
	{
		used.Add(target);
		matchedSource.Add(source);
		_sourceMethodToTarget[source] = target;
	}

	private static int ScoreMethodPair(MethodDef source, MethodDef target) =>
		ScoreSignaturePair(source.MethodSig, target.MethodSig, source.GenericParameters.Count, target.GenericParameters.Count);

	private static int ScorePropertyPair(PropertyDef source, PropertyDef target) =>
		ScoreSignaturePair(source.PropertySig, target.PropertySig, 0, 0);

	private static int ScoreSignaturePair(MethodBaseSig? sourceSig, MethodBaseSig? targetSig, int sourceGenericCount, int targetGenericCount)
	{
		var sourceParams = GetParamKeys(sourceSig);
		var targetParams = GetParamKeys(targetSig);
		var score = 0;
		if (sourceGenericCount == targetGenericCount)
			score += 6;
		if ((sourceSig?.HasThis ?? false) == (targetSig?.HasThis ?? false))
			score += 4;
		if (sourceParams.Count == targetParams.Count)
			score += 24;
		var prefix = 0;
		while (prefix < sourceParams.Count && prefix < targetParams.Count &&
			string.Equals(sourceParams[prefix], targetParams[prefix], StringComparison.Ordinal))
			prefix++;
		score += prefix * 12;
		var suffix = 0;
		while (suffix < sourceParams.Count && suffix < targetParams.Count &&
			string.Equals(sourceParams[sourceParams.Count - 1 - suffix], targetParams[targetParams.Count - 1 - suffix], StringComparison.Ordinal))
			suffix++;
		score += suffix * 6;
		score -= Math.Abs(sourceParams.Count - targetParams.Count) * 3;
		if (string.Equals(CSharpEditorMetadataHelpers.GetTypeSigKey(sourceSig?.RetType), CSharpEditorMetadataHelpers.GetTypeSigKey(targetSig?.RetType), StringComparison.Ordinal))
			score += 3;
		return score;
	}

	private static List<string> GetParamKeys(MethodBaseSig? sig)
	{
		var result = new List<string>();
		if (sig is null)
			return result;
		foreach (var param in sig.Params)
			result.Add(CSharpEditorMetadataHelpers.GetTypeSigKey(param));
		return result;
	}

	private void MatchProperties(TypePair pair)
	{
		var existingTargetProperties = pair.Target.Properties.ToList();
		var used = new HashSet<PropertyDef>();
		var matchedSource = new HashSet<PropertyDef>();

		foreach (var sourceProperty in pair.Source.Properties)
		{
			var fullKey = CSharpEditorMetadataHelpers.GetPropertyKey(sourceProperty, includeReturn: true);
			foreach (var targetProperty in existingTargetProperties)
			{
				if (used.Contains(targetProperty))
					continue;
				if (CSharpEditorMetadataHelpers.GetPropertyKey(targetProperty, includeReturn: true) == fullKey)
				{
					used.Add(targetProperty);
					matchedSource.Add(sourceProperty);
					_sourcePropertyToTarget[sourceProperty] = targetProperty;
					break;
				}
			}
		}
		foreach (var sourceProperty in pair.Source.Properties)
		{
			if (matchedSource.Contains(sourceProperty))
				continue;
			var key = CSharpEditorMetadataHelpers.GetPropertyKey(sourceProperty);
			foreach (var targetProperty in existingTargetProperties)
			{
				if (used.Contains(targetProperty))
					continue;
				if (CSharpEditorMetadataHelpers.GetPropertyKey(targetProperty) == key)
				{
					used.Add(targetProperty);
					matchedSource.Add(sourceProperty);
					_sourcePropertyToTarget[sourceProperty] = targetProperty;
					break;
				}
			}
		}

		var remainingSources = pair.Source.Properties.Where(p => !matchedSource.Contains(p)).ToList();
		foreach (var group in remainingSources.GroupBy(p => p.Name?.String ?? "", StringComparer.Ordinal))
		{
			var sourceGroup = group.ToList();
			var targetGroup = existingTargetProperties
				.Where(p => !used.Contains(p) && string.Equals(p.Name?.String ?? "", group.Key, StringComparison.Ordinal))
				.ToList();
			while (sourceGroup.Count > 0 && targetGroup.Count > 0)
			{
				PropertyDef? bestSource = null;
				PropertyDef? bestTarget = null;
				var bestScore = int.MinValue;
				foreach (var sourceProperty in sourceGroup)
				{
					foreach (var targetProperty in targetGroup)
					{
						var score = ScorePropertyPair(sourceProperty, targetProperty);
						if (score > bestScore)
						{
							bestScore = score;
							bestSource = sourceProperty;
							bestTarget = targetProperty;
						}
					}
				}
				if (bestSource is null || bestTarget is null)
					break;
				used.Add(bestTarget);
				matchedSource.Add(bestSource);
				_sourcePropertyToTarget[bestSource] = bestTarget;
				sourceGroup.Remove(bestSource);
				targetGroup.Remove(bestTarget);
			}
		}

		foreach (var sourceProperty in pair.Source.Properties)
		{
			if (matchedSource.Contains(sourceProperty))
				continue;
			var sig = _importer.Import(sourceProperty.PropertySig);
			var newProperty = new PropertyDefUser(sourceProperty.Name, sig, sourceProperty.Attributes);
			pair.Target.Properties.Add(newProperty);
			_sourcePropertyToTarget[sourceProperty] = newProperty;
		}

		if (pair.AllowMemberDeletion)
		{
			foreach (var targetProperty in existingTargetProperties)
			{
				if (used.Contains(targetProperty))
					continue;
				if (pair.Target.Properties.Remove(targetProperty))
				{
					_deletedProperties.Add(targetProperty);
					_rowsRemoved = true;
				}
			}
		}
	}

	private void MatchEvents(TypePair pair)
	{
		var existingTargetEvents = pair.Target.Events.ToList();
		var targetEventsByName = new Dictionary<string, List<EventDef>>(StringComparer.Ordinal);
		foreach (var evt in existingTargetEvents)
		{
			var name = evt.Name?.String ?? "";
			if (!targetEventsByName.TryGetValue(name, out var list))
				targetEventsByName[name] = list = new List<EventDef>();
			list.Add(evt);
		}
		var used = new HashSet<EventDef>();
		foreach (var sourceEvent in pair.Source.Events)
		{
			var name = sourceEvent.Name?.String ?? "";
			EventDef? matched = null;
			if (targetEventsByName.TryGetValue(name, out var candidates))
			{
				foreach (var candidate in candidates)
				{
					if (!used.Contains(candidate))
					{
						matched = candidate;
						break;
					}
				}
			}
			if (matched is not null)
			{
				used.Add(matched);
				_sourceEventToTarget[sourceEvent] = matched;
			}
			else
			{
				var eventType = sourceEvent.EventType is null ? null : _importer.Import(sourceEvent.EventType);
				var newEvent = new EventDefUser(sourceEvent.Name, eventType, sourceEvent.Attributes);
				pair.Target.Events.Add(newEvent);
				_sourceEventToTarget[sourceEvent] = newEvent;
			}
		}
		if (pair.AllowMemberDeletion)
		{
			foreach (var targetEvent in existingTargetEvents)
			{
				if (used.Contains(targetEvent))
					continue;
				if (pair.Target.Events.Remove(targetEvent))
				{
					_deletedEvents.Add(targetEvent);
					_rowsRemoved = true;
				}
			}
		}
	}

	private static void CollectSubtreeTypes(TypeDef root, HashSet<TypeDef> result)
	{
		if (!result.Add(root))
			return;
		foreach (var nested in root.NestedTypes)
			CollectSubtreeTypes(nested, result);
	}

	private void RemoveUnreferencedStaleGeneratedNestedTypes()
	{
		if (_pendingDeletedNestedTypes.Count == 0)
			return;
		var roots = _pendingDeletedNestedTypes
			.Where(t => t.DeclaringType is not null && t.DeclaringType.NestedTypes.Contains(t) && !_deletedTypes.Contains(t))
			.Distinct()
			.ToList();
		if (roots.Count == 0)
			return;

		var rootSubtrees = new Dictionary<TypeDef, HashSet<TypeDef>>();
		var allCandidates = new HashSet<TypeDef>();
		foreach (var root in roots)
		{
			var subtree = new HashSet<TypeDef>();
			CollectSubtreeTypes(root, subtree);
			rootSubtrees[root] = subtree;
			allCandidates.UnionWith(subtree);
		}

		var allTypes = _targetModule.GetTypes().ToList();
		var keeping = new HashSet<TypeDef>();
		foreach (var type in allTypes)
		{
			if (allCandidates.Contains(type))
				continue;
			foreach (var root in roots)
			{
				if (keeping.Contains(root))
					continue;
				if (TypeReferencesAny(type, rootSubtrees[root], new HashSet<TypeDef>()))
					keeping.Add(root);
			}
		}

		// A kept stale type can itself reference another stale type; keep that one as well.
		bool changed;
		do
		{
			changed = false;
			foreach (var keptRoot in keeping.ToList())
			{
				foreach (var keptType in rootSubtrees[keptRoot])
				{
					foreach (var root in roots)
					{
						if (keeping.Contains(root))
							continue;
						if (TypeReferencesAny(keptType, rootSubtrees[root], new HashSet<TypeDef>()))
						{
							keeping.Add(root);
							changed = true;
						}
					}
				}
			}
		} while (changed);

		foreach (var root in roots)
		{
			if (keeping.Contains(root))
				continue;
			var parent = root.DeclaringType;
			if (parent is null || !parent.NestedTypes.Contains(root))
				continue;
			var subtree = rootSubtrees[root];
			var names = new Dictionary<TypeDef, string>();
			foreach (var type in subtree)
			{
				var fullName = CSharpEditorMetadataHelpers.GetTypeDefFullName(type);
				if (!string.IsNullOrEmpty(fullName))
					names[type] = fullName;
			}
			if (!parent.NestedTypes.Remove(root))
				continue;
			foreach (var type in subtree)
			{
				_deletedTypes.Add(type);
				if (names.TryGetValue(type, out var fullName) &&
					_targetTypesByName.TryGetValue(fullName, out var mapped) &&
					ReferenceEquals(mapped, type))
				{
					_targetTypesByName.Remove(fullName);
				}
			}
			_rowsRemoved = true;
		}
	}

	private void SanitizeDeletedReferences()
	{
		if (_deletedMethods.Count == 0 && _deletedFields.Count == 0 && _deletedTypes.Count == 0 &&
			_deletedProperties.Count == 0 && _deletedEvents.Count == 0)
			return;

		RemoveDeletedCustomAttributes(_targetModule.CustomAttributes);
		if (_targetModule.Assembly is { } assembly)
		{
			RemoveDeletedCustomAttributes(assembly.CustomAttributes);
			RemoveDeletedDeclSecurities(assembly.DeclSecurities);
		}

		foreach (var type in _targetModule.GetTypes().ToList())
		{
			if (_deletedTypes.Contains(type))
				continue;
			RemoveDeletedCustomAttributes(type.CustomAttributes);
			RemoveDeletedDeclSecurities(type.DeclSecurities);
			foreach (var iface in type.Interfaces)
				RemoveDeletedCustomAttributes(iface.CustomAttributes);
			foreach (var gp in type.GenericParameters)
				SanitizeGenericParam(gp);

			foreach (var field in type.Fields)
				RemoveDeletedCustomAttributes(field.CustomAttributes);
			foreach (var property in type.Properties)
			{
				RemoveDeletedCustomAttributes(property.CustomAttributes);
				if (property.GetMethod is not null && IsDeletedMethod(property.GetMethod))
					property.GetMethod = null;
				if (property.SetMethod is not null && IsDeletedMethod(property.SetMethod))
					property.SetMethod = null;
				for (var i = property.OtherMethods.Count - 1; i >= 0; i--)
				{
					if (IsDeletedMethod(property.OtherMethods[i]))
						property.OtherMethods.RemoveAt(i);
				}
			}
			foreach (var evt in type.Events)
			{
				RemoveDeletedCustomAttributes(evt.CustomAttributes);
				if (evt.AddMethod is not null && IsDeletedMethod(evt.AddMethod))
					evt.AddMethod = null;
				if (evt.RemoveMethod is not null && IsDeletedMethod(evt.RemoveMethod))
					evt.RemoveMethod = null;
				if (evt.InvokeMethod is not null && IsDeletedMethod(evt.InvokeMethod))
					evt.InvokeMethod = null;
				for (var i = evt.OtherMethods.Count - 1; i >= 0; i--)
				{
					if (IsDeletedMethod(evt.OtherMethods[i]))
						evt.OtherMethods.RemoveAt(i);
				}
			}
			foreach (var method in type.Methods)
			{
				RemoveDeletedCustomAttributes(method.CustomAttributes);
				RemoveDeletedDeclSecurities(method.DeclSecurities);
				for (var i = method.Overrides.Count - 1; i >= 0; i--)
				{
					var methodOverride = method.Overrides[i];
					if (MethodReferencesDeleted(methodOverride.MethodBody) ||
						MethodReferencesDeleted(methodOverride.MethodDeclaration))
					{
						method.Overrides.RemoveAt(i);
					}
				}
				foreach (var param in method.ParamDefs)
				{
					RemoveDeletedCustomAttributes(param.CustomAttributes);
					if (param.Constant?.Value is TypeSig constantType && TypeSigReferencesDeleted(constantType))
						param.Constant = null;
				}
				foreach (var gp in method.GenericParameters)
					SanitizeGenericParam(gp);

				if (method.Body is not { } body)
					continue;
				foreach (var instruction in body.Instructions)
				{
					if (!OperandReferencesDeleted(instruction.Operand))
						continue;
					instruction.OpCode = OpCodes.Nop;
					instruction.Operand = null;
				}
				foreach (var handler in body.ExceptionHandlers)
				{
					if (handler.CatchType is not null && TypeReferencesDeleted(handler.CatchType))
					{
						handler.CatchType = _targetModule.CorLibTypes.Object.TypeDefOrRef;
					}
				}
			}
		}
		SanitizePreservedMetadataRows();
	}

	private void SanitizePreservedMetadataRows()
	{
		if (_targetModule is not ModuleDefMD mod)
			return;
		var tables = mod.TablesStream;

		// PreserveTokens re-adds every old StandAloneSig/MemberRef/TypeSpec/MethodSpec row from the
		// loaded module, even when no current definition references it. Old rows decoded from the
		// original file can still point at a TypeDef/MethodDef that was just deleted; rewrite those
		// stale rows to harmless references so the token-preserving writer stays valid.
		for (uint rid = 1; rid <= tables.TypeSpecTable.Rows; rid++)
		{
			var typeSpec = mod.ResolveTypeSpec(rid);
			if (typeSpec?.TypeSig is { } sig && TypeSigReferencesDeleted(sig))
				typeSpec.TypeSig = _targetModule.CorLibTypes.Object;
		}

		for (uint rid = 1; rid <= tables.StandAloneSigTable.Rows; rid++)
		{
			var sas = mod.ResolveStandAloneSig(rid);
			if (sas?.Signature is null || !SignatureReferencesDeleted(sas.Signature))
				continue;
			SanitizeSignature(sas.Signature);
		}

		for (uint rid = 1; rid <= tables.MemberRefTable.Rows; rid++)
		{
			var memberRef = mod.ResolveMemberRef(rid);
			if (memberRef is null)
				continue;
			if (MemberRefParentReferencesDeleted(memberRef.Class))
				memberRef.Class = _targetModule.CorLibTypes.Object.TypeDefOrRef;
			if (memberRef.MethodSig is { } methodSig && MethodBaseSigReferencesDeleted(methodSig))
				SanitizeMethodSig(methodSig);
			if (memberRef.FieldSig is { } fieldSig && TypeSigReferencesDeleted(fieldSig.Type))
				fieldSig.Type = _targetModule.CorLibTypes.Object;
		}

		for (uint rid = 1; rid <= tables.MethodSpecTable.Rows; rid++)
		{
			var methodSpec = mod.ResolveMethodSpec(rid);
			if (methodSpec is null)
				continue;
			if (MethodReferencesDeleted(methodSpec.Method))
			{
				methodSpec.Method = new MemberRefUser(
					_targetModule,
					"ToString",
					MethodSig.CreateInstance(_targetModule.CorLibTypes.String),
					_targetModule.CorLibTypes.Object.TypeDefOrRef);
			}
			if (methodSpec.GenericInstMethodSig is { } inst)
			{
				foreach (var arg in inst.GenericArguments)
				{
					// GenericInstMethodSig.GenericArguments elements are immutable; replace the whole sig
					// below if any argument references a deleted type.
					if (TypeSigReferencesDeleted(arg))
					{
						var args = new List<TypeSig>(inst.GenericArguments.Count);
						foreach (var a in inst.GenericArguments)
							args.Add(TypeSigReferencesDeleted(a) ? _targetModule.CorLibTypes.Object : a);
						methodSpec.Instantiation = new GenericInstMethodSig(args);
						break;
					}
				}
			}
		}
	}

	private bool MemberRefParentReferencesDeleted(IMemberRefParent? parent) => parent switch
	{
		null => false,
		MethodDef methodDef => IsDeletedMethod(methodDef),
		TypeDef typeDef => _deletedTypes.Contains(typeDef),
		TypeSpec typeSpec => TypeSigReferencesDeleted(typeSpec.TypeSig),
		_ => false,
	};

	private bool SignatureReferencesDeleted(CallingConventionSig sig) => sig switch
	{
		MethodBaseSig methodBaseSig => MethodBaseSigReferencesDeleted(methodBaseSig),
		FieldSig fieldSig => TypeSigReferencesDeleted(fieldSig.Type),
		LocalSig localSig => LocalSigReferencesDeleted(localSig),
		GenericInstMethodSig genericInstSig => GenericInstSigReferencesDeleted(genericInstSig),
		_ => false,
	};

	private bool LocalSigReferencesDeleted(LocalSig sig)
	{
		foreach (var local in sig.Locals)
		{
			if (TypeSigReferencesDeleted(local))
				return true;
		}
		return false;
	}

	private void SanitizeSignature(CallingConventionSig sig)
	{
		switch (sig)
		{
			case MethodBaseSig methodBaseSig:
				SanitizeMethodSig(methodBaseSig);
				break;
			case FieldSig fieldSig:
				if (TypeSigReferencesDeleted(fieldSig.Type))
					fieldSig.Type = _targetModule.CorLibTypes.Object;
				break;
			case LocalSig localSig:
				for (var i = 0; i < localSig.Locals.Count; i++)
				{
					if (TypeSigReferencesDeleted(localSig.Locals[i]))
						localSig.Locals[i] = _targetModule.CorLibTypes.Object;
				}
				break;
			case GenericInstMethodSig genericInstSig:
				for (var i = 0; i < genericInstSig.GenericArguments.Count; i++)
				{
					if (TypeSigReferencesDeleted(genericInstSig.GenericArguments[i]))
						genericInstSig.GenericArguments[i] = _targetModule.CorLibTypes.Object;
				}
				break;
		}
	}

	private void SanitizeMethodSig(MethodBaseSig methodSig)
	{
		if (methodSig.RetType is not null && TypeSigReferencesDeleted(methodSig.RetType))
			methodSig.RetType = _targetModule.CorLibTypes.Object;
		for (var i = 0; i < methodSig.Params.Count; i++)
		{
			if (TypeSigReferencesDeleted(methodSig.Params[i]))
				methodSig.Params[i] = _targetModule.CorLibTypes.Object;
		}
		if (methodSig.ParamsAfterSentinel is { } after)
		{
			for (var i = 0; i < after.Count; i++)
			{
				if (TypeSigReferencesDeleted(after[i]))
					after[i] = _targetModule.CorLibTypes.Object;
			}
		}
	}

	private void SanitizeGenericParam(GenericParam gp)
	{
		RemoveDeletedCustomAttributes(gp.CustomAttributes);
		if (gp.Kind is not null && TypeReferencesDeleted(gp.Kind))
			gp.Kind = null;
		for (var i = gp.GenericParamConstraints.Count - 1; i >= 0; i--)
		{
			var constraint = gp.GenericParamConstraints[i];
			if (constraint.Constraint is null || TypeReferencesDeleted(constraint.Constraint))
				gp.GenericParamConstraints.RemoveAt(i);
		}
	}

	private void RemoveDeletedCustomAttributes(IList<CustomAttribute> attributes)
	{
		for (var i = attributes.Count - 1; i >= 0; i--)
		{
			if (IsDeletedCustomAttribute(attributes[i]))
				attributes.RemoveAt(i);
		}
	}

	private void RemoveDeletedDeclSecurities(IList<DeclSecurity> declSecurities)
	{
		for (var i = declSecurities.Count - 1; i >= 0; i--)
		{
			if (IsDeletedDeclSecurity(declSecurities[i]))
				declSecurities.RemoveAt(i);
		}
	}

	private bool IsDeletedDeclSecurity(DeclSecurity declSecurity)
	{
		if (declSecurity is null)
			return false;
		foreach (var securityAttribute in declSecurity.SecurityAttributes)
		{
			if (TypeReferencesDeleted(securityAttribute.AttributeType))
				return true;
			if (_deletedTypes.Count == 0)
				continue;
			foreach (var namedArg in securityAttribute.NamedArguments)
			{
				if (namedArg.Type is not null && TypeSigReferencesDeleted(namedArg.Type))
					return true;
				if (namedArg.Type is not null &&
					CAArgumentReferencesAny(new CAArgument(namedArg.Type, namedArg.Value), _deletedTypes, new HashSet<TypeDef>()))
					return true;
			}
		}
		return false;
	}

	private bool IsDeletedCustomAttribute(CustomAttribute ca)
	{
		var ctorDeleted = ca.Constructor switch
		{
			MethodDef methodDef => IsDeletedMethod(methodDef),
			MemberRef memberRef => memberRef.DeclaringType is not null && TypeReferencesDeleted(memberRef.DeclaringType),
			_ => false,
		};
		if (ctorDeleted)
			return true;
		if (_deletedTypes.Count == 0)
			return false;
		foreach (var arg in EnumerateCAArguments(ca))
		{
			if (CAArgumentReferencesAny(arg, _deletedTypes, new HashSet<TypeDef>()))
				return true;
		}
		return false;
	}

	private bool IsDeletedMethod(MethodDef method) =>
		_deletedMethods.Contains(method) ||
		(method.DeclaringType is not null && _deletedTypes.Contains(method.DeclaringType));

	private bool IsDeletedField(FieldDef field) =>
		_deletedFields.Contains(field) ||
		(field.DeclaringType is not null && _deletedTypes.Contains(field.DeclaringType));

	private bool OperandReferencesDeleted(object? operand) => operand switch
	{
		null => false,
		MethodDef methodDef => IsDeletedMethod(methodDef),
		FieldDef fieldDef => IsDeletedField(fieldDef),
		MethodSpec methodSpec => MethodReferencesDeleted(methodSpec.Method) ||
			GenericInstSigReferencesDeleted(methodSpec.GenericInstMethodSig),
		MemberRef memberRef => TypeReferencesDeleted(memberRef.DeclaringType) ||
			(memberRef.MethodSig is not null && MethodBaseSigReferencesDeleted(memberRef.MethodSig)) ||
			(memberRef.FieldSig is not null && TypeSigReferencesDeleted(memberRef.FieldSig.Type)),
		IMethod method => MethodReferencesDeleted(method),
		IField field => FieldReferencesDeleted(field),
		ITypeDefOrRef typeDefOrRef => TypeReferencesDeleted(typeDefOrRef),
		TypeSig typeSig => TypeSigReferencesDeleted(typeSig),
		MethodSig methodSig => MethodBaseSigReferencesDeleted(methodSig),
		_ => false,
	};

	private bool MethodReferencesDeleted(IMethod? method) => method switch
	{
		null => false,
		MethodDef methodDef => IsDeletedMethod(methodDef),
		MemberRef memberRef => TypeReferencesDeleted(memberRef.DeclaringType) ||
			(memberRef.MethodSig is not null && MethodBaseSigReferencesDeleted(memberRef.MethodSig)),
		MethodSpec methodSpec => MethodReferencesDeleted(methodSpec.Method) ||
			GenericInstSigReferencesDeleted(methodSpec.GenericInstMethodSig),
		_ => false,
	};

	private bool FieldReferencesDeleted(IField? field) => field switch
	{
		null => false,
		FieldDef fieldDef => IsDeletedField(fieldDef),
		MemberRef memberRef => TypeReferencesDeleted(memberRef.DeclaringType) ||
			(memberRef.FieldSig is not null && TypeSigReferencesDeleted(memberRef.FieldSig.Type)),
		_ => false,
	};

	private bool GenericInstSigReferencesDeleted(GenericInstMethodSig? sig)
	{
		if (sig is null)
			return false;
		foreach (var arg in sig.GenericArguments)
		{
			if (TypeSigReferencesDeleted(arg))
				return true;
		}
		return false;
	}

	private bool MethodBaseSigReferencesDeleted(MethodBaseSig sig)
	{
		if (TypeSigReferencesDeleted(sig.RetType))
			return true;
		foreach (var param in sig.Params)
		{
			if (TypeSigReferencesDeleted(param))
				return true;
		}
		return false;
	}

	private bool TypeReferencesDeleted(ITypeDefOrRef? type)
	{
		if (type is null)
			return false;
		if (type is TypeDef typeDef)
			return _deletedTypes.Contains(typeDef);
		if (type is TypeSpec typeSpec)
			return TypeSigReferencesDeleted(typeSpec.TypeSig);
		return false;
	}

	private bool TypeSigReferencesDeleted(TypeSig? sig)
	{
		if (sig is null)
			return false;
		sig = sig.RemovePinnedAndModifiers();
		switch (sig)
		{
			case TypeDefOrRefSig tdr:
				return TypeReferencesDeleted(tdr.TypeDefOrRef);
			case GenericInstSig gi:
				if (TypeReferencesDeleted(gi.GenericType?.TypeDefOrRef))
					return true;
				foreach (var arg in gi.GenericArguments)
				{
					if (TypeSigReferencesDeleted(arg))
						return true;
				}
				return false;
			case ArraySigBase arr:
				return TypeSigReferencesDeleted(arr.Next);
			case PtrSig ptr:
				return TypeSigReferencesDeleted(ptr.Next);
			case ByRefSig byRef:
				return TypeSigReferencesDeleted(byRef.Next);
			case FnPtrSig fnPtr:
				return fnPtr.MethodSig is not null && MethodBaseSigReferencesDeleted(fnPtr.MethodSig);
			default:
				return false;
		}
	}

	private static bool IsLoadedMD(object def) => def.GetType().Name.EndsWith("MD", StringComparison.Ordinal);

	private void CompactMetadataRowsIfNeeded()
	{
		if (!_rowsRemoved)
			return;

		var allTypes = _targetModule.GetTypes().ToList();
		var mdTypes = allTypes.Where(IsLoadedMD).OrderBy(t => t.Rid).ToList();
		AssignPreservedRids(mdTypes, t => t.Rid, (t, rid) => t.Rid = rid);

		var fields = new List<FieldDef>();
		var methods = new List<MethodDef>();
		var properties = new List<PropertyDef>();
		var events = new List<EventDef>();
		foreach (var type in mdTypes.OrderBy(t => t.Rid))
		{
			foreach (var field in type.Fields)
			{
				if (IsLoadedMD(field))
					fields.Add(field);
			}
			// Writer orders MethodDef rows by declaring TypeDef RID first, then collection order.
			foreach (var method in type.Methods)
			{
				if (IsLoadedMD(method))
					methods.Add(method);
			}
			foreach (var property in type.Properties)
			{
				if (IsLoadedMD(property))
					properties.Add(property);
			}
			foreach (var evt in type.Events)
			{
				if (IsLoadedMD(evt))
					events.Add(evt);
			}
		}
		AssignPreservedRids(fields, f => f.Rid, (f, rid) => f.Rid = rid);
		AssignPreservedRids(methods, m => m.Rid, (m, rid) => m.Rid = rid);
		AssignPreservedRids(properties, p => p.Rid, (p, rid) => p.Rid = rid);
		AssignPreservedRids(events, e => e.Rid, (e, rid) => e.Rid = rid);

		var parameters = new List<ParamDef>();
		foreach (var method in methods.OrderBy(m => m.Rid))
		{
			foreach (var param in method.ParamDefs.OrderBy(p => p.Sequence))
			{
				if (IsLoadedMD(param))
					parameters.Add(param);
			}
		}
		AssignPreservedRids(parameters, p => p.Rid, (p, rid) => p.Rid = rid);
	}

	/// <summary>
	/// Preserves the original RIDs of surviving dnlib MD rows and fills any holes left by deleted
	/// rows by moving the trailing rows into them. This keeps the table contiguous (no RID holes),
	/// which prevents dnlib's PreserveTokens writer from emitting synthetic <c>dummy_ptr</c> /
	/// <c>dummy</c> types, while preserving the tokens of every surviving row except the few moved
	/// from the end of the table. The last moved row may reuse a deleted row's RID; there is no way
	/// to keep all tokens and keep the table contiguous at the same time.
	/// </summary>
	private static void AssignPreservedRids<T>(IList<T> surviving, Func<T, uint> getRid, Action<T, uint> setRid)
	{
		if (surviving.Count == 0)
			return;
		var tableSize = (uint)surviving.Count;
		var used = new HashSet<uint>();
		var moved = new List<T>();
		foreach (var item in surviving)
		{
			var rid = getRid(item);
			if (rid >= 1 && rid <= tableSize && used.Add(rid))
				continue;
			moved.Add(item);
		}
		if (moved.Count == 0)
			return;
		var holes = new List<uint>(moved.Count);
		for (uint rid = 1; rid <= tableSize && holes.Count < moved.Count; rid++)
		{
			if (!used.Contains(rid))
				holes.Add(rid);
		}
		for (var i = 0; i < moved.Count; i++)
			setRid(moved[i], holes[i]);
	}
}
