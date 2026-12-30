using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class EditCodeWindowTests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
    private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

    private sealed class TestSession : IDisposable
    {
        public string ProfileDirectory { get; }
        public SettingsService Settings { get; }
        public HeadlessDialogService Dialogs { get; }
        public MainWindowViewModel Vm { get; }
        public MainWindow Window { get; }

        public TestSession(double width = 1360, double height = 860)
        {
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-editcode-profile-" + Guid.NewGuid().ToString("N"));
            Settings = new SettingsService(ProfileDirectory);
            Dialogs = new HeadlessDialogService();
            Vm = new MainWindowViewModel(Settings, Dialogs);
            Vm.ApplyTheme(ThemeKind.Dark);
            Window = new MainWindow
            {
                DataContext = Vm,
                Width = width,
                Height = height,
            };
            Window.Show();
            Dispatcher.UIThread.RunJobs();
        }

        public void Dispose()
        {
            try
            {
                Window.Close();
            }
            catch
            {
                // The headless test host may already have torn the window down.
            }
            Dispatcher.UIThread.RunJobs();
            try
            {
                if (Directory.Exists(ProfileDirectory))
                    Directory.Delete(ProfileDirectory, recursive: true);
            }
            catch
            {
                // best effort
            }
        }
    }

    private static async Task<LoadedAssembly> LoadSampleAsync(MainWindowViewModel vm)
    {
        var ok = await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false);
        Assert.True(ok);
        return vm.Workspace.Assemblies.Single();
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

    private static async Task WaitReadyAsync(EditCodeWindow window, int timeoutMs = 30000)
    {
        var completed = await Task.WhenAny(window.InitializationTask, Task.Delay(timeoutMs));
        Assert.True(ReferenceEquals(completed, window.InitializationTask),
            "EditCodeWindow initialization timed out.");
        await window.InitializationTask;
        ForceRender(window);
    }

    private static bool TreeContains(TreeNodeViewModel node, string needle)
    {
        if (node.Name.Contains(needle, StringComparison.Ordinal) ||
            node.DisplayName.Contains(needle, StringComparison.Ordinal))
            return true;
        foreach (var child in node.Children)
        {
            if (TreeContains(child, needle))
                return true;
        }
        return false;
    }

    private static Button FindButton(Window window, string content)
    {
        var button = window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => string.Equals(b.Content as string, content, StringComparison.Ordinal));
        Assert.NotNull(button);
        return button!;
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task EditClassWindow_LoadsTaskBoardSource_AndRenders()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
        Assert.NotNull(typeNode);

        var window = new EditCodeWindow(session.Vm, assembly, typeNode!.Token);
        try
        {
            window.Show(session.Window);
            ForceRender(window);
            Assert.Equal(1300, window.Width);
            Assert.Equal(730, window.Height);
            Assert.Equal(500, window.MinWidth);
            Assert.Equal(300, window.MinHeight);

            await WaitReadyAsync(window);
            await window.ViewModel.WaitForAutoCompileAsync();
            ForceRender(window);

            Assert.Contains("Edit Class", window.Title);
            Assert.Contains("TaskBoard", window.Title);
            Assert.Contains($"@{typeNode.Token:X8}", window.Title);
            Assert.Contains("class TaskBoard", window.CodeText);
            Assert.Contains("BuildReportAsync", window.CodeText);
            Assert.True(window.ViewModel.HasSource);
            Assert.True(window.ViewModel.CanCompile);
            Assert.Equal("0 error(s), 0 warning(s)", window.ViewModel.SummaryText);
            Assert.Empty(window.ViewModel.AllDiagnostics);
            Assert.Equal("No diagnostics — code compiles cleanly.", window.ViewModel.EmptyStateText);

            var bytes = CapturePng(window, "edit-code-class");
            Assert.Equal(0x89, bytes[0]);
            Assert.Equal((byte)'P', bytes[1]);
            Assert.True(bytes.Length > 5_000);
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task EditMemberWindow_TitleIncludesMember_AndTargetsMemberLine()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var methodNode = typeNode.GetChildren()
            .First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");

        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token, methodNode.Token);
        try
        {
            window.Show(session.Window);
            await WaitReadyAsync(window);

            Assert.StartsWith("Edit Code - Classify(object) : string", window.Title);
            Assert.Contains($"@{methodNode.Token:X8}", window.Title);
            Assert.DoesNotContain("TaskBoard :", window.Title);
            Assert.Contains("Classify", window.CodeText);
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task EditMemberWindow_ScrollsCaretTargetLineIntoView()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
        try
        {
            window.Show(session.Window);
            await WaitReadyAsync(window);
            window.CodeText = string.Join('\n', Enumerable.Range(1, 220).Select(i => $"// line {i}"));
            ForceRender(window);
            window.SetCaretPosition(190, 4);
            ForceRender(window);

            var editor = window.GetVisualDescendants().OfType<EditableCodeView>().First();
            Assert.Equal(190, editor.GetCaretPosition().Line);
            Assert.True(editor.VerticalScrollOffset > 0,
                $"Editor did not scroll to line 190 (offset {editor.VerticalScrollOffset}).");
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task EditCodeWindow_SecondRequestForDifferentTarget_ReplacesUnmodifiedWindow()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var classify = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");
        var buildReport = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "BuildReportAsync");

        try
        {
            Assert.True(session.Vm.RequestCodeEdit(classify, methodContext: true));
            Dispatcher.UIThread.RunJobs();
            var first = session.Window.ActiveEditCodeWindow;
            Assert.NotNull(first);
            Assert.Equal(classify.Token, first!.ViewModel.MemberToken);

            Assert.True(session.Vm.RequestCodeEdit(buildReport, methodContext: true));
            Dispatcher.UIThread.RunJobs();
            var second = session.Window.ActiveEditCodeWindow;
            Assert.NotNull(second);
            Assert.NotSame(first, second);
            Assert.Equal(buildReport.Token, second!.ViewModel.MemberToken);
            Assert.False(first.IsVisible);
        }
        finally
        {
            session.Window.ActiveEditCodeWindow?.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task EditMemberWindow_JumpsCaretToMemberDeclaration()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var methodNode = typeNode.GetChildren()
            .First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Classify");

        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token, methodNode.Token);
        try
        {
            window.Show(session.Window);
            await WaitReadyAsync(window);
            await window.ViewModel.WaitForAutoCompileAsync();
            ForceRender(window);

            Assert.True(window.ViewModel.TargetLine > 1, $"TargetLine was {window.ViewModel.TargetLine}");
            var caret = window.CaretPositionText;
            var lines = window.CodeText.Replace("\r\n", "\n").Split('\n');
            int caretLine = window.ViewModel.TargetLine;
            Assert.True(caretLine >= 1 && caretLine <= lines.Length, $"caret {caret} out of range");
            Assert.Contains("Classify", lines[caretLine - 1]);
            var editor = window.GetVisualDescendants().OfType<EditableCodeView>().First();
            Assert.Equal(caretLine, editor.GetCaretPosition().Line);
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task CompileErrors_KeepWindowOpen_PopulateDiagnostics_AndFilter()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
        window.Show(session.Window);
        await WaitReadyAsync(window);
        try
        {
            var original = window.CodeText;
            Assert.Contains("public sealed class TaskBoard", original);

            window.CodeText = original.Replace(
                "public sealed class TaskBoard",
                "public sealed class TaskBoard { broken");
            Assert.Contains("broken", window.CodeText);

            var applied = await window.CompileAsync();
            ForceRender(window);

            Assert.False(applied);
            Assert.True(window.IsVisible);
            Assert.Contains("broken", window.CodeText);
            Assert.NotEmpty(window.ViewModel.AllDiagnostics);

            var error = window.ViewModel.AllDiagnostics.FirstOrDefault(d =>
                d.IsError && d.Id.StartsWith("CS", StringComparison.Ordinal) && d.Line > 0);
            Assert.NotNull(error);
            Assert.Contains("error(s)", window.ViewModel.SummaryText);
            Assert.Contains("Compile failed", window.ViewModel.StatusText);
            Assert.NotEmpty(window.ViewModel.Diagnostics);
            Assert.True(window.ViewModel.FilterErrors);
            Assert.Equal(DiagnosticFilter.Errors, window.ViewModel.Filter);

            var radios = window.GetVisualDescendants().OfType<RadioButton>().ToList();
            var allRadio = radios.First(r => (r.Content as string)?.StartsWith("All", StringComparison.Ordinal) == true);
            var errorsRadio = radios.First(r => (r.Content as string)?.StartsWith("Errors", StringComparison.Ordinal) == true);
            var warningsRadio = radios.First(r => (r.Content as string)?.StartsWith("Warnings", StringComparison.Ordinal) == true);
            Assert.True(errorsRadio.IsChecked == true);
            Assert.True(allRadio.IsChecked != true);
            Assert.True(warningsRadio.IsChecked != true);

            // Filtering to warnings hides the errors and shows the empty-filter state.
            warningsRadio.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(DiagnosticFilter.Warnings, window.ViewModel.Filter);
            Assert.True(window.ViewModel.IsEmptyVisible);
            Assert.Equal("No diagnostics match the selected filter.", window.ViewModel.EmptyStateText);
            Assert.Empty(window.ViewModel.Diagnostics);

            allRadio.IsChecked = true;
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(DiagnosticFilter.All, window.ViewModel.Filter);
            Assert.NotEmpty(window.ViewModel.Diagnostics);
            Assert.False(window.ViewModel.IsEmptyVisible);
            Assert.Contains("public sealed class TaskBoard { broken", window.CodeText);

            // The failed compile did not modify the loaded assembly.
            Assert.False(assembly.HasInMemoryEdits);
            CapturePng(window, "edit-code-errors");
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task SuccessfulCompile_AppliesEdit_ClosesWindow_AndRefreshesMainWindow()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
        window.Show(session.Window);
        await WaitReadyAsync(window);

        var original = window.CodeText;
        Assert.Contains("critical: ", original);
        window.CodeText = original.Replace("critical: ", "headless-edited: ");
        Assert.Contains("headless-edited: ", window.CodeText);

        var applied = await window.CompileAsync();
        ForceRender(session.Window);

        Assert.True(applied);
        Assert.False(window.IsVisible);
        Assert.True(assembly.HasInMemoryEdits);

        var typeAfter = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
        Assert.NotNull(typeAfter);
        var decompiled = session.Vm.Workspace.Decompiler.Decompile(
            assembly, typeAfter!.Token, DecompilerLanguage.CSharp);
        Assert.Null(decompiled.Error);
        Assert.Contains("headless-edited: ", decompiled.Text);

        Assert.Single(session.Vm.Explorer.Roots);
        Assert.NotNull(session.Vm.Explorer.SelectedNode);
        Assert.Same(assembly, session.Vm.Explorer.Roots[0].Node.Assembly);
        Assert.Contains(session.Vm.Output.Entries, e =>
            e.Level == OutputLevel.Success &&
            e.Message.Contains("Compiled and applied C#", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public async Task AddClassMode_AddsNewType_AndUpdatesExplorer()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);

        var window = new EditCodeWindow(session.Vm, assembly, "DnSpy.SampleLibrary", "ExtraHelpers");
        window.Show(session.Window);
        await WaitReadyAsync(window);

        try
        {
            Assert.StartsWith("Add Class - ", window.Title);
            Assert.Contains("DnSpy.SampleLibrary (1.0.0.0)", window.Title);

            window.CodeText =
                "namespace DnSpy.SampleLibrary\n" +
                "{\n" +
                "    public static class ExtraHelpers\n" +
                "    {\n" +
                "        public static int Add(int a, int b) => a + b;\n" +
                "    }\n" +
                "}\n";

            var applied = await window.CompileAsync();
            ForceRender(session.Window);

            Assert.True(applied);
            Assert.False(window.IsVisible);
            Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.ExtraHelpers"));
            Assert.True(assembly.HasInMemoryEdits);

            session.Vm.Explorer.ExpandAll();
            Assert.Single(session.Vm.Explorer.Roots);
            Assert.True(TreeContains(session.Vm.Explorer.Roots[0], "ExtraHelpers"));
        }
        finally
        {
            if (!window.IsVisible)
                window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task UndoRedo_AndRestoreOriginalCode_WorkInEditor()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;

        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
        window.Show(session.Window);
        await WaitReadyAsync(window);
        try
        {
            var original = window.CodeText;
            var editor = window.GetVisualDescendants().OfType<EditableCodeView>().First();
            var undoButton = FindButton(window, "Undo");
            var redoButton = FindButton(window, "Redo");
            var restoreButton = FindButton(window, "Restore original code");

            Assert.False(restoreButton.IsEnabled);

            editor.GoToLine(1);
            editor.InsertTextAtCaret("// headless edit\n");
            ForceRender(window);
            var edited = window.CodeText;
            Assert.NotEqual(original, edited);
            Assert.True(window.ViewModel.IsModified);
            Assert.True(restoreButton.IsEnabled);
            Assert.True(undoButton.IsEnabled);

            Click(undoButton);
            Assert.Equal(original, window.CodeText);
            Assert.True(redoButton.IsEnabled);

            Click(redoButton);
            Assert.Equal(edited, window.CodeText);

            Click(restoreButton);
            Assert.Equal(original, window.CodeText);
            Assert.False(window.ViewModel.IsModified);
            Assert.False(restoreButton.IsEnabled);
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task VisualBasic_EditClassWindow_LoadsCompilesAppliesAndRenders()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem");
        Assert.NotNull(typeNode);

        // MainWindow VB commands emit VisualBasic code-edit requests.
        var requests = new List<MainWindowViewModel.CodeEditRequest>();
        session.Vm.CodeEditRequested += (_, req) => requests.Add(req);
        session.Vm.Explorer.SelectNode(typeNode!);
        Dispatcher.UIThread.RunJobs();
        session.Vm.EditClassVBCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(requests, r => r.Language == DecompilerLanguage.VisualBasic && r.TypeToken == typeNode!.Token && !r.IsAddType);
        requests.Clear();
        var methodNode = typeNode!.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "IsOverdue");
        session.Vm.Explorer.SelectNode(methodNode);
        Dispatcher.UIThread.RunJobs();
        session.Vm.EditMethodVBCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(requests, r => r.Language == DecompilerLanguage.VisualBasic && r.MemberToken == methodNode.Token);
        requests.Clear();
        session.Vm.EditAssemblyAttributesVBCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Contains(requests, r => r.Language == DecompilerLanguage.VisualBasic && r.EditAssembly);

        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token, language: DecompilerLanguage.VisualBasic);
        try
        {
            window.Show(session.Window);
            ForceRender(window);
            await WaitReadyAsync(window);
            await window.ViewModel.WaitForAutoCompileAsync();
            ForceRender(window);

            Assert.True(window.ViewModel.IsVisualBasic);
            Assert.Equal(DecompilerLanguage.VisualBasic, window.ViewModel.Language);
            Assert.Equal(DnSpy.Core.Text.CodeLanguage.VisualBasic, window.ViewModel.EditorCodeLanguage);
            Assert.Equal("main.vb", window.ViewModel.SourceFileName);
            Assert.Equal("main.g.vb", window.ViewModel.GeneratedFileName);
            Assert.Equal("VB", window.ViewModel.LanguageDisplayName);
            Assert.Contains("(VB)", window.ViewModel.ModeDescription);
            Assert.Contains("VB", window.ViewModel.ModeShortText);
            Assert.Contains("Class WorkItem", window.CodeText, StringComparison.OrdinalIgnoreCase);
            Assert.True(window.ViewModel.HasSource);
            Assert.True(window.ViewModel.CanCompile);
            Assert.DoesNotContain(window.ViewModel.AllDiagnostics, d => d.IsError);

            var bytes = CapturePng(window, "visual-basic-edit-class-window");
            Assert.True(bytes.Length > 10_000);

            var edited = window.CodeText;
            var endClass = edited.LastIndexOf("End Class", StringComparison.OrdinalIgnoreCase);
            Assert.True(endClass > 0);
            edited = edited.Insert(endClass,
                "    Public Function VbHeadlessParity() As Integer\n" +
                "        Return 123\n" +
                "    End Function\n");
            window.CodeText = edited;
            Assert.Contains("VbHeadlessParity", window.CodeText);
            var applied = await window.CompileAsync();
            ForceRender(session.Window);
            Thread.Sleep(1);
            Dispatcher.UIThread.RunJobs();
            Assert.True(applied, window.ViewModel.StatusText + " " + window.ViewModel.SummaryText);
            Assert.Contains(session.Vm.Output.Entries, e =>
                e.Level == OutputLevel.Success &&
                e.Message.Contains("Compiled and applied Visual Basic", StringComparison.Ordinal));
            var updated = assembly.Module.GetTypes().First(t => t.Name == "WorkItem");
            Assert.Contains(updated.Methods, m => m.Name == "VbHeadlessParity");
        }
        finally
        {
            if (window.IsVisible)
                window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

}
