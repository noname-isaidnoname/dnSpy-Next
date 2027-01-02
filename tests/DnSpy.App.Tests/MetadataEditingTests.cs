using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class MetadataEditingTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
	private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

	private sealed class Session : IDisposable
	{
		public string ProfileDirectory { get; }
		public string TempDir { get; }
		public SettingsService Settings { get; }
		public HeadlessDialogService Dialogs { get; }
		public MainWindowViewModel Vm { get; }
		public MainWindow Window { get; }

		public Session()
		{
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-metadata-profile-" + Guid.NewGuid().ToString("N"));
			TempDir = Path.Combine(Path.GetTempPath(), "dnspy-next-metadata-files-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(TempDir);
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow { DataContext = Vm, Width = 1360, Height = 860 };
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public LoadedAssembly Assembly => Vm.Workspace.Assemblies.Single();

		public async Task<LoadedAssembly> LoadSampleAsync()
		{
			var ok = await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false);
			Assert.True(ok);
			Dispatcher.UIThread.RunJobs();
			return Assembly;
		}

		public AssemblyTreeNode SelectType(string fullName)
		{
			var node = Assembly.FindTypeNode(fullName);
			Assert.NotNull(node);
			var vm = Vm.Explorer.SelectNode(node!);
			Assert.NotNull(vm);
			Assert.Same(node, vm!.Node);
			Assert.Same(vm, Vm.Explorer.SelectedNode);
			Dispatcher.UIThread.RunJobs();
			Assert.Same(vm, Vm.Explorer.SelectedNode);
			return node!;
		}

		public AssemblyTreeNode SelectChild(string typeFullName, AssemblyNodeKind kind, string name)
		{
			SelectType(typeFullName);
			var node = Assembly.FindTypeNode(typeFullName)!.GetChildren().FirstOrDefault(c => c.Kind == kind && c.Name == name);
			Assert.NotNull(node);
			Vm.Explorer.SelectNode(node!);
			Dispatcher.UIThread.RunJobs();
			return node!;
		}

		public MetadataEditorDialog OpenDialog(Action execute)
		{
			execute();
			Dispatcher.UIThread.RunJobs();
			var dialog = Window.ActiveMetadataDialog;
			Assert.True(dialog is not null, $"No dialog. status={Vm.StatusMessage} activeVm={Vm.ActiveMetadataViewModel?.Title} output={Vm.Output.Entries.LastOrDefault()?.Message} selected={Vm.Explorer.SelectedNode?.Node.Kind}:{Vm.Explorer.SelectedNode?.Name}");
			ForceRender(dialog!);
			return dialog!;
		}

		public string SaveCopy()
		{
			var path = Path.Combine(TempDir, "saved-" + Guid.NewGuid().ToString("N") + ".dll");
			File.WriteAllBytes(path, Assembly.GetInMemoryModuleBytes()!);
			return path;
		}

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, recursive: true); } catch { }
			try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true); } catch { }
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

	private static TypeDef? FindType(ModuleDef module, string ns, string name) =>
		module.GetTypes().FirstOrDefault(t => (string.IsNullOrEmpty(ns) || t.Namespace == ns) && t.Name == name);

	private static void WaitJobs() => Dispatcher.UIThread.RunJobs();

	[AvaloniaFact]
	public async Task CreateType_Dialog_Validates_Renders_Decompiles_Saves_AndUndoRedo()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		var dialog = s.OpenDialog(() => s.Vm.CreateTypeCommand.Execute(null));
		Assert.True(dialog.ViewModel.IsTypeSection);
		Assert.Equal("DnSpy.SampleLibrary", dialog.ViewModel.Namespace);
		var vm = dialog.ViewModel;

		// Invalid duplicate name is rejected with a visible error and no mutation.
		vm.Name = "TaskBoard";
		vm.Namespace = "DnSpy.SampleLibrary";
		var ok = await dialog.SaveAsync();
		Assert.False(ok);
		Assert.True(vm.HasError);
		Assert.Contains("already exists", vm.ErrorMessage, StringComparison.OrdinalIgnoreCase);
		Assert.False(assembly.IsDirty);
		Assert.False(assembly.HasInMemoryEdits);
		Assert.NotNull(s.Window.ActiveMetadataDialog);

		// Invalid base type also reports an error without mutating.
		vm.Name = "GeneratedType";
		vm.Namespace = "DnSpy.Generated";
		vm.BaseTypeText = "int[]]";
		ok = await dialog.SaveAsync();
		Assert.False(ok);
		Assert.True(vm.HasError);
		Assert.False(assembly.IsDirty);

		// Valid create.
		vm.BaseTypeText = "System.Object";
		vm.TypeKindIndex = 0;
		CapturePng(dialog, "metadata-type-dialog");
		ok = await dialog.SaveAsync();
		Assert.True(ok);
		WaitJobs();
		Assert.Null(s.Window.ActiveMetadataDialog);
		Assert.True(assembly.IsDirty);
		Assert.True(assembly.HasInMemoryEdits);
		var node = assembly.FindTypeNode("DnSpy.Generated.GeneratedType");
		Assert.NotNull(node);
		Assert.NotNull(assembly.FindNodeByToken(node!.Token));
		Assert.Contains("Create Type", s.Vm.StatusMessage);
		Assert.Contains("Create Type", s.Vm.Output.Entries.Last().Message);

		// Decompiled output reflects the edit.
		var doc = await s.Vm.OpenEntityAsync(assembly, node, DecompilerLanguage.CSharp);
		Assert.NotNull(doc);
		Assert.Contains("class GeneratedType", doc!.Text);

		// Save and reload from disk verifies persistence.
		var savedPath = Path.Combine(s.TempDir, "created-type.dll");
		Assert.True(await s.Vm.SaveAssemblyToPathAsync(assembly, savedPath));
		using (var saved = ModuleDefMD.Load(savedPath))
		{
			var td = FindType(saved, "DnSpy.Generated", "GeneratedType");
			Assert.NotNull(td);
			Assert.True(td!.IsPublic);
		}

		// Undo removes the new type and restores the clean state; redo restores it.
		Assert.True(s.Vm.UndoMetadataEditCommand.CanExecute(null));
		s.Vm.UndoMetadataEditCommand.Execute(null);
		WaitJobs();
		Assert.Null(assembly.FindTypeNode("DnSpy.Generated.GeneratedType"));
		Assert.False(assembly.HasInMemoryEdits); // Undo restores the original file image and clean flags.
		Assert.True(s.Vm.RedoMetadataEditCommand.CanExecute(null));
		s.Vm.RedoMetadataEditCommand.Execute(null);
		WaitJobs();
		Assert.NotNull(assembly.FindTypeNode("DnSpy.Generated.GeneratedType"));
	}

	[AvaloniaFact]
	public async Task EditType_NestedType_DuplicateType_AndDeleteType_Commands_Work()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();

		// Create nested type via dialog.
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var nestedDialog = s.OpenDialog(() => s.Vm.CreateNestedTypeCommand.Execute(null));
		Assert.True(nestedDialog.ViewModel.IsTypeSection);
		nestedDialog.ViewModel.Name = "NestedHelper";
		Assert.True(await nestedDialog.SaveAsync());
		WaitJobs();
		var nestedNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard/NestedHelper");
		Assert.NotNull(nestedNode);

		// Edit nested type: rename + make private.
		s.Vm.Explorer.SelectNode(nestedNode!);
		WaitJobs();
		var nestedToken = nestedNode!.Token;
		var editDialog = s.OpenDialog(() => s.Vm.EditTypeCommand.Execute(null));
		Assert.Equal("NestedHelper", editDialog.ViewModel.Name);
		editDialog.ViewModel.Name = "NestedHelperRenamed";
		editDialog.ViewModel.TypeVisibilityIndex = 1; // NestedPrivate
		CapturePng(editDialog, "metadata-edit-type-dialog");
		Assert.True(await editDialog.SaveAsync());
		WaitJobs();
		var refreshedNested = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard/NestedHelperRenamed");
		Assert.NotNull(refreshedNested);
		Assert.Equal(nestedToken, refreshedNested!.Token);
		var nestedType = Assert.IsAssignableFrom<TypeDef>(refreshedNested.MetadataObject);
		Assert.True(nestedType.IsNestedPrivate);

		// Edit top-level WorkItem: rename to WorkItemEdited and make it internal.
		s.SelectType("DnSpy.SampleLibrary.WorkItem");
		var workItemToken = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!.Token;
		var workDialog = s.OpenDialog(() => s.Vm.EditTypeCommand.Execute(null));
		workDialog.ViewModel.Name = "WorkItemEdited";
		workDialog.ViewModel.TypeVisibilityIndex = 0; // NotPublic
		Assert.True(await workDialog.SaveAsync());
		WaitJobs();
		Assert.Null(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem"));
		var editedNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemEdited");
		Assert.NotNull(editedNode);
		Assert.Equal(workItemToken, editedNode!.Token);
		Assert.True(Assert.IsAssignableFrom<TypeDef>(editedNode.MetadataObject).IsNotPublic);
		var doc = await s.Vm.OpenEntityAsync(assembly, editedNode, DecompilerLanguage.CSharp);
		Assert.Contains("class WorkItemEdited", doc!.Text);

		// Duplicate type via dialog.
		var dupDialog = s.OpenDialog(() => s.Vm.DuplicateTypeCommand.Execute(null));
		Assert.True(dupDialog.ViewModel.IsDuplicateSection);
		Assert.True(dupDialog.ViewModel.IsDuplicateType);
		Assert.Equal("WorkItemEdited", dupDialog.ViewModel.Name);
		dupDialog.ViewModel.Name = "WorkItemCopy";
		CapturePng(dupDialog, "metadata-duplicate-dialog");
		Assert.True(await dupDialog.SaveAsync());
		WaitJobs();
		var copyNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemCopy");
		Assert.NotNull(copyNode);
		var copyDoc = await s.Vm.OpenEntityAsync(assembly, copyNode!, DecompilerLanguage.CSharp);
		Assert.Contains("class WorkItemCopy", copyDoc!.Text);
		Assert.Contains("Title", copyDoc.Text);

		// Saved output is valid metadata and contains both types.
		var savedPath = s.SaveCopy();
		using (var saved = ModuleDefMD.Load(savedPath))
		{
			Assert.NotNull(FindType(saved, "DnSpy.SampleLibrary", "WorkItemEdited"));
			Assert.NotNull(FindType(saved, "DnSpy.SampleLibrary", "WorkItemCopy"));
			Assert.NotNull(FindType(saved, "", "NestedHelperRenamed"));
		}

		// Delete the copy (unreferenced) and verify it is gone.
		s.Vm.Explorer.SelectNode(copyNode!);
		WaitJobs();
		s.Vm.DeleteTypeCommand.Execute(null);
		WaitJobs();
		Assert.Null(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemCopy"));
		using (var saved = ModuleDefMD.Load(s.SaveCopy()))
		{
			Assert.Null(FindType(saved, "DnSpy.SampleLibrary", "WorkItemCopy"));
			Assert.DoesNotContain(saved.GetTypes(), t => (t.Name?.String ?? "").StartsWith("dummy", StringComparison.OrdinalIgnoreCase));
		}

		// Undo restores the deleted type.
		s.Vm.UndoMetadataEditCommand.Execute(null);
		WaitJobs();
		Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemCopy"));

		// Deleting a referenced type fails with a message and leaves the module intact.
		var beforeBytes = assembly.GetInMemoryModuleBytes()!.ToArray();
		var beforeModule = assembly.Module;
		s.Vm.Explorer.SelectNode(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemEdited")!);
		WaitJobs();
		s.Vm.DeleteTypeCommand.Execute(null);
		WaitJobs();
		Assert.Same(beforeModule, assembly.Module);
		Assert.Equal(beforeBytes, assembly.GetInMemoryModuleBytes());
		Assert.Contains("Delete Type failed", s.Vm.StatusMessage);
		Assert.Contains(s.Dialogs.Messages, m => m.IsError);
	}

	[AvaloniaFact]
	public async Task Method_Commands_CreateEditDuplicateDelete_AndUndoRedo()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		var createDialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		Assert.True(createDialog.ViewModel.IsMethodSection);
		var vm = createDialog.ViewModel;
		Assert.Equal("MyMethod", vm.Name);
		Assert.Equal("void", vm.ReturnTypeText);
		vm.Name = "MetadataRun";
		vm.MethodStatic = true;
		vm.ReturnTypeText = "void";
		vm.Parameters.Add(new ParameterRowViewModel { Name = "label", Type = "string" });
		CapturePng(createDialog, "metadata-method-dialog");
		Assert.True(await createDialog.SaveAsync());
		WaitJobs();

		var board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var methodNode = board.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Method && n.Name == "MetadataRun");
		Assert.NotNull(methodNode);
		var methodToken = methodNode!.Token;
		var method = Assert.IsAssignableFrom<MethodDef>(methodNode.MetadataObject);
		Assert.True(method.IsStatic);
		Assert.Equal("System.Void", method.ReturnType.FullName);
		Assert.Single(method.ParamDefs);
		Assert.Equal("label", method.ParamDefs[0].Name);
		Assert.True(method.Body is not null, $"attrs={method.Attributes} impl={method.ImplAttributes} rva={method.RVA}");
		var doc = await s.Vm.OpenEntityAsync(assembly, methodNode, DecompilerLanguage.CSharp);
		Assert.Contains("MetadataRun", doc!.Text);

		// Edit method properties.
		s.Vm.Explorer.SelectNode(methodNode);
		WaitJobs();
		var editDialog = s.OpenDialog(() => s.Vm.EditMethodMetadataCommand.Execute(null));
		Assert.True(editDialog.ViewModel.IsMethodSection);
		Assert.Equal("MetadataRun", editDialog.ViewModel.Name);
		Assert.Single(editDialog.ViewModel.Parameters);
		editDialog.ViewModel.Name = "MetadataRunEdited";
		editDialog.ViewModel.ReturnTypeText = "int";
		editDialog.ViewModel.Parameters.Add(new ParameterRowViewModel { Name = "count", Type = "int", IsOptional = true, HasDefault = true, DefaultValue = "5" });
		Assert.True(await editDialog.SaveAsync());
		WaitJobs();
		var editedNode = assembly.FindNodeByToken(methodToken);
		Assert.NotNull(editedNode);
		var editedMethod = Assert.IsAssignableFrom<MethodDef>(editedNode!.MetadataObject);
		Assert.Equal("MetadataRunEdited", editedMethod.Name.String);
		Assert.Equal("System.Int32", editedMethod.ReturnType.FullName);
		Assert.Equal(2, editedMethod.ParamDefs.Count);
		Assert.Equal("count", editedMethod.ParamDefs[1].Name);
		Assert.True(editedMethod.ParamDefs[1].HasDefault);
		Assert.Equal(5, editedMethod.ParamDefs[1].Constant.Value);
		Assert.NotNull(editedMethod.Body); // existing body kept

		// Duplicate method.
		s.Vm.Explorer.SelectNode(editedNode);
		WaitJobs();
		var dupDialog = s.OpenDialog(() => s.Vm.DuplicateMethodCommand.Execute(null));
		dupDialog.ViewModel.Name = "MetadataRunCopy";
		Assert.True(await dupDialog.SaveAsync());
		WaitJobs();
		board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var copyNode = board.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Method && n.Name == "MetadataRunCopy");
		Assert.NotNull(copyNode);
		var copyMethod = Assert.IsAssignableFrom<MethodDef>(copyNode!.MetadataObject);
		Assert.NotNull(copyMethod.Body);
		Assert.NotSame(editedMethod.Body, copyMethod.Body);

		// Invalid default value is rejected without mutation.
		s.Vm.Explorer.SelectNode(copyNode);
		WaitJobs();
		var beforeBytes = assembly.GetInMemoryModuleBytes()!.ToArray();
		var invalidDialog = s.OpenDialog(() => s.Vm.EditMethodMetadataCommand.Execute(null));
		invalidDialog.ViewModel.Parameters[1].DefaultValue = "not-an-int";
		Assert.False(await invalidDialog.SaveAsync());
		Assert.True(invalidDialog.ViewModel.HasError);
		Assert.Equal(beforeBytes, assembly.GetInMemoryModuleBytes());
		invalidDialog.Close();
		WaitJobs();

		// Delete duplicate method and undo it.
		s.Vm.Explorer.SelectNode(copyNode);
		WaitJobs();
		s.Vm.DeleteMethodCommand.Execute(null);
		WaitJobs();
		Assert.Null(assembly.FindNodeByToken(copyNode.Token));
		using (var saved = ModuleDefMD.Load(s.SaveCopy()))
		{
			var savedBoard = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			Assert.DoesNotContain(savedBoard.Methods, m => m.Name == "MetadataRunCopy");
			Assert.Contains(savedBoard.Methods, m => m.Name == "MetadataRunEdited");
		}
		s.Vm.UndoMetadataEditCommand.Execute(null);
		WaitJobs();
		board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		Assert.Contains(board.GetChildren(), n => n.Kind == AssemblyNodeKind.Method && n.Name == "MetadataRunCopy");
	}

	[AvaloniaFact]
	public async Task Field_Commands_CreateEditDuplicateDelete_WithConstant()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		var createDialog = s.OpenDialog(() => s.Vm.CreateFieldCommand.Execute(null));
		Assert.True(createDialog.ViewModel.IsFieldSection);
		var vm = createDialog.ViewModel;
		vm.Name = "MetadataAnswer";
		vm.FieldTypeText = "int";
		vm.FieldStatic = true;
		vm.FieldLiteral = true;
		vm.FieldHasConstant = true;
		vm.ConstantKindIndex = vm.ConstantKindIndex; // Auto
		vm.ConstantText = "42";
		CapturePng(createDialog, "metadata-field-dialog");
		Assert.True(await createDialog.SaveAsync(), vm.ErrorMessage);
		WaitJobs();
		var board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var fieldNode = board.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Field && n.Name == "MetadataAnswer");
		Assert.NotNull(fieldNode);
		var field = Assert.IsAssignableFrom<FieldDef>(fieldNode!.MetadataObject);
		Assert.Equal(42, field.Constant.Value);
		Assert.True(field.IsLiteral);
		Assert.True(field.IsStatic);

		// Invalid constant rejected without mutation.
		s.Vm.Explorer.SelectNode(fieldNode);
		WaitJobs();
		var before = assembly.GetInMemoryModuleBytes()!.ToArray();
		var invalidDialog = s.OpenDialog(() => s.Vm.EditFieldCommand.Execute(null));
		invalidDialog.ViewModel.ConstantText = "not a number";
		Assert.False(await invalidDialog.SaveAsync());
		Assert.True(invalidDialog.ViewModel.HasError);
		Assert.Equal(before, assembly.GetInMemoryModuleBytes());
		invalidDialog.Close();
		WaitJobs();

		// Edit field type/name/constant.
		s.Vm.Explorer.SelectNode(fieldNode);
		WaitJobs();
		var fieldToken = fieldNode.Token;
		var editDialog = s.OpenDialog(() => s.Vm.EditFieldCommand.Execute(null));
		editDialog.ViewModel.Name = "MetadataAnswerEdited";
		editDialog.ViewModel.FieldTypeText = "long";
		editDialog.ViewModel.ConstantKindIndex = 0; // Auto infers Int64 from field type
		editDialog.ViewModel.ConstantText = "100";
		Assert.True(await editDialog.SaveAsync());
		WaitJobs();
		var editedNode = assembly.FindNodeByToken(fieldToken);
		Assert.NotNull(editedNode);
		var editedField = Assert.IsAssignableFrom<FieldDef>(editedNode!.MetadataObject);
		Assert.Equal("MetadataAnswerEdited", editedField.Name.String);
		Assert.Equal("System.Int64", editedField.FieldType.FullName);
		Assert.Equal(100L, editedField.Constant.Value);

		// Duplicate field.
		s.Vm.Explorer.SelectNode(editedNode);
		WaitJobs();
		var dupDialog = s.OpenDialog(() => s.Vm.DuplicateFieldCommand.Execute(null));
		dupDialog.ViewModel.Name = "MetadataAnswerCopy";
		Assert.True(await dupDialog.SaveAsync());
		WaitJobs();
		board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var copyNode = board.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Field && n.Name == "MetadataAnswerCopy");
		Assert.NotNull(copyNode);
		Assert.Equal(100L, Assert.IsAssignableFrom<FieldDef>(copyNode!.MetadataObject).Constant.Value);

		// Save & reload check.
		using (var saved = ModuleDefMD.Load(s.SaveCopy()))
		{
			var savedBoard = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			Assert.Contains(savedBoard.Fields, f => f.Name == "MetadataAnswerEdited" && f.Constant.Value is 100L);
			Assert.Contains(savedBoard.Fields, f => f.Name == "MetadataAnswerCopy" && f.Constant.Value is 100L);
		}

		// Delete duplicate field.
		s.Vm.Explorer.SelectNode(copyNode);
		WaitJobs();
		s.Vm.DeleteFieldCommand.Execute(null);
		WaitJobs();
		Assert.Null(assembly.FindNodeByToken(copyNode.Token));
		using (var saved = ModuleDefMD.Load(s.SaveCopy()))
			Assert.DoesNotContain(FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!.Fields, f => f.Name == "MetadataAnswerCopy");
	}

	[AvaloniaFact]
	public async Task Property_Commands_CreateEditDuplicateDelete_AndMethodSemantics()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		// Create getter and setter methods through dialogs.
		async Task<int> CreateMethodAsync(string name, string returnType, string? paramName, string? paramType)
		{
			s.SelectType("DnSpy.SampleLibrary.TaskBoard");
			var dialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
			dialog.ViewModel.Name = name;
			dialog.ViewModel.ReturnTypeText = returnType;
			dialog.ViewModel.MethodSpecialName = true;
			if (paramName is not null)
				dialog.ViewModel.Parameters.Add(new ParameterRowViewModel { Name = paramName, Type = paramType ?? "string" });
			Assert.True(await dialog.SaveAsync());
			WaitJobs();
			var node = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
				.First(n => n.Kind == AssemblyNodeKind.Method && n.Name == name);
			return node.Token;
		}

		var getterToken = await CreateMethodAsync("get_Label", "string", null, null);
		var setterToken = await CreateMethodAsync("set_Label", "void", "value", "string");

		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var createDialog = s.OpenDialog(() => s.Vm.CreatePropertyCommand.Execute(null));
		Assert.True(createDialog.ViewModel.IsPropertySection);
		var vm = createDialog.ViewModel;
		vm.Name = "Label";
		vm.PropertyTypeText = "string";
		vm.GetterMethodToken = getterToken;
		vm.SetterMethodToken = setterToken;
		Assert.NotEqual(0, vm.PropertyGetterIndex);
		Assert.NotEqual(0, vm.PropertySetterIndex);
		CapturePng(createDialog, "metadata-property-dialog");
		Assert.True(await createDialog.SaveAsync());
		WaitJobs();
		var board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var propNode = board.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Property && n.Name == "Label");
		Assert.NotNull(propNode);
		var prop = Assert.IsAssignableFrom<PropertyDef>(propNode!.MetadataObject);
		Assert.Equal(getterToken, (int)prop.GetMethod!.MDToken.Raw);
		Assert.Equal(setterToken, (int)prop.SetMethod!.MDToken.Raw);
		Assert.True(prop.GetMethod.IsGetter);
		Assert.True(prop.SetMethod.IsSetter);

		// Edit property name/type and drop setter.
		s.Vm.Explorer.SelectNode(propNode);
		WaitJobs();
		var editDialog = s.OpenDialog(() => s.Vm.EditPropertyCommand.Execute(null));
		editDialog.ViewModel.Name = "LabelEdited";
		editDialog.ViewModel.SetterMethodToken = null;
		Assert.True(await editDialog.SaveAsync());
		WaitJobs();
		var editedPropNode = assembly.FindNodeByToken(propNode.Token);
		Assert.NotNull(editedPropNode);
		var editedProp = Assert.IsAssignableFrom<PropertyDef>(editedPropNode!.MetadataObject);
		Assert.Equal("LabelEdited", editedProp.Name.String);
		Assert.Null(editedProp.SetMethod);
		Assert.False(Assert.IsAssignableFrom<MethodDef>(assembly.FindNodeByToken(setterToken)!.MetadataObject).IsSetter);

		// Duplicate property clones accessors.
		s.Vm.Explorer.SelectNode(editedPropNode);
		WaitJobs();
		var dupDialog = s.OpenDialog(() => s.Vm.DuplicatePropertyCommand.Execute(null));
		dupDialog.ViewModel.Name = "LabelCopy";
		Assert.True(await dupDialog.SaveAsync());
		WaitJobs();
		board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var copyPropNode = board.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Property && n.Name == "LabelCopy");
		Assert.NotNull(copyPropNode);
		var copyProp = Assert.IsAssignableFrom<PropertyDef>(copyPropNode!.MetadataObject);
		Assert.Equal("get_LabelCopy", copyProp.GetMethod?.Name?.String);
		Assert.True(copyProp.GetMethod!.IsGetter);
		Assert.True(editedPropNode.Kind == AssemblyNodeKind.Property && editDialog.ViewModel.Name == "LabelEdited");
		var refreshedOriginalProp = Assert.IsAssignableFrom<PropertyDef>(assembly.FindNodeByToken(editedPropNode.Token)!.MetadataObject);
		Assert.True(refreshedOriginalProp.GetMethod!.IsGetter);

		using (var saved = ModuleDefMD.Load(s.SaveCopy()))
		{
			var savedBoard = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			var savedProp = savedBoard.Properties.First(p => p.Name == "LabelEdited");
			Assert.Equal("get_Label", savedProp.GetMethod?.Name);
			Assert.Contains(savedBoard.Properties, p => p.Name == "LabelCopy" && p.GetMethod?.Name == "get_LabelCopy");
			Assert.Contains(savedBoard.Methods, m => m.Name == "get_LabelCopy" && m.IsGetter);
		}

		// Delete property: property gone, accessor methods kept without semantics.
		s.Vm.Explorer.SelectNode(copyPropNode);
		WaitJobs();
		s.Vm.DeletePropertyCommand.Execute(null);
		WaitJobs();
		Assert.Null(assembly.FindNodeByToken(copyPropNode.Token));
		var copyGetterNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
			.FirstOrDefault(n => n.Kind == AssemblyNodeKind.Method && n.Name == "get_LabelCopy");
		Assert.NotNull(copyGetterNode);
		Assert.False(Assert.IsAssignableFrom<MethodDef>(copyGetterNode!.MetadataObject).IsGetter);
		using (var saved = ModuleDefMD.Load(s.SaveCopy()))
		{
			var savedBoard = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			Assert.DoesNotContain(savedBoard.Properties, p => p.Name == "LabelCopy");
			Assert.Contains(savedBoard.Methods, m => m.Name == "get_LabelCopy" && !m.IsGetter);
		}
	}

	[AvaloniaFact]
	public async Task Event_Commands_CreateEditDuplicateDelete_AndMethodSemantics()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		const string typeName = "DnSpy.SampleLibrary.TaskBoard";

		async Task<int> CreateMethodAsync(string name, string paramType)
		{
			s.SelectType(typeName);
			var dialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
			dialog.ViewModel.Name = name;
			dialog.ViewModel.ReturnTypeText = "void";
			dialog.ViewModel.MethodSpecialName = true;
			dialog.ViewModel.Parameters.Add(new ParameterRowViewModel { Name = "value", Type = paramType });
			Assert.True(await dialog.SaveAsync());
			WaitJobs();
			return assembly.FindTypeNode(typeName)!.GetChildren()
				.First(n => n.Kind == AssemblyNodeKind.Method && n.Name == name).Token;
		}

		var addToken = await CreateMethodAsync("add_Pinged", "System.EventHandler");
		var removeToken = await CreateMethodAsync("remove_Pinged", "System.EventHandler");

		s.SelectType(typeName);
		var createDialog = s.OpenDialog(() => s.Vm.CreateEventCommand.Execute(null));
		Assert.True(createDialog.ViewModel.IsEventSection);
		var vm = createDialog.ViewModel;
		vm.Name = "Pinged";
		vm.EventTypeText = "System.EventHandler";
		vm.AddMethodToken = addToken;
		vm.RemoveMethodToken = removeToken;
		CapturePng(createDialog, "metadata-event-dialog");
		Assert.True(await createDialog.SaveAsync());
		WaitJobs();
		var typeNode = assembly.FindTypeNode(typeName)!;
		var eventNode = typeNode.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Event && n.Name == "Pinged");
		Assert.NotNull(eventNode);
		var evt = Assert.IsAssignableFrom<EventDef>(eventNode!.MetadataObject);
		Assert.Equal(addToken, (int)evt.AddMethod!.MDToken.Raw);
		Assert.Equal(removeToken, (int)evt.RemoveMethod!.MDToken.Raw);
		Assert.True(evt.AddMethod.IsAddOn);
		Assert.True(evt.RemoveMethod.IsRemoveOn);

		// Edit event name and drop remove method.
		s.Vm.Explorer.SelectNode(eventNode);
		WaitJobs();
		var editDialog = s.OpenDialog(() => s.Vm.EditEventCommand.Execute(null));
		editDialog.ViewModel.Name = "PingedEdited";
		editDialog.ViewModel.RemoveMethodToken = null;
		Assert.True(await editDialog.SaveAsync());
		WaitJobs();
		var editedEventNode = assembly.FindNodeByToken(eventNode.Token);
		Assert.NotNull(editedEventNode);
		var editedEvt = Assert.IsAssignableFrom<EventDef>(editedEventNode!.MetadataObject);
		Assert.Equal("PingedEdited", editedEvt.Name.String);
		Assert.Null(editedEvt.RemoveMethod);

		// Duplicate event clones accessors.
		s.Vm.Explorer.SelectNode(editedEventNode);
		WaitJobs();
		var dupDialog = s.OpenDialog(() => s.Vm.DuplicateEventCommand.Execute(null));
		dupDialog.ViewModel.Name = "PingedCopy";
		Assert.True(await dupDialog.SaveAsync());
		WaitJobs();
		typeNode = assembly.FindTypeNode(typeName)!;
		var copyEventNode = typeNode.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Event && n.Name == "PingedCopy");
		Assert.NotNull(copyEventNode);
		var copyEvt = Assert.IsAssignableFrom<EventDef>(copyEventNode!.MetadataObject);
		Assert.Equal("add_PingedCopy", copyEvt.AddMethod?.Name?.String);
		Assert.True(copyEvt.AddMethod!.IsAddOn);

		using (var saved = ModuleDefMD.Load(s.SaveCopy()))
		{
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			Assert.Contains(savedType.Events, e => e.Name == "PingedEdited" && e.AddMethod?.Name == "add_Pinged");
			Assert.Contains(savedType.Events, e => e.Name == "PingedCopy" && e.AddMethod?.Name == "add_PingedCopy");
			Assert.Contains(savedType.Methods, m => m.Name == "add_PingedCopy" && m.IsAddOn);
		}

		// Delete event keeps accessor methods but clears semantics.
		s.Vm.Explorer.SelectNode(copyEventNode);
		WaitJobs();
		s.Vm.DeleteEventCommand.Execute(null);
		WaitJobs();
		Assert.Null(assembly.FindNodeByToken(copyEventNode.Token));
		var copiedAdderNode = assembly.FindTypeNode(typeName)!.GetChildren()
			.FirstOrDefault(n => n.Kind == AssemblyNodeKind.Method && n.Name == "add_PingedCopy");
		Assert.NotNull(copiedAdderNode);
		Assert.False(Assert.IsAssignableFrom<MethodDef>(copiedAdderNode!.MetadataObject).IsAddOn);
		using (var saved = ModuleDefMD.Load(s.SaveCopy()))
		{
			var savedType = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			Assert.DoesNotContain(savedType.Events, e => e.Name == "PingedCopy");
			Assert.Contains(savedType.Methods, m => m.Name == "add_PingedCopy" && !m.IsAddOn);
		}
	}

	[AvaloniaFact]
	public async Task EditAssembly_Command_UpdatesMetadata_AndUndoRedo()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		var dialog = s.OpenDialog(() => s.Vm.EditAssemblyCommand.Execute(null));
		Assert.True(dialog.ViewModel.IsAssemblySection);
		var vm = dialog.ViewModel;
		Assert.Equal("DnSpy.SampleLibrary", vm.Name);
		vm.Name = "Renamed.SampleLibrary";
		vm.VersionMajorText = "2";
		vm.VersionMinorText = "5";
		vm.VersionBuildText = "1";
		vm.VersionRevisionText = "7";
		vm.CultureText = "en-US";
		vm.AssemblyRetargetable = true;
		Assert.Contains("Renamed.SampleLibrary", vm.AssemblyFullNamePreview);
		CapturePng(dialog, "metadata-assembly-dialog");
		Assert.True(await dialog.SaveAsync());
		WaitJobs();
		Assert.Equal("Renamed.SampleLibrary", assembly.Name);
		Assert.Equal("2.5.1.7", assembly.Version);
		Assert.Contains("Renamed.SampleLibrary", s.Vm.Explorer.Roots[0].DisplayName);

		var savedPath = Path.Combine(s.TempDir, "renamed.dll");
		Assert.True(await s.Vm.SaveAssemblyToPathAsync(assembly, savedPath));
		using (var saved = ModuleDefMD.Load(savedPath))
		{
			Assert.Equal("Renamed.SampleLibrary", saved.Assembly!.Name.String);
			Assert.Equal(new Version(2, 5, 1, 7), saved.Assembly.Version);
			Assert.Equal("en-US", saved.Assembly.Culture?.String);
			Assert.True(saved.Assembly.Attributes.HasFlag(AssemblyAttributes.Retargetable));
		}

		// Undo/redo of assembly metadata.
		Assert.True(s.Vm.UndoMetadataEditCommand.CanExecute(null));
		s.Vm.UndoMetadataEditCommand.Execute(null);
		WaitJobs();
		Assert.Equal("DnSpy.SampleLibrary", assembly.Name);
		Assert.Equal(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.GetName().Version!.ToString(), assembly.Version);
		Assert.True(s.Vm.RedoMetadataEditCommand.CanExecute(null));
		s.Vm.RedoMetadataEditCommand.Execute(null);
		WaitJobs();
		Assert.Equal("Renamed.SampleLibrary", assembly.Name);
		Assert.Equal("2.5.1.7", assembly.Version);
	}

	[AvaloniaFact]
	public async Task Rename_IsUndoable_WithMetadataHistory()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var node = s.SelectType("DnSpy.SampleLibrary.WorkItem");
		Assert.True(await s.Vm.RenameNodeWithNameAsync(node, "WorkItemRenamed"));
		WaitJobs();
		Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemRenamed"));
		Assert.True(s.Vm.UndoMetadataEditCommand.CanExecute(null));
		s.Window.KeyPress(Key.Z, RawInputModifiers.Control, PhysicalKey.None, null);
		WaitJobs();
		Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem"));
		Assert.Null(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemRenamed"));
		Assert.True(s.Vm.RedoMetadataEditCommand.CanExecute(null));
		s.Window.KeyPress(Key.Y, RawInputModifiers.Control, PhysicalKey.None, null);
		WaitJobs();
		Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemRenamed"));
	}

	[AvaloniaFact]
	public async Task GenericParameters_CreateEditVarianceAndConstraints_ThroughDialog()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		var createDialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		var vm = createDialog.ViewModel;
		vm.Name = "GenericMethod";
		vm.MethodStatic = true;
		vm.ReturnTypeText = "T";
		vm.GenericParameters.Add(new GenericParamRowViewModel
		{
			Name = "T",
			ReferenceTypeConstraint = true,
			ConstraintsText = "System.IDisposable",
		});
		vm.Parameters.Add(new ParameterRowViewModel { Name = "value", Type = "T" });
		Assert.True(await createDialog.SaveAsync(), vm.ErrorMessage);
		WaitJobs();
		var board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var methodNode = board.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "GenericMethod");
		var method = Assert.IsAssignableFrom<MethodDef>(methodNode.MetadataObject);
		Assert.Single(method.GenericParameters);
		Assert.Equal("T", method.GenericParameters[0].Name);
		Assert.True(method.GenericParameters[0].HasReferenceTypeConstraint);
		Assert.Single(method.GenericParameters[0].GenericParamConstraints);
		Assert.Equal("System.IDisposable", method.GenericParameters[0].GenericParamConstraints[0].Constraint?.FullName);
		Assert.Equal("T", method.MethodSig!.Params[0].TypeName);

		// Edit generic param name and clear constraints through the dialog.
		s.Vm.Explorer.SelectNode(methodNode);
		WaitJobs();
		var editDialog = s.OpenDialog(() => s.Vm.EditMethodMetadataCommand.Execute(null));
		Assert.Single(editDialog.ViewModel.GenericParameters);
		Assert.Equal("T", editDialog.ViewModel.GenericParameters[0].Name);
		editDialog.ViewModel.GenericParameters[0].Name = "U";
		editDialog.ViewModel.GenericParameters[0].ConstraintsText = "";
		editDialog.ViewModel.ReturnTypeText = "U";
		editDialog.ViewModel.Parameters[0].Type = "U";
		Assert.True(await editDialog.SaveAsync(), editDialog.ViewModel.ErrorMessage);
		WaitJobs();
		var editedNode = assembly.FindNodeByToken(methodNode.Token);
		Assert.NotNull(editedNode);
		var edited = Assert.IsAssignableFrom<MethodDef>(editedNode!.MetadataObject);
		Assert.Equal("U", edited.GenericParameters[0].Name);
		Assert.Empty(edited.GenericParameters[0].GenericParamConstraints);
		Assert.Equal("U", edited.MethodSig!.Params[0].TypeName);

		// Save & reload into a synthetic type check (generic constraints metadata serializes).
		var savedPath = s.SaveCopy();
		using (var saved = ModuleDefMD.Load(savedPath))
		{
			var savedBoard = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
			var savedMethod = savedBoard.Methods.First(m => m.Name == "GenericMethod");
			Assert.Single(savedMethod.GenericParameters);
			Assert.Equal("U", savedMethod.GenericParameters[0].Name);
		}
	}

	[AvaloniaFact]
	public async Task AllMetadataDialogs_Render_RealPixels()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();

		// Type dialog
		s.SelectType("DnSpy.SampleLibrary.WorkItem");
		var typeDialog = s.OpenDialog(() => s.Vm.EditTypeCommand.Execute(null));
		CapturePng(typeDialog, "metadata-dialog-type");
		typeDialog.Close();
		WaitJobs();

		// Method dialog (with a parameter row so the parameters tab has content)
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var methodDialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		methodDialog.ViewModel.Parameters.Add(new ParameterRowViewModel { Name = "value", Type = "int" });
		CapturePng(methodDialog, "metadata-dialog-method");
		var tab = methodDialog.GetVisualDescendantsOfType<TabControl>() ?? FindTabControl(methodDialog);
		if (tab is not null)
		{
			tab.SelectedIndex = 1;
			CapturePng(methodDialog, "metadata-dialog-method-parameters");
			tab.SelectedIndex = 0;
		}
		methodDialog.Close();
		WaitJobs();

		// Field dialog
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var fieldDialog = s.OpenDialog(() => s.Vm.CreateFieldCommand.Execute(null));
		CapturePng(fieldDialog, "metadata-dialog-field");
		fieldDialog.Close();
		WaitJobs();

		// Property dialog
		var propertyDialog = s.OpenDialog(() => s.Vm.CreatePropertyCommand.Execute(null));
		CapturePng(propertyDialog, "metadata-dialog-property");
		propertyDialog.Close();
		WaitJobs();

		// Event dialog
		var eventDialog = s.OpenDialog(() => s.Vm.CreateEventCommand.Execute(null));
		CapturePng(eventDialog, "metadata-dialog-event");
		eventDialog.Close();
		WaitJobs();

		// Assembly dialog
		var assemblyDialog = s.OpenDialog(() => s.Vm.EditAssemblyCommand.Execute(null));
		CapturePng(assemblyDialog, "metadata-dialog-assembly");
		assemblyDialog.Close();
		WaitJobs();

		// Duplicate dialog
		s.SelectType("DnSpy.SampleLibrary.WorkItem");
		var dupDialog = s.OpenDialog(() => s.Vm.DuplicateTypeCommand.Execute(null));
		CapturePng(dupDialog, "metadata-dialog-duplicate");
		dupDialog.Close();
		WaitJobs();

		// Ensure the dialogs left the assembly untouched.
		Assert.False(assembly.IsDirty);
		Assert.False(assembly.HasInMemoryEdits);
	}

	private static TabControl? FindTabControl(Window window)
	{
		foreach (var visual in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window))
			if (visual is TabControl tc)
				return tc;
		return null;
	}
}

internal static class VisualExtensions
{
	public static T? GetVisualDescendantsOfType<T>(this Window window) where T : Control
	{
		foreach (var visual in Avalonia.VisualTree.VisualExtensions.GetVisualDescendants(window))
			if (visual is T match)
				return match;
		return null;
	}
}
