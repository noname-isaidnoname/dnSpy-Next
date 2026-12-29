using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class NavigationAndEditCommandsTests
{
	private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;

	private static async Task<MainWindowViewModel> CreateVmWithSampleAsync()
	{
		var profile = Path.Combine(Path.GetTempPath(), "dnspy-next-test-profile-" + Guid.NewGuid().ToString("N"));
		var settings = new SettingsService(profile);
		var vm = new MainWindowViewModel(settings, new HeadlessDialogService());
		vm.ApplyTheme(ThemeKind.Dark);
		var ok = await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false);
		Assert.True(ok);
		_ = profile;
		return vm;
	}

	private static (int Line, int Column) FindPosition(string text, string needle, int offsetInNeedle = 0)
	{
		var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
		for (int line = 0; line < lines.Length; line++) {
			int index = lines[line].IndexOf(needle, StringComparison.Ordinal);
			if (index >= 0)
				return (line, index + offsetInNeedle);
		}
		throw new InvalidOperationException($"Needle '{needle}' not found.");
	}

	[AvaloniaFact]
	public async Task NavigateToSymbolAsync_LocalParameter_RequestsCaretMoveInSameDocument()
	{
		var vm = await CreateVmWithSampleAsync();
		try {
			var assembly = vm.Workspace.Assemblies.Single();
			var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var doc = await vm.OpenEntityAsync(assembly, type, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			var pos = FindPosition(doc!.Text, "repository ?? throw");
			int requestLine = 0;
			doc.CaretNavigationRequested += (_, p) => requestLine = p.Line;

			var ok = await vm.NavigateToSymbolAsync(doc, pos.Line, pos.Column);
			Assert.True(ok);
			Assert.Contains("Go to definition", vm.StatusMessage);
			Assert.Contains("line", vm.StatusMessage);
			Assert.True(requestLine > 0);
			Assert.Same(doc, vm.ActiveDocument);
			Dispatcher.UIThread.RunJobs();
		}
		finally {
		}
	}

	[AvaloniaFact]
	public async Task NavigateToSymbolAsync_MemberUsage_OpensDefinition()
	{
		var vm = await CreateVmWithSampleAsync();
		try {
			var assembly = vm.Workspace.Assemblies.Single();
			var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var doc = await vm.OpenEntityAsync(assembly, type, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			var pos = FindPosition(doc!.Text, "StreamAsync(");

			var ok = await vm.NavigateToSymbolAsync(doc, pos.Line, pos.Column);
			Assert.True(ok);
			Assert.Contains("Go to definition", vm.StatusMessage);
			Assert.Contains("StreamAsync", vm.StatusMessage);
			Dispatcher.UIThread.RunJobs();
		}
		finally {
		}
	}

	[AvaloniaFact]
	public async Task EditMethodCommand_UsesMemberAtCaret_InWholeTypeDocument()
	{
		var vm = await CreateVmWithSampleAsync();
		try {
			var assembly = vm.Workspace.Assemblies.Single();
			var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var doc = await vm.OpenEntityAsync(assembly, type, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			// Explorer selection stays on the type; the caret is inside Classify.
			vm.Explorer.SelectNode(type);
			var pos = FindPosition(doc!.Text, "Classify(object");
			doc.CaretLine = pos.Line + 1;
			doc.CaretColumn = pos.Column + 1;
			Dispatcher.UIThread.RunJobs();

			var requests = new List<MainWindowViewModel.CodeEditRequest>();
			vm.CodeEditRequested += (_, r) => requests.Add(r);
			Assert.True(vm.EditMethodCSharpCommand.CanExecute(null),
				"Edit Method should be available from the caret member in a whole-type document");
			vm.EditMethodCSharpCommand.Execute(null);
			var classify = type.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
			var request = Assert.Single(requests);
			Assert.Equal(classify.Token, request.MemberToken);
			Assert.Equal(type.Token, request.TypeToken);
		}
		finally {
			vm.Workspace.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task EditMethodCommand_DoesNotUseCaretMemberFromDifferentType()
	{
		var vm = await CreateVmWithSampleAsync();
		try {
			var assembly = vm.Workspace.Assemblies.Single();
			var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var workItem = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")!;
			var doc = await vm.OpenEntityAsync(assembly, taskBoard, DecompilerLanguage.CSharp);
			Assert.NotNull(doc);
			var pos = FindPosition(doc!.Text, "Classify(object");
			doc.CaretLine = pos.Line + 1;
			doc.CaretColumn = pos.Column + 1;
			vm.Explorer.SelectNode(workItem);
			Dispatcher.UIThread.RunJobs();

			Assert.False(vm.EditMethodCSharpCommand.CanExecute(null),
				"Edit Method must not target another type's caret member when a different type is selected");
			var requests = new List<MainWindowViewModel.CodeEditRequest>();
			vm.CodeEditRequested += (_, r) => requests.Add(r);
			Assert.True(vm.EditClassCSharpCommand.CanExecute(null));
			vm.EditClassCSharpCommand.Execute(null);
			var request = Assert.Single(requests);
			Assert.Equal(workItem.Token, request.TypeToken);
			Assert.Null(request.MemberToken);
		}
		finally {
			vm.Workspace.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task DeferredStartupRestore_DoesNotResetSelectionAfterAssemblyOpened()
	{
		var profile = Path.Combine(Path.GetTempPath(), "dnspy-next-test-profile-" + Guid.NewGuid().ToString("N"));
		var settings = new SettingsService(profile);
		settings.Current.SavedAssemblies.Add(SampleAssemblyPath);
		var vm = new MainWindowViewModel(settings, new HeadlessDialogService());
		try
		{
			var opened = await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false);
			Assert.True(opened);
			var assembly = vm.Workspace.Assemblies.Single();
			var taskBoard = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			Assert.NotNull(vm.Explorer.SelectNode(taskBoard));

			var restore = typeof(MainWindowViewModel).GetMethod(
				"RestoreSessionOnStartupAsync",
				System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!;
			await (Task)restore.Invoke(vm, null)!;

			Assert.Equal(taskBoard.Token, vm.Explorer.SelectedNode?.Node.Token);
			Assert.Single(vm.Workspace.Assemblies);
		}
		finally
		{
			vm.Workspace.Dispose();
		}
	}

	[AvaloniaFact]
	public async Task RequestCodeEdit_DistinguishesClassMethodAndAddMembers()
	{
		var vm = await CreateVmWithSampleAsync();
		try {
			var assembly = vm.Workspace.Assemblies.Single();
			var type = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
			var method = type.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
			int typeToken = type.Token;
			int methodToken = method.Token;

			var requests = new List<MainWindowViewModel.CodeEditRequest>();
			vm.CodeEditRequested += (_, r) => requests.Add(r);

			// Edit Class on a type opens the full class.
			Assert.True(vm.RequestCodeEdit(type, methodContext: false));
			// Edit Class on a member still opens the full declaring class, not the method skeleton.
			Assert.True(vm.RequestCodeEdit(method, methodContext: false));
			// Edit Method on a member opens the partial method skeleton.
			Assert.True(vm.RequestCodeEdit(method, methodContext: true));
			// Edit Method on a type is rejected (Edit Class should be used).
			Assert.False(vm.RequestCodeEdit(type, methodContext: true));

			Assert.Equal(3, requests.Count);
			Assert.Equal((typeToken, (int?)null, false), (requests[0].TypeToken, requests[0].MemberToken, requests[0].AddMembersOnly));
			Assert.Equal((typeToken, (int?)null, false), (requests[1].TypeToken, requests[1].MemberToken, requests[1].AddMembersOnly));
			Assert.Equal((typeToken, (int?)methodToken, false), (requests[2].TypeToken, requests[2].MemberToken, requests[2].AddMembersOnly));

			// Add Class Members on a type or member targets the declaring type with AddMembersOnly.
			Assert.True(vm.RequestAddClassMembers(type));
			Assert.True(vm.RequestAddClassMembers(method));
			Assert.Equal(5, requests.Count);
			Assert.True(requests[3].AddMembersOnly);
			Assert.Equal(typeToken, requests[3].TypeToken);
			Assert.Null(requests[3].MemberToken);
			Assert.True(requests[4].AddMembersOnly);
			Assert.Equal(typeToken, requests[4].TypeToken);
			Assert.Null(requests[4].MemberToken);
			Dispatcher.UIThread.RunJobs();
		}
		finally {
		}
	}
}
