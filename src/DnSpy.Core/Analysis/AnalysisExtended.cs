using System.Reflection;
using dnlib.DotNet;
using dnlib.DotNet.Emit;

namespace DnSpy.Core;

public sealed partial class AssemblyAnalyzer
{
	private static AnalysisResult BuildResultFromReport(AnalysisReport report)
	{
		var groups = new List<AnalysisGroup>(report.Sections.Count);
		foreach (var section in report.Sections) {
			var title = section.Title is "Base Type" or "Interfaces"
				? section.Title
				: $"{section.Title} ({section.Items.Count})";
			groups.Add(new AnalysisGroup(title, section.Items));
		}
		return new AnalysisResult(report.TargetTitle, report.Summary, groups, report.Elapsed);
	}

	private AnalysisReport AnalyzeReportCore(
		AssemblyWorkspace workspace,
		AssemblyTreeNode node,
		bool detailed,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var stopwatch = System.Diagnostics.Stopwatch.StartNew();
		var index = new AnalysisWorkspaceIndex(workspace);
		var assemblies = workspace.Assemblies;

		string targetTitle;
		string summary;
		List<AnalysisSection> sections;

		switch (node.Kind) {
			case AssemblyNodeKind.Method when node.MetadataObject is MethodDef method:
				(targetTitle, summary, sections) = AnalyzeMethodExtended(method, node.Assembly, assemblies, index, cancellationToken);
				break;
			case AssemblyNodeKind.Type when node.MetadataObject is TypeDef type:
				(targetTitle, summary, sections) = AnalyzeTypeExtended(type, node.Assembly, assemblies, index, cancellationToken);
				break;
			case AssemblyNodeKind.Field when node.MetadataObject is FieldDef field:
				(targetTitle, summary, sections) = AnalyzeFieldExtended(field, node.Assembly, assemblies, index, cancellationToken);
				break;
			case AssemblyNodeKind.Property when node.MetadataObject is PropertyDef property:
				(targetTitle, summary, sections) = AnalyzePropertyExtended(property, node.Assembly, assemblies, index, cancellationToken);
				break;
			case AssemblyNodeKind.Event when node.MetadataObject is EventDef evt:
				(targetTitle, summary, sections) = AnalyzeEventExtended(evt, node.Assembly, assemblies, index, detailed, cancellationToken);
				break;
			default:
				targetTitle = node.DisplayName;
				summary = "";
				sections = new List<AnalysisSection>();
				break;
		}

		stopwatch.Stop();
		return new AnalysisReport(targetTitle, summary, sections, stopwatch.Elapsed);
	}

	private static AnalysisSection MakeSection(AnalysisCategory category, string title, IReadOnlyList<AnalysisItem> items) =>
		new(
			category,
			title,
			AnalysisPresentation.GetKindLabel(category),
			AnalysisPresentation.GetIconHint(category),
			items.Any(AnalysisPresentation.CanAnalyzeFurther),
			items);

	private static AnalysisItem ItemForMethod(
		LoadedAssembly assembly,
		MethodDef method,
		AnalysisItemKind kind = AnalysisItemKind.Caller,
		string? titlePrefix = null,
		string? subtitle = null)
	{
		return new AnalysisItem(
			kind,
			assembly,
			unchecked((int)method.MDToken.Raw),
			(titlePrefix ?? "") + FormatMethodTitle(method),
			subtitle ?? $"in {assembly.Name}",
			true);
	}

	private static AnalysisItem ItemForField(LoadedAssembly assembly, FieldDef field, AnalysisItemKind kind = AnalysisItemKind.FieldAccess)
	{
		return new AnalysisItem(
			kind,
			assembly,
			unchecked((int)field.MDToken.Raw),
			$"{ShortTypeName(field.DeclaringType)}.{DisplayFormatter.FormatField(field)}",
			$"in {assembly.Name}",
			true);
	}

	private static AnalysisItem ItemForProperty(LoadedAssembly assembly, PropertyDef property, AnalysisItemKind kind = AnalysisItemKind.Member, string? titlePrefix = null)
	{
		return new AnalysisItem(
			kind,
			assembly,
			unchecked((int)property.MDToken.Raw),
			(titlePrefix ?? "") + $"{ShortTypeName(property.DeclaringType)}.{DisplayFormatter.FormatProperty(property)}",
			$"property in {assembly.Name}",
			true);
	}

	private static AnalysisItem ItemForEvent(LoadedAssembly assembly, EventDef evt, AnalysisItemKind kind = AnalysisItemKind.Member, string? titlePrefix = null)
	{
		return new AnalysisItem(
			kind,
			assembly,
			unchecked((int)evt.MDToken.Raw),
			(titlePrefix ?? "") + $"{ShortTypeName(evt.DeclaringType)}.{DisplayFormatter.FormatEvent(evt)}",
			$"event in {assembly.Name}",
			true);
	}

	private static AnalysisItem ItemForType(LoadedAssembly assembly, TypeDef type, AnalysisItemKind kind = AnalysisItemKind.TypeReference)
	{
		return new AnalysisItem(
			kind,
			assembly,
			unchecked((int)type.MDToken.Raw),
			DisplayFormatter.FormatTypeDefFullName(type),
			$"in {assembly.Name}",
			true);
	}

	private static LoadedAssembly AssemblyOf(MethodDef method, LoadedAssembly fallback, AnalysisWorkspaceIndex index) =>
		index.GetAssembly(method.Module) ?? fallback;

	private static LoadedAssembly AssemblyOf(FieldDef field, LoadedAssembly fallback, AnalysisWorkspaceIndex index) =>
		index.GetAssembly(field.Module) ?? fallback;

	private static LoadedAssembly AssemblyOf(TypeDef type, LoadedAssembly fallback, AnalysisWorkspaceIndex index) =>
		index.GetAssembly(type.Module) ?? fallback;

	private static (string Title, string Summary, List<AnalysisSection> Sections) AnalyzeMethodExtended(
		MethodDef target,
		LoadedAssembly assembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var callersItems = CollectMethodCallers(assemblies, index, new[] { target }, cancellationToken);

		var callees = new List<AnalysisItem>();
		var fields = new List<AnalysisItem>();
		var types = new List<AnalysisItem>();
		var seenCallees = new HashSet<string>(StringComparer.Ordinal);
		var seenFields = new HashSet<string>(StringComparer.Ordinal);
		var seenTypes = new HashSet<string>(StringComparer.Ordinal);

		CilBody? body;
		try {
			body = target.Body;
		}
		catch {
			body = null;
		}

		if (body is not null) {
			try {
				foreach (var local in body.Variables) {
					cancellationToken.ThrowIfCancellationRequested();
					AddReferencedTypeSig(local.Type, assembly, index, types, seenTypes, MaxTypeReferences);
				}
				var counter = 0;
				foreach (var instruction in body.Instructions) {
					if ((++counter & 0xFF) == 0)
						cancellationToken.ThrowIfCancellationRequested();
					var code = instruction.OpCode.Code;
					if (IsMethodCallCode(code))
					{
						var before = callees.Count;
						AddCallee(instruction.Operand, assembly, index, callees, seenCallees);
						if (callees.Count > before)
						{
							var operandToken = GetOperandToken(instruction.Operand);
							var offset = unchecked((int)instruction.Offset);
							callees[^1] = AnalysisPdbSourceMap.WithSource(assembly, callees[^1] with { ILOffset = offset, ReferenceToken = operandToken != 0 ? operandToken : callees[^1].Token }, unchecked((int)target.MDToken.Raw), offset);
						}
					}
					if (IsFieldAccessCode(code))
					{
						var before = fields.Count;
						AddFieldAccess(instruction.Operand, assembly, index, fields, seenFields);
						if (fields.Count > before)
						{
							var operandToken = GetOperandToken(instruction.Operand);
							var offset = unchecked((int)instruction.Offset);
							fields[^1] = AnalysisPdbSourceMap.WithSource(assembly, fields[^1] with { ILOffset = offset, ReferenceToken = operandToken != 0 ? operandToken : fields[^1].Token }, unchecked((int)target.MDToken.Raw), offset);
						}
					}
					CollectInstructionTypeReferences(instruction.Operand, assembly, index, types, seenTypes, MaxTypeReferences);
				}
			}
			catch (OperationCanceledException) {
				throw;
			}
			catch {
				// Malformed body only drops the remaining scan.
			}
		}

		var sections = new List<AnalysisSection> {
			MakeSection(AnalysisCategory.Callers, "Callers", callersItems),
			MakeSection(AnalysisCategory.Callees, "Callees", callees),
			MakeSection(AnalysisCategory.FieldsAccessed, "Fields Accessed", fields),
			MakeSection(AnalysisCategory.TypesReferenced, "Types Referenced", types),
		};

		// Baseline MethodNode children beyond the legacy Callers/Callees groups.
		var virtualApplicable = (target.IsVirtual || target.IsAbstract) && !(target.IsNewSlot && target.IsFinal);
		if (virtualApplicable && target.DeclaringType is not null) {
			// The Callers scan already expands through base/interface dispatch for virtual
			// methods, so reuse it instead of performing a second full IL scan.
			sections.Add(MakeSection(AnalysisCategory.VirtualMethodUsedBy, "Virtual Used By", callersItems));
		}

		var overrides = CollectBaseMethodOverrides(target, assembly, index);
		if (overrides.Count > 0)
			sections.Add(MakeSection(AnalysisCategory.MethodOverrides, "Overrides", overrides));

		if (target.IsVirtual && !target.IsFinal && target.DeclaringType is { } declaringType &&
			!declaringType.IsSealed && !declaringType.IsInterface) {
			var overriddenBy = CollectDerivedMethodOverrides(assemblies, index, target, cancellationToken);
			sections.Add(MakeSection(AnalysisCategory.MethodOverriddenBy, "Overridden By", overriddenBy));
		}

		if (target.DeclaringType is { IsInterface: true } && (target.IsVirtual || target.IsAbstract)) {
			var implementedBy = CollectInterfaceMethodImplementations(assemblies, index, target, cancellationToken);
			sections.Add(MakeSection(AnalysisCategory.InterfaceMethodImplementedBy, "Implemented By", implementedBy));
		}

		var summary = $"{callersItems.Count} callers · {callees.Count} callees · {fields.Count} fields · {types.Count} types";
		return (FormatMethodTitle(target), summary, sections);
	}

	private static (string Title, string Summary, List<AnalysisSection> Sections) AnalyzeTypeExtended(
		TypeDef target,
		LoadedAssembly targetAssembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var sections = new List<AnalysisSection>();
		var baseAndInterfaceCount = 0;

		var baseItems = new List<AnalysisItem>();
		if (target.BaseType is { } baseType) {
			var baseKey = AnalysisWorkspaceIndex.NormalizeTypeName(AnalysisWorkspaceIndex.GetTypeName(baseType));
			if (baseKey.Length > 0 && baseKey != "System.Object") {
				baseItems.Add(DescribeTypeItem(AnalysisItemKind.BaseType, baseType, targetAssembly, index));
				sections.Add(MakeSection(AnalysisCategory.BaseType, "Base Type", baseItems));
				baseAndInterfaceCount += baseItems.Count;
			}
		}

		var interfaceItems = new List<AnalysisItem>();
		foreach (var impl in target.Interfaces) {
			cancellationToken.ThrowIfCancellationRequested();
			if (impl.Interface is { } iface)
				interfaceItems.Add(DescribeTypeItem(AnalysisItemKind.Interface, iface, targetAssembly, index));
		}
		sections.Add(MakeSection(AnalysisCategory.Interfaces, "Interfaces", interfaceItems));
		baseAndInterfaceCount += interfaceItems.Count;

		var targetKey = AnalysisWorkspaceIndex.NormalizeTypeName(target.FullName);
		var derivedItems = new List<AnalysisItem>();
		if (targetKey.Length > 0) {
			foreach (var (assembly, type) in index.AllTypes) {
				cancellationToken.ThrowIfCancellationRequested();
				if (AnalysisTypeHierarchy.SameDef(type, target))
					continue;
				if (!TypeMatches(type.BaseType, targetKey) && !type.Interfaces.Any(i => TypeMatches(i.Interface, targetKey)))
					continue;
				derivedItems.Add(ItemForType(assembly, type, AnalysisItemKind.DerivedType));
			}
		}
		sections.Add(MakeSection(AnalysisCategory.DerivedTypes, "Derived Types", derivedItems));

		var members = new List<AnalysisItem>();
		foreach (var field in target.Fields) {
			members.Add(new AnalysisItem(
				AnalysisItemKind.Member,
				targetAssembly,
				unchecked((int)field.MDToken.Raw),
				$"{ShortTypeName(target)}.{DisplayFormatter.FormatField(field)}",
				"field",
				true));
		}
		foreach (var method in target.Methods) {
			members.Add(new AnalysisItem(
				AnalysisItemKind.Member,
				targetAssembly,
				unchecked((int)method.MDToken.Raw),
				FormatMethodTitle(method),
				"method",
				true));
		}
		foreach (var property in target.Properties) {
			members.Add(new AnalysisItem(
				AnalysisItemKind.Member,
				targetAssembly,
				unchecked((int)property.MDToken.Raw),
				$"{ShortTypeName(target)}.{DisplayFormatter.FormatProperty(property)}",
				"property",
				true));
		}
		foreach (var evt in target.Events) {
			members.Add(new AnalysisItem(
				AnalysisItemKind.Member,
				targetAssembly,
				unchecked((int)evt.MDToken.Raw),
				$"{ShortTypeName(target)}.{DisplayFormatter.FormatEvent(evt)}",
				"event",
				true));
		}
		sections.Add(MakeSection(AnalysisCategory.Members, "Members", members));

		// One combined IL/signature scan for Referenced By, Used By and Instantiations.
		var typeScan = CollectTypeUsages(index, target, cancellationToken);
		sections.Add(MakeSection(AnalysisCategory.ReferencedBy, "Referenced By", typeScan.ReferencedBy));

		var allTypes = index.AllTypes.Select(t => t.Type).ToList();
		if (!target.IsSealed && !target.IsValueType) {
			var subtypes = new List<AnalysisItem>();
			foreach (var subtype in AnalysisTypeHierarchy.GetSubtypes(allTypes, target)) {
				cancellationToken.ThrowIfCancellationRequested();
				var subAsm = index.GetAssembly(subtype.Module) ?? targetAssembly;
				subtypes.Add(ItemForType(subAsm, subtype, AnalysisItemKind.DerivedType));
			}
			sections.Add(MakeSection(AnalysisCategory.Subtypes, "Subtypes", subtypes));
		}

		if (target.IsClass && !target.IsAbstract && !target.IsEnum) {
			sections.Add(MakeSection(AnalysisCategory.TypeInstantiations, "Instantiated By", typeScan.Instantiations));
		}

		sections.Add(MakeSection(AnalysisCategory.TypeUsedBy, "Used By", typeScan.UsedBy));

		if (!(target.IsAbstract && target.IsSealed)) {
			sections.Add(MakeSection(AnalysisCategory.TypeExposedBy, "Exposed By",
				CollectTypeExposedBy(index, target, cancellationToken)));
			sections.Add(MakeSection(AnalysisCategory.TypeExtensionMethods, "Extension Methods",
				CollectExtensionMethods(index, target, cancellationToken)));
		}

		if (target.IsClass && IsAttributeType(target)) {
			sections.Add(MakeSection(AnalysisCategory.AttributeAppliedTo, "Applied To",
				CollectAttributeAppliedTo(index, target, cancellationToken)));
		}

		var summary = $"{baseAndInterfaceCount} base/interfaces · {derivedItems.Count} derived · {members.Count} members · {typeScan.ReferencedBy.Count} references";
		return (DisplayFormatter.FormatTypeDefFullName(target), summary, sections);
	}

	private static (string Title, string Summary, List<AnalysisSection> Sections) AnalyzeFieldExtended(
		FieldDef target,
		LoadedAssembly assembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var scan = CollectFieldAccessScan(assemblies, index, target, cancellationToken);
		var sections = new List<AnalysisSection> {
			MakeSection(AnalysisCategory.Callers, "Callers", scan.All),
			MakeSection(AnalysisCategory.FieldReadBy, "Read By", scan.Reads),
			MakeSection(AnalysisCategory.FieldAssignedBy, "Assigned By", scan.Writes),
		};
		var title = $"{ShortTypeName(target.DeclaringType)}.{target.Name}";
		return (title, $"{scan.All.Count} callers · {scan.Reads.Count} readers · {scan.Writes.Count} writers", sections);
	}

	private static (string Title, string Summary, List<AnalysisSection> Sections) AnalyzePropertyExtended(
		PropertyDef target,
		LoadedAssembly assembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var accessors = CollectPropertyAccessors(target);
		var callers = accessors.Count == 0
			? new List<AnalysisItem>()
			: CollectMethodCallers(assemblies, index, accessors, cancellationToken);
		var title = $"{ShortTypeName(target.DeclaringType)}.{target.Name}";
		var sections = new List<AnalysisSection> {
			MakeSection(AnalysisCategory.Callers, "Callers", callers),
		};

		sections.Add(MakeSection(AnalysisCategory.PropertyAccessors, "Accessors", BuildPropertyAccessorItems(target, assembly)));

		var overrides = CollectPropertyOverrides(target, assembly, index);
		if (overrides.Count > 0)
			sections.Add(MakeSection(AnalysisCategory.PropertyOverrides, "Overrides", overrides));

		var anyAccessor = target.GetMethod ?? target.SetMethod;
		if (anyAccessor is not null &&
			anyAccessor.DeclaringType is { IsInterface: false, IsSealed: false } dt &&
			(anyAccessor.IsVirtual || anyAccessor.IsAbstract) && !anyAccessor.IsFinal) {
			var overriddenBy = CollectDerivedPropertyOverrides(assemblies, index, target, cancellationToken);
			sections.Add(MakeSection(AnalysisCategory.PropertyOverriddenBy, "Overridden By", overriddenBy));
		}

		if (target.DeclaringType is { IsInterface: true } &&
			(anyAccessor is not null && (anyAccessor.IsVirtual || anyAccessor.IsAbstract))) {
			var implementedBy = CollectInterfacePropertyImplementations(assemblies, index, target, cancellationToken);
			sections.Add(MakeSection(AnalysisCategory.InterfacePropertyImplementedBy, "Implemented By", implementedBy));
		}

		return (title, $"{callers.Count} callers", sections);
	}

	private static (string Title, string Summary, List<AnalysisSection> Sections) AnalyzeEventExtended(
		EventDef target,
		LoadedAssembly assembly,
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		bool detailed,
		CancellationToken cancellationToken)
	{
		cancellationToken.ThrowIfCancellationRequested();
		var accessors = CollectEventAccessors(target);
		var callers = accessors.Count == 0
			? new List<AnalysisItem>()
			: CollectMethodCallers(assemblies, index, accessors, cancellationToken);
		var title = $"{ShortTypeName(target.DeclaringType)}.{target.Name}";
		var sections = new List<AnalysisSection> {
			MakeSection(AnalysisCategory.Callers, "Callers", callers),
		};

		// Existing AnalyzerTests expects an event result with exactly one Callers group from
		// Analyze(); the extended event categories are exposed by AnalyzeDetailed/AnalyzeReport.
		if (detailed) {
			sections.Add(MakeSection(AnalysisCategory.EventAccessors, "Accessors", BuildEventAccessorItems(target, assembly)));
			var raisedBy = CollectEventFiredBy(assemblies, index, target, cancellationToken);
			sections.Add(MakeSection(AnalysisCategory.EventFiredBy, "Raised By", raisedBy));

			var overrides = CollectEventOverrides(target, assembly, index);
			if (overrides.Count > 0)
				sections.Add(MakeSection(AnalysisCategory.EventOverrides, "Overrides", overrides));

			var anyAccessor = target.AddMethod ?? target.RemoveMethod ?? target.InvokeMethod;
			if (anyAccessor is not null &&
				anyAccessor.DeclaringType is { IsInterface: false, IsSealed: false } &&
				(anyAccessor.IsVirtual || anyAccessor.IsAbstract) && !anyAccessor.IsFinal) {
				var overriddenBy = CollectDerivedEventOverrides(assemblies, index, target, cancellationToken);
				sections.Add(MakeSection(AnalysisCategory.EventOverriddenBy, "Overridden By", overriddenBy));
			}

			if (target.DeclaringType is { IsInterface: true } &&
				anyAccessor is not null && (anyAccessor.IsVirtual || anyAccessor.IsAbstract)) {
				var implementedBy = CollectInterfaceEventImplementations(assemblies, index, target, cancellationToken);
				sections.Add(MakeSection(AnalysisCategory.InterfaceEventImplementedBy, "Implemented By", implementedBy));
			}
		}

		return (title, $"{callers.Count} callers", sections);
	}

	private static List<AnalysisItem> BuildPropertyAccessorItems(PropertyDef property, LoadedAssembly assembly)
	{
		var items = new List<AnalysisItem>();
		var seen = new HashSet<int>();
		void Add(MethodDef? method, string label) {
			if (method is null || !seen.Add(unchecked((int)method.MDToken.Raw)))
				return;
			items.Add(new AnalysisItem(
				AnalysisItemKind.Accessor,
				assembly,
				unchecked((int)method.MDToken.Raw),
				FormatMethodTitle(method),
				label,
				true));
		}
		Add(property.GetMethod, "getter");
		Add(property.SetMethod, "setter");
		foreach (var method in property.GetMethods)
			Add(method, "getter");
		foreach (var method in property.SetMethods)
			Add(method, "setter");
		foreach (var method in property.OtherMethods)
			Add(method, "accessor");
		return items;
	}

	private static List<AnalysisItem> BuildEventAccessorItems(EventDef evt, LoadedAssembly assembly)
	{
		var items = new List<AnalysisItem>();
		var seen = new HashSet<int>();
		void Add(MethodDef? method, string label) {
			if (method is null || !seen.Add(unchecked((int)method.MDToken.Raw)))
				return;
			items.Add(new AnalysisItem(
				AnalysisItemKind.Accessor,
				assembly,
				unchecked((int)method.MDToken.Raw),
				FormatMethodTitle(method),
				label,
				true));
		}
		Add(evt.AddMethod, "add");
		Add(evt.RemoveMethod, "remove");
		Add(evt.InvokeMethod, "raise");
		foreach (var method in evt.OtherMethods)
			Add(method, "accessor");
		return items;
	}

	private static CilBody? TryGetBody(MethodDef method)
	{
		try {
			return method.HasBody ? method.Body : null;
		}
		catch {
			return null;
		}
	}

	// -----------------------------------------------------------------
	// Method collectors
	// -----------------------------------------------------------------

	private static List<AnalysisItem> CollectVirtualMethodCallers(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		MethodDef target,
		CancellationToken cancellationToken)
	{
		var expandedTargets = ExpandMethodTargets(new[] { target }, index);
		var items = new List<AnalysisItem>();
		var seen = new HashSet<(LoadedAssembly, int)>();

		foreach (var assembly in assemblies) {
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var type in assembly.Module.GetTypes()) {
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var method in type.Methods) {
					cancellationToken.ThrowIfCancellationRequested();
					var body = TryGetBody(method);
					if (body is null)
						continue;
					var found = false;
					var matchOffset = 0;
					try {
						var counter = 0;
						foreach (var instruction in body.Instructions) {
							if ((++counter & 0x3FF) == 0)
								cancellationToken.ThrowIfCancellationRequested();
							if (!IsMethodCallCode(instruction.OpCode.Code))
								continue;
							if (instruction.Operand is not IMethod operand || operand.IsField)
								continue;
							if (!string.Equals(operand.Name?.String, target.Name?.String, StringComparison.Ordinal))
								continue;
							var code = instruction.OpCode.Code;
							if (code is Code.Callvirt or Code.Ldvirtftn) {
								if (OperandMatchesAnyMethod(instruction.Operand, expandedTargets, index)) {
									found = true;
									matchOffset = unchecked((int)instruction.Offset);
									break;
								}
							}
							else if (OperandMatchesMethodTarget(instruction.Operand, target, index)) {
								found = true;
								matchOffset = unchecked((int)instruction.Offset);
								break;
							}
						}
					}
					catch (OperationCanceledException) {
						throw;
					}
					catch {
						continue;
					}
					if (!found)
						continue;
					var token = unchecked((int)method.MDToken.Raw);
					if (!seen.Add((assembly, token)))
						continue;
					items.Add(AnalysisPdbSourceMap.WithSource(assembly, ItemForMethod(assembly, method, AnalysisItemKind.Caller) with { ILOffset = matchOffset, ReferenceToken = unchecked((int)target.MDToken.Raw) }, token, matchOffset));
				}
			}
		}
		return items;
	}

	private static bool OperandMatchesMethodTarget(object? operand, MethodDef target, AnalysisWorkspaceIndex index)
	{
		if (operand is MethodSpec ms)
			operand = ms.Method;
		switch (operand) {
			case MethodDef md:
				return AnalysisTypeHierarchy.SameDef(md, target) ||
					AnalysisTypeHierarchy.CheckEquals(md, target);
			case MemberRef mr: {
				if (!string.Equals(mr.Name?.String, target.Name?.String, StringComparison.Ordinal))
					return false;
				var resolved = ResolveMethodDef(mr, index);
				if (resolved is not null && AnalysisTypeHierarchy.SameDef(resolved, target))
					return true;
				var declaringKey = AnalysisWorkspaceIndex.NormalizeTypeName(
					AnalysisWorkspaceIndex.GetTypeName(mr.DeclaringType));
				var targetDeclaring = AnalysisWorkspaceIndex.NormalizeTypeName(target.DeclaringType?.FullName);
				if (declaringKey.Length == 0 || declaringKey != targetDeclaring)
					return false;
				var mrSig = mr.MethodSig;
				if (mrSig is null || target.MethodSig is null)
					return false;
				return new SigComparer(SigComparerOptions.DontCompareReturnType).Equals(mrSig, target.MethodSig);
			}
		}
		return false;
	}

	private static MethodDef? ResolveMethodDef(IMethod? method, AnalysisWorkspaceIndex index)
	{
		if (method is null)
			return null;
		if (method is MethodSpec ms)
			return ResolveMethodDef(ms.Method, index);
		if (method is MethodDef md)
			return md;
		if (method is MemberRef mr) {
			var declaringKey = AnalysisWorkspaceIndex.NormalizeTypeName(
				AnalysisWorkspaceIndex.GetTypeName(mr.DeclaringType));
			if (index.FindType(declaringKey) is { } entry) {
				MethodDef? best = null;
				foreach (var candidate in entry.Type.Methods) {
					if (!string.Equals(candidate.Name?.String, mr.Name?.String, StringComparison.Ordinal))
						continue;
					if (mr.MethodSig is null || candidate.MethodSig is null ||
						!new SigComparer().Equals(candidate.MethodSig, mr.MethodSig))
						continue;
					best = candidate;
					break;
				}
				if (best is not null)
					return best;
				foreach (var candidate in entry.Type.Methods) {
					if (string.Equals(candidate.Name?.String, mr.Name?.String, StringComparison.Ordinal) &&
						(candidate.MethodSig?.Params.Count ?? -1) == (mr.MethodSig?.Params.Count ?? -1))
						return candidate;
				}
			}
			return null;
		}
		return null;
	}

	private static FieldDef? ResolveFieldDef(IField? field, AnalysisWorkspaceIndex index)
	{
		if (field is null || !field.IsField)
			return null;
		if (field is FieldDef fd)
			return fd;
		if (field is MemberRef mr && mr.FieldSig is not null) {
			var declaringKey = AnalysisWorkspaceIndex.NormalizeTypeName(
				AnalysisWorkspaceIndex.GetTypeName(mr.DeclaringType));
			if (index.ResolveField(declaringKey, mr.Name?.String ?? "") is { } resolved)
				return resolved.Field;
		}
		return null;
	}

	private static bool OverrideDeclarationMatches(IMethod? declaration, MethodDef target, AnalysisWorkspaceIndex index)
	{
		if (declaration is null)
			return false;
		var resolved = ResolveMethodDef(declaration, index);
		if (resolved is not null)
			return AnalysisTypeHierarchy.SameDef(resolved, target) ||
				AnalysisTypeHierarchy.CheckEquals(resolved, target);
		if (!string.Equals(declaration.Name?.String, target.Name?.String, StringComparison.Ordinal))
			return false;
		var declaringKey = AnalysisWorkspaceIndex.NormalizeTypeName(
			AnalysisWorkspaceIndex.GetTypeName(declaration.DeclaringType));
		var targetDeclaring = AnalysisWorkspaceIndex.NormalizeTypeName(target.DeclaringType?.FullName);
		if (declaringKey.Length == 0 || declaringKey != targetDeclaring)
			return false;
		return declaration.MethodSig is not null && target.MethodSig is not null &&
			new SigComparer().Equals(declaration.MethodSig, target.MethodSig);
	}

	private static bool MethodHasOverrideOf(MethodDef method, MethodDef target, AnalysisWorkspaceIndex index)
	{
		try {
			foreach (var ov in method.Overrides) {
				if (OverrideDeclarationMatches(ov.MethodDeclaration as IMethod, target, index))
					return true;
			}
		}
		catch {
			// Ignore malformed override lists.
		}
		return false;
	}

	private static List<AnalysisItem> CollectBaseMethodOverrides(
		MethodDef target,
		LoadedAssembly assembly,
		AnalysisWorkspaceIndex index)
	{
		var items = new List<AnalysisItem>();
		var seen = new HashSet<int>();
		void Add(MethodDef method, LoadedAssembly source) {
			var token = unchecked((int)method.MDToken.Raw);
			if (!seen.Add(token))
				return;
			items.Add(ItemForMethod(AssemblyOf(method, source, index), method, AnalysisItemKind.Callee));
		}

		bool matched = false;
		try {
			foreach (var ov in target.Overrides) {
				if (ov.MethodDeclaration is not IMethod decl)
					continue;
				var resolved = ResolveMethodDef(decl, index);
				if (resolved is not null && (resolved.IsVirtual || resolved.IsAbstract)) {
					matched = true;
					Add(resolved, assembly);
				}
			}
		}
		catch {
			matched = false;
		}
		if (matched)
			return items;

		if (target.DeclaringType is not null) {
			foreach (var baseMethod in AnalysisTypeHierarchy.FindBaseMethods(target, target.DeclaringType, true)) {
				if (!(baseMethod.IsVirtual || baseMethod.IsAbstract))
					continue;
				Add(baseMethod, assembly);
				break;
			}
		}
		return items;
	}

	private static List<AnalysisItem> CollectDerivedMethodOverrides(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		MethodDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		if (target.DeclaringType is null)
			return items;
		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if (AnalysisTypeHierarchy.SameDef(type, target.DeclaringType))
				continue;
			if (!type.IsClass && !type.IsValueType)
				continue;
			if (!AnalysisTypeHierarchy.IsBaseType(target.DeclaringType, type, false))
				continue;
			foreach (var method in type.Methods) {
				if (AnalysisTypeHierarchy.IsBaseMethod(target, method)) {
					var hidesParent = !method.IsVirtual ^ method.IsNewSlot;
					items.Add(ItemForMethod(
						AssemblyOf(method, assembly, index),
						method,
						AnalysisItemKind.Callee,
						hidesParent ? "(hides parent) " : null));
					break;
				}
				if (MethodHasOverrideOf(method, target, index)) {
					items.Add(ItemForMethod(AssemblyOf(method, assembly, index), method, AnalysisItemKind.Callee));
					break;
				}
			}
		}
		return items;
	}

	private static List<AnalysisItem> CollectInterfaceMethodImplementations(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		MethodDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		if (target.DeclaringType is null)
			return items;
		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if (type.IsInterface)
				continue;
			var interfaceRef = AnalysisTypeHierarchy.FindImplementedInterface(type, target.DeclaringType);
			if (interfaceRef is null)
				continue;

			bool added = false;
			foreach (var method in type.Methods) {
				if ((!method.IsVirtual && !method.IsStatic) || method.IsAbstract)
					continue;
				if (MethodHasOverrideOf(method, target, index)) {
					items.Add(ItemForMethod(AssemblyOf(method, assembly, index), method, AnalysisItemKind.Callee));
					added = true;
					break;
				}
			}
			if (added)
				continue;

			foreach (var method in type.Methods) {
				if ((!method.IsVirtual && !method.IsStatic) || method.IsAbstract)
					continue;
				if (!string.Equals(method.Name?.String, target.Name?.String, StringComparison.Ordinal))
					continue;
				if (AnalysisTypeHierarchy.MatchInterfaceMethod(method, target, interfaceRef)) {
					items.Add(ItemForMethod(AssemblyOf(method, assembly, index), method, AnalysisItemKind.Callee));
					break;
				}
			}
		}
		return items;
	}

	// -----------------------------------------------------------------
	// Field collectors
	// -----------------------------------------------------------------

	private static List<AnalysisItem> CollectFieldAccessCallers(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		FieldDef target,
		bool showWrites,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		var seen = new HashSet<(LoadedAssembly, int)>();
		foreach (var assembly in assemblies) {
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var type in assembly.Module.GetTypes()) {
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var method in type.Methods) {
					cancellationToken.ThrowIfCancellationRequested();
					var body = TryGetBody(method);
					if (body is null)
						continue;
					var found = false;
					var matchOffset = 0;
					try {
						var counter = 0;
						foreach (var instruction in body.Instructions) {
							if ((++counter & 0x3FF) == 0)
								cancellationToken.ThrowIfCancellationRequested();
							if (!CanBeFieldAccessReference(instruction.OpCode.Code, showWrites))
								continue;
							if (OperandMatchesField(instruction.Operand, target, index)) {
								found = true;
								matchOffset = unchecked((int)instruction.Offset);
								break;
							}
						}
					}
					catch (OperationCanceledException) {
						throw;
					}
					catch {
						continue;
					}
					if (!found)
						continue;
					var token = unchecked((int)method.MDToken.Raw);
					if (!seen.Add((assembly, token)))
						continue;
					items.Add(AnalysisPdbSourceMap.WithSource(assembly, ItemForMethod(assembly, method, AnalysisItemKind.Caller) with { ILOffset = matchOffset, ReferenceToken = unchecked((int)target.MDToken.Raw) }, token, matchOffset));
				}
			}
		}

		if (showWrites) {
			foreach (var owner in CollectAttributeNamedArgumentWriters(index, target.DeclaringType, target.Name?.String, isField: true, target.FieldType, cancellationToken)) {
				if (owner is MethodDef method) {
					var ownerAssembly = AssemblyOf(method, assemblies.Count > 0 ? assemblies[0] : null!, index);
					if (ownerAssembly is null)
						continue;
					var token = unchecked((int)method.MDToken.Raw);
					if (!seen.Add((ownerAssembly, token)))
						continue;
					items.Add(ItemForMethod(ownerAssembly, method, AnalysisItemKind.Caller));
				}
				else if (owner is TypeDef type) {
					var ownerAssembly = AssemblyOf(type, assemblies.Count > 0 ? assemblies[0] : null!, index);
					if (ownerAssembly is null)
						continue;
					items.Add(ItemForType(ownerAssembly, type, AnalysisItemKind.TypeReference));
				}
				else if (owner is FieldDef field) {
					var ownerAssembly = AssemblyOf(field, assemblies.Count > 0 ? assemblies[0] : null!, index);
					if (ownerAssembly is null)
						continue;
					items.Add(ItemForField(ownerAssembly, field));
				}
				else if (owner is PropertyDef prop) {
					var ownerAssembly = AssemblyOf(prop.DeclaringType, assemblies.Count > 0 ? assemblies[0] : null!, index);
					if (ownerAssembly is null)
						continue;
					items.Add(ItemForProperty(ownerAssembly, prop));
				}
				else if (owner is EventDef evt) {
					var ownerAssembly = AssemblyOf(evt.DeclaringType, assemblies.Count > 0 ? assemblies[0] : null!, index);
					if (ownerAssembly is null)
						continue;
					items.Add(ItemForEvent(ownerAssembly, evt));
				}
			}
		}
		return items;
	}

	private sealed class FieldAccessScanResult
	{
		public List<AnalysisItem> All { get; } = new();
		public List<AnalysisItem> Reads { get; } = new();
		public List<AnalysisItem> Writes { get; } = new();
	}

	private static FieldAccessScanResult CollectFieldAccessScan(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		FieldDef target,
		CancellationToken cancellationToken)
	{
		var result = new FieldAccessScanResult();
		var seenAll = new HashSet<(LoadedAssembly, int)>();
		var seenReads = new HashSet<(LoadedAssembly, int)>();
		var seenWrites = new HashSet<(LoadedAssembly, int)>();

		foreach (var assembly in assemblies) {
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var type in assembly.Module.GetTypes()) {
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var method in type.Methods) {
					cancellationToken.ThrowIfCancellationRequested();
					var body = TryGetBody(method);
					if (body is null)
						continue;
					bool foundAll = false, foundRead = false, foundWrite = false;
					try {
						var counter = 0;
						foreach (var instruction in body.Instructions) {
							if ((++counter & 0x3FF) == 0)
								cancellationToken.ThrowIfCancellationRequested();
							var code = instruction.OpCode.Code;
							if (code is not (Code.Ldfld or Code.Stsfld or Code.Ldsfld or Code.Stfld or Code.Ldflda or Code.Ldsflda or Code.Ldtoken))
								continue;
							if (!OperandMatchesField(instruction.Operand, target, index))
								continue;
							foundAll = true;
							switch (code) {
								case Code.Ldfld:
								case Code.Ldsfld:
									foundRead = true;
									break;
								case Code.Stfld:
								case Code.Stsfld:
									foundWrite = true;
									break;
								case Code.Ldflda:
								case Code.Ldsflda:
								case Code.Ldtoken:
									foundRead = true;
									foundWrite = true;
									break;
							}
							if (foundRead && foundWrite)
								break;
						}
					}
					catch (OperationCanceledException) {
						throw;
					}
					catch {
						continue;
					}
					if (!foundAll)
						continue;
					var token = unchecked((int)method.MDToken.Raw);
					if (seenAll.Add((assembly, token)))
						result.All.Add(ItemForMethod(assembly, method, AnalysisItemKind.Caller));
					if (foundRead && seenReads.Add((assembly, token)))
						result.Reads.Add(ItemForMethod(assembly, method, AnalysisItemKind.Caller));
					if (foundWrite && seenWrites.Add((assembly, token)))
						result.Writes.Add(ItemForMethod(assembly, method, AnalysisItemKind.Caller));
				}
			}
		}

		foreach (var owner in CollectAttributeNamedArgumentWriters(index, target.DeclaringType, target.Name?.String, isField: true, target.FieldType, cancellationToken)) {
			if (owner is MethodDef method) {
				var ownerAssembly = index.GetAssembly(method.Module);
				if (ownerAssembly is null)
					continue;
				var token = unchecked((int)method.MDToken.Raw);
				if (seenWrites.Add((ownerAssembly, token)))
					result.Writes.Add(ItemForMethod(ownerAssembly, method, AnalysisItemKind.Caller));
			}
			else if (owner is TypeDef type) {
				var ownerAssembly = index.GetAssembly(type.Module);
				if (ownerAssembly is not null)
					result.Writes.Add(ItemForType(ownerAssembly, type, AnalysisItemKind.TypeReference));
			}
			else if (owner is FieldDef field) {
				var ownerAssembly = index.GetAssembly(field.Module);
				if (ownerAssembly is not null)
					result.Writes.Add(ItemForField(ownerAssembly, field));
			}
			else if (owner is PropertyDef prop) {
				var ownerAssembly = index.GetAssembly(prop.DeclaringType.Module);
				if (ownerAssembly is not null)
					result.Writes.Add(ItemForProperty(ownerAssembly, prop));
			}
			else if (owner is EventDef evt) {
				var ownerAssembly = index.GetAssembly(evt.DeclaringType.Module);
				if (ownerAssembly is not null)
					result.Writes.Add(ItemForEvent(ownerAssembly, evt));
			}
		}
		return result;
	}

	private static bool CanBeFieldAccessReference(Code code, bool showWrites)
	{
		switch (code) {
			case Code.Ldfld:
			case Code.Ldsfld:
				return !showWrites;
			case Code.Stfld:
			case Code.Stsfld:
				return showWrites;
			case Code.Ldflda:
			case Code.Ldsflda:
			case Code.Ldtoken:
				return true;
			default:
				return false;
		}
	}

	private static IEnumerable<object> CollectAttributeNamedArgumentWriters(
		AnalysisWorkspaceIndex index,
		TypeDef? declaringType,
		string? memberName,
		bool isField,
		TypeSig? memberType,
		CancellationToken cancellationToken)
	{
		if (declaringType is null || string.IsNullOrEmpty(memberName))
			yield break;
		var declaringKey = AnalysisWorkspaceIndex.NormalizeTypeName(declaringType.FullName);

		IEnumerable<object> MethodsForProvider(IHasCustomAttribute provider, MethodDef? ownerMethod) {
			if (!HasNamedArgument(provider, declaringKey, memberName, isField, memberType))
				yield break;
			if (ownerMethod is not null)
				yield return ownerMethod;
			else if (provider is TypeDef td)
				yield return td;
			else if (provider is FieldDef fd)
				yield return fd;
			else if (provider is PropertyDef pd)
				yield return pd;
			else if (provider is EventDef ed)
				yield return ed;
		}

		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var owner in MethodsForProvider(type, null))
				yield return owner;
			foreach (var field in type.Fields) {
				foreach (var owner in MethodsForProvider(field, null))
					yield return owner;
			}
			foreach (var prop in type.Properties) {
				foreach (var owner in MethodsForProvider(prop, null))
					yield return owner;
			}
			foreach (var evt in type.Events) {
				foreach (var owner in MethodsForProvider(evt, null))
					yield return owner;
			}
			foreach (var method in type.Methods) {
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var owner in MethodsForProvider(method, method))
					yield return owner;
				if (method.HasParamDefs) {
					foreach (var param in method.ParamDefs) {
						if (HasNamedArgument(param, declaringKey, memberName, isField, memberType))
							yield return method;
					}
				}
				foreach (var gp in method.GenericParameters) {
					if (HasNamedArgument(gp, declaringKey, memberName, isField, memberType))
						yield return method;
				}
			}
			foreach (var gp in type.GenericParameters) {
				if (HasNamedArgument(gp, declaringKey, memberName, isField, memberType))
					yield return type;
			}
		}
		if (index.GetAssembly(declaringType.Module) is { } local) {
			var module = local.Module;
			if (HasNamedArgument(module, declaringKey, memberName, isField, memberType))
				yield return module;
			if (module.Assembly is { } asm && HasNamedArgument(asm, declaringKey, memberName, isField, memberType))
				yield return asm;
		}
	}

	private static bool HasNamedArgument(
		IHasCustomAttribute provider,
		string declaringKey,
		string memberName,
		bool isField,
		TypeSig? memberType)
	{
		try {
			foreach (var ca in provider.CustomAttributes) {
				if (ca.AttributeType is null)
					continue;
				if (AnalysisWorkspaceIndex.NormalizeTypeName(AnalysisWorkspaceIndex.GetTypeName(ca.AttributeType)) != declaringKey)
					continue;
				foreach (var named in ca.NamedArguments) {
					if (named.IsField != isField)
						continue;
					if (!string.Equals(named.Name?.String, memberName, StringComparison.Ordinal))
						continue;
					if (memberType is not null && !new SigComparer().Equals(named.Type, memberType))
						continue;
					return true;
				}
			}
		}
		catch {
			// Ignore malformed attributes.
		}
		return false;
	}

	// -----------------------------------------------------------------
	// Type collectors
	// -----------------------------------------------------------------

	private sealed class TypeUsageScanResult
	{
		public List<AnalysisItem> ReferencedBy { get; } = new();
		public List<AnalysisItem> UsedBy { get; } = new();
		public List<AnalysisItem> Instantiations { get; } = new();
	}

	private static TypeUsageScanResult CollectTypeUsages(
		AnalysisWorkspaceIndex index,
		TypeDef target,
		CancellationToken cancellationToken)
	{
		var result = new TypeUsageScanResult();
		var targetKey = AnalysisWorkspaceIndex.NormalizeTypeName(target.FullName);
		if (targetKey.Length == 0)
			return result;

		bool isSystemObject = target.FullName == "System.Object";
		bool instantiationsApplicable = target.IsClass && !target.IsAbstract && !target.IsEnum;
		bool isEnumTarget = target.IsEnum;
		var matcher = new TypeReferenceMatcher(targetKey);
		var referencedSeen = new HashSet<(LoadedAssembly, int)>();
		var usedSeen = new HashSet<string>(StringComparer.Ordinal);
		var instantiatedSeen = new HashSet<(LoadedAssembly, int)>();

		void AddUsed(string key, Func<AnalysisItem> factory)
		{
			if (result.UsedBy.Count >= 500 || !usedSeen.Add(key))
				return;
			result.UsedBy.Add(factory());
		}

		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			bool sameType = AnalysisTypeHierarchy.SameDef(type, target);
			bool skipUsedType = sameType;

			if (!skipUsedType && !(isEnumTarget && sameType)) {
				bool typeUsed = TypeRefMatches(type.DeclaringType, target) ||
					TypeRefMatches(type.BaseType, target) ||
					type.Interfaces.Any(i => TypeRefMatches(i.Interface, target)) ||
					AnalysisSignatureHelpers.CustomAttributesContainType(type, target);
				if (typeUsed) {
					var token = unchecked((int)type.MDToken.Raw);
					AddUsed($"T:{token:X8}", () => ItemForType(assembly, type, AnalysisItemKind.TypeReference));
				}

				foreach (var field in type.Fields) {
					cancellationToken.ThrowIfCancellationRequested();
					if (!AnalysisSignatureHelpers.FieldOperandReferencesType(field, target) &&
						!AnalysisSignatureHelpers.CustomAttributesContainType(field, target))
						continue;
					var token = unchecked((int)field.MDToken.Raw);
					AddUsed($"F:{token:X8}", () => ItemForField(assembly, field, AnalysisItemKind.FieldAccess));
				}

				foreach (var property in type.Properties) {
					cancellationToken.ThrowIfCancellationRequested();
					if (!AnalysisSignatureHelpers.CustomAttributesContainType(property, target))
						continue;
					var token = unchecked((int)property.MDToken.Raw);
					AddUsed($"P:{token:X8}", () => ItemForProperty(assembly, property, AnalysisItemKind.Member));
				}

				foreach (var evt in type.Events) {
					cancellationToken.ThrowIfCancellationRequested();
					if (!AnalysisSignatureHelpers.CustomAttributesContainType(evt, target))
						continue;
					var token = unchecked((int)evt.MDToken.Raw);
					AddUsed($"E:{token:X8}", () => ItemForEvent(assembly, evt, AnalysisItemKind.Member));
				}
			}

			foreach (var method in type.Methods) {
				cancellationToken.ThrowIfCancellationRequested();
				bool isCtorOfTargetHierarchy = string.Equals(method.Name?.String, ".ctor", StringComparison.Ordinal) &&
					(isSystemObject || sameType || AnalysisTypeHierarchy.IsBaseType(target, type, false));
				bool canInstantiate = instantiationsApplicable && !isCtorOfTargetHierarchy;
				if (skipUsedType && !canInstantiate)
					continue;

				bool methodUsedBy = false;
				if (!skipUsedType) {
					methodUsedBy = AnalysisSignatureHelpers.TypeRefMatches(method.DeclaringType, target) ||
						AnalysisSignatureHelpers.MethodBaseSigContains(method.MethodSig, target) ||
						AnalysisSignatureHelpers.CustomAttributesContainType(method, target);
					if (!methodUsedBy && method.HasParamDefs) {
						foreach (var pd in method.ParamDefs) {
							if (AnalysisSignatureHelpers.CustomAttributesContainType(pd, target)) {
								methodUsedBy = true;
								break;
							}
						}
					}
					if (!methodUsedBy) {
						foreach (var gp in method.GenericParameters) {
							if (AnalysisSignatureHelpers.CustomAttributesContainType(gp, target)) {
								methodUsedBy = true;
								break;
							}
						}
					}
				}

				bool bodyRefsTarget = false;
				bool bodyUsesTarget = false;
				bool instantiatesTarget = false;
				var body = TryGetBody(method);
				if (body is not null) {
					if (!skipUsedType) {
						if (!bodyUsesTarget) {
							foreach (var local in body.Variables) {
								if (AnalysisSignatureHelpers.TypeSigContains(local.Type, target)) {
									bodyUsesTarget = true;
									break;
								}
							}
						}
						if (!bodyUsesTarget) {
							foreach (var eh in body.ExceptionHandlers) {
								if (eh.CatchType is not null && AnalysisSignatureHelpers.TypeRefMatches(eh.CatchType, target)) {
									bodyUsesTarget = true;
									break;
								}
							}
						}
					}

					var counter = 0;
					try {
						foreach (var instruction in body.Instructions) {
							if ((++counter & 0x3FF) == 0)
								cancellationToken.ThrowIfCancellationRequested();
							if (!skipUsedType) {
								if (!bodyRefsTarget && matcher.OperandMatches(instruction.Operand))
									bodyRefsTarget = true;
								if (!bodyUsesTarget && InstructionOperandUsesType(instruction.Operand, target, index))
									bodyUsesTarget = true;
							}
							if (canInstantiate && !instantiatesTarget && instruction.Operand is IMethod cm &&
								string.Equals(cm.Name?.String, ".ctor", StringComparison.Ordinal) &&
								MethodDeclaringTypeMatches(cm, target)) {
								instantiatesTarget = true;
							}
						}
					}
					catch (OperationCanceledException) {
						throw;
					}
					catch {
						// Malformed bodies are skipped for the remaining instruction checks.
					}
				}

				if (!skipUsedType && (methodUsedBy || bodyUsesTarget)) {
					var token = unchecked((int)method.MDToken.Raw);
					if (TryFindAccessorOwner(method, out var prop, out var evt)) {
						if (prop is not null) {
							var pToken = unchecked((int)prop.MDToken.Raw);
							AddUsed($"P:{pToken:X8}", () => ItemForProperty(assembly, prop, AnalysisItemKind.Member));
						}
						else if (evt is not null) {
							var eToken = unchecked((int)evt.MDToken.Raw);
							AddUsed($"E:{eToken:X8}", () => ItemForEvent(assembly, evt, AnalysisItemKind.Member));
						}
					}
					else {
						AddUsed($"M:{token:X8}", () => ItemForMethod(assembly, method, AnalysisItemKind.Callee));
					}
				}

				if (!skipUsedType && bodyRefsTarget && result.ReferencedBy.Count < MaxTypeReferencedBy) {
					var token = unchecked((int)method.MDToken.Raw);
					if (referencedSeen.Add((assembly, token))) {
						result.ReferencedBy.Add(new AnalysisItem(
							AnalysisItemKind.TypeReference,
							assembly,
							token,
							FormatMethodTitle(method),
							$"in {assembly.Name}",
							true));
					}
				}

				if (canInstantiate && instantiatesTarget) {
					var token = unchecked((int)method.MDToken.Raw);
					if (instantiatedSeen.Add((assembly, token)))
						result.Instantiations.Add(ItemForMethod(assembly, method, AnalysisItemKind.Caller));
				}
			}
		}
		return result;
	}

	private static bool TryFindAccessorOwner(MethodDef method, out PropertyDef? property, out EventDef? evt)
	{
		property = null;
		evt = null;
		var declaring = method.DeclaringType;
		if (declaring is null)
			return false;
		foreach (var p in declaring.Properties) {
			if (ReferenceEquals(p.GetMethod, method) || ReferenceEquals(p.SetMethod, method) ||
				p.OtherMethods.Any(m => ReferenceEquals(m, method))) {
				property = p;
				return true;
			}
		}
		foreach (var e in declaring.Events) {
			if (ReferenceEquals(e.AddMethod, method) || ReferenceEquals(e.RemoveMethod, method) ||
				ReferenceEquals(e.InvokeMethod, method) || e.OtherMethods.Any(m => ReferenceEquals(m, method))) {
				evt = e;
				return true;
			}
		}
		return false;
	}

	private static bool InstructionOperandUsesType(object? operand, TypeDef target, AnalysisWorkspaceIndex index)
	{
		switch (operand) {
			case TypeSpec typeSpec:
				return AnalysisSignatureHelpers.TypeSigContains(typeSpec.TypeSig, target);
			case ITypeDefOrRef typeDefOrRef:
				return TypeRefMatches(typeDefOrRef, target);
			case MethodSpec methodSpec:
				return MethodOperandUsesType(methodSpec, target, index);
			case MethodDef methodDef:
				return TypeRefMatches(methodDef.DeclaringType, target) ||
					AnalysisSignatureHelpers.MethodBaseSigContains(methodDef.MethodSig, target);
			case FieldDef fieldDef:
				return TypeRefMatches(fieldDef.DeclaringType, target) ||
					AnalysisSignatureHelpers.TypeSigContains(fieldDef.FieldType, target);
			case MemberRef memberRef:
				if (memberRef.MethodSig is not null)
					return TypeRefMatches(memberRef.DeclaringType, target) ||
						AnalysisSignatureHelpers.MethodBaseSigContains(memberRef.MethodSig, target);
				if (memberRef.FieldSig is not null)
					return TypeRefMatches(memberRef.DeclaringType, target) ||
						AnalysisSignatureHelpers.TypeSigContains(memberRef.FieldSig.Type, target);
				return TypeRefMatches(memberRef.DeclaringType, target);
			case IMethod method:
				return TypeRefMatches(method.DeclaringType, target) ||
					AnalysisSignatureHelpers.MethodBaseSigContains(method.MethodSig, target);
			case IField field:
				return TypeRefMatches(field.DeclaringType, target) ||
					AnalysisSignatureHelpers.TypeSigContains(field.FieldSig?.Type, target);
		}
		return false;
	}

	private static bool MethodOperandUsesType(MethodSpec ms, TypeDef target, AnalysisWorkspaceIndex index)
	{
		if (ms.Instantiation is GenericInstMethodSig gims) {
			foreach (var arg in gims.GenericArguments) {
				if (AnalysisSignatureHelpers.TypeSigContains(arg, target))
					return true;
			}
		}
		return InstructionOperandUsesType(ms.Method, target, index);
	}

	private static bool MethodDeclaringTypeMatches(IMethod method, TypeDef target)
	{
		if (method is MethodSpec ms)
			return MethodDeclaringTypeMatches(ms.Method, target);
		var declaring = method.DeclaringType;
		if (declaring is null)
			return false;
		var name = AnalysisWorkspaceIndex.GetTypeName(declaring);
		return AnalysisWorkspaceIndex.NormalizeTypeName(name) ==
			AnalysisWorkspaceIndex.NormalizeTypeName(target.FullName);
	}

	private static bool TypeRefMatches(ITypeDefOrRef? typeRef, TypeDef target)
	{
		if (typeRef is null)
			return false;
		if (typeRef is TypeSpec ts)
			return AnalysisSignatureHelpers.TypeSigContains(ts.TypeSig, target);
		if (typeRef is TypeDef td)
			return AnalysisTypeHierarchy.SameDef(td, target);
		return AnalysisWorkspaceIndex.NormalizeTypeName(AnalysisWorkspaceIndex.GetTypeName(typeRef)) ==
			AnalysisWorkspaceIndex.NormalizeTypeName(target.FullName);
	}

	private static List<AnalysisItem> CollectTypeExposedBy(
		AnalysisWorkspaceIndex index,
		TypeDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if (target.IsEnum && AnalysisTypeHierarchy.SameDef(type, target))
				continue;

			foreach (var field in type.Fields) {
				if (field.IsPrivate)
					continue;
				if (!AnalysisSignatureHelpers.TypeSigContains(field.FieldType, target))
					continue;
				items.Add(ItemForField(assembly, field, AnalysisItemKind.FieldAccess));
			}

			foreach (var property in type.Properties) {
				if (PropertyIsPrivate(property))
					continue;
				if (!AnalysisSignatureHelpers.MethodBaseSigContains(property.PropertySig, target))
					continue;
				items.Add(ItemForProperty(assembly, property, AnalysisItemKind.Member));
			}

			foreach (var evt in type.Events) {
				if (EventIsPrivate(evt))
					continue;
				if (!AnalysisSignatureHelpers.TypeSigContains(evt.EventType?.ToTypeSig(), target))
					continue;
				items.Add(ItemForEvent(assembly, evt, AnalysisItemKind.Member));
			}

			foreach (var method in type.Methods) {
				if (!MethodIsPublicForExposure(method, index))
					continue;
				if (method.SemanticsAttributes != dnlib.DotNet.MethodSemanticsAttributes.None)
					continue;
				if (!AnalysisSignatureHelpers.MethodBaseSigContains(method.MethodSig, target))
					continue;
				items.Add(ItemForMethod(assembly, method, AnalysisItemKind.Callee));
			}
		}
		return items;
	}

	private static bool PropertyIsPrivate(PropertyDef property)
	{
		bool getterPublic = property.GetMethod is not null && !property.GetMethod.IsPrivate;
		bool setterPublic = property.SetMethod is not null && !property.SetMethod.IsPrivate;
		return !(getterPublic || setterPublic);
	}

	private static bool EventIsPrivate(EventDef evt)
	{
		bool addPublic = evt.AddMethod is not null && !evt.AddMethod.IsPrivate;
		bool removePublic = evt.RemoveMethod is not null && !evt.RemoveMethod.IsPrivate;
		bool invokePublic = evt.InvokeMethod is not null && !evt.InvokeMethod.IsPrivate;
		return !(addPublic || removePublic || invokePublic);
	}

	private static bool MethodIsPublicForExposure(MethodDef method, AnalysisWorkspaceIndex index)
	{
		if (method.IsPrivate) {
			if (!method.HasOverrides)
				return false;
			var decl = method.Overrides[0].MethodDeclaration;
			var resolved = decl is IMethod m ? ResolveMethodDef(m, index) : null;
			var declType = resolved?.DeclaringType ?? decl.DeclaringType?.ResolveTypeDef();
			if (declType is not null && !declType.IsInterface)
				return false;
			if (declType is null) {
				var name = AnalysisWorkspaceIndex.NormalizeTypeName(
					AnalysisWorkspaceIndex.GetTypeName(decl.DeclaringType));
				if (name.Length > 0 && name != "System.Object")
					return false;
			}
		}
		return true;
	}

	private static List<AnalysisItem> CollectExtensionMethods(
		AnalysisWorkspaceIndex index,
		TypeDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		var targetName = AnalysisWorkspaceIndex.NormalizeTypeName(target.FullName);
		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if (!HasAttributeNamed(type, "System.Runtime.CompilerServices.ExtensionAttribute"))
				continue;
			foreach (var method in type.Methods) {
				cancellationToken.ThrowIfCancellationRequested();
				if (!method.IsStatic || !HasAttributeNamed(method, "System.Runtime.CompilerServices.ExtensionAttribute"))
					continue;
				var parameters = method.Parameters;
				int skip = parameters.Count > 0 && parameters[0].IsHiddenThisParameter ? 1 : 0;
				if (parameters.Count <= skip)
					continue;
				var paramType = parameters[skip].Type;
				if (paramType is null)
					continue;
				if (BaseTypeNameOfSig(paramType) != targetName)
					continue;
				items.Add(ItemForMethod(assembly, method, AnalysisItemKind.Callee));
			}
		}
		return items;
	}

	private static string BaseTypeNameOfSig(TypeSig sig)
	{
		var current = sig.RemovePinnedAndModifiers();
		for (int i = 0; i < 16 && current is not null; i++) {
			switch (current) {
				case ByRefSig byRef:
					current = byRef.Next;
					continue;
				case PtrSig ptr:
					current = ptr.Next;
					continue;
				case SZArraySig szArray:
					current = szArray.Next;
					continue;
				case ArraySig array:
					current = array.Next;
					continue;
				case GenericInstSig genericInst:
					return genericInst.GenericType is not null
						? AnalysisWorkspaceIndex.NormalizeTypeName(genericInst.GenericType.FullName)
						: "";
				case TypeDefOrRefSig tdr:
					return AnalysisWorkspaceIndex.NormalizeTypeName(tdr.FullName);
			}
			if (current.IsGenericParameter || current.IsFunctionPointer)
				return "";
			return AnalysisWorkspaceIndex.NormalizeTypeName(current.FullName);
		}
		return "";
	}

	private static bool HasAttributeNamed(IHasCustomAttribute provider, string fullName)
	{
		try {
			foreach (var ca in provider.CustomAttributes) {
				if (string.Equals(ca.AttributeType?.FullName, fullName, StringComparison.Ordinal))
					return true;
			}
		}
		catch {
			// Ignore malformed attributes.
		}
		return false;
	}

	private static bool IsAttributeType(TypeDef type)
	{
		var current = type;
		int guard = 0;
		while (current is not null && guard++ < 64) {
			var baseRef = current.BaseType;
			if (baseRef is null)
				return false;
			if (string.Equals(baseRef.FullName, "System.Attribute", StringComparison.Ordinal))
				return true;
			var resolved = baseRef.ResolveTypeDef();
			if (resolved is null)
				return false;
			if (resolved.FullName == "System.Attribute")
				return true;
			current = resolved;
		}
		return false;
	}

	private static List<AnalysisItem> CollectAttributeAppliedTo(
		AnalysisWorkspaceIndex index,
		TypeDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		var usage = GetAttributeUsage(target);

		foreach (var (assembly, module) in GetModuleEntries(index)) {
			cancellationToken.ThrowIfCancellationRequested();
			if ((usage & AttributeTargets.Assembly) != 0 && module.Assembly is { } asm &&
				AnalysisSignatureHelpers.CustomAttributesContainType(asm, target)) {
				items.Add(new AnalysisItem(
					AnalysisItemKind.Other,
					assembly,
					0,
					asm.Name?.String ?? assembly.Name,
					"assembly",
					false));
			}
			if ((usage & AttributeTargets.Module) != 0 &&
				AnalysisSignatureHelpers.CustomAttributesContainType(module, target)) {
				items.Add(new AnalysisItem(
					AnalysisItemKind.Other,
					assembly,
					0,
					module.Name?.String ?? assembly.Name,
					"module",
					false));
			}
		}

		const AttributeTargets typeTargets = AttributeTargets.Class | AttributeTargets.Struct |
			AttributeTargets.Enum | AttributeTargets.Interface | AttributeTargets.Delegate;
		const AttributeTargets memberTargets = AttributeTargets.Field | AttributeTargets.Property |
			AttributeTargets.Event | AttributeTargets.Method | AttributeTargets.Constructor |
			AttributeTargets.ReturnValue | AttributeTargets.Parameter | AttributeTargets.GenericParameter;

		if ((usage & (typeTargets | memberTargets)) == 0)
			return items;

		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if ((usage & typeTargets) != 0 && TypeMatchesAttributeTargetType(type, usage) &&
				AnalysisSignatureHelpers.CustomAttributesContainType(type, target)) {
				items.Add(ItemForType(assembly, type, AnalysisItemKind.TypeReference));
			}

			if ((usage & AttributeTargets.GenericParameter) != 0) {
				foreach (var gp in type.GenericParameters) {
					if (AnalysisSignatureHelpers.CustomAttributesContainType(gp, target)) {
						items.Add(ItemForType(assembly, type, AnalysisItemKind.TypeReference));
						break;
					}
				}
			}

			if ((usage & AttributeTargets.Field) != 0) {
				foreach (var field in type.Fields) {
					if (AnalysisSignatureHelpers.CustomAttributesContainType(field, target))
						items.Add(ItemForField(assembly, field, AnalysisItemKind.FieldAccess));
				}
			}

			if ((usage & AttributeTargets.Property) != 0) {
				foreach (var property in type.Properties) {
					if (AnalysisSignatureHelpers.CustomAttributesContainType(property, target))
						items.Add(ItemForProperty(assembly, property, AnalysisItemKind.Member));
				}
			}

			if ((usage & AttributeTargets.Event) != 0) {
				foreach (var evt in type.Events) {
					if (AnalysisSignatureHelpers.CustomAttributesContainType(evt, target))
						items.Add(ItemForEvent(assembly, evt, AnalysisItemKind.Member));
				}
			}

			if ((usage & (AttributeTargets.Method | AttributeTargets.Constructor | AttributeTargets.ReturnValue |
				AttributeTargets.Parameter | AttributeTargets.GenericParameter)) != 0) {
				foreach (var method in type.Methods) {
					cancellationToken.ThrowIfCancellationRequested();
					bool found = false;
					if (method.IsConstructor) {
						if ((usage & AttributeTargets.Constructor) != 0 &&
							AnalysisSignatureHelpers.CustomAttributesContainType(method, target))
							found = true;
					}
					else if ((usage & AttributeTargets.Method) != 0 &&
						AnalysisSignatureHelpers.CustomAttributesContainType(method, target)) {
						found = true;
					}

					if (!found && (usage & AttributeTargets.ReturnValue) != 0 &&
						method.Parameters.ReturnParameter?.ParamDef is { } returnParam &&
						AnalysisSignatureHelpers.CustomAttributesContainType(returnParam, target)) {
						found = true;
					}

					if (!found && (usage & AttributeTargets.Parameter) != 0) {
						foreach (var parameter in method.Parameters) {
							if (parameter.IsHiddenThisParameter)
								continue;
							if (parameter.ParamDef is not null &&
								AnalysisSignatureHelpers.CustomAttributesContainType(parameter.ParamDef, target)) {
								found = true;
								break;
							}
						}
					}

					if (!found && (usage & AttributeTargets.GenericParameter) != 0) {
						foreach (var gp in method.GenericParameters) {
							if (AnalysisSignatureHelpers.CustomAttributesContainType(gp, target)) {
								found = true;
								break;
							}
						}
					}

					if (found)
						items.Add(ItemForMethod(assembly, method, AnalysisItemKind.Callee));
				}
			}
		}
		return items;
	}

	private static IEnumerable<(LoadedAssembly Assembly, ModuleDef Module)> GetModuleEntries(AnalysisWorkspaceIndex index)
	{
		var seen = new HashSet<ModuleDef>(ReferenceEqualityComparer.Instance);
		foreach (var (assembly, _) in index.AllTypes) {
			if (seen.Add(assembly.Module))
				yield return (assembly, assembly.Module);
		}
		foreach (var module in index.Modules) {
			if (seen.Add(module)) {
				if (index.GetAssembly(module) is { } assembly)
					yield return (assembly, module);
			}
		}
	}

	private static bool TypeMatchesAttributeTargetType(TypeDef type, AttributeTargets usage)
	{
		if (type.IsInterface)
			return (usage & AttributeTargets.Interface) != 0;
		if (type.IsEnum)
			return (usage & AttributeTargets.Enum) != 0;
		if (type.IsDelegate)
			return (usage & AttributeTargets.Delegate) != 0 || (usage & AttributeTargets.Class) != 0;
		if (type.IsValueType)
			return (usage & AttributeTargets.Struct) != 0;
		return (usage & AttributeTargets.Class) != 0;
	}

	private static AttributeTargets GetAttributeUsage(TypeDef attributeType)
	{
		try {
			foreach (var ca in attributeType.CustomAttributes) {
				if (!string.Equals(ca.AttributeType?.FullName, "System.AttributeUsageAttribute", StringComparison.Ordinal))
					continue;
				if (ca.ConstructorArguments.Count > 0) {
					var value = ca.ConstructorArguments[0].Value;
					if (value is int i)
						return (AttributeTargets)i;
					if (value is uint ui)
						return (AttributeTargets)ui;
					if (value is short s)
						return (AttributeTargets)s;
					if (value is ushort us)
						return (AttributeTargets)us;
				}
			}
		}
		catch {
			// Fall through to All.
		}
		return AttributeTargets.All;
	}

	// -----------------------------------------------------------------
	// Property / event collectors
	// -----------------------------------------------------------------

	private static MethodDef? GetVirtualAccessor(MethodDef? accessor) =>
		accessor is not null && (accessor.IsVirtual || accessor.IsAbstract) ? accessor : null;

	private static PropertyDef? FindPropertyForMethod(MethodDef? method)
	{
		if (method?.DeclaringType is null)
			return null;
		foreach (var property in method.DeclaringType.Properties) {
			if (ReferenceEquals(property.GetMethod, method) || ReferenceEquals(property.SetMethod, method) ||
				property.OtherMethods.Any(m => ReferenceEquals(m, method)))
				return property;
		}
		return null;
	}

	private static EventDef? FindEventForMethod(MethodDef? method)
	{
		if (method?.DeclaringType is null)
			return null;
		foreach (var evt in method.DeclaringType.Events) {
			if (ReferenceEquals(evt.AddMethod, method) || ReferenceEquals(evt.RemoveMethod, method) ||
				ReferenceEquals(evt.InvokeMethod, method) || evt.OtherMethods.Any(m => ReferenceEquals(m, method)))
				return evt;
		}
		return null;
	}

	private static List<AnalysisItem> CollectPropertyOverrides(
		PropertyDef target,
		LoadedAssembly assembly,
		AnalysisWorkspaceIndex index)
	{
		var items = new List<AnalysisItem>();
		var seen = new HashSet<int>();
		var analyzedAccessor = GetVirtualAccessor(target.GetMethod) ?? GetVirtualAccessor(target.SetMethod);
		if (analyzedAccessor is not null) {
			bool matched = false;
			try {
				foreach (var ov in analyzedAccessor.Overrides) {
					if (ov.MethodDeclaration is not IMethod decl)
						continue;
					var method = ResolveMethodDef(decl, index);
					if (method is null || !(method.IsVirtual || method.IsAbstract))
						continue;
					var property = FindPropertyForMethod(method);
					if (property is null)
						continue;
					matched = true;
					var token = unchecked((int)property.MDToken.Raw);
					if (seen.Add(token))
						items.Add(ItemForProperty(AssemblyOf(property.DeclaringType, assembly, index), property, AnalysisItemKind.Member));
				}
			}
			catch {
				matched = false;
			}
			if (matched)
				return items;
		}

		if (target.DeclaringType is not null) {
			foreach (var property in AnalysisTypeHierarchy.FindBaseProperties(target, target.DeclaringType)) {
				var anyAccessor = GetVirtualAccessor(property.GetMethod) ?? GetVirtualAccessor(property.SetMethod);
				if (anyAccessor is null || !(anyAccessor.IsVirtual || anyAccessor.IsAbstract))
					continue;
				var token = unchecked((int)property.MDToken.Raw);
				if (seen.Add(token))
					items.Add(ItemForProperty(AssemblyOf(property.DeclaringType, assembly, index), property, AnalysisItemKind.Member));
				break;
			}
		}
		return items;
	}

	private static List<AnalysisItem> CollectDerivedPropertyOverrides(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		PropertyDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		if (target.DeclaringType is null)
			return items;
		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if (AnalysisTypeHierarchy.SameDef(type, target.DeclaringType))
				continue;
			if (!AnalysisTypeHierarchy.IsBaseType(target.DeclaringType, type, false))
				continue;
			foreach (var property in type.Properties) {
				if (!AnalysisTypeHierarchy.IsBaseProperty(target, property))
					continue;
				var anyAccessor = property.GetMethod ?? property.SetMethod;
				if (anyAccessor is null)
					continue;
				var hidesParent = !anyAccessor.IsVirtual ^ anyAccessor.IsNewSlot;
				items.Add(ItemForProperty(
					AssemblyOf(property.DeclaringType, assembly, index),
					property,
					AnalysisItemKind.Member,
					hidesParent ? "(hides parent) " : null));
			}
		}
		return items;
	}

	private static List<AnalysisItem> CollectInterfacePropertyImplementations(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		PropertyDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		if (target.DeclaringType is null)
			return items;
		bool isGetter = target.GetMethod is not null;
		var analyzedMethod = target.GetMethod ?? target.SetMethod;
		if (analyzedMethod is null)
			return items;

		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if (type.IsInterface)
				continue;
			var implementedInterfaceRef = AnalysisTypeHierarchy.FindImplementedInterface(type, target.DeclaringType);
			if (implementedInterfaceRef is null)
				continue;

			bool added = false;
			foreach (var property in type.Properties) {
				if (!(property.Name?.String ?? "").EndsWith(target.Name?.String ?? "", StringComparison.Ordinal))
					continue;
				var accessor = isGetter ? property.GetMethod : property.SetMethod;
				if (accessor is null || (!accessor.IsVirtual && !accessor.IsStatic) || accessor.IsAbstract)
					continue;
				if (MethodHasOverrideOf(accessor, analyzedMethod, index)) {
					items.Add(ItemForProperty(AssemblyOf(property.DeclaringType, assembly, index), property, AnalysisItemKind.Member));
					added = true;
					break;
				}
			}
			if (added)
				continue;

			foreach (var property in type.Properties) {
				if (!string.Equals(property.Name?.String, target.Name?.String, StringComparison.Ordinal))
					continue;
				var accessor = isGetter ? property.GetMethod : property.SetMethod;
				if (accessor is null || (!accessor.IsVirtual && !accessor.IsStatic) || accessor.IsAbstract)
					continue;
				if (AnalysisTypeHierarchy.MatchInterfaceMethod(accessor, analyzedMethod, implementedInterfaceRef)) {
					items.Add(ItemForProperty(AssemblyOf(property.DeclaringType, assembly, index), property, AnalysisItemKind.Member));
					break;
				}
			}
		}
		return items;
	}

	private static List<AnalysisItem> CollectEventOverrides(
		EventDef target,
		LoadedAssembly assembly,
		AnalysisWorkspaceIndex index)
	{
		var items = new List<AnalysisItem>();
		var seen = new HashSet<int>();
		var analyzedAccessor = GetVirtualAccessor(target.AddMethod) ??
			GetVirtualAccessor(target.RemoveMethod) ??
			GetVirtualAccessor(target.InvokeMethod);
		if (analyzedAccessor is not null) {
			bool matched = false;
			try {
				foreach (var ov in analyzedAccessor.Overrides) {
					if (ov.MethodDeclaration is not IMethod decl)
						continue;
					var method = ResolveMethodDef(decl, index);
					if (method is null || !(method.IsVirtual || method.IsAbstract))
						continue;
					var evt = FindEventForMethod(method);
					if (evt is null)
						continue;
					matched = true;
					var token = unchecked((int)evt.MDToken.Raw);
					if (seen.Add(token))
						items.Add(ItemForEvent(AssemblyOf(evt.DeclaringType, assembly, index), evt, AnalysisItemKind.Member));
				}
			}
			catch {
				matched = false;
			}
			if (matched)
				return items;
		}

		if (target.DeclaringType is not null) {
			foreach (var evt in AnalysisTypeHierarchy.FindBaseEvents(target, target.DeclaringType)) {
				var anyAccessor = GetVirtualAccessor(evt.AddMethod) ??
					GetVirtualAccessor(evt.RemoveMethod) ??
					GetVirtualAccessor(evt.InvokeMethod);
				if (anyAccessor is null || !(anyAccessor.IsVirtual || anyAccessor.IsAbstract))
					continue;
				var token = unchecked((int)evt.MDToken.Raw);
				if (seen.Add(token))
					items.Add(ItemForEvent(AssemblyOf(evt.DeclaringType, assembly, index), evt, AnalysisItemKind.Member));
				break;
			}
		}
		return items;
	}

	private static List<AnalysisItem> CollectDerivedEventOverrides(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		EventDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		if (target.DeclaringType is null)
			return items;
		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if (AnalysisTypeHierarchy.SameDef(type, target.DeclaringType))
				continue;
			if (!AnalysisTypeHierarchy.IsBaseType(target.DeclaringType, type, false))
				continue;
			foreach (var evt in type.Events) {
				if (!AnalysisTypeHierarchy.IsBaseEvent(target, evt))
					continue;
				var anyAccessor = evt.AddMethod ?? evt.RemoveMethod ?? evt.InvokeMethod;
				if (anyAccessor is null)
					continue;
				var hidesParent = !anyAccessor.IsVirtual ^ anyAccessor.IsNewSlot;
				items.Add(ItemForEvent(
					AssemblyOf(evt.DeclaringType, assembly, index),
					evt,
					AnalysisItemKind.Member,
					hidesParent ? "(hides parent) " : null));
			}
		}
		return items;
	}

	private static List<AnalysisItem> CollectInterfaceEventImplementations(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		EventDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		if (target.DeclaringType is null)
			return items;

		MethodDef? analyzedMethod;
		int accessorKind; // 0 add, 1 remove, 2 invoke
		if (target.AddMethod is not null) {
			analyzedMethod = target.AddMethod;
			accessorKind = 0;
		}
		else if (target.RemoveMethod is not null) {
			analyzedMethod = target.RemoveMethod;
			accessorKind = 1;
		}
		else {
			analyzedMethod = target.InvokeMethod;
			accessorKind = 2;
		}
		if (analyzedMethod is null)
			return items;

		MethodDef? GetAccessor(EventDef evt) => accessorKind switch
		{
			0 => evt.AddMethod,
			1 => evt.RemoveMethod,
			_ => evt.InvokeMethod,
		};

		foreach (var (assembly, type) in index.AllTypes) {
			cancellationToken.ThrowIfCancellationRequested();
			if (type.IsInterface)
				continue;
			var implementedInterfaceRef = AnalysisTypeHierarchy.FindImplementedInterface(type, target.DeclaringType);
			if (implementedInterfaceRef is null)
				continue;

			bool added = false;
			foreach (var evt in type.Events) {
				if (!(evt.Name?.String ?? "").EndsWith(target.Name?.String ?? "", StringComparison.Ordinal))
					continue;
				var accessor = GetAccessor(evt);
				if (accessor is null || (!accessor.IsVirtual && !accessor.IsStatic) || accessor.IsAbstract)
					continue;
				if (MethodHasOverrideOf(accessor, analyzedMethod, index)) {
					items.Add(ItemForEvent(AssemblyOf(evt.DeclaringType, assembly, index), evt, AnalysisItemKind.Member));
					added = true;
					break;
				}
			}
			if (added)
				continue;

			foreach (var evt in type.Events) {
				if (!string.Equals(evt.Name?.String, target.Name?.String, StringComparison.Ordinal))
					continue;
				var accessor = GetAccessor(evt);
				if (accessor is null || (!accessor.IsVirtual && !accessor.IsStatic) || accessor.IsAbstract)
					continue;
				if (AnalysisTypeHierarchy.MatchInterfaceMethod(accessor, analyzedMethod, implementedInterfaceRef)) {
					items.Add(ItemForEvent(AssemblyOf(evt.DeclaringType, assembly, index), evt, AnalysisItemKind.Member));
					break;
				}
			}
		}
		return items;
	}

	private static List<AnalysisItem> CollectEventFiredBy(
		IReadOnlyList<LoadedAssembly> assemblies,
		AnalysisWorkspaceIndex index,
		EventDef target,
		CancellationToken cancellationToken)
	{
		var items = new List<AnalysisItem>();
		var backingField = GetEventBackingField(target);
		var eventTypeDef = AnalysisTypeHierarchy.ResolveTypeDefOfSig(target.EventType?.ToTypeSig())
			?? (target.EventType as TypeDef);
		MethodDef? invokeMethod = null;
		if (eventTypeDef is not null) {
			foreach (var method in eventTypeDef.Methods) {
				if (string.Equals(method.Name?.String, "Invoke", StringComparison.Ordinal)) {
					invokeMethod = method;
					break;
				}
			}
		}
		var eventTypeKey = AnalysisWorkspaceIndex.NormalizeTypeName(AnalysisWorkspaceIndex.GetTypeName(target.EventType));

		var seen = new HashSet<(LoadedAssembly, int)>();
		foreach (var assembly in assemblies) {
			cancellationToken.ThrowIfCancellationRequested();
			foreach (var type in assembly.Module.GetTypes()) {
				cancellationToken.ThrowIfCancellationRequested();
				foreach (var method in type.Methods) {
					cancellationToken.ThrowIfCancellationRequested();
					var body = TryGetBody(method);
					if (body is null)
						continue;
					bool readBackingField = false;
					bool found = false;
					try {
						var counter = 0;
						foreach (var instruction in body.Instructions) {
							if ((++counter & 0x3FF) == 0)
								cancellationToken.ThrowIfCancellationRequested();
							var code = instruction.OpCode.Code;
							if (backingField is not null &&
								code is Code.Ldfld or Code.Ldflda or Code.Ldsfld or Code.Ldsflda or Code.Ldtoken &&
								instruction.Operand is IField fr && fr.IsField) {
								var resolved = ResolveFieldDef(fr, index);
								if (resolved is not null && AnalysisTypeHierarchy.SameDef(resolved, backingField))
									readBackingField = true;
							}
							else if (readBackingField && code is Code.Callvirt or Code.Call) {
								if (instruction.Operand is IMethod mr &&
									string.Equals(mr.Name?.String, "Invoke", StringComparison.Ordinal) &&
									MethodIsEventInvoke(mr, invokeMethod, eventTypeKey, index)) {
									found = true;
									break;
								}
							}
						}
					}
					catch (OperationCanceledException) {
						throw;
					}
					catch {
						continue;
					}
					if (!found)
						continue;
					var token = unchecked((int)method.MDToken.Raw);
					if (!seen.Add((assembly, token)))
						continue;
					items.Add(ItemForMethod(assembly, method, AnalysisItemKind.Caller));
				}
			}
		}
		return items;
	}

	private static FieldDef? GetEventBackingField(EventDef evt)
	{
		if (evt.DeclaringType is null || evt.EventType is null)
			return null;
		var fieldName = evt.Name?.String ?? "";
		var compilerGeneratedName = $"<{fieldName}>k__BackingField";
		var eventType = evt.EventType.ToTypeSig();
		foreach (var fd in evt.DeclaringType.Fields) {
			var name = fd.Name?.String ?? "";
			if (name != fieldName && name != fieldName + "Event" && name != compilerGeneratedName)
				continue;
			if (new SigComparer().Equals(fd.FieldType, eventType))
				return fd;
		}
		return null;
	}

	private static bool MethodIsEventInvoke(
		IMethod operand,
		MethodDef? invokeMethod,
		string eventTypeKey,
		AnalysisWorkspaceIndex index)
	{
		var resolved = ResolveMethodDef(operand, index);
		if (invokeMethod is not null && resolved is not null && AnalysisTypeHierarchy.SameDef(resolved, invokeMethod))
			return true;
		var declaring = operand.DeclaringType;
		if (declaring is null)
			return false;
		var declaringKey = AnalysisWorkspaceIndex.NormalizeTypeName(AnalysisWorkspaceIndex.GetTypeName(declaring));
		if (declaringKey.Length != 0 && declaringKey == eventTypeKey)
			return true;
		// For generic delegate instantiations the method may be declared on the generic type definition.
		var declaringSig = declaring.ToTypeSig().RemovePinnedAndModifiers();
		if (declaringSig is GenericInstSig gis && gis.GenericType is not null) {
			var baseKey = AnalysisWorkspaceIndex.NormalizeTypeName(gis.GenericType.FullName);
			if (baseKey.Length != 0 && baseKey == eventTypeKey)
				return true;
		}
		return false;
	}
}
