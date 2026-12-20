using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class CSharpCompletionUiTests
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
            ProfileDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-completion-profile-" + Guid.NewGuid().ToString("N"));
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

    private static void ForceRender(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private static Window ShowWindow(Control content)
    {
        var window = new Window
        {
            Width = 760,
            Height = 460,
            Content = content,
        };
        window.Show();
        ForceRender(window);
        return window;
    }

    private static void CloseWindow(Window window)
    {
        try
        {
            window.Close();
        }
        catch
        {
            // The headless test host may already have torn the window down.
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static EditableCodeView FindView(Window window)
    {
        var view = window.GetVisualDescendants().OfType<EditableCodeView>().FirstOrDefault();
        Assert.NotNull(view);
        return view!;
    }

    private static TextEditor FindEditor(EditableCodeView view)
    {
        var editor = view.GetVisualDescendants().OfType<TextEditor>().FirstOrDefault();
        Assert.NotNull(editor);
        return editor!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 15000)
    {
        var deadline = Environment.TickCount64 + timeoutMs;
        while (!condition())
        {
            if (Environment.TickCount64 >= deadline)
                Assert.Fail(message);
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(5);
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static int OffsetOf(string text, int line, int column)
    {
        int currentLine = 1;
        int lineStart = 0;
        int i = 0;
        while (currentLine < line && i < text.Length)
        {
            if (text[i] == '\r')
            {
                if (i + 1 < text.Length && text[i + 1] == '\n')
                    i++;
                i++;
                currentLine++;
                lineStart = i;
            }
            else if (text[i] == '\n')
            {
                i++;
                currentLine++;
                lineStart = i;
            }
            else
            {
                i++;
            }
        }
        int lineEnd = lineStart;
        while (lineEnd < text.Length && text[lineEnd] != '\r' && text[lineEnd] != '\n')
            lineEnd++;
        return lineStart + Math.Clamp(column - 1, 0, lineEnd - lineStart);
    }

    private static (int Line, int Column) FindEndPosition(string text, string needle)
    {
        int index = text.LastIndexOf(needle, StringComparison.Ordinal);
        Assert.True(index >= 0, $"Needle '{needle}' not found.");
        int end = index + needle.Length;
        int line = 1;
        int lastNewline = -1;
        for (int i = 0; i < end; i++)
        {
            if (text[i] == '\n')
            {
                line++;
                lastNewline = i;
            }
        }
        int column = end - lastNewline;
        return (line, column);
    }

    private static (int Start, int Length) GetIdentifierPrefixRange(CompletionRequest request)
    {
        int offset = OffsetOf(request.Text, request.Line, request.Column);
        int start = Math.Clamp(offset, 0, request.Text.Length);
        while (start > 0 && (char.IsLetterOrDigit(request.Text[start - 1]) || request.Text[start - 1] == '_'))
            start--;
        return (start, Math.Clamp(offset, 0, request.Text.Length) - start);
    }

    private static IReadOnlyList<CSharpCompletionItem> BuildItems(
        CompletionRequest request,
        params (string Name, string Kind, string? Description)[] candidates)
    {
        var (start, length) = GetIdentifierPrefixRange(request);
        var prefix = request.Text.Substring(start, length);
        var items = new List<CSharpCompletionItem>();
        foreach (var (name, kind, description) in candidates)
        {
            if (prefix.Length > 0 && !name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;
            var display = kind is "Method" or "ExtensionMethod" ? name + "()" : name;
            items.Add(new CSharpCompletionItem(display, name, kind, description, start, length, 0));
        }
        return items;
    }

    private static KeyEventArgs MakeKey(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        new()
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers,
            PhysicalKey = PhysicalKey.None,
        };

    private static async Task<LoadedAssembly> LoadSampleAsync(MainWindowViewModel vm)
    {
        var ok = await vm.OpenAssemblyAsync(SampleAssemblyPath, showErrors: false);
        Assert.True(ok);
        return vm.Workspace.Assemblies.Single();
    }

    private static async Task WaitReadyAsync(EditCodeWindow window, int timeoutMs = 30000)
    {
        var completed = await Task.WhenAny(window.InitializationTask, Task.Delay(timeoutMs));
        Assert.True(ReferenceEquals(completed, window.InitializationTask),
            "EditCodeWindow initialization timed out.");
        await window.InitializationTask;
        ForceRender(window);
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

    private static void PressKey(TopLevel topLevel, Key key, PhysicalKey physicalKey, RawInputModifiers modifiers = RawInputModifiers.None)
    {
        topLevel.KeyPress(key, modifiers, physicalKey, null);
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public async Task Typing_Triggers_Debounced_Completion_And_Filters_As_Prefix_Grows()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.CSharp,
            Text = "var x = ",
            CompletionProvider = (request, _) =>
            {
                var items = BuildItems(request,
                    ("alpha", "Local", "local variable"),
                    ("alpine", "Keyword", "keyword"),
                    ("beta", "Field", "field"));
                return Task.FromResult(items);
            },
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            view.FocusEditor();
            editor.CaretOffset = editor.Document.TextLength;

            editor.TextArea.PerformTextInput("a");
            Assert.False(view.IsCompletionOpen);
            await WaitUntilAsync(() => view.IsCompletionOpen, "Typing 'a' should open completion after the debounce.");
            Assert.Equal("var x = a", view.Text);
            Assert.Equal(2, view.CompletionItems.Count);
            Assert.Contains(view.CompletionItems, i => i.InsertionText == "alpha" && i.Kind == "Local");
            Assert.Contains(view.CompletionItems, i => i.InsertionText == "alpine" && i.Kind == "Keyword");
            Assert.Equal(0, view.SelectedCompletionIndex);
            Assert.True(view.CompletionPopup.IsOpen);

            editor.TextArea.PerformTextInput("l");
            await WaitUntilAsync(
                () => view.IsCompletionOpen && view.CompletionItems.Count == 2 && view.CompletionItems.All(i => i.InsertionText.StartsWith("al", StringComparison.OrdinalIgnoreCase)),
                "Typing 'l' should refresh the list for prefix 'al'.");
            Assert.Equal("var x = al", view.Text);

            // Typing a prefix with no matches closes the popup.
            editor.TextArea.PerformTextInput("z");
            await WaitUntilAsync(() => !view.IsCompletionOpen, "A prefix with no matches should close the popup.");
            Assert.Empty(view.CompletionItems);
            Assert.False(view.CompletionPopup.IsOpen);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task Explicit_Trigger_Works_With_Empty_Prefix_And_Suppresses_AutoTrigger_In_String_Or_Comment()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        int providerCalls = 0;
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.CSharp,
            Text = "var s = \"\";\n// comment\n",
            CompletionProvider = (request, _) =>
            {
                providerCalls++;
                return Task.FromResult(BuildItems(request,
                    ("System", "Namespace", "namespace System"),
                    ("Math", "Class", "type System.Math")));
            },
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            view.FocusEditor();

            // Explicit trigger inside a string literal still works (Ctrl+Space semantics, empty prefix).
            int stringCaret = view.Text!.IndexOf("\"\"", StringComparison.Ordinal) + 1;
            editor.CaretOffset = stringCaret;
            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.Equal(2, view.CompletionItems.Count);
            Assert.True(providerCalls >= 1);
            view.CloseCompletion();
            Assert.False(view.IsCompletionOpen);

            // Auto-trigger while typing inside a string or comment is suppressed.
            providerCalls = 0;
            editor.CaretOffset = stringCaret;
            editor.TextArea.PerformTextInput("x");
            await Task.Delay(250);
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.IsCompletionOpen);
            Assert.Equal(0, providerCalls);

            int commentEnd = view.Text!.IndexOf("// comment", StringComparison.Ordinal) + "// comment".Length;
            editor.CaretOffset = commentEnd;
            editor.TextArea.PerformTextInput("y");
            await Task.Delay(250);
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.IsCompletionOpen);
            Assert.Equal(0, providerCalls);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task Navigation_Enter_And_Tab_Accept_Replace_Prefix_And_Preserve_Undo()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.CSharp,
            Text = "var x = _re",
            CompletionProvider = (request, _) => Task.FromResult(BuildItems(request,
                ("_repository", "Field", "DnSpy.SampleLibrary.TaskBoard"),
                ("_reset", "Method", "DnSpy.SampleLibrary.TaskBoard"),
                ("_result", "Local", "local variable"))),
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            view.FocusEditor();
            editor.CaretOffset = editor.Document.TextLength;
            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.Equal(3, view.CompletionItems.Count);
            Assert.Equal(0, view.SelectedCompletionIndex);

            var down = MakeKey(Key.Down);
            Assert.True(view.HandleCompletionKey(down));
            Assert.True(down.Handled);
            Assert.Equal(1, view.SelectedCompletionIndex);

            var downAgain = MakeKey(Key.Down);
            Assert.True(view.HandleCompletionKey(downAgain));
            Assert.Equal(2, view.SelectedCompletionIndex);

            var up = MakeKey(Key.Up);
            Assert.True(view.HandleCompletionKey(up));
            Assert.Equal(1, view.SelectedCompletionIndex);

            var enter = MakeKey(Key.Enter);
            Assert.True(view.HandleCompletionKey(enter));
            Assert.True(enter.Handled);
            Assert.False(view.IsCompletionOpen);
            Assert.Equal("var x = _reset", view.Text);
            Assert.True(view.CanUndo);

            view.Undo();
            Assert.Equal("var x = _re", view.Text);

            // Reopen and accept with Tab. The MRU selects the last accepted item (_reset);
            // explicitly select the first item to keep exercising prefix replacement.
            editor.CaretOffset = editor.Document.TextLength;
            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            view.SelectCompletion(0);
            var tab = MakeKey(Key.Tab);
            Assert.True(view.HandleCompletionKey(tab));
            Assert.True(tab.Handled);
            Assert.False(view.IsCompletionOpen);
            Assert.Equal("var x = _repository", view.Text);
            Assert.Equal(view.Text!.Length, editor.CaretOffset);
            Assert.True(editor.TextArea.IsKeyboardFocusWithin, "Accepting completion should keep focus in the editor.");

            // Acceptance does not immediately reopen the popup.
            await Task.Delay(250);
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.IsCompletionOpen);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task Escape_Dismisses_Popup_Only_And_Mouse_Click_Accepts_Item()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.CSharp,
            Text = "var x = _r",
            CompletionProvider = (request, _) => Task.FromResult(BuildItems(request,
                ("_repository", "Field", "DnSpy.SampleLibrary.TaskBoard"),
                ("_reset", "Method", "DnSpy.SampleLibrary.TaskBoard"))),
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            view.FocusEditor();
            editor.CaretOffset = editor.Document.TextLength;
            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.Equal(2, view.CompletionItems.Count);

            var escape = MakeKey(Key.Escape);
            Assert.True(view.HandleCompletionKey(escape));
            Assert.True(escape.Handled);
            Assert.False(view.IsCompletionOpen);
            Assert.Empty(view.CompletionItems);

            // Reopen and accept the second item via a headless pointer click on its row.
            editor.CaretOffset = editor.Document.TextLength;
            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            ForceRender(window);
            Assert.True(view.CompletionRows.Count >= 2);
            var row = view.CompletionRows[1];
            Assert.True(row.Bounds.Width > 0 && row.Bounds.Height > 0, "Popup row should be laid out for pointer input.");
            var origin = row.TranslatePoint(new Point(12, row.Bounds.Height / 2), window);
            Assert.NotNull(origin);
            window.MouseDown(origin!.Value, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(origin.Value, MouseButton.Left, RawInputModifiers.None);
            ForceRender(window);
            Assert.Equal("var x = _reset", view.Text);
            Assert.False(view.IsCompletionOpen);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task Stale_Response_Is_Ignored_When_Request_Is_Superseded()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var requests = new List<(CompletionRequest Request, TaskCompletionSource<IReadOnlyList<CSharpCompletionItem>> Tcs)>();
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.CSharp,
            Text = "",
            CompletionProvider = (request, _) =>
            {
                var tcs = new TaskCompletionSource<IReadOnlyList<CSharpCompletionItem>>(TaskCreationOptions.RunContinuationsAsynchronously);
                requests.Add((request, tcs));
                return tcs.Task;
            },
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            view.FocusEditor();
            editor.CaretOffset = 0;
            editor.TextArea.PerformTextInput("a");
            await WaitUntilAsync(() => requests.Count == 1, "First request should start after debounce.");
            var first = requests[0];

            editor.TextArea.PerformTextInput("b");
            await WaitUntilAsync(() => requests.Count == 2, "Second request should supersede the first.");
            var second = requests[1];
            Assert.Equal("ab", second.Request.Text);

            second.Tcs.SetResult(BuildItems(second.Request, ("abSymbol", "Local", "local variable")));
            await WaitUntilAsync(() => view.IsCompletionOpen, "Second response should open the popup.");
            Assert.Single(view.CompletionItems);
            Assert.Equal("abSymbol", view.CompletionItems[0].InsertionText);

            // Complete the stale first request; it must be ignored.
            first.Tcs.SetResult(BuildItems(first.Request, ("aOld", "Local", "local variable")));
            for (int i = 0; i < 10; i++)
            {
                Dispatcher.UIThread.RunJobs();
                await Task.Delay(5);
            }
            Dispatcher.UIThread.RunJobs();
            Assert.True(view.IsCompletionOpen);
            Assert.Single(view.CompletionItems);
            Assert.Equal("abSymbol", view.CompletionItems[0].InsertionText);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task Standalone_Keyboard_CtrlSpace_UpDown_And_Enter_Route_Through_View()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.CSharp,
            Text = "var x = ",
            CompletionProvider = (request, _) => Task.FromResult(BuildItems(request,
                ("alpha", "Local", "local variable"),
                ("alpine", "Keyword", "keyword"))),
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            editor.CaretOffset = editor.Document.TextLength;
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();

            PressKey(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await WaitUntilAsync(() => view.IsCompletionOpen, "Ctrl+Space should trigger completion through the editor key handler.");
            Assert.Equal(2, view.CompletionItems.Count);
            Assert.Equal(0, view.SelectedCompletionIndex);

            PressKey(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, view.SelectedCompletionIndex);
            PressKey(window, Key.Up, PhysicalKey.ArrowUp);
            Assert.Equal(0, view.SelectedCompletionIndex);
            PressKey(window, Key.Down, PhysicalKey.ArrowDown);
            Assert.Equal(1, view.SelectedCompletionIndex);

            PressKey(window, Key.Enter, PhysicalKey.Enter);
            Assert.False(view.IsCompletionOpen);
            Assert.Equal("var x = alpine", view.Text);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task Popup_Renders_Readably_In_Light_Blue_And_Dark_Themes()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.CSharp,
            Text = "var x = ",
            CompletionProvider = (request, _) => Task.FromResult(BuildItems(request,
                ("DoWork", "Method", "DnSpy.SampleLibrary.TaskBoard"),
                ("Title", "Property", "DnSpy.SampleLibrary.WorkItem"),
                ("item", "Local", "local variable"),
                ("Cancel", "Keyword", "keyword"),
                ("TaskBoard", "Class", "type DnSpy.SampleLibrary.TaskBoard"))),
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            editor.CaretOffset = editor.Document.TextLength;
            view.FocusEditor();
            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);

            ThemeManager.Apply(ThemeKind.Light);
            ForceRender(window);
            CapturePng(window, "completion-popup-light");

            ThemeManager.Apply(ThemeKind.Blue);
            ForceRender(window);
            CapturePng(window, "completion-popup-blue");

            ThemeManager.Apply(ThemeKind.Dark);
            ForceRender(window);
            CapturePng(window, "completion-popup-dark");
            Assert.True(view.IsCompletionOpen);
        }
        finally
        {
            ThemeManager.Apply(ThemeKind.Dark);
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task No_Provider_IL_Editor_Never_Opens_Completion()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.IL,
            Text = "ldstr \"hello\"\nret",
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            view.FocusEditor();
            editor.CaretOffset = editor.Document.TextLength;
            editor.TextArea.PerformTextInput(".");
            await Task.Delay(250);
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.IsCompletionOpen);
            Assert.Empty(view.CompletionItems);
            Assert.False(view.CompletionPopup.IsOpen);

            await view.TriggerCompletionAsync();
            Assert.False(view.IsCompletionOpen);

            var ctrlSpace = MakeKey(Key.Space, KeyModifiers.Control);
            view.RaiseEvent(ctrlSpace);
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.IsCompletionOpen);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task EditClassWindow_CtrlSpace_Completes_Repository_Members_And_Enter_Inserts()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
        Assert.NotNull(typeNode);

        var window = new EditCodeWindow(session.Vm, assembly, typeNode!.Token);
        try
        {
            window.Show(session.Window);
            await WaitReadyAsync(window);
            ForceRender(window);

            var original = window.CodeText;
            int lastBrace = original.LastIndexOf('}');
            Assert.True(lastBrace > 0);
            var probe =
                "\n    private void CompletionProbe()\n" +
                "    {\n" +
                "        _repository.Ad\n" +
                "    }\n";
            window.CodeText = original.Insert(lastBrace, probe);
            ForceRender(window);

            var view = FindView(window);
            var editor = FindEditor(view);
            var caret = FindEndPosition(window.CodeText, "_repository.Ad");
            view.GoToLine(caret.Line);
            ForceRender(window);
            editor.Select(OffsetOf(window.CodeText, caret.Line, caret.Column), 0);
            editor.CaretOffset = OffsetOf(window.CodeText, caret.Line, caret.Column);
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();

            // Trigger via the real Ctrl+Space key path through the window.
            PressKey(window, Key.Space, PhysicalKey.Space, RawInputModifiers.Control);
            await WaitUntilAsync(
                () => view.IsCompletionOpen && view.CompletionItems.Any(i => i.InsertionText == "AddAsync"),
                "Ctrl+Space should open Roslyn completion with ITaskRepository.AddAsync.");
            Assert.Contains(view.CompletionItems, i => i.InsertionText == "AddAsync" && i.Kind == "Method");
            Assert.Contains(view.CompletionItems, i => i.InsertionText == "AddAsync" && i.DisplayText.StartsWith("AddAsync("));

            CapturePng(window, "edit-code-completion-popup");

            var enter = MakeKey(Key.Enter);
            // Send through the window tunnel handler as a real key press would.
            PressKey(window, Key.Enter, PhysicalKey.Enter);
            if (view.IsCompletionOpen)
            {
                // If headless key routing did not target the editor, exercise the same window path directly.
                window.RaiseEvent(enter);
                Dispatcher.UIThread.RunJobs();
            }

            await WaitUntilAsync(() => !view.IsCompletionOpen, "Enter should accept and close the completion popup.");
            Assert.Contains("_repository.AddAsync", window.CodeText);
            Assert.DoesNotContain("_repository.Ad\n", window.CodeText.Replace("\r\n", "\n"));
            var acceptedLine = window.CodeText
                .Replace("\r\n", "\n")
                .Split('\n')
                .First(l => l.Contains("_repository.AddAsync", StringComparison.Ordinal) && l.TrimStart().StartsWith("_repository.", StringComparison.Ordinal));
            Assert.Equal("        _repository.AddAsync", acceptedLine.Replace("\r", ""));
            Assert.True(window.IsVisible);
            Assert.Equal(window.CodeText, view.Text);
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task AddClassMembersWindow_Completion_Sees_Hidden_Context_Fields()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
        Assert.NotNull(typeNode);

        var window = new EditCodeWindow(session.Vm, assembly, typeNode!.Token, memberToken: null, addMembersOnly: true);
        try
        {
            window.Show(session.Window);
            await WaitReadyAsync(window);
            ForceRender(window);

            Assert.Contains("Add Class Members", window.Title);
            var original = window.CodeText;
            int brace = original.IndexOf('{');
            Assert.True(brace >= 0);
            window.CodeText = original.Insert(brace + 1, "\n        _repo\n");
            ForceRender(window);

            var view = FindView(window);
            var editor = FindEditor(view);
            var caret = FindEndPosition(window.CodeText, "_repo");
            int offset = OffsetOf(window.CodeText, caret.Line, caret.Column);
            view.GoToLine(caret.Line);
            ForceRender(window);
            editor.Select(offset, 0);
            editor.CaretOffset = offset;
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();

            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.Contains(view.CompletionItems, i => i.InsertionText == "_repository" && i.Kind == "Field");

            int index = view.CompletionItems.ToList().FindIndex(i => i.InsertionText == "_repository");
            Assert.True(index >= 0);
            view.SelectCompletion(index);
            view.AcceptCompletion();

            Assert.False(view.IsCompletionOpen);
            Assert.Contains("_repository", window.CodeText);
            Assert.DoesNotContain("_repo_repository", window.CodeText);
            Assert.DoesNotContain("_repository_repository", window.CodeText);
            var acceptedLine = window.CodeText
                .Replace("\r\n", "\n")
                .Split('\n')
                .First(l => l.Contains("_repository", StringComparison.Ordinal));
            Assert.Equal("        _repository", acceptedLine);
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task Escape_Closes_Completion_Popup_But_Keeps_EditCodeWindow_Open()
    {
        using var session = new TestSession();
        var assembly = await LoadSampleAsync(session.Vm);
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
        Assert.NotNull(typeNode);

        var window = new EditCodeWindow(session.Vm, assembly, typeNode!.Token);
        try
        {
            window.Show(session.Window);
            await WaitReadyAsync(window);
            ForceRender(window);

            var original = window.CodeText;
            int lastBrace = original.LastIndexOf('}');
            window.CodeText = original.Insert(lastBrace,
                "\n    private void EscapeProbe()\n    {\n        _repository.\n    }\n");
            ForceRender(window);

            var view = FindView(window);
            var editor = FindEditor(view);
            var caret = FindEndPosition(window.CodeText, "_repository.");
            int offset = OffsetOf(window.CodeText, caret.Line, caret.Column);
            view.GoToLine(caret.Line);
            ForceRender(window);
            editor.Select(offset, 0);
            editor.CaretOffset = offset;
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();

            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.NotEmpty(view.CompletionItems);

            PressKey(window, Key.Escape, PhysicalKey.Escape);
            await WaitUntilAsync(() => !view.IsCompletionOpen, "Escape should dismiss the completion popup.");
            Assert.True(window.IsVisible, "Escape with completion open must not close the Edit Code window.");
            Assert.Contains("EscapeProbe", window.CodeText);

            // Baseline Edit Code: Escape with no popup open does not close the window (data-loss safety).
            PressKey(window, Key.Escape, PhysicalKey.Escape);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible, "Escape with no popup open must not close the Edit Code window.");
            Assert.Contains("EscapeProbe", window.CodeText);
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }
}
