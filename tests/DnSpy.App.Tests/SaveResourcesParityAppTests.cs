using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using dnlib.DotNet;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class SaveResourcesParityAppTests
{
	private static string SamplePath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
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
			ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-saveres-profile-" + Guid.NewGuid().ToString("N"));
			TempDir = Path.Combine(Path.GetTempPath(), "dnspy-next-saveres-files-" + Guid.NewGuid().ToString("N"));
			Directory.CreateDirectory(TempDir);
			Settings = new SettingsService(ProfileDirectory);
			Dialogs = new HeadlessDialogService();
			Vm = new MainWindowViewModel(Settings, Dialogs);
			Vm.ApplyTheme(ThemeKind.Dark);
			Window = new MainWindow { DataContext = Vm, Width = 1360, Height = 860 };
			Window.Show();
			Dispatcher.UIThread.RunJobs();
		}

		public async Task<LoadedAssembly> LoadSampleCopyAsync(string name = "SampleCopy.dll")
		{
			var path = Path.Combine(TempDir, name);
			File.Copy(SamplePath, path, overwrite: true);
			Assert.True(await Vm.OpenAssemblyAsync(path, showErrors: false));
			Dispatcher.UIThread.RunJobs();
			return Vm.Workspace.Assemblies.Single(a => string.Equals(a.Path, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase));
		}

		public void Dispose()
		{
			try { Window.Close(); } catch { }
			Dispatcher.UIThread.RunJobs();
			try { if (Directory.Exists(ProfileDirectory)) Directory.Delete(ProfileDirectory, recursive: true); } catch { }
			try { if (Directory.Exists(TempDir)) Directory.Delete(TempDir, recursive: true); } catch { }
		}
	}

	private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 8000)
	{
		var deadline = Environment.TickCount64 + timeoutMs;
		while (!condition())
		{
			if (Environment.TickCount64 > deadline)
				Assert.Fail(message);
			await Task.Delay(5);
			Dispatcher.UIThread.RunJobs();
		}
		Dispatcher.UIThread.RunJobs();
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
		Assert.True(bytes.Length > 3_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
		return bytes;
	}

	private static byte[] TinyBmp(int w, int h, byte b, byte g, byte r)
	{
		int stride = ((w * 24 + 31) / 32) * 4;
		int size = 54 + stride * h;
		var data = new byte[size];
		data[0] = (byte)'B'; data[1] = (byte)'M';
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), size);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 54);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), w);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), h);
		BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(26), 1);
		BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(28), 24);
		BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(34), stride * h);
		for (int y = 0; y < h; y++)
		{
			int row = 54 + (h - 1 - y) * stride;
			for (int x = 0; x < w; x++)
			{
				data[row + x * 3] = b; data[row + x * 3 + 1] = g; data[row + x * 3 + 2] = r;
			}
		}
		return data;
	}

	private static readonly byte[] TinyPng = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

	private static AssemblyTreeNode? FindResourceNode(LoadedAssembly assembly, string resourceName)
	{
		var resourcesFolder = assembly.EnumerateAllNodes().FirstOrDefault(n => n.FullName == "Resources");
		return resourcesFolder?.GetChildren().FirstOrDefault(n => string.Equals(n.Name, resourceName, StringComparison.Ordinal));
	}

	private static AssemblyTreeNode? FindElementNode(LoadedAssembly assembly, string resourceName, string elementName)
	{
		var res = FindResourceNode(assembly, resourceName);
		return res?.GetChildren().FirstOrDefault(n => string.Equals(n.Name, elementName, StringComparison.Ordinal));
	}

	[AvaloniaFact]
	public async Task SaveAll_SingleDirtyAssembly_OpensSaveModuleDialog_WithOptions()
	{
		using var session = new Session();
		var vm = session.Vm;
		var target = Path.Combine(session.TempDir, "SaveAllOptions.dll");
		var assembly = await vm.CreateAssemblyAsync("SaveAllOptions", target);
		Assert.NotNull(assembly);
		Assert.True(new MetadataEditor().CreateType(assembly!, new TypeDefOptions { Namespace = "Saved", Name = "Type1" }).Success);
		Assert.True(assembly!.IsDirty);
		Assert.False(File.Exists(target));

		vm.SaveAllCommand.Execute(null);
		await WaitUntilAsync(() => session.Window.ActiveSaveModuleDialog is not null, "Save All did not open the Save Module options dialog.");
		var dialog = session.Window.ActiveSaveModuleDialog!;
		Assert.False(File.Exists(target));
		Assert.NotNull(dialog.ViewModel);
		dialog.ViewModel!.AddCheckSum = true;
		dialog.ViewModel.FileName = target;
		Assert.True(await dialog.SaveAsync());
		await WaitUntilAsync(() => File.Exists(target) && !assembly.IsDirty, "Save Module dialog did not write the assembly.");
		Assert.False(assembly.HasInMemoryEdits);
		Assert.Null(session.Window.ActiveSaveModuleDialog);
	}

	[AvaloniaFact]
	public async Task SaveAll_MultipleDirtyAssemblies_OpensMultiDialog_ValidatesOptions_AndAppliesOptionsDialog()
	{
		using var session = new Session();
		var vm = session.Vm;
		var path1 = Path.Combine(session.TempDir, "Multi1.dll");
		var path2 = Path.Combine(session.TempDir, "Multi2.dll");
		var a1 = await vm.CreateAssemblyAsync("Multi1", path1);
		var a2 = await vm.CreateAssemblyAsync("Multi2", path2);
		Assert.NotNull(a1); Assert.NotNull(a2);
		Assert.True(new MetadataEditor().CreateType(a1!, new TypeDefOptions { Namespace = "M", Name = "One" }).Success);
		Assert.True(new MetadataEditor().CreateType(a2!, new TypeDefOptions { Namespace = "M", Name = "Two" }).Success);
		vm.SaveAllCommand.Execute(null);
		await WaitUntilAsync(() => session.Window.ActiveSaveMultiModuleDialog is not null, "Save All did not open the Save Multi-Module dialog.");
		var dialog = session.Window.ActiveSaveMultiModuleDialog!;
		ForceRender(dialog);
		var buttons = dialog.GetVisualDescendants().OfType<Button>().ToList();
		Assert.Contains(buttons, b => (b.Content?.ToString() ?? "") == "Options…");
		Assert.Equal(2, dialog.ViewModel.Modules.Count);

		var item = dialog.ViewModel.Modules[0];
		var savedName = item.FileName;
		item.FileName = "";
		dialog.ViewModel.OnModuleSettingsSaved();
		Assert.False(dialog.ViewModel.CanExecuteSave);
		Assert.Contains("File #1", dialog.ViewModel.CanExecuteSaveError ?? "");
		Assert.Contains("Empty filename", dialog.ViewModel.CanExecuteSaveError ?? "");
		Assert.True(dialog.ViewModel.CanShowModuleErrors);
		ForceRender(dialog);
		CapturePng(dialog, "save-multi-validation");
		item.FileName = savedName;
		dialog.ViewModel.OnModuleSettingsSaved();
		Assert.True(dialog.ViewModel.CanExecuteSave, dialog.ViewModel.CanExecuteSaveError);

		// Invalid writer option disables Save and reports the failing file.
		var badOptions = item.Options.Clone();
		badOptions.WritePdb = true;
		item.Options = badOptions;
		dialog.ViewModel.OnModuleSettingsSaved();
		if (item.Assembly.Module.PdbState is null)
		{
			Assert.False(dialog.ViewModel.CanExecuteSave);
			Assert.Contains("File #1", dialog.ViewModel.CanExecuteSaveError ?? "");
		}
		var fixedOptions = item.Options.Clone();
		fixedOptions.WritePdb = false;
		item.Options = fixedOptions;
		dialog.ViewModel.OnModuleSettingsSaved();
		Assert.True(dialog.ViewModel.CanExecuteSave, dialog.ViewModel.CanExecuteSaveError);

		// Options dialog (baseline SaveModuleOptionsDlg): edits options without saving the module.
		var optionsDialog = new SaveModuleDialog(item.Assembly, item.Options, session.Dialogs, optionsOnly: true);
		optionsDialog.Show();
		ForceRender(optionsDialog);
		Assert.Equal("Save Module Options", optionsDialog.Title);
		optionsDialog.ViewModel!.AddCheckSum = true;
		var marker = Path.Combine(session.TempDir, "ShouldNotWrite.dll");
		optionsDialog.ViewModel.FileName = marker;
		Assert.True(await optionsDialog.CommitOptionsAsync());
		Assert.NotNull(optionsDialog.ResultOptions);
		Assert.True(optionsDialog.ResultOptions!.AddCheckSum);
		Assert.False(File.Exists(marker));
		item.Options = optionsDialog.ResultOptions;
		item.FileName = savedName;
		item.Options.FileName = savedName;
		dialog.ViewModel.OnModuleSettingsSaved();

		Assert.True(await dialog.SaveAsync(), dialog.ViewModel.LogText);
		await WaitUntilAsync(() => File.Exists(path1) && File.Exists(path2), "Save Multi-Module dialog did not write both modules.");
		Assert.False(a1!.IsDirty);
		Assert.False(a2!.IsDirty);
	}

	[AvaloniaFact]
	public async Task DocumentSaver_CloseAssembly_Reload_Documents_PromptsAndRoutesSave()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("ClosePrompt.dll");
		Assert.True(new MetadataEditor().CreateType(assembly, new TypeDefOptions { Namespace = "PromptNs", Name = "Added1" }).Success);
		Assert.True(assembly.IsDirty);

		// Cancel keeps the assembly loaded.
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		Assert.False(await vm.CloseAssemblyAsync(assembly));
		Assert.Contains(assembly, vm.Workspace.Assemblies);
		Assert.Equal("The file hasn't been saved yet. Do you want to save it before continuing?", session.Dialogs.SaveChangesCalls[^1].Message);

		// Reload cancel does not reload (in-memory added type survives).
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		Assert.False(await vm.ReloadAssemblyAsync(assembly));
		Assert.Contains(assembly, vm.Workspace.Assemblies);
		Assert.NotNull(assembly.FindTypeNode("PromptNs.Added1"));

		// Save path opens Save Module dialog and cancels reload if the dialog is cancelled.
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Save);
		var reloadTask = vm.ReloadAssemblyAsync(assembly);
		await WaitUntilAsync(() => session.Window.ActiveSaveModuleDialog is not null, "Save prompt did not open Save Module dialog.");
		session.Window.ActiveSaveModuleDialog!.Close(false);
		await WaitUntilAsync(() => reloadTask.IsCompleted, "Cancelled Save Module dialog did not abort reload.");
		Assert.False(await reloadTask);
		Assert.Contains(assembly, vm.Workspace.Assemblies);

		// DontSave closes assembly and discards changes.
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
		Assert.True(await vm.CloseAssemblyAsync(assembly));
		Assert.Empty(vm.Workspace.Assemblies);

		// Save prompt + confirmed Save Module writes the assembly before closing.
		var assembly2 = await session.LoadSampleCopyAsync("ClosePromptSave.dll");
		Assert.True(new MetadataEditor().CreateType(assembly2, new TypeDefOptions { Namespace = "PromptNs", Name = "Added2" }).Success);
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Save);
		var closeTask = vm.CloseAssemblyAsync(assembly2);
		await WaitUntilAsync(() => session.Window.ActiveSaveModuleDialog is not null, "Save prompt did not open Save Module dialog.");
		var saveDialog = session.Window.ActiveSaveModuleDialog!;
		Assert.Equal(assembly2.Path, saveDialog.ViewModel!.FileName);
		Assert.True(await saveDialog.SaveAsync());
		await WaitUntilAsync(() => closeTask.IsCompleted, "Confirmed save did not finish closing assembly.");
		Assert.True(await closeTask);
		Assert.Empty(vm.Workspace.Assemblies);
		Assert.True(await vm.OpenAssemblyAsync(assembly2.Path, showErrors: false));
		var reopened = vm.Workspace.Assemblies.Single();
		Assert.NotNull(reopened.FindTypeNode("PromptNs.Added2"));

		// Close all documents prompts for modified read-only documents and saves via Save Code.
		var type = reopened.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var doc = await vm.OpenEntityAsync(reopened, type, DecompilerLanguage.CSharp);
		Assert.NotNull(doc);
		doc!.FindQuery = "class TaskBoard";
		doc.ReplaceText = "class TaskBoardPrompt";
		Assert.True(doc.ReplaceAll() > 0);
		Assert.True(doc.IsModified);
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		Assert.False(await vm.CloseAllDocumentsAsync());
		Assert.Contains(doc, vm.AllDocuments);
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Save);
		var docPath = Path.Combine(session.TempDir, "TaskBoardPrompt.cs");
		session.Dialogs.NextSaveFile = docPath;
		Assert.True(await vm.CloseAllDocumentsAsync());
		Assert.Empty(vm.AllDocuments);
		Assert.Contains("class TaskBoardPrompt", await File.ReadAllTextAsync(docPath));
	}

	[AvaloniaFact]
	public async Task DocumentSaver_WindowClose_RespectsCancelAndDontSave()
	{
		using var session = new Session();
		var assembly = await session.LoadSampleCopyAsync("WindowClosePrompt.dll");
		Assert.True(new MetadataEditor().CreateType(assembly, new TypeDefOptions { Namespace = "WinNs", Name = "Prompted" }).Success);
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		session.Window.Close();
		await WaitUntilAsync(() => session.Dialogs.SaveChangesCalls.Count > 0, "Window close did not prompt.");
		Dispatcher.UIThread.RunJobs();
		Assert.True(session.Window.IsVisible);
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
		session.Window.Close();
		await WaitUntilAsync(() => !session.Window.IsVisible, "Window close with Don't Save did not close the window.");
	}

	[AvaloniaFact]
	public async Task ResourceSaveScope_ElementAndContainer_DeserializedAndRaw()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("ResourcesScope.dll");
		var bmp = TinyBmp(16, 16, 11, 22, 33);
		var image = SerializedImageUtilities.CreateSerializedImage(TinyPng, "logo.png");
		var frame = new byte[16 * 16 * 4];
		for (int i = 0; i < frame.Length; i += 4) { frame[i] = 10; frame[i + 1] = 20; frame[i + 2] = 30; frame[i + 3] = 255; }
		var list = ImageListStreamerCodec.CreateResourceElementOptions("my.ImageStream", 16, 16, 32, 0x00FFFFFF, new[] { frame }, false);
		Assert.True(ImageListStreamerCodec.TryGetSerializedData(list.Data!, list.TypeName, out var listInner, out var e), e);
		var create = new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "scope.resources",
			Elements = new List<ResourceElementOptions>
			{
				new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "hello" },
				image,
				list,
			},
		});
		Assert.True(create.Success, create.Error);
		var containerNode = FindResourceNode(assembly, "scope.resources");
		Assert.NotNull(containerNode);
		var imageNode = FindElementNode(assembly, "scope.resources", "logo.png");
		Assert.NotNull(imageNode);
		var listNode = FindElementNode(assembly, "scope.resources", "my.ImageStream");
		Assert.NotNull(listNode);
		var stringNode = FindElementNode(assembly, "scope.resources", "Greeting");
		Assert.NotNull(stringNode);

		// Selected element deserialized save writes just the extracted image, not the .resources container.
		var outImage = Path.Combine(session.TempDir, "selected-logo.png");
		session.Dialogs.NextSaveFile = outImage;
		Assert.Equal(1, await vm.SaveResourcesAsync(imageNode, raw: false, useSubDirectories: false));
		Assert.Equal(TinyPng, await File.ReadAllBytesAsync(outImage));

		// Selected element raw save writes its serialized payload (wrapper bytes).
		var outImageRaw = Path.Combine(session.TempDir, "selected-logo-raw.bin");
		session.Dialogs.NextSaveFile = outImageRaw;
		Assert.Equal(1, await vm.SaveResourcesAsync(imageNode, raw: true, useSubDirectories: false));
		Assert.Equal(image.Data, await File.ReadAllBytesAsync(outImageRaw));

		// Selected ImageListStreamer element deserialized save writes inner data.
		var outList = Path.Combine(session.TempDir, "selected-list.bin");
		session.Dialogs.NextSaveFile = outList;
		Assert.Equal(1, await vm.SaveResourcesAsync(listNode, raw: false, useSubDirectories: false));
		Assert.Equal(listInner, await File.ReadAllBytesAsync(outList));

		// Selected string element raw save uses BinaryWriter string encoding.
		var outStringRaw = Path.Combine(session.TempDir, "selected-string.raw");
		session.Dialogs.NextSaveFile = outStringRaw;
		Assert.Equal(1, await vm.SaveResourcesAsync(stringNode, raw: true, useSubDirectories: false));
		var rawString = await File.ReadAllBytesAsync(outStringRaw);
		Assert.Equal(5, rawString[0]);
		Assert.Equal("hello", Encoding.UTF8.GetString(rawString, 1, 5));

		// Container deserialized save enumerates child elements into a folder.
		var outFolder = Path.Combine(session.TempDir, "container-deser");
		session.Dialogs.NextFolder = outFolder;
		Assert.Equal(3, await vm.SaveResourcesAsync(containerNode, raw: false, useSubDirectories: false));
		Assert.True(File.Exists(Path.Combine(outFolder, "Greeting")));
		Assert.Contains("hello", Encoding.UTF8.GetString(await File.ReadAllBytesAsync(Path.Combine(outFolder, "Greeting"))));
		Assert.Equal(TinyPng, await File.ReadAllBytesAsync(Path.Combine(outFolder, "logo.png")));
		Assert.Equal(listInner, await File.ReadAllBytesAsync(Path.Combine(outFolder, "my.ImageStream")));

		// Container raw save writes the whole .resources bytes.
		var outContainerRaw = Path.Combine(session.TempDir, "container-raw.resources");
		session.Dialogs.NextSaveFile = outContainerRaw;
		Assert.Equal(1, await vm.SaveResourcesAsync(containerNode, raw: true, useSubDirectories: false));
		var containerBytes = ((EmbeddedResource)assembly.Module.Resources.First(r => r.Name == "scope.resources")).CreateReader().ToArray();
		Assert.Equal(containerBytes, await File.ReadAllBytesAsync(outContainerRaw));
		Assert.NotNull(bmp);
	}

	[AvaloniaFact]
	public async Task ResourceCreation_SerializedImage_ImageList_Dialog_Preview_And_SpecializedEditValidation()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("ResourceCreate.dll");
		var bmp = TinyBmp(16, 16, 40, 60, 80);
		var bmpPath = Path.Combine(session.TempDir, "icon.bmp");
		await File.WriteAllBytesAsync(bmpPath, bmp);
		var icoPath = Path.Combine(session.TempDir, "app.ico");
		var icoBytes = new byte[] { 0, 0, 1, 0, 1, 0, 16, 16, 0, 0, 1, 0, 32, 0, 4, 0, 0, 0, 22, 0, 0, 0, 1, 2, 3, 4 };
		await File.WriteAllBytesAsync(icoPath, icoBytes);
		Assert.True(new MetadataEditor().CreateResource(assembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "images.resources",
			Elements = new List<ResourceElementOptions>(),
		}).Success);
		var containerNode = FindResourceNode(assembly, "images.resources");
		Assert.NotNull(containerNode);

		session.Dialogs.NextFiles = new[] { bmpPath };
		Assert.True(await vm.CreateBitmapResourceAsync(containerNode));
		session.Dialogs.NextFiles = new[] { icoPath };
		Assert.True(await vm.CreateIconResourceAsync(containerNode));
		var read = MetadataEditor.ReadResourceElements(assembly, "images.resources");
		Assert.True(read.Success, read.Error);
		var bmpElement = read.Elements.First(x => x.Name == "icon.bmp");
		Assert.Equal(ResourceElementType.SerializedType, bmpElement.Type);
		Assert.Contains("System.Drawing.Bitmap", bmpElement.TypeName);
		Assert.Equal(bmp, ResourceOperations.GetElementFileBytes(bmpElement));
		var icoElement = read.Elements.First(x => x.Name == "app.ico");
		Assert.Equal(ResourceElementType.SerializedType, icoElement.Type);
		Assert.Contains("System.Drawing.Icon", icoElement.TypeName);
		Assert.Equal(icoBytes, ResourceOperations.GetElementFileBytes(icoElement));

		// ImageListStreamer dialog model validation + creation + rendering.
		var listModel = new ImageListSettingsViewModel("my.ImageStream");
		Assert.False(listModel.CanSave);
		Assert.Contains("empty image list", listModel.Error ?? "", StringComparison.OrdinalIgnoreCase);
		Assert.False(listModel.BuildOptions(out var emptyErr) is not null);
		Assert.NotNull(emptyErr);
		listModel.AddImageFile(bmpPath);
		Assert.True(listModel.CanSave, listModel.Error);
		listModel.ColorDepthIndex = 2; // 16-bit
		listModel.WidthText = "12";
		listModel.HeightText = "12";
		listModel.TransparentColorText = "Transparent";
		Assert.NotNull(listModel.BuildOptions(out var listErr) ?? throw new Exception(listErr));
		var listDialog = new ImageListDialog(listModel, v => v.BuildOptions(out _));
		listDialog.Show();
		ForceRender(listDialog);
		CapturePng(listDialog, "image-list-dialog");
		listDialog.Close();
		Assert.True(vm.ApplyImageListResource(listModel, containerNode));
		var afterList = MetadataEditor.ReadResourceElements(assembly, "images.resources");
		var listElement = afterList.Elements.First(x => x.Name == "my.ImageStream");
		Assert.Equal(ResourceElementType.SerializedType, listElement.Type);
		Assert.True(ImageListStreamerCodec.TryParse(listElement.Data!, out var parsedList, out var listParseErr), listParseErr);
		Assert.Equal(1, parsedList!.FrameCount);
		Assert.Equal(12, parsedList.ImageWidth);
		Assert.Equal(16, parsedList.ColorDepth);

		// Specialized image settings dialog validation and update.
		var imageVm = new ImageResourceElementSettingsViewModel(bmpElement);
		Assert.NotNull(imageVm.Preview);
		Assert.False(imageVm.SetImageBytes(new byte[] { 1, 2, 3 }));
		Assert.NotNull(imageVm.DisplayError);
		Assert.True(imageVm.SetImageBytes(bmp));
		imageVm.Name = "renamed.bmp";
		var updated = imageVm.BuildOptions(out var editErr);
		Assert.NotNull(updated);
		Assert.Equal("renamed.bmp", updated!.Name);
		var imageDialog = new ImageResourceElementSettingsDialog(imageVm, v => v.BuildOptions(out _));
		imageDialog.Show();
		ForceRender(imageDialog);
		CapturePng(imageDialog, "image-resource-settings-dialog");
		imageDialog.Close();

		// Re-read after renames and apply specialized edits.
		var editedNode = FindElementNode(assembly, "images.resources", "renamed.bmp") ?? FindElementNode(assembly, "images.resources", "icon.bmp");
		Assert.NotNull(editedNode);
		Assert.True(vm.ApplyResourceElementSettings(editedNode!, updated!));
		var afterEdit = MetadataEditor.ReadResourceElements(assembly, "images.resources");
		Assert.Contains(afterEdit.Elements, x => x.Name == "renamed.bmp");

		// Specialized ImageList edit rejects empty list and applies valid update.
		var listEditVm = new ImageListSettingsViewModel(listElement.Name, listElement);
		Assert.Single(listEditVm.Images);
		listEditVm.RemoveImageAt(0);
		Assert.False(listEditVm.CanSave);
		Assert.Null(listEditVm.BuildOptions(out _));
		listEditVm.AddImageFile(bmpPath);
		Assert.True(listEditVm.CanSave, listEditVm.Error);
		var listNode = FindElementNode(assembly, "images.resources", "my.ImageStream");
		Assert.NotNull(listNode);
		Assert.True(vm.ApplyImageListResourceEdit(listNode!, listEditVm));

		// Generic settings VM cannot change type for built-in elements.
		var stringResource = new MetadataEditor().CreateResourceElement(assembly, "images.resources", new ResourceElementOptions
		{
			Name = "JsonData",
			Type = ResourceElementType.ByteArray,
			Data = Encoding.UTF8.GetBytes("{\"key\":\"value\"}"),
		});
		Assert.True(stringResource.Success, stringResource.Error);
		var jsonNode = FindElementNode(assembly, "images.resources", "JsonData");
		Assert.NotNull(jsonNode);
		var genericVm = new ResourceElementSettingsViewModel(jsonNode!.MetadataObject is ResourceElementRef r ? r.Options : new ResourceElementOptions());
		Assert.False(genericVm.CanChangeType);

		// Preview: decoded JSON/text, image, ImageListStreamer with inline Save button.
		var openedJson = await OpenResourceElementDocAsync(vm, assembly, "images.resources", "JsonData");
		Assert.NotNull(openedJson);
		Assert.Contains("\"key\":\"value\"", openedJson!.Text);
		Assert.True(openedJson.CanInlineSaveResource);
		Assert.False(openedJson.HasResourcePreviewImages);

		var openedImage = await OpenResourceElementDocAsync(vm, assembly, "images.resources", "renamed.bmp");
		Assert.NotNull(openedImage);
		Assert.True(openedImage!.HasResourcePreviewImages);
		Assert.Single(openedImage.ResourcePreviewImages);
		Assert.True(openedImage.CanInlineSaveResource);

		var openedList = await OpenResourceElementDocAsync(vm, assembly, "images.resources", "my.ImageStream");
		Assert.NotNull(openedList);
		Assert.True(openedList!.HasResourcePreviewImages);
		Assert.Single(openedList.ResourcePreviewImages);

		vm.ActivateDocument(openedImage);
		ForceRender(session.Window);
		CapturePng(session.Window, "resource-image-preview");
		var inlineButton = session.Window.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => b.Name == "InlineSaveResourceButton");
		Assert.NotNull(inlineButton);
		var savePath = Path.Combine(session.TempDir, "inline-preview-save.bmp");
		session.Dialogs.NextSaveFile = savePath;
		Assert.Equal(1, await vm.SaveResourceDocumentAsync(openedImage));
		Assert.Equal(bmp, await File.ReadAllBytesAsync(savePath));
		Assert.NotNull(icoElement);
	}

	[AvaloniaFact]
	public async Task SaveAll_DirtyHexDocument_OpensSaveHexOptionsDialog_AndWritesChosenPath()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("HexSavePrompt.dll");
		var doc = await vm.OpenHexAsync(assembly);
		Assert.NotNull(doc);
		var bytes = doc!.HexDocument!.Bytes;
		int offset = -1;
		var needle = Encoding.ASCII.GetBytes("DnSpy.SampleLibrary");
		for (int i = 0; i <= bytes.Length - needle.Length; i++)
		{
			bool match = true;
			for (int j = 0; j < needle.Length; j++)
				if (bytes[i + j] != needle[j]) { match = false; break; }
			if (match) { offset = i; break; }
		}
		Assert.True(offset >= 0, "Sample assembly string not found.");
		var original = bytes[offset];
		Assert.True(doc.HexDocument.SetByte(offset, (byte)(original == (byte)'D' ? (byte)'E' : (byte)'D')));
		var expectedBytes = doc.HexDocument.Bytes.ToArray();
		Assert.True(doc.HexDocument.IsDirty);
		Assert.True(doc.IsModified, "Hex edit must mark the document modified.");
		vm.SaveAllCommand.Execute(null);
		await WaitUntilAsync(() => session.Window.ActiveSaveHexOptionsDialog is not null, "Save All did not open the Save Hex options dialog.");
		var dialog = session.Window.ActiveSaveHexOptionsDialog!;
		var target = Path.Combine(session.TempDir, "hex-edited.dll");
		dialog.ViewModel.FileName = target;
		Assert.True(await dialog.SaveAsync());
		await WaitUntilAsync(() => File.Exists(target) && !doc.IsModified, "Save Hex options dialog did not write the edited bytes.");
		Assert.Equal(target, doc.HexDocument.Path);
		Assert.False(doc.HexDocument.IsDirty);
		Assert.Equal(expectedBytes, await File.ReadAllBytesAsync(target));
	}


	private static void MakeDocumentDirty(CodeDocumentViewModel doc)
	{
		doc.FindQuery = "class";
		doc.ReplaceText = "class ";
		Assert.True(doc.ReplaceAll() > 0, "Expected the document text to contain 'class'.");
		Assert.True(doc.IsModified);
	}

	[AvaloniaFact]
	public async Task DocumentSaver_CloseDocumentCommand_AndWindowsDialog_PromptAndAbort()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("CloseDocumentPrompt.dll");
		var doc = (await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp))!;
		await WaitUntilAsync(() => doc.Text.Contains("class TaskBoard", StringComparison.Ordinal), "Document did not decompile.");
		MakeDocumentDirty(doc);

		// File > Close / Window > Close Tab use CloseDocumentCommand and honor Cancel/Save failure/DontSave.
		int prompts = session.Dialogs.SaveChangesCalls.Count;
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		vm.CloseDocumentCommand.Execute(doc);
		await WaitUntilAsync(() => session.Dialogs.SaveChangesCalls.Count == prompts + 1, "CloseDocumentCommand did not prompt.");
		Assert.True(vm.IsDocumentOpen(doc));
		Assert.Contains("hasn't been saved", session.Dialogs.SaveChangesCalls[^1].Message);

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Save);
		session.Dialogs.NextSaveFile = null;
		vm.CloseDocumentCommand.Execute(doc);
		await WaitUntilAsync(() => session.Dialogs.SaveChangesCalls.Count == prompts + 2, "CloseDocumentCommand did not prompt for failed save.");
		Assert.True(vm.IsDocumentOpen(doc));

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
		vm.CloseDocumentCommand.Execute(doc);
		await WaitUntilAsync(() => !vm.IsDocumentOpen(doc), "CloseDocumentCommand with Don't Save did not close the document.");

		// Dirty hex documents route through the same prompt.
		var hex = (await vm.OpenHexAsync(assembly))!;
		Assert.NotNull(hex.HexDocument);
		var originalByte = hex.HexDocument!.Bytes[0];
		Assert.True(hex.HexDocument.SetByte(0, (byte)(originalByte ^ 0xFF)));
		await WaitUntilAsync(() => hex.IsModified, "Hex edit did not mark the document modified.");
		prompts = session.Dialogs.SaveChangesCalls.Count;
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		vm.CloseDocumentCommand.Execute(hex);
		await WaitUntilAsync(() => session.Dialogs.SaveChangesCalls.Count == prompts + 1, "Dirty hex close did not prompt.");
		Assert.True(vm.IsDocumentOpen(hex));
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
		vm.CloseDocumentCommand.Execute(hex);
		await WaitUntilAsync(() => !vm.IsDocumentOpen(hex), "Dirty hex close with Don't Save did not close the document.");

		// Window > Windows dialog Close Window prompts for dirty documents too.
		var doc2 = (await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		await WaitUntilAsync(() => doc2.Text.Contains("class WorkItem", StringComparison.Ordinal), "Second document did not decompile.");
		MakeDocumentDirty(doc2);
		prompts = session.Dialogs.SaveChangesCalls.Count;
		var dialog = new WindowsDialog(vm);
		dialog.Show();
		ForceRender(dialog);
		try
		{
			dialog.SelectedEntry = dialog.Entries.First(e => ReferenceEquals(e.Document, doc2));
			session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
			Assert.False(await dialog.TryCloseSelectedAsync());
			Assert.True(vm.IsDocumentOpen(doc2));
			Assert.Single(session.Dialogs.SaveChangesCalls.Skip(prompts));

			session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Save);
			session.Dialogs.NextSaveFile = null;
			Assert.False(await dialog.TryCloseSelectedAsync());
			Assert.True(vm.IsDocumentOpen(doc2));

			session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
			Assert.True(await dialog.TryCloseSelectedAsync());
			Assert.False(vm.IsDocumentOpen(doc2));
			Assert.Empty(dialog.Entries);
		}
		finally
		{
			dialog.Close();
		}
	}

	[AvaloniaFact]
	public async Task DocumentSaver_CloseAllTabsAndGroupPaths_PromptAndCancelAborts()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("CloseManyPaths.dll");
		var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
		var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
		var doc1 = (await vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp))!;
		var doc2 = (await vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp, forceNewTab: true))!;
		await WaitUntilAsync(() => doc2.Text.Contains("class WorkItem", StringComparison.Ordinal), "Second document did not decompile.");
		Assert.Equal(2, vm.ActiveTabGroup.Documents.Count);
		MakeDocumentDirty(doc2);

		// Window > Close All Tabs But This (same async VM path as the tab context menu).
		int prompts = session.Dialogs.SaveChangesCalls.Count;
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		vm.CloseAllTabsButThisCommand.Execute(doc1);
		await WaitUntilAsync(() => session.Dialogs.SaveChangesCalls.Count == prompts + 1, "Close All Tabs But This did not prompt.");
		Assert.True(vm.IsDocumentOpen(doc2));
		Assert.True(vm.IsDocumentOpen(doc1));

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Save);
		session.Dialogs.NextSaveFile = null;
		vm.CloseAllTabsButThisCommand.Execute(doc1);
		await WaitUntilAsync(() => session.Dialogs.SaveChangesCalls.Count == prompts + 2, "Close All Tabs But This did not prompt for failed save.");
		Assert.True(vm.IsDocumentOpen(doc2));
		Assert.True(vm.IsDocumentOpen(doc1));

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
		vm.CloseAllTabsButThisCommand.Execute(doc1);
		await WaitUntilAsync(() => !vm.IsDocumentOpen(doc2), "Close All Tabs But This with Don't Save did not close the other tab.");
		Assert.True(vm.IsDocumentOpen(doc1));

		// Split into two groups and exercise Close All Tabs Everywhere But This.
		doc2 = (await vm.OpenEntityAsync(assembly, workItem, DecompilerLanguage.CSharp, forceNewTab: true))!;
		await WaitUntilAsync(() => doc2.Text.Contains("class WorkItem", StringComparison.Ordinal), "Second document did not reopen.");
		vm.NewVerticalTabGroupCommand.Execute(null);
		Assert.Equal(2, vm.TabGroups.Count);
		Assert.Contains(doc2, vm.ActiveTabGroup.Documents);
		var otherGroup = vm.TabGroups.First(g => !ReferenceEquals(g, vm.ActiveTabGroup));
		Assert.Contains(doc1, otherGroup.Documents);
		MakeDocumentDirty(doc1);

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		Assert.False(await vm.CloseAllTabsEverywhereButThisAsync(doc2));
		Assert.True(vm.IsDocumentOpen(doc1));
		Assert.True(vm.IsDocumentOpen(doc2));

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Save);
		session.Dialogs.NextSaveFile = null;
		Assert.False(await vm.CloseAllTabsEverywhereButThisAsync(doc2));
		Assert.True(vm.IsDocumentOpen(doc1));

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
		Assert.True(await vm.CloseAllTabsEverywhereButThisAsync(doc2));
		Assert.False(vm.IsDocumentOpen(doc1));
		Assert.True(vm.IsDocumentOpen(doc2));

		// Close All Tab Groups But This prompts for documents in the other groups and aborts on Cancel/Save failure.
		doc1 = (await vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp, forceNewTab: true))!;
		await WaitUntilAsync(() => doc1.Text.Contains("class TaskBoard", StringComparison.Ordinal), "Third document did not open.");
		vm.NewVerticalTabGroupCommand.Execute(null);
		Assert.Equal(2, vm.TabGroups.Count);
		var activeGroupDoc = vm.ActiveTabGroup.ActiveDocument!;
		var otherGroupDoc = vm.TabGroups.First(g => !ReferenceEquals(g, vm.ActiveTabGroup)).Documents[0];
		MakeDocumentDirty(otherGroupDoc);

		prompts = session.Dialogs.SaveChangesCalls.Count;
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Cancel);
		vm.CloseAllGroupsButThisCommand.Execute(null);
		await WaitUntilAsync(() => session.Dialogs.SaveChangesCalls.Count == prompts + 1, "Close All Groups But This did not prompt.");
		Assert.Equal(2, vm.TabGroups.Count);
		Assert.True(vm.IsDocumentOpen(otherGroupDoc));

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.Save);
		session.Dialogs.NextSaveFile = null;
		vm.CloseAllGroupsButThisCommand.Execute(null);
		await WaitUntilAsync(() => session.Dialogs.SaveChangesCalls.Count == prompts + 2, "Close All Groups But This did not prompt for failed save.");
		Assert.Equal(2, vm.TabGroups.Count);
		Assert.True(vm.IsDocumentOpen(otherGroupDoc));

		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
		vm.CloseAllGroupsButThisCommand.Execute(null);
		await WaitUntilAsync(() => vm.TabGroups.Count == 1, "Close All Groups But This with Don't Save did not close the other group.");
		Assert.False(vm.IsDocumentOpen(otherGroupDoc));
		Assert.True(vm.IsDocumentOpen(activeGroupDoc));
	}

	[AvaloniaFact]
	public void ResourceSettingsDialogs_ResetRestoresOriginalSnapshots()
	{
		using var session = new Session();
		var original = new ResourceElementOptions
		{
			Name = "Greeting",
			Type = ResourceElementType.String,
			StringValue = "original value",
		};
		var vm = new ResourceElementSettingsViewModel(original);
		var dialog = new ResourceElementSettingsDialog(vm, v => v.BuildOptions(out _));
		dialog.Show();
		ForceRender(dialog);
		try
		{
			vm.Name = "changed";
			vm.ValueText = "changed value";
			var reset = dialog.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ResetButton");
			reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
			Dispatcher.UIThread.RunJobs();
			Assert.Equal("Greeting", vm.Name);
			Assert.Equal("original value", vm.ValueText);
			var built = vm.BuildOptions(out var err);
			Assert.NotNull(built);
			Assert.Null(err);
			Assert.Equal("Greeting", built!.Name);
			Assert.Equal("original value", built.StringValue);
		}
		finally
		{
			dialog.Close();
		}

		var originalImage = SerializedImageUtilities.CreateSerializedImage(TinyPng, "logo.png");
		var imageVm = new ImageResourceElementSettingsViewModel(originalImage);
		var originalBytes = imageVm.Data!.ToArray();
		var replacement = TinyBmp(16, 16, 200, 10, 20);
		var imageDialog = new ImageResourceElementSettingsDialog(imageVm, v => v.BuildOptions(out _));
		imageDialog.Show();
		ForceRender(imageDialog);
		try
		{
			Assert.True(imageVm.SetImageBytes(replacement));
			imageVm.Name = "changed.bmp";
			Assert.False(imageVm.Data!.AsSpan().SequenceEqual(originalBytes));
			var reset = imageDialog.GetVisualDescendants().OfType<Button>().First(b => b.Name == "ResetButton");
			reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
			Dispatcher.UIThread.RunJobs();
			Assert.Equal(originalImage.Name, imageVm.Name);
			Assert.True(imageVm.Data!.AsSpan().SequenceEqual(originalBytes));
			var built = imageVm.BuildOptions(out var err);
			Assert.NotNull(built);
			Assert.Null(err);
			Assert.Equal(originalImage.Name, built!.Name);
			Assert.Equal(TinyPng, ResourceOperations.GetElementFileBytes(built));
		}
		finally
		{
			imageDialog.Close();
		}
	}

	private static bool PathsEqual(string? a, string? b) =>
		!string.IsNullOrEmpty(a) && !string.IsNullOrEmpty(b) &&
		string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);

	private static void MakeHexNamespaceEdit(CodeDocumentViewModel hexDoc)
	{
		var bytes = hexDoc.HexDocument!.Bytes;
		var needle = Encoding.ASCII.GetBytes("\0DnSpy.SampleLibrary\0");
		int offset = -1;
		for (int i = 0; i <= bytes.Length - needle.Length; i++)
		{
			bool match = true;
			for (int j = 0; j < needle.Length; j++)
				if (bytes[i + j] != needle[j]) { match = false; break; }
			if (match) { offset = i + 1; break; }
		}
		Assert.True(offset >= 0, "Sample assembly namespace string not found.");
		Assert.NotEqual((byte)'E', bytes[offset]);
		Assert.True(hexDoc.HexDocument.SetByte(offset, (byte)'E'));
		Assert.True(hexDoc.HexDocument.IsDirty);
		Assert.True(hexDoc.IsModified);
	}

	[AvaloniaFact]
	public async Task SaveAssemblyIl_Success_ReloadsWithoutPrompt_AndPreservesBackupAndUnrelatedTabs()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("IlSuccess.dll");
		var other = await session.LoadSampleCopyAsync("IlSuccessOther.dll");
		var otherDoc = (await vm.OpenEntityAsync(other, other.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		Assert.NotNull(otherDoc);
		var ilDoc = await vm.OpenAssemblyIlEditorAsync(assembly);
		Assert.NotNull(ilDoc);
		Assert.True(ilDoc!.IsEditableIl);
		var originalBytes = await File.ReadAllBytesAsync(assembly.Path);
		ilDoc.EditableText += "\n// tear-save-il\n";
		Assert.True(ilDoc.IsModified);
		int prompts = session.Dialogs.SaveChangesCalls.Count;

		Assert.True(await vm.SaveAssemblyIlAsync());

		Assert.Equal(prompts, session.Dialogs.SaveChangesCalls.Count);
		var savedBytes = await File.ReadAllBytesAsync(assembly.Path);
		Assert.False(savedBytes.SequenceEqual(originalBytes));
		Assert.Equal(originalBytes, await File.ReadAllBytesAsync(assembly.Path + ".bak"));
		var reloaded = vm.Workspace.Assemblies.Single(a => PathsEqual(a.Path, assembly.Path));
		Assert.NotSame(assembly, reloaded);
		Assert.False(reloaded.IsDirty);
		Assert.False(reloaded.HasInMemoryEdits);
		Assert.False(vm.IsDocumentOpen(ilDoc));
		Assert.True(vm.IsDocumentOpen(otherDoc));
		var restoredIl = vm.AllDocuments.SingleOrDefault(d => d.IsEditableIl && ReferenceEquals(d.Assembly, reloaded));
		Assert.NotNull(restoredIl);
		Assert.False(restoredIl!.IsModified);
		Assert.Contains(vm.Output.Entries, e => e.Level == OutputLevel.Success && e.Message.Contains("Assembled and applied IL", StringComparison.Ordinal));
	}

	[AvaloniaFact]
	public async Task SaveAssemblyIl_ReloadFailure_RestoresBackupAndPreservesWorkspaceTabsAndDocument()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("IlFailure.dll");
		var other = await session.LoadSampleCopyAsync("IlFailureOther.dll");
		var otherDoc = (await vm.OpenEntityAsync(other, other.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		var ilDoc = await vm.OpenAssemblyIlEditorAsync(assembly);
		Assert.NotNull(ilDoc);
		var originalBytes = await File.ReadAllBytesAsync(assembly.Path);
		ilDoc!.EditableText += "\n// tear-save-il-fail\n";
		int prompts = session.Dialogs.SaveChangesCalls.Count;
		vm.ReloadAssemblyLoaderOverride = _ => throw new InvalidDataException("simulated IL reload failure");
		try
		{
			Assert.False(await vm.SaveAssemblyIlAsync());
			Assert.Equal(prompts, session.Dialogs.SaveChangesCalls.Count);
			Assert.Equal(originalBytes, await File.ReadAllBytesAsync(assembly.Path));
			Assert.Equal(originalBytes, await File.ReadAllBytesAsync(assembly.Path + ".bak"));
			Assert.Same(assembly, vm.Workspace.Assemblies.Single(a => PathsEqual(a.Path, assembly.Path)));
			Assert.True(vm.IsDocumentOpen(ilDoc));
			Assert.True(ilDoc.IsModified);
			Assert.True(vm.IsDocumentOpen(otherDoc));
			Assert.False(assembly.HasInMemoryEdits);
			Assert.False(assembly.IsDirty);
			Assert.Contains(vm.Output.Entries, e => e.Level == OutputLevel.Error && e.Message.Contains("could not be loaded", StringComparison.Ordinal));
		}
		finally
		{
			vm.ReloadAssemblyLoaderOverride = null;
		}
	}

	[AvaloniaFact]
	public async Task ReloadAssembly_Failure_PreservesTargetAndUnrelatedTabsAtomically()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("ReloadFail.dll");
		var other = await session.LoadSampleCopyAsync("ReloadFailOther.dll");
		Assert.True(new MetadataEditor().CreateType(assembly, new TypeDefOptions { Namespace = "ReloadNs", Name = "Added" }).Success);
		var docA = (await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("ReloadNs.Added")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		var docB = (await vm.OpenEntityAsync(other, other.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		var tabGroupCount = vm.TabGroups.Count;
		int prompts = session.Dialogs.SaveChangesCalls.Count;
		session.Dialogs.UnsavedChangesResponses.Enqueue(UnsavedChangesAction.DontSave);
		await File.WriteAllBytesAsync(assembly.Path, new byte[] { 1, 2, 3, 4 });
		try
		{
			Assert.False(await vm.ReloadAssemblyAsync(assembly));
		}
		finally
		{
			// Leave the file valid for session cleanup, though the assembly remains live in memory.
		}
		Assert.Equal(prompts + 1, session.Dialogs.SaveChangesCalls.Count);
		Assert.Same(assembly, vm.Workspace.Assemblies.Single(a => ReferenceEquals(a, assembly)));
		Assert.True(assembly.IsDirty);
		Assert.True(assembly.HasInMemoryEdits);
		Assert.NotNull(assembly.FindTypeNode("ReloadNs.Added"));
		Assert.True(vm.IsDocumentOpen(docA));
		Assert.True(vm.IsDocumentOpen(docB));
		Assert.Equal(tabGroupCount, vm.TabGroups.Count);
	}

	[AvaloniaFact]
	public async Task ReloadAssembly_Success_KeepsUnrelatedTabsAndSplitGroups()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assemblyA = await session.LoadSampleCopyAsync("ReloadSplitA.dll");
		var assemblyB = await session.LoadSampleCopyAsync("ReloadSplitB.dll");
		var docA = (await vm.OpenEntityAsync(assemblyA, assemblyA.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		vm.NewHorizontalTabGroupCommand.Execute(null);
		Dispatcher.UIThread.RunJobs();
		var groupA = vm.ActiveTabGroup;
		Assert.Contains(docA, groupA.Documents);
		vm.ActivateTabGroup(vm.TabGroups[0]);
		var docB = (await vm.OpenEntityAsync(assemblyB, assemblyB.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		var groupB = vm.ActiveTabGroup;
		Assert.Equal(2, vm.TabGroups.Count);
		Assert.Same(groupB, vm.ActiveTabGroup);

		Assert.True(await vm.ReloadAssemblyAsync(assemblyA));

		Assert.Equal(2, vm.TabGroups.Count);
		Assert.Same(groupB, vm.ActiveTabGroup);
		Assert.True(vm.IsDocumentOpen(docB));
		Assert.Same(groupB, vm.FindTabGroupForDocument(docB));
		Assert.False(vm.IsDocumentOpen(docA));
		var reloaded = vm.Workspace.Assemblies.Single(a => PathsEqual(a.Path, assemblyA.Path));
		Assert.NotSame(assemblyA, reloaded);
		var newDocA = vm.AllDocuments.Single(d => ReferenceEquals(d.Assembly, reloaded));
		Assert.Same(groupA, vm.FindTabGroupForDocument(newDocA));
		Assert.Same(newDocA, groupA.ActiveDocument);
	}

	[AvaloniaFact]
	public async Task SaveAssemblyAs_DifferentPath_ExistingAssembly_AdoptsPathAndRefreshesState()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("SaveAsExisting.dll");
		var originalPath = assembly.Path;
		Assert.True(new MetadataEditor().CreateType(assembly, new TypeDefOptions { Namespace = "SaveNs", Name = "Added" }).Success);
		var doc = (await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("SaveNs.Added")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		var targetPath = Path.Combine(session.TempDir, "SaveAsExisting-Copy.dll");
		Assert.True(await vm.SaveAssemblyToPathAsync(assembly, targetPath));

		Assert.True(File.Exists(targetPath));
		Assert.Equal(Path.GetFullPath(targetPath), assembly.Path);
		Assert.False(assembly.IsDirty);
		Assert.False(assembly.HasInMemoryEdits);
		Assert.Same(assembly, vm.Workspace.FindByPath(targetPath));
		Assert.Null(vm.Workspace.FindByPath(originalPath));
		Assert.Contains(vm.Explorer.Roots, r => ReferenceEquals(r.Node.Assembly, assembly));
		Assert.True(vm.IsDocumentOpen(doc));
		Assert.True(await vm.ReloadAssemblyAsync(assembly));
		var reloaded = vm.Workspace.Assemblies.Single();
		Assert.Equal(Path.GetFullPath(targetPath), reloaded.Path);
		int prompts = session.Dialogs.SaveChangesCalls.Count;
		Assert.True(await vm.CloseAssemblyAsync(reloaded));
		Assert.Equal(prompts, session.Dialogs.SaveChangesCalls.Count);
		Assert.Empty(vm.Workspace.Assemblies);
	}

	[AvaloniaFact]
	public async Task SaveAssemblyAs_DifferentPath_NewCreatedAssembly_AdoptsPathAndClosesWithoutPrompt()
	{
		using var session = new Session();
		var vm = session.Vm;
		var virtualPath = Path.Combine(session.TempDir, "CreatedVirtual.dll");
		var savedPath = Path.Combine(session.TempDir, "CreatedSaved.dll");
		var assembly = await vm.CreateAssemblyAsync("CreatedSave", virtualPath);
		Assert.NotNull(assembly);
		Assert.True(new MetadataEditor().CreateType(assembly!, new TypeDefOptions { Namespace = "CreatedNs", Name = "Added" }).Success);
		Assert.False(File.Exists(virtualPath));
		var optionsPath = Path.Combine(session.TempDir, "CreatedOptions.dll");
		var options = ModuleSaveOptions.CreateDefault(assembly!.Module);
		Assert.True(await vm.SaveAssemblyWithOptionsAsync(assembly, optionsPath, options));

		Assert.True(File.Exists(optionsPath));
		Assert.Equal(Path.GetFullPath(optionsPath), assembly.Path);
		Assert.False(assembly.IsDirty);
		Assert.False(assembly.HasInMemoryEdits);
		Assert.Same(assembly, vm.Workspace.FindByPath(optionsPath));
		Assert.Null(vm.Workspace.FindByPath(virtualPath));
		Assert.Contains(vm.Explorer.Roots, r => ReferenceEquals(r.Node.Assembly, assembly));

		// A second Save As to yet another path rebinds again and remains clean.
		Assert.True(await vm.SaveAssemblyToPathAsync(assembly, savedPath));
		Assert.Equal(Path.GetFullPath(savedPath), assembly.Path);
		Assert.Null(vm.Workspace.FindByPath(optionsPath));
		Assert.Same(assembly, vm.Workspace.FindByPath(savedPath));
		int prompts = session.Dialogs.SaveChangesCalls.Count;
		Assert.True(await vm.CloseAssemblyAsync(assembly));
		Assert.Equal(prompts, session.Dialogs.SaveChangesCalls.Count);
		Assert.Empty(vm.Workspace.Assemblies);
	}

	[AvaloniaFact]
	public async Task SaveHex_SamePath_ClearsDirtyAndRefreshesDocs()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("HexSame.dll");
		var decompiled = (await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		var hexDoc = await vm.OpenHexAsync(assembly, forceNewTab: true);
		Assert.NotNull(hexDoc);
		Assert.True(vm.IsDocumentOpen(decompiled));
		MakeHexNamespaceEdit(hexDoc!);
		var expectedBytes = hexDoc!.HexDocument!.Bytes.ToArray();
		Assert.True(await vm.SaveHexDocumentToPathAsync(hexDoc, assembly.Path));

		Assert.Equal(expectedBytes, await File.ReadAllBytesAsync(assembly.Path));
		Assert.Same(assembly, vm.Workspace.Assemblies.Single());
		Assert.Equal(Path.GetFullPath(assembly.Path), assembly.Path);
		Assert.False(assembly.IsDirty);
		Assert.False(assembly.HasInMemoryEdits);
		Assert.Null(assembly.GetInMemoryModuleBytes());
		Assert.Equal(Path.GetFullPath(assembly.Path), hexDoc.HexDocument.Path);
		Assert.False(hexDoc.HexDocument.IsDirty);
		Assert.False(hexDoc.IsModified);
		Assert.Same(hexDoc, vm.ActiveDocument);
		Assert.False(vm.IsDocumentOpen(decompiled));
		var refreshed = vm.AllDocuments.Single(d => !ReferenceEquals(d, hexDoc) && ReferenceEquals(d.Assembly, assembly) && d.Kind == CodeDocumentKind.CSharp);
		Assert.Contains("EnSpy.SampleLibrary", refreshed.Text);
	}

	[AvaloniaFact]
	public async Task SaveHex_DifferentPath_AdoptsPathClearsStateAndRefreshesHistory()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("HexOther.dll");
		var originalPath = assembly.Path;
		var decompiled = (await vm.OpenEntityAsync(assembly, assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true))!;
		var hexDoc = await vm.OpenHexAsync(assembly, forceNewTab: true);
		Assert.NotNull(hexDoc);
		Assert.True(vm.IsDocumentOpen(decompiled));
		MakeHexNamespaceEdit(hexDoc!);
		var expectedBytes = hexDoc!.HexDocument!.Bytes.ToArray();
		var targetPath = Path.Combine(session.TempDir, "sub", "HexOther-Saved.dll");
		Assert.True(await vm.SaveHexDocumentToPathAsync(hexDoc, targetPath));

		Assert.Equal(expectedBytes, await File.ReadAllBytesAsync(targetPath));
		Assert.Equal(Path.GetFullPath(targetPath), assembly.Path);
		Assert.Equal(Path.GetFullPath(targetPath), assembly.GetModulePath(assembly.Module));
		Assert.False(assembly.IsDirty);
		Assert.False(assembly.HasInMemoryEdits);
		Assert.Null(assembly.GetInMemoryModuleBytes());
		Assert.Same(assembly, vm.Workspace.FindByPath(targetPath));
		Assert.Null(vm.Workspace.FindByPath(originalPath));
		Assert.Equal(Path.GetFullPath(targetPath), hexDoc.HexDocument.Path);
		Assert.False(hexDoc.HexDocument.IsDirty);
		Assert.False(hexDoc.IsModified);
		Assert.False(vm.IsDocumentOpen(decompiled));
		var refreshed = vm.AllDocuments.Single(d => !ReferenceEquals(d, hexDoc) && ReferenceEquals(d.Assembly, assembly) && d.Kind == CodeDocumentKind.CSharp);
		Assert.Contains("EnSpy.SampleLibrary", refreshed.Text);
		Assert.Contains(vm.Explorer.Roots, r => ReferenceEquals(r.Node.Assembly, assembly));
		Assert.False(vm.UndoMetadataEditCommand.CanExecute(null));
	}

	[AvaloniaFact]
	public async Task SaveHex_InvalidModule_FailureLeavesAssemblyPathStateAndDocumentDirty()
	{
		using var session = new Session();
		var vm = session.Vm;
		var assembly = await session.LoadSampleCopyAsync("HexInvalid.dll");
		var originalPath = assembly.Path;
		var hexDoc = await vm.OpenHexAsync(assembly, forceNewTab: true);
		Assert.NotNull(hexDoc);
		var bytes = hexDoc!.HexDocument!.Bytes;
		Assert.True(hexDoc.HexDocument.SetByte(0, 0));
		Assert.True(hexDoc.HexDocument.SetByte(1, 0));
		Assert.True(hexDoc.HexDocument.IsDirty);
		var targetPath = Path.Combine(session.TempDir, "InvalidTarget.dll");

		Assert.False(await vm.SaveHexDocumentToPathAsync(hexDoc, targetPath));

		Assert.False(File.Exists(targetPath));
		Assert.Equal(Path.GetFullPath(originalPath), assembly.Path);
		Assert.Same(assembly, vm.Workspace.FindByPath(originalPath));
		Assert.False(assembly.IsDirty);
		Assert.False(assembly.HasInMemoryEdits);
		Assert.Equal(Path.GetFullPath(originalPath), hexDoc.HexDocument.Path);
		Assert.True(hexDoc.HexDocument.IsDirty);
		Assert.True(hexDoc.IsModified);
	}

	private static async Task<CodeDocumentViewModel?> OpenResourceElementDocAsync(MainWindowViewModel vm, LoadedAssembly assembly, string resourceName, string elementName)
	{
		var node = FindElementNode(assembly, resourceName, elementName);
		Assert.NotNull(node);
		vm.Explorer.SelectNode(node!);
		await vm.OpenNodeAsync(node!, null, recordHistory: false);
		await WaitUntilAsync(() => vm.ActiveDocument?.Node == node, "resource element document did not open.");
		return vm.ActiveDocument;
	}
}
