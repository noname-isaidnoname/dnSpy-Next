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

public sealed class MetadataDialogParityTests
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
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-meta-parity-profile-" + Guid.NewGuid().ToString("N"));
			TempDir = Path.Combine(Path.GetTempPath(), "dnspy-next-meta-parity-files-" + Guid.NewGuid().ToString("N"));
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
			Assert.True(await Vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false));
			Dispatcher.UIThread.RunJobs();
			return Assembly;
		}

		public AssemblyTreeNode SelectType(string fullName)
		{
			var node = Assembly.FindTypeNode(fullName);
			Assert.NotNull(node);
			Vm.Explorer.SelectNode(node!);
			Dispatcher.UIThread.RunJobs();
			return node!;
		}

		public AssemblyTreeNode SelectNode(AssemblyTreeNode node)
		{
			Vm.Explorer.SelectNode(node);
			Dispatcher.UIThread.RunJobs();
			return node;
		}

		public MetadataEditorDialog OpenDialog(Action execute)
		{
			execute();
			Dispatcher.UIThread.RunJobs();
			var dialog = Window.ActiveMetadataDialog;
			Assert.True(dialog is not null, $"No metadata dialog. status={Vm.StatusMessage} activeVm={Vm.ActiveMetadataViewModel?.Title}");
			ForceRender(dialog!);
			return dialog!;
		}

		public void WaitJobs() => Dispatcher.UIThread.RunJobs();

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

	private static void CapturePng(Window window, string name)
	{
		ForceRender(window);
		var frame = window.CaptureRenderedFrame();
		Assert.NotNull(frame);
		Directory.CreateDirectory(ArtifactDirectory);
		frame!.Save(Path.Combine(ArtifactDirectory, name + ".png"), PngBitmapEncoderOptions.Default);
	}

	private static TypeDef? FindType(ModuleDef module, string ns, string name) =>
		module.Types.FirstOrDefault(t => t.DeclaringType is null && t.Namespace == ns && t.Name == name);

	private static async Task WaitForDialogClose(Session s, MetadataEditorDialog dialog)
	{
		for (var i = 0; i < 20 && (s.Window.ActiveMetadataDialog is not null || dialog.IsVisible); i++)
		{
			Dispatcher.UIThread.RunJobs();
			await Task.Delay(5);
		}
		Dispatcher.UIThread.RunJobs();
	}

	[AvaloniaFact]
	public async Task LiveValidation_DisablesOk_AndPreventsInvalidMutation()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.WorkItem");

		var dialog = s.OpenDialog(() => s.Vm.CreateTypeCommand.Execute(null));
		var vm = dialog.ViewModel;
		var ok = dialog.FindControl<Button>("OkButton");
		Assert.NotNull(ok);
		Assert.True(vm.CanSave, vm.ErrorMessage);
		Assert.True(ok!.IsEnabled);

		vm.Name = "1Invalid";
		Assert.True(vm.HasError);
		Assert.False(vm.CanSave);
		Assert.False(ok.IsEnabled);
		Assert.False(string.IsNullOrEmpty(vm.ValidationError));
		CapturePng(dialog, "metadata-parity-live-validation-type-error");

		vm.Name = "ValidType";
		vm.Namespace = "DnSpy.SampleLibrary";
		Assert.False(vm.HasError, vm.ErrorMessage);
		Assert.True(vm.CanSave);
		Assert.True(ok.IsEnabled);

		vm.Name = "TaskBoard";
		Assert.True(vm.HasError);
		Assert.Contains("already exists", vm.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
		Assert.False(await dialog.SaveAsync());
		Assert.False(assembly.IsDirty);
		vm.Name = "ValidType";
		vm.BaseTypeText = "int[]]";
		Assert.True(vm.HasError);
		Assert.False(ok.IsEnabled);
		vm.BaseTypeText = "System.Object";
		Assert.False(vm.HasError, vm.ErrorMessage);
		dialog.Close();
		s.WaitJobs();

		// Method live validation (default value / name).
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var methodDialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		methodDialog.ViewModel.Name = "Bad Name";
		Assert.True(methodDialog.ViewModel.HasError);
		methodDialog.ViewModel.Name = "GoodMethod";
		methodDialog.ViewModel.Parameters.Add(new ParameterRowViewModel { Name = "count", Type = "int", HasDefault = true, DefaultValue = "nope" });
		Assert.True(methodDialog.ViewModel.HasError);
		Assert.Contains("default", methodDialog.ViewModel.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
		methodDialog.ViewModel.Parameters[0].DefaultValue = "5";
		Assert.False(methodDialog.ViewModel.HasError, methodDialog.ViewModel.ErrorMessage);
		methodDialog.Close();
		s.WaitJobs();

		// Field live validation (invalid constant).
		var fieldDialog = s.OpenDialog(() => s.Vm.CreateFieldCommand.Execute(null));
		fieldDialog.ViewModel.FieldHasConstant = true;
		fieldDialog.ViewModel.ConstantText = "not-a-number";
		Assert.True(fieldDialog.ViewModel.HasError);
		fieldDialog.ViewModel.ConstantText = "7";
		Assert.False(fieldDialog.ViewModel.HasError, fieldDialog.ViewModel.ErrorMessage);
		fieldDialog.Close();
		s.WaitJobs();

		Assert.False(assembly.IsDirty);
		Assert.False(assembly.HasInMemoryEdits);
	}

	[AvaloniaFact]
	public async Task AllModes_LiveValidation_BlocksInvalidFieldValues()
	{
		using var s = new Session();
		await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		var property = s.OpenDialog(() => s.Vm.CreatePropertyCommand.Execute(null));
		property.ViewModel.PropertyTypeText = "int[]]";
		Assert.True(property.ViewModel.HasError);
		property.ViewModel.PropertyTypeText = "int";
		property.ViewModel.PropertyHasDefault = true;
		property.ViewModel.PropertyConstantText = "not-an-int";
		Assert.True(property.ViewModel.HasError);
		property.ViewModel.PropertyConstantText = "3";
		Assert.False(property.ViewModel.HasError, property.ViewModel.ErrorMessage);
		property.Close();
		s.WaitJobs();

		var evt = s.OpenDialog(() => s.Vm.CreateEventCommand.Execute(null));
		evt.ViewModel.EventTypeText = "not a type!!";
		Assert.True(evt.ViewModel.HasError);
		evt.ViewModel.EventTypeText = "System.EventHandler";
		Assert.False(evt.ViewModel.HasError, evt.ViewModel.ErrorMessage);
		evt.Close();
		s.WaitJobs();

		var field = s.OpenDialog(() => s.Vm.CreateFieldCommand.Execute(null));
		field.ViewModel.FieldHasFieldMarshal = true;
		field.ViewModel.MarshalNativeTypeIndex = field.ViewModel.MarshalNativeTypeItems.ToList().IndexOf("RawBlob");
		field.ViewModel.MarshalRawDataHex = "ZZ";
		Assert.True(field.ViewModel.HasError);
		field.ViewModel.MarshalRawDataHex = "0102";
		Assert.False(field.ViewModel.HasError, field.ViewModel.ErrorMessage);
		field.ViewModel.FieldHasFieldRVA = true;
		field.ViewModel.FieldInitialValueHex = "0";
		Assert.True(field.ViewModel.HasError);
		field.ViewModel.FieldInitialValueHex = "0102";
		Assert.False(field.ViewModel.HasError, field.ViewModel.ErrorMessage);
		field.Close();
		s.WaitJobs();

		var assembly = s.OpenDialog(() => s.Vm.EditAssemblyCommand.Execute(null));
		assembly.ViewModel.VersionMajorText = "70000";
		Assert.True(assembly.ViewModel.HasError);
		assembly.ViewModel.VersionMajorText = "1";
		assembly.ViewModel.PublicKeyText = "ZZ";
		Assert.True(assembly.ViewModel.HasError);
		assembly.ViewModel.PublicKeyText = "";
		Assert.False(assembly.ViewModel.HasError, assembly.ViewModel.ErrorMessage);
		assembly.Close();
		s.WaitJobs();

		var module = s.OpenDialog(() => s.Vm.EditModuleCommand.Execute(null));
		module.ViewModel.ModuleMvidText = "not-a-guid";
		Assert.True(module.ViewModel.HasError);
		module.ViewModel.ModuleMvidText = Guid.NewGuid().ToString();
		module.ViewModel.ModuleEntryPointIsNative = true;
		module.ViewModel.ModuleNativeEntryPointRvaText = "";
		Assert.True(module.ViewModel.HasError);
		module.ViewModel.ModuleNativeEntryPointRvaText = "100";
		Assert.False(module.ViewModel.HasError, module.ViewModel.ErrorMessage);
		module.Close();
		s.WaitJobs();

		var resource = s.OpenDialog(() => s.Vm.CreateEmbeddedResourceCommand.Execute(null));
		resource.ViewModel.ResourceName = "";
		Assert.True(resource.ViewModel.HasError);
		resource.ViewModel.ResourceName = "res.bin";
		resource.ViewModel.ResourceDataHex = "ZZ";
		Assert.True(resource.ViewModel.HasError);
		resource.ViewModel.ResourceDataHex = "0102";
		Assert.False(resource.ViewModel.HasError, resource.ViewModel.ErrorMessage);
		resource.Close();
		s.WaitJobs();

		var nsNode = s.Assembly.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Namespace && n.FullName == "DnSpy.SampleLibrary");
		s.SelectNode(nsNode);
		var nsDialog = s.OpenDialog(() => s.Vm.RenameNamespaceCommand.Execute(null));
		nsDialog.ViewModel.Name = "bad namespace!";
		Assert.True(nsDialog.ViewModel.HasError);
		nsDialog.ViewModel.Name = "Good.Ns";
		Assert.False(nsDialog.ViewModel.HasError, nsDialog.ViewModel.ErrorMessage);
		nsDialog.Close();
		s.WaitJobs();
	}

	[AvaloniaFact]
	public async Task DeleteConfirmation_CancelAndConfirm_TypeMethodField_AndNoConfirmPropertyEvent()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();

		// Create unreferenced type + method + field + property + event on a fresh type.
		var board = s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var editType = s.OpenDialog(() => s.Vm.CreateTypeCommand.Execute(null));
		editType.ViewModel.Name = "DeleteProbe";
		editType.ViewModel.Namespace = "DnSpy.SampleLibrary";
		Assert.True(await editType.SaveAsync(), editType.ViewModel.ErrorMessage);
		s.WaitJobs();
		var probeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.DeleteProbe")!;
		var probeToken = probeNode.Token;
		var editTypeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

		// Method
		s.SelectNode(probeNode);
		var m = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		m.ViewModel.Name = "ProbeMethod";
		Assert.True(await m.SaveAsync(), m.ViewModel.ErrorMessage);
		s.WaitJobs();
		probeNode = assembly.FindNodeByToken(probeToken)!;
		var methodNode = probeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "ProbeMethod");
		s.SelectNode(methodNode);
		var confirmCount = s.Dialogs.ConfirmCalls.Count;
		s.Dialogs.ConfirmResult = false;
		s.Vm.DeleteMethodCommand.Execute(null);
		s.WaitJobs();
		Assert.Equal(confirmCount + 1, s.Dialogs.ConfirmCalls.Count);
		Assert.Contains("references this method", s.Dialogs.ConfirmCalls[^1].Message);
		Assert.Contains("delete the method?", s.Dialogs.ConfirmCalls[^1].Message);
		Assert.NotNull(assembly.FindNodeByToken(methodNode.Token));
		s.Dialogs.ConfirmResult = true;
		s.Vm.DeleteMethodCommand.Execute(null);
		s.WaitJobs();
		Assert.Null(assembly.FindNodeByToken(methodNode.Token));

		// Field
		s.SelectNode(probeNode);
		var f = s.OpenDialog(() => s.Vm.CreateFieldCommand.Execute(null));
		f.ViewModel.Name = "ProbeField";
		Assert.True(await f.SaveAsync(), f.ViewModel.ErrorMessage);
		s.WaitJobs();
		probeNode = assembly.FindNodeByToken(probeToken)!;
		var fieldNode = probeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Field && n.Name == "ProbeField");
		s.SelectNode(fieldNode);
		confirmCount = s.Dialogs.ConfirmCalls.Count;
		s.Dialogs.ConfirmResult = false;
		s.Vm.DeleteFieldCommand.Execute(null);
		s.WaitJobs();
		Assert.Equal(confirmCount + 1, s.Dialogs.ConfirmCalls.Count);
		Assert.Contains("references this field", s.Dialogs.ConfirmCalls[^1].Message);
		Assert.NotNull(assembly.FindNodeByToken(fieldNode.Token));
		s.Dialogs.ConfirmResult = true;
		s.Vm.DeleteFieldCommand.Execute(null);
		s.WaitJobs();
		Assert.Null(assembly.FindNodeByToken(fieldNode.Token));

		// Property + event: no confirmation.
		s.SelectNode(probeNode);
		var p = s.OpenDialog(() => s.Vm.CreatePropertyCommand.Execute(null));
		p.ViewModel.Name = "ProbeProperty";
		Assert.True(await p.SaveAsync(), p.ViewModel.ErrorMessage);
		s.WaitJobs();
		probeNode = assembly.FindNodeByToken(probeToken)!;
		var propNode = probeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Property && n.Name == "ProbeProperty");
		s.SelectNode(propNode);
		confirmCount = s.Dialogs.ConfirmCalls.Count;
		s.Vm.DeletePropertyCommand.Execute(null);
		s.WaitJobs();
		Assert.Equal(confirmCount, s.Dialogs.ConfirmCalls.Count);
		Assert.Null(assembly.FindNodeByToken(propNode.Token));

		s.SelectNode(probeNode);
		var e = s.OpenDialog(() => s.Vm.CreateEventCommand.Execute(null));
		e.ViewModel.Name = "ProbeEvent";
		Assert.True(await e.SaveAsync(), e.ViewModel.ErrorMessage);
		s.WaitJobs();
		probeNode = assembly.FindNodeByToken(probeToken)!;
		var eventNode = probeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Event && n.Name == "ProbeEvent");
		s.SelectNode(eventNode);
		confirmCount = s.Dialogs.ConfirmCalls.Count;
		s.Vm.DeleteEventCommand.Execute(null);
		s.WaitJobs();
		Assert.Equal(confirmCount, s.Dialogs.ConfirmCalls.Count);
		Assert.Null(assembly.FindNodeByToken(eventNode.Token));

		// Type confirmation.
		s.SelectNode(assembly.FindNodeByToken(probeToken)!);
		confirmCount = s.Dialogs.ConfirmCalls.Count;
		s.Dialogs.ConfirmResult = false;
		s.Vm.DeleteTypeCommand.Execute(null);
		s.WaitJobs();
		Assert.Equal(confirmCount + 1, s.Dialogs.ConfirmCalls.Count);
		Assert.Contains("references this type", s.Dialogs.ConfirmCalls[^1].Message);
		Assert.Contains("delete the type?", s.Dialogs.ConfirmCalls[^1].Message);
		Assert.NotNull(assembly.FindNodeByToken(probeToken));
		s.Dialogs.ConfirmResult = true;
		s.Vm.DeleteTypeCommand.Execute(null);
		s.WaitJobs();
		Assert.Null(assembly.FindNodeByToken(probeToken));
		_ = editTypeNode;

		// ConfirmDialog itself has Yes/No buttons.
		var confirmDialog = new ConfirmDialog("Delete Type", "Prompt");
		var yes = confirmDialog.FindControl<Button>("YesButton");
		var no = confirmDialog.FindControl<Button>("NoButton");
		Assert.NotNull(yes);
		Assert.NotNull(no);
		Assert.Equal("Yes", yes!.Content);
		Assert.Equal("No", no!.Content);
		Assert.Equal("Prompt", confirmDialog.Message);
	}

	[AvaloniaFact]
	public async Task DuplicateDialog_IsCompact_AndValidatesNamesLive()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var workItem = s.SelectType("DnSpy.SampleLibrary.WorkItem");

		var dialog = s.OpenDialog(() => s.Vm.DuplicateTypeCommand.Execute(null));
		Assert.Equal(450, dialog.Width);
		Assert.Equal(170, dialog.Height);
		Assert.True(dialog.ViewModel.IsDuplicateSection);
		Assert.True(dialog.ViewModel.HasError); // source name conflicts
		Assert.False(dialog.ViewModel.CanSave);
		var ok = dialog.FindControl<Button>("DuplicateOkButton");
		var box = dialog.FindControl<TextBox>("DuplicateNameBox");
		Assert.NotNull(ok);
		Assert.NotNull(box);
		Assert.False(ok!.IsEnabled);
		Assert.Contains("error", box!.Classes);
		Assert.False(await dialog.SaveAsync());
		Assert.False(assembly.IsDirty);

		dialog.ViewModel.Name = "1bad";
		Assert.True(dialog.ViewModel.HasError);
		Assert.False(ok.IsEnabled);
		dialog.ViewModel.Name = "TaskBoard"; // existing type in same namespace
		Assert.True(dialog.ViewModel.HasError);
		Assert.False(ok.IsEnabled);
		dialog.ViewModel.Name = "WorkItemCopy";
		Assert.False(dialog.ViewModel.HasError, dialog.ViewModel.ErrorMessage);
		Assert.True(ok.IsEnabled);
		CapturePng(dialog, "metadata-parity-duplicate-compact");
		Assert.True(await dialog.SaveAsync());
		await WaitForDialogClose(s, dialog);
		Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemCopy"));

		// Member duplicate dialog.
		var copyNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemCopy")!;
		s.SelectNode(copyNode);
		var m = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		m.ViewModel.Name = "DupMethodSource";
		Assert.True(await m.SaveAsync(), m.ViewModel.ErrorMessage);
		s.WaitJobs();
		copyNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemCopy")!;
		var methodNode = copyNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "DupMethodSource");
		s.SelectNode(methodNode);
		var dupMethod = s.OpenDialog(() => s.Vm.DuplicateMethodCommand.Execute(null));
		Assert.Equal(450, dupMethod.Width);
		Assert.True(dupMethod.ViewModel.HasError); // same name
		dupMethod.ViewModel.Name = "DupMethodCopy";
		Assert.False(dupMethod.ViewModel.HasError, dupMethod.ViewModel.ErrorMessage);
		Assert.True(await dupMethod.SaveAsync());
		await WaitForDialogClose(s, dupMethod);
		Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItemCopy")!.GetChildren()
			.FirstOrDefault(n => n.Kind == AssemblyNodeKind.Method && n.Name == "DupMethodCopy"));
	}

	[AvaloniaFact]
	public async Task AltEnter_And_Del_Shortcuts_Work_ForTreeAndActiveDocument()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var node = s.SelectType("DnSpy.SampleLibrary.WorkItem");

		// Alt+Enter opens Edit Type for selected tree node.
		s.Window.KeyPress(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
		s.WaitJobs();
		var dialog = s.Window.ActiveMetadataDialog;
		Assert.NotNull(dialog);
		Assert.Equal(MetadataDialogMode.EditType, dialog!.ViewModel.Mode);
		Assert.Equal("WorkItem", dialog.ViewModel.Name);
		dialog.Close();
		s.WaitJobs();

		// Del cancels when confirmation is declined.
		s.Dialogs.ConfirmResult = false;
		s.Window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
		s.WaitJobs();
		Assert.NotNull(s.Dialogs.ConfirmCalls.LastOrDefault().Message);
		Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem"));

		// Alt+Enter falls back to active document definition when no tree node is selected.
		s.SelectNode(node);
		var doc = await s.Vm.OpenEntityAsync(assembly, node, DecompilerLanguage.CSharp);
		Assert.NotNull(doc);
		s.Vm.Explorer.SelectedNode = null;
		s.WaitJobs();
		s.Window.KeyPress(Key.Enter, RawInputModifiers.Alt, PhysicalKey.Enter, null);
		s.WaitJobs();
		var docDialog = s.Window.ActiveMetadataDialog;
		Assert.NotNull(docDialog);
		Assert.Equal(MetadataDialogMode.EditType, docDialog!.ViewModel.Mode);
		Assert.Equal("WorkItem", docDialog.ViewModel.Name);
		docDialog.Close();
		s.WaitJobs();

		// Del on active document definition confirms and deletes; use a fresh unreferenced type.
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var create = s.OpenDialog(() => s.Vm.CreateTypeCommand.Execute(null));
		create.ViewModel.Name = "ShortcutDelete";
		create.ViewModel.Namespace = "DnSpy.SampleLibrary";
		Assert.True(await create.SaveAsync(), create.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, create);
		var delNode = assembly.FindTypeNode("DnSpy.SampleLibrary.ShortcutDelete")!;
		var delDoc = await s.Vm.OpenEntityAsync(assembly, delNode, DecompilerLanguage.CSharp);
		Assert.NotNull(delDoc);
		s.Vm.Explorer.SelectedNode = null;
		s.WaitJobs();
		s.Dialogs.ConfirmResult = true;
		s.Window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
		s.WaitJobs();
		for (var i = 0; i < 20 && assembly.FindTypeNode("DnSpy.SampleLibrary.ShortcutDelete") is not null; i++)
		{
			s.WaitJobs();
			await Task.Delay(5);
		}
		Assert.Null(assembly.FindTypeNode("DnSpy.SampleLibrary.ShortcutDelete"));
	}

	[AvaloniaFact]
	public async Task TypeDialog_NewTabs_RoundTrip_Interfaces_Attributes_Security_BaseType()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		var dialog = s.OpenDialog(() => s.Vm.CreateTypeCommand.Execute(null));
		var vm = dialog.ViewModel;
		vm.Name = "RichType";
		vm.Namespace = "DnSpy.Rich";
		vm.BaseTypeText = "System.Object";
		vm.AddInterface();
		vm.Interfaces[0].TypeName = "System.IDisposable";
		vm.AddInterfaceCustomAttribute(vm.Interfaces[0]);
		vm.Interfaces[0].CustomAttributes[0].ConstructorType = "System.ObsoleteAttribute";
		vm.AddCustomAttribute();
		vm.CustomAttributes[0].ConstructorType = "System.ObsoleteAttribute";
		vm.CustomAttributes[0].AddArgument();
		vm.CustomAttributes[0].ConstructorArguments[0].Type = "System.String";
		vm.CustomAttributes[0].ConstructorArguments[0].Value = "from-dialog";
		vm.AddCustomAttributeNamedArgument(vm.CustomAttributes[0]);
		vm.CustomAttributes[0].NamedArguments[0].IsField = false;
		vm.CustomAttributes[0].NamedArguments[0].Name = "Salt";
		vm.CustomAttributes[0].NamedArguments[0].Type = "System.Int32";
		vm.CustomAttributes[0].NamedArguments[0].Value = "42";
		vm.AddDeclSecurity();
		Assert.True(vm.TypeHasSecurity);
		vm.TypeKindIndex = 1; // Static class sync
		Assert.Equal("System.Object", vm.BaseTypeText);
		Assert.True(vm.TypeAbstract);
		Assert.True(vm.TypeSealed);
		vm.TypeKindIndex = 2; // Interface sync
		Assert.Equal("", vm.BaseTypeText);
		Assert.Equal(1, vm.TypeSemanticsIndex);
		vm.TypeKindIndex = 0;
		Assert.False(vm.HasError, vm.ErrorMessage);
		CapturePng(dialog, "metadata-parity-type-tabs");
		Assert.True(await dialog.SaveAsync(), vm.ErrorMessage);
		await WaitForDialogClose(s, dialog);

		var node = assembly.FindTypeNode("DnSpy.Rich.RichType");
		Assert.NotNull(node);
		var type = Assert.IsAssignableFrom<TypeDef>(node!.MetadataObject);
		Assert.Equal("System.Object", type.BaseType?.FullName);
		Assert.Single(type.Interfaces);
		Assert.Equal("System.IDisposable", type.Interfaces[0].Interface.FullName);
		Assert.Single(type.Interfaces[0].CustomAttributes);
		Assert.Single(type.CustomAttributes);
		Assert.Equal("from-dialog", type.CustomAttributes[0].ConstructorArguments[0].Value?.ToString());
		Assert.Single(type.CustomAttributes[0].NamedArguments);
		Assert.Equal("Salt", type.CustomAttributes[0].NamedArguments[0].Name?.String);
		Assert.Equal(42, type.CustomAttributes[0].NamedArguments[0].Argument.Value);
		Assert.Single(type.DeclSecurities);
		Assert.True(type.HasSecurity);

		// Edit preserves them and adds a second interface attribute through the dialog.
		s.SelectNode(node);
		var edit = s.OpenDialog(() => s.Vm.EditTypeCommand.Execute(null));
		Assert.Single(edit.ViewModel.Interfaces);
		Assert.Single(edit.ViewModel.CustomAttributes);
		Assert.Single(edit.ViewModel.DeclSecurities);
		Assert.True(edit.ViewModel.CustomAttributes[0].IsUnchanged);
		edit.ViewModel.Interfaces[0].TypeName = "System.IDisposable";
		edit.ViewModel.AddInterface();
		edit.ViewModel.Interfaces[1].TypeName = "System.IComparable";
		Assert.False(edit.ViewModel.HasError, edit.ViewModel.ErrorMessage);
		Assert.True(await edit.SaveAsync(), edit.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, edit);
		node = assembly.FindTypeNode("DnSpy.Rich.RichType")!;
		type = Assert.IsAssignableFrom<TypeDef>(node.MetadataObject);
		Assert.Equal(2, type.Interfaces.Count);
		Assert.Single(type.CustomAttributes);
		Assert.Single(type.DeclSecurities);

		// Save copy and reload with dnlib.
		var savedPath = Path.Combine(s.TempDir, "rich.dll");
		Assert.True(await s.Vm.SaveAssemblyToPathAsync(assembly, savedPath));
		using var saved = ModuleDefMD.Load(savedPath);
		var savedType = FindType(saved, "DnSpy.Rich", "RichType")!;
		Assert.Equal(2, savedType.Interfaces.Count);
		Assert.Single(savedType.Interfaces[0].CustomAttributes);
		Assert.Single(savedType.CustomAttributes);
		Assert.Single(savedType.DeclSecurities);
	}

	[AvaloniaFact]
	public async Task Method_Field_Property_Event_Assembly_Tabs_RoundTrip()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		// Method with signature, implmap, override, CA and security decl.
		var board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var existingMethod = board.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method);
		var methodDialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		var mvm = methodDialog.ViewModel;
		mvm.Name = "ParityNative";
		mvm.MethodStatic = true;
		mvm.CallingConventionIndex = 2; // StdCall
		mvm.ReturnTypeText = "int";
		mvm.Parameters.Add(new ParameterRowViewModel { Name = "value", Type = "int" });
		mvm.MethodPinvokeImpl = true;
		mvm.ImplMapName = "GetValue";
		mvm.ImplMapModuleName = "kernel32.dll";
		mvm.ImplMapNoMangle = true;
		mvm.ImplMapCallConvIndex = 0;
		mvm.AddMethodOverride();
		mvm.MethodOverrides[0].Declaration = mvm.DeclarationChoices.First(c => c.Token == existingMethod.Token);
		mvm.MethodOverrides[0].Body = mvm.BodyChoices[0];
		mvm.AddCustomAttribute();
		mvm.CustomAttributes[0].ConstructorType = "System.ObsoleteAttribute";
		mvm.AddDeclSecurity();
		Assert.False(mvm.HasError, mvm.ErrorMessage);
		CapturePng(methodDialog, "metadata-parity-method-tabs");
		Assert.True(await methodDialog.SaveAsync(), mvm.ErrorMessage);
		await WaitForDialogClose(s, methodDialog);
		board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var createdMethodNode = board.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "ParityNative");
		var method = Assert.IsAssignableFrom<MethodDef>(createdMethodNode.MetadataObject);
		Assert.True(method.IsStatic);
		Assert.Equal(CallingConvention.StdCall, method.CallingConvention & CallingConvention.Mask);
		Assert.NotNull(method.ImplMap);
		Assert.Equal("GetValue", method.ImplMap.Name?.String);
		Assert.Equal("kernel32.dll", method.ImplMap.Module?.Name?.String);
		Assert.True(method.ImplMap.Attributes.HasFlag(PInvokeAttributes.NoMangle));
		Assert.Single(method.Overrides);
		Assert.Single(method.CustomAttributes);
		Assert.Single(method.DeclSecurities);
		Assert.True(method.HasSecurity);

		// Field with marshal, implmap, RVA/initial value and CA.
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var fieldDialog = s.OpenDialog(() => s.Vm.CreateFieldCommand.Execute(null));
		var fvm = fieldDialog.ViewModel;
		fvm.Name = "ParityField";
		fvm.FieldStatic = true;
		fvm.FieldTypeText = "int";
		fvm.FieldHasFieldMarshal = true;
		fvm.MarshalNativeTypeIndex = fvm.MarshalNativeTypeItems.ToList().IndexOf("I4");
		fvm.FieldPinvokeImpl = true;
		fvm.ImplMapName = "field_name";
		fvm.ImplMapModuleName = "native.dll";
		fvm.FieldHasFieldRVA = true;
		fvm.FieldInitialValueHex = "01020304";
		fvm.FieldRvaText = "0";
		fvm.AddCustomAttribute();
		fvm.CustomAttributes[0].ConstructorType = "System.ObsoleteAttribute";
		Assert.False(fvm.HasError, fvm.ErrorMessage);
		CapturePng(fieldDialog, "metadata-parity-field-tabs");
		Assert.True(await fieldDialog.SaveAsync(), fvm.ErrorMessage);
		await WaitForDialogClose(s, fieldDialog);
		board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var createdFieldNode = board.GetChildren().First(n => n.Kind == AssemblyNodeKind.Field && n.Name == "ParityField");
		var field = Assert.IsAssignableFrom<FieldDef>(createdFieldNode.MetadataObject);
		Assert.NotNull(field.MarshalType);
		Assert.Equal(NativeType.I4, field.MarshalType.NativeType);
		Assert.NotNull(field.ImplMap);
		Assert.Equal("field_name", field.ImplMap.Name?.String);
		Assert.Equal(new byte[] { 1, 2, 3, 4 }, field.InitialValue);
		Assert.Single(field.CustomAttributes);

		// Property with getter/setter/other + CA.
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		async Task<int> CreateMethodAsync(string name, string returnType, string? paramName = null, string? paramType = null)
		{
			s.SelectType("DnSpy.SampleLibrary.TaskBoard");
			var d = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
			d.ViewModel.Name = name;
			d.ViewModel.ReturnTypeText = returnType;
			if (paramName is not null)
				d.ViewModel.Parameters.Add(new ParameterRowViewModel { Name = paramName, Type = paramType ?? "string" });
			Assert.True(await d.SaveAsync(), d.ViewModel.ErrorMessage);
			await WaitForDialogClose(s, d);
			return assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!.GetChildren()
				.First(n => n.Kind == AssemblyNodeKind.Method && n.Name == name).Token;
		}
		var getter = await CreateMethodAsync("get_ParityProp", "string");
		var getter2 = await CreateMethodAsync("get_ParityProp2", "string");
		var setter = await CreateMethodAsync("set_ParityProp", "void", "value", "string");
		var other = await CreateMethodAsync("ParityPropOther", "void");
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var propDialog = s.OpenDialog(() => s.Vm.CreatePropertyCommand.Execute(null));
		var pvm = propDialog.ViewModel;
		pvm.Name = "ParityProp";
		pvm.PropertyTypeText = "string";
		pvm.GetterMethodToken = getter;
		pvm.SetterMethodToken = setter;
		pvm.AddPropertyAdditionalGetter();
		pvm.PropertyAdditionalGetters[0].SelectedMethod = pvm.MethodChoices.First(c => c.Token == getter2);
		pvm.AddPropertyOtherMethod();
		pvm.PropertyOtherMethods[0].SelectedMethod = pvm.MethodChoices.First(c => c.Token == other);
		pvm.AddCustomAttribute();
		pvm.CustomAttributes[0].ConstructorType = "System.ObsoleteAttribute";
		Assert.False(pvm.HasError, pvm.ErrorMessage);
		CapturePng(propDialog, "metadata-parity-property-tabs");
		Assert.True(await propDialog.SaveAsync(), pvm.ErrorMessage);
		await WaitForDialogClose(s, propDialog);
		board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var propNode = board.GetChildren().First(n => n.Kind == AssemblyNodeKind.Property && n.Name == "ParityProp");
		var prop = Assert.IsAssignableFrom<PropertyDef>(propNode.MetadataObject);
		Assert.Equal(2, prop.GetMethods.Count);
		Assert.Single(prop.SetMethods);
		Assert.Single(prop.OtherMethods);
		Assert.Single(prop.CustomAttributes);

		// Event with methods + other + CA.
		var add = await CreateMethodAsync("add_ParityEvent", "void", "value", "System.EventHandler");
		var remove = await CreateMethodAsync("remove_ParityEvent", "void", "value", "System.EventHandler");
		var fire = await CreateMethodAsync("raise_ParityEvent", "void");
		var evOther = await CreateMethodAsync("ParityEventOther", "void");
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var eventDialog = s.OpenDialog(() => s.Vm.CreateEventCommand.Execute(null));
		var evm = eventDialog.ViewModel;
		evm.Name = "ParityEvent";
		evm.EventTypeText = "System.EventHandler";
		evm.AddMethodToken = add;
		evm.RemoveMethodToken = remove;
		evm.FireMethodToken = fire;
		evm.AddEventOtherMethod();
		evm.EventOtherMethods[0].SelectedMethod = evm.MethodChoices.First(c => c.Token == evOther);
		evm.AddCustomAttribute();
		evm.CustomAttributes[0].ConstructorType = "System.ObsoleteAttribute";
		Assert.False(evm.HasError, evm.ErrorMessage);
		CapturePng(eventDialog, "metadata-parity-event-tabs");
		Assert.True(await eventDialog.SaveAsync(), evm.ErrorMessage);
		await WaitForDialogClose(s, eventDialog);
		board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var eventNode = board.GetChildren().First(n => n.Kind == AssemblyNodeKind.Event && n.Name == "ParityEvent");
		var evt = Assert.IsAssignableFrom<EventDef>(eventNode.MetadataObject);
		Assert.Equal(add, (int)evt.AddMethod!.MDToken.Raw);
		Assert.Equal(fire, (int)evt.InvokeMethod!.MDToken.Raw);
		Assert.Single(evt.OtherMethods);
		Assert.Single(evt.CustomAttributes);

		// Assembly custom attrs + security declarations.
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var asmDialog = s.OpenDialog(() => s.Vm.EditAssemblyCommand.Execute(null));
		asmDialog.ViewModel.AddCustomAttribute();
		asmDialog.ViewModel.CustomAttributes[0].ConstructorType = "System.ObsoleteAttribute";
		asmDialog.ViewModel.AddDeclSecurity();
		Assert.False(asmDialog.ViewModel.HasError, asmDialog.ViewModel.ErrorMessage);
		Assert.True(await asmDialog.SaveAsync(), asmDialog.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, asmDialog);
		using var saved = ModuleDefMD.Load(assembly.GetInMemoryModuleBytes()!);
		Assert.Contains(saved.Assembly!.CustomAttributes, ca => ca.TypeFullName == "System.ObsoleteAttribute");
		Assert.Contains(saved.Assembly.DeclSecurities, ds => ds.Action == SecurityAction.Demand);
		var savedBoard = FindType(saved, "DnSpy.SampleLibrary", "TaskBoard")!;
		Assert.Contains(savedBoard.Methods, m => m.Name == "ParityNative" && m.ImplMap is not null && m.Overrides.Count == 1);
		Assert.Contains(savedBoard.Fields, f => f.Name == "ParityField" && f.MarshalType is not null && f.InitialValue.Length == 4);
		Assert.Contains(savedBoard.Properties, p => p.Name == "ParityProp" && p.GetMethods.Count == 2 && p.OtherMethods.Count == 1);
		Assert.Contains(savedBoard.Events, e => e.Name == "ParityEvent" && e.OtherMethods.Count == 1);
	}

	[AvaloniaFact]
	public async Task ModuleDialog_EditsAndPersistsMetadata()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var dialog = s.OpenDialog(() => s.Vm.EditModuleCommand.Execute(null));
		var vm = dialog.ViewModel;
		Assert.True(vm.IsModuleSection);
		Assert.Equal(assembly.Module.Name?.String, vm.ModuleName);
		var newMvid = Guid.NewGuid();
		vm.ModuleName = "Renamed.Module.dll";
		vm.ModuleMvidText = newMvid.ToString();
		vm.ModuleRuntimeVersionText = "v4.0.30319";
		vm.ModuleCor20RuntimeVersionText = "0x00020005";
		vm.ModuleTablesHeaderVersionText = "0x0200";
		vm.ModuleHighEntropyVA = !vm.ModuleHighEntropyVA;
		vm.ModuleILOnly = true;
		vm.AddCustomAttribute();
		vm.CustomAttributes[0].ConstructorType = "System.ObsoleteAttribute";
		Assert.False(vm.HasError, vm.ErrorMessage);
		CapturePng(dialog, "metadata-parity-module-dialog");
		Assert.True(await dialog.SaveAsync(), vm.ErrorMessage);
		await WaitForDialogClose(s, dialog);
		Assert.Equal("Renamed.Module.dll", assembly.ModuleName);
		Assert.Equal(newMvid, assembly.Mvid);
		Assert.True(s.Vm.UndoMetadataEditCommand.CanExecute(null));
		s.Vm.UndoMetadataEditCommand.Execute(null);
		s.WaitJobs();
		Assert.NotEqual("Renamed.Module.dll", assembly.ModuleName);
		s.Vm.RedoMetadataEditCommand.Execute(null);
		s.WaitJobs();
		Assert.Equal("Renamed.Module.dll", assembly.ModuleName);
		var savedPath = Path.Combine(s.TempDir, "module.dll");
		Assert.True(await s.Vm.SaveAssemblyToPathAsync(assembly, savedPath));
		using var saved = ModuleDefMD.Load(savedPath);
		Assert.Equal("Renamed.Module.dll", saved.Name?.String);
		Assert.Equal(newMvid, saved.Mvid);
		Assert.Contains(saved.CustomAttributes, ca => ca.TypeFullName == "System.ObsoleteAttribute");
	}

	[AvaloniaFact]
	public async Task ResourceDialogs_CreateEditDelete_AndNamespaceCommands_Work()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");

		// Create embedded resource through dialog.
		var dialog = s.OpenDialog(() => s.Vm.CreateEmbeddedResourceCommand.Execute(null));
		Assert.True(dialog.ViewModel.IsResourceSection);
		dialog.ViewModel.ResourceName = "data.bin";
		dialog.ViewModel.ResourceDataHex = "01020304";
		Assert.False(dialog.ViewModel.HasError, dialog.ViewModel.ErrorMessage);
		CapturePng(dialog, "metadata-parity-resource-dialog");
		Assert.True(await dialog.SaveAsync(), dialog.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, dialog);
		var resNode = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "data.bin");
		Assert.NotNull(resNode);
		var res = Assert.IsAssignableFrom<EmbeddedResource>(resNode!.MetadataObject);
		Assert.Equal(new byte[] { 1, 2, 3, 4 }, res.CreateReader().ToArray());

		// Edit resource through Alt+Enter/dialog.
		s.SelectNode(resNode);
		var editDialog = s.OpenDialog(() => s.Vm.EditResourceCommand.Execute(null));
		Assert.Equal("data.bin", editDialog.ViewModel.ResourceName);
		Assert.Equal("01020304", editDialog.ViewModel.ResourceDataHex);
		editDialog.ViewModel.ResourceName = "data2.bin";
		editDialog.ViewModel.ResourceDataHex = "0506";
		Assert.False(editDialog.ViewModel.HasError, editDialog.ViewModel.ErrorMessage);
		Assert.True(await editDialog.SaveAsync(), editDialog.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, editDialog);
		Assert.Null(assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "data.bin"));
		var resNode2 = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "data2.bin");
		Assert.NotNull(resNode2);
		Assert.Equal(new byte[] { 5, 6 }, Assert.IsAssignableFrom<EmbeddedResource>(resNode2!.MetadataObject).CreateReader().ToArray());

		// Assembly-linked and file-linked create dialogs (validate + save).
		var alDialog = s.OpenDialog(() => s.Vm.CreateAssemblyLinkedResourceCommand.Execute(null));
		Assert.True(alDialog.ViewModel.IsResourceAssemblyLinked);
		Assert.False(alDialog.ViewModel.HasError, alDialog.ViewModel.ErrorMessage);
		Assert.True(await alDialog.SaveAsync(), alDialog.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, alDialog);
		Assert.NotNull(assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "asmlinked"));
		var flDialog = s.OpenDialog(() => s.Vm.CreateFileLinkedResourceCommand.Execute(null));
		Assert.True(flDialog.ViewModel.IsResourceLinked);
		Assert.False(flDialog.ViewModel.HasError, flDialog.ViewModel.ErrorMessage);
		Assert.True(await flDialog.SaveAsync(), flDialog.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, flDialog);
		var linkedNode = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "filelinked");
		Assert.NotNull(linkedNode);

		// Delete resource has no confirmation, is undoable.
		s.SelectNode(resNode2!);
		var confirms = s.Dialogs.ConfirmCalls.Count;
		s.Vm.DeleteResourceCommand.Execute(null);
		s.WaitJobs();
		Assert.Equal(confirms, s.Dialogs.ConfirmCalls.Count);
		Assert.Null(assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "data2.bin"));
		Assert.True(s.Vm.UndoMetadataEditCommand.CanExecute(null));
		s.Vm.UndoMetadataEditCommand.Execute(null);
		s.WaitJobs();
		Assert.NotNull(assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "data2.bin"));

		// Namespace rename dialog.
		var nsNode = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Namespace && n.FullName == "DnSpy.SampleLibrary");
		Assert.NotNull(nsNode);
		s.SelectNode(nsNode!);
		var nsDialog = s.OpenDialog(() => s.Vm.RenameNamespaceCommand.Execute(null));
		Assert.Equal(400, nsDialog.Width);
		Assert.True(nsDialog.ViewModel.IsNamespaceSection);
		Assert.Equal("DnSpy.SampleLibrary", nsDialog.ViewModel.Name);
		nsDialog.ViewModel.Name = "Renamed.Sample";
		Assert.False(nsDialog.ViewModel.HasError, nsDialog.ViewModel.ErrorMessage);
		CapturePng(nsDialog, "metadata-parity-namespace-dialog");
		Assert.True(await nsDialog.SaveAsync(), nsDialog.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, nsDialog);
		Assert.NotNull(assembly.FindTypeNode("Renamed.Sample.WorkItem"));
		Assert.Null(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem"));
		s.Vm.UndoMetadataEditCommand.Execute(null);
		s.WaitJobs();
		Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem"));

		// Create an unreferenced namespace and delete it through the command.
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var create = s.OpenDialog(() => s.Vm.CreateTypeCommand.Execute(null));
		create.ViewModel.Name = "Temporary";
		create.ViewModel.Namespace = "Delete.Me";
		Assert.True(await create.SaveAsync(), create.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, create);
		var delNsNode = assembly.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Namespace && n.FullName == "Delete.Me");
		s.SelectNode(delNsNode);
		s.Vm.DeleteNamespaceCommand.Execute(null);
		s.WaitJobs();
		Assert.Null(assembly.FindTypeNode("Delete.Me.Temporary"));
		Assert.Null(assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Namespace && n.FullName == "Delete.Me"));

		// Create File Resource command reads bytes from picked files.
		var payloadPath = Path.Combine(s.TempDir, "payload.bin");
		File.WriteAllBytes(payloadPath, new byte[] { 7, 8, 9, 10 });
		s.Dialogs.NextFiles = new[] { payloadPath };
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		s.Vm.CreateFileResourceCommand.Execute(null);
		for (var i = 0; i < 40 && assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "payload.bin") is null; i++)
		{
			s.WaitJobs();
			await Task.Delay(5);
		}
		var payloadNode = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "payload.bin");
		Assert.NotNull(payloadNode);
		Assert.Equal(new byte[] { 7, 8, 9, 10 }, Assert.IsAssignableFrom<EmbeddedResource>(payloadNode!.MetadataObject).CreateReader().ToArray());

		// Move Types to Empty Namespace command moves namespace types to the global namespace.
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var createMove = s.OpenDialog(() => s.Vm.CreateTypeCommand.Execute(null));
		createMove.ViewModel.Name = "Movable";
		createMove.ViewModel.Namespace = "Move.Me";
		Assert.True(await createMove.SaveAsync(), createMove.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, createMove);
		var moveNs = assembly.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Namespace && n.FullName == "Move.Me");
		s.SelectNode(moveNs);
		Assert.True(s.Vm.MoveNamespaceTypesToEmptyCommand.CanExecute(null));
		s.Vm.MoveNamespaceTypesToEmptyCommand.Execute(null);
		s.WaitJobs();
		Assert.NotNull(assembly.Module.Types.FirstOrDefault(t => t.DeclaringType is null && t.Namespace == "" && t.Name == "Movable"));
		Assert.Null(assembly.FindTypeNode("Move.Me.Movable"));
		s.Vm.UndoMetadataEditCommand.Execute(null);
		s.WaitJobs();
		Assert.NotNull(assembly.FindTypeNode("Move.Me.Movable"));
	}

	[AvaloniaFact]
	public async Task TypePicker_BuildsSignatures_WithArraysGenericsPointersByRefAndNestedTypes()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var boardNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var nestedCreate = new MetadataEditor().CreateType(assembly, new TypeDefOptions
		{
			Name = "NestedInner",
			Attributes = TypeAttributes.NestedPublic | TypeAttributes.AutoLayout | TypeAttributes.Class | TypeAttributes.AnsiClass,
			BaseType = "System.Object",
		}, boardNode.Token);
		Assert.True(nestedCreate.Success, nestedCreate.Error);
		var picker = new TypePickerViewModel(assembly.Module, "System.Object");
		Assert.Contains("DnSpy.SampleLibrary.TaskBoard", picker.FilteredTypes);
		Assert.Contains(picker.FilteredTypes, t => t.EndsWith("NestedInner", StringComparison.Ordinal));
		Assert.Contains("System.IDisposable", picker.FilteredTypes);
		picker.SearchText = "TaskBoard";
		Assert.Contains("DnSpy.SampleLibrary.TaskBoard", picker.FilteredTypes);
		Assert.DoesNotContain("System.IDisposable", picker.FilteredTypes);
		picker.SelectedType = "DnSpy.SampleLibrary.TaskBoard";
		Assert.Equal("DnSpy.SampleLibrary.TaskBoard", picker.BaseTypeText);
		Assert.Null(picker.ValidationError);
		var nestedName = picker.FilteredTypes.First(t => t.EndsWith("NestedInner", StringComparison.Ordinal));
		picker.BaseTypeText = nestedName;
		Assert.Null(picker.ValidationError);

		picker.BaseTypeText = "System.Collections.Generic.List";
		picker.GenericArgumentsText = "System.String";
		Assert.Equal("System.Collections.Generic.List<System.String>", picker.PreviewText);
		Assert.Null(picker.ValidationError);
		picker.ArraySuffixIndex = 1;
		Assert.Equal("System.Collections.Generic.List<System.String>[]", picker.PreviewText);
		picker.IsPointer = true;
		Assert.Equal("System.Collections.Generic.List<System.String>[]*", picker.PreviewText);
		picker.IsByRef = true;
		Assert.Equal("ref System.Collections.Generic.List<System.String>[]*", picker.PreviewText);
		Assert.Null(picker.ValidationError);
		picker.BaseTypeText = "System.Int32";
		picker.GenericArgumentsText = "";
		picker.ArraySuffixIndex = 2;
		picker.IsPointer = false;
		picker.IsByRef = false;
		Assert.Equal("System.Int32[,]", picker.PreviewText);
		Assert.Null(picker.ValidationError);
		picker.BaseTypeText = "not a type!!";
		Assert.NotNull(picker.ValidationError);
		Assert.False(picker.CanPick);
		var pickerDialog = new TypePickerDialog(assembly.Module, "System.Object");
		pickerDialog.Show();
		ForceRender(pickerDialog);
		CapturePng(pickerDialog, "metadata-parity-type-picker");
		pickerDialog.Close();
	}
	[AvaloniaFact]
	public async Task MethodParameter_FullMarshalEditor_AppliesRawBlobDescriptor()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var dialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		var vm = dialog.ViewModel;
		vm.Name = "ParityParamMarshal";
		vm.MethodStatic = true;
		vm.ReturnTypeText = "void";
		var row = new ParameterRowViewModel { Name = "p", Type = "int", HasFieldMarshal = true };
		row.Marshal.MarshalNativeTypeIndex = row.Marshal.MarshalNativeTypeItems.ToList().IndexOf("FixedArray");
		row.Marshal.MarshalSizeText = "4";
		row.Marshal.MarshalElementTypeIndex = row.Marshal.MarshalElementTypeItems.ToList().IndexOf("I4");
		Assert.Equal("FixedArray", row.Marshal.MarshalSelectedNativeType);
		Assert.Equal("FixedArray", row.MarshalNativeTypeText);
		row.CustomAttributes.Add(new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" });
		vm.Parameters.Add(row);
		Assert.False(vm.HasError, vm.ErrorMessage);
		Assert.True(await dialog.SaveAsync(), vm.ErrorMessage);
		await WaitForDialogClose(s, dialog);
		var board = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var createdNode = board.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "ParityParamMarshal");
		var method = Assert.IsAssignableFrom<MethodDef>(createdNode.MetadataObject);
		var param = method.ParamDefs.First(d => d.Sequence == 1);
		Assert.True(param.HasFieldMarshal);
		var fixedArray = Assert.IsType<FixedArrayMarshalType>(param.MarshalType);
		Assert.Equal(4, fixedArray.Size);
		Assert.Equal(NativeType.I4, fixedArray.ElementType);
		Assert.Single(param.CustomAttributes);
	}

	[AvaloniaFact]
	public async Task MetadataEditorViewModel_TargetsAdditionalNetModule()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var editor = new MetadataEditor();
		var add = editor.AddNewNetModuleToAssembly(assembly, "UiExtra.netmodule", Guid.NewGuid());
		Assert.True(add.Success, add.Error);
		var extra = assembly.Modules[1];
		var created = editor.CreateType(assembly, extra, new TypeDefOptions { Namespace = "UiExtra", Name = "Target", BaseType = "System.Object" });
		Assert.True(created.Success, created.Error);
		var vm = MetadataEditorViewModel.ForEditType(assembly, created.Token!.Value, extra);
		Assert.Equal("UiExtra", vm.Namespace);
		Assert.Equal("Target", vm.Name);
		vm.Name = "Renamed";
		Assert.False(vm.HasError, vm.ErrorMessage);
		var result = vm.Apply(editor);
		Assert.True(result.Success, result.Error);
		Assert.Contains(assembly.Modules[1].GetTypes(), t => t.FullName == "UiExtra.Renamed");
		Assert.DoesNotContain(assembly.Modules[0].GetTypes(), t => t.FullName == "UiExtra.Renamed");
	}

	[AvaloniaFact]
	public async Task P1_SignatureCreatorAndEditorDialogs_AcceptFullGrammarAndRender()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		var board = assembly.Module.GetTypes().First(t => t.Name == "TaskBoard");
		var classify = board.Methods.First(m => m.Name == "Classify");

		var typeDlg = new TypeSigCreatorDialog(assembly, "int[0:2, -1:3]", ownerType: board, ownerMethod: classify, title: "Edit Type");
		try
		{
			typeDlg.Show(s.Window);
			ForceRender(typeDlg);
			Assert.NotNull(typeDlg.ViewModel.TypeSig);
			Assert.IsType<ArraySig>(typeDlg.ViewModel.TypeSig);
			typeDlg.ViewModel.Clear();
			Assert.False(typeDlg.ViewModel.CanAddNonLeafTypeSig);
			typeDlg.ViewModel.LeafTypeText = "System.String";
			Assert.True(typeDlg.ViewModel.AddTypeDefOrRef());
			typeDlg.ViewModel.ArrayRankText = "2";
			typeDlg.ViewModel.ArraySizesText = "2, 3";
			typeDlg.ViewModel.ArrayLowerBoundsText = "0, -1";
			typeDlg.ViewModel.AddArray();
			Assert.Equal("string[0:2,-1:3]", TypeNameFormatter.FormatEditable(typeDlg.ViewModel.TypeSig!));
			typeDlg.ViewModel.TypeText = "fnptr[StdCall, Generic=2, HasThis, ExplicitThis, Sentinel=1](void, int, string, long)";
			Assert.True(typeDlg.ViewModel.TryCommitText(), typeDlg.ViewModel.ErrorMessage);
			Assert.IsType<FnPtrSig>(typeDlg.ViewModel.TypeSig);
			typeDlg.ViewModel.TypeText = "delegate* unmanaged[Cdecl]<int, void>";
			Assert.True(typeDlg.ViewModel.TryCommitText(), typeDlg.ViewModel.ErrorMessage);
			CapturePng(typeDlg, "p1-typesig-creator-dialog");
			Assert.True(typeDlg.TryAccept());
			Assert.Equal("delegate* unmanaged[Cdecl]<int, void>", typeDlg.Result);
		}
		finally
		{
			if (typeDlg.IsVisible) typeDlg.Close();
			Dispatcher.UIThread.RunJobs();
		}

		var methodDlg = new MethodSigCreatorDialog(assembly, title: "Create Function Pointer");
		try
		{
			methodDlg.Show(s.Window);
			ForceRender(methodDlg);
			var mvm = methodDlg.ViewModel;
			mvm.CallingConventionIndex = mvm.CallingConventionItems.ToList().IndexOf("StdCall");
			mvm.IsGeneric = true;
			mvm.GenericParameterCountText = "2";
			mvm.HasThis = true;
			mvm.ExplicitThis = true;
			mvm.ReturnTypeText = "int";
			mvm.AddParameter();
			mvm.Parameters[0].Type = "string";
			mvm.AddSentinelParameter();
			mvm.SentinelParameters[0].Type = "long";
			CapturePng(methodDlg, "p1-methodsig-creator-dialog");
			Assert.True(methodDlg.TryAccept(), mvm.ErrorMessage);
			Assert.NotNull(methodDlg.Result);
			Assert.Equal(CallingConvention.StdCall | CallingConvention.Generic | CallingConvention.HasThis | CallingConvention.ExplicitThis, methodDlg.Result!.CallingConvention);
			Assert.Equal(2u, methodDlg.Result.GenParamCount);
			Assert.Single(methodDlg.Result.Params);
			Assert.Single(methodDlg.Result.ParamsAfterSentinel!);
		}
		finally
		{
			if (methodDlg.IsVisible) methodDlg.Close();
			Dispatcher.UIThread.RunJobs();
		}

		var memberDlg = new MemberRefEditorDialog(assembly, new MemberRefEditOptions { ParentType = "System.Object", Name = "NewField", IsField = true, FieldType = "int[]" });
		try
		{
			memberDlg.Show(s.Window);
			ForceRender(memberDlg);
			Assert.True(memberDlg.TryAccept(), memberDlg.ViewModel.ErrorMessage);
			Assert.NotNull(memberDlg.Result);
			Assert.True(memberDlg.Result!.IsField);
			Assert.Equal("int[]", memberDlg.Result.FieldType);
		}
		finally
		{
			if (memberDlg.IsVisible) memberDlg.Close();
			Dispatcher.UIThread.RunJobs();
		}

		var specDlg = new MethodSpecEditorDialog(assembly, new MethodSpecEditOptions { MethodToken = (uint)classify.MDToken.Raw });
		try
		{
			specDlg.Show(s.Window);
			ForceRender(specDlg);
			specDlg.ViewModel.AddGenericArgument();
			specDlg.ViewModel.GenericArguments[0].Type = "string";
			Assert.True(specDlg.TryAccept());
			Assert.NotNull(specDlg.Result);
			Assert.Equal(new[] { "string" }, specDlg.Result!.GenericArguments);
		}
		finally
		{
			if (specDlg.IsVisible) specDlg.Close();
			Dispatcher.UIThread.RunJobs();
		}

		var typeSpecDlg = new TypeSpecEditorDialog(assembly, new TypeSpecEditOptions { Signature = "int[0:2]" });
		try
		{
			typeSpecDlg.Show(s.Window);
			ForceRender(typeSpecDlg);
			Assert.True(typeSpecDlg.TryAccept(), typeSpecDlg.ViewModel.ErrorMessage);
			Assert.Equal("int[0:2]", typeSpecDlg.Result!.Signature);
		}
		finally
		{
			if (typeSpecDlg.IsVisible) typeSpecDlg.Close();
			Dispatcher.UIThread.RunJobs();
		}
	}

	[AvaloniaFact]
	public async Task P1_MethodDialog_GenericFlags_ParameterAndGenericMoves_InlineAttributes_Apply()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var dialog = s.OpenDialog(() => s.Vm.CreateMethodCommand.Execute(null));
		var vm = dialog.ViewModel;
		vm.Name = "P1Generics";
		vm.MethodStatic = true;
		vm.ReturnTypeText = "void";
		vm.MethodGenericFlag = true;
		vm.MethodGenericParameterCountText = "2";
		vm.AddGenericParam();
		vm.AddGenericParam();
		vm.GenericParameters[0].Name = "TFirst";
		vm.GenericParameters[1].Name = "TSecond";
		vm.MoveGenericParamUp(vm.GenericParameters[1]);
		Assert.Equal("TSecond", vm.GenericParameters[0].Name);
		vm.MoveGenericParamDown(vm.GenericParameters[0]);
		Assert.Equal("TFirst", vm.GenericParameters[0].Name);

		vm.AddParameter();
		vm.AddParameter();
		vm.Parameters[0].Name = "first";
		vm.Parameters[0].Type = "string";
		vm.Parameters[1].Name = "second";
		vm.Parameters[1].Type = "int";
		vm.MoveParameterUp(vm.Parameters[1]);
		Assert.Equal("second", vm.Parameters[0].Name);
		vm.MoveParameterDown(vm.Parameters[0]);
		Assert.Equal("first", vm.Parameters[0].Name);

		var p0 = vm.Parameters[0];
		var obsolete = new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" };
		vm.ApplyCustomAttributeConstructor(obsolete, "System.ObsoleteAttribute", new[] { "System.String" });
		Assert.Single(obsolete.ConstructorArguments);
		Assert.Equal("System.String", obsolete.ConstructorArguments[0].Type);
		obsolete.ConstructorArguments[0].Value = "param-note";
		obsolete.AddNamedArgument();
		obsolete.NamedArguments[0].Name = "DiagnosticId";
		obsolete.NamedArguments[0].Type = "System.String";
		obsolete.NamedArguments[0].Value = "DN1";
		p0.CustomAttributes.Add(obsolete);
		var raw = new CustomAttributeRowViewModel { ConstructorType = "System.Runtime.CompilerServices.CompilerGeneratedAttribute", IsRawData = true, RawDataHex = "01000000" };
		p0.CustomAttributes.Add(raw);

		var g0 = vm.GenericParameters[0];
		var gpAttr = new CustomAttributeRowViewModel { ConstructorType = "System.ObsoleteAttribute" };
		vm.ApplyCustomAttributeConstructor(gpAttr, "System.ObsoleteAttribute", new[] { "System.String" });
		gpAttr.ConstructorArguments[0].Value = "generic-note";
		g0.CustomAttributes.Add(gpAttr);

		vm.MethodGenericParameterCountText = "bad";
		vm.RevalidateNow();
		Assert.True(vm.HasError);
		Assert.Contains("generic parameter count", vm.ErrorMessage!, StringComparison.OrdinalIgnoreCase);
		vm.MethodGenericParameterCountText = "2";
		vm.RevalidateNow();
		Assert.False(vm.HasError, vm.ErrorMessage);
		CapturePng(dialog, "p1-metadata-method-generics-inline-attributes");
		Assert.True(await dialog.SaveAsync(), vm.ErrorMessage);
		await WaitForDialogClose(s, dialog);

		var method = assembly.Module.GetTypes().First(t => t.Name == "TaskBoard").Methods.First(m => m.Name == "P1Generics");
		Assert.NotNull(method.MethodSig);
		Assert.True((method.MethodSig!.CallingConvention & CallingConvention.Generic) != 0);
		Assert.Equal(2u, method.MethodSig.GenParamCount);
		Assert.Equal(new[] { "first", "second" }, method.ParamDefs.Where(p => p.Sequence > 0).OrderBy(p => p.Sequence).Select(p => p.Name?.String).ToArray());
		var s0 = method.ParamDefs.First(p => p.Name == "first");
		Assert.Equal(2, s0.CustomAttributes.Count);
		var savedObsolete = s0.CustomAttributes.First(ca => ca.TypeFullName == "System.ObsoleteAttribute");
		Assert.NotNull(savedObsolete.Constructor);
		Assert.Equal("param-note", savedObsolete.ConstructorArguments[0].Value?.ToString());
		Assert.Contains(savedObsolete.NamedArguments, na => na.Name == "DiagnosticId" && na.Argument.Value?.ToString() == "DN1");
		var savedRaw = s0.CustomAttributes.First(ca => ca.TypeFullName != "System.ObsoleteAttribute");
		Assert.Equal("System.Runtime.CompilerServices.CompilerGeneratedAttribute", savedRaw.TypeFullName);
		Assert.Empty(savedRaw.ConstructorArguments);
		Assert.Contains(method.GenericParameters, gp => gp.Name == "TFirst" && gp.CustomAttributes.Any(ca => ca.TypeFullName == "System.ObsoleteAttribute"));
	}

	[AvaloniaFact]
	public async Task P1_ResourceAssemblyPicker_NetModuleOptions_AndWorkspaceOverrides()
	{
		using var s = new Session();
		var assembly = await s.LoadSampleAsync();

		// Assembly-linked resource populates fields from a loaded workspace assembly.
		s.SelectType("DnSpy.SampleLibrary.TaskBoard");
		var resDialog = s.OpenDialog(() => s.Vm.CreateAssemblyLinkedResourceCommand.Execute(null));
		Assert.True(resDialog.ViewModel.IsResourceAssemblyLinked);
		resDialog.ViewModel.ResourceName = "linkedByPicker";
		resDialog.ViewModel.SelectResourceAssembly(assembly);
		Assert.Equal("DnSpy.SampleLibrary", resDialog.ViewModel.ResourceAssemblyName);
		Assert.Equal(assembly.Assembly!.Version!.ToString(), resDialog.ViewModel.ResourceAssemblyVersionText);
		Assert.Equal("", resDialog.ViewModel.ResourceAssemblyCulture);
		Assert.False(resDialog.ViewModel.HasError, resDialog.ViewModel.ErrorMessage);
		Assert.True(await resDialog.SaveAsync(), resDialog.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, resDialog);
		var linkedNode = assembly.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Resource && n.Name == "linkedByPicker");
		Assert.NotNull(linkedNode);
		var linked = Assert.IsAssignableFrom<AssemblyLinkedResource>(linkedNode!.MetadataObject);
		Assert.Equal("DnSpy.SampleLibrary", linked.Assembly!.Name);

		// Add New NetModule options dialog: validation and custom CLR version.
		s.Vm.AddNewNetModuleToAssemblyCommand.Execute(null);
		s.WaitJobs();
		var netDlg = s.Window.ActiveNetModuleOptionsDialog;
		Assert.NotNull(netDlg);
		try
		{
			netDlg!.NameText = "";
			Assert.False(netDlg.CanCreate);
			Assert.Contains("empty", netDlg.ValidationError!, StringComparison.OrdinalIgnoreCase);
			netDlg.NameText = "P1Extra.netmodule";
			netDlg.MvidText = "not-a-guid";
			Assert.False(netDlg.CanCreate);
			var mvid = Guid.NewGuid();
			netDlg.MvidText = mvid.ToString();
			netDlg.ClrVersionIndex = 2;
			Assert.Equal(ClrVersion.CLR20, netDlg.ClrVersion);
			Assert.True(netDlg.CanCreate, netDlg.ValidationError);
			CapturePng(netDlg, "p1-netmodule-options-dialog");
			Assert.True(await netDlg.CreateAsync(), netDlg.ValidationError);
			Assert.True(netDlg.Created);
			Assert.Equal(2, assembly.Modules.Count);
			var added = assembly.Modules[1];
			Assert.Equal("P1Extra.netmodule", added.Name?.String);
			Assert.Equal(mvid, added.Mvid);
			Assert.Equal("v2.0.50727", added.RuntimeVersion);
		}
		finally
		{
			if (netDlg.IsVisible) netDlg.Close();
			Dispatcher.UIThread.RunJobs();
		}
		// Duplicate netmodule name is rejected by the options dialog.
		var dupDlg = new NetModuleOptionsDialog(s.Vm, assembly);
		try
		{
			dupDlg.NameText = "P1Extra.netmodule";
			dupDlg.MvidText = Guid.NewGuid().ToString();
			Assert.False(dupDlg.CanCreate);
			Assert.Contains("already exists", dupDlg.ValidationError!, StringComparison.OrdinalIgnoreCase);
		}
		finally
		{
			if (dupDlg.IsVisible) dupDlg.Close();
			Dispatcher.UIThread.RunJobs();
		}

		// Imported external override target from another loaded workspace assembly.
		var other = s.Vm.Workspace.CreateAssembly("P1External", Path.Combine(s.TempDir, "P1External.dll"));
		var extType = new MetadataEditor().CreateType(other, new TypeDefOptions { Namespace = "External", Name = "Api", BaseType = "System.Object" });
		Assert.True(extType.Success, extType.Error);
		Assert.True(new MetadataEditor().CreateMethod(other, extType.Token!.Value, new MethodDefOptions
		{
			Name = "ExternalTarget",
			Attributes = MethodAttributes.Public | MethodAttributes.Virtual | MethodAttributes.HideBySig,
			ReturnType = "void",
		}).Success);
		var boardNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		s.SelectNode(boardNode);
		var methodNode = boardNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
		s.SelectNode(methodNode);
		var editDialog = s.OpenDialog(() => s.Vm.EditMethodMetadataCommand.Execute(null));
		editDialog.ViewModel.AddMethodOverride();
		var externalChoice = editDialog.ViewModel.DeclarationChoices.FirstOrDefault(c => c.IsExternal && c.MemberName == "ExternalTarget");
		Assert.NotNull(externalChoice);
		Assert.Equal("P1External", externalChoice!.ParentAssemblyName);
		Assert.Equal("External.Api", externalChoice.ParentType);
		editDialog.ViewModel.MethodOverrides[0].Declaration = externalChoice;
		editDialog.ViewModel.RevalidateNow();
		Assert.False(editDialog.ViewModel.HasError, editDialog.ViewModel.ErrorMessage);
		Assert.True(await editDialog.SaveAsync(), editDialog.ViewModel.ErrorMessage);
		await WaitForDialogClose(s, editDialog);
		var updated = assembly.Module.GetTypes().First(t => t.Name == "TaskBoard").Methods.First(m => m.Name == "Classify");
		Assert.Contains(updated.Overrides, ov => ov.MethodDeclaration.Name == "ExternalTarget" && ov.MethodDeclaration.DeclaringType?.FullName == "External.Api");
	}

}
