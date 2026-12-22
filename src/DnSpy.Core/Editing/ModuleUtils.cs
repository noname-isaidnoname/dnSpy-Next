using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using dnlib.PE;

namespace DnSpy.Core;

/// <summary>CLR runtime version presets used when creating modules/assemblies (fmr. dnSpy.AsmEditor ClrVersion).</summary>
public enum ClrVersion
{
	Unknown,
	CLR10,
	CLR11,
	CLR20,
	CLR40,
	DefaultVersion = CLR40,
}

/// <summary>CorLib reference and metadata/CLR header values for a <see cref="ClrVersion"/>.</summary>
public sealed class ClrVersionValues
{
	public static readonly ClrVersionValues CLR10 = new(ClrVersion.CLR10, 0x00020000, 0x0100, MDHeaderRuntimeVersion.MS_CLR_10, AssemblyRefUser.CreateMscorlibReferenceCLR10());
	public static readonly ClrVersionValues CLR11 = new(ClrVersion.CLR11, 0x00020000, 0x0100, MDHeaderRuntimeVersion.MS_CLR_11, AssemblyRefUser.CreateMscorlibReferenceCLR11());
	public static readonly ClrVersionValues CLR20 = new(ClrVersion.CLR20, 0x00020005, 0x0200, MDHeaderRuntimeVersion.MS_CLR_20, AssemblyRefUser.CreateMscorlibReferenceCLR20());
	public static readonly ClrVersionValues CLR40 = new(ClrVersion.CLR40, 0x00020005, 0x0200, MDHeaderRuntimeVersion.MS_CLR_40, AssemblyRefUser.CreateMscorlibReferenceCLR40());

	public static readonly ClrVersionValues[] AllVersions = [CLR10, CLR11, CLR20, CLR40];

	public static ClrVersionValues? GetValues(ClrVersion clrVersion) => clrVersion switch
	{
		ClrVersion.CLR10 => CLR10,
		ClrVersion.CLR11 => CLR11,
		ClrVersion.CLR20 => CLR20,
		ClrVersion.CLR40 => CLR40,
		_ => null,
	};

	public static ClrVersionValues? Find(uint cor20HeaderRuntimeVersion, ushort tablesHeaderVersion, string? runtimeVersion)
	{
		foreach (var values in AllVersions)
		{
			if (values.Cor20HeaderRuntimeVersion == cor20HeaderRuntimeVersion &&
				values.TablesHeaderVersion == tablesHeaderVersion &&
				values.RuntimeVersion == runtimeVersion)
				return values;
		}
		return null;
	}

	public ClrVersionValues(ClrVersion clrVersion, uint cor20HeaderRuntimeVersion, ushort tablesHeaderVersion, string runtimeVersion, AssemblyRef corLibRef)
	{
		ClrVersion = clrVersion;
		Cor20HeaderRuntimeVersion = cor20HeaderRuntimeVersion;
		TablesHeaderVersion = tablesHeaderVersion;
		RuntimeVersion = runtimeVersion;
		CorLibRef = corLibRef;
	}

	public ClrVersion ClrVersion { get; }
	public uint Cor20HeaderRuntimeVersion { get; }
	public ushort TablesHeaderVersion { get; }
	public string RuntimeVersion { get; }
	public AssemblyRef CorLibRef { get; }

	public AssemblyRef CreateCorLibReference() => ClrVersion switch
	{
		ClrVersion.CLR10 => AssemblyRefUser.CreateMscorlibReferenceCLR10(),
		ClrVersion.CLR11 => AssemblyRefUser.CreateMscorlibReferenceCLR11(),
		ClrVersion.CLR20 => AssemblyRefUser.CreateMscorlibReferenceCLR20(),
		_ => AssemblyRefUser.CreateMscorlibReferenceCLR40(),
	};
}

/// <summary>Module/assembly creation and conversion helpers (ported from dnSpy.AsmEditor ModuleUtils).</summary>
public static class ModuleUtils
{
	public static ModuleDef CreateNetModule(string name, Guid mvid, ClrVersion clrVersion) =>
		CreateModule(name, mvid, clrVersion, ModuleKind.NetModule);

	public static ModuleDef CreateModule(string name, Guid mvid, ClrVersion clrVersion, ModuleKind kind, ModuleDef? existingModule = null)
	{
		var module = CreateModuleDef(name, mvid, clrVersion, existingModule);
		module.Kind = kind;
		module.Characteristics = Characteristics.Bit32Machine | Characteristics.ExecutableImage;
		if (kind == ModuleKind.Dll || kind == ModuleKind.NetModule)
			module.Characteristics |= Characteristics.Dll;
		module.DllCharacteristics = DllCharacteristics.TerminalServerAware | DllCharacteristics.NoSeh | DllCharacteristics.NxCompat | DllCharacteristics.DynamicBase;
		return module;
	}

	public static ModuleDef CreateAssemblyModule(string name, Guid mvid, ClrVersion clrVersion) =>
		CreateModule(name, mvid, clrVersion, ModuleKind.Dll);

	private static ModuleDef CreateModuleDef(string name, Guid mvid, ClrVersion clrVersion, ModuleDef? existingModule)
	{
		var clrValues = ClrVersionValues.GetValues(clrVersion) ?? throw new ArgumentException($"Unknown CLR version '{clrVersion}'.", nameof(clrVersion));
		ModuleDef module;
		if (existingModule is null)
		{
			module = new ModuleDefUser(name, mvid, clrValues.CorLibRef);
		}
		else
		{
			module = existingModule;
			module.Name = name;
			module.Mvid = mvid;
			OverwriteAssembly(module.CorLibTypes.AssemblyRef, clrValues.CorLibRef);
		}
		module.UpdateRowId(module);
		module.RuntimeVersion = clrValues.RuntimeVersion;
		module.Cor20HeaderRuntimeVersion = clrValues.Cor20HeaderRuntimeVersion;
		module.TablesHeaderVersion = clrValues.TablesHeaderVersion;
		module.Location = string.Empty;
		return module;
	}

	private static void OverwriteAssembly(AssemblyRef dst, AssemblyRef src)
	{
		dst.Name = src.Name;
		dst.Version = src.Version;
		dst.PublicKeyOrToken = src.PublicKeyOrToken;
		dst.Culture = src.Culture;
		dst.Attributes = src.Attributes;
		dst.Hash = src.Hash;
	}

	public static AssemblyDef AddToNewAssemblyDef(ModuleDef module, ModuleKind moduleKind, out Characteristics characteristics)
	{
		var asmDef = (AssemblyDef)module.UpdateRowId(new AssemblyDefUser(GetAssemblyName(module)));
		asmDef.Modules.Add(module);
		WriteNewModuleKind(module, moduleKind, out characteristics);
		return asmDef;
	}

	public static string GetAssemblyName(ModuleDef module)
	{
		string name = module.Name?.String ?? "";
		if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
			name = name[..^4];
		else if (name.EndsWith(".netmodule", StringComparison.OrdinalIgnoreCase))
			name = name[..^10];
		if (!string.IsNullOrWhiteSpace(name))
			return name;
		return module.Name?.String ?? "Module";
	}

	public static void WriteNewModuleKind(ModuleDef module, ModuleKind moduleKind, out Characteristics characteristics)
	{
		module.Kind = moduleKind;
		characteristics = module.Characteristics;
		module.Characteristics = CharacteristicsHelper.GetCharacteristics(module.Characteristics, moduleKind);
	}

	public static Characteristics GetAssemblyCharacteristics(ModuleKind moduleKind, Characteristics current)
	{
		var characteristics = current | Characteristics.Bit32Machine | Characteristics.ExecutableImage;
		if (moduleKind is ModuleKind.Dll or ModuleKind.NetModule)
			characteristics |= Characteristics.Dll;
		else
			characteristics &= ~Characteristics.Dll;
		return characteristics;
	}

	/// <summary>
	/// Serializes a module to PE bytes. Non-manifest modules of a multi-module assembly are
	/// temporarily detached from the assembly so dnlib emits a real netmodule (no Assembly row).
	/// </summary>
	/// <summary>
	/// Adds File table rows for sibling netmodules to a manifest module writer. dnlib has no
	/// public API for File rows that aren't linked resources; this invokes its protected
	/// Metadata.AddFile during the writer event before metadata tables are finalized.
	/// </summary>
	internal static void AddManifestFileRows(ModuleWriterOptionsBase options, IReadOnlyList<FileDef> files)
	{
		ArgumentNullException.ThrowIfNull(options);
		if (files is null || files.Count == 0)
			return;
		options.WriterEvent += (_, e) =>
		{
			if (e.Event != ModuleWriterEvent.MDMemberDefsInitialized)
				return;
			var addFile = typeof(dnlib.DotNet.Writer.Metadata).GetMethod("AddFile", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
				?? throw new InvalidOperationException("dnlib Metadata.AddFile was not found.");
			foreach (var file in files)
			{
				try
				{
					addFile.Invoke(e.Writer.Metadata, new object[] { file });
				}
				catch (System.Reflection.TargetInvocationException ex) when (ex.InnerException is not null)
				{
					throw ex.InnerException;
				}
			}
		};
	}

	public static byte[] SerializeModule(ModuleDef module, bool preserveAll = true, bool keepOldMaxStack = false, ModuleKind? moduleKindOverride = null, Action<ModuleWriterOptions>? configure = null)
	{
		ArgumentNullException.ThrowIfNull(module);
		AssemblyDef? ownerAssembly = null;
		int ownerIndex = -1;
		var asm = module.Assembly;
		var needsDetach = asm is not null &&
			!module.IsManifestModule &&
			moduleKindOverride == ModuleKind.NetModule;
		if (needsDetach && asm is not null)
		{
			ownerAssembly = asm;
			ownerIndex = asm.Modules.IndexOf(module);
			asm.Modules.Remove(module);
		}
		try
		{
			using var stream = new MemoryStream();
			var options = new ModuleWriterOptions(module)
			{
				Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
			};
			if (preserveAll)
				options.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
			if (keepOldMaxStack)
				options.MetadataOptions.Flags |= MetadataFlags.KeepOldMaxStack;
			if (moduleKindOverride is { } kind)
				options.ModuleKind = kind;
			configure?.Invoke(options);
			MetadataEditor.EnsureGenericParamKindConstraints(module);
			module.Write(stream, options);
			if (stream.Length == 0)
				throw new InvalidOperationException("Module serialized to zero bytes.");
			return stream.ToArray();
		}
		finally
		{
			if (ownerAssembly is not null)
			{
				if (ownerIndex >= 0 && ownerIndex <= ownerAssembly.Modules.Count)
					ownerAssembly.Modules.Insert(ownerIndex, module);
				else
					ownerAssembly.Modules.Add(module);
			}
		}
	}
}

/// <summary>PE Characteristics helpers (ported from dnSpy.AsmEditor CharacteristicsHelper).</summary>
public static class CharacteristicsHelper
{
	public static Characteristics GetCharacteristics(Characteristics characteristics, ModuleKind moduleKind)
	{
		if (moduleKind == ModuleKind.Dll || moduleKind == ModuleKind.NetModule)
			characteristics |= Characteristics.Dll;
		else
			characteristics &= ~Characteristics.Dll;
		return characteristics;
	}

	public static Characteristics GetCharacteristics(Characteristics characteristics, Machine machine)
	{
		if (machine.Is64Bit())
		{
			characteristics &= ~Characteristics.Bit32Machine;
			characteristics |= Characteristics.LargeAddressAware;
		}
		else
			characteristics |= Characteristics.Bit32Machine;
		return characteristics;
	}
}

/// <summary>Options used by <see cref="AssemblyWorkspace.CreateAssembly(CreateAssemblyOptions)"/>.</summary>
public sealed class CreateAssemblyOptions
{
	public string Name { get; set; } = "";
	public string? Path { get; set; }
	public Guid Mvid { get; set; } = Guid.NewGuid();
	public ClrVersion ClrVersion { get; set; } = ClrVersion.DefaultVersion;
	public Version Version { get; set; } = new(1, 0, 0, 0);
	public string Culture { get; set; } = "";
	public byte[] PublicKey { get; set; } = Array.Empty<byte>();
	public AssemblyHashAlgorithm HashAlgorithm { get; set; } = AssemblyHashAlgorithm.SHA1;
	public AssemblyAttributes Attributes { get; set; }
	public List<CustomAttributeOptions>? CustomAttributes { get; set; }
	public List<DeclSecurityOptions>? DeclSecurities { get; set; }
}

/// <summary>Options used by <see cref="AssemblyWorkspace.CreateNetModule(CreateNetModuleOptions)"/>.</summary>
public sealed class CreateNetModuleOptions
{
	public string Name { get; set; } = "";
	public string? Path { get; set; }
	public Guid Mvid { get; set; } = Guid.NewGuid();
	public ClrVersion ClrVersion { get; set; } = ClrVersion.DefaultVersion;
}
