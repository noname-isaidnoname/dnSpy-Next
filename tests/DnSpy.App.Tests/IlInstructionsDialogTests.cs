using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using dnlib.DotNet;
using dnlib.DotNet.Emit;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class IlInstructionsDialogTests
{
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private sealed class Session : IDisposable
	{
		public string Dir { get; }
		public string AssemblyPath { get; }
		public AssemblyWorkspace Workspace { get; }
		public LoadedAssembly Assembly { get; }

		public Session()
		{
			ThemeManager.Apply(ThemeKind.Dark);
			Dir = Path.Combine(Path.GetTempPath(), "dnspy-next-il-dialog", Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(Dir);
			AssemblyPath = Path.Combine(Dir, "DnSpy.SampleLibrary.dll");
			File.Copy(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, AssemblyPath, overwrite: true);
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

		public void Dispose()
		{
			Workspace.Dispose();
			try
			{
				if (Directory.Exists(Dir))
					Directory.Delete(Dir, recursive: true);
			}
			catch
			{
				// best effort
			}
		}
	}

	private static void ForceRender(Window window)
	{
		Dispatcher.UIThread.RunJobs();
		AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
		Dispatcher.UIThread.RunJobs();
	}

	private static byte[] CapturePng(Window window, string name)
	{
		ForceRender(window);
		var frame = window.CaptureRenderedFrame();
		Assert.NotNull(frame);
		Directory.CreateDirectory(ArtifactDirectory);
		var path = Path.Combine(ArtifactDirectory, name + ".png");
		frame!.Save(path, PngBitmapEncoderOptions.Default);
		var bytes = File.ReadAllBytes(path);
		Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
		return bytes;
	}

	[AvaloniaFact]
	public void Dialog_LoadsAsyncMoveNext_Renders_WithLocalsHandlersAndValidation()
	{
		using var s = new Session();
		var method = s.Method("<BuildReportAsync>d__5", "MoveNext");
		var token = (int)method.MDToken.Raw;
		var dialog = new IlInstructionsDialog(s.Assembly, token);
		try
		{
			dialog.Show();
			ForceRender(dialog);
			var vm = dialog.ViewModel;
			Assert.True(vm.IsEditable);
			Assert.False(vm.HasNotEditableMessage);
			Assert.Equal("IL (CIL)", vm.BodyKindText);
			Assert.Equal(token, vm.MethodToken);
			Assert.Contains("0x", vm.MethodTokenText.ToLowerInvariant());
			// Counts vary between Debug/Release sample builds (optimized locals); compare
			// against a direct editor load of the same method instead of fixed numbers.
			var expected = new IlMethodEditor().Load(s.Assembly, token);
			Assert.True(vm.Instructions.Count > 100);
			Assert.Equal(expected.Instructions.Count, vm.Instructions.Count);
			Assert.Equal(expected.Locals.Count, vm.Locals.Count);
			Assert.Equal(expected.ExceptionHandlers.Count, vm.ExceptionHandlers.Count);
			Assert.Contains(vm.Instructions, r => r.IsSwitchOperand);
			Assert.Contains(vm.Instructions, r => r.IsTokenOperand);
			Assert.Contains(vm.Instructions, r => r.IsLocalOperand);
			Assert.Contains(vm.Instructions, r => r.IsBranchTargetOperand);
			Assert.Contains(vm.Instructions, r => r.IsTextOperand && r.IsStringOperand);
			Assert.True(vm.Instructions.All(r => !string.IsNullOrEmpty(r.OpCodeChoices.FirstOrDefault()?.Name)));
			Assert.True(vm.Instructions[0].Index == 0);
			Assert.Equal("0000", vm.Instructions[0].OffsetText);

			// Validation runs on load and the method is valid.
			Assert.False(vm.HasErrors, vm.ErrorsSummary);
			Assert.True(vm.CanApply);
			Assert.Equal("Instructions", GetSelectedTabHeader(dialog));

			vm.SelectInstructionIndex(60);
			ForceRender(dialog);
			Assert.Equal(60, vm.SelectedInstruction?.Index);
			Assert.Contains("Instruction #60", vm.SelectedInstructionText);

			// Exception handlers tab and locals tab render as well.
			vm.SelectedTabIndex = 2;
			ForceRender(dialog);
			Assert.Equal("Exception Handlers", GetSelectedTabHeader(dialog));
			vm.SelectedTabIndex = 1;
			ForceRender(dialog);
			Assert.Equal("Locals", GetSelectedTabHeader(dialog));
			vm.SelectedTabIndex = 0;
			vm.SelectInstructionIndex(60);
			ForceRender(dialog);

			var bytes = CapturePng(dialog, "il-instructions-dialog");
			Assert.Equal(0x89, bytes[0]);
			Assert.Equal((byte)'P', bytes[1]);
			Assert.True(bytes.Length > 5_000);
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	private static string? GetSelectedTabHeader(IlInstructionsDialog dialog)
	{
		var tabs = dialog.GetVisualDescendants().OfType<TabControl>().FirstOrDefault();
		return (tabs?.SelectedItem as TabItem)?.Header as string;
	}

	[AvaloniaFact]
	public async Task Dialog_EditOperand_UndoRedo_Apply_UpdatesWorkspaceAndSaveReload()
	{
		using var s = new Session();
		var method = s.Method("TaskBoard", "Classify");
		var token = (int)method.MDToken.Raw;
		var dialog = new IlInstructionsDialog(s.Assembly, token);
		try
		{
			dialog.Show();
			ForceRender(dialog);
			var vm = dialog.ViewModel;
			var row = vm.Instructions.First(r => r.Model.OpCode.Code == Code.Ldstr && r.Model.OperandKind == IlOperandKind.String && r.Model.StringValue == "nothing");
			Assert.Equal("nothing", row.OperandText);
			row.ApplyOperandText("patched");
			Assert.Equal("patched", row.Model.StringValue);
			Assert.False(vm.HasErrors, vm.ErrorsSummary);
			Assert.True(vm.CanApply);

			// Undo / redo restores and reapplies the edit.
			vm.UndoCommand.Execute(null);
			Assert.Contains(vm.Instructions, r => r.Model.OpCode.Code == Code.Ldstr && r.Model.StringValue == "nothing");
			vm.RedoCommand.Execute(null);
			var patchedRow = vm.Instructions.FirstOrDefault(r => r.Model.OpCode.Code == Code.Ldstr && r.Model.StringValue == "patched");
			Assert.NotNull(patchedRow);
			patchedRow!.ApplyOperandText("patched");

			var callbackInvoked = false;
			IlEditResult? callbackResult = null;
			dialog.OnAppliedAsync = result =>
			{
				callbackInvoked = true;
				callbackResult = result;
				return Task.CompletedTask;
			};
			var ok = await dialog.ApplyAsync();
			Assert.True(ok, vm.ErrorSummary);
			Assert.True(callbackInvoked);
			Assert.NotNull(callbackResult);
			Assert.True(callbackResult!.Success);
			Assert.Equal(token, callbackResult.MethodToken);
			Assert.True(s.Assembly.HasInMemoryEdits);
			Assert.True(s.Assembly.IsDirty);
			Assert.False(dialog.IsVisible);

			// Decompiler reads the in-memory edited image (IL and C#).
			var il = s.Workspace.Decompiler.Decompile(s.Assembly, token, DecompilerLanguage.IL);
			Assert.Null(il.Error);
			Assert.Contains("patched", il.Text);
			Assert.DoesNotContain("\"nothing\"", il.Text);
			var cs = s.Workspace.Decompiler.Decompile(s.Assembly, token, DecompilerLanguage.CSharp);
			Assert.Null(cs.Error);
			Assert.Contains("patched", cs.Text);

			// Saved bytes reload cleanly and contain the edited string literal.
			var bytes = s.Assembly.GetInMemoryModuleBytes();
			Assert.NotNull(bytes);
			var savedPath = Path.Combine(s.Dir, "saved-classify.dll");
			File.WriteAllBytes(savedPath, bytes!);
			using var reloadWorkspace = new AssemblyWorkspace();
			var reloaded = reloadWorkspace.LoadAssembly(savedPath, new AssemblyLoadOptions { LoadSymbols = false });
			var reloadedMethod = reloaded.Module.GetTypes().First(t => t.Name == "TaskBoard").Methods.First(m => m.Name == "Classify");
			var model = new IlMethodEditor().Load(reloaded, (int)reloadedMethod.MDToken.Raw);
			Assert.Contains(model.Instructions, i => i.OperandKind == IlOperandKind.String && i.StringValue == "patched");
			Assert.DoesNotContain(model.Instructions, i => i.OperandKind == IlOperandKind.String && i.StringValue == "nothing");
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task Dialog_ValidationErrors_AreDisplayed_BlockApply_AndDoNotMutateAssembly()
	{
		using var s = new Session();
		var method = s.Method("TaskBoard", "Classify");
		var token = (int)method.MDToken.Raw;
		var dialog = new IlInstructionsDialog(s.Assembly, token);
		try
		{
			dialog.Show();
			ForceRender(dialog);
			var vm = dialog.ViewModel;

			// Remove the target of a branch instruction -> validation error.
			var branchRow = vm.Instructions.First(r => r.IsBranchTargetOperand && r.Model.BranchTarget is not null);
			var targetRow = vm.Instructions[branchRow.Model.BranchTarget!.Index];
			vm.SelectedInstruction = targetRow;
			vm.RemoveInstructionCommand.Execute(null);
			Assert.True(vm.HasErrors);
			Assert.False(vm.CanApply);
			Assert.Contains(vm.ValidationIssues, i => i.IsError && i.Message.Contains("removed", StringComparison.OrdinalIgnoreCase));
			Assert.False(string.IsNullOrEmpty(vm.ErrorsSummary));

			vm.SelectedTabIndex = 3;
			ForceRender(dialog);
			Assert.Equal("Validation", GetSelectedTabHeader(dialog));
			var validationPng = CapturePng(dialog, "il-instructions-dialog-validation");
			Assert.True(validationPng.Length > 5_000);

			var before = MetadataEditor.CaptureSnapshot(s.Assembly);
			var applied = await dialog.ApplyAsync();
			Assert.False(applied);
			Assert.True(dialog.IsVisible, "Dialog must stay open when apply fails.");
			Assert.Equal(3, vm.SelectedTabIndex);
			Assert.NotNull(vm.LastApplyResult);
			Assert.False(vm.LastApplyResult!.Success);
			Assert.Equal(before, MetadataEditor.CaptureSnapshot(s.Assembly));
			Assert.False(s.Assembly.HasInMemoryEdits);
			Assert.False(s.Assembly.IsDirty);

			// Operand text parse errors are shown inline and block apply.
			vm.Reset();
			ForceRender(dialog);
			Assert.False(vm.HasErrors, vm.ErrorsSummary);
			var numericRow = vm.Instructions.First(r => r.IsTextOperand && !r.IsStringOperand);
			var originalText = numericRow.OperandText;
			numericRow.ApplyOperandText("not-a-number");
			Assert.True(numericRow.HasOperandError);
			Assert.True(vm.HasErrors);
			Assert.Contains(vm.ValidationIssues, i => i.IsError && i.Message.Contains("Expected", StringComparison.OrdinalIgnoreCase));
			Assert.False(await dialog.ApplyAsync());
			Assert.Equal(before, MetadataEditor.CaptureSnapshot(s.Assembly));

			// Fixing the text clears the row error and validation.
			numericRow.ApplyOperandText(originalText);
			Assert.False(numericRow.HasOperandError);
			Assert.False(vm.HasErrors, vm.ErrorsSummary);
			Assert.True(vm.CanApply);
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task Dialog_LocalsAndExceptionHandlers_EditViaViewModel_Validate()
	{
		using var s = new Session();
		var method = s.Method("InMemoryTaskRepository", "AddAsync");
		var token = (int)method.MDToken.Raw;
		var dialog = new IlInstructionsDialog(s.Assembly, token);
		try
		{
			dialog.Show();
			ForceRender(dialog);
			var vm = dialog.ViewModel;
			Assert.Contains(vm.Instructions, r => r.IsParameterOperand);
			var localCount = vm.Locals.Count;
			vm.AddLocalCommand.Execute(null);
			Assert.Equal(localCount + 1, vm.Locals.Count);
			Assert.Equal(1, vm.SelectedTabIndex);
			var added = vm.SelectedLocal ?? vm.Locals[^1];
			added.TypeText = "string";
			added.Name = "extra";
			added.IsPinned = true;
			Assert.False(vm.HasErrors, vm.ErrorsSummary);
			vm.RemoveLocalCommand.Execute(null);
			Assert.Equal(localCount, vm.Locals.Count);

			// Exception handler edit on the async state machine.
			var moveNext = s.Method("<BuildReportAsync>d__5", "MoveNext");
			var dialog2 = new IlInstructionsDialog(s.Assembly, (int)moveNext.MDToken.Raw);
			try
			{
				dialog2.Show();
				ForceRender(dialog2);
				var vm2 = dialog2.ViewModel;
				Assert.Equal(2, vm2.ExceptionHandlers.Count);
				var handlerRow = vm2.ExceptionHandlers[0];
				Assert.True(handlerRow.CatchTypeEnabled);
				handlerRow.CatchTypeText = "System.InvalidOperationException";
				Assert.False(vm2.HasErrors, vm2.ErrorsSummary);
				handlerRow.SelectedHandlerType = vm2.HandlerTypeChoices.First(c => c.HandlerType == ExceptionHandlerType.Finally);
				Assert.False(handlerRow.CatchTypeEnabled);
				// Invalid catch handler with empty type.
				vm2.AddExceptionHandlerCommand.Execute(null);
				var addedHandler = vm2.SelectedExceptionHandler ?? vm2.ExceptionHandlers[^1];
				addedHandler.SelectedHandlerType = vm2.HandlerTypeChoices.First(c => c.HandlerType == ExceptionHandlerType.Catch);
				addedHandler.CatchTypeText = "";
				Assert.True(vm2.HasErrors);
				Assert.Contains(vm2.ValidationIssues, i => i.IsError && i.Message.Contains("catch type", StringComparison.OrdinalIgnoreCase));
				vm2.RemoveExceptionHandlerCommand.Execute(null);
				Assert.Equal(2, vm2.ExceptionHandlers.Count);
			}
			finally
			{
				if (dialog2.IsVisible)
					dialog2.Close();
				Dispatcher.UIThread.RunJobs();
			}
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task Dialog_NonEditableMethod_ShowsReason_AndApplyFailsWithoutMutation()
	{
		using var s = new Session();
		var iface = s.Assembly.Module.GetTypes().First(t => t.Name == "ITaskRepository");
		var method = iface.Methods.First(m => m.Name == "AddAsync");
		var token = (int)method.MDToken.Raw;
		var dialog = new IlInstructionsDialog(s.Assembly, token);
		try
		{
			dialog.Show();
			ForceRender(dialog);
			var vm = dialog.ViewModel;
			Assert.False(vm.IsEditable);
			Assert.True(vm.HasNotEditableMessage);
			Assert.Contains("abstract", vm.NotEditableReason, StringComparison.OrdinalIgnoreCase);
			Assert.False(vm.CanApply);
			Assert.Empty(vm.Instructions);
			Assert.Equal("None", vm.BodyKindText);

			var before = MetadataEditor.CaptureSnapshot(s.Assembly);
			var applied = await dialog.ApplyAsync();
			Assert.False(applied);
			Assert.True(dialog.IsVisible);
			Assert.Equal(before, MetadataEditor.CaptureSnapshot(s.Assembly));
			Assert.False(s.Assembly.HasInMemoryEdits);
			Assert.NotNull(vm.LastApplyResult);
			Assert.False(vm.LastApplyResult!.Success);
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void Dialog_TokenInputLocalGlobal_ActionsValidate()
	{
		using var s = new Session();
		var method = s.Method("TaskBoardExtensions", "GroupByPriority");
		var token = (int)method.MDToken.Raw;
		var dialog = new IlInstructionsDialog(s.Assembly, token);
		try
		{
			dialog.Show();
			ForceRender(dialog);
			var vm = dialog.ViewModel;
			var tokenRow = vm.Instructions.First(r => r.IsTokenOperand);
			var original = tokenRow.TokenInput;
			Assert.StartsWith("0x", original);
			tokenRow.TokenInput = "0x0AFFFFFF";
			Assert.True(tokenRow.HasOperandError);
			Assert.True(vm.HasErrors);
			Assert.Contains(vm.ValidationIssues, i => i.IsError && i.Message.Contains("could not be resolved", StringComparison.OrdinalIgnoreCase));
			tokenRow.TokenInput = original;
			Assert.False(tokenRow.HasOperandError);
			Assert.False(vm.HasErrors, vm.ErrorsSummary);

			// Switch operand picker delegate returning reversed targets.
			var moveNext = s.Method("<BuildReportAsync>d__5", "MoveNext");
			var dialog2 = new IlInstructionsDialog(s.Assembly, (int)moveNext.MDToken.Raw);
			try
			{
				dialog2.Show();
				ForceRender(dialog2);
				var vm2 = dialog2.ViewModel;
				var switchRow = vm2.Instructions.First(r => r.IsSwitchOperand);
				var current = switchRow.Model.SwitchTargets.Select(t => t.Index).Reverse().ToArray();
				vm2.SwitchTargetPicker = (choices, existing) => Task.FromResult<IReadOnlyList<int>?>(current.ToList());
				switchRow.EditOperandCommand.Execute(null);
				ForceRender(dialog2);
				Assert.Equal(current, switchRow.Model.SwitchTargets.Select(t => t.Index).ToArray());
				Assert.False(vm2.HasErrors, vm2.ErrorsSummary);
			}
			finally
			{
				if (dialog2.IsVisible)
					dialog2.Close();
				Dispatcher.UIThread.RunJobs();
			}
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public void Dialog_TokenPickerAndSwitchDialogs_AreFunctional()
	{
		ThemeManager.Apply(ThemeKind.Dark);
		var items = new[]
		{
			new IlPickerItem("06000001", "0x06000001", "System.Object::ToString()", "MethodDef"),
			new IlPickerItem("0A000001", "0x0A000001", "System.String::Concat(string)", "MemberRef"),
		};
		var picker = new IlTokenPickerDialog("Choose Metadata Token", "Filter", items, "06000001");
		try
		{
			picker.Show();
			ForceRender(picker);
			Assert.Equal(2, picker.FilteredItems.Count);
			Assert.Equal("06000001", picker.SelectedItem?.Value);
			picker.FilterText = "Concat";
			Assert.Single(picker.FilteredItems);
			picker.SelectedItem = picker.FilteredItems[0];
			picker.Accept();
			Assert.Equal("0A000001", picker.ResultValue);
		}
		finally
		{
			if (picker.IsVisible)
				picker.Close();
			Dispatcher.UIThread.RunJobs();
		}

		var body = new IlMethodBodyModel();
		var i0 = body.AddInstruction(OpCodes.Nop);
		var i1 = body.AddInstruction(OpCodes.Ret);
		var choices = new[]
		{
			new IlInstructionChoice(null),
			new IlInstructionChoice(i0),
			new IlInstructionChoice(i1),
		};
		var switchDialog = new IlSwitchTargetsDialog(choices, new[] { 0, 1 });
		try
		{
			switchDialog.Show();
			ForceRender(switchDialog);
			Assert.Equal(2, switchDialog.Targets.Count);
			switchDialog.RemoveTargetAt(0);
			Assert.Single(switchDialog.Targets);
			switchDialog.AddTarget(0);
			Assert.Equal(2, switchDialog.Targets.Count);
		}
		finally
		{
			if (switchDialog.IsVisible)
				switchDialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}
	[AvaloniaFact]
	public async Task Dialog_ComputedHeaderFieldsAreReadOnly_WhileEditableFieldsApply()
	{
		using var s = new Session();
		var method = s.Method("TaskBoardExtensions", "Describe");
		var token = (int)method.MDToken.Raw;
		var dialog = new IlInstructionsDialog(s.Assembly, token);
		try
		{
			dialog.Show();
			ForceRender(dialog);
			var vm = dialog.ViewModel;
			var model = vm.Model;
			Assert.Equal($"0x{model.HeaderRva:X8}", vm.HeaderRvaText);
			Assert.Equal($"0x{model.Rva:X8}", vm.RvaText);
			Assert.Equal($"0x{model.FileOffset:X}", vm.FileOffsetText);
			Assert.Equal($"0x{model.HeaderFileOffset:X}", vm.HeaderFileOffsetText);
			Assert.False(typeof(IlInstructionsViewModel).GetProperty(nameof(vm.HeaderRvaText))!.CanWrite);
			Assert.False(typeof(IlInstructionsViewModel).GetProperty(nameof(vm.RvaText))!.CanWrite);
			Assert.False(typeof(IlInstructionsViewModel).GetProperty(nameof(vm.FileOffsetText))!.CanWrite);
			Assert.True(typeof(IlInstructionsViewModel).GetProperty(nameof(vm.HeaderSizeText))!.CanWrite);
			Assert.True(typeof(IlInstructionsViewModel).GetProperty(nameof(vm.LocalVarSigTokText))!.CanWrite);
			Assert.True(typeof(IlInstructionsViewModel).GetProperty(nameof(vm.NativeRvaText))!.CanWrite);

			// The computed fields are rendered as read-only labels with explicit labels.
			var texts = dialog.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
			Assert.Contains("Header RVA (computed, read-only)", texts);
			Assert.Contains("Header Offset (computed, read-only)", texts);
			Assert.Contains("RVA (computed, read-only)", texts);
			Assert.Contains("File Offset (computed, read-only)", texts);

			// HeaderSize and LocalVarSigTok remain editable and are applied to the body.
			vm.HeaderSizeText = "12";
			vm.LocalVarSigTokText = "0x11000007";
			Assert.Equal(0x11000007u, vm.Model.LocalVarSigTok);
			Assert.False(vm.HasErrors, vm.ErrorsSummary);
			Assert.True(await dialog.ApplyAsync(), vm.ApplyError);
			var reloaded = s.Method("TaskBoardExtensions", "GroupByPriority");
			var body = Assert.IsType<CilBody>(reloaded.Body);
			Assert.Equal((byte)12, body.HeaderSize);

			// Native RVA remains editable and is applied when switching to a native body.
			var vm2 = new IlInstructionsViewModel(s.Assembly, (int)reloaded.MDToken.Raw);
			vm2.BodyKindIndex = (int)IlBodyKind.Native;
			vm2.NativeRvaText = "0x12340";
			Assert.False(vm2.HasErrors, vm2.ErrorsSummary);
			var result = vm2.Apply();
			Assert.True(result.Success, result.Error);
			var nativeMethod = s.Method("TaskBoardExtensions", "GroupByPriority");
			Assert.NotNull(nativeMethod.NativeBody);
			Assert.Equal((uint)0x12340, (uint)nativeMethod.NativeBody!.RVA);
		}
		finally
		{
			if (dialog.IsVisible)
				dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task P1_MultiSelection_RemoveAndAddPops_TokenCreationFlow_AndRender()
	{
		using var s = new Session();
		var method = s.Assembly.Module.GetTypes().SelectMany(t => t.Methods).First(m =>
			m.Body is CilBody body && body.Instructions.Count(i => i.OpCode.Code is Code.Call or Code.Callvirt) >= 2);
		var token = (int)method.MDToken.Raw;
		var dialog = new IlInstructionsDialog(s.Assembly, token);
		try
		{
			dialog.Show();
			ForceRender(dialog);
			var vm = dialog.ViewModel;
			var callRows = vm.Instructions.Where(r => r.Model.OpCode.Code is Code.Call or Code.Callvirt).Take(2).ToList();
			Assert.Equal(2, callRows.Count);
			vm.SetSelectedInstructions(callRows);
			Assert.Equal(2, vm.SelectedInstructions.Count);
			Assert.True(vm.RemoveInstructionAndAddPopsCommand.CanExecute(null));
			int beforeCount = vm.Instructions.Count;
			int beforeCalls = vm.Instructions.Count(r => r.Model.OpCode.Code is Code.Call or Code.Callvirt);
			vm.RemoveInstructionAndAddPopsCommand.Execute(null);
			Assert.True(vm.CanUndo);
			Assert.Contains("Removed", vm.StatusText);
			Assert.True(vm.Instructions.Count != beforeCount || vm.Instructions.Count(r => r.Model.OpCode.Code == Code.Pop) > 0);
			vm.UndoCommand.Execute(null);
			Assert.Equal(beforeCount, vm.Instructions.Count);
			Assert.Equal(beforeCalls, vm.Instructions.Count(r => r.Model.OpCode.Code is Code.Call or Code.Callvirt));

			// Multi-select block operations: MoveUp, Duplicate, Nop, Invert branch.
			var rowsAfterUndo = vm.Instructions.Skip(1).Take(2).ToList();
			vm.SetSelectedInstructions(rowsAfterUndo);
			int countBeforeDup = vm.Instructions.Count;
			Assert.True(vm.DuplicateInstructionCommand.CanExecute(null));
			vm.DuplicateInstructionCommand.Execute(null);
			Assert.Equal(countBeforeDup + 2, vm.Instructions.Count);
			vm.UndoCommand.Execute(null);
			Assert.Equal(countBeforeDup, vm.Instructions.Count);
			var freshRows = vm.Instructions.Where(r => r.Model.OpCode.Code != Code.Nop).Skip(1).Take(2).ToList();
			vm.SetSelectedInstructions(freshRows);
			Assert.True(vm.ReplaceWithNopCommand.CanExecute(null));
			vm.ReplaceWithNopCommand.Execute(null);
			vm.UndoCommand.Execute(null);

			// New operand token creation flow applied to a call instruction row and undoable.
			var targetRow = vm.Instructions.First(r => r.Model.OpCode.Code is Code.Call or Code.Callvirt &&
				s.Assembly.Module.ResolveToken((int)r.Model.MetadataToken) is MethodDef or MemberRef);
			var oldToken = targetRow.Model.MetadataToken;
			var originalMethod = (IMethod)s.Assembly.Module.ResolveToken((int)oldToken);
			var originalSig = originalMethod.MethodSig!;
			var created = IlMethodEditor.EditMemberRef(s.Assembly, new MemberRefEditOptions
			{
				ParentType = TypeNameFormatter.FormatTypeDefOrRef(originalMethod.DeclaringType),
				Name = "P1CreatedToken",
				IsField = false,
				ReturnType = TypeNameFormatter.FormatEditable(originalSig.RetType),
				ParameterTypes = originalSig.Params.Select(p => TypeNameFormatter.FormatEditable(p)).ToList(),
				CallingConvention = originalSig.CallingConvention & CallingConvention.Mask,
				HasThis = originalSig.HasThis,
				ExplicitThis = (originalSig.CallingConvention & CallingConvention.ExplicitThis) != 0,
				GenericFlag = (originalSig.CallingConvention & CallingConvention.Generic) != 0 || originalSig.GenParamCount > 0,
				GenericParameterCount = originalSig.GenParamCount,
			});
			Assert.True(created.Success, created.Error);
			vm.ApplyCreatedTokenResult(targetRow, created, "method MemberRef");
			Assert.Equal(created.Token, targetRow.Model.MetadataToken);
			Assert.Contains("Created method MemberRef", vm.StatusText);
			Assert.False(vm.HasErrors, vm.ErrorsSummary);
			ForceRender(dialog);
			CapturePng(dialog, "p1-il-multi-select-token-flow");
			vm.UndoCommand.Execute(null);
			Assert.Contains(vm.Instructions, r => r.Model.MetadataToken == oldToken);
			Assert.False(vm.HasErrors, vm.ErrorsSummary);
		}
		finally
		{
			if (dialog.IsVisible) dialog.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

}
