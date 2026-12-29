using System.Security;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.MD;
using dnlib.DotNet.Writer;
using DnSpy.App.Controls;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class MetadataTableSorterParityTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static readonly Table[] BaselineSortableTables =
	{
		Table.InterfaceImpl,
		Table.Constant,
		Table.CustomAttribute,
		Table.FieldMarshal,
		Table.DeclSecurity,
		Table.ClassLayout,
		Table.FieldLayout,
		Table.EventMap,
		Table.PropertyMap,
		Table.MethodSemantics,
		Table.MethodImpl,
		Table.ImplMap,
		Table.FieldRVA,
		Table.NestedClass,
		Table.GenericParam,
		Table.GenericParamConstraint,
		Table.LocalScope,
		Table.StateMachineMethod,
		Table.CustomDebugInformation,
	};

	private static readonly Table[] PeSortableTables =
	{
		Table.InterfaceImpl,
		Table.Constant,
		Table.CustomAttribute,
		Table.FieldMarshal,
		Table.DeclSecurity,
		Table.ClassLayout,
		Table.FieldLayout,
		Table.EventMap,
		Table.PropertyMap,
		Table.MethodSemantics,
		Table.MethodImpl,
		Table.ImplMap,
		Table.FieldRVA,
		Table.NestedClass,
		Table.GenericParam,
		Table.GenericParamConstraint,
	};

	private static MethodDefUser AddMethod(ModuleDefMD module, TypeDefUser type, string name, MethodSig sig, MethodAttributes attrs, Action<CilBody>? build = null)
	{
		var method = new MethodDefUser(name, sig, MethodImplAttributes.IL | MethodImplAttributes.Managed, attrs)
		{
			Body = new CilBody(),
		};
		if (build is not null)
			build(method.Body);
		else
			method.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
		type.Methods.Add(method);
		module.UpdateRowId(method);
		return method;
	}

	private static string CreateSortableTableAssembly(string directory)
	{
		Directory.CreateDirectory(directory);
		var path = Path.Combine(directory, "SortableTables.dll");
		using var module = ModuleDefMD.Load(SamplePath, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		var corlib = module.CorLibTypes;
		var intSig = corlib.Int32;
		var stringSig = corlib.String;
		var objectSig = corlib.Object;
		var voidSig = corlib.Void;
		var iface1 = corlib.GetTypeRef("System", "IDisposable");
		var iface2 = corlib.GetTypeRef("System", "ICloneable");

		var seed = new TypeDefUser("SortTest", "SortSeed", corlib.Object.TypeDefOrRef)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit |
				TypeAttributes.ExplicitLayout | TypeAttributes.HasSecurity,
		};
		seed.ClassLayout = module.UpdateRowId(new ClassLayoutUser(8, 16));
		seed.Interfaces.Add(module.UpdateRowId(new InterfaceImplUser(iface1)));
		seed.Interfaces.Add(module.UpdateRowId(new InterfaceImplUser(iface2)));

		var seed2 = new TypeDefUser("SortTest", "SortSeed2", corlib.Object.TypeDefOrRef)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit |
				TypeAttributes.HasSecurity,
		};
		seed2.ClassLayout = module.UpdateRowId(new ClassLayoutUser(4, 8));

		module.Types.Add(seed);
		module.UpdateRowId(seed);
		module.Types.Add(seed2);
		module.UpdateRowId(seed2);

		// Constant table (two default-valued const fields), plus field marshal and layout rows.
		for (int i = 0; i < 2; i++)
		{
			var constantField = new FieldDefUser("Const" + i, new FieldSig(intSig),
				FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.Literal | FieldAttributes.HasDefault)
			{
				Constant = module.UpdateRowId(new ConstantUser(i + 1)),
			};
			seed.Fields.Add(constantField);
			module.UpdateRowId(constantField);

			var marshaledField = new FieldDefUser("Marshaled" + i, new FieldSig(intSig),
				FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldMarshal)
			{
				MarshalType = new MarshalType(i == 0 ? NativeType.I4 : NativeType.U4),
			};
			seed.Fields.Add(marshaledField);
			module.UpdateRowId(marshaledField);

			var offsetField = new FieldDefUser("Offset" + i, new FieldSig(intSig), FieldAttributes.Public)
			{
				FieldOffset = (uint)(i * 4),
			};
			seed.Fields.Add(offsetField);
			module.UpdateRowId(offsetField);

			var rvaField = new FieldDefUser("Rva" + i, new FieldSig(intSig),
				FieldAttributes.Public | FieldAttributes.Static | FieldAttributes.HasFieldRVA)
			{
				InitialValue = new byte[] { (byte)(i + 1), 2, 3, 4 },
				RVA = 0,
			};
			seed.Fields.Add(rvaField);
			module.UpdateRowId(rvaField);
		}

		// DeclSecurity table (two entries on different types).
		var securityAttribute = new SecurityAttribute(corlib.Object.TypeDefOrRef);
		seed.DeclSecurities.Add(module.UpdateRowId(new DeclSecurityUser(SecurityAction.Demand, new List<SecurityAttribute> { securityAttribute })));
		var securityAttribute2 = new SecurityAttribute(corlib.Object.TypeDefOrRef);
		seed2.DeclSecurities.Add(module.UpdateRowId(new DeclSecurityUser(SecurityAction.Demand, new List<SecurityAttribute> { securityAttribute2 })));

		// EventMap table (sample already has one row; add an event on another type).
		var addMethod = AddMethod(module, seed, "add_Changed",
			MethodSig.CreateInstance(voidSig, objectSig),
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName);
		var removeMethod = AddMethod(module, seed, "remove_Changed",
			MethodSig.CreateInstance(voidSig, objectSig),
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName);
		addMethod.IsAddOn = true;
		removeMethod.IsRemoveOn = true;
		var changedEvent = new EventDefUser("Changed", corlib.Object.TypeDefOrRef)
		{
			AddMethod = addMethod,
			RemoveMethod = removeMethod,
		};
		seed.Events.Add(changedEvent);
		module.UpdateRowId(changedEvent);

		// ImplMap table (two P/Invoke methods).
		var moduleRef = new ModuleRefUser(module, "native.dll");
		module.UpdateRowId(moduleRef);
		for (int i = 0; i < 2; i++)
		{
			var pinvoke = new MethodDefUser("PInvoke" + i, MethodSig.CreateStatic(voidSig),
				MethodImplAttributes.IL | MethodImplAttributes.Managed | MethodImplAttributes.PreserveSig,
				MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.PinvokeImpl | MethodAttributes.HideBySig)
			{
				ImplMap = module.UpdateRowId(new ImplMapUser(moduleRef, "native_" + i, PInvokeAttributes.CharSetAnsi)),
			};
			seed.Methods.Add(pinvoke);
			module.UpdateRowId(pinvoke);
		}

		// GenericParam + GenericParamConstraint tables (two generic parameters with constraints).
		var genericMethod = AddMethod(module, seed, "GenericSeed",
			MethodSig.CreateStatic(voidSig),
			MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig);
		for (int i = 0; i < 2; i++)
		{
			var genericParam = new GenericParamUser((ushort)i, (GenericParamAttributes)0, "T" + i);
			genericParam.GenericParamConstraints.Add(module.UpdateRowId(new GenericParamConstraintUser(i == 0 ? iface1 : iface2)));
			genericMethod.GenericParameters.Add(genericParam);
			module.UpdateRowId(genericParam);
		}

		// Decompilation/token-resolution probe method.
		AddMethod(module, seed, "SeedMethod", MethodSig.CreateStatic(intSig),
			MethodAttributes.Public | MethodAttributes.Static | MethodAttributes.HideBySig,
			body =>
			{
				body.Instructions.Add(OpCodes.Ldc_I4.ToInstruction(42));
				body.Instructions.Add(OpCodes.Ret.ToInstruction());
			});

		// A property type ensures property/method-semantics tables stay populated in the synthetic module too.
		var propType = new TypeDefUser("SortTest", "SortSeed3", corlib.Object.TypeDefOrRef)
		{
			Attributes = TypeAttributes.Public | TypeAttributes.Class | TypeAttributes.BeforeFieldInit,
		};
		module.Types.Add(propType);
		module.UpdateRowId(propType);
		var getter = AddMethod(module, propType, "get_Value", MethodSig.CreateInstance(stringSig),
			MethodAttributes.Public | MethodAttributes.HideBySig | MethodAttributes.SpecialName);
		getter.Body.Instructions.Clear();
		getter.Body.Instructions.Add(OpCodes.Ldstr.ToInstruction("seed"));
		getter.Body.Instructions.Add(OpCodes.Ret.ToInstruction());
		var property = new PropertyDefUser("Value", new PropertySig(false, stringSig));
		property.GetMethods.Add(getter);
		getter.IsGetter = true;
		propType.Properties.Add(property);
		module.UpdateRowId(property);

		using var stream = File.Create(path);
		var writerOptions = new ModuleWriterOptions(module)
		{
			Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance,
		};
		writerOptions.MetadataOptions.Flags |= MetadataFlags.PreserveAll;
		module.Write(stream, writerOptions);
		return path;
	}

	[Fact]
	public void MetadataTableSorter_MatchesBaselineAllowedTableSet()
	{
		foreach (Table table in Enum.GetValues(typeof(Table)))
		{
			bool expected = BaselineSortableTables.Contains(table);
			Assert.Equal(expected, MetadataTableSorter.IsSortable(table));
		}
		Assert.Equal(19, BaselineSortableTables.Length);
	}

	[Fact]
	public void MetadataTableSorter_EverySortablePeTable_ReloadsAndResolvesTokensAfterDecompile()
	{
		var dir = Path.Combine(Path.GetTempPath(), "dnspy-table-sort-" + Guid.NewGuid().ToString("N"));
		try
		{
			var assemblyPath = CreateSortableTableAssembly(dir);
			var originalBytes = File.ReadAllBytes(assemblyPath);
			using (var check = ModuleDefMD.Load(originalBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
			{
				foreach (var table in PeSortableTables)
				{
					var mdTable = check.TablesStream.Get(table);
					Assert.NotNull(mdTable);
					Assert.True(mdTable!.Rows >= 2, $"{table} rows={mdTable.Rows}");
				}
			}

			foreach (var table in PeSortableTables)
			{
				var tableName = table.ToString();
				using var doc = HexDocument.FromBytes(originalBytes, "SortableTables.dll");
				long tableOffset;
				int rowSize;
				int rows;
				using (var md = ModuleDefMD.Load(originalBytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false }))
				{
					var mdTable = md.TablesStream.Get(table)!;
					tableOffset = (long)mdTable.StartOffset;
					rowSize = (int)mdTable.RowSize;
					rows = (int)mdTable.Rows;
				}
				var reversed = new byte[rows * rowSize];
				for (int i = 0; i < rows; i++)
					Buffer.BlockCopy(originalBytes, (int)(tableOffset + i * rowSize), reversed, (rows - 1 - i) * rowSize, rowSize);
				Assert.True(doc.ReplaceBytes(tableOffset, reversed.Length, reversed));
				Assert.True(MetadataTableSorter.TrySort(doc, tableName, out var sortedTable, out var error), $"{tableName}: {error}");
				Assert.Equal(tableName, sortedTable);
				var sortedBytes = doc.Bytes;

				var output = Path.Combine(dir, tableName + ".dll");
				File.WriteAllBytes(output, sortedBytes);
				using var workspace = new AssemblyWorkspace();
				var assembly = workspace.LoadAssembly(output);
				var seedType = assembly.Module.Types.Single(t => t.FullName == "SortTest.SortSeed");
				var probe = seedType.Methods.Single(m => m.Name == "SeedMethod");
				var field = seedType.Fields.First(f => f.Name == "Const0");
				Assert.Equal(probe, assembly.Module.ResolveToken(probe.MDToken.Raw));
				Assert.Equal(field, assembly.Module.ResolveToken(field.MDToken.Raw));
				Assert.Equal(seedType, assembly.Module.ResolveToken(seedType.MDToken.Raw));
				var decompiled = new DecompilerService().Decompile(assembly, (int)probe.MDToken.Raw, DecompilerLanguage.CSharp, TestContext.Current.CancellationToken);
				Assert.True(decompiled.Success, $"{tableName}: {decompiled.Error}");
				Assert.Contains("SeedMethod", decompiled.Text);
				Assert.Contains("42", decompiled.Text);
			}

			// PDB-only tables are part of the baseline allowed set; a PE image has no rows for
			// them, so TrySort reports the no-rows state rather than rejecting the table name.
			foreach (var pdbTable in new[] { Table.LocalScope, Table.StateMachineMethod, Table.CustomDebugInformation })
			{
				using var doc = HexDocument.FromBytes(originalBytes, "SortableTables.dll");
				Assert.True(MetadataTableSorter.IsSortable(pdbTable));
				Assert.False(MetadataTableSorter.TrySort(doc, pdbTable.ToString(), out _, out var error));
				Assert.Contains("No sortable metadata table with more than one row", error, StringComparison.Ordinal);
			}

			// Tables outside the baseline set are rejected by name.
			using (var doc = HexDocument.FromBytes(originalBytes, "SortableTables.dll"))
			{
				Assert.False(MetadataTableSorter.TrySort(doc, "TypeDef", out _, out var error));
				Assert.Contains("cannot be sorted", error, StringComparison.Ordinal);
			}
		}
		finally
		{
			try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
		}
	}
}
