/*
    Copyright (C) 2014-2019 de4dot@gmail.com

    Portions of this file adapt the raw metadata patching approach from dnSpy's
    AsmEditor Compiler (ModulePatcher / MDEditorPatcher / MDEditor), GPLv3.
    This file is part of dnSpy Next, licensed under the GNU General Public License v3.0 or later.
*/

using System;
using System.IO;
using dnlib.DotNet;

namespace DnSpy.Extension.AsmEditor.FastMetadata;

/// <summary>
/// Fast raw metadata patch helpers for Roslyn reference snapshots. Instead of loading a full
/// dnlib module model (method bodies, resources, etc.), these helpers edit only the metadata
/// tables and heaps and write a metadata-only PE image, mirroring dnSpy's original
/// <c>ModulePatcher</c>/<c>MDEditorPatcher</c>/<c>MDEditor</c> pipeline.
/// </summary>
public static class FastModuleSnapshotPatcher
{
	// Smallest possible useful PE image (DOS header at least 0x40 bytes + PE header).
	const int MinimumPeSize = 64;

	/// <summary>Returns a copy of the module bytes with [assembly: InternalsVisibleTo(ivtValue)] added via raw metadata patching.</summary>
	public static byte[] AddInternalsVisibleTo(byte[] moduleBytes, string ivtValue)
	{
		ArgumentNullException.ThrowIfNull(moduleBytes);
		ArgumentException.ThrowIfNullOrEmpty(ivtValue);
		return PatchModule(moduleBytes, ivtValue, editedTopTypeFullName: null, compilationAssemblyName: null, strongNameKey: null);
	}

	/// <summary>
	/// Prepares a Roslyn reference snapshot of the target module:
	/// 1. adds [assembly: InternalsVisibleTo(ivtValue)] so the temporary delay-signed compilation assembly can access internals;
	/// 2. when editedTopTypeFullName is non-null, removes the edited top-level type (and nested types) from the reference snapshot and remaps TypeRefs/signatures so references to it resolve to the temporary compilation assembly named compilationAssemblyName (public key key in strongNameKey when non-null).
	/// </summary>
	public static byte[] PrepareTargetReference(byte[] moduleBytes, string ivtValue, string? editedTopTypeFullName, string compilationAssemblyName, byte[]? strongNameKey)
	{
		ArgumentNullException.ThrowIfNull(moduleBytes);
		ArgumentException.ThrowIfNullOrEmpty(ivtValue);
		ArgumentNullException.ThrowIfNull(compilationAssemblyName);
		if (editedTopTypeFullName is not null)
			ArgumentException.ThrowIfNullOrEmpty(editedTopTypeFullName);
		if (strongNameKey is { Length: 0 })
			strongNameKey = null;
		return PatchModule(moduleBytes, ivtValue, editedTopTypeFullName, compilationAssemblyName, strongNameKey);
	}

	static byte[] PatchModule(byte[] moduleBytes, string ivtValue, string? editedTopTypeFullName, string? compilationAssemblyName, byte[]? strongNameKey)
	{
		if (moduleBytes.Length < MinimumPeSize)
			throw new InvalidDataException($"Module bytes are too small ({moduleBytes.Length} bytes) to be a PE image.");

		ModuleDefMD module;
		try
		{
			module = ModuleDefMD.Load(moduleBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		}
		catch (Exception ex) when (ex is BadImageFormatException or IOException or NotSupportedException or ArgumentException)
		{
			throw new InvalidDataException($"Invalid .NET module bytes: {ex.Message}", ex);
		}

		using (module)
		{
			if (module.Assembly is null)
				throw new InvalidDataException("The module does not contain an assembly manifest; InternalsVisibleTo requires an assembly.");

			TypeDef? editedType = null;
			if (!string.IsNullOrEmpty(editedTopTypeFullName))
				editedType = FindTopLevelType(module, editedTopTypeFullName);

			IAssembly? tempAssembly = null;
			if (editedType is not null && !module.Assembly.IsCorLib())
			{
				var asm = new AssemblyDefUser(compilationAssemblyName ?? throw new InvalidOperationException("compilationAssemblyName is required when updating type references"), new Version(0, 0, 0, 0));
				if (strongNameKey is { Length: > 0 })
				{
					asm.PublicKey = new PublicKey(strongNameKey);
					asm.Attributes = AssemblyAttributes.PublicKey;
				}
				else
				{
					asm.Attributes = AssemblyAttributes.None;
				}
				tempAssembly = asm;
			}

			using var moduleData = new NativeMemoryRawModuleBytes(moduleBytes.Length, isFileLayout: true);
			moduleBytes.AsSpan().CopyTo(moduleData.Span);

			RawModuleBytes? newModuleData = null;
			try
			{
				try
				{
					var patcher = new ModulePatcher(moduleData, isFileLayout: true, tempAssembly, editedModule: module, nonNestedEditedType: editedType, ivtValue: ivtValue);
					patcher.Patch(module, out newModuleData);
				}
				catch (Exception ex) when (ex is MDPatcherUtils.InvalidMetadataException or BadImageFormatException or IOException or IndexOutOfRangeException or OverflowException or InvalidOperationException)
				{
					throw new InvalidDataException($"Could not patch module metadata: {ex.Message}", ex);
				}
				return newModuleData.Span.ToArray();
			}
			finally
			{
				if (newModuleData is not null && !ReferenceEquals(newModuleData, moduleData))
					newModuleData.Dispose();
			}
		}
	}

	static TypeDef? FindTopLevelType(ModuleDef module, string fullName)
	{
		foreach (var type in module.Types)
		{
			var ns = type.Namespace?.String ?? string.Empty;
			var name = type.Name?.String ?? string.Empty;
			var typeFullName = ns.Length == 0 ? name : ns + "." + name;
			if (string.Equals(typeFullName, fullName, StringComparison.Ordinal))
				return type;
		}
		return null;
	}
}
