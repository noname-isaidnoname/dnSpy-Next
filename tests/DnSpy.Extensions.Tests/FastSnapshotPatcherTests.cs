using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using System.Text;
using dnlib.DotNet;
using DnSpy.Extension.AsmEditor.FastMetadata;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;
using Xunit;

namespace DnSpy.Extensions.Tests;

public sealed class FastSnapshotPatcherTests
{
	// Same fixed 160-byte public key blob used by CSharpEditorService for delay-signed temporary
	// compilations (also matches dnSpy's AsmEditor EditCodeVM.publicKeyData).
	private static readonly byte[] FixedPublicKey =
	[
		0x00, 0x24, 0x00, 0x00, 0x04, 0x80, 0x00, 0x00, 0x94, 0x00, 0x00, 0x00, 0x06, 0x02, 0x00, 0x00,
		0x00, 0x24, 0x00, 0x00, 0x52, 0x53, 0x41, 0x31, 0x00, 0x04, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00,
		0x9D, 0xE2, 0xB3, 0x41, 0x2F, 0xA8, 0x0C, 0x88, 0x40, 0x78, 0x7D, 0xBA, 0x09, 0xDB, 0x02, 0x5D,
		0xFA, 0x33, 0x08, 0xF2, 0xE6, 0x68, 0xC4, 0x87, 0x1C, 0x62, 0xF3, 0xCA, 0xDF, 0x74, 0xC5, 0x4B,
		0x05, 0x97, 0x73, 0xE1, 0x3B, 0x1B, 0x79, 0x52, 0x86, 0x89, 0x85, 0xD6, 0x58, 0xD3, 0xC6, 0x9E,
		0x35, 0x7E, 0xF5, 0x41, 0xF8, 0x1C, 0xE2, 0x18, 0x23, 0xB9, 0xDA, 0xDB, 0x32, 0x1F, 0xB2, 0xF3,
		0x27, 0x3C, 0xE5, 0x76, 0x4E, 0x49, 0x4C, 0x05, 0xD7, 0x91, 0xBA, 0x1E, 0x3F, 0x12, 0xCF, 0x99,
		0xFC, 0xA1, 0x55, 0x4A, 0x67, 0x4B, 0xB9, 0xD8, 0x4A, 0x77, 0x1D, 0x1E, 0x2A, 0x16, 0x89, 0x3B,
		0x55, 0x7C, 0x66, 0xCD, 0x00, 0x44, 0x5A, 0x7B, 0xB3, 0xB7, 0xAE, 0x4C, 0xC2, 0xBE, 0x4E, 0x1D,
		0x5F, 0x28, 0x48, 0x34, 0x5A, 0x63, 0xD3, 0xB3, 0xF7, 0xEA, 0xDD, 0x01, 0xF4, 0x60, 0xF4, 0xBF,
	];

	private static readonly Lazy<string> BaselinePublishDir = new(FindBaselinePublishDir);

	private static readonly Lazy<IReadOnlyList<MetadataReference>> TrustedPlatformReferences = new(() =>
	{
		var tpa = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? "";
		return tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
			.Where(path => File.Exists(path))
			.Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
			.ToArray();
	});

	private static string FindBaselinePublishDir()
	{
		var dir = new DirectoryInfo(AppContext.BaseDirectory);
		while (dir is not null)
		{
			if (File.Exists(Path.Combine(dir.FullName, "dnSpy.slnx")))
			{
				var candidate = Path.GetFullPath(Path.Combine(dir.FullName, "..", "..", "dnSpyEx-reference", "dnSpy", ".build", "raw", "win-x64", "publish"));
				if (File.Exists(Path.Combine(candidate, "dnSpy.Decompiler.dll")))
					return candidate;
			}
			dir = dir.Parent;
		}
		throw new InvalidOperationException("Could not locate baseline dnSpy publish directory relative to the repository root.");
	}

	private static string BaselineAssembly(string fileName) =>
		File.ReadAllBytes(Path.Combine(BaselinePublishDir.Value, fileName)).Length > 0
			? Path.Combine(BaselinePublishDir.Value, fileName)
			: throw new InvalidOperationException("Missing baseline assembly " + fileName);

	private static byte[] ReadBaseline(string fileName) => File.ReadAllBytes(BaselineAssembly(fileName));

	private static bool HasStrongName(byte[] moduleBytes)
	{
		using var module = ModuleDefMD.Load(moduleBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		return module.Assembly?.PublicKey?.Data is { Length: > 0 };
	}

	private static string MakeIvtValue(string compilationAssemblyName, byte[]? strongNameKey) =>
		strongNameKey is { Length: > 0 }
			? compilationAssemblyName + ", PublicKey=" + Convert.ToHexString(strongNameKey).ToLowerInvariant()
			: compilationAssemblyName;

	private static (EmitResult Result, byte[]? Bytes) Compile(
		string assemblyName,
		string source,
		IEnumerable<MetadataReference> extraReferences,
		byte[]? publicKey = null)
	{
		var tree = CSharpSyntaxTree.ParseText(source, new CSharpParseOptions(LanguageVersion.Latest));
		var options = new CSharpCompilationOptions(
			OutputKind.DynamicallyLinkedLibrary,
			allowUnsafe: true,
			optimizationLevel: OptimizationLevel.Debug,
			nullableContextOptions: NullableContextOptions.Disable);
		if (publicKey is { Length: > 0 })
		{
			options = options
				.WithCryptoPublicKey(ImmutableArray.Create(publicKey))
				.WithDelaySign(true);
		}
		var references = TrustedPlatformReferences.Value.Concat(extraReferences).ToArray();
		var compilation = CSharpCompilation.Create(assemblyName, [tree], references, options);
		using var peStream = new MemoryStream();
		var result = compilation.Emit(peStream);
		return (result, result.Success ? peStream.ToArray() : null);
	}

	private static string FormatDiagnostics(EmitResult result) =>
		string.Join(Environment.NewLine, result.Diagnostics.Select(d => d.ToString()));

	private static void AssertMetadataReadable(byte[] bytes)
	{
		using var peReader = new PEReader(new MemoryStream(bytes, writable: false));
		Assert.True(peReader.HasMetadata);
		var reader = peReader.GetMetadataReader();
		Assert.True(reader.IsAssembly);
		var asm = reader.GetAssemblyDefinition();
		Assert.False(asm.Name.IsNil);
		_ = reader.GetString(asm.Name);
		_ = reader.TypeDefinitions.Count;
	}

	private static bool HasInternalsVisibleToAttribute(MetadataReader reader, string expectedValue)
	{
		var asm = reader.GetAssemblyDefinition();
		foreach (var caHandle in asm.GetCustomAttributes())
		{
			var ca = reader.GetCustomAttribute(caHandle);
			string typeName = "";
			string typeNamespace = "";
			if (ca.Constructor.Kind == HandleKind.MemberReference)
			{
				var memberRef = reader.GetMemberReference((MemberReferenceHandle)ca.Constructor);
				if (memberRef.Parent.Kind == HandleKind.TypeReference)
				{
					var typeRef = reader.GetTypeReference((TypeReferenceHandle)memberRef.Parent);
					typeName = reader.GetString(typeRef.Name);
					typeNamespace = reader.GetString(typeRef.Namespace);
				}
			}
			else if (ca.Constructor.Kind == HandleKind.MethodDefinition)
			{
				var methodDef = reader.GetMethodDefinition((MethodDefinitionHandle)ca.Constructor);
				var typeDef = reader.GetTypeDefinition(methodDef.GetDeclaringType());
				typeName = reader.GetString(typeDef.Name);
				typeNamespace = reader.GetString(typeDef.Namespace);
			}
			if (typeName != "InternalsVisibleToAttribute" || typeNamespace != "System.Runtime.CompilerServices")
				continue;
			var blob = reader.GetBlobBytes(ca.Value);
			var value = DecodeSingleStringCustomAttribute(blob);
			if (value == expectedValue)
				return true;
		}
		return false;
	}

	private static string? DecodeSingleStringCustomAttribute(byte[] blob)
	{
		if (blob.Length < 4 || blob[0] != 0x01 || blob[1] != 0x00)
			return null;
		var pos = 2;
		var length = ReadCompressedUInt32(blob, ref pos);
		if (length < 0 || pos + length > blob.Length)
			return null;
		return Encoding.UTF8.GetString(blob, pos, length);
	}

	private static int ReadCompressedUInt32(byte[] data, ref int pos)
	{
		if (pos >= data.Length)
			return -1;
		var b = data[pos++];
		if ((b & 0x80) == 0)
			return b;
		if ((b & 0xC0) == 0x80)
		{
			if (pos >= data.Length)
				return -1;
			return ((b & 0x3F) << 8) | data[pos++];
		}
		if (pos + 2 >= data.Length)
			return -1;
		var value = ((b & 0x1F) << 24) | (data[pos++] << 16) | (data[pos++] << 8) | data[pos++];
		return value;
	}

	private static bool HasIvtAttribute(ModuleDefMD module, string expectedValue)
	{
		var asm = module.Assembly;
		if (asm is null)
			return false;
		foreach (var ca in asm.CustomAttributes)
		{
			var declaringType = ca.Constructor?.DeclaringType;
			if (declaringType?.Name != "InternalsVisibleToAttribute" || declaringType.Namespace != "System.Runtime.CompilerServices")
				continue;
			if (ca.ConstructorArguments.Count != 1)
				continue;
			var value = ca.ConstructorArguments[0].Value as UTF8String ?? ca.ConstructorArguments[0].Value as string;
			if (value?.ToString() == expectedValue)
				return true;
		}
		return false;
	}

	private static bool HasTopLevelTypeDef(ModuleDefMD module, string @namespace, string name)
	{
		foreach (var type in module.Types)
		{
			if (type.Namespace?.String == @namespace && type.Name?.String == name)
				return true;
		}
		return false;
	}

	[Fact]
	public void AddInternalsVisibleTo_RealAssembly_AttributeExactAndRoslynGrantsInternalAccess()
	{
		var original = ReadBaseline("dnSpy.Decompiler.dll");
		var strongNameKey = HasStrongName(original) ? FixedPublicKey : null;
		var compilationName = "DnSpyEdit_IvtTest";
		var ivtValue = MakeIvtValue(compilationName, strongNameKey);

		var sw = Stopwatch.StartNew();
		var patched = FastModuleSnapshotPatcher.AddInternalsVisibleTo(original, ivtValue);
		sw.Stop();
		Console.WriteLine($"[fast-snapshot] AddInternalsVisibleTo dnSpy.Decompiler.dll ({original.Length} bytes): {sw.Elapsed.TotalMilliseconds:F2} ms, out={patched.Length} bytes");

		Assert.True(patched.Length > 0);
		Assert.NotEqual(original, patched);
		AssertMetadataReadable(patched);
		using (var peReader = new PEReader(new MemoryStream(patched, writable: false)))
			Assert.True(HasInternalsVisibleToAttribute(peReader.GetMetadataReader(), ivtValue));

		using (var module = ModuleDefMD.Load(patched, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
		{
			Assert.NotNull(module.Assembly);
			Assert.True(HasIvtAttribute(module, ivtValue), "IVT custom attribute with exact value was not found.");
		}

		const string source = """
			public static class Probe
			{
				public static System.Type TargetType() => typeof(dnSpy.Decompiler.TargetFrameworkUtils);
				public static string? ResourceText() => dnSpy.Decompiler.Properties.dnSpy_Decompiler_Resources.CSharp_Awaitable_Method;
			}
			""";

		var unpatchedResult = Compile(compilationName, source, [MetadataReference.CreateFromImage(original)], strongNameKey);
		Assert.False(unpatchedResult.Result.Success, "Expected internal access to fail against the unpatched snapshot.");
		Assert.Contains(unpatchedResult.Result.Diagnostics, d => d.Id == "CS0122");

		var patchedResult = Compile(compilationName, source, [MetadataReference.CreateFromImage(patched)], strongNameKey);
		Assert.True(patchedResult.Result.Success, FormatDiagnostics(patchedResult.Result));
		Assert.DoesNotContain(patchedResult.Result.Diagnostics, d => d.Id == "CS0122");
		Assert.NotNull(patchedResult.Bytes);
	}

	[Fact]
	public void PrepareTargetReference_RealAssembly_HidesEditedTypeAndCompilesRedeclaration()
	{
		var original = ReadBaseline("dnSpy.Decompiler.dll");
		var strongNameKey = HasStrongName(original) ? FixedPublicKey : null;
		var compilationName = "DnSpyEdit_TargetTest";
		var ivtValue = MakeIvtValue(compilationName, strongNameKey);
		const string editedType = "dnSpy.Decompiler.DecompilerBase";

		var sw = Stopwatch.StartNew();
		var patched = FastModuleSnapshotPatcher.PrepareTargetReference(original, ivtValue, editedType, compilationName, strongNameKey);
		sw.Stop();
		Console.WriteLine($"[fast-snapshot] PrepareTargetReference dnSpy.Decompiler.dll ({original.Length} bytes, {editedType}): {sw.Elapsed.TotalMilliseconds:F2} ms, out={patched.Length} bytes");

		AssertMetadataReadable(patched);
		using (var peReader = new PEReader(new MemoryStream(patched, writable: false)))
			Assert.True(HasInternalsVisibleToAttribute(peReader.GetMetadataReader(), ivtValue));

		using (var module = ModuleDefMD.Load(patched, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
		{
			Assert.True(HasIvtAttribute(module, ivtValue));
			Assert.False(HasTopLevelTypeDef(module, "dnSpy.Decompiler", "DecompilerBase"), "Edited top-level type should be renamed/hidden.");

			var tempAsmRef = module.GetAssemblyRefs().FirstOrDefault(a => a.Name == compilationName);
			Assert.NotNull(tempAsmRef);
			if (strongNameKey is { Length: > 0 })
			{
				Assert.True((tempAsmRef!.Attributes & AssemblyAttributes.PublicKey) != 0);
				Assert.Equal(strongNameKey, tempAsmRef.PublicKeyOrToken is PublicKey pk ? pk.Data : null);
			}

			Assert.Contains(module.GetTypeRefs(), t =>
				t.Namespace == "dnSpy.Decompiler" &&
				t.Name == "DecompilerBase" &&
				t.ResolutionScope is AssemblyRef ar &&
				ar.Name == compilationName);
		}

		const string source = """
			namespace dnSpy.Decompiler
			{
				public class DecompilerBase
				{
					public DecompilerBase? Self => this;
					public string? Probe() => dnSpy.Decompiler.Properties.dnSpy_Decompiler_Resources.CSharp_Awaitable_Method;
				}
			}
			""";

		var unpatchedResult = Compile(compilationName, source, [MetadataReference.CreateFromImage(original)], strongNameKey);
		Assert.False(unpatchedResult.Result.Success, "Expected redeclaring the edited type against the unpatched snapshot to fail (internal access).");
		Assert.Contains(unpatchedResult.Result.Diagnostics, d => d.Id == "CS0122");

		var patchedResult = Compile(compilationName, source, [MetadataReference.CreateFromImage(patched)], strongNameKey);
		Assert.True(patchedResult.Result.Success, FormatDiagnostics(patchedResult.Result));
		Assert.DoesNotContain(patchedResult.Result.Diagnostics, d => d.Id == "CS0122");
		Assert.DoesNotContain(patchedResult.Result.Diagnostics, d => d.Id == "CS0436");
		Assert.DoesNotContain(patchedResult.Result.Diagnostics, d => d.Id == "CS0433");
	}

	[Fact]
	public void PrepareTargetReference_UnsignedSyntheticAssembly_RemapsSignaturesAndAllowsRedeclaration()
	{
		const string demoSource = """
			namespace Demo
			{
				public class Widget
				{
					internal int Secret;
					public Widget? Next;
					public Widget Clone() => new Widget();
				}
				public class Factory
				{
					public Widget Create() => new Widget { Secret = 42 };
					public Widget? Field;
					public System.Collections.Generic.List<Widget> Items = new();
				}
				public interface IWidgetUser
				{
					Widget Make();
				}
				internal static class InternalHelper
				{
					internal static int Value = 7;
				}
			}
			""";

		var demoCompile = Compile("Demo", demoSource, []);
		Assert.True(demoCompile.Result.Success, FormatDiagnostics(demoCompile.Result));
		var original = demoCompile.Bytes!;
		Assert.False(HasStrongName(original));

		const string compilationName = "DnSpyEdit_Synthetic";
		const string ivtValue = compilationName;
		var patched = FastModuleSnapshotPatcher.PrepareTargetReference(original, ivtValue, "Demo.Widget", compilationName, strongNameKey: null);
		AssertMetadataReadable(patched);

		using (var peReader = new PEReader(new MemoryStream(patched, writable: false)))
			Assert.True(HasInternalsVisibleToAttribute(peReader.GetMetadataReader(), ivtValue));

		using (var module = ModuleDefMD.Load(patched, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
		{
			Assert.True(HasIvtAttribute(module, ivtValue));
			Assert.False(HasTopLevelTypeDef(module, "Demo", "Widget"));
			var tempAsmRef = module.GetAssemblyRefs().FirstOrDefault(a => a.Name == compilationName);
			Assert.NotNull(tempAsmRef);
			Assert.True((tempAsmRef!.Attributes & AssemblyAttributes.PublicKey) == 0);
			Assert.Contains(module.GetTypeRefs(), t =>
				t.Namespace == "Demo" &&
				t.Name == "Widget" &&
				t.ResolutionScope is AssemblyRef ar &&
				ar.Name == compilationName);
		}

		const string editedSource = """
			namespace Demo
			{
				public class Widget
				{
					public Widget? Next;
					public Widget Clone() => new Widget();
				}
				public static class Probe
				{
					public static Widget Make(Factory factory, IWidgetUser user)
					{
						Widget a = factory.Create();
						Widget b = user.Make();
						Widget? c = factory.Field;
						System.Collections.Generic.List<Widget> items = factory.Items;
						Widget d = a.Clone();
						_ = b; _ = c; _ = items;
						return d;
					}
					public static int ReadInternal() => InternalHelper.Value;
				}
			}
			""";

		var unpatchedResult = Compile(compilationName, editedSource, [MetadataReference.CreateFromImage(original)]);
		Assert.False(unpatchedResult.Result.Success, "Expected internal access to fail against the unpatched synthetic snapshot.");
		Assert.Contains(unpatchedResult.Result.Diagnostics, d => d.Id == "CS0122");

		var patchedResult = Compile(compilationName, editedSource, [MetadataReference.CreateFromImage(patched)]);
		Assert.True(patchedResult.Result.Success, FormatDiagnostics(patchedResult.Result));
		Assert.DoesNotContain(patchedResult.Result.Diagnostics, d => d.Id == "CS0122");
		Assert.DoesNotContain(patchedResult.Result.Diagnostics, d => d.Id == "CS1503");
		Assert.DoesNotContain(patchedResult.Result.Diagnostics, d => d.Id == "CS0266");
		Assert.DoesNotContain(patchedResult.Result.Diagnostics, d => d.Id == "CS0436");
	}

	[Fact]
	public void PrepareTargetReference_LargeRealAssembly_IsFast()
	{
		var decompilerBytes = ReadBaseline("dnSpy.Decompiler.dll");
		var decompilerKey = HasStrongName(decompilerBytes) ? FixedPublicKey : null;
		// Warm up the raw metadata pipeline (JIT / dnlib metadata reader) on a small assembly.
		_ = FastModuleSnapshotPatcher.AddInternalsVisibleTo(decompilerBytes, MakeIvtValue("DnSpyEdit_Warmup", decompilerKey));

		var dnSpyBytes = ReadBaseline("dnSpy.dll");
		Assert.True(dnSpyBytes.Length > 3_000_000);
		var strongNameKey = HasStrongName(dnSpyBytes) ? FixedPublicKey : null;
		var compilationName = "DnSpyEdit_PerfTarget";
		const string editedType = "dnSpy.Hex.Editor.WpfHexViewImpl";
		var ivtValue = MakeIvtValue(compilationName, strongNameKey);

		var sw = Stopwatch.StartNew();
		var patched = FastModuleSnapshotPatcher.PrepareTargetReference(dnSpyBytes, ivtValue, editedType, compilationName, strongNameKey);
		sw.Stop();
		var targetMs = sw.Elapsed.TotalMilliseconds;
		Console.WriteLine($"[fast-snapshot] PrepareTargetReference dnSpy.dll ({dnSpyBytes.Length} bytes, {editedType}): {targetMs:F2} ms, out={patched.Length} bytes");

		AssertMetadataReadable(patched);
		using (var module = ModuleDefMD.Load(patched, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
		{
			Assert.True(HasIvtAttribute(module, ivtValue));
			Assert.False(HasTopLevelTypeDef(module, "dnSpy.Hex.Editor", "WpfHexViewImpl"));
			Assert.Contains(module.GetAssemblyRefs(), a => a.Name == compilationName);
		}
		Assert.True(targetMs < 1000, $"PrepareTargetReference on dnSpy.dll took {targetMs:F2} ms (expected < 1000 ms, target < 200 ms).");

		var contractsBytes = ReadBaseline("dnSpy.Contracts.DnSpy.dll");
		var friendKey = HasStrongName(contractsBytes) ? FixedPublicKey : null;
		var friendIvtValue = MakeIvtValue("DnSpyEdit_PerfFriend", friendKey);

		sw.Restart();
		var friendPatched = FastModuleSnapshotPatcher.AddInternalsVisibleTo(contractsBytes, friendIvtValue);
		sw.Stop();
		var friendMs = sw.Elapsed.TotalMilliseconds;
		Console.WriteLine($"[fast-snapshot] AddInternalsVisibleTo dnSpy.Contracts.DnSpy.dll ({contractsBytes.Length} bytes): {friendMs:F2} ms, out={friendPatched.Length} bytes");

		AssertMetadataReadable(friendPatched);
		using (var module = ModuleDefMD.Load(friendPatched, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			Assert.True(HasIvtAttribute(module, friendIvtValue));
		Assert.True(friendMs < 1000, $"AddInternalsVisibleTo on dnSpy.Contracts.DnSpy.dll took {friendMs:F2} ms (expected < 1000 ms, target < 200 ms).");
	}

	[Fact]
	public void InvalidBytes_ThrowClearInvalidDataOrArgumentExceptions()
	{
		var tooSmall = new byte[4];
		Assert.Throws<InvalidDataException>(() => FastModuleSnapshotPatcher.AddInternalsVisibleTo(tooSmall, "Friend"));
		Assert.Throws<InvalidDataException>(() => FastModuleSnapshotPatcher.PrepareTargetReference(new byte[16], "Friend", "A.B", "DnSpyEdit_Invalid", null));

		var garbage = new byte[256];
		for (var i = 0; i < garbage.Length; i++)
			garbage[i] = (byte)(i * 37 + 11);
		Assert.Throws<InvalidDataException>(() => FastModuleSnapshotPatcher.AddInternalsVisibleTo(garbage, "Friend"));

		var zeroes = new byte[512];
		Assert.Throws<InvalidDataException>(() => FastModuleSnapshotPatcher.PrepareTargetReference(zeroes, "Friend", "A.B", "DnSpyEdit_Invalid", null));

		Assert.Throws<ArgumentException>(() => FastModuleSnapshotPatcher.AddInternalsVisibleTo(ReadBaseline("dnSpy.Decompiler.dll"), ""));
	}
}
