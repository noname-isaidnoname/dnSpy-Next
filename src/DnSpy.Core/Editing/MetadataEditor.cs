using System.Globalization;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;

namespace DnSpy.Core;

/// <summary>Result of a metadata editing operation.</summary>
public sealed record MetadataEditResult(
	bool Success,
	string? Error = null,
	int? Token = null,
	string? FullName = null,
	byte[]? EditedBytes = null,
	IReadOnlyList<string>? Warnings = null)
{
	public static MetadataEditResult Ok(int? token = null, string? fullName = null, byte[]? editedBytes = null, IReadOnlyList<string>? warnings = null) =>
		new(true, null, token, fullName, editedBytes, warnings);

	public static MetadataEditResult Fail(string error) => new(false, error);
}

/// <summary>
/// UI-free metadata editing service for loaded assemblies (types, methods, fields, properties,
/// events and assembly manifest). Every edit is applied to a fresh clone of the current module
/// image, serialized and validated before the live <see cref="LoadedAssembly"/> is replaced.
/// Existing tokens are preserved for create/edit/duplicate operations; delete operations use a
/// compact writer so removed rows never leave synthetic dummy types behind.
/// </summary>
public sealed partial class MetadataEditor
{
	private sealed class MetadataEditException : Exception
	{
		public MetadataEditException(string message) : base(message) { }
	}

	private delegate Func<ModuleDef, (int? Token, string? FullName)> Mutation(ModuleDef module, TypeNameParserContext ctx);

	// ---------------------------------------------------------------------
	// Snapshots (used by undo/redo)
	// ---------------------------------------------------------------------

	/// <summary>Returns the current module image: the cached in-memory image or the on-disk bytes.</summary>
	public static byte[] CaptureSnapshot(LoadedAssembly assembly) => CaptureSnapshot(assembly, null);

	/// <summary>Returns the current image of one module (manifest or additional netmodule).</summary>
	public static byte[] CaptureSnapshot(LoadedAssembly assembly, ModuleDef? module)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var target = module ?? assembly.Module;
		var inMemory = assembly.GetInMemoryModuleBytes(target);
		if (inMemory is not null)
			return inMemory;
		return File.ReadAllBytes(assembly.GetModulePath(target));
	}

	/// <summary>Restores a previously captured image and its dirty/edited flags.</summary>
	public static void RestoreSnapshot(LoadedAssembly assembly, byte[] bytes, bool hadInMemoryEdits, bool wasDirty)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(bytes);
		assembly.ReplaceEditedModule(bytes);
		if (!hadInMemoryEdits)
			assembly.ClearInMemoryEdits();
		assembly.IsDirty = wasDirty;
	}

	// ---------------------------------------------------------------------
	// Types
	// ---------------------------------------------------------------------

	public MetadataEditResult CreateType(LoadedAssembly assembly, TypeDefOptions options, int? declaringTypeToken = null, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var name = NormalizeTypeName(options.Name, options.GenericParameters.Count);
			ValidateNamespace(options.Namespace ?? "", allowEmpty: true);
			TypeDef? declaring = null;
			if (declaringTypeToken is { } dt)
			{
				declaring = FindTypeByToken(module, dt) ?? throw new MetadataEditException($"Declaring type token 0x{dt:X8} was not found.");
				if (declaring.NestedTypes.Any(t => string.Equals(t.Name?.String, name, StringComparison.Ordinal)))
					throw new MetadataEditException($"Nested type '{name}' already exists in '{GetTypePathKey(declaring)}'.");
			}
			else
			{
				var ns = options.Namespace ?? "";
				if (FindTopLevelType(module, ns, name) is not null)
					throw new MetadataEditException($"Type '{JoinNamespace(ns, name)}' already exists in this module.");
			}
			var type = new TypeDefUser(options.Namespace ?? "", name);
			if (declaring is not null)
				declaring.NestedTypes.Add(type);
			else
				module.Types.Add(type);
			module.UpdateRowId(type);
			ApplyTypeOptions(module, ctx, type, options, isNew: true);
			var key = GetTypePathKey(type);
			return md =>
			{
				var found = FindTypeByPath(md, key);
				return (found is null ? null : (int)found.MDToken.Raw, key);
			};
		}, targetModule ?? (assembly is not null && declaringTypeToken is int dtHint ? assembly.FindModuleForToken(dtHint) : null));

	/// <summary>Creates a top-level or nested type in a specific module (manifest or additional netmodule).</summary>
	public MetadataEditResult CreateType(LoadedAssembly assembly, ModuleDef targetModule, TypeDefOptions options, int? declaringTypeToken = null) =>
		CreateType(assembly, options, declaringTypeToken, targetModule);
	public MetadataEditResult EditType(LoadedAssembly assembly, ModuleDef targetModule, int typeToken, TypeDefOptions options) =>
		EditType(assembly, typeToken, options, targetModule);

	public MetadataEditResult EditMethod(LoadedAssembly assembly, ModuleDef targetModule, int methodToken, MethodDefOptions options) =>
		EditMethod(assembly, methodToken, options, targetModule);

	public MetadataEditResult EditField(LoadedAssembly assembly, ModuleDef targetModule, int fieldToken, FieldDefOptions options) =>
		EditField(assembly, fieldToken, options, targetModule);

	public MetadataEditResult EditProperty(LoadedAssembly assembly, ModuleDef targetModule, int propertyToken, PropertyDefOptions options) =>
		EditProperty(assembly, propertyToken, options, targetModule);

	public MetadataEditResult EditEvent(LoadedAssembly assembly, ModuleDef targetModule, int eventToken, EventDefOptions options) =>
		EditEvent(assembly, eventToken, options, targetModule);

	public MetadataEditResult EditType(LoadedAssembly assembly, int typeToken, TypeDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var type = FindTypeByToken(module, typeToken) ?? throw new MetadataEditException($"Type token 0x{typeToken:X8} was not found.");
			var oldKey = GetTypePathKey(type);
			var oldNs = type.Namespace?.String ?? "";
			var oldName = type.Name?.String ?? "";
			var isNested = type.DeclaringType is not null;
			var name = NormalizeTypeName(options.Name, options.GenericParameters.Count);
			var ns = isNested ? oldNs : options.Namespace ?? "";
			if (!isNested)
				ValidateNamespace(ns, allowEmpty: true);
			if (!string.Equals(oldName, name, StringComparison.Ordinal) || !string.Equals(oldNs, ns, StringComparison.Ordinal))
			{
				if (isNested)
				{
					if (type.DeclaringType!.NestedTypes.Any(t => !ReferenceEquals(t, type) && string.Equals(t.Name?.String, name, StringComparison.Ordinal)))
						throw new MetadataEditException($"Nested type '{name}' already exists in '{GetTypePathKey(type.DeclaringType)}'.");
				}
				else if (FindTopLevelType(module, ns, name) is { } existing && !ReferenceEquals(existing, type))
				{
					throw new MetadataEditException($"Type '{JoinNamespace(ns, name)}' already exists in this module.");
				}
			}
			ApplyTypeOptions(module, ctx, type, options, isNew: false);
			if (!string.Equals(oldName, type.Name?.String, StringComparison.Ordinal) ||
				!string.Equals(oldNs, type.Namespace?.String, StringComparison.Ordinal))
			{
				UpdateTypeRefsAfterRename(module, type, oldNs, oldName, oldKey);
			}
			var newKey = GetTypePathKey(type);
			return md =>
			{
				var found = FindTypeByPath(md, newKey);
				return (found is null ? null : (int)found.MDToken.Raw, newKey);
			};
		}, targetModule ?? ResolveTypeModuleOverride(assembly, typeToken, options));

	private static ModuleDef? ResolveTypeModuleOverride(LoadedAssembly? assembly, int typeToken, TypeDefOptions? options)
	{
		if (assembly is null || options is null || assembly.Modules.Count <= 1)
			return null;
		var wantedName = NormalizeTypeName(options.Name, options.GenericParameters.Count);
		var wantedNs = options.Namespace ?? "";
		foreach (var module in assembly.Modules.Skip(1))
		{
			if (LoadedAssembly.ResolveToken(module, typeToken) is TypeDef td &&
				string.Equals(td.Name?.String, wantedName, StringComparison.Ordinal) &&
				string.Equals(td.Namespace?.String ?? "", wantedNs, StringComparison.Ordinal))
				return module;
		}
		return null;
	}

	public MetadataEditResult DeleteType(LoadedAssembly assembly, int typeToken, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: false, (module, ctx) =>
		{
			var type = FindTypeByToken(module, typeToken) ?? throw new MetadataEditException($"Type token 0x{typeToken:X8} was not found.");
			if (type.IsGlobalModuleType)
				throw new MetadataEditException("The global <Module> type cannot be deleted.");
			var parentKey = type.DeclaringType is not null ? GetTypePathKey(type.DeclaringType) : null;
			if (type.DeclaringType is not null)
				type.DeclaringType.NestedTypes.Remove(type);
			else
				module.Types.Remove(type);
			return md =>
			{
				var parent = parentKey is null ? null : FindTypeByPath(md, parentKey);
				return (parent is null ? null : (int)parent.MDToken.Raw, parentKey);
			};
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(typeToken) : null));

	public MetadataEditResult DuplicateType(LoadedAssembly assembly, int typeToken, DuplicateOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var source = FindTypeByToken(module, typeToken) ?? throw new MetadataEditException($"Type token 0x{typeToken:X8} was not found.");
			var gpCount = source.GenericParameters.Count;
			var newName = NormalizeTypeName(options.Name, gpCount);
			var cloner = new TypeDefCloner();
			var clone = cloner.Clone(source, newName);
			if (source.DeclaringType is null)
			{
				var ns = options.Namespace ?? source.Namespace?.String ?? "";
				ValidateNamespace(ns, allowEmpty: true);
				clone.Namespace = ns;
				if (FindTopLevelType(module, ns, newName) is not null)
					throw new MetadataEditException($"Type '{JoinNamespace(ns, newName)}' already exists in this module.");
				module.Types.Add(clone);
			}
			else
			{
				clone.Namespace = source.Namespace;
				if (source.DeclaringType.NestedTypes.Any(t => string.Equals(t.Name?.String, newName, StringComparison.Ordinal)))
					throw new MetadataEditException($"Nested type '{newName}' already exists in '{GetTypePathKey(source.DeclaringType)}'.");
				source.DeclaringType.NestedTypes.Add(clone);
			}
			AssignRowIds(module, clone);
			var key = GetTypePathKey(clone);
			return md =>
			{
				var found = FindTypeByPath(md, key);
				return (found is null ? null : (int)found.MDToken.Raw, key);
			};
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(typeToken) : null));

	// ---------------------------------------------------------------------
	// Methods
	// ---------------------------------------------------------------------

	public MetadataEditResult CreateMethod(LoadedAssembly assembly, int declaringTypeToken, MethodDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var type = FindTypeByToken(module, declaringTypeToken) ?? throw new MetadataEditException($"Declaring type token 0x{declaringTypeToken:X8} was not found.");
			var name = ValidateMemberName(options.Name, "Method");
			var oldTokens = type.Methods.Select(m => (int)m.MDToken.Raw).ToHashSet();
			var method = new MethodDefUser(name, null, options.ImplAttributes, options.Attributes);
			type.Methods.Add(method);
			module.UpdateRowId(method);
			ApplyMethodOptions(module, ctx, type, method, options, isNew: true);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, name, oldTokens, classKind: 1);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(declaringTypeToken) : null));

	public MetadataEditResult EditMethod(LoadedAssembly assembly, int methodToken, MethodDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var (type, method) = FindMethodByToken(module, methodToken) ?? throw new MetadataEditException($"Method token 0x{methodToken:X8} was not found.");
			var oldName = method.Name?.String ?? "";
			var newName = ValidateMemberName(options.Name, "Method");
			var oldTokens = new HashSet<int> { methodToken };
			ApplyMethodOptions(module, ctx, type, method, options, isNew: false);
			if (!string.Equals(oldName, newName, StringComparison.Ordinal))
				UpdateMemberRefNames(module, type, oldName, newName, isField: false);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, newName, oldTokens, classKind: 1, preferToken: methodToken);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(methodToken) : null));

	public MetadataEditResult DeleteMethod(LoadedAssembly assembly, int methodToken, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: false, (module, ctx) =>
		{
			var (type, method) = FindMethodByToken(module, methodToken) ?? throw new MetadataEditException($"Method token 0x{methodToken:X8} was not found.");
			var typeKey = GetTypePathKey(type);
			// Remove property/event associations (baseline DeleteMethodDefCommand behavior).
			foreach (var prop in type.Properties)
			{
				while (prop.GetMethods.Remove(method)) { }
				while (prop.SetMethods.Remove(method)) { }
				while (prop.OtherMethods.Remove(method)) { }
			}
			foreach (var evt in type.Events)
			{
				if (ReferenceEquals(evt.AddMethod, method))
					evt.AddMethod = null;
				if (ReferenceEquals(evt.InvokeMethod, method))
					evt.InvokeMethod = null;
				if (ReferenceEquals(evt.RemoveMethod, method))
					evt.RemoveMethod = null;
				while (evt.OtherMethods.Remove(method)) { }
			}
			type.Methods.Remove(method);
			var refs = FindIlReferencesToMethod(module, method);
			if (refs.Count > 0)
			{
				throw new MetadataEditException(
					$"Cannot delete method '{method.FullName}': it is still referenced by {string.Join(", ", refs.Take(5))}. Remove or rewrite the referencing IL first.");
			}
			return md =>
			{
				var found = FindTypeByPath(md, typeKey);
				return (found is null ? null : (int)found.MDToken.Raw, typeKey);
			};
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(methodToken) : null));

	public MetadataEditResult DuplicateMethod(LoadedAssembly assembly, int methodToken, DuplicateOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var (type, method) = FindMethodByToken(module, methodToken) ?? throw new MetadataEditException($"Method token 0x{methodToken:X8} was not found.");
			var newName = ValidateMemberName(options.Name, "Method");
			if (type.Methods.Any(m => !ReferenceEquals(m, method) && string.Equals(m.Name?.String, newName, StringComparison.Ordinal)))
				throw new MetadataEditException($"A method named '{newName}' already exists in '{GetTypePathKey(type)}'.");
			var oldTokens = type.Methods.Select(m => ((int)m.MDToken.Raw)).ToHashSet();
			var cloner = new TypeDefCloner();
			var clone = cloner.CloneMethodRenamed(method, newName);
			type.Methods.Add(clone);
			module.UpdateRowId(clone);
			foreach (var p in clone.ParamDefs)
				if (p.Rid == 0) module.UpdateRowId(p);
			foreach (var gp in clone.GenericParameters)
				if (gp.Rid == 0) module.UpdateRowId(gp);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, newName, oldTokens, classKind: 1);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(methodToken) : null));

	// ---------------------------------------------------------------------
	// Fields
	// ---------------------------------------------------------------------

	public MetadataEditResult CreateField(LoadedAssembly assembly, int declaringTypeToken, FieldDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var type = FindTypeByToken(module, declaringTypeToken) ?? throw new MetadataEditException($"Declaring type token 0x{declaringTypeToken:X8} was not found.");
			var name = ValidateMemberName(options.Name, "Field");
			var oldTokens = type.Fields.Select(f => (int)f.MDToken.Raw).ToHashSet();
			var field = new FieldDefUser(name, null, options.Attributes);
			type.Fields.Add(field);
			module.UpdateRowId(field);
			ApplyFieldOptions(module, ctx, type, field, options);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, name, oldTokens, classKind: 2);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(declaringTypeToken) : null));

	public MetadataEditResult EditField(LoadedAssembly assembly, int fieldToken, FieldDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var (type, field) = FindFieldByToken(module, fieldToken) ?? throw new MetadataEditException($"Field token 0x{fieldToken:X8} was not found.");
			var oldName = field.Name?.String ?? "";
			var newName = ValidateMemberName(options.Name, "Field");
			ApplyFieldOptions(module, ctx, type, field, options);
			if (!string.Equals(oldName, newName, StringComparison.Ordinal))
				UpdateMemberRefNames(module, type, oldName, newName, isField: true);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, newName, new HashSet<int> { fieldToken }, classKind: 2, preferToken: fieldToken);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(fieldToken) : null));

	public MetadataEditResult DeleteField(LoadedAssembly assembly, int fieldToken, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: false, (module, ctx) =>
		{
			var (type, field) = FindFieldByToken(module, fieldToken) ?? throw new MetadataEditException($"Field token 0x{fieldToken:X8} was not found.");
			type.Fields.Remove(field);
			field.Constant = null;
			var refs = FindIlReferencesToField(module, field);
			if (refs.Count > 0)
			{
				throw new MetadataEditException(
					$"Cannot delete field '{field.FullName}': it is still referenced by {string.Join(", ", refs.Take(5))}. Remove or rewrite the referencing IL first.");
			}
			var typeKey = GetTypePathKey(type);
			return md =>
			{
				var found = FindTypeByPath(md, typeKey);
				return (found is null ? null : (int)found.MDToken.Raw, typeKey);
			};
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(fieldToken) : null));

	public MetadataEditResult DuplicateField(LoadedAssembly assembly, int fieldToken, DuplicateOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var (type, field) = FindFieldByToken(module, fieldToken) ?? throw new MetadataEditException($"Field token 0x{fieldToken:X8} was not found.");
			var newName = ValidateMemberName(options.Name, "Field");
			if (type.Fields.Any(f => !ReferenceEquals(f, field) && string.Equals(f.Name?.String, newName, StringComparison.Ordinal)))
				throw new MetadataEditException($"A field named '{newName}' already exists in '{GetTypePathKey(type)}'.");
			var oldTokens = type.Fields.Select(f => (int)f.MDToken.Raw).ToHashSet();
			var cloner = new TypeDefCloner();
			var clone = cloner.CloneField(field);
			clone.Name = newName;
			type.Fields.Add(clone);
			module.UpdateRowId(clone);
			if (clone.Constant is not null)
				module.UpdateRowId(clone.Constant);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, newName, oldTokens, classKind: 2);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(fieldToken) : null));

	// ---------------------------------------------------------------------
	// Properties
	// ---------------------------------------------------------------------

	public MetadataEditResult CreateProperty(LoadedAssembly assembly, int declaringTypeToken, PropertyDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var type = FindTypeByToken(module, declaringTypeToken) ?? throw new MetadataEditException($"Declaring type token 0x{declaringTypeToken:X8} was not found.");
			var name = ValidateMemberName(options.Name, "Property");
			var oldTokens = type.Properties.Select(p => (int)p.MDToken.Raw).ToHashSet();
			var prop = new PropertyDefUser(name);
			type.Properties.Add(prop);
			module.UpdateRowId(prop);
			ApplyPropertyOptions(module, ctx, type, prop, options, isNew: true);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, name, oldTokens, classKind: 3);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(declaringTypeToken) : null));

	public MetadataEditResult EditProperty(LoadedAssembly assembly, int propertyToken, PropertyDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var (type, prop) = FindPropertyByToken(module, propertyToken) ?? throw new MetadataEditException($"Property token 0x{propertyToken:X8} was not found.");
			var name = ValidateMemberName(options.Name, "Property");
			ApplyPropertyOptions(module, ctx, type, prop, options, isNew: false);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, name, new HashSet<int> { propertyToken }, classKind: 3, preferToken: propertyToken);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(propertyToken) : null));

	public MetadataEditResult DeleteProperty(LoadedAssembly assembly, int propertyToken, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: false, (module, ctx) =>
		{
			var (type, prop) = FindPropertyByToken(module, propertyToken) ?? throw new MetadataEditException($"Property token 0x{propertyToken:X8} was not found.");
			foreach (var m in prop.GetMethods)
				m.IsGetter = false;
			foreach (var m in prop.SetMethods)
				m.IsSetter = false;
			foreach (var m in prop.OtherMethods)
				m.IsOther = false;
			type.Properties.Remove(prop);
			var typeKey = GetTypePathKey(type);
			return md =>
			{
				var found = FindTypeByPath(md, typeKey);
				return (found is null ? null : (int)found.MDToken.Raw, typeKey);
			};
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(propertyToken) : null));

	public MetadataEditResult DuplicateProperty(LoadedAssembly assembly, int propertyToken, DuplicateOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var (type, prop) = FindPropertyByToken(module, propertyToken) ?? throw new MetadataEditException($"Property token 0x{propertyToken:X8} was not found.");
			var newName = ValidateMemberName(options.Name, "Property");
			if (type.Properties.Any(p => !ReferenceEquals(p, prop) && string.Equals(p.Name?.String, newName, StringComparison.Ordinal)))
				throw new MetadataEditException($"A property named '{newName}' already exists in '{GetTypePathKey(type)}'.");
			var oldTokens = type.Properties.Select(p => (int)p.MDToken.Raw).ToHashSet();
			var cloner = new TypeDefCloner();
			var cloneProp = cloner.CloneProperty(prop);
			cloneProp.Name = newName;
			var origGetter = prop.GetMethod;
			var origSetter = prop.SetMethod;
			cloneProp.GetMethods.Clear();
			cloneProp.SetMethods.Clear();
			cloneProp.OtherMethods.Clear();
			if (origGetter is not null)
			{
				var getter = cloner.CloneMethodRenamed(origGetter, "get_" + newName);
				type.Methods.Add(getter);
				module.UpdateRowId(getter);
				AssignChildRowIds(module, getter);
				cloneProp.GetMethods.Add(getter);
				getter.IsGetter = true;
				origGetter.IsGetter = true;
			}
			if (origSetter is not null)
			{
				var setter = cloner.CloneMethodRenamed(origSetter, "set_" + newName);
				type.Methods.Add(setter);
				module.UpdateRowId(setter);
				AssignChildRowIds(module, setter);
				cloneProp.SetMethods.Add(setter);
				setter.IsSetter = true;
				origSetter.IsSetter = true;
			}
			type.Properties.Add(cloneProp);
			module.UpdateRowId(cloneProp);
			if (cloneProp.Constant is not null)
				module.UpdateRowId(cloneProp.Constant);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, newName, oldTokens, classKind: 3);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(propertyToken) : null));

	// ---------------------------------------------------------------------
	// Events
	// ---------------------------------------------------------------------

	public MetadataEditResult CreateEvent(LoadedAssembly assembly, int declaringTypeToken, EventDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var type = FindTypeByToken(module, declaringTypeToken) ?? throw new MetadataEditException($"Declaring type token 0x{declaringTypeToken:X8} was not found.");
			var name = ValidateMemberName(options.Name, "Event");
			var oldTokens = type.Events.Select(e => (int)e.MDToken.Raw).ToHashSet();
			var evt = new EventDefUser(name, null);
			type.Events.Add(evt);
			module.UpdateRowId(evt);
			ApplyEventOptions(module, ctx, type, evt, options, isNew: true);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, name, oldTokens, classKind: 4);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(declaringTypeToken) : null));

	public MetadataEditResult EditEvent(LoadedAssembly assembly, int eventToken, EventDefOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var (type, evt) = FindEventByToken(module, eventToken) ?? throw new MetadataEditException($"Event token 0x{eventToken:X8} was not found.");
			var name = ValidateMemberName(options.Name, "Event");
			ApplyEventOptions(module, ctx, type, evt, options, isNew: false);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, name, new HashSet<int> { eventToken }, classKind: 4, preferToken: eventToken);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(eventToken) : null));

	public MetadataEditResult DeleteEvent(LoadedAssembly assembly, int eventToken, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: false, (module, ctx) =>
		{
			var (type, evt) = FindEventByToken(module, eventToken) ?? throw new MetadataEditException($"Event token 0x{eventToken:X8} was not found.");
			if (evt.AddMethod is not null)
				evt.AddMethod.IsAddOn = false;
			if (evt.RemoveMethod is not null)
				evt.RemoveMethod.IsRemoveOn = false;
			if (evt.InvokeMethod is not null)
				evt.InvokeMethod.IsFire = false;
			foreach (var m in evt.OtherMethods)
				m.IsOther = false;
			type.Events.Remove(evt);
			var typeKey = GetTypePathKey(type);
			return md =>
			{
				var found = FindTypeByPath(md, typeKey);
				return (found is null ? null : (int)found.MDToken.Raw, typeKey);
			};
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(eventToken) : null));

	public MetadataEditResult DuplicateEvent(LoadedAssembly assembly, int eventToken, DuplicateOptions options, ModuleDef? targetModule = null) =>
		ExecuteCore(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var (type, evt) = FindEventByToken(module, eventToken) ?? throw new MetadataEditException($"Event token 0x{eventToken:X8} was not found.");
			var newName = ValidateMemberName(options.Name, "Event");
			if (type.Events.Any(e => !ReferenceEquals(e, evt) && string.Equals(e.Name?.String, newName, StringComparison.Ordinal)))
				throw new MetadataEditException($"An event named '{newName}' already exists in '{GetTypePathKey(type)}'.");
			var oldTokens = type.Events.Select(e => (int)e.MDToken.Raw).ToHashSet();
			var cloner = new TypeDefCloner();
			var cloneEvt = cloner.CloneEvent(evt);
			cloneEvt.Name = newName;
			var origAdd = evt.AddMethod;
			var origRemove = evt.RemoveMethod;
			var origInvoke = evt.InvokeMethod;
			cloneEvt.OtherMethods.Clear();
			cloneEvt.AddMethod = null;
			cloneEvt.RemoveMethod = null;
			cloneEvt.InvokeMethod = null;
			if (origAdd is not null)
			{
				var add = cloner.CloneMethodRenamed(origAdd, "add_" + newName);
				type.Methods.Add(add);
				module.UpdateRowId(add);
				AssignChildRowIds(module, add);
				cloneEvt.AddMethod = add;
				add.IsAddOn = true;
				origAdd.IsAddOn = true;
			}
			if (origRemove is not null)
			{
				var remove = cloner.CloneMethodRenamed(origRemove, "remove_" + newName);
				type.Methods.Add(remove);
				module.UpdateRowId(remove);
				AssignChildRowIds(module, remove);
				cloneEvt.RemoveMethod = remove;
				remove.IsRemoveOn = true;
				origRemove.IsRemoveOn = true;
			}
			if (origInvoke is not null)
			{
				var invoke = cloner.CloneMethodRenamed(origInvoke, "invoke_" + newName);
				type.Methods.Add(invoke);
				module.UpdateRowId(invoke);
				AssignChildRowIds(module, invoke);
				cloneEvt.InvokeMethod = invoke;
				invoke.IsFire = true;
				origInvoke.IsFire = true;
			}
			type.Events.Add(cloneEvt);
			module.UpdateRowId(cloneEvt);
			var typeKey = GetTypePathKey(type);
			return md => LocateMember(md, typeKey, newName, oldTokens, classKind: 4);
		}, targetModule ?? (assembly is not null ? assembly.FindModuleForToken(eventToken) : null));

	// ---------------------------------------------------------------------
	// Assembly manifest
	// ---------------------------------------------------------------------

	public MetadataEditResult EditAssembly(LoadedAssembly assembly, AssemblyMetadataOptions options) =>
		Execute(assembly, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var asm = module.Assembly ?? throw new MetadataEditException("The module has no assembly manifest.");
			var name = (options.Name ?? "").Trim();
			if (name.Length == 0)
				throw new MetadataEditException("Assembly name cannot be empty.");
			if (name.IndexOfAny(new[] { '/', '\\', ',', '=', ' ' }) >= 0)
				throw new MetadataEditException("Assembly name contains invalid characters.");
			var oldName = asm.Name?.String ?? "";
			var oldPublicKeyBytes = asm.PublicKey?.Data ?? Array.Empty<byte>();
			var oldTokenBytes = asm.PublicKeyToken?.Data ?? Array.Empty<byte>();
			var newPublicKeyBytes = options.PublicKey ?? Array.Empty<byte>();
			asm.Name = name;
			asm.Version = options.Version ?? new Version(0, 0, 0, 0);
			asm.Culture = options.Culture ?? "";
			asm.HashAlgorithm = options.HashAlgorithm;
			var newPublicKey = new PublicKey(newPublicKeyBytes);
			asm.Attributes = options.Attributes;
			asm.PublicKey = newPublicKey;
			var newToken = newPublicKey.Token;
			// Update self-referencing AssemblyRefs (baseline AssemblySettingsCommand behavior).
			foreach (var asmRef in module.GetAssemblyRefs())
			{
				if (!string.Equals(asmRef.Name?.String, oldName, StringComparison.Ordinal))
					continue;
				var refToken = asmRef.PublicKeyOrToken?.Token;
				if (refToken is not null && oldTokenBytes.Length > 0 && !BytesEqual(refToken.Data, oldTokenBytes))
					continue;
				if (refToken is null && oldPublicKeyBytes.Length > 0)
					continue;
				asmRef.Name = name;
				if (asmRef.PublicKeyOrToken is PublicKeyToken)
					asmRef.PublicKeyOrToken = newToken;
				else
					asmRef.PublicKeyOrToken = newPublicKey;
			}
			if (options.CustomAttributes is not null)
			{
				var oldCas = asm.CustomAttributes.ToList();
				ApplyCustomAttributes(module, ctx, asm.CustomAttributes, oldCas, options.CustomAttributes, null, null);
			}
			if (options.DeclSecurities is not null)
			{
				var oldDs = asm.DeclSecurities.ToList();
				ApplyDeclSecurities(module, ctx, asm.DeclSecurities, oldDs, options.DeclSecurities, null, null);
			}
			return md =>
			{
				var foundAsm = md.Assembly;
				return (null, foundAsm?.FullName);
			};
		});

	// ---------------------------------------------------------------------
	// Module header / PE / metadata
	// ---------------------------------------------------------------------

	public MetadataEditResult EditModule(LoadedAssembly assembly, ModuleMetadataOptions options, ModuleDef? targetModule = null) =>
		ExecuteForModule(assembly, targetModule, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var name = (options.Name ?? "").Trim();
			if (name.Length == 0)
				throw new MetadataEditException("Module name cannot be empty.");
			if (name.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
				throw new MetadataEditException("Module name contains invalid file name characters.");
			module.Name = name;
			module.Kind = options.Kind;
			module.Machine = options.Machine;
			module.Characteristics = options.Characteristics;
			module.DllCharacteristics = options.DllCharacteristics;
			module.Mvid = options.Mvid;
			module.EncId = options.EncId;
			module.EncBaseId = options.EncBaseId;
			module.RuntimeVersion = options.RuntimeVersion ?? "";
			module.Cor20HeaderRuntimeVersion = options.Cor20HeaderRuntimeVersion;
			module.TablesHeaderVersion = options.TablesHeaderVersion;
			var flags = options.Cor20HeaderFlags;
			if (options.EntryPointKind == MetadataEntryPointKind.Native)
				flags |= ComImageFlags.NativeEntryPoint;
			else
				flags &= ~ComImageFlags.NativeEntryPoint;
			module.Cor20HeaderFlags = flags;
			switch (options.EntryPointKind)
			{
			case MetadataEntryPointKind.None:
				module.NativeEntryPoint = 0;
				module.ManagedEntryPoint = null;
				break;
			case MetadataEntryPointKind.Managed:
			{
				if (options.ManagedEntryPointToken is not { } token)
					throw new MetadataEditException("Select a managed entry point method.");
				var method = FindMethodByToken(module, token)?.Method ??
					throw new MetadataEditException($"Managed entry point token 0x{token:X8} was not found.");
				module.ManagedEntryPoint = method;
				break;
			}
			case MetadataEntryPointKind.Native:
				module.NativeEntryPoint = (RVA)(options.NativeEntryPointRva ?? 0);
				if (module.NativeEntryPoint == 0)
					throw new MetadataEditException("Native entry point RVA must be non-zero.");
				break;
			default:
				throw new MetadataEditException("Unknown entry point kind.");
			}
			if (options.CustomAttributes is not null)
			{
				var oldCas = module.CustomAttributes.ToList();
				ApplyCustomAttributes(module, ctx, module.CustomAttributes, oldCas, options.CustomAttributes, null, null);
			}
			return md => (null, md.Name?.String);
		});

	// ---------------------------------------------------------------------
	// Manifest resources
	// ---------------------------------------------------------------------

	public MetadataEditResult CreateResource(LoadedAssembly assembly, ResourceOptions options, ModuleDef? targetModule = null) =>
		ExecuteForModule(assembly, targetModule, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var name = (options.Name ?? "").Trim();
			if (name.Length == 0)
				throw new MetadataEditException("Resource name cannot be empty.");
			if (module.Resources.Any(r => string.Equals(r.Name?.String, name, StringComparison.Ordinal)))
				throw new MetadataEditException($"A resource named '{name}' already exists in this module.");
			var resource = CreateResourceCore(module, ctx, options, name, existing: null);
			module.Resources.Add(resource);
			return md => (null, resource.Name?.String);
		});

	public MetadataEditResult EditResource(LoadedAssembly assembly, string oldName, ResourceOptions options, ModuleDef? targetModule = null) =>
		ExecuteForModule(assembly, targetModule, preserveRids: true, (module, ctx) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var resource = module.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, oldName, StringComparison.Ordinal)) ??
				throw new MetadataEditException($"Resource '{oldName}' was not found.");
			var name = (options.Name ?? "").Trim();
			if (name.Length == 0)
				throw new MetadataEditException("Resource name cannot be empty.");
			if (!string.Equals(oldName, name, StringComparison.Ordinal) &&
				module.Resources.Any(r => !ReferenceEquals(r, resource) && string.Equals(r.Name?.String, name, StringComparison.Ordinal)))
				throw new MetadataEditException($"A resource named '{name}' already exists in this module.");
			var index = module.Resources.IndexOf(resource);
			var replacement = CreateResourceCore(module, ctx, options, name, existing: resource);
			module.Resources[index] = replacement;
			return md => (null, replacement.Name?.String);
		});

	public MetadataEditResult DeleteResource(LoadedAssembly assembly, string name, ModuleDef? targetModule = null) =>
		ExecuteForModule(assembly, targetModule, preserveRids: false, (module, ctx) =>
		{
			var resource = module.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, name, StringComparison.Ordinal)) ??
				throw new MetadataEditException($"Resource '{name}' was not found.");
			module.Resources.Remove(resource);
			return md => (null, name);
		});

	/// <summary>Reads the elements of an embedded .resources container without modifying the module.</summary>
	public static ResourceElementReadResult ReadResourceElements(LoadedAssembly assembly, string resourceName, ModuleDef? targetModule = null)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var module = ResolveCurrentModule(assembly, targetModule);
		var resource = module.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, resourceName, StringComparison.Ordinal));
		if (resource is not EmbeddedResource embedded)
			return new ResourceElementReadResult(false, null, Array.Empty<ResourceElementOptions>(),
				resource is null ? $"Resource '{resourceName}' was not found." : $"Resource '{resourceName}' is not embedded.");
		return ResourceElementCodec.Read(module, embedded.CreateReader().ToArray(), resourceName);
	}

	internal static ModuleDef ResolveCurrentModule(LoadedAssembly assembly, ModuleDef? module)
	{
		var candidate = module ?? assembly.Module;
		if (assembly.GetModuleIndex(candidate) >= 0)
			return candidate;
		string? name = null;
		try { name = candidate.Name?.String; } catch { }
		return (name is not null ? assembly.FindModule(name) : null) ?? assembly.Module;
	}

	/// <summary>Creates a new element in an embedded .resources container.</summary>
	public MetadataEditResult CreateResourceElement(LoadedAssembly assembly, string resourceName, ResourceElementOptions options, ModuleDef? targetModule = null) =>
		ExecuteResourceElements(assembly, targetModule, resourceName, (module, elements) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var name = options.Name ?? string.Empty;
			if (name.Length == 0)
				throw new MetadataEditException("Resource element name cannot be empty.");
			if (elements.Any(e => string.Equals(e.Name ?? string.Empty, name, StringComparison.Ordinal)))
				throw new MetadataEditException($"A resource element named '{name}' already exists.");
			var clone = options.Clone();
			clone.IsUnchanged = false;
			elements.Add(clone);
		});

	/// <summary>Edits or renames one element in an embedded .resources container.</summary>
	public MetadataEditResult EditResourceElement(LoadedAssembly assembly, string resourceName, string oldElementName, ResourceElementOptions options, ModuleDef? targetModule = null) =>
		ExecuteResourceElements(assembly, targetModule, resourceName, (module, elements) =>
		{
			ArgumentNullException.ThrowIfNull(options);
			var index = elements.FindIndex(e => string.Equals(e.Name ?? string.Empty, oldElementName, StringComparison.Ordinal));
			if (index < 0)
				throw new MetadataEditException($"Resource element '{oldElementName}' was not found.");
			var newName = options.Name ?? string.Empty;
			if (newName.Length == 0)
				throw new MetadataEditException("Resource element name cannot be empty.");
			if (!string.Equals(oldElementName, newName, StringComparison.Ordinal) &&
				elements.Where((e, i) => i != index).Any(e => string.Equals(e.Name ?? string.Empty, newName, StringComparison.Ordinal)))
				throw new MetadataEditException($"A resource element named '{newName}' already exists.");
			options.IsUnchanged = false;
			elements[index] = options.Clone();
		});

	/// <summary>Deletes one element from an embedded .resources container.</summary>
	public MetadataEditResult DeleteResourceElement(LoadedAssembly assembly, string resourceName, string elementName, ModuleDef? targetModule = null) =>
		ExecuteResourceElements(assembly, targetModule, resourceName, (module, elements) =>
		{
			var index = elements.FindIndex(e => string.Equals(e.Name ?? string.Empty, elementName, StringComparison.Ordinal));
			if (index < 0)
				throw new MetadataEditException($"Resource element '{elementName}' was not found.");
			elements.RemoveAt(index);
		});

	/// <summary>Replaces all elements of an embedded .resources container (creates it when absent).</summary>
	public MetadataEditResult SetResourceElements(LoadedAssembly assembly, string resourceName, IReadOnlyList<ResourceElementOptions> elements, ModuleDef? targetModule = null) =>
		ExecuteResourceElements(assembly, targetModule, resourceName, (module, list) =>
		{
			ArgumentNullException.ThrowIfNull(elements);
			if (elements.Any(e => string.IsNullOrEmpty(e.Name)))
				throw new MetadataEditException("Resource element name cannot be empty.");
			if (elements.Select(e => e.Name).Distinct(StringComparer.Ordinal).Count() != elements.Count)
				throw new MetadataEditException("Resource element names must be unique.");
			list.Clear();
			list.AddRange(elements.Select(e => e.Clone()));
		});

	private MetadataEditResult ExecuteResourceElements(LoadedAssembly assembly, ModuleDef? targetModule, string resourceName, Action<ModuleDef, List<ResourceElementOptions>> mutate) =>
		ExecuteForModule(assembly, targetModule, preserveRids: true, (module, ctx) =>
		{
			var resource = module.Resources.FirstOrDefault(r => string.Equals(r.Name?.String, resourceName, StringComparison.Ordinal)) ??
				throw new MetadataEditException($"Resource '{resourceName}' was not found.");
			if (resource is not EmbeddedResource embedded)
				throw new MetadataEditException($"Resource '{resourceName}' is not embedded and has no .resources elements.");
			var originalBytes = embedded.CreateReader().ToArray();
			var read = ResourceElementCodec.Read(module, originalBytes, resourceName);
			if (!read.Success)
				throw new MetadataEditException($"Resource '{resourceName}' is not a valid .resources container: {read.Error}");
			var elements = read.Elements.Select(e => e.Clone()).ToList();
			mutate(module, elements);
			var bytes = ResourceElementCodec.WritePreservingUnchanged(module, originalBytes, read.Set, elements);
			var index = module.Resources.IndexOf(resource);
			var replacement = new EmbeddedResource(resource.Name, bytes, resource.Attributes);
			foreach (var ca in resource.CustomAttributes)
				replacement.CustomAttributes.Add(ca);
			module.Resources[index] = module.UpdateRowId(replacement);
			return md => (null, resource.Name?.String);
		});

	private static Resource CreateResourceCore(ModuleDef module, TypeNameParserContext ctx, ResourceOptions options, string name, Resource? existing)
	{
		Resource resource;
		switch (options.Kind)
		{
		case MetadataResourceKind.Embedded:
		{
			var data = options.Elements is not null
				? ResourceElementCodec.Write(module, options.Elements)
				: options.Data ?? Array.Empty<byte>();
			if (options.Elements is not null && existing is EmbeddedResource existingEmbedded && ResourceElementCodec.IsResourcesContainer(data))
			{
				// If the caller re-encoded an unchanged element set, keep the original bytes.
				var originalBytes = existingEmbedded.CreateReader().ToArray();
				var originalRead = ResourceElementCodec.Read(module, originalBytes, name);
				if (originalRead.Success && originalRead.Set is not null && ResourceElementCodec.IsEquivalent(originalRead.Set, options.Elements))
					data = originalBytes;
			}
			var er = new EmbeddedResource(name, data, options.Attributes);
			resource = er;
			break;
		}
		case MetadataResourceKind.AssemblyLinked:
		{
			var asmRef = ResolveResourceAssemblyRef(module, ctx, options);
			var ar = new AssemblyLinkedResource(name, asmRef, options.Attributes);
			resource = ar;
			break;
		}
		case MetadataResourceKind.Linked:
		{
			var fileName = (options.FileName ?? "").Trim();
			if (fileName.Length == 0)
				throw new MetadataEditException("Linked resource file name cannot be empty.");
			FileDef fileDef;
			if (existing is LinkedResource existingLinked &&
				string.Equals(existingLinked.File?.Name?.String, fileName, StringComparison.Ordinal) &&
				BytesEqual(existingLinked.File?.HashValue ?? Array.Empty<byte>(), options.FileHash ?? Array.Empty<byte>()) &&
				options.FileContainsNoMetadata == (((existingLinked.File?.Flags ?? dnlib.DotNet.FileAttributes.ContainsMetadata) & dnlib.DotNet.FileAttributes.ContainsNoMetadata) != 0))
			{
				fileDef = existingLinked.File!;
			}
			else
			{
				var attrs = options.FileContainsNoMetadata ? dnlib.DotNet.FileAttributes.ContainsNoMetadata : dnlib.DotNet.FileAttributes.ContainsMetadata;
				fileDef = module.UpdateRowId(new FileDefUser(fileName, attrs, options.FileHash ?? Array.Empty<byte>()));
			}
			var lr = new LinkedResource(name, fileDef, options.Attributes);
			resource = lr;
			break;
		}
		default:
			throw new MetadataEditException("Unknown resource kind.");
		}
		if (options.CustomAttributes is not null)
		{
			var oldCas = existing?.CustomAttributes.ToList() ?? new List<CustomAttribute>();
			ApplyCustomAttributes(module, ctx, resource.CustomAttributes, oldCas, options.CustomAttributes, null, null);
		}
		else if (existing is not null)
		{
			foreach (var ca in existing.CustomAttributes)
				resource.CustomAttributes.Add(ca);
		}
		return resource;
	}

	private static AssemblyRef ResolveResourceAssemblyRef(ModuleDef module, TypeNameParserContext ctx, ResourceOptions options)
	{
		var name = (options.AssemblyName ?? "").Trim();
		if (name.Length == 0)
			throw new MetadataEditException("Assembly linked resource requires an assembly name.");
		var version = options.AssemblyVersion ?? new Version(0, 0, 0, 0);
		var culture = options.AssemblyCulture ?? "";
		var tokenHex = (options.AssemblyPublicKeyToken ?? "").Replace(" ", "").Replace("-", "");
		byte[] tokenBytes;
		try
		{
			if (tokenHex.Length % 2 != 0)
				throw new MetadataEditException("Assembly public key token must have an even number of hex digits.");
			tokenBytes = tokenHex.Length == 0 ? Array.Empty<byte>() : Convert.FromHexString(tokenHex);
		}
		catch (FormatException)
		{
			throw new MetadataEditException("Assembly public key token must be a valid hexadecimal string.");
		}
		var existing = module.GetAssemblyRefs().FirstOrDefault(r =>
			string.Equals(r.Name?.String, name, StringComparison.Ordinal) &&
			(r.Version ?? new Version(0, 0, 0, 0)) == version &&
			string.Equals(r.Culture?.String ?? "", culture, StringComparison.OrdinalIgnoreCase) &&
			BytesEqual(r.PublicKeyOrToken?.Token?.Data ?? Array.Empty<byte>(), tokenBytes));
		if (existing is not null)
			return existing;
		PublicKeyBase pk = tokenBytes.Length > 0 ? new PublicKeyToken(tokenBytes) : new PublicKeyToken();
		return module.UpdateRowId(new AssemblyRefUser(name, version, pk, culture));
	}

	// ---------------------------------------------------------------------
	// Namespace operations
	// ---------------------------------------------------------------------

	public MetadataEditResult RenameNamespace(LoadedAssembly assembly, string oldNamespace, string newNamespace, ModuleDef? targetModule = null) =>
		ExecuteForModule(assembly, targetModule, preserveRids: true, (module, ctx) =>
		{
			oldNamespace ??= "";
			newNamespace = (newNamespace ?? "").Trim();
			ValidateNamespace(newNamespace, allowEmpty: true);
			var types = module.Types.Where(t => t.DeclaringType is null && !t.IsGlobalModuleType &&
				string.Equals(t.Namespace?.String ?? "", oldNamespace, StringComparison.Ordinal)).ToList();
			if (types.Count == 0)
				throw new MetadataEditException($"Namespace '{oldNamespace}' was not found.");
			if (!string.Equals(oldNamespace, newNamespace, StringComparison.Ordinal))
			{
				var movedNames = types.Select(t => t.Name?.String ?? "").ToHashSet(StringComparer.Ordinal);
				foreach (var tr in module.GetTypeRefs())
				{
					if (tr.DeclaringType is not null)
						continue;
					if (string.Equals(tr.Namespace?.String ?? "", oldNamespace, StringComparison.Ordinal) &&
						movedNames.Contains(tr.Name?.String ?? ""))
						tr.Namespace = newNamespace;
				}
				foreach (var type in types)
					type.Namespace = newNamespace;
			}
			return md => (null, newNamespace);
		});

	public MetadataEditResult MoveTypesToEmptyNamespace(LoadedAssembly assembly, string oldNamespace, ModuleDef? targetModule = null) =>
		RenameNamespace(assembly, oldNamespace, "", targetModule);

	public MetadataEditResult DeleteNamespace(LoadedAssembly assembly, string ns, ModuleDef? targetModule = null) =>
		ExecuteForModule(assembly, targetModule, preserveRids: false, (module, ctx) =>
		{
			ns ??= "";
			var types = module.Types.Where(t => t.DeclaringType is null && !t.IsGlobalModuleType &&
				string.Equals(t.Namespace?.String ?? "", ns, StringComparison.Ordinal)).ToList();
			if (types.Count == 0)
				throw new MetadataEditException($"Namespace '{ns}' has no types to delete.");
			foreach (var type in types)
				module.Types.Remove(type);
			return md => (null, ns);
		});

	// ---------------------------------------------------------------------
	// Options application helpers
	// ---------------------------------------------------------------------

	private static void ApplyTypeOptions(ModuleDef module, TypeNameParserContext ctx, TypeDef type, TypeDefOptions options, bool isNew)
	{
		var name = NormalizeTypeName(options.Name, options.GenericParameters.Count);
		type.Attributes = options.Attributes;
		if (type.DeclaringType is null)
			type.Namespace = options.Namespace ?? "";
		type.Name = name;
		if (options.PackingSize is not null || options.ClassSize is not null)
			type.ClassLayout = module.UpdateRowId(new ClassLayoutUser(options.PackingSize ?? 0, options.ClassSize ?? 0));
		else
			type.ClassLayout = null;
		var oldOwnerType = ctx.OwnerType;
		var oldOwnerMethod = ctx.OwnerMethod;
		ctx.OwnerType = type;
		ctx.OwnerMethod = null;
		try
		{
			ApplyGenericParameters(module, ctx, type.GenericParameters, type, null, options.GenericParameters);
			if (string.IsNullOrWhiteSpace(options.BaseType))
			{
				type.BaseType = null;
			}
			else
			{
				type.BaseType = ParseTypeDefOrRef(ctx, options.BaseType!, "Base type");
			}

			var existingInterfaces = type.Interfaces.ToList();
						if (options.InterfaceImpls is not null)
			{
				type.Interfaces.Clear();
				var remaining = existingInterfaces.ToList();
				foreach (var ifaceOpt in options.InterfaceImpls)
				{
					if (string.IsNullOrWhiteSpace(ifaceOpt.TypeName))
						continue;
					var tdr = ParseTypeDefOrRef(ctx, ifaceOpt.TypeName, "Interface");
					InterfaceImpl? existing = null;
					if (ifaceOpt.IsUnchanged && ifaceOpt.ExistingIndex is int exIdx && exIdx >= 0 && exIdx < existingInterfaces.Count)
						existing = existingInterfaces[exIdx];
					else
						existing = remaining.FirstOrDefault(i => i.Interface is not null && string.Equals(i.Interface.FullName, tdr.FullName, StringComparison.Ordinal));
					if (existing is not null && existing.Interface is not null &&
						string.Equals(existing.Interface.FullName, tdr.FullName, StringComparison.Ordinal))
					{
						type.Interfaces.Add(existing);
						remaining.Remove(existing);
					}
					else
					{
						var impl = module.UpdateRowId(new InterfaceImplUser(tdr));
						type.Interfaces.Add(impl);
						existing = impl;
					}
					if (ifaceOpt.CustomAttributes is not null)
					{
						var oldCas = existing!.CustomAttributes.ToList();
						ApplyCustomAttributes(module, ctx, existing.CustomAttributes, oldCas, ifaceOpt.CustomAttributes, type, null);
					}
				}
			}
			else if ((options.Interfaces?.Count ?? 0) > 0)
			{
				type.Interfaces.Clear();
				foreach (var ifaceText in options.Interfaces!)
				{
					if (string.IsNullOrWhiteSpace(ifaceText))
						continue;
					var tdr = ParseTypeDefOrRef(ctx, ifaceText, "Interface");
					var existing = existingInterfaces.FirstOrDefault(i => i.Interface is not null && string.Equals(i.Interface.FullName, tdr.FullName, StringComparison.Ordinal));
					if (existing is not null)
					{
						type.Interfaces.Add(existing);
						existingInterfaces.Remove(existing);
					}
					else
					{
						var impl = new InterfaceImplUser(tdr);
						type.Interfaces.Add(impl);
						module.UpdateRowId(impl);
					}
				}
			}

			if (options.CustomAttributes is not null)
			{
				var oldCas = type.CustomAttributes.ToList();
				ApplyCustomAttributes(module, ctx, type.CustomAttributes, oldCas, options.CustomAttributes, type, null);
			}
			if (options.DeclSecurities is not null)
			{
				var oldDs = type.DeclSecurities.ToList();
				ApplyDeclSecurities(module, ctx, type.DeclSecurities, oldDs, options.DeclSecurities, type, null);
			}
			if (options.CustomAttributes is not null || options.DeclSecurities is not null)
				SyncHasSecurityFlag(type);
		}
		finally
		{
			ctx.OwnerType = oldOwnerType;
			ctx.OwnerMethod = oldOwnerMethod;
		}
		_ = isNew;
	}

	private static void ApplyMethodOptions(ModuleDef module, TypeNameParserContext ctx, TypeDef ownerType, MethodDef method, MethodDefOptions options, bool isNew)
	{
		var methodName = ValidateMemberName(options.Name, "Method");
		var oldOwnerType = ctx.OwnerType;
		var oldOwnerMethod = ctx.OwnerMethod;
		ctx.OwnerType = ownerType;
		ctx.OwnerMethod = method;
		try
		{
			method.Name = methodName;
			var attrs = options.Attributes;
			var hasThis = options.HasThis ?? ((attrs & MethodAttributes.Static) == 0);
			if (options.HasThis is not null)
			{
				if (hasThis)
					attrs &= ~MethodAttributes.Static;
				else
					attrs |= MethodAttributes.Static;
			}
			else
			{
				hasThis = (attrs & MethodAttributes.Static) == 0;
			}
			method.Attributes = attrs;
			method.ImplAttributes = options.ImplAttributes;
			ApplyGenericParameters(module, ctx, method.GenericParameters, ownerType, method, options.GenericParameters);
			var retSig = ParseTypeSig(ctx, options.ReturnType, "Return type", allowVoid: true);
			var parameters = options.Parameters ?? new List<ParameterOptions>();
			var returnOption = parameters.FirstOrDefault(p => p.Sequence == 0);
			var signatureParameters = parameters.Where(p => p.Sequence != 0).ToList();
			var paramSigTypeList = new List<TypeSig>();
			foreach (var p in signatureParameters)
				paramSigTypeList.Add(ParseTypeSig(ctx, p.Type, $"Parameter '{p.Name}' type", allowVoid: false));
			var genericCount = options.GenericParameterCount ?? (uint)method.GenericParameters.Count;
			var conv = (options.CallingConvention ?? CallingConvention.Default) & CallingConvention.Mask;
			if (options.GenericFlag ?? (genericCount > 0 || method.GenericParameters.Count > 0))
				conv |= CallingConvention.Generic;
			if (hasThis)
				conv |= CallingConvention.HasThis;
			if (options.ExplicitThis)
			{
				if (!hasThis)
					throw new MetadataEditException("ExplicitThis requires an instance method (HasThis).");
				conv |= CallingConvention.ExplicitThis;
			}
			var sig = new MethodSig
			{
				CallingConvention = conv,
				RetType = retSig,
				GenParamCount = genericCount,
			};
			if (options.SentinelParameterIndex is { } sentinel)
			{
				if (sentinel < 0 || sentinel >= paramSigTypeList.Count)
					throw new MetadataEditException($"Sentinel parameter index {sentinel} is outside the parameter list.");
				for (var i = 0; i < sentinel; i++)
					sig.Params.Add(paramSigTypeList[i]);
				sig.ParamsAfterSentinel = new List<TypeSig>();
				for (var i = sentinel; i < paramSigTypeList.Count; i++)
					sig.ParamsAfterSentinel.Add(paramSigTypeList[i]);
			}
			else
			{
				foreach (var ps in paramSigTypeList)
					sig.Params.Add(ps);
			}
			method.MethodSig = sig;

			// Rebuild parameter rows, reusing existing rows by sequence number. The return
			// parameter (sequence 0) is retained and updated only when explicitly supplied.
			var existingBySeq = new Dictionary<ushort, ParamDef>();
			var existingDefs = method.ParamDefs.ToList();
			foreach (var existing in existingDefs)
				if (!existingBySeq.ContainsKey(existing.Sequence))
					existingBySeq[existing.Sequence] = existing;
			var newParams = new List<ParamDef>();
			ParamDef? returnParam = existingBySeq.TryGetValue(0, out var rp) ? rp : null;
			existingBySeq.Remove(0);
			if (returnOption is not null)
			{
				if (returnParam is null)
				{
					returnParam = new ParamDefUser(returnOption.Name ?? "", 0, returnOption.Attributes);
					module.UpdateRowId(returnParam);
				}
				ApplyParameterOptions(module, ctx, ownerType, method, returnParam, returnOption, isNew: false);
			}
			if (returnParam is not null)
				newParams.Add(returnParam);
			var usedSequences = new HashSet<ushort> { 0 };
			for (var i = 0; i < signatureParameters.Count; i++)
			{
				var opt = signatureParameters[i];
				var seq = opt.Sequence ?? (ushort)(i + 1);
				if (seq == 0 || !usedSequences.Add(seq))
					throw new MetadataEditException($"Duplicate parameter sequence {seq}.");
				if (!existingBySeq.TryGetValue(seq, out var p))
				{
					p = new ParamDefUser(opt.Name ?? "", seq, opt.Attributes);
					existingBySeq[seq] = p;
					module.UpdateRowId(p);
				}
				ApplyParameterOptions(module, ctx, ownerType, method, p, opt, isNew: false, sequence: seq);
				newParams.Add(p);
			}
			method.ParamDefs.Clear();
			foreach (var p in newParams)
				method.ParamDefs.Add(p);
			method.Parameters.UpdateParameterTypes();

			// ImplMap (P/Invoke)
			if (options.ImplMapSpecified || options.ImplMap is not null)
			{
				if (options.ImplMap is { } im && (method.Attributes & MethodAttributes.PinvokeImpl) != 0)
				{
					if (string.IsNullOrWhiteSpace(im.Name))
						throw new MetadataEditException("ImplMap name cannot be empty.");
					if (string.IsNullOrWhiteSpace(im.ModuleName))
						throw new MetadataEditException("ImplMap module name cannot be empty.");
					var modRef = module.GetModuleRefs().FirstOrDefault(m => string.Equals(m.Name?.String, im.ModuleName, StringComparison.Ordinal));
					if (modRef is null)
					{
						modRef = new ModuleRefUser(module, im.ModuleName);
						module.UpdateRowId(modRef);
					}
					method.ImplMap = module.UpdateRowId(new ImplMapUser(modRef, im.Name, im.Attributes));
				}
				else
				{
					method.ImplMap = null;
				}
			}
			if (method.ImplMap is not null && (method.Attributes & MethodAttributes.PinvokeImpl) == 0)
				throw new MetadataEditException("PInvokeImpl method attribute is required when emulating a P/Invoke method.");

			// Explicit method overrides (MethodImpl)
			if (options.Overrides is not null)
			{
				var oldOverrides = method.Overrides.ToList();
				method.Overrides.Clear();
				foreach (var ov in options.Overrides)
				{
					if (ov.IsUnchanged && ov.ExistingIndex is int oi && oi >= 0 && oi < oldOverrides.Count)
					{
						method.Overrides.Add(oldOverrides[oi]);
						continue;
					}
					MethodDef body;
					if (ov.MethodBodyToken is { } bt)
					{
						body = FindMethodByToken(module, bt)?.Method ??
							throw new MetadataEditException($"Override body method token 0x{bt:X8} was not found.");
					}
					else
					{
						body = method;
					}
					IMethodDefOrRef? decl = ov.MethodDeclarationToken is { } dt ? FindMethodByToken(module, dt)?.Method : null;
					if (decl is null && !string.IsNullOrWhiteSpace(ov.MethodDeclarationParentType) &&
						!string.IsNullOrWhiteSpace(ov.MethodDeclarationMemberName) &&
						!string.IsNullOrWhiteSpace(ov.MethodDeclarationReturnType))
					{
						var parentText = ov.MethodDeclarationParentType!.Trim();
						if (!string.IsNullOrWhiteSpace(ov.MethodDeclarationParentAssembly) &&
							!parentText.Contains(',', StringComparison.Ordinal))
							parentText += ", " + ov.MethodDeclarationParentAssembly!.Trim();
						var parent = ParseTypeDefOrRef(ctx, parentText, "Method override declaration type");
						var ret = ParseTypeSig(ctx, ov.MethodDeclarationReturnType!, "Method override declaration return type", allowVoid: true);
						var msig = new MethodSig((ov.MethodDeclarationCallingConvention ?? CallingConvention.Default) & CallingConvention.Mask)
						{
							RetType = ret,
						};
						if (ov.MethodDeclarationHasThis)
							msig.CallingConvention |= CallingConvention.HasThis;
						foreach (var pt in ov.MethodDeclarationParameterTypes ?? new List<string>())
							msig.Params.Add(ParseTypeSig(ctx, pt, "Method override declaration parameter type", allowVoid: false));
						decl = module.UpdateRowId(new MemberRefUser(module, ov.MethodDeclarationMemberName!.Trim(), msig, parent));
					}
					if (decl is null)
						throw new MetadataEditException("Method override declaration method was not found.");
					var targetList = ReferenceEquals(body, method) ? method.Overrides : body.Overrides;
					if (!targetList.Any(o => ReferenceEquals(o.MethodBody, body) && ReferenceEquals(o.MethodDeclaration, decl)))
						targetList.Add(new MethodOverride(body, decl));
				}
			}

			if (options.CustomAttributes is not null)
			{
				var oldCas = method.CustomAttributes.ToList();
				ApplyCustomAttributes(module, ctx, method.CustomAttributes, oldCas, options.CustomAttributes, ownerType, method);
			}
			if (options.DeclSecurities is not null)
			{
				var oldDs = method.DeclSecurities.ToList();
				ApplyDeclSecurities(module, ctx, method.DeclSecurities, oldDs, options.DeclSecurities, ownerType, method);
			}
			if (options.CustomAttributes is not null || options.DeclSecurities is not null)
				SyncHasSecurityFlag(method);

			if (isNew)
			{
				if (ShouldCreateBody(method))
					method.Body = CreateDefaultBody(sig.RetType);
				else
					method.Body = null;
			}
		}
		finally
		{
			ctx.OwnerType = oldOwnerType;
			ctx.OwnerMethod = oldOwnerMethod;
		}
	}

	private static void ApplyParameterOptions(ModuleDef module, TypeNameParserContext ctx, TypeDef ownerType, MethodDef method,
		ParamDef param, ParameterOptions options, bool isNew, ushort? sequence = null)
	{
		param.Name = options.Name ?? "";
		param.Sequence = sequence ?? options.Sequence ?? param.Sequence;
		var existingAttrs = isNew ? (ParamAttributes)0 : param.Attributes;
		const ParamAttributes knownBits = ParamAttributes.In | ParamAttributes.Out | ParamAttributes.Optional |
			ParamAttributes.HasDefault | ParamAttributes.HasFieldMarshal | ParamAttributes.Retval | ParamAttributes.Lcid;
		var pattrs = (options.Attributes & knownBits) | (existingAttrs & ~knownBits);
		if (!options.AttributesSpecified && !isNew)
		{
			// Preserve Retval/Lcid flags when callers edit parameters without specifying full attributes.
			pattrs = (pattrs & ~(ParamAttributes.Retval | ParamAttributes.Lcid)) |
				(existingAttrs & (ParamAttributes.Retval | ParamAttributes.Lcid));
		}
		param.Constant = null;
		if (options.HasDefault)
		{
			pattrs |= ParamAttributes.HasDefault;
			var elemType = options.DefaultValueType ?? ConstantValueParser.InferElementType(options.DefaultValue);
			param.Constant = module.UpdateRowId(new ConstantUser(options.DefaultValue, elemType));
		}
		else
		{
			pattrs &= ~ParamAttributes.HasDefault;
		}
		if (options.MarshalTypeSpecified || options.MarshalType is not null)
		{
			var marshal = BuildMarshalType(ctx, options.MarshalType);
			param.MarshalType = marshal;
			if (marshal is not null)
				pattrs |= ParamAttributes.HasFieldMarshal;
			else
				pattrs &= ~ParamAttributes.HasFieldMarshal;
		}
		else if (!isNew)
		{
			// Not explicitly changed: keep existing marshal info and HasFieldMarshal flag.
			pattrs = (pattrs & ~ParamAttributes.HasFieldMarshal) | (existingAttrs & ParamAttributes.HasFieldMarshal);
		}
		param.Attributes = pattrs;
		if (options.CustomAttributes is not null)
		{
			var oldCas = isNew ? new List<CustomAttribute>() : param.CustomAttributes.ToList();
			ApplyCustomAttributes(module, ctx, param.CustomAttributes, oldCas, options.CustomAttributes, ownerType, method);
		}
	}

	private static void ApplyFieldOptions(ModuleDef module, TypeNameParserContext ctx, TypeDef ownerType, FieldDef field, FieldDefOptions options)
	{
		var oldOwnerType = ctx.OwnerType;
		var oldOwnerMethod = ctx.OwnerMethod;
		ctx.OwnerType = ownerType;
		ctx.OwnerMethod = null;
		try
		{
			field.Name = ValidateMemberName(options.Name, "Field");
			var attrs = options.Attributes;
			field.Attributes = attrs;
			var fieldType = ParseTypeSig(ctx, options.FieldType, "Field type", allowVoid: false);
			field.FieldSig = new FieldSig(fieldType);
			field.FieldOffset = options.FieldOffset;
			if (options.HasConstant)
			{
				var elemType = options.ConstantType ?? ConstantValueParser.InferElementType(options.ConstantValue);
				field.Constant = module.UpdateRowId(new ConstantUser(options.ConstantValue, elemType));
				field.Attributes |= FieldAttributes.HasDefault;
			}
			else
			{
				field.Constant = null;
				field.Attributes &= ~FieldAttributes.HasDefault;
			}

			if (options.MarshalTypeSpecified || options.MarshalType is not null)
			{
				var marshal = BuildMarshalType(ctx, options.MarshalType);
				field.MarshalType = marshal;
				if (marshal is not null)
					field.Attributes |= FieldAttributes.HasFieldMarshal;
				else
					field.Attributes &= ~FieldAttributes.HasFieldMarshal;
			}

			if (options.ImplMapSpecified || options.ImplMap is not null)
			{
				if (options.ImplMap is { } im && (field.Attributes & FieldAttributes.PinvokeImpl) != 0)
				{
					if (string.IsNullOrWhiteSpace(im.Name))
						throw new MetadataEditException("ImplMap name cannot be empty.");
					if (string.IsNullOrWhiteSpace(im.ModuleName))
						throw new MetadataEditException("ImplMap module name cannot be empty.");
					var modRef = module.GetModuleRefs().FirstOrDefault(m => string.Equals(m.Name?.String, im.ModuleName, StringComparison.Ordinal));
					if (modRef is null)
					{
						modRef = new ModuleRefUser(module, im.ModuleName);
						module.UpdateRowId(modRef);
					}
					field.ImplMap = module.UpdateRowId(new ImplMapUser(modRef, im.Name, im.Attributes));
				}
				else
				{
					field.ImplMap = null;
				}
			}
			if (field.ImplMap is not null && (field.Attributes & FieldAttributes.PinvokeImpl) == 0)
				throw new MetadataEditException("PinvokeImpl field attribute is required when emulating a P/Invoke field.");

			if (options.FieldRvaSpecified || options.InitialValue is not null)
			{
				var hasRva = (field.Attributes & FieldAttributes.HasFieldRVA) != 0;
				if (hasRva)
				{
					field.InitialValue = options.InitialValue ?? Array.Empty<byte>();
					field.RVA = (RVA)(options.RVA ?? 0);
				}
				else
				{
					field.InitialValue = null;
					field.RVA = default;
				}
			}

			if (options.CustomAttributes is not null)
			{
				var oldCas = field.CustomAttributes.ToList();
				ApplyCustomAttributes(module, ctx, field.CustomAttributes, oldCas, options.CustomAttributes, ownerType, null);
			}
		}
		finally
		{
			ctx.OwnerType = oldOwnerType;
			ctx.OwnerMethod = oldOwnerMethod;
		}
	}

	private static void ApplyPropertyOptions(ModuleDef module, TypeNameParserContext ctx, TypeDef ownerType, PropertyDef prop, PropertyDefOptions options, bool isNew)
	{
		var oldOwnerType = ctx.OwnerType;
		var oldOwnerMethod = ctx.OwnerMethod;
		ctx.OwnerType = ownerType;
		ctx.OwnerMethod = null;
		try
		{
			prop.Name = ValidateMemberName(options.Name, "Property");
			prop.Attributes = options.Attributes;
			var retSig = ParseTypeSig(ctx, options.ReturnType, "Property type", allowVoid: false);
			var indexSigs = new List<TypeSig>();
			foreach (var indexText in options.IndexParameterTypes ?? new List<string>())
				indexSigs.Add(ParseTypeSig(ctx, indexText, "Index parameter type", allowVoid: false));
			PropertySig sig = options.HasThis ? PropertySig.CreateInstance(retSig) : PropertySig.CreateStatic(retSig);
			foreach (var s in indexSigs)
				sig.Params.Add(s);
			prop.PropertySig = sig;
			if (options.HasDefault)
			{
				var elemType = options.DefaultValueType ?? ConstantValueParser.InferElementType(options.DefaultValue);
				prop.Constant = module.UpdateRowId(new ConstantUser(options.DefaultValue, elemType));
				prop.Attributes |= PropertyAttributes.HasDefault;
			}
			else
			{
				prop.Constant = null;
				prop.Attributes &= ~PropertyAttributes.HasDefault;
			}

			foreach (var old in prop.GetMethods)
				old.IsGetter = false;
			foreach (var old in prop.SetMethods)
				old.IsSetter = false;
			foreach (var old in prop.OtherMethods)
				old.IsOther = false;
			prop.GetMethods.Clear();
			prop.SetMethods.Clear();
			prop.OtherMethods.Clear();

			var getterTokens = new List<int>();
			if (options.GetterMethodToken is { } primaryGetter)
				getterTokens.Add(primaryGetter);
			foreach (var t in options.GetterMethodTokens ?? new List<int>())
				if (!getterTokens.Contains(t))
					getterTokens.Add(t);
			foreach (var getterToken in getterTokens)
			{
				var getter = FindMethodInType(ownerType, getterToken) ??
					throw new MetadataEditException($"Getter method token 0x{getterToken:X8} was not found in '{GetTypePathKey(ownerType)}'.");
				if (!prop.GetMethods.Contains(getter))
				{
					prop.GetMethods.Add(getter);
					getter.IsGetter = true;
				}
			}
			var setterTokens = new List<int>();
			if (options.SetterMethodToken is { } primarySetter)
				setterTokens.Add(primarySetter);
			foreach (var t in options.SetterMethodTokens ?? new List<int>())
				if (!setterTokens.Contains(t))
					setterTokens.Add(t);
			foreach (var setterToken in setterTokens)
			{
				var setter = FindMethodInType(ownerType, setterToken) ??
					throw new MetadataEditException($"Setter method token 0x{setterToken:X8} was not found in '{GetTypePathKey(ownerType)}'.");
				if (!prop.SetMethods.Contains(setter))
				{
					prop.SetMethods.Add(setter);
					setter.IsSetter = true;
				}
			}
			foreach (var otherToken in options.OtherMethodTokens ?? new List<int>())
			{
				var other = FindMethodInType(ownerType, otherToken) ??
					throw new MetadataEditException($"Method token 0x{otherToken:X8} was not found in '{GetTypePathKey(ownerType)}'.");
				if (!prop.OtherMethods.Contains(other))
				{
					prop.OtherMethods.Add(other);
					other.IsOther = true;
				}
			}
			if (options.CustomAttributes is not null)
			{
				var oldCas = prop.CustomAttributes.ToList();
				ApplyCustomAttributes(module, ctx, prop.CustomAttributes, oldCas, options.CustomAttributes, ownerType, null);
			}
		}
		finally
		{
			ctx.OwnerType = oldOwnerType;
			ctx.OwnerMethod = oldOwnerMethod;
		}
		_ = isNew;
	}

	private static void ApplyEventOptions(ModuleDef module, TypeNameParserContext ctx, TypeDef ownerType, EventDef evt, EventDefOptions options, bool isNew)
	{
		var oldOwnerType = ctx.OwnerType;
		var oldOwnerMethod = ctx.OwnerMethod;
		ctx.OwnerType = ownerType;
		ctx.OwnerMethod = null;
		try
		{
			evt.Name = ValidateMemberName(options.Name, "Event");
			evt.Attributes = options.Attributes;
			var typeSig = ParseTypeSig(ctx, options.EventType, "Event type", allowVoid: false);
			var eventType = ToTypeDefOrRef(typeSig) ?? throw new MetadataEditException("Event type cannot be converted to a type reference.");
			evt.EventType = eventType;

			if (evt.AddMethod is not null)
				evt.AddMethod.IsAddOn = false;
			if (evt.RemoveMethod is not null)
				evt.RemoveMethod.IsRemoveOn = false;
			if (evt.InvokeMethod is not null)
				evt.InvokeMethod.IsFire = false;
			foreach (var old in evt.OtherMethods)
				old.IsOther = false;
			evt.AddMethod = null;
			evt.RemoveMethod = null;
			evt.InvokeMethod = null;
			evt.OtherMethods.Clear();

			if (options.AddMethodToken is { } addToken)
			{
				var add = FindMethodInType(ownerType, addToken) ??
					throw new MetadataEditException($"Add method token 0x{addToken:X8} was not found in '{GetTypePathKey(ownerType)}'.");
				evt.AddMethod = add;
				add.IsAddOn = true;
			}
			if (options.RemoveMethodToken is { } removeToken)
			{
				var remove = FindMethodInType(ownerType, removeToken) ??
					throw new MetadataEditException($"Remove method token 0x{removeToken:X8} was not found in '{GetTypePathKey(ownerType)}'.");
				evt.RemoveMethod = remove;
				remove.IsRemoveOn = true;
			}
			if (options.InvokeMethodToken is { } invokeToken)
			{
				var invoke = FindMethodInType(ownerType, invokeToken) ??
					throw new MetadataEditException($"Fire method token 0x{invokeToken:X8} was not found in '{GetTypePathKey(ownerType)}'.");
				evt.InvokeMethod = invoke;
				invoke.IsFire = true;
			}
			foreach (var otherToken in options.OtherMethodTokens ?? new List<int>())
			{
				var other = FindMethodInType(ownerType, otherToken) ??
					throw new MetadataEditException($"Method token 0x{otherToken:X8} was not found in '{GetTypePathKey(ownerType)}'.");
				if (!evt.OtherMethods.Contains(other))
				{
					evt.OtherMethods.Add(other);
					other.IsOther = true;
				}
			}
			if (options.CustomAttributes is not null)
			{
				var oldCas = evt.CustomAttributes.ToList();
				ApplyCustomAttributes(module, ctx, evt.CustomAttributes, oldCas, options.CustomAttributes, ownerType, null);
			}
		}
		finally
		{
			ctx.OwnerType = oldOwnerType;
			ctx.OwnerMethod = oldOwnerMethod;
		}
		_ = isNew;
	}

	private static void ApplyGenericParameters(ModuleDef module, TypeNameParserContext ctx, IList<GenericParam> target, TypeDef? ownerType, MethodDef? ownerMethod, List<GenericParamOptions>? options)
	{
		options ??= new List<GenericParamOptions>();
		// First pass: update/create all generic parameters so constraints and signatures can refer to them.
		while (target.Count > options.Count)
			target.RemoveAt(target.Count - 1);
		for (var i = 0; i < options.Count; i++)
		{
			var opt = options[i];
			var gpName = (opt.Name ?? "").Trim();
			if (gpName.Length == 0)
				throw new MetadataEditException($"Generic parameter #{i} must have a name.");
			foreach (var ch in gpName)
			{
				if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '<' or '>' or ',' or '.' or '/' or '+' or ':' or '\\' or '[' or ']' or '(' or ')')
					throw new MetadataEditException($"Generic parameter name '{gpName}' is not a valid identifier.");
			}
			GenericParam gp;
			if (i < target.Count)
			{
				gp = target[i];
			}
			else
			{
				gp = new GenericParamUser((ushort)i, opt.Flags, gpName);
				target.Add(gp);
				if (gp.Rid == 0)
					module.UpdateRowId(gp);
			}
			gp.Number = (ushort)i;
			gp.Name = gpName;
			gp.Flags = opt.Flags;
		}
		// Check duplicate names.
		var seen = new HashSet<string>(StringComparer.Ordinal);
		foreach (var gp in target)
		{
			if (!seen.Add(gp.Name?.String ?? ""))
				throw new MetadataEditException($"Duplicate generic parameter name '{gp.Name}'.");
		}
		// Second pass: Kind/base constraints, constraints and custom attributes.
		var oldOwnerType = ctx.OwnerType;
		var oldOwnerMethod = ctx.OwnerMethod;
		ctx.OwnerType = ownerType;
		ctx.OwnerMethod = ownerMethod;
		try
		{
			for (var i = 0; i < options.Count; i++)
			{
				var gp = target[i];
				var opt = options[i];
				if (opt.Kind is not null)
				{
					var kindText = opt.Kind.Trim();
					gp.Kind = kindText.Length == 0 ? null : ParseTypeDefOrRef(ctx, kindText, $"Kind on '{gp.Name}'");
				}
				gp.GenericParamConstraints.Clear();
				foreach (var constraintText in opt.Constraints ?? new List<string>())
				{
					if (string.IsNullOrWhiteSpace(constraintText))
						continue;
					var tdr = ParseTypeDefOrRef(ctx, constraintText, $"Constraint on '{gp.Name}'");
					var constraint = new GenericParamConstraintUser(tdr);
					gp.GenericParamConstraints.Add(constraint);
					if (constraint.Rid == 0)
						module.UpdateRowId(constraint);
				}
				if (opt.CustomAttributes is not null)
				{
					var oldCas = gp.CustomAttributes.ToList();
					ApplyCustomAttributes(module, ctx, gp.CustomAttributes, oldCas, opt.CustomAttributes, ownerType, ownerMethod);
				}
			}
		}
		finally
		{
			ctx.OwnerType = oldOwnerType;
			ctx.OwnerMethod = oldOwnerMethod;
		}
	}

	// ---------------------------------------------------------------------
	// Custom attributes, security declarations, marshal types
	// ---------------------------------------------------------------------

	private static void SyncHasSecurityFlag(TypeDef type)
	{
		if (HasSecurityInfo(type.DeclSecurities, type.CustomAttributes))
			type.Attributes |= TypeAttributes.HasSecurity;
		else
			type.Attributes &= ~TypeAttributes.HasSecurity;
	}

	private static void SyncHasSecurityFlag(MethodDef method)
	{
		if (HasSecurityInfo(method.DeclSecurities, method.CustomAttributes))
			method.Attributes |= MethodAttributes.HasSecurity;
		else
			method.Attributes &= ~MethodAttributes.HasSecurity;
	}

	private static bool HasSecurityInfo(IList<DeclSecurity> declSecs, IList<CustomAttribute> cas)
	{
		if (declSecs.Count > 0)
			return true;
		foreach (var ca in cas)
		{
			if (string.Equals(ca.TypeFullName, "System.Security.SuppressUnmanagedCodeSecurityAttribute", StringComparison.Ordinal))
				return true;
		}
		return false;
	}

	internal static void ApplyCustomAttributes(ModuleDef module, TypeNameParserContext ctx, IList<CustomAttribute> target,
		IReadOnlyList<CustomAttribute> existing, List<CustomAttributeOptions> options, TypeDef? ownerType, MethodDef? ownerMethod)
	{
		target.Clear();
		foreach (var opt in options)
		{
			if (opt.IsUnchanged && opt.ExistingIndex is int idx && idx >= 0 && idx < existing.Count)
			{
				target.Add(existing[idx]);
				continue;
			}
			target.Add(CreateCustomAttribute(module, ctx, opt, ownerType, ownerMethod));
		}
	}

	private static CustomAttribute CreateCustomAttribute(ModuleDef module, TypeNameParserContext ctx, CustomAttributeOptions opt,
		TypeDef? ownerType, MethodDef? ownerMethod)
	{
		var typeName = (opt.ConstructorType ?? "").Trim();
		if (typeName.Length == 0)
			throw new MetadataEditException("Custom attribute constructor type cannot be empty.");
		ITypeDefOrRef attrType;
		try
		{
			attrType = ctx.ParseTypeDefOrRef(typeName);
		}
		catch (TypeNameParseException ex)
		{
			throw new MetadataEditException($"Custom attribute type '{typeName}': {ex.Message}");
		}
		if (opt.RawData is not null)
		{
			var paramTypes = new List<TypeSig>();
			foreach (var pt in opt.ConstructorParameterTypes ?? new List<string>())
				paramTypes.Add(ParseTypeSig(ctx, pt, "Custom attribute constructor parameter type", allowVoid: false));
			var ctor = ResolveOrCreateAttributeConstructor(module, ctx, attrType, paramTypes);
			return new CustomAttribute(ctor, opt.RawData);
		}

		var argOptions = opt.ConstructorArguments ?? new List<CustomAttributeArgumentOptions>();
		var argumentSigs = new List<TypeSig>();
		foreach (var arg in argOptions)
		{
			TypeSig sig;
			try
			{
				sig = ctx.ParseTypeSig(arg.Type, allowVoid: false);
			}
			catch (TypeNameParseException ex)
			{
				throw new MetadataEditException($"Custom attribute argument type '{arg.Type}': {ex.Message}");
			}
			argumentSigs.Add(sig);
		}
		var ctorMethod = ResolveOrCreateAttributeConstructor(module, ctx, attrType, argumentSigs);
		var ctorParams = ctorMethod.MethodSig?.Params ?? new List<TypeSig>();
		if (argOptions.Count != ctorParams.Count)
			throw new MetadataEditException($"Custom attribute constructor expects {ctorParams.Count} argument(s), but {argOptions.Count} were provided.");
		if (opt.ConstructorParameterTypes is { Count: > 0 } expectedParams)
		{
			var comparer = new SigComparer();
			for (var i = 0; i < argOptions.Count && i < expectedParams.Count && i < ctorParams.Count; i++)
			{
				TypeSig actualSig;
				try { actualSig = ctx.ParseTypeSig(argOptions[i].Type, allowVoid: false); }
				catch (TypeNameParseException ex)
				{
					throw new MetadataEditException($"Custom attribute argument #{i + 1} type '{argOptions[i].Type}': {ex.Message}");
				}
				if (!comparer.Equals(actualSig, ctorParams[i]) && !comparer.Equals(actualSig, argumentSigs[i]))
					throw new MetadataEditException($"Custom attribute argument #{i + 1} type '{argOptions[i].Type}' does not match constructor parameter type '{TypeNameFormatter.FormatEditable(ctorParams[i])}'.");
			}
		}
		var usesStructs = false;
		for (var i = 0; i < argOptions.Count; i++)
		{
			if (OptionMentionsStruct(module, ctx, ctorParams[i], argOptions[i]))
			{
				usesStructs = true;
				break;
			}
		}
		if (!usesStructs && opt.NamedArguments is not null)
		{
			foreach (var na in opt.NamedArguments)
			{
				if (NamedMentionsStruct(module, ctx, na))
				{
					usesStructs = true;
					break;
				}
			}
		}
		if (usesStructs)
			return CreateCustomAttributeWithStructs(module, ctx, opt, ctorMethod, ctorParams.ToList());
		var caArgs = new List<CAArgument>();
		for (var i = 0; i < argOptions.Count; i++)
		{
			if (i >= ctorParams.Count)
				throw new MetadataEditException($"Custom attribute constructor expects {ctorParams.Count} argument(s), but {argOptions.Count} were provided.");
			var declared = ctorParams[i];
			var actual = ParseAttributeValue(module, ctx, declared, argOptions[i].Type, argOptions[i].Value,
				$"Custom attribute argument #{i + 1}");
			caArgs.Add(new CAArgument(declared, actual));
		}
		if (argOptions.Count != ctorParams.Count)
			throw new MetadataEditException($"Custom attribute constructor expects {ctorParams.Count} argument(s), but {argOptions.Count} were provided.");

		var named = new List<CANamedArgument>();
		foreach (var na in opt.NamedArguments ?? new List<CustomAttributeNamedArgumentOptions>())
		{
			var name = (na.Name ?? "").Trim();
			if (name.Length == 0)
				throw new MetadataEditException("Custom attribute named argument name cannot be empty.");
			TypeSig typeSig;
			try
			{
				typeSig = ctx.ParseTypeSig(na.Type, allowVoid: false);
			}
			catch (TypeNameParseException ex)
			{
				throw new MetadataEditException($"Custom attribute named argument '{name}' type '{na.Type}': {ex.Message}");
			}
			var value = ParseAttributeValue(module, ctx, typeSig, na.Type, na.Value ?? "", $"Named argument '{name}'");
			named.Add(new CANamedArgument(na.IsField, typeSig, name, new CAArgument(typeSig, value)));
		}
		return new CustomAttribute(ctorMethod, caArgs, named);
	}

	private static ICustomAttributeType ResolveOrCreateAttributeConstructor(ModuleDef module, TypeNameParserContext ctx,
		ITypeDefOrRef attrType, List<TypeSig> parameterTypes)
	{
		if (attrType is TypeDef td)
		{
			var candidates = td.Methods.Where(m => (m.Name?.String == ".ctor" || m.Name?.String == ".cctor") &&
				(m.MethodSig?.Params.Count ?? -1) == parameterTypes.Count).ToList();
			if (candidates.Count == 0)
				throw new MetadataEditException($"Attribute type '{td.FullName}' has no constructor with {parameterTypes.Count} parameter(s).");
			var comparer = new SigComparer();
			var exact = candidates.FirstOrDefault(m =>
			{
				var ps = m.MethodSig!.Params;
				for (var i = 0; i < ps.Count; i++)
					if (!comparer.Equals(ps[i], parameterTypes[i]))
						return false;
				return true;
			});
			return exact ?? candidates[0];
		}
		var sig = MethodSig.CreateInstance(module.CorLibTypes.Void);
		foreach (var pt in parameterTypes)
			sig.Params.Add(pt);
		return new MemberRefUser(module, ".ctor", sig, attrType);
	}

	private static object? ParseAttributeValue(ModuleDef module, TypeNameParserContext ctx, TypeSig declaredType,
		string? explicitTypeText, string valueText, string what)
	{
		var sig = declaredType.RemovePinnedAndModifiers();
		valueText ??= "";
		var value = valueText;
		if (sig is SZArraySig arraySig)
		{
			var elemType = arraySig.Next.RemovePinnedAndModifiers();
			var text = value.Trim();
			if (text.Length == 0 || string.Equals(text, "null", StringComparison.OrdinalIgnoreCase))
				return null;
			if (!(text.StartsWith('[') && text.EndsWith(']')))
				throw new MetadataEditException($"{what}: array values must be written as [a, b, ...].");
			var inner = text[1..^1].Trim();
			var items = splitAttributeList(inner);
			var list = new List<CAArgument>();
			foreach (var itemText in items)
			{
				var itemValue = ParseAttributeValue(module, ctx, elemType, explicitTypeText, itemText, what);
				list.Add(new CAArgument(elemType, itemValue));
			}
			return list;
		}

		if (sig is CorLibTypeSig corLib)
		{
			switch (corLib.ElementType)
			{
			case ElementType.String:
				return value;
			case ElementType.Boolean:
			{
				var t = value.Trim();
				if (bool.TryParse(t, out var b)) return b;
				if (t == "1") return true;
				if (t == "0") return false;
				throw new MetadataEditException($"{what}: '{value}' is not a valid Boolean value.");
			}
			case ElementType.Char:
			case ElementType.I1:
			case ElementType.U1:
			case ElementType.I2:
			case ElementType.U2:
			case ElementType.I4:
			case ElementType.U4:
			case ElementType.I8:
			case ElementType.U8:
			case ElementType.R4:
			case ElementType.R8:
				return ParsePrimitiveElement(corLib.ElementType, value, what);
			case ElementType.Object:
				if (!string.IsNullOrWhiteSpace(explicitTypeText) &&
					!string.Equals(explicitTypeText.Trim(), "System.Object", StringComparison.OrdinalIgnoreCase) &&
					!string.Equals(explicitTypeText.Trim(), "object", StringComparison.OrdinalIgnoreCase))
				{
					var concrete = ctx.ParseTypeSig(explicitTypeText, allowVoid: false);
					var parsed = ParseAttributeValue(module, ctx, concrete, null, valueText, what);
					return new CAArgument(concrete, parsed);
				}
				throw new MetadataEditException($"{what}: object-typed custom attribute arguments require an explicit concrete type.");
			default:
				throw new MetadataEditException($"{what}: unsupported custom attribute argument type '{corLib.TypeName}'.");
			}
		}
		if (sig is TypeDefOrRefSig tdrSig)
		{
			var fullName = tdrSig.FullName;
			if (string.Equals(fullName, "System.Type", StringComparison.Ordinal))
			{
				var text = value.Trim();
				if (string.Equals(text, "null", StringComparison.OrdinalIgnoreCase))
					return null;
				try
				{
					return ctx.ParseTypeSig(text, allowVoid: false);
				}
				catch (TypeNameParseException ex)
				{
					throw new MetadataEditException($"{what}: invalid System.Type value '{value}': {ex.Message}");
				}
			}
			var td = tdrSig.TypeDefOrRef?.ResolveTypeDef();
			if (td is { IsEnum: true })
			{
				var underlying = td.GetEnumUnderlyingType().RemovePinnedAndModifiers().GetElementType();
				return ParseEnumValue(td, underlying, value, what);
			}
			if (td is not null && td.IsValueType)
				throw new MetadataEditException($"{what}: unsupported custom attribute argument struct type '{fullName}'.");
			throw new MetadataEditException($"{what}: unsupported custom attribute argument type '{fullName}'.");
		}
		throw new MetadataEditException($"{what}: unsupported custom attribute argument type.");

		static List<string> splitAttributeList(string text)
		{
			var result = new List<string>();
			if (text.Length == 0)
				return result;
			var sb = new StringBuilder();
			var depth = 0;
			var inString = false;
			for (var i = 0; i < text.Length; i++)
			{
				var ch = text[i];
				if (inString)
				{
					sb.Append(ch);
					if (ch == '\\' && i + 1 < text.Length)
					{
						sb.Append(text[++i]);
					}
					else if (ch == '"')
						inString = false;
					continue;
				}
				if (ch == '"')
				{
					inString = true;
					sb.Append(ch);
				}
				else if (ch is '[' or '(' or '<')
				{
					depth++;
					sb.Append(ch);
				}
				else if (ch is ']' or ')' or '>')
				{
					depth = Math.Max(0, depth - 1);
					sb.Append(ch);
				}
				else if (ch == ',' && depth == 0)
				{
					result.Add(sb.ToString().Trim());
					sb.Clear();
				}
				else
					sb.Append(ch);
			}
			if (sb.Length > 0 || result.Count > 0)
				result.Add(sb.ToString().Trim());
			return result;
		}
	}

	private static object ParsePrimitiveElement(ElementType elementType, string text, string what)
	{
		var kind = elementType switch
		{
			ElementType.Boolean => "Boolean",
			ElementType.Char => "Char",
			ElementType.I1 => "SByte",
			ElementType.U1 => "Byte",
			ElementType.I2 => "Int16",
			ElementType.U2 => "UInt16",
			ElementType.I4 => "Int32",
			ElementType.U4 => "UInt32",
			ElementType.I8 => "Int64",
			ElementType.U8 => "UInt64",
			ElementType.R4 => "Single",
			ElementType.R8 => "Double",
			ElementType.String => "String",
			_ => null,
		};
		if (kind is null)
			throw new MetadataEditException($"{what}: unsupported primitive element type {elementType}.");
		if (!ConstantValueParser.TryParse(text, kind, null, out var value, out _, out var error))
			throw new MetadataEditException($"{what}: {error}");
		return value ?? throw new MetadataEditException($"{what}: value cannot be null.");
	}

	private static void ApplyDeclSecurities(ModuleDef module, TypeNameParserContext ctx, IList<DeclSecurity> target,
		IReadOnlyList<DeclSecurity> existing, List<DeclSecurityOptions> options, TypeDef? ownerType, MethodDef? ownerMethod)
	{
		target.Clear();
		foreach (var opt in options)
		{
			if (opt.IsUnchanged && opt.ExistingIndex is int idx && idx >= 0 && idx < existing.Count)
			{
				target.Add(existing[idx]);
				continue;
			}
			var ds = CreateDeclSecurity(module, ctx, opt, ownerType, ownerMethod);
			ds = module.UpdateRowId(ds);
			target.Add(ds);
		}
	}

	private static DeclSecurity CreateDeclSecurity(ModuleDef module, TypeNameParserContext ctx, DeclSecurityOptions opt,
		TypeDef? ownerType, MethodDef? ownerMethod)
	{
		DeclSecurity ds;
		if (!string.IsNullOrWhiteSpace(opt.Xml))
		{
			try
			{
				var sa = SecurityAttribute.CreateFromXml(module, opt.Xml!);
				ds = new DeclSecurityUser(opt.Action, new List<SecurityAttribute> { sa });
			}
			catch (Exception ex)
			{
				throw new MetadataEditException($"Invalid declarative security XML: {ex.Message}");
			}
		}
		else
		{
			var securityAttrs = new List<SecurityAttribute>();
			foreach (var saOpt in opt.SecurityAttributes ?? new List<SecurityAttributeOptions>())
			{
				var typeName = (saOpt.Type ?? "").Trim();
				if (typeName.Length == 0)
					throw new MetadataEditException("Security attribute type cannot be empty.");
				var tdr = ParseTypeDefOrRef(ctx, typeName, "Security attribute type");
				var named = new List<CANamedArgument>();
				foreach (var na in saOpt.NamedArguments ?? new List<CustomAttributeNamedArgumentOptions>())
				{
					var name = (na.Name ?? "").Trim();
					if (name.Length == 0)
						throw new MetadataEditException("Security attribute named argument name cannot be empty.");
					var typeSig = ParseTypeSig(ctx, na.Type, $"Named argument '{name}' type", allowVoid: false);
					var value = ParseAttributeValue(module, ctx, typeSig, na.Type, na.Value ?? "", $"Security attribute '{typeName}' named argument '{name}'");
					named.Add(new CANamedArgument(na.IsField, typeSig, name, new CAArgument(typeSig, value)));
				}
				securityAttrs.Add(new SecurityAttribute(tdr, named));
			}
			if (securityAttrs.Count == 0)
				throw new MetadataEditException("A declarative security entry requires at least one security attribute or XML permission set.");
			ds = new DeclSecurityUser(opt.Action, securityAttrs);
		}
		if (opt.CustomAttributes is not null)
		{
			var oldCas = new List<CustomAttribute>();
			ApplyCustomAttributes(module, ctx, ds.CustomAttributes, oldCas, opt.CustomAttributes, ownerType, ownerMethod);
		}
		return ds;
	}

	/// <summary>Validates custom attribute options against a module without mutating it.</summary>
	public static string? ValidateCustomAttributeOptions(ModuleDef module, TypeDef? ownerType, MethodDef? ownerMethod, CustomAttributeOptions options)
	{
		try
		{
			var ctx = new TypeNameParserContext(module, ownerType, ownerMethod);
			CreateCustomAttribute(module, ctx, options, ownerType, ownerMethod);
			return null;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return FormatError(ex);
		}
	}

	/// <summary>Validates declarative security options against a module without mutating it.</summary>
	public static string? ValidateDeclSecurityOptions(ModuleDef module, TypeDef? ownerType, MethodDef? ownerMethod, DeclSecurityOptions options)
	{
		try
		{
			var ctx = new TypeNameParserContext(module, ownerType, ownerMethod);
			CreateDeclSecurity(module, ctx, options, ownerType, ownerMethod);
			return null;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return FormatError(ex);
		}
	}

	/// <summary>Validates field marshal options against a module without mutating it.</summary>
	public static string? ValidateMarshalTypeOptions(ModuleDef module, TypeDef? ownerType, MethodDef? ownerMethod, MarshalTypeOptions? options)
	{
		try
		{
			var ctx = new TypeNameParserContext(module, ownerType, ownerMethod);
			BuildMarshalType(ctx, options);
			return null;
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return FormatError(ex);
		}
	}

	private static MarshalType? BuildMarshalType(TypeNameParserContext ctx, MarshalTypeOptions? options)
	{
		if (options is null || string.IsNullOrWhiteSpace(options.NativeType))
			return null;
		if (!Enum.TryParse<NativeType>(options.NativeType.Trim(), ignoreCase: true, out var nativeType) ||
			nativeType == NativeType.End || nativeType == NativeType.NotInitialized)
			throw new MetadataEditException($"Unknown marshal native type '{options.NativeType}'.");
		switch (nativeType)
		{
		case NativeType.RawBlob:
			return new RawMarshalType(options.RawData ?? Array.Empty<byte>());
		case NativeType.FixedSysString:
			return new FixedSysStringMarshalType(options.Size is { } size ? checked((int)size) : -1);
		case NativeType.SafeArray:
		{
			var variant = VariantType.NotInitialized;
			if (!string.IsNullOrWhiteSpace(options.VariantType) &&
				!Enum.TryParse(options.VariantType.Trim(), ignoreCase: true, out variant))
				throw new MetadataEditException($"Unknown SafeArray variant type '{options.VariantType}'.");
			ITypeDefOrRef? userType = null;
			if (!string.IsNullOrWhiteSpace(options.UserDefinedSubType))
				userType = ParseTypeDefOrRef(ctx, options.UserDefinedSubType!, "SafeArray user-defined subtype");
			return new SafeArrayMarshalType(variant, userType);
		}
		case NativeType.FixedArray:
		{
			var elem = ParseNativeElementType(options.ElementType, "fixed array element type");
			return new FixedArrayMarshalType(options.Size is { } sz ? checked((int)sz) : -1, elem);
		}
		case NativeType.Array:
		{
			var elem = ParseNativeElementType(options.ElementType, "array element type");
			return new ArrayMarshalType(
				elem,
				options.ParamNumber is { } pn ? checked((int)pn) : -1,
				options.NumElements is { } ne ? checked((int)ne) : -1,
				options.Flags is { } fl ? checked((int)fl) : -1);
		}
		case NativeType.CustomMarshaler:
		{
			ITypeDefOrRef? custType = null;
			if (!string.IsNullOrWhiteSpace(options.CustomMarshalerType))
				custType = ParseTypeDefOrRef(ctx, options.CustomMarshalerType!, "CustomMarshaler type");
			return new CustomMarshalType(options.Guid, options.NativeTypeName, custType, options.Cookie);
		}
		case NativeType.IUnknown:
		case NativeType.IDispatch:
		case NativeType.IntF:
			return new InterfaceMarshalType(nativeType, options.IidParamIndex is { } iid ? checked((int)iid) : -1);
		default:
			return new MarshalType(nativeType);
		}

		static NativeType ParseNativeElementType(string? text, string what)
		{
			if (string.IsNullOrWhiteSpace(text))
				return NativeType.NotInitialized;
			if (!Enum.TryParse<NativeType>(text.Trim(), ignoreCase: true, out var nt) ||
				nt == NativeType.End || nt == NativeType.RawBlob || nt == NativeType.Max)
				throw new MetadataEditException($"Unknown {what} '{text}'.");
			return nt;
		}
	}

	// ---------------------------------------------------------------------
	// Misc helpers
	// ---------------------------------------------------------------------

	private static MetadataEditResult Execute(LoadedAssembly? assembly, bool preserveRids, Mutation mutate) =>
		ExecuteCore(assembly, preserveRids, mutate, targetModule: null);

	private static MetadataEditResult ExecuteForToken(LoadedAssembly? assembly, int? tokenHint, bool preserveRids, Mutation mutate) =>
		ExecuteCore(assembly, preserveRids, mutate, targetModule: tokenHint is int token && assembly is not null
			? assembly.FindModuleForToken(token)
			: null);

	private static MetadataEditResult ExecuteForModule(LoadedAssembly? assembly, ModuleDef? module, bool preserveRids, Mutation mutate) =>
		ExecuteCore(assembly, preserveRids, mutate, targetModule: module);

	private static MetadataEditResult ExecuteCore(LoadedAssembly? assembly, bool preserveRids, Mutation mutate, ModuleDef? targetModule)
	{
		if (assembly is null)
			return MetadataEditResult.Fail("No assembly is loaded.");
		try
		{
			if (targetModule is not null && assembly.GetModuleIndex(targetModule) < 0)
				targetModule = assembly.FindModule(targetModule.Name?.String) ?? targetModule;
			var sourceModule = targetModule is not null && assembly.GetModuleIndex(targetModule) >= 0
				? targetModule
				: assembly.Module;
			var moduleIndex = assembly.GetModuleIndex(sourceModule);
			if (moduleIndex < 0)
				moduleIndex = 0;
			var currentBytes = CaptureSnapshot(assembly, sourceModule);
			var resolver = sourceModule.Context?.AssemblyResolver ?? assembly.Module.Context.AssemblyResolver;
			var creationOptions = new ModuleCreationOptions
			{
				Context = new ModuleContext(resolver),
				TryToLoadPdbFromDisk = false,
			};
			using var clone = ModuleDefMD.Load(currentBytes, creationOptions);
			CopyGenericParamKinds(sourceModule, clone);
			var ctx = new TypeNameParserContext(clone);
			var locator = mutate(clone, ctx);
			var bytes = Serialize(clone, preserveRids);
			assembly.ReplaceEditedModule(sourceModule, bytes);
			var updatedModule = moduleIndex < assembly.Modules.Count ? assembly.Modules[moduleIndex] : assembly.Module;
			SyncGenericParamKindsAfterReload(clone, updatedModule);
			var (token, fullName) = locator(updatedModule);
			return MetadataEditResult.Ok(token, fullName, bytes);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return MetadataEditResult.Fail(FormatError(ex));
		}
	}

	private static string FormatError(Exception ex)
	{
		if (ex is MetadataEditException or TypeNameParseException)
			return ex.Message;
		if (ex is ModuleWriterException)
		{
			var firstLine = (ex.Message ?? "Metadata write failed.").Split('\n')[0].Trim();
			if (firstLine.Contains("is not defined in this module", StringComparison.Ordinal) ||
				firstLine.Contains("still referenced", StringComparison.Ordinal) ||
				firstLine.Contains("was removed", StringComparison.Ordinal))
			{
				return "The entity is still referenced by this module and cannot be deleted cleanly: " + firstLine;
			}
			return "Metadata write failed: " + firstLine;
		}
		return $"Metadata edit failed: {ex.Message}";
	}

	private static byte[] Serialize(ModuleDef module, bool preserveRids)
	{
		using var stream = new MemoryStream();
		var options = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		options.MetadataOptions.Flags |= MetadataFlags.KeepOldMaxStack;
		if (preserveRids)
			options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
		EnsureGenericParamKindConstraints(module);
		module.Write(stream, options);
		if (stream.Length == 0)
			throw new MetadataEditException("Edited module serialized to zero bytes.");
		return stream.ToArray();
	}

	private static TypeSig ParseTypeSig(TypeNameParserContext ctx, string? text, string what, bool allowVoid)
	{
		if (string.IsNullOrWhiteSpace(text))
			throw new MetadataEditException($"{what} is required.");
		try
		{
			return ctx.ParseTypeSig(text, allowVoid);
		}
		catch (TypeNameParseException ex)
		{
			throw new MetadataEditException($"{what}: {ex.Message}");
		}
	}

	private static ITypeDefOrRef ParseTypeDefOrRef(TypeNameParserContext ctx, string text, string what)
	{
		var sig = ParseTypeSig(ctx, text, what, allowVoid: false);
		return ToTypeDefOrRef(sig) ?? throw new MetadataEditException($"{what} '{text}' cannot be used as a type reference.");
	}

	private static ITypeDefOrRef? ToTypeDefOrRef(TypeSig sig)
	{
		sig = sig.RemovePinnedAndModifiers();
		if (sig is TypeDefOrRefSig tdrSig)
			return tdrSig.TypeDefOrRef;
		if (sig is ByRefSig or PtrSig || sig is CorLibTypeSig { ElementType: ElementType.Void })
			return null;
		return new TypeSpecUser(sig);
	}

	private static string NormalizeTypeName(string? rawName, int genericParamCount)
	{
		var name = (rawName ?? "").Trim();
		if (name.Length == 0)
			throw new MetadataEditException("Type name cannot be empty.");
		foreach (var ch in name)
		{
			if (char.IsWhiteSpace(ch) || char.IsControl(ch) || ch is '.' or '/' or '+' or ':' or '<' or '>' or '(' or ')')
				throw new MetadataEditException($"Type name '{name}' contains invalid characters.");
		}
		var tick = name.IndexOf('`');
		if (tick >= 0)
		{
			if (tick == 0)
				throw new MetadataEditException("Type name before the generic arity suffix cannot be empty.");
			name = name[..tick];
		}
		if (genericParamCount > 0)
			name += "`" + genericParamCount.ToString(System.Globalization.CultureInfo.InvariantCulture);
		return name;
	}

	private static string ValidateMemberName(string? rawName, string kind)
	{
		var name = (rawName ?? "").Trim();
		if (name.Length == 0)
			throw new MetadataEditException($"{kind} name cannot be empty.");
		foreach (var ch in name)
		{
			if (char.IsControl(ch))
				throw new MetadataEditException($"{kind} name cannot contain control characters.");
			if (char.IsWhiteSpace(ch))
				throw new MetadataEditException($"{kind} name cannot contain whitespace.");
			if (ch is '/' or ':' or '<' or '>' or '(' or ')')
				throw new MetadataEditException($"{kind} name '{name}' contains invalid character '{ch}'.");
		}
		return name;
	}

	private static void ValidateNamespace(string ns, bool allowEmpty)
	{
		if (ns.Length == 0)
		{
			if (!allowEmpty)
				throw new MetadataEditException("Namespace cannot be empty.");
			return;
		}
		if (ns.StartsWith('.') || ns.EndsWith('.'))
			throw new MetadataEditException("Namespace cannot start or end with '.'.");
		foreach (var ch in ns)
		{
			if (char.IsControl(ch) || char.IsWhiteSpace(ch))
				throw new MetadataEditException("Namespace cannot contain whitespace or control characters.");
		}
		foreach (var segment in ns.Split('.'))
		{
			if (segment.Length == 0)
				throw new MetadataEditException("Namespace cannot contain empty segments.");
			if (!(char.IsLetter(segment[0]) || segment[0] == '_'))
				throw new MetadataEditException($"Namespace segment '{segment}' must start with a letter or underscore.");
			for (var i = 1; i < segment.Length; i++)
			{
				if (!(char.IsLetterOrDigit(segment[i]) || segment[i] == '_'))
					throw new MetadataEditException($"Namespace segment '{segment}' contains an invalid character '{segment[i]}'.");
			}
		}
	}

	private static bool ShouldCreateBody(MethodDef method)
	{
		var a = method.Attributes;
		var impl = method.ImplAttributes;
		if ((a & MethodAttributes.Abstract) != 0)
			return false;
		if ((a & MethodAttributes.PinvokeImpl) != 0)
			return false;
		if ((impl & MethodImplAttributes.CodeTypeMask) != MethodImplAttributes.IL)
			return false;
		if ((impl & MethodImplAttributes.InternalCall) != 0)
			return false;
		if ((impl & MethodImplAttributes.ManagedMask) != MethodImplAttributes.Managed)
			return false;
		return true;
	}

	private static CilBody CreateDefaultBody(TypeSig returnType)
	{
		var body = new CilBody { InitLocals = true };
		if (returnType.RemovePinnedAndModifiers() is CorLibTypeSig { ElementType: ElementType.Void })
		{
			body.MaxStack = 0;
			body.Instructions.Add(OpCodes.Ret.ToInstruction());
		}
		else
		{
			// C# compiler-compatible stub body: `throw null;` is valid IL for every return type.
			body.MaxStack = 1;
			body.Instructions.Add(OpCodes.Ldnull.ToInstruction());
			body.Instructions.Add(OpCodes.Throw.ToInstruction());
		}
		body.UpdateInstructionOffsets();
		return body;
	}

	private static void AssignRowIds(ModuleDef module, TypeDef type)
	{
		if (type.Rid == 0)
			module.UpdateRowId(type);
		if (type.ClassLayout is { } layout && layout.Rid == 0)
			module.UpdateRowId(layout);
		foreach (var gp in type.GenericParameters)
			if (gp.Rid == 0) module.UpdateRowId(gp);
		foreach (var ds in type.DeclSecurities)
			if (ds.Rid == 0) module.UpdateRowId(ds);
		foreach (var iface in type.Interfaces)
			if (iface.Rid == 0) module.UpdateRowId(iface);
		foreach (var field in type.Fields)
		{
			if (field.Rid == 0) module.UpdateRowId(field);
			if (field.Constant is { } c && c.Rid == 0) module.UpdateRowId(c);
			if (field.ImplMap is { } fim && fim.Rid == 0) module.UpdateRowId(fim);
		}
		foreach (var method in type.Methods)
		{
			if (method.Rid == 0) module.UpdateRowId(method);
			AssignChildRowIds(module, method);
		}
		foreach (var prop in type.Properties)
		{
			if (prop.Rid == 0) module.UpdateRowId(prop);
			if (prop.Constant is { } c && c.Rid == 0) module.UpdateRowId(c);
		}
		foreach (var evt in type.Events)
			if (evt.Rid == 0) module.UpdateRowId(evt);
		foreach (var nested in type.NestedTypes)
			AssignRowIds(module, nested);
	}

	private static void AssignChildRowIds(ModuleDef module, MethodDef method)
	{
		foreach (var p in method.ParamDefs)
			if (p.Rid == 0) module.UpdateRowId(p);
		foreach (var gp in method.GenericParameters)
			if (gp.Rid == 0) module.UpdateRowId(gp);
		foreach (var ds in method.DeclSecurities)
			if (ds.Rid == 0) module.UpdateRowId(ds);
		if (method.ImplMap is { } im && im.Rid == 0)
			module.UpdateRowId(im);
	}

	private static TypeDef? FindTypeByToken(ModuleDef module, int token)
	{
		foreach (var type in module.GetTypes())
		{
			if ((int)type.MDToken.Raw == token)
				return type;
		}
		return null;
	}

	private static (TypeDef Type, MethodDef Method)? FindMethodByToken(ModuleDef module, int token)
	{
		foreach (var type in module.GetTypes())
		{
			foreach (var method in type.Methods)
			{
				if ((int)method.MDToken.Raw == token)
					return (type, method);
			}
		}
		return null;
	}

	private static (TypeDef Type, FieldDef Field)? FindFieldByToken(ModuleDef module, int token)
	{
		foreach (var type in module.GetTypes())
		{
			foreach (var field in type.Fields)
			{
				if ((int)field.MDToken.Raw == token)
					return (type, field);
			}
		}
		return null;
	}

	private static (TypeDef Type, PropertyDef Property)? FindPropertyByToken(ModuleDef module, int token)
	{
		foreach (var type in module.GetTypes())
		{
			foreach (var prop in type.Properties)
			{
				if ((int)prop.MDToken.Raw == token)
					return (type, prop);
			}
		}
		return null;
	}

	private static (TypeDef Type, EventDef Event)? FindEventByToken(ModuleDef module, int token)
	{
		foreach (var type in module.GetTypes())
		{
			foreach (var evt in type.Events)
			{
				if ((int)evt.MDToken.Raw == token)
					return (type, evt);
			}
		}
		return null;
	}

	private static MethodDef? FindMethodInType(TypeDef type, int token) =>
		type.Methods.FirstOrDefault(m => (int)m.MDToken.Raw == token);

	private static TypeDef? FindTopLevelType(ModuleDef module, string ns, string name) =>
		module.Types.FirstOrDefault(t => t.DeclaringType is null &&
			string.Equals(t.Namespace?.String, ns, StringComparison.Ordinal) &&
			string.Equals(t.Name?.String, name, StringComparison.Ordinal));

	internal static string GetTypePathKey(TypeDef type)
	{
		if (type.DeclaringType is not null)
			return GetTypePathKey(type.DeclaringType) + "/" + (type.Name?.String ?? "");
		var ns = type.Namespace?.String ?? "";
		return string.IsNullOrEmpty(ns) ? type.Name?.String ?? "" : ns + "." + (type.Name?.String ?? "");
	}

	private static TypeDef? FindTypeByPath(ModuleDef module, string key) =>
		module.GetTypes().FirstOrDefault(t => string.Equals(GetTypePathKey(t), key, StringComparison.Ordinal));

	private static (int? Token, string? FullName) LocateMember(ModuleDef module, string typeKey, string name, HashSet<int> oldTokens, int classKind, int? preferToken = null)
	{
		var type = FindTypeByPath(module, typeKey);
		if (type is null)
			return (null, typeKey);
		switch (classKind)
		{
		case 1:
		{
			if (preferToken is { } pt && type.Methods.FirstOrDefault(m => (int)m.MDToken.Raw == pt) is { } pref)
				return ((int)pref.MDToken.Raw, typeKey);
			var matches = type.Methods.Where(m => string.Equals(m.Name?.String, name, StringComparison.Ordinal)).ToList();
			var fresh = matches.LastOrDefault(m => !oldTokens.Contains((int)m.MDToken.Raw));
			var chosen = fresh ?? matches.LastOrDefault();
			return (chosen is null ? null : (int)chosen.MDToken.Raw, typeKey);
		}
		case 2:
		{
			if (preferToken is { } pt && type.Fields.FirstOrDefault(f => (int)f.MDToken.Raw == pt) is { } pref)
				return ((int)pref.MDToken.Raw, typeKey);
			var matches = type.Fields.Where(f => string.Equals(f.Name?.String, name, StringComparison.Ordinal)).ToList();
			var fresh = matches.LastOrDefault(f => !oldTokens.Contains((int)f.MDToken.Raw));
			var chosen = fresh ?? matches.LastOrDefault();
			return (chosen is null ? null : (int)chosen.MDToken.Raw, typeKey);
		}
		case 3:
		{
			if (preferToken is { } pt && type.Properties.FirstOrDefault(p => (int)p.MDToken.Raw == pt) is { } pref)
				return ((int)pref.MDToken.Raw, typeKey);
			var matches = type.Properties.Where(p => string.Equals(p.Name?.String, name, StringComparison.Ordinal)).ToList();
			var fresh = matches.LastOrDefault(p => !oldTokens.Contains((int)p.MDToken.Raw));
			var chosen = fresh ?? matches.LastOrDefault();
			return (chosen is null ? null : (int)chosen.MDToken.Raw, typeKey);
		}
		case 4:
		{
			if (preferToken is { } pt && type.Events.FirstOrDefault(e => (int)e.MDToken.Raw == pt) is { } pref)
				return ((int)pref.MDToken.Raw, typeKey);
			var matches = type.Events.Where(e => string.Equals(e.Name?.String, name, StringComparison.Ordinal)).ToList();
			var fresh = matches.LastOrDefault(e => !oldTokens.Contains((int)e.MDToken.Raw));
			var chosen = fresh ?? matches.LastOrDefault();
			return (chosen is null ? null : (int)chosen.MDToken.Raw, typeKey);
		}
		default:
			return (null, typeKey);
		}
	}

	private static string JoinNamespace(string ns, string name) => string.IsNullOrEmpty(ns) ? name : ns + "." + name;

	private static bool BytesEqual(byte[] a, byte[] b)
	{
		if (a.Length != b.Length)
			return false;
		for (var i = 0; i < a.Length; i++)
			if (a[i] != b[i])
				return false;
		return true;
	}

	private static void UpdateTypeRefsAfterRename(ModuleDef module, TypeDef type, string oldNs, string oldName, string oldKey)
	{
		var isNested = type.DeclaringType is not null;
		var newNs = type.Namespace?.String ?? "";
		var newName = type.Name?.String ?? "";
		foreach (var tr in module.GetTypeRefs())
		{
			if (isNested)
			{
				var refKey = GetTypeRefPathKey(tr);
				if (string.Equals(refKey, oldKey, StringComparison.Ordinal))
				{
					tr.Name = newName;
					if (tr.DeclaringType is null)
						tr.Namespace = newNs;
				}
			}
			else if (tr.DeclaringType is null &&
				string.Equals(tr.Namespace?.String, oldNs, StringComparison.Ordinal) &&
				string.Equals(tr.Name?.String, oldName, StringComparison.Ordinal))
			{
				tr.Namespace = newNs;
				tr.Name = newName;
			}
		}
	}

	private static string GetTypeRefPathKey(TypeRef tr)
	{
		if (tr.DeclaringType is not null)
			return GetTypeRefPathKey(tr.DeclaringType) + "/" + (tr.Name?.String ?? "");
		var ns = tr.Namespace?.String ?? "";
		return string.IsNullOrEmpty(ns) ? tr.Name?.String ?? "" : ns + "." + (tr.Name?.String ?? "");
	}

	private static void UpdateMemberRefNames(ModuleDef module, TypeDef type, string oldName, string newName, bool isField)
	{
		var typeKey = GetTypePathKey(type);
		foreach (var mr in module.GetMemberRefs())
		{
			if (!string.Equals(mr.Name?.String, oldName, StringComparison.Ordinal))
				continue;
			string? declaringKey = null;
			switch (mr.Class)
			{
			case TypeDef td:
				declaringKey = GetTypePathKey(td);
				break;
			case TypeRef tr:
				declaringKey = GetTypeRefPathKey(tr);
				break;
			}
			if (!string.Equals(declaringKey, typeKey, StringComparison.Ordinal))
				continue;
			var isFieldRef = mr.MethodSig is null;
			if (isFieldRef == isField)
				mr.Name = newName;
		}
	}

	private static List<string> FindIlReferencesToMethod(ModuleDef module, MethodDef removed)
	{
		var result = new List<string>();
		foreach (var type in module.GetTypes())
		{
			foreach (var method in type.Methods)
			{
				if (method.Body is not { } body)
					continue;
				var references = false;
				foreach (var instr in body.Instructions)
				{
					var operand = instr.Operand;
					if (operand is MethodDef md && ReferenceEquals(md, removed))
					{
						references = true;
						break;
					}
					if (operand is MethodSpec ms && ReferenceEquals(ms.Method, removed))
					{
						references = true;
						break;
					}
				}
				if (references)
					result.Add(DisplayFormatter.FormatMethodSignature(removed) + " referenced in " + method.FullName);
			}
		}
		return result;
	}

	private static List<string> FindIlReferencesToField(ModuleDef module, FieldDef removed)
	{
		var result = new List<string>();
		foreach (var type in module.GetTypes())
		{
			foreach (var method in type.Methods)
			{
				if (method.Body is not { } body)
					continue;
				var references = false;
				foreach (var instr in body.Instructions)
				{
					if (instr.Operand is FieldDef fd && ReferenceEquals(fd, removed))
					{
						references = true;
						break;
					}
				}
				if (references)
					result.Add(removed.FullName + " referenced in " + method.FullName);
			}
		}
		return result;
	}
}
