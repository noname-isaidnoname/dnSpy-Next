using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class CreateAssemblyAppTests
{
	private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 6000)
	{
		var deadline = Environment.TickCount64 + timeoutMs;
		while (!condition())
		{
			if (Environment.TickCount64 > deadline)
				Assert.Fail(message);
			await Task.Delay(5);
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
		var artifactDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");
		Directory.CreateDirectory(artifactDirectory);
		var path = Path.Combine(artifactDirectory, name + ".png");
		frame!.Save(path, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
		var bytes = File.ReadAllBytes(path);
		Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
		return bytes;
	}

	private static async Task WaitReadyAsync(EditCodeWindow window, int timeoutMs = 30000)
	{
		var completed = await Task.WhenAny(window.InitializationTask, Task.Delay(timeoutMs));
		Assert.True(ReferenceEquals(completed, window.InitializationTask), "EditCodeWindow initialization timed out.");
		await window.InitializationTask;
		ForceRender(window);
	}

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
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-create-profile-" + Guid.NewGuid().ToString("N"));
			TempDir = Path.Combine(Path.GetTempPath(), "dnspy-next-create-files-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(TempDir);
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow { DataContext = Vm, Width = 1360, Height = 860 };
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, recursive: true); } catch { }
			try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true); } catch { }
		}
	}

	private static string HeaderText(object? header) => (header?.ToString() ?? "").Replace("_", "");

	[AvaloniaFact]
	public async Task CreateAssemblyCommand_OpensDialogValidatesCreates_AddsClass_SavesAsAndReopens()
	{
		using var session = new Session();
		var vm = session.Vm;

		var fileMenu = session.Window.GetVisualDescendants().OfType<Menu>().First().Items.OfType<MenuItem>()
			.First(i => HeaderText(i.Header) == "File");
		var headers = fileMenu.Items.OfType<MenuItem>().Select(i => HeaderText(i.Header)).ToList();
		Assert.Contains("Create Assembly…", headers);
		Assert.Contains("Create NetModule…", headers);

		Assert.True(vm.CreateAssemblyCommand.CanExecute(null));
		vm.CreateAssemblyCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var dialog = session.Window.ActiveCreateAssemblyDialog;
		Assert.NotNull(dialog);
		Assert.True(dialog!.IsVisible);
		Assert.Equal("Create Assembly", dialog.Title);
		Assert.Equal("Assembly", dialog.KindName);
		Assert.Equal(".dll", dialog.FileExtension);
		Assert.Equal("NewAssembly", dialog.NameText);
		Assert.Equal(Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "NewAssembly.dll")), dialog.PathText);
		Assert.True(dialog.CanCreate);
		Assert.Null(dialog.ValidationError);
		CapturePng(dialog, "create-assembly-dialog");

		// Executing the command again activates the existing dialog instead of opening a second.
		vm.CreateAssemblyCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		Assert.Same(dialog, session.Window.ActiveCreateAssemblyDialog);

		// Live validation and default path tracking.
		dialog.NameText = "Bad/Name";
		Assert.False(dialog.CanCreate);
		Assert.False(dialog.Validate());
		Assert.NotNull(dialog.ValidationError);
		Assert.Contains("simple file name", dialog.ValidationError!, StringComparison.OrdinalIgnoreCase);
		Assert.EndsWith("Bad/Name.dll", dialog.PathText, StringComparison.Ordinal);

		var name = "AppCreated" + Guid.NewGuid().ToString("N")[..6];
		dialog.NameText = name;
		Assert.Equal(Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), name + ".dll")), dialog.PathText);

		dialog.PathText = session.TempDir;
		Assert.False(dialog.CanCreate);
		Assert.Contains("directory", dialog.ValidationError!, StringComparison.OrdinalIgnoreCase);

		var createdPath = Path.Combine(session.TempDir, name + ".dll");
		dialog.PathText = createdPath;
		// Editing the path stops the automatic name → path sync.
		dialog.NameText = name + "Renamed";
		Assert.Equal(createdPath, dialog.PathText);
		dialog.NameText = name;
		Assert.True(dialog.CanCreate);
		Assert.Null(dialog.ValidationError);

		Assert.True(await dialog.CreateAsync());
		Assert.True(dialog.Created);
		Assert.Same(dialog.Result, vm.Workspace.Assemblies.Single());
		Dispatcher.UIThread.RunJobs();
		Assert.Null(session.Window.ActiveCreateAssemblyDialog);

		var assembly = vm.Workspace.Assemblies.Single();
		Assert.Equal(name, assembly.Name);
		Assert.Equal(Path.GetFullPath(createdPath), assembly.Path);
		Assert.NotNull(assembly.Assembly);
		Assert.Equal(ModuleKind.Dll, assembly.ModuleKind);
		Assert.True(assembly.IsDirty);
		Assert.True(assembly.HasInMemoryEdits);
		Assert.False(File.Exists(assembly.Path));
		Assert.Same(assembly, vm.CurrentAssembly);
		Assert.Same(assembly, vm.Explorer.SelectedNode!.Node.Assembly);
		Assert.True(vm.Explorer.Roots[0].IsExpanded);
		var moduleNode = vm.Explorer.Roots[0].Children[0];
		Assert.False(moduleNode.IsPlaceholder);
		Assert.True(moduleNode.IsExpanded);
		Assert.Contains(moduleNode.Children, c => c.Node.Kind == AssemblyNodeKind.Namespace && c.Node.Name == "{ }");
		Assert.Contains(assembly.FileName, vm.WindowTitle, StringComparison.Ordinal);
		Assert.True(vm.HasModifiedDocumentsOrAssemblies);
		Assert.True(vm.SaveAssemblyAsCommand.CanExecute(null));
		Assert.True(vm.SaveModuleCommand.CanExecute(null));
		Assert.True(vm.SaveAllCommand.CanExecute(null));
		Assert.Contains(vm.Output.Entries, e => e.Level == OutputLevel.Success && e.Message.Contains(name, StringComparison.Ordinal));

		// Reloading an unsaved in-memory assembly must not destroy it.
		Assert.False(await vm.ReloadAssemblyAsync(assembly));
		Assert.Same(assembly, vm.Workspace.Assemblies.Single());
		Assert.Contains("in memory", vm.StatusMessage, StringComparison.OrdinalIgnoreCase);

		// Add Class (C#) works on the newly created empty assembly.
		var editWindow = new EditCodeWindow(vm, assembly, "CreatedNs", "CreatedType");
		editWindow.Show(session.Window);
		await WaitReadyAsync(editWindow);
		try
		{
			editWindow.CodeText =
				"namespace CreatedNs\n" +
				"{\n" +
				"    public class CreatedType\n" +
				"    {\n" +
				"        public int Value => 42;\n" +
				"    }\n" +
				"}\n";
			var applied = await editWindow.CompileAsync();
			Assert.True(applied, string.Join(" | ", editWindow.ViewModel.AllDiagnostics.Select(d => d.CopyLine)));
			ForceRender(session.Window);
			Assert.NotNull(assembly.FindTypeNode("CreatedNs.CreatedType"));
			Assert.True(assembly.IsDirty);
		}
		finally
		{
			if (editWindow.IsVisible)
				editWindow.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}

		var typeNode = assembly.FindTypeNode("CreatedNs.CreatedType");
		Assert.NotNull(typeNode);
		var decompiled = vm.Workspace.Decompiler.Decompile(assembly, typeNode!.Token, DecompilerLanguage.CSharp);
		Assert.Null(decompiled.Error);
		Assert.Contains("class CreatedType", decompiled.Text);
		Assert.Contains("Value", decompiled.Text);

		// Save Assembly As through the real dialog command writes a reloadable assembly.
		var savedPath = Path.Combine(session.TempDir, name + "-saved.dll");
		vm.SaveAssemblyAsCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var saveDialog = session.Window.ActiveSaveAssemblyDialog;
		Assert.NotNull(saveDialog);
		saveDialog!.SetTargetPath(savedPath);
		Assert.True(await saveDialog.SaveAsync());
		Dispatcher.UIThread.RunJobs();
		Assert.True(File.Exists(savedPath));
		Assert.False(assembly.IsDirty);

		vm.CloseAssembly(assembly);
		Assert.Empty(vm.Workspace.Assemblies);
		Assert.True(await vm.OpenAssemblyAsync(savedPath, showErrors: false));
		var reopened = vm.Workspace.Assemblies.Single();
		Assert.Equal(name, reopened.Name);
		Assert.NotNull(reopened.Assembly);
		var reopenedType = reopened.FindTypeNode("CreatedNs.CreatedType");
		Assert.NotNull(reopenedType);
		var reopenedCode = vm.Workspace.Decompiler.Decompile(reopened, reopenedType!.Token, DecompilerLanguage.CSharp);
		Assert.Null(reopenedCode.Error);
		Assert.Contains("Value", reopenedCode.Text);
	}

	[AvaloniaFact]
	public async Task CreateNetModuleCommand_CreatesNetModule_AddsClass_SavesViaSaveModuleDialogAndReopens()
	{
		using var session = new Session();
		var vm = session.Vm;

		Assert.True(vm.CreateNetModuleCommand.CanExecute(null));
		vm.CreateNetModuleCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var dialog = session.Window.ActiveCreateAssemblyDialog;
		Assert.NotNull(dialog);
		Assert.Equal("Create NetModule", dialog!.Title);
		Assert.Equal("NetModule", dialog.KindName);
		Assert.Equal(".netmodule", dialog.FileExtension);
		Assert.True(dialog.IsNetModule);
		Assert.Equal("NewModule", dialog.NameText);
		Assert.Equal(Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), "NewModule.netmodule")), dialog.PathText);
		ForceRender(dialog);

		var name = "AppModule" + Guid.NewGuid().ToString("N")[..6];
		dialog.NameText = name;
		Assert.Equal(Path.GetFullPath(Path.Combine(Directory.GetCurrentDirectory(), name + ".netmodule")), dialog.PathText);
		var createdPath = Path.Combine(session.TempDir, name + ".netmodule");
		dialog.PathText = createdPath;
		Assert.True(dialog.CanCreate, dialog.ValidationError);
		Assert.True(await dialog.CreateAsync());
		Dispatcher.UIThread.RunJobs();
		Assert.Null(session.Window.ActiveCreateAssemblyDialog);

		var module = vm.Workspace.Assemblies.Single();
		Assert.Equal(name, module.Name);
		Assert.Equal(name, module.ModuleName);
		Assert.Equal(Path.GetFullPath(createdPath), module.Path);
		Assert.Null(module.Module.Assembly);
		Assert.Null(module.Assembly);
		Assert.True(module.IsNetModule);
		Assert.Equal(ModuleKind.NetModule, module.ModuleKind);
		Assert.Equal(".netmodule", module.DefaultFileExtension);
		Assert.True(module.IsDirty);
		Assert.True(module.HasInMemoryEdits);
		Assert.Same(module, vm.CurrentAssembly);
		Assert.Same(module, vm.Explorer.SelectedNode!.Node.Assembly);
		Assert.True(vm.Explorer.Roots[0].IsExpanded);
		Assert.False(vm.Explorer.Roots[0].Children[0].IsPlaceholder);
		Assert.True(vm.Explorer.Roots[0].Children[0].IsExpanded);

		// Add Class (C#) works on a netmodule too.
		var editWindow = new EditCodeWindow(vm, module, "ModNs", "ModType");
		editWindow.Show(session.Window);
		await WaitReadyAsync(editWindow);
		try
		{
			editWindow.CodeText =
				"namespace ModNs\n" +
				"{\n" +
				"    public class ModType\n" +
				"    {\n" +
				"        public string Label => \"module\";\n" +
				"    }\n" +
				"}\n";
			var applied = await editWindow.CompileAsync();
			Assert.True(applied, string.Join(" | ", editWindow.ViewModel.AllDiagnostics.Select(d => d.CopyLine)));
			ForceRender(session.Window);
			Assert.NotNull(module.FindTypeNode("ModNs.ModType"));
		}
		finally
		{
			if (editWindow.IsVisible)
				editWindow.CloseWindow();
			Dispatcher.UIThread.RunJobs();
		}

		// Save Module through the real dialog command preserves ModuleKind.NetModule and no AssemblyDef.
		var savedPath = Path.Combine(session.TempDir, name + "-saved.netmodule");
		vm.SaveModuleCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var saveDialog = session.Window.ActiveSaveModuleDialog;
		Assert.NotNull(saveDialog);
		Assert.Equal(ModuleKind.NetModule, saveDialog!.ViewModel!.ModuleKind);
		Assert.Equal("netmodule", saveDialog.ViewModel.Extension);
		Assert.True(await saveDialog.SaveAsync(savedPath));
		Dispatcher.UIThread.RunJobs();
		Assert.True(File.Exists(savedPath));
		Assert.False(module.IsDirty);
		using (var savedModule = ModuleDefMD.Load(savedPath))
		{
			Assert.Null(savedModule.Assembly);
			Assert.Equal(ModuleKind.NetModule, savedModule.Kind);
			Assert.Contains(savedModule.Types, t => t.Namespace == "ModNs" && t.Name == "ModType");
		}

		vm.CloseAssembly(module);
		Assert.Empty(vm.Workspace.Assemblies);
		Assert.True(await vm.OpenAssemblyAsync(savedPath, showErrors: false));
		var reopened = vm.Workspace.Assemblies.Single();
		Assert.Equal(name, reopened.Name);
		Assert.Null(reopened.Assembly);
		Assert.Equal(ModuleKind.NetModule, reopened.ModuleKind);
		var reopenedType = reopened.FindTypeNode("ModNs.ModType");
		Assert.NotNull(reopenedType);
		var reopenedCode = vm.Workspace.Decompiler.Decompile(reopened, reopenedType!.Token, DecompilerLanguage.CSharp);
		Assert.Null(reopenedCode.Error);
		Assert.Contains("class ModType", reopenedCode.Text);
		Assert.Contains("Label", reopenedCode.Text);
	}

	[AvaloniaFact]
	public async Task CreateAssembly_SaveAll_WritesVirtualPath_AndReopens()
	{
		using var session = new Session();
		var vm = session.Vm;
		var path = Path.Combine(session.TempDir, "SaveAllCreated.dll");
		var assembly = await vm.CreateAssemblyAsync("SaveAllCreated", path);
		Assert.NotNull(assembly);
		Dispatcher.UIThread.RunJobs();
		var created = new MetadataEditor().CreateType(assembly!, new TypeDefOptions { Namespace = "Saved", Name = "ByAll" });
		Assert.True(created.Success, created.Error);
		Assert.True(assembly!.IsDirty);
		Assert.True(vm.SaveAllCommand.CanExecute(null));
		vm.SaveAllCommand.Execute(null);
		await WaitUntilAsync(() => session.Window.ActiveSaveModuleDialog is not null, "SaveAll did not open the Save Module dialog.");
		var saveModuleDialog = session.Window.ActiveSaveModuleDialog!;
		Assert.Equal(path, saveModuleDialog.ViewModel!.FileName);
		Assert.True(await saveModuleDialog.SaveAsync());
		await WaitUntilAsync(() => File.Exists(path) && !assembly.IsDirty, "SaveAll did not write the created assembly.");
		Assert.False(assembly.HasInMemoryEdits);
		Assert.False(vm.HasModifiedDocumentsOrAssemblies);

		vm.CloseAssembly(assembly);
		Assert.Empty(vm.Workspace.Assemblies);
		Assert.True(await vm.OpenAssemblyAsync(path, showErrors: false));
		var reopened = vm.Workspace.Assemblies.Single();
		Assert.Equal("SaveAllCreated", reopened.Name);
		Assert.NotNull(reopened.FindTypeNode("Saved.ByAll"));
	}

	[AvaloniaFact]
	public async Task CreateAssemblyDialog_RejectsDuplicateLoadedPath_AndCancelLeavesWorkspaceUnchanged()
	{
		using var session = new Session();
		var vm = session.Vm;
		var existingPath = Path.Combine(session.TempDir, "Existing.dll");
		var existing = await vm.CreateAssemblyAsync("Existing", existingPath);
		Assert.NotNull(existing);
		Dispatcher.UIThread.RunJobs();

		vm.CreateAssemblyCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var dialog = session.Window.ActiveCreateAssemblyDialog;
		Assert.NotNull(dialog);
		dialog!.NameText = "ExistingCopy";
		dialog.PathText = existingPath;
		Assert.False(dialog.CanCreate);
		Assert.Contains("already loaded", dialog.ValidationError!, StringComparison.OrdinalIgnoreCase);
		Assert.False(await dialog.CreateAsync());
		Assert.True(dialog.IsVisible);

		dialog.Close(false);
		Dispatcher.UIThread.RunJobs();
		Assert.Null(session.Window.ActiveCreateAssemblyDialog);
		Assert.Single(vm.Workspace.Assemblies);
		Assert.Same(existing, vm.Workspace.Assemblies.Single());
	}

	[AvaloniaFact]
	public async Task CreateCommands_HeadlessPromptFallback_UsesNameAndPath()
	{
		using var session = new Session();
		var vm = session.Vm;
		// Detach the shell dialog host so the prompt fallback path is exercised.
		session.Window.DataContext = null;
		Dispatcher.UIThread.RunJobs();
		var name = "PromptCreated" + Guid.NewGuid().ToString("N")[..6];
		var path = Path.Combine(session.TempDir, name + ".dll");
		session.Dialogs.PromptResponses.Enqueue(name);
		session.Dialogs.PromptResponses.Enqueue(path);
		vm.CreateAssemblyCommand.Execute(null);
		await WaitUntilAsync(() => vm.Workspace.Assemblies.Count == 1 && vm.Explorer.SelectedNode is not null,
			"CreateAssemblyCommand prompt fallback did not create an assembly.");
		var assembly = vm.Workspace.Assemblies.Single();
		Assert.Equal(name, assembly.Name);
		Assert.Equal(Path.GetFullPath(path), assembly.Path);
		Assert.True(assembly.IsDirty);

		// Cancelling the name prompt leaves the workspace unchanged.
		session.Dialogs.PromptResponses.Enqueue(null);
		vm.CreateNetModuleCommand.Execute(null);
		await WaitUntilAsync(() => vm.StatusMessage.Contains("cancelled", StringComparison.OrdinalIgnoreCase),
			"CreateNetModuleCommand did not report cancellation.");
		Assert.Single(vm.Workspace.Assemblies);
	}
	[AvaloniaFact]
	public async Task CreateAssemblyDialog_UsesFullCustomAttributeAndDeclSecurityRows()
	{
		using var session = new Session();
		var vm = session.Vm;
		vm.CreateAssemblyCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var dialog = session.Window.ActiveCreateAssemblyDialog;
		Assert.NotNull(dialog);
		dialog!.FindControl<Button>("AddAttributeButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
		Dispatcher.UIThread.RunJobs();
		var caRow = Assert.Single(dialog.CustomAttributes);
		Assert.NotNull(caRow.PickConstructorCommand);
		Assert.True(caRow.PickConstructorCommand!.CanExecute(null));
		caRow.ConstructorType = "System.ObsoleteAttribute";
		caRow.AddArgument();
		caRow.ConstructorArguments[0].Type = "System.String";
		caRow.ConstructorArguments[0].Value = "from-create-dialog";
		caRow.AddNamedArgument();
		caRow.NamedArguments[0].IsField = false;
		caRow.NamedArguments[0].Name = "DiagnosticId";
		caRow.NamedArguments[0].Type = "System.String";
		caRow.NamedArguments[0].Value = "SAMPLE001";
		caRow.RefreshDisplayText();

		dialog.FindControl<Button>("AddDeclSecButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
		Dispatcher.UIThread.RunJobs();
		var secRow = Assert.Single(dialog.DeclSecurities);
		Assert.Single(secRow.SecurityAttributes);
		Assert.Equal("System.Security.Permissions.SecurityPermissionAttribute", secRow.SecurityAttributes[0].Type);
		Assert.Contains(secRow.SecurityAttributes[0].NamedArguments, n => n.Name == "Unrestricted" && n.Value == "true");

		var name = "RowsCreated" + Guid.NewGuid().ToString("N")[..6];
		var path = Path.Combine(session.TempDir, name + ".dll");
		dialog.NameText = name;
		dialog.PathText = path;
		var options = dialog.BuildAssemblyOptions(name, path);
		Assert.Single(options.CustomAttributes!);
		Assert.Single(options.CustomAttributes![0].ConstructorArguments);
		Assert.Single(options.CustomAttributes![0].NamedArguments);
		Assert.Single(options.DeclSecurities!);
		Assert.True(await dialog.CreateAsync());
		Dispatcher.UIThread.RunJobs();
		Assert.Null(session.Window.ActiveCreateAssemblyDialog);
		var created = vm.Workspace.Assemblies.Single();
		var ca = Assert.Single(created.Assembly!.CustomAttributes);
		Assert.Equal("System.ObsoleteAttribute", ca.TypeFullName);
		Assert.Equal("from-create-dialog", ca.ConstructorArguments[0].Value?.ToString());
		Assert.Contains(ca.NamedArguments, na => na.Name == "DiagnosticId" && na.Argument.Value?.ToString() == "SAMPLE001");
		var ds = Assert.Single(created.Assembly.DeclSecurities);
		Assert.Equal(SecurityAction.Demand, ds.Action);
		Assert.NotEmpty(ds.SecurityAttributes);
	}

}
