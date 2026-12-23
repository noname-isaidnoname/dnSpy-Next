using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using dnlib.DotNet.Writer;
using Xunit;
using dnSpySample = DnSpy.SampleLibrary;

namespace DnSpy.Core.Tests;

public sealed class IlMethodEditorTests
{
	private static string CreateTempDir() =>
		Path.Combine(Path.GetTempPath(), "dnspy-il-editor-tests", Guid.NewGuid().ToString("N"));

	private static void TryDeleteDirectory(string path)
	{
		try
		{
			if (Directory.Exists(path))
				Directory.Delete(path, recursive: true);
		}
		catch
		{
			// best effort
		}
	}

	private sealed class Session : IDisposable
	{
		public string Dir { get; }
		public string AssemblyPath { get; }
		public AssemblyWorkspace Workspace { get; }
		public LoadedAssembly Assembly { get; }
		public IlMethodEditor Editor { get; } = new();

		public Session()
		{
			Dir = CreateTempDir();
			Directory.CreateDirectory(Dir);
			AssemblyPath = Path.Combine(Dir, "DnSpy.SampleLibrary.dll");
			File.Copy(typeof(dnSpySample.TaskBoard).Assembly.Location, AssemblyPath, overwrite: true);
			Workspace = new AssemblyWorkspace();
			Assembly = Workspace.LoadAssembly(AssemblyPath);
		}

		public MethodDef Method(string typeName, string methodName)
		{
			var type = Assembly.Module.GetTypes().FirstOrDefault(t => t.Name == typeName) ??
				throw new InvalidOperationException($"Type {typeName} not found.");
			return type.Methods.FirstOrDefault(m => m.Name == methodName) ??
				throw new InvalidOperationException($"Method {typeName}::{methodName} not found.");
		}

		public string WriteCurrentAssemblyBytes(string prefix = "saved")
		{
			var bytes = Assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(Assembly);
			var path = Path.Combine(Dir, $"{prefix}-{Guid.NewGuid():N}.dll");
			File.WriteAllBytes(path, bytes);
			return path;
		}

		public ModuleDefMD ReloadModule()
		{
			var bytes = Assembly.GetInMemoryModuleBytes() ?? MetadataEditor.CaptureSnapshot(Assembly);
			return ModuleDefMD.Load(bytes, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		}

		public void Dispose()
		{
			Workspace.Dispose();
			TryDeleteDirectory(Dir);
		}
	}

	private sealed class CollectibleContext : AssemblyLoadContext
	{
		public CollectibleContext() : base("IlMethodEditorTests_" + Guid.NewGuid().ToString("N"), isCollectible: true) { }
		protected override Assembly? Load(AssemblyName assemblyName) => null;
	}

	private static Assembly LoadIntoAlc(string path, out CollectibleContext alc)
	{
		alc = new CollectibleContext();
		return alc.LoadFromAssemblyPath(path);
	}

	private static void AssertNoDummyTypes(ModuleDef module)
	{
		Assert.DoesNotContain(module.GetTypes(), t =>
			(t.Name?.String ?? "").StartsWith("dummy_ptr", StringComparison.OrdinalIgnoreCase) ||
			(t.Name?.String ?? "").StartsWith("dummy.", StringComparison.OrdinalIgnoreCase));
	}

	private static TypeDef NestedType(ModuleDef module, string name) =>
		module.GetTypes().First(t => t.Name == name);

	private static void AssertReplacementValid(LoadedAssembly assembly)
	{
		Assert.True(assembly.HasInMemoryEdits);
		Assert.NotNull(assembly.GetInMemoryModuleBytes());
		var roundTrip = ModuleDefMD.Load(assembly.GetInMemoryModuleBytes()!, new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		AssertNoDummyTypes(roundTrip);
	}

	// ---------------------------------------------------------------------
	// Decode / build round-trip
	// ---------------------------------------------------------------------

	[Theory]
	[InlineData("TaskBoard", "Classify")]
	[InlineData("InMemoryTaskRepository", "AddAsync")]
	[InlineData("TaskBoardExtensions", "Describe")]
	[InlineData("TaskBoard", "Notify")]
	[InlineData("TaskBoard", "CountByPriority")]
	[InlineData("<BuildReportAsync>d__5", "MoveNext")]
	[InlineData("<StreamOverdueAsync>d__14", "MoveNext")]
	public void Decode_Validate_Apply_UnchangedBody_RoundTrips(string typeName, string methodName)
	{
		using var s = new Session();
		var method = s.Method(typeName, methodName);
		var token = (int)method.MDToken.Raw;
		var body = (CilBody)method.Body;
		var originalInstrCount = body.Instructions.Count;
		var originalLocalCount = body.Variables.Count;
		var originalHandlerCount = body.ExceptionHandlers.Count;
		var originalSwitchCount = body.Instructions.Count(i => i.OpCode.Code == Code.Switch);

		var editor = s.Editor;
		var model = editor.Load(s.Assembly, token);
		Assert.True(model.IsEditable);
		Assert.Equal(originalInstrCount, model.Instructions.Count);
		Assert.Equal(originalLocalCount, model.Locals.Count);
		Assert.Equal(originalHandlerCount, model.ExceptionHandlers.Count);
		Assert.Equal(originalSwitchCount, model.Instructions.Count(i => i.OpCode.Code == Code.Switch));

		var validation = editor.Validate(model);
		Assert.False(validation.HasErrors, string.Join("\n", validation.Errors.Select(e => $"[{e.Kind}] {e.Message}")));

		var result = editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);
		Assert.Equal(token, result.MethodToken);
		Assert.NotNull(result.BeforeBytes);
		Assert.NotNull(result.EditedBytes);
		Assert.NotEmpty(result.EditedBytes!);
		Assert.True(result.BeforeHadInMemoryEdits == false);
		Assert.True(result.BeforeWasDirty == false);
		AssertReplacementValid(s.Assembly);

		// Reload from the edited live module and verify structure survived.
		var reloadedMethod = IlMethodEditor.FindMethodByToken(s.Assembly.Module, token)!;
		var reloaded = (CilBody)reloadedMethod.Body;
		var reloadedModel = editor.Load(s.Assembly, token);
		Assert.Equal(originalInstrCount, reloadedModel.Instructions.Count);
		Assert.Equal(originalLocalCount, reloadedModel.Locals.Count);
		Assert.Equal(originalHandlerCount, reloadedModel.ExceptionHandlers.Count);
		Assert.Equal(originalSwitchCount, reloadedModel.Instructions.Count(i => i.OpCode.Code == Code.Switch));
		Assert.Equal(originalInstrCount, reloaded.Instructions.Count);
		Assert.Equal(originalLocalCount, reloaded.Variables.Count);
		Assert.Equal(originalHandlerCount, reloaded.ExceptionHandlers.Count);
		Assert.False(editor.Validate(reloadedModel).HasErrors);

		// Save bytes and verify the module reloads into a collectible ALC and retains the method.
		var saved = s.WriteCurrentAssemblyBytes();
		var alcAssembly = LoadIntoAlc(saved, out var alc);
		try
		{
			var savedType = alcAssembly.GetTypes().FirstOrDefault(t => t.Name == typeName);
			Assert.NotNull(savedType);
			Assert.Contains(savedType!.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly),
				m => m.Name == methodName);
		}
		finally
		{
			alc.Unload();
		}
	}

	// ---------------------------------------------------------------------
	// Operand / opcode editing + reflection verification
	// ---------------------------------------------------------------------

	[Fact]
	public void Edit_StringOperand_Classify_ReturnsPatched()
	{
		using var s = new Session();
		var method = s.Method("TaskBoard", "Classify");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		var ldstr = model.Instructions.FirstOrDefault(i => i.OpCode.Code == Code.Ldstr && i.OperandKind == IlOperandKind.String && i.StringValue == "nothing");
		Assert.NotNull(ldstr);
		ldstr!.StringValue = "patched";
		Assert.Contains("patched", IlFormatter.FormatOperand(model, ldstr));

		var result = s.Editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);
		AssertReplacementValid(s.Assembly);

		var saved = s.WriteCurrentAssemblyBytes();
		var alcAssembly = LoadIntoAlc(saved, out var alc);
		try
		{
			var repoType = alcAssembly.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository")!;
			var repo = Activator.CreateInstance(repoType)!;
			var boardType = alcAssembly.GetType("DnSpy.SampleLibrary.TaskBoard")!;
			var board = Activator.CreateInstance(boardType, repo)!;
			var classify = boardType.GetMethod("Classify")!;
			var value = classify.Invoke(board, new object?[] { null });
			Assert.Equal("patched", value);
		}
		finally
		{
			alc.Unload();
		}
	}

	[Fact]
	public void Edit_Opcode_And_Operand_Describe_ReturnsPatched_And_Numeric_StubBody()
	{
		using var s = new Session();
		// Replace Describe body with `ldstr "patched"; ret`.
		var describe = s.Method("TaskBoardExtensions", "Describe");
		var describeToken = (int)describe.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, describeToken);
		Assert.True(model.Instructions.Count > 0);
		// Remove all instructions and locals, then build a new body.
		while (model.Instructions.Count > 0)
			model.RemoveInstructionAt(model.Instructions.Count - 1);
		model.Locals.Clear();
		model.ExceptionHandlers.Clear();
		var ldstr = model.AddInstruction(OpCodes.Ldstr);
		Assert.Equal(IlOperandKind.String, ldstr.OperandKind);
		ldstr.StringValue = "patched";
		var ret = model.AddInstruction(OpCodes.Ret);
		var validation = s.Editor.Validate(model);
		Assert.False(validation.HasErrors, string.Join("\n", validation.Errors.Select(e => e.Message)));
		var maxStack = s.Editor.ComputeRequiredMaxStack(model);
		Assert.True(maxStack >= 1);
		model.MaxStack = (ushort)maxStack;
		model.KeepOldMaxStack = false;
		var result = s.Editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);

		// Change CompletionRatio to return the constant 1.0 (double).
		var ratio = s.Method("TaskBoardExtensions", "CompletionRatio");
		var ratioToken = (int)ratio.MDToken.Raw;
		var ratioModel = s.Editor.Load(s.Assembly, ratioToken);
		while (ratioModel.Instructions.Count > 0)
			ratioModel.RemoveInstructionAt(ratioModel.Instructions.Count - 1);
		ratioModel.Locals.Clear();
		ratioModel.ExceptionHandlers.Clear();
		var ldcR8 = ratioModel.AddInstruction(OpCodes.Ldc_R8);
		Assert.Equal(IlOperandKind.Double, ldcR8.OperandKind);
		ldcR8.DoubleValue = 1.0;
		ratioModel.AddInstruction(OpCodes.Ret);
		var ratioMax = s.Editor.ComputeRequiredMaxStack(ratioModel);
		Assert.True(ratioMax >= 1);
		ratioModel.MaxStack = (ushort)ratioMax;
		var ratioResult = s.Editor.Apply(s.Assembly, ratioModel);
		Assert.True(ratioResult.Success, ratioResult.Error);
		AssertReplacementValid(s.Assembly);

		var saved = s.WriteCurrentAssemblyBytes();
		var alcAssembly = LoadIntoAlc(saved, out var alc);
		try
		{
			var itemType = alcAssembly.GetType("DnSpy.SampleLibrary.WorkItem")!;
			var priorityType = alcAssembly.GetType("DnSpy.SampleLibrary.Priority")!;
			var item = Activator.CreateInstance(itemType, 7, "hello", Enum.Parse(priorityType, "Normal"))!;
			var extensions = alcAssembly.GetType("DnSpy.SampleLibrary.TaskBoardExtensions")!;
			var describeMethod = extensions.GetMethod("Describe")!;
			Assert.Equal("patched", describeMethod.Invoke(null, new[] { item }));

			var listType = typeof(List<>).MakeGenericType(itemType);
			var emptyList = Activator.CreateInstance(listType)!;
			var ratioMethod = extensions.GetMethod("CompletionRatio")!;
			Assert.Equal(1.0, ratioMethod.Invoke(null, new[] { emptyList }));
		}
		finally
		{
			alc.Unload();
		}
	}

	[Fact]
	public void Edit_Numeric_And_Float_Operands_ValidateAndRoundTrip()
	{
		using var s = new Session();
		var method = s.Method("TaskBoardExtensions", "CompletionRatio");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		var ldcR8 = model.Instructions.FirstOrDefault(i => i.OperandKind == IlOperandKind.Double);
		Assert.NotNull(ldcR8);
		ldcR8!.DoubleValue = 42.5;
		// Build into a clone and verify the double bytes are emitted.
		var clone = ModuleDefMD.Load(MetadataEditor.CaptureSnapshot(s.Assembly), new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		var cloneMethod = IlMethodEditor.FindMethodByToken(clone, token)!;
		var built = s.Editor.BuildBody(clone, cloneMethod, model);
		var builtLdc = built.Instructions.First(i => i.OpCode.Code == Code.Ldc_R8);
		Assert.Equal(42.5, Assert.IsType<double>(builtLdc.Operand));
	}

	// ---------------------------------------------------------------------
	// Branches / switch / insertion / removal
	// ---------------------------------------------------------------------

	[Fact]
	public void Insert_Remove_Instructions_KeepBranchAndSwitchTargetsValid()
	{
		using var s = new Session();
		var method = s.Method("TaskBoard", "Classify");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		var branch = model.Instructions.First(i => i.OperandKind == IlOperandKind.BranchTarget && i.BranchTarget is not null);
		var target = branch.BranchTarget!;
		var oldTargetIndex = target.Index;
		// Insert a nop before the branch target: the branch keeps pointing at the same object.
		var inserted = model.InsertInstruction(oldTargetIndex, OpCodes.Nop);
		Assert.Equal(oldTargetIndex + 1, target.Index);
		Assert.Same(target, branch.BranchTarget);
		Assert.Equal(oldTargetIndex + 1, model.IndexOf(target));

		// Remove the inserted nop again.
		Assert.True(model.RemoveInstruction(inserted));
		Assert.Equal(oldTargetIndex, target.Index);
		Assert.Same(target, branch.BranchTarget);
		var validation = s.Editor.Validate(model);
		Assert.False(validation.HasErrors, string.Join("\n", validation.Errors.Select(e => e.Message)));

		// Duplicate an instruction and delete it; branch targets remain valid.
		var duplicate = model.DuplicateInstruction(0);
		Assert.True(model.Instructions.Count > 0);
		Assert.True(model.RemoveInstruction(duplicate));
		Assert.False(s.Editor.Validate(model).HasErrors);

		// Move a harmless nop instruction keeps branch targets/offset valid and stack analysis happy.
		var nop = model.InsertInstruction(0, OpCodes.Nop);
		Assert.True(model.MoveInstruction(0, 1));
		Assert.Same(nop, model.Instructions[1]);
		Assert.False(s.Editor.Validate(model).HasErrors);
		Assert.True(model.RemoveInstruction(nop));
		Assert.False(s.Editor.Validate(model).HasErrors);

		var result = s.Editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);

		// Switch target edit + apply on the async MoveNext state machine.
		var moveNext = s.Method("<BuildReportAsync>d__5", "MoveNext");
		var moveToken = (int)moveNext.MDToken.Raw;
		var moveModel = s.Editor.Load(s.Assembly, moveToken);
		var sw = moveModel.Instructions.FirstOrDefault(i => i.OperandKind == IlOperandKind.SwitchTargets);
		Assert.NotNull(sw);
		Assert.NotEmpty(sw!.SwitchTargets);
		var originalTargets = sw.SwitchTargets.ToArray();
		sw.SetSwitchTargets(originalTargets.Reverse().Select(t => t.Index).ToArray());
		Assert.Equal(originalTargets.Length, sw.SwitchTargets.Count);
		Assert.Same(originalTargets[^1], sw.SwitchTargets[0]);
		Assert.Same(originalTargets[0], sw.SwitchTargets[^1]);
		var moveValidation = s.Editor.Validate(moveModel);
		// Changing switch targets can affect stack depth, but structural validity must hold.
		Assert.DoesNotContain(moveValidation.Errors, e => e.Kind is IlIssueKind.SwitchTarget or IlIssueKind.Syntax or IlIssueKind.Operand);
		var moveResult = s.Editor.Apply(s.Assembly, moveModel);
		Assert.True(moveResult.Success, moveResult.Error);
		AssertReplacementValid(s.Assembly);
		var reloaded = s.Editor.Load(s.Assembly, moveToken);
		Assert.Equal(originalTargets.Length, reloaded.Instructions.First(i => i.OperandKind == IlOperandKind.SwitchTargets).SwitchTargets.Count);
	}

	[Fact]
	public void ShortBranch_Relaxation_And_OutOfRangeValidation()
	{
		using var s = new Session();
		var method = s.Method("TaskBoard", "Classify");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		var branch = model.Instructions.FirstOrDefault(i =>
			i.OperandKind == IlOperandKind.BranchTarget &&
			i.OpCode.OperandType == OperandType.ShortInlineBrTarget &&
			i.BranchTarget is not null &&
			i.BranchTarget.Index > i.Index);
		Assert.NotNull(branch);
		var target = branch!.BranchTarget!;
		// Insert 300 nops before the target so the short branch cannot reach it.
		var insertAt = target.Index;
		for (var i = 0; i < 300; i++)
			model.InsertInstruction(insertAt + i, OpCodes.Nop);
		// AutoRelaxBranches default true: validation accepts it and apply widens the branch.
		model.AutoRelaxBranches = true;
		var validation = s.Editor.Validate(model);
		Assert.False(validation.HasErrors, string.Join("\n", validation.Errors.Select(e => e.Message)));
		var result = s.Editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);
		var reloaded = s.Editor.Load(s.Assembly, token);
		var reloadedBranch = reloaded.Instructions.First(i => i.Offset == branch.Offset);
		Assert.Equal(OperandType.InlineBrTarget, reloadedBranch.OpCode.OperandType);
		Assert.Contains(reloaded.Instructions, i => i.OperandKind == IlOperandKind.BranchTarget && i.OpCode.OperandType == OperandType.InlineBrTarget);

		// With AutoRelaxBranches disabled validation reports an error and apply does not mutate.
		using var s2 = new Session();
		var method2 = s2.Method("TaskBoard", "Classify");
		var token2 = (int)method2.MDToken.Raw;
		var model2 = s2.Editor.Load(s2.Assembly, token2);
		var branch2 = model2.Instructions.First(i =>
			i.OperandKind == IlOperandKind.BranchTarget &&
			i.OpCode.OperandType == OperandType.ShortInlineBrTarget &&
			i.BranchTarget is not null &&
			i.BranchTarget.Index > i.Index);
		var target2Index = branch2.BranchTarget!.Index;
		model2.AutoRelaxBranches = false;
		for (var i = 0; i < 300; i++)
			model2.InsertInstruction(target2Index + i, OpCodes.Nop);
		var validation2 = s2.Editor.Validate(model2);
		Assert.Contains(validation2.Errors, e => e.Kind == IlIssueKind.BranchTarget);
		var before = MetadataEditor.CaptureSnapshot(s2.Assembly);
		var result2 = s2.Editor.Apply(s2.Assembly, model2);
		Assert.False(result2.Success);
		Assert.Equal(before, MetadataEditor.CaptureSnapshot(s2.Assembly));
		Assert.False(s2.Assembly.HasInMemoryEdits);
	}

	[Fact]
	public void OptimizeMacros_Option_CompressesShortForms()
	{
		using var s = new Session();
		var method = s.Method("TaskBoard", "Notify");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		// Expand ldc.i4.0 / ldarg.0 etc to long forms.
		foreach (var instr in model.Instructions)
		{
			switch (instr.OpCode.Code)
			{
				case Code.Ldc_I4_0: instr.SetOpCode(OpCodes.Ldc_I4); instr.Int32Value = 0; break;
				case Code.Ldc_I4_1: instr.SetOpCode(OpCodes.Ldc_I4); instr.Int32Value = 1; break;
				case Code.Ldarg_0: instr.SetOpCode(OpCodes.Ldarg); instr.ParameterIndex = 0; break;
				case Code.Ldarg_1: instr.SetOpCode(OpCodes.Ldarg); instr.ParameterIndex = 1; break;
			}
		}
		model.OptimizeMacros = true;
		model.MaxStack = (ushort)Math.Max(0, s.Editor.ComputeRequiredMaxStack(model));
		var clone = ModuleDefMD.Load(MetadataEditor.CaptureSnapshot(s.Assembly), new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		var cloneMethod = IlMethodEditor.FindMethodByToken(clone, token)!;
		var built = s.Editor.BuildBody(clone, cloneMethod, model);
		Assert.Contains(built.Instructions, i => i.OpCode.Code is Code.Ldc_I4_0 or Code.Ldc_I4_1 or Code.Ldarg_0 or Code.Ldarg_1);
		var result = s.Editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);
	}

	// ---------------------------------------------------------------------
	// Locals editing
	// ---------------------------------------------------------------------

	[Fact]
	public void Edit_Locals_Types_Pinned_AddRemove_AndValidationErrors()
	{
		using var s = new Session();
		var method = s.Method("InMemoryTaskRepository", "AddAsync");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		// Optimized (Release) builds may have pruned locals down to a single entry.
		Assert.True(model.Locals.Count >= 1);
		var originalType = model.Locals[0].TypeText;
		model.Locals[0].TypeText = "int";
		model.Locals[0].Name = "myLocal";
		var added = model.AddLocal("List<string>", "list");
		added.IsPinned = true;
		added.DebuggerHidden = true;
		var validation = s.Editor.Validate(model);
		Assert.False(validation.HasErrors, string.Join("\n", validation.Errors.Select(e => e.Message)));
		var result = s.Editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);
		AssertReplacementValid(s.Assembly);
		var reloaded = s.Editor.Load(s.Assembly, token);
		Assert.Equal("int", reloaded.Locals[0].TypeText);
		// Local names and PDB-only attributes are not persisted in IL-only modules (no PDB is loaded).
		Assert.Contains(reloaded.Locals, l => l.TypeText.EndsWith("List<string>", StringComparison.Ordinal) && l.IsPinned);

		// Invalid local type is a validation error and apply does not mutate the live assembly.
		reloaded.Locals.Add(new IlLocalModel { TypeText = "int[]]" });
		reloaded.Renumber();
		var invalid = s.Editor.Validate(reloaded);
		Assert.Contains(invalid.Errors, e => e.Kind == IlIssueKind.LocalType);
		var before = MetadataEditor.CaptureSnapshot(s.Assembly);
		var failed = s.Editor.Apply(s.Assembly, reloaded);
		Assert.False(failed.Success);
		Assert.Equal(before, MetadataEditor.CaptureSnapshot(s.Assembly));
	}

	// ---------------------------------------------------------------------
	// Exception handlers
	// ---------------------------------------------------------------------

	[Fact]
	public void Edit_ExceptionHandlers_RoundTrip_And_Validation()
	{
		using var s = new Session();
		var method = s.Method("<BuildReportAsync>d__5", "MoveNext");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		Assert.True(model.ExceptionHandlers.Count >= 2);
		var first = model.ExceptionHandlers[0];
		Assert.Equal(ExceptionHandlerType.Catch, first.HandlerType);
		first.CatchTypeText = "System.InvalidOperationException";
		// Edit endpoints by index.
		var tryStartIndex = first.TryStartIndex;
		var tryEndIndex = first.TryEndIndex;
		Assert.True(tryStartIndex >= 0 && tryEndIndex > tryStartIndex);
		var validation = s.Editor.Validate(model);
		Assert.False(validation.HasErrors, string.Join("\n", validation.Errors.Select(e => e.Message)));
		var result = s.Editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);
		AssertReplacementValid(s.Assembly);
		var reloaded = s.Editor.Load(s.Assembly, token);
		Assert.Equal("System.InvalidOperationException", reloaded.ExceptionHandlers[0].CatchTypeText);
		Assert.Equal(tryStartIndex, reloaded.ExceptionHandlers[0].TryStartIndex);
		Assert.Equal(tryEndIndex, reloaded.ExceptionHandlers[0].TryEndIndex);

		// Reversed range is invalid; apply leaves live assembly untouched.
		var bad = reloaded.Clone();
		bad.ExceptionHandlers[0].TryStart = bad.Instructions[tryEndIndex];
		bad.ExceptionHandlers[0].TryEnd = bad.Instructions[tryStartIndex];
		var badValidation = s.Editor.Validate(bad);
		Assert.Contains(badValidation.Errors, e => e.Kind == IlIssueKind.ExceptionHandler);
		var before = MetadataEditor.CaptureSnapshot(s.Assembly);
		var failed = s.Editor.Apply(s.Assembly, bad);
		Assert.False(failed.Success);
		Assert.Equal(before, MetadataEditor.CaptureSnapshot(s.Assembly));

		// Add/remove handler and invalid catch type.
		var added = bad.AddExceptionHandler();
		added.HandlerType = ExceptionHandlerType.Finally;
		Assert.Equal(3, bad.ExceptionHandlers.Count);
		Assert.True(bad.RemoveExceptionHandler(added));
		Assert.Equal(2, bad.ExceptionHandlers.Count);

		// Handler endpoints that shift with inserted instructions stay attached to the same instruction object.
		var mv = s.Editor.Load(s.Assembly, token);
		var eh = mv.ExceptionHandlers[0];
		var tryStartModel = eh.TryStart!;
		var oldIndex = tryStartModel.Index;
		var inserted = mv.InsertInstruction(oldIndex, OpCodes.Nop);
		Assert.Equal(oldIndex + 1, eh.TryStartIndex);
		Assert.Same(tryStartModel, eh.TryStart);
		Assert.True(mv.RemoveInstruction(inserted));
		Assert.Equal(oldIndex, eh.TryStartIndex);
	}

	// ---------------------------------------------------------------------
	// Invalid operands / targets / apply isolation
	// ---------------------------------------------------------------------

	[Fact]
	public void Clone_PreservesOriginalLocalTypeSignatures()
	{
		using var s = new Session();
		var method = s.Method("<BuildReportAsync>d__5", "MoveNext");
		var model = s.Editor.Load(s.Assembly, (int)method.MDToken.Raw);
		Assert.False(s.Editor.Validate(model).HasErrors);
		Assert.Contains(model.Locals, l => l.TypeText.Contains('<'));
		var clone = model.Clone();
		var validation = s.Editor.Validate(clone);
		Assert.False(validation.HasErrors, string.Join("\n", validation.Errors.Select(e => e.Message)));
		var result = s.Editor.Apply(s.Assembly, clone);
		Assert.True(result.Success, result.Error);
	}

	[Fact]
	public void Invalid_Targets_Tokens_And_OperandKinds_ReportErrors_And_DoNotMutate()
	{
		using var s = new Session();
		var method = s.Method("TaskBoard", "Classify");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		var branch = model.Instructions.First(i => i.OperandKind == IlOperandKind.BranchTarget);
		var target = branch.BranchTarget!;
		// Remove the target instruction: branch becomes invalid.
		model.RemoveInstruction(target);
		var validation = s.Editor.Validate(model);
		Assert.Contains(validation.Errors, e => e.Kind == IlIssueKind.BranchTarget && e.Message.Contains("removed", StringComparison.OrdinalIgnoreCase));
		var before = MetadataEditor.CaptureSnapshot(s.Assembly);
		var failed = s.Editor.Apply(s.Assembly, model);
		Assert.False(failed.Success);
		Assert.NotNull(failed.Issues);
		Assert.Contains(failed.Issues!, i => i.IsError);
		Assert.Equal(before, MetadataEditor.CaptureSnapshot(s.Assembly));
		Assert.False(s.Assembly.HasInMemoryEdits);
		Assert.False(s.Assembly.IsDirty);

		// Invalid metadata token.
		using var s2 = new Session();
		var addAsync = s2.Method("InMemoryTaskRepository", "AddAsync");
		var addToken = (int)addAsync.MDToken.Raw;
		var addModel = s2.Editor.Load(s2.Assembly, addToken);
		var call = addModel.Instructions.First(i => i.OperandKind == IlOperandKind.Method);
		call.MetadataToken = 0x0AFFFFFF;
		var tokenValidation = s2.Editor.Validate(addModel);
		Assert.Contains(tokenValidation.Errors, e => e.Kind == IlIssueKind.Operand);
		var before2 = MetadataEditor.CaptureSnapshot(s2.Assembly);
		var failed2 = s2.Editor.Apply(s2.Assembly, addModel);
		Assert.False(failed2.Success);
		Assert.Equal(before2, MetadataEditor.CaptureSnapshot(s2.Assembly));

		// Invalid local operand (removed local).
		using var s3 = new Session();
		var m3 = s3.Method("InMemoryTaskRepository", "AddAsync");
		var model3 = s3.Editor.Load(s3.Assembly, (int)m3.MDToken.Raw);
		var localUse = model3.Instructions.FirstOrDefault(i => i.OperandKind == IlOperandKind.Local && i.Local is not null);
		Assert.NotNull(localUse);
		model3.RemoveLocal(localUse!.Local!);
		var localValidation = s3.Editor.Validate(model3);
		Assert.Contains(localValidation.Errors, e => e.Kind == IlIssueKind.Local);
		Assert.False(s3.Editor.Apply(s3.Assembly, model3).Success);

		// Unknown opcode.
		using var s4 = new Session();
		var m4 = s4.Method("TaskBoardExtensions", "Describe");
		var model4 = s4.Editor.Load(s4.Assembly, (int)m4.MDToken.Raw);
		model4.Instructions[0].OpCode = OpCodes.UNKNOWN1;
		Assert.Contains(s4.Editor.Validate(model4).Errors, e => e.Kind == IlIssueKind.Syntax);
		Assert.False(s4.Editor.Apply(s4.Assembly, model4).Success);
	}

	[Fact]
	public void StackValidation_MaxStack_And_Warnings()
	{
		using var s = new Session();
		var method = s.Method("InMemoryTaskRepository", "AddAsync");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		// Stack underflow: insert pop at start.
		var bad = model.Clone();
		bad.InsertInstruction(0, OpCodes.Pop);
		var badValidation = s.Editor.Validate(bad);
		Assert.Contains(badValidation.Errors, e => e.Kind == IlIssueKind.StackUnderflow);
		Assert.False(s.Editor.Apply(s.Assembly, bad).Success);

		// MaxStack too small.
		var tooSmall = model.Clone();
		tooSmall.MaxStack = 0;
		tooSmall.KeepOldMaxStack = true;
		var maxValidation = s.Editor.Validate(tooSmall);
		Assert.Contains(maxValidation.Errors, e => e.Kind == IlIssueKind.MaxStackTooSmall);
		var needed = s.Editor.ComputeRequiredMaxStack(tooSmall);
		Assert.True(needed > 0);
		tooSmall.MaxStack = (ushort)needed;
		Assert.False(s.Editor.Validate(tooSmall).Errors.Any());

		// Unreachable code is a warning and does not block apply.
		var warning = model.Clone();
		warning.InsertInstruction(warning.Instructions.Count, OpCodes.Nop);
		var warnValidation = s.Editor.Validate(warning);
		Assert.Contains(warnValidation.Warnings, e => e.Kind == IlIssueKind.UnreachableCode);
		Assert.False(warnValidation.HasErrors);
		var result = s.Editor.Apply(s.Assembly, warning);
		Assert.True(result.Success, result.Error);
	}

	[Fact]
	public void KeepOldMaxStack_PreservesCustomMaxStack()
	{
		using var s = new Session();
		var method = s.Method("TaskBoardExtensions", "Describe");
		var token = (int)method.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, token);
		model.KeepOldMaxStack = true;
		model.MaxStack = 42;
		var result = s.Editor.Apply(s.Assembly, model);
		Assert.True(result.Success, result.Error);
		var reloaded = s.Editor.Load(s.Assembly, token);
		Assert.Equal(42, reloaded.MaxStack);
	}

	// ---------------------------------------------------------------------
	// Non-editable methods
	// ---------------------------------------------------------------------

	[Fact]
	public void NonEditable_Methods_ReportReason_AndApplyDoesNotMutate()
	{
		using var s = new Session();
		var iface = s.Assembly.Module.GetTypes().First(t => t.Name == "ITaskRepository");
		var abstractMethod = iface.Methods.First(m => m.Name == "AddAsync");
		var abstractToken = (int)abstractMethod.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, abstractToken);
		Assert.False(model.IsEditable);
		Assert.Equal(IlBodyKind.None, model.BodyKind);
		Assert.False(string.IsNullOrEmpty(model.NotEditableReason));
		Assert.Empty(model.Instructions);
		Assert.Empty(s.Editor.Validate(model).Issues);

		var before = MetadataEditor.CaptureSnapshot(s.Assembly);
		var result = s.Editor.Apply(s.Assembly, model);
		Assert.False(result.Success);
		Assert.Contains("abstract", result.Error, StringComparison.OrdinalIgnoreCase);
		Assert.Equal(before, MetadataEditor.CaptureSnapshot(s.Assembly));
		Assert.False(s.Assembly.HasInMemoryEdits);

		var stub = s.Editor.ApplyStub(s.Assembly, abstractToken);
		Assert.False(stub.Success);
		Assert.Equal(before, MetadataEditor.CaptureSnapshot(s.Assembly));

		// Non-existent token.
		Assert.Throws<InvalidOperationException>(() => s.Editor.Load(s.Assembly, 0x06FFFFFF));
	}

	// ---------------------------------------------------------------------
	// Stub replacement
	// ---------------------------------------------------------------------

	[Fact]
	public void StubReplacement_Default_ReturnsDefaults_AndInvokesSafely()
	{
		using var s = new Session();
		// String return type default stub -> ldnull; ret.
		var describe = s.Method("TaskBoardExtensions", "Describe");
		var describeToken = (int)describe.MDToken.Raw;
		var result = s.Editor.ApplyStub(s.Assembly, describeToken, IlStubKind.Default);
		Assert.True(result.Success, result.Error);
		AssertReplacementValid(s.Assembly);
		var saved = s.WriteCurrentAssemblyBytes();
		var alcAssembly = LoadIntoAlc(saved, out var alc);
		try
		{
			var itemType = alcAssembly.GetType("DnSpy.SampleLibrary.WorkItem")!;
			var priorityType = alcAssembly.GetType("DnSpy.SampleLibrary.Priority")!;
			var item = Activator.CreateInstance(itemType, 1, "t", Enum.Parse(priorityType, "Normal"))!;
			var extensions = alcAssembly.GetType("DnSpy.SampleLibrary.TaskBoardExtensions")!;
			Assert.Null(extensions.GetMethod("Describe")!.Invoke(null, new[] { item }));
		}
		finally
		{
			alc.Unload();
		}

		// Void method default stub -> ret only.
		var subscribe = s.Method("TaskBoard", "Subscribe");
		var subscribeToken = (int)subscribe.MDToken.Raw;
		var subscribeResult = s.Editor.ApplyStub(s.Assembly, subscribeToken, IlStubKind.Default);
		Assert.True(subscribeResult.Success, subscribeResult.Error);
		var reloadedSubscribe = s.Editor.Load(s.Assembly, subscribeToken);
		Assert.Single(reloadedSubscribe.Instructions);
		Assert.Equal(Code.Ret, reloadedSubscribe.Instructions[0].OpCode.Code);

		// Value type return default (DateTime getter) -> initobj local + ldloc + ret.
		var createdAt = s.Method("WorkItem", "get_CreatedAt");
		var createdToken = (int)createdAt.MDToken.Raw;
		var createdResult = s.Editor.ApplyStub(s.Assembly, createdToken, IlStubKind.ReturnDefault);
		Assert.True(createdResult.Success, createdResult.Error);
		AssertReplacementValid(s.Assembly);
		var saved2 = s.WriteCurrentAssemblyBytes();
		var alc2 = LoadIntoAlc(saved2, out var alcContext2);
		try
		{
			var itemType = alc2.GetType("DnSpy.SampleLibrary.WorkItem")!;
			var priorityType = alc2.GetType("DnSpy.SampleLibrary.Priority")!;
			var item = Activator.CreateInstance(itemType, 1, "t", Enum.Parse(priorityType, "Normal"))!;
			var value = (DateTime)itemType.GetProperty("CreatedAt")!.GetValue(item)!;
			Assert.Equal(default, value);
		}
		finally
		{
			alcContext2.Unload();
		}

		// Options default stub for a constructor calls base constructor and is invokable.
		var ctor = s.Method("TaskBoard", ".ctor");
		var ctorToken = (int)ctor.MDToken.Raw;
		var ctorResult = s.Editor.ApplyStub(s.Assembly, ctorToken, IlStubKind.Default);
		Assert.True(ctorResult.Success, ctorResult.Error);
		var saved3 = s.WriteCurrentAssemblyBytes();
		var alc3 = LoadIntoAlc(saved3, out var alcContext3);
		try
		{
			var repoType = alc3.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository")!;
			var repo = Activator.CreateInstance(repoType)!;
			var boardType = alc3.GetType("DnSpy.SampleLibrary.TaskBoard")!;
			var board = Activator.CreateInstance(boardType, repo);
			Assert.NotNull(board);
		}
		finally
		{
			alcContext3.Unload();
		}
	}

	[Fact]
	public void StubReplacement_Variants_ReturnTrueFalseNullThrowNull_AndCommands()
	{
		// ReturnTrue / ReturnFalse on the Count property getter (int).
		using var s = new Session();
		var repoTypeDef = s.Assembly.Module.GetTypes().First(t => t.Name == "InMemoryTaskRepository");
		var getCount = repoTypeDef.Methods.First(m => m.Name == "get_Count");
		var countToken = (int)getCount.MDToken.Raw;
		var trueResult = s.Editor.ApplyStub(s.Assembly, countToken, IlStubKind.ReturnTrue);
		Assert.True(trueResult.Success, trueResult.Error);
		var savedTrue = s.WriteCurrentAssemblyBytes();
		var alc = LoadIntoAlc(savedTrue, out var ctx);
		try
		{
			var repo = Activator.CreateInstance(alc.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository")!)!;
			Assert.Equal(1, (int)alc.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository")!.GetProperty("Count")!.GetValue(repo)!);
		}
		finally { ctx.Unload(); }

		var falseResult = s.Editor.ApplyStub(s.Assembly, countToken, IlStubKind.ReturnFalse);
		Assert.True(falseResult.Success, falseResult.Error);
		var savedFalse = s.WriteCurrentAssemblyBytes();
		var alc2 = LoadIntoAlc(savedFalse, out var ctx2);
		try
		{
			var repo = Activator.CreateInstance(alc2.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository")!)!;
			Assert.Equal(0, (int)alc2.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository")!.GetProperty("Count")!.GetValue(repo)!);
		}
		finally { ctx2.Unload(); }

		// ReturnNull and ThrowNull on Classify (string).
		var classify = s.Method("TaskBoard", "Classify");
		var classifyToken = (int)classify.MDToken.Raw;
		Assert.True(MethodBodyCommands.ReplaceMethodBodyWithStub(s.Assembly, classifyToken, IlStubKind.ReturnNull).Success);
		var savedNull = s.WriteCurrentAssemblyBytes();
		var alc3 = LoadIntoAlc(savedNull, out var ctx3);
		try
		{
			var repo = Activator.CreateInstance(alc3.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository")!)!;
			var board = Activator.CreateInstance(alc3.GetType("DnSpy.SampleLibrary.TaskBoard")!, repo)!;
			Assert.Null(alc3.GetType("DnSpy.SampleLibrary.TaskBoard")!.GetMethod("Classify")!.Invoke(board, new object?[] { 5 }));
		}
		finally { ctx3.Unload(); }

		var throwResult = MethodBodyCommands.ReplaceMethodBodyWithStub(s.Assembly, classifyToken, IlStubKind.ThrowNull);
		Assert.True(throwResult.Success, throwResult.Error);
		var savedThrow = s.WriteCurrentAssemblyBytes();
		var alc4 = LoadIntoAlc(savedThrow, out var ctx4);
		try
		{
			var repo = Activator.CreateInstance(alc4.GetType("DnSpy.SampleLibrary.InMemoryTaskRepository")!)!;
			var board = Activator.CreateInstance(alc4.GetType("DnSpy.SampleLibrary.TaskBoard")!, repo)!;
			var ex = Assert.Throws<TargetInvocationException>(() =>
				alc4.GetType("DnSpy.SampleLibrary.TaskBoard")!.GetMethod("Classify")!.Invoke(board, new object?[] { 5 }));
			Assert.IsType<NullReferenceException>(ex.InnerException);
		}
		finally { ctx4.Unload(); }

		// Stub command list includes the baseline default first plus variants.
		var commands = MethodBodyCommands.StubCommands;
		Assert.Equal(IlStubKind.Default, commands[0].Kind);
		Assert.Contains(commands, c => c.Kind == IlStubKind.ReturnDefault);
		Assert.Contains(commands, c => c.Kind == IlStubKind.ReturnTrue);
		Assert.Contains(commands, c => c.Kind == IlStubKind.ReturnFalse);
		Assert.Contains(commands, c => c.Kind == IlStubKind.ReturnNull);
		Assert.Contains(commands, c => c.Kind == IlStubKind.ThrowNull);
	}

	// ---------------------------------------------------------------------
	// Copy IL bytes / token candidates
	// ---------------------------------------------------------------------

	[Fact]
	public void CopyILBytes_MatchesRawFileBytes_AndReflectsEdits()
	{
		using var s = new Session();
		var method = s.Method("TaskBoard", "Classify");
		var token = (int)method.MDToken.Raw;
		var body = (CilBody)method.Body;
		body.UpdateInstructionOffsets();
		var md = (ModuleDefMD)s.Assembly.Module;
		var pe = md.Metadata.PEImage;
		var fileBytes = File.ReadAllBytes(s.AssemblyPath);
		var codeFileOffset = (int)pe.ToFileOffset(method.RVA) + body.HeaderSize;
		var first = body.Instructions[0];
		var firstSize = first.GetSize();
		var expected = new StringBuilder();
		for (var i = 0; i < firstSize; i++)
			expected.Append(fileBytes[codeFileOffset + (int)first.Offset + i].ToString("X2"));
		var one = IlMethodEditor.GetILBytes(s.Assembly, token, new[] { 0 });
		Assert.True(one.Success, one.Error);
		Assert.Equal(expected.ToString(), one.Hex);
		Assert.Equal(firstSize, one.Bytes.Length);
		Assert.Equal(Convert.ToBase64String(one.Bytes), one.Base64);
		Assert.False(one.HadUnknownBytes);

		// Whole method body matches sum of instruction sizes.
		var all = MethodBodyCommands.CopyILBytes(s.Assembly, token);
		Assert.True(all.Success, all.Error);
		var totalSize = body.Instructions.Sum(i => i.GetSize());
		Assert.Equal(totalSize * 2, all.Hex.Length);
		Assert.Equal(totalSize, all.Bytes.Length);
		Assert.Equal(all.Hex, MethodBodyCommands.CopyILBytesHex(s.Assembly, token));

		// After replacing the body, Copy IL Bytes reflects the new in-memory body.
		var describe = s.Method("TaskBoardExtensions", "Describe");
		var describeToken = (int)describe.MDToken.Raw;
		var model = s.Editor.Load(s.Assembly, describeToken);
		while (model.Instructions.Count > 0)
			model.RemoveInstructionAt(model.Instructions.Count - 1);
		model.Locals.Clear();
		model.ExceptionHandlers.Clear();
		model.AddInstruction(OpCodes.Ldc_I4_1);
		model.AddInstruction(OpCodes.Ret);
		model.MaxStack = 1;
		Assert.True(s.Editor.Apply(s.Assembly, model).Success);
		var patched = IlMethodEditor.GetILBytes(s.Assembly, describeToken);
		Assert.True(patched.Success, patched.Error);
		Assert.Equal("17" + "2A", patched.Hex);
		Assert.Equal(new byte[] { 0x17, 0x2A }, patched.Bytes);

		// Out of range instruction index fails cleanly.
		Assert.False(IlMethodEditor.GetILBytes(s.Assembly, token, new[] { 9999 }).Success);
		// Non-editable / missing methods fail cleanly.
		var ifaceMethod = s.Assembly.Module.GetTypes().First(t => t.Name == "ITaskRepository").Methods.First(m => m.Name == "AddAsync");
		Assert.False(IlMethodEditor.GetILBytes(s.Assembly, (int)ifaceMethod.MDToken.Raw).Success);
		Assert.False(IlMethodEditor.GetILBytes(s.Assembly, 0x06FFFFFF).Success);
	}

	[Fact]
	public void Synthetic_Calli_StandAloneSig_And_FilterHandler_RoundTrip()
	{
		using var dir = new TempDirHolder();
		var path = Path.Combine(dir.Path, "Synth.dll");
		var module = new ModuleDefUser("Synth") { Kind = ModuleKind.Dll };
		var asm = new AssemblyDefUser("Synth");
		asm.Modules.Add(module);
		var cor = module.CorLibTypes;
		var type = new TypeDefUser("Synth", "C");
		module.Types.Add(type);

		var calli = new MethodDefUser("Calli", MethodSig.CreateStatic(cor.Void));
		calli.Attributes = dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static;
		type.Methods.Add(calli);
		module.UpdateRowId(calli);
		var calliSig = MethodSig.CreateStatic(cor.Void, cor.Int32);
		calli.Body = new CilBody { MaxStack = 2, KeepOldMaxStack = true };
		calli.Body.Instructions.Add(Instruction.Create(OpCodes.Ldnull));
		calli.Body.Instructions.Add(Instruction.Create(OpCodes.Ldc_I4_0));
		calli.Body.Instructions.Add(Instruction.Create(OpCodes.Calli, calliSig));
		calli.Body.Instructions.Add(Instruction.Create(OpCodes.Ret));

		var filterMethod = new MethodDefUser("Filter", MethodSig.CreateStatic(cor.Void));
		filterMethod.Attributes = dnlib.DotNet.MethodAttributes.Public | dnlib.DotNet.MethodAttributes.Static;
		type.Methods.Add(filterMethod);
		module.UpdateRowId(filterMethod);
		var fRet = Instruction.Create(OpCodes.Ret);
		var fTryStart = Instruction.Create(OpCodes.Nop);
		var fLeaveTry = Instruction.Create(OpCodes.Leave, fRet);
		var fFilterStart = Instruction.Create(OpCodes.Pop);
		var fLdc = Instruction.Create(OpCodes.Ldc_I4_0);
		var fEndFilter = Instruction.Create(OpCodes.Endfilter);
		var fHandlerStart = Instruction.Create(OpCodes.Pop);
		var fLeaveHandler = Instruction.Create(OpCodes.Leave, fRet);
		filterMethod.Body = new CilBody { MaxStack = 2, KeepOldMaxStack = true };
		foreach (var instr in new[]
		{
			fTryStart, fLeaveTry, fFilterStart, fLdc, fEndFilter, fHandlerStart, fLeaveHandler, fRet,
		})
			filterMethod.Body.Instructions.Add(instr);
		filterMethod.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Filter)
		{
			TryStart = fTryStart,
			TryEnd = fFilterStart,
			FilterStart = fFilterStart,
			HandlerStart = fHandlerStart,
			HandlerEnd = fRet,
		});

		using (var stream = File.Create(path))
		{
			var writeOptions = new ModuleWriterOptions(module) { Logger = DummyLogger.ThrowModuleWriterExceptionOnErrorInstance };
			module.Write(stream, writeOptions);
		}

		using var workspace = new AssemblyWorkspace();
		var assembly = workspace.LoadAssembly(path, new AssemblyLoadOptions { LoadSymbols = false });
		var editor = new IlMethodEditor();

		// Calli / InlineSig operand decodes as a standalone signature token and applies cleanly.
		var calliDef = type.Methods.First(m => m.Name == "Calli");
		var calliToken = (int)calliDef.MDToken.Raw;
		var calliModel = editor.Load(assembly, calliToken);
		var calliInstr = calliModel.Instructions.First(i => i.OpCode.Code == Code.Calli);
		Assert.Equal(IlOperandKind.MethodSig, calliInstr.OperandKind);
		Assert.Equal(0x11u, calliInstr.MetadataToken >> 24);
		Assert.NotEqual(0u, calliInstr.MetadataToken);
		var calliValidation = editor.Validate(calliModel);
		Assert.False(calliValidation.HasErrors, string.Join("\n", calliValidation.Errors.Select(e => e.Message)));
		var sigCandidates = IlMethodEditor.EnumerateTokenCandidates(assembly, IlOperandKind.MethodSig);
		Assert.Contains(sigCandidates, c => c.Token == calliInstr.MetadataToken && c.Kind == "StandAloneSig");
		var calliResult = editor.Apply(assembly, calliModel);
		Assert.True(calliResult.Success, calliResult.Error);
		var calliReloaded = editor.Load(assembly, calliToken);
		var calliReloadedInstr = calliReloaded.Instructions.First(i => i.OpCode.Code == Code.Calli);
		Assert.Equal(IlOperandKind.MethodSig, calliReloadedInstr.OperandKind);
		Assert.Equal(calliInstr.MetadataToken, calliReloadedInstr.MetadataToken);

		// Filter handler round-trips with FilterStart and rejects missing FilterStart.
		var filterDef = type.Methods.First(m => m.Name == "Filter");
		var filterToken = (int)filterDef.MDToken.Raw;
		var filterModel = editor.Load(assembly, filterToken);
		Assert.Single(filterModel.ExceptionHandlers);
		var filterEh = filterModel.ExceptionHandlers[0];
		Assert.Equal(ExceptionHandlerType.Filter, filterEh.HandlerType);
		Assert.NotNull(filterEh.FilterStart);
		Assert.Equal(2, filterEh.FilterStartIndex);
		var filterValidation = editor.Validate(filterModel);
		Assert.False(filterValidation.HasErrors, string.Join("\n", filterValidation.Errors.Select(e => e.Message)));
		var filterResult = editor.Apply(assembly, filterModel);
		Assert.True(filterResult.Success, filterResult.Error);
		var filterReloaded = editor.Load(assembly, filterToken);
		Assert.Equal(ExceptionHandlerType.Filter, filterReloaded.ExceptionHandlers[0].HandlerType);
		Assert.Equal(filterEh.FilterStartIndex, filterReloaded.ExceptionHandlers[0].FilterStartIndex);
		Assert.Equal(filterEh.HandlerStartIndex, filterReloaded.ExceptionHandlers[0].HandlerStartIndex);

		var brokenFilter = filterReloaded.Clone();
		brokenFilter.ExceptionHandlers[0].FilterStart = null;
		var brokenValidation = editor.Validate(brokenFilter);
		Assert.Contains(brokenValidation.Errors, e => e.Kind == IlIssueKind.ExceptionHandler && e.Message.Contains("FilterStart", StringComparison.Ordinal));

		// Builder emits a working Filter clause.
		var clone = ModuleDefMD.Load(MetadataEditor.CaptureSnapshot(assembly), new ModuleCreationOptions { TryToLoadPdbFromDisk = false });
		var cloneMethod = IlMethodEditor.FindMethodByToken(clone, filterToken)!;
		var built = editor.BuildBody(clone, cloneMethod, filterReloaded);
		Assert.Single(built.ExceptionHandlers);
		Assert.Equal(ExceptionHandlerType.Filter, built.ExceptionHandlers[0].HandlerType);
		Assert.NotNull(built.ExceptionHandlers[0].FilterStart);
		Assert.Null(built.ExceptionHandlers[0].CatchType);
	}

	private sealed class TempDirHolder : IDisposable
	{
		public string Path { get; } = CreateTempDir();
		public TempDirHolder() => Directory.CreateDirectory(Path);
		public void Dispose() => TryDeleteDirectory(Path);
	}

	[Fact]
	public void TokenCandidates_And_UserStrings_AreEnumerated()
	{
		using var s = new Session();
		var fields = IlMethodEditor.EnumerateTokenCandidates(s.Assembly, IlOperandKind.Field);
		Assert.NotEmpty(fields);
		Assert.Contains(fields, c => c.Display.Contains("_repository", StringComparison.Ordinal) && c.Kind == "FieldDef");
		var methods = IlMethodEditor.EnumerateTokenCandidates(s.Assembly, IlOperandKind.Method);
		Assert.NotEmpty(methods);
		Assert.Contains(methods, c => c.Display.Contains("Interlocked::Increment", StringComparison.Ordinal));
		Assert.Contains(methods, c => c.Kind == "MemberRef");
		var types = IlMethodEditor.EnumerateTokenCandidates(s.Assembly, IlOperandKind.Type);
		Assert.Contains(types, c => c.Display == "DnSpy.SampleLibrary.TaskBoard" && c.Kind == "TypeDef");
		Assert.Contains(types, c => c.Kind == "TypeRef");
		var tokens = IlMethodEditor.EnumerateTokenCandidates(s.Assembly, IlOperandKind.Token);
		Assert.True(tokens.Count >= methods.Count);
		var userStrings = IlMethodEditor.EnumerateUserStrings(s.Assembly);
		Assert.NotEmpty(userStrings);
		Assert.Contains(userStrings, u => u.Value == "nothing");
		Assert.All(userStrings, u => Assert.StartsWith("0x7", u.TokenText));

		// Formatting a string operand is quoted.
		var method = s.Method("TaskBoard", "Classify");
		var model = s.Editor.Load(s.Assembly, (int)method.MDToken.Raw);
		var ldstr = model.Instructions.First(i => i.OperandKind == IlOperandKind.String && i.StringValue == "nothing");
		Assert.Equal("\"nothing\"", IlFormatter.FormatOperand(model, ldstr));
	}
}
