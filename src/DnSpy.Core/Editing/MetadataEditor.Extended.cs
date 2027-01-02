using dnlib.DotNet;
using dnlib.DotNet.Writer;
using dnlib.PE;

namespace DnSpy.Core;

public sealed partial class MetadataEditor
{
	private static void CopyGenericParamKinds(ModuleDef sourceModule, ModuleDef targetModule)
	{
		try
		{
			var importer = new Importer(targetModule, ImporterOptions.TryToUseDefs | ImporterOptions.TryToUseExistingAssemblyRefs);
			void CopyKinds(IList<GenericParam> source, IList<GenericParam> target)
			{
				for (var i = 0; i < source.Count && i < target.Count; i++)
				{
					if (source[i].Kind is { } kind)
					{
						try { target[i].Kind = importer.Import(kind); }
						catch { target[i].Kind = kind; }
					}
				}
			}
			foreach (var sourceType in sourceModule.GetTypes())
			{
				var key = GetTypePathKey(sourceType);
				var targetType = FindTypeByPath(targetModule, key);
				if (targetType is null)
					continue;
				CopyKinds(sourceType.GenericParameters, targetType.GenericParameters);
				foreach (var sourceMethod in sourceType.Methods)
				{
					var targetMethod = targetType.Methods.FirstOrDefault(m => m.MDToken.Raw != 0 && m.MDToken.Raw == sourceMethod.MDToken.Raw)
						?? targetType.Methods.FirstOrDefault(m => string.Equals(m.Name?.String, sourceMethod.Name?.String, StringComparison.Ordinal) &&
							(m.MethodSig?.Params.Count ?? -1) == (sourceMethod.MethodSig?.Params.Count ?? -1));
					if (targetMethod is not null)
						CopyKinds(sourceMethod.GenericParameters, targetMethod.GenericParameters);
				}
			}
		}
		catch
		{
		}
	}

	/// <summary>
	/// GenericParam.Kind is only serialized by legacy v1.1 metadata; modern modules drop it on
	/// write. Restore the live dnlib Kind values after a clone reload so edits round-trip through
	/// the model until saved/loaded externally.
	/// </summary>
	private static void SyncGenericParamKindsAfterReload(ModuleDef sourceModule, ModuleDef targetModule)
	{
		try
		{
			var importer = new Importer(targetModule, ImporterOptions.TryToUseDefs | ImporterOptions.TryToUseExistingAssemblyRefs);
			void CopyKinds(IList<GenericParam> source, IList<GenericParam> target)
			{
				for (var i = 0; i < source.Count && i < target.Count; i++)
				{
					if (source[i].Kind is { } kind)
					{
						try { target[i].Kind = importer.Import(kind); }
						catch { target[i].Kind = kind; }
					}
				}
			}
			foreach (var sourceType in sourceModule.GetTypes())
			{
				var key = GetTypePathKey(sourceType);
				var targetType = FindTypeByPath(targetModule, key);
				if (targetType is null)
					continue;
				CopyKinds(sourceType.GenericParameters, targetType.GenericParameters);
				foreach (var sourceMethod in sourceType.Methods)
				{
					var targetMethod = targetType.Methods.FirstOrDefault(m => m.MDToken.Raw != 0 && m.MDToken.Raw == sourceMethod.MDToken.Raw)
						?? targetType.Methods.FirstOrDefault(m => string.Equals(m.Name?.String, sourceMethod.Name?.String, StringComparison.Ordinal) &&
							(m.MethodSig?.Params.Count ?? -1) == (sourceMethod.MethodSig?.Params.Count ?? -1));
					if (targetMethod is not null)
						CopyKinds(sourceMethod.GenericParameters, targetMethod.GenericParameters);
				}
			}
		}
		catch
		{
			// best-effort compatibility restore
		}
	}


	/// <summary>
	/// v2 metadata has no GenericParam.Kind column; dnlib drops it on write. Emit an equivalent
	/// GenericParamConstraint when one is not already present so the kind survives save/reload.
	/// </summary>
	internal static void EnsureGenericParamKindConstraints(ModuleDef module)
	{
		if (module is null)
			return;
		var tablesVersion = module.TablesHeaderVersion ?? 0x0200;
		if (tablesVersion < 0x0200)
			return;
		var comparer = new SigComparer();
		void Apply(IList<GenericParam> genericParameters)
		{
			foreach (var gp in genericParameters)
			{
				if (gp.Kind is null)
					continue;
				var hasEquivalent = false;
				foreach (var existing in gp.GenericParamConstraints)
				{
					var constraintType = existing.Constraint;
					if (constraintType is null)
						continue;
					try
					{
						if (comparer.Equals(constraintType, gp.Kind))
						{
							hasEquivalent = true;
							break;
						}
					}
					catch
					{
					}
					try
					{
						if (string.Equals(constraintType.FullName, gp.Kind.FullName, StringComparison.Ordinal))
						{
							hasEquivalent = true;
							break;
						}
					}
					catch
					{
					}
				}
				if (hasEquivalent)
					continue;
				try
				{
					if (string.Equals(gp.Kind.FullName, "System.ValueType", StringComparison.Ordinal))
						gp.Flags |= GenericParamAttributes.NotNullableValueTypeConstraint;
				}
				catch
				{
				}
				var constraint = new GenericParamConstraintUser(gp.Kind);
				gp.GenericParamConstraints.Add(constraint);
				if (constraint.Rid == 0)
					module.UpdateRowId(constraint);
			}
		}

		foreach (var type in module.GetTypes())
		{
			Apply(type.GenericParameters);
			foreach (var method in type.Methods)
				Apply(method.GenericParameters);
		}
	}

	/// <summary>Serializes a clone module while preserving existing rows (used by merge validation).</summary>
	internal static byte[] SerializeClone(ModuleDef module)
	{
		using var stream = new MemoryStream();
		var options = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		options.MetadataOptions.Flags |= MetadataFlags.PreserveAll | MetadataFlags.KeepOldMaxStack;
		EnsureGenericParamKindConstraints(module);
		module.Write(stream, options);
		if (stream.Length == 0)
			throw new MetadataEditException("Edited module serialized to zero bytes.");
		return stream.ToArray();
	}

	/// <summary>Merges a source module into a clone of the loaded assembly, validates and swaps it.</summary>
	public MetadataEditResult MergeWithAssembly(LoadedAssembly assembly, byte[] sourceModuleBytes, byte[]? sourcePdbBytes = null) =>
		new ModuleMerger().Merge(assembly, sourceModuleBytes, sourcePdbBytes);

	/// <summary>Snapshot of all modules of a (possibly multi-module) assembly for undo/redo.</summary>
	public sealed record AssemblySnapshot(
		IReadOnlyList<byte[]> ModuleBytes,
		IReadOnlyList<string> ModulePaths,
		bool HadInMemoryEdits,
		bool WasDirty);

	/// <summary>Captures every module's current serialized image plus dirty/in-memory flags.</summary>
	public static AssemblySnapshot CaptureAssemblySnapshot(LoadedAssembly assembly)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		var bytes = assembly.GetCurrentModuleImages().Select(b => b.ToArray()).ToArray();
		var paths = assembly.Modules.Select(m => assembly.GetModulePath(m)).ToArray();
		return new AssemblySnapshot(bytes, paths, assembly.HasInMemoryEdits, assembly.IsDirty);
	}

	/// <summary>Restores a multi-module snapshot and its dirty/in-memory flags.</summary>
	public static void RestoreAssemblySnapshot(LoadedAssembly assembly, AssemblySnapshot snapshot)
	{
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(snapshot);
		var modulePaths = snapshot.ModulePaths;
		if (modulePaths.Count == snapshot.ModuleBytes.Count)
		{
			// Save As adopts the new assembly path; keep restored module paths relative to it.
			var currentDir = Path.GetDirectoryName(assembly.Path) ?? ".";
			var remapped = new string[modulePaths.Count];
			for (var i = 0; i < modulePaths.Count; i++)
			{
				if (i == 0)
				{
					remapped[i] = assembly.Path;
					continue;
				}
				var fileName = Path.GetFileName(modulePaths[i]);
				if (string.IsNullOrWhiteSpace(fileName))
					fileName = (assembly.Assembly?.Name?.String ?? "module") + ".netmodule";
				remapped[i] = Path.Combine(currentDir, fileName);
			}
			modulePaths = remapped;
		}
		assembly.ReplaceModules(snapshot.ModuleBytes, modulePaths);
		if (!snapshot.HadInMemoryEdits)
			assembly.ClearInMemoryEdits();
		assembly.IsDirty = snapshot.WasDirty;
	}

	/// <summary>Applies assembly custom attributes/declarative security during Create Assembly.</summary>
	internal static void ApplyAssemblyCreationMetadata(ModuleDef module, AssemblyDef assembly, CreateAssemblyOptions options)
	{
		ArgumentNullException.ThrowIfNull(module);
		ArgumentNullException.ThrowIfNull(assembly);
		ArgumentNullException.ThrowIfNull(options);
		var ctx = new TypeNameParserContext(module);
		if (options.CustomAttributes is not null)
			ApplyCustomAttributes(module, ctx, assembly.CustomAttributes, new List<CustomAttribute>(), options.CustomAttributes, null, null);
		if (options.DeclSecurities is not null)
			ApplyDeclSecurities(module, ctx, assembly.DeclSecurities, new List<DeclSecurity>(), options.DeclSecurities, null, null);
	}

	// ---------------------------------------------------------------------
	// NetModule <-> Assembly conversion (fmr. ModuleCommands.cs)
	// ---------------------------------------------------------------------

	/// <summary>Converts a netmodule (no AssemblyDef) into a single-module assembly (DLL manifest module).</summary>
	public MetadataEditResult ConvertNetModuleToAssembly(LoadedAssembly assembly) =>
		Execute(assembly, preserveRids: true, (module, ctx) =>
		{
			if (module.Assembly is not null)
				throw new MetadataEditException($"Module '{module.Name}' already belongs to assembly '{module.Assembly.Name}'.");
			ModuleUtils.AddToNewAssemblyDef(module, ModuleKind.Dll, out _);
			return md => (null, md.Assembly?.FullName);
		});

	/// <summary>
	/// Converts a single-module assembly into a standalone netmodule. Multi-module assemblies are
	/// rejected (baseline single-manifest-module rule).
	/// </summary>
	public MetadataEditResult ConvertAssemblyToNetModule(LoadedAssembly assembly)
	{
		if (assembly is null)
			return MetadataEditResult.Fail("No assembly is loaded.");
		if (assembly.Modules.Count != 1)
			return MetadataEditResult.Fail("Only a single-module assembly can be converted to a netmodule. Remove the other modules first.");
		if (assembly.Assembly is null)
			return MetadataEditResult.Fail($"Module '{assembly.Module.Name}' has no assembly manifest to convert.");
		return Execute(assembly, preserveRids: true, (module, ctx) =>
		{
			var asm = module.Assembly ?? throw new MetadataEditException($"Module '{module.Name}' has no assembly manifest to convert.");
			if (asm.Modules.Count != 1 || !ReferenceEquals(asm.ManifestModule, module))
				throw new MetadataEditException("Only a single-module assembly can be converted to a netmodule. Remove the other modules first.");
			var moduleName = module.Name?.String ?? "";
			ModuleUtils.WriteNewModuleKind(module, ModuleKind.NetModule, out _);
			asm.Modules.Remove(module);
			return md => (null, moduleName);
		});
	}

	// ---------------------------------------------------------------------
	// Multi-module assembly operations (Add / Remove netmodule)
	// ---------------------------------------------------------------------

	private sealed record ModuleImageData(byte[] Bytes, string Path);

	private static List<ModuleImageData> GetModuleImageData(LoadedAssembly assembly)
	{
		var images = assembly.GetCurrentModuleImages();
		var result = new List<ModuleImageData>(images.Count);
		for (var i = 0; i < images.Count; i++)
			result.Add(new ModuleImageData(images[i].ToArray(), assembly.GetModulePath(assembly.Modules[i])));
		return result;
	}

	private static byte[] CreateNetModuleBytes(CreateNetModuleOptions options, out string moduleName)
	{
		ArgumentNullException.ThrowIfNull(options);
		moduleName = ValidateNewModuleNameForModule(options.Name);
		var module = ModuleUtils.CreateModule(moduleName, options.Mvid, options.ClrVersion, ModuleKind.NetModule);
		module.Types.Add(new TypeDefUser("<Module>"));
		var bytes = ModuleUtils.SerializeModule(module, preserveAll: false, moduleKindOverride: ModuleKind.NetModule);
		if (bytes.Length == 0)
			throw new MetadataEditException("New netmodule serialized to zero bytes.");
		return bytes;
	}

	private static string ValidateNewModuleNameForModule(string? name)
	{
		var trimmed = (name ?? "").Trim();
		if (trimmed.Length == 0)
			throw new MetadataEditException("NetModule name cannot be empty.");
		if (trimmed is "." or ".." || trimmed.IndexOfAny(new[] { '/', '\\', ':', '*', '?', '"', '<', '>', '|' }) >= 0)
			throw new MetadataEditException($"NetModule name '{trimmed}' contains invalid characters.");
		return trimmed;
	}

	private static void ValidateModuleImages(IReadOnlyList<ModuleImageData> images, bool requireAssembly)
	{
		if (images.Count == 0)
			throw new MetadataEditException("An assembly must contain at least one module.");
		var options = new ModuleCreationOptions { TryToLoadPdbFromDisk = false };
		var loaded = new List<ModuleDefMD>();
		try
		{
			for (var i = 0; i < images.Count; i++)
			{
				var module = ModuleDefMD.Load(images[i].Bytes, options);
				loaded.Add(module);
				if (i == 0)
				{
					if (requireAssembly && module.Assembly is null)
						throw new MetadataEditException("The manifest module has no assembly definition.");
				}
				else if (module.Assembly is not null)
				{
					throw new MetadataEditException($"Module '{module.Name}' is an assembly, not a netmodule.");
				}
				else if (module.Kind != ModuleKind.NetModule)
				{
					throw new MetadataEditException($"Module '{module.Name}' is not a netmodule.");
				}
			}
			// Serialize validation on clones to make sure the combined metadata is writable.
			for (var i = 0; i < loaded.Count; i++)
			{
				ModuleUtils.SerializeModule(loaded[i], preserveAll: true,
					moduleKindOverride: i == 0 ? null : ModuleKind.NetModule);
			}
		}
		catch (MetadataEditException)
		{
			throw;
		}
		catch (Exception ex)
		{
			throw new MetadataEditException("Invalid multi-module assembly image: " + ex.Message);
		}
		finally
		{
			foreach (var module in loaded)
				module.Dispose();
		}
	}

	/// <summary>Adds a new empty netmodule to the assembly (manifest module is the first module).</summary>
	public MetadataEditResult AddNewNetModuleToAssembly(LoadedAssembly assembly, CreateNetModuleOptions options)
	{
		if (assembly is null)
			return MetadataEditResult.Fail("No assembly is loaded.");
		try
		{
			if (assembly.Assembly is null)
				return MetadataEditResult.Fail("Only an assembly can contain additional modules.");
			var images = GetModuleImageData(assembly);
			var name = ValidateNewModuleNameForModule(options.Name);
			var newBytes = CreateNetModuleBytes(options, out _);
			var nameWithExt = name.EndsWith(".netmodule", StringComparison.OrdinalIgnoreCase) ||
				name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ? name : name + ".netmodule";
			var newPath = Path.Combine(Path.GetDirectoryName(assembly.Path) ?? ".", nameWithExt);
			images.Add(new ModuleImageData(newBytes, newPath));
			ValidateModuleImages(images, requireAssembly: true);
			assembly.ReplaceModules(images.Select(i => i.Bytes).ToArray(), images.Select(i => i.Path).ToArray());
			return MetadataEditResult.Ok(null, name);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return MetadataEditResult.Fail(FormatError(ex));
		}
	}

	/// <summary>Adds a new netmodule with explicit name/MVID/CLR version.</summary>
	public MetadataEditResult AddNewNetModuleToAssembly(LoadedAssembly assembly, string name, Guid mvid, ClrVersion clrVersion = ClrVersion.DefaultVersion) =>
		AddNewNetModuleToAssembly(assembly, new CreateNetModuleOptions { Name = name, Mvid = mvid, ClrVersion = clrVersion });

	/// <summary>Alias for <see cref="AddExistingNetModuleToAssembly"/> (baseline ModuleCommands naming).</summary>
	public MetadataEditResult AddNetModuleToAssembly(LoadedAssembly assembly, string netModulePath) =>
		AddExistingNetModuleToAssembly(assembly, netModulePath);

	/// <summary>Alias for <see cref="AddNewNetModuleToAssembly"/>.</summary>
	public MetadataEditResult AddNetModuleToAssembly(LoadedAssembly assembly, CreateNetModuleOptions options) =>
		AddNewNetModuleToAssembly(assembly, options);

	/// <summary>Alias for <see cref="RemoveNetModuleFromAssembly"/>.</summary>
	public MetadataEditResult RemoveNetModule(LoadedAssembly assembly, string moduleName) =>
		RemoveNetModuleFromAssembly(assembly, moduleName);

	/// <summary>Adds an existing netmodule file to the assembly.</summary>
	public MetadataEditResult AddExistingNetModuleToAssembly(LoadedAssembly assembly, string netModulePath)
	{
		if (assembly is null)
			return MetadataEditResult.Fail("No assembly is loaded.");
		try
		{
			if (assembly.Assembly is null)
				return MetadataEditResult.Fail("Only an assembly can contain additional modules.");
			if (string.IsNullOrWhiteSpace(netModulePath))
				return MetadataEditResult.Fail("NetModule path is required.");
			var fullPath = Path.GetFullPath(netModulePath);
			if (!File.Exists(fullPath))
				return MetadataEditResult.Fail($"NetModule file not found: {fullPath}");
			var bytes = File.ReadAllBytes(fullPath);
			return AddNetModuleToAssembly(assembly, bytes, fullPath);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return MetadataEditResult.Fail(FormatError(ex));
		}
	}

	/// <summary>Adds netmodule bytes to the assembly (validates kind, duplicates and writability on a clone first).</summary>
	public MetadataEditResult AddNetModuleToAssembly(LoadedAssembly assembly, byte[] netModuleBytes, string? path = null)
	{
		if (assembly is null)
			return MetadataEditResult.Fail("No assembly is loaded.");
		try
		{
			if (assembly.Assembly is null)
				return MetadataEditResult.Fail("Only an assembly can contain additional modules.");
			if (netModuleBytes is null || netModuleBytes.Length == 0)
				return MetadataEditResult.Fail("NetModule bytes are required.");
			ModuleDefMD? probe = null;
			try
			{
				probe = ModuleDefMD.Load(netModuleBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
				if (probe.Assembly is not null || probe.Kind != ModuleKind.NetModule)
					return MetadataEditResult.Fail("The selected file is not a netmodule.");
				var probeName = probe.Name?.String ?? "";
				if (assembly.Modules.Any(m => string.Equals(m.Name?.String, probeName, StringComparison.OrdinalIgnoreCase)))
					return MetadataEditResult.Fail($"A module named '{probeName}' is already part of this assembly.");
			}
			catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
			{
				return MetadataEditResult.Fail($"Could not load netmodule: {ex.Message}");
			}
			finally
			{
				probe?.Dispose();
			}
			var images = GetModuleImageData(assembly);
			var name = Path.GetFileName(path ?? "");
			if (string.IsNullOrWhiteSpace(name))
			{
				using var probe2 = ModuleDefMD.Load(netModuleBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
				name = probe2.Name?.String ?? "module.netmodule";
			}
			var fullPath = !string.IsNullOrWhiteSpace(path)
				? Path.GetFullPath(path)
				: Path.Combine(Path.GetDirectoryName(assembly.Path) ?? ".", name);
			images.Add(new ModuleImageData(netModuleBytes.ToArray(), fullPath));
			ValidateModuleImages(images, requireAssembly: true);
			assembly.ReplaceModules(images.Select(i => i.Bytes).ToArray(), images.Select(i => i.Path).ToArray());
			return MetadataEditResult.Ok(null, name);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return MetadataEditResult.Fail(FormatError(ex));
		}
	}

	/// <summary>Removes a non-manifest netmodule from the assembly. The manifest module cannot be removed.</summary>
	public MetadataEditResult RemoveNetModuleFromAssembly(LoadedAssembly assembly, string moduleNameOrPath)
	{
		if (assembly is null)
			return MetadataEditResult.Fail("No assembly is loaded.");
		try
		{
			if (assembly.Assembly is null)
				return MetadataEditResult.Fail("The module has no assembly manifest.");
			if (assembly.Modules.Count <= 1)
				return MetadataEditResult.Fail("The assembly has no additional netmodules to remove.");
			var wanted = (moduleNameOrPath ?? "").Trim();
			if (wanted.Length == 0)
				return MetadataEditResult.Fail("Module name is required.");
			var index = -1;
			for (var i = 1; i < assembly.Modules.Count; i++)
			{
				var module = assembly.Modules[i];
				if (string.Equals(module.Name?.String, wanted, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(Path.GetFileName(assembly.GetModulePath(module)), wanted, StringComparison.OrdinalIgnoreCase) ||
					string.Equals(Path.GetFullPath(assembly.GetModulePath(module)), TryGetFullPath(wanted), StringComparison.OrdinalIgnoreCase))
				{
					index = i;
					break;
				}
			}
			if (index < 0)
				return MetadataEditResult.Fail($"NetModule '{wanted}' is not part of this assembly.");
			var removedName = assembly.Modules[index].Name?.String ?? wanted;
			var images = GetModuleImageData(assembly);
			images.RemoveAt(index);
			ValidateModuleImages(images, requireAssembly: true);
			assembly.ReplaceModules(images.Select(i => i.Bytes).ToArray(), images.Select(i => i.Path).ToArray());
			return MetadataEditResult.Ok(null, removedName);
		}
		catch (Exception ex) when (ex is not OutOfMemoryException and not StackOverflowException)
		{
			return MetadataEditResult.Fail(FormatError(ex));
		}
	}

	private static string TryGetFullPath(string path)
	{
		try { return Path.GetFullPath(path); }
		catch { return path; }
	}
}
