using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.Media.Imaging;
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

public sealed class CompletionParityP0Tests
{
    private sealed class ItemSpec
    {
        public required string Name { get; init; }
        public string Kind { get; init; } = "Local";
        public string? Description { get; init; }
        public string? Signature { get; init; }
        public string? XmlDocumentation { get; init; }
        public string[]? Tags { get; init; }
        public bool IsSuggestionMode { get; init; }
        public CSharpEnterKeyRule EnterKeyRule { get; init; } = CSharpEnterKeyRule.Default;
        public IReadOnlyList<CSharpCommitCharacterRule>? CommitRules { get; init; }
        public string? DisplayText { get; init; }
    }

    private static EditableCodeView CreateView(
        string text,
        Func<CompletionRequest, CancellationToken, Task<IReadOnlyList<CSharpCompletionItem>>>? provider = null,
        Func<CompletionRequest, CancellationToken, Task<CSharpSignatureHelp?>>? signatureProvider = null,
        Func<CompletionRequest, CancellationToken, Task<CSharpQuickInfo?>>? quickInfoProvider = null)
    {
        ThemeManager.Apply(ThemeKind.Dark);
        return new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.CSharp,
            Text = text,
            CompletionProvider = provider,
            SignatureHelpProvider = signatureProvider,
            QuickInfoProvider = quickInfoProvider,
        };
    }

    private static Window ShowView(EditableCodeView view)
    {
        var window = new Window
        {
            Width = 760,
            Height = 460,
            Content = view,
        };
        window.Show();
        ForceRender(window);
        return window;
    }

    private static void ForceRender(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private static void CloseWindow(Window window)
    {
        try
        {
            window.Close();
        }
        catch
        {
            // Headless host may already be torn down.
        }
        Dispatcher.UIThread.RunJobs();
    }

    private static readonly string ArtifactDirectory = Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

    private static void CapturePng(Window window, string name)
    {
        ForceRender(window);
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        Directory.CreateDirectory(ArtifactDirectory);
        var path = Path.Combine(ArtifactDirectory, name + ".png");
        frame!.Save(path, PngBitmapEncoderOptions.Default);
        var bytes = File.ReadAllBytes(path);
        Assert.True(bytes.Length > 5_000, $"Rendered frame '{name}' looks empty ({bytes.Length} bytes).");
    }

    private static TextEditor FindEditor(EditableCodeView view)
    {
        var editor = view.GetVisualDescendants().OfType<TextEditor>().FirstOrDefault();
        Assert.NotNull(editor);
        return editor!;
    }

    private static async Task WaitUntilAsync(Func<bool> condition, string message, int timeoutMs = 8000)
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

    private static (int Start, int Length) PrefixRange(string text, int offset)
    {
        int start = Math.Clamp(offset, 0, text.Length);
        while (start > 0 && (char.IsLetterOrDigit(text[start - 1]) || text[start - 1] == '_'))
            start--;
        return (start, Math.Clamp(offset, 0, text.Length) - start);
    }

    private static Func<CompletionRequest, CancellationToken, Task<IReadOnlyList<CSharpCompletionItem>>> BuildProvider(
        params ItemSpec[] specs)
    {
        return (request, _) =>
        {
            int offset = OffsetOf(request.Text, request.Line, request.Column);
            var (start, length) = PrefixRange(request.Text, offset);
            var prefix = request.Text.Substring(start, length);
            var items = new List<CSharpCompletionItem>();
            foreach (var spec in specs)
            {
                if (prefix.Length > 0 && !spec.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    continue;
                items.Add(new CSharpCompletionItem(
                    spec.DisplayText ?? spec.Name,
                    spec.Name,
                    spec.Kind,
                    spec.Description,
                    start,
                    length,
                    CaretOffset: 0,
                    FilterText: spec.Name,
                    Signature: spec.Signature,
                    XmlDocumentation: spec.XmlDocumentation,
                    IsSuggestionMode: spec.IsSuggestionMode,
                    EnterKeyRule: spec.EnterKeyRule,
                    CommitCharacterRules: spec.CommitRules,
                    Tags: spec.Tags ?? [NormalizeTag(spec.Kind)]));
            }
            return Task.FromResult<IReadOnlyList<CSharpCompletionItem>>(items);
        };
    }

    private static string NormalizeTag(string kind) => kind switch
    {
        "Struct" => "Structure",
        _ => kind,
    };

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

    private static KeyEventArgs MakeKey(Key key, KeyModifiers modifiers = KeyModifiers.None) =>
        new()
        {
            RoutedEvent = InputElement.KeyDownEvent,
            Key = key,
            KeyModifiers = modifiers,
            PhysicalKey = PhysicalKey.None,
        };

    [AvaloniaFact]
    public async Task CompletionPopup_ShowsNameOnly_DescriptionPopup_Filters_And_CommitCharacters()
    {
        var provider = BuildProvider(
            new ItemSpec
            {
                Name = "_repository",
                Kind = "Field",
                Description = "DnSpy.SampleLibrary.TaskBoard",
                Signature = "ITaskRepository DnSpy.SampleLibrary.TaskBoard._repository",
                XmlDocumentation = "The task repository backing field.",
            },
            new ItemSpec
            {
                Name = "_reset",
                Kind = "Method",
                DisplayText = "_reset()",
                Description = "DnSpy.SampleLibrary.TaskBoard",
                Signature = "void DnSpy.SampleLibrary.TaskBoard._reset()",
                Tags = ["Method"],
            },
            new ItemSpec { Name = "_result", Kind = "Local", Signature = "int _result" });
        var view = CreateView("var x = _re", provider);
        var window = ShowView(view);
        try
        {
            var editor = FindEditor(view);
            editor.CaretOffset = editor.Document.TextLength;
            view.FocusEditor();
            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.Equal(3, view.CompletionItems.Count);
            Assert.Equal(0, view.SelectedCompletionIndex);

            // List rows show the bare name with an icon (no parameter list text); the description
            // popup is separate and contains the signature and XML documentation.
            Assert.Equal(16, view.CompletionFilterButtons.Count);
            var firstRowText = string.Join("", view.CompletionRows[0].GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            Assert.Equal("_repository", firstRowText);
            var secondRowText = string.Join("", view.CompletionRows[1].GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
            Assert.Equal("_reset", secondRowText);
            Assert.True(view.IsCompletionDescriptionVisible);
            Assert.Contains("ITaskRepository DnSpy.SampleLibrary.TaskBoard._repository", view.CompletionDescriptionText);
            Assert.Contains("The task repository backing field.", view.CompletionDescriptionText);

            // Category filter toggle restricts the list to matching tags and can be undone.
            Assert.True(view.ToggleCompletionFilter("L"));
            Assert.Single(view.CompletionItems);
            Assert.Equal("_result", view.CompletionItems[0].InsertionText);
            Assert.Equal(0, view.SelectedCompletionIndex);
            Assert.True(view.ToggleCompletionFilter("L"));
            Assert.Equal(3, view.CompletionItems.Count);

            // Typing a commit character commits the selected item and inserts the character.
            editor.TextArea.PerformTextInput(".");
            Assert.Equal("var x = _repository.", view.Text);
            Assert.False(view.IsCompletionOpen);
            view.CloseCompletion();
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task Completion_EnterRules_SuggestionMode_And_CustomCommitCharacters()
    {
        var alwaysProvider = BuildProvider(
            new ItemSpec
            {
                Name = "alpha",
                Kind = "Local",
                Signature = "int alpha",
                EnterKeyRule = CSharpEnterKeyRule.Always,
            });
        var alwaysView = CreateView("var x = a", alwaysProvider);
        var window1 = ShowView(alwaysView);
        try
        {
            FindEditor(alwaysView).CaretOffset = alwaysView.Text!.Length;
            alwaysView.FocusEditor();
            await alwaysView.TriggerCompletionAsync();
            Assert.True(alwaysView.IsCompletionOpen);
            var enter = MakeKey(Key.Enter);
            Assert.False(alwaysView.HandleCompletionKey(enter));
            Assert.False(enter.Handled);
            Assert.False(alwaysView.IsCompletionOpen);
            Assert.Equal("var x = alpha", alwaysView.Text);
        }
        finally
        {
            CloseWindow(window1);
        }

        var neverProvider = BuildProvider(
            new ItemSpec
            {
                Name = "alpha",
                Kind = "Local",
                EnterKeyRule = CSharpEnterKeyRule.Never,
            });
        var neverView = CreateView("var x = a", neverProvider);
        var window2 = ShowView(neverView);
        try
        {
            FindEditor(neverView).CaretOffset = neverView.Text!.Length;
            neverView.FocusEditor();
            await neverView.TriggerCompletionAsync();
            var enter = MakeKey(Key.Enter);
            Assert.True(neverView.HandleCompletionKey(enter));
            Assert.True(enter.Handled);
            Assert.False(neverView.IsCompletionOpen);
            Assert.Equal("var x = alpha", neverView.Text);
        }
        finally
        {
            CloseWindow(window2);
        }

        var suggestionProvider = BuildProvider(
            new ItemSpec { Name = "alpha", Kind = "Local", IsSuggestionMode = true },
            new ItemSpec { Name = "alpine", Kind = "Local", IsSuggestionMode = true });
        var suggestionView = CreateView("var x = a", suggestionProvider);
        var window3 = ShowView(suggestionView);
        try
        {
            FindEditor(suggestionView).CaretOffset = suggestionView.Text!.Length;
            suggestionView.FocusEditor();
            await suggestionView.TriggerCompletionAsync();
            Assert.True(suggestionView.IsCompletionOpen);
            Assert.Equal(-1, suggestionView.SelectedCompletionIndex);
            Assert.False(suggestionView.IsCompletionDescriptionVisible);
            var enter = MakeKey(Key.Enter);
            Assert.False(suggestionView.HandleCompletionKey(enter));
            Assert.False(enter.Handled);
            Assert.False(suggestionView.IsCompletionOpen);
            Assert.Equal("var x = a", suggestionView.Text);
        }
        finally
        {
            CloseWindow(window3);
        }

        var commitProvider = BuildProvider(
            new ItemSpec
            {
                Name = "alpha",
                Kind = "Local",
                CommitRules = [new CSharpCommitCharacterRule(CSharpCommitCharacterModificationKind.Add, ['a'])],
            });
        var commitView = CreateView("var x = a", commitProvider);
        var window4 = ShowView(commitView);
        try
        {
            var editor = FindEditor(commitView);
            editor.CaretOffset = commitView.Text!.Length;
            commitView.FocusEditor();
            await commitView.TriggerCompletionAsync();
            editor.TextArea.PerformTextInput("a");
            Assert.Equal("var x = alphaa", commitView.Text);
        }
        finally
        {
            CloseWindow(window4);
        }
    }

    [AvaloniaFact]
    public async Task SignatureHelp_TriggersOnParen_ShowsOverloads_AndDismissesOnEscape()
    {
        var signatureProvider = (CompletionRequest request, CancellationToken _) =>
        {
            int commas = request.Text.Count(c => c == ',');
            var signatures = new[]
            {
                new CSharpSignatureItem(
                    "void Foo(int first, string second, int third = 0)",
                    "First overload.",
                    [
                        new CSharpSignatureParameter("first", "int"),
                        new CSharpSignatureParameter("second", "string"),
                        new CSharpSignatureParameter("third", "int", IsOptional: true, DefaultValue: "0"),
                    ]),
                new CSharpSignatureItem(
                    "void Foo(int single)",
                    "Second overload.",
                    [new CSharpSignatureParameter("single", "int")]),
            };
            return Task.FromResult<CSharpSignatureHelp?>(
                new CSharpSignatureHelp(signatures, ActiveSignature: 0, ActiveParameter: Math.Min(commas, 2)));
        };
        var view = CreateView("var x = Foo", signatureProvider: signatureProvider);
        var window = ShowView(view);
        try
        {
            var editor = FindEditor(view);
            editor.CaretOffset = view.Text!.Length;
            view.FocusEditor();
            editor.TextArea.PerformTextInput("(");
            await WaitUntilAsync(() => view.IsSignatureHelpOpen, "Typing '(' should open signature help.");
            ForceRender(window);
            CapturePng(window, "signature-help-popup");
            Assert.NotNull(view.SignatureHelp);
            Assert.Contains("void Foo(", view.SignatureHelpText);
            Assert.Equal(0, view.SelectedSignatureIndex);
            Assert.Equal(0, view.SignatureHelp!.ActiveParameter);

            // Typing an argument separator updates the active parameter.
            editor.TextArea.PerformTextInput("1,");
            await WaitUntilAsync(
                () => view.IsSignatureHelpOpen && view.SignatureHelp!.ActiveParameter == 1,
                "Typing ',' should move signature help to the next parameter.");

            // Up/Down cycles overloads while signature help is open.
            var down = MakeKey(Key.Down);
            Assert.True(view.HandleCompletionKey(down));
            Assert.Equal(1, view.SelectedSignatureIndex);
            var up = MakeKey(Key.Up);
            Assert.True(view.HandleCompletionKey(up));
            Assert.Equal(0, view.SelectedSignatureIndex);

            var escape = MakeKey(Key.Escape);
            Assert.True(view.HandleCompletionKey(escape));
            Assert.True(escape.Handled);
            Assert.False(view.IsSignatureHelpOpen);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task QuickInfo_ShowsOnCommand_AndCtrlKChord_AndDismissesOnEscape()
    {
        var calls = 0;
        var quickInfoProvider = (CompletionRequest request, CancellationToken _) =>
        {
            calls++;
            return Task.FromResult<CSharpQuickInfo?>(
                new CSharpQuickInfo("int total", "The total count.", "Local", "int total"));
        };
        var view = CreateView("var total = 1;", quickInfoProvider: quickInfoProvider);
        var window = ShowView(view);
        try
        {
            var editor = FindEditor(view);
            editor.CaretOffset = 7;
            view.FocusEditor();
            await view.TriggerQuickInfoAsync();
            Assert.True(view.IsQuickInfoOpen);
            ForceRender(window);
            CapturePng(window, "quick-info-popup");
            Assert.Equal("int total", view.QuickInfoText);
            Assert.Equal("The total count.", view.QuickInfo!.Documentation);
            Assert.True(calls >= 1);
            var escape = MakeKey(Key.Escape);
            Assert.True(view.HandleCompletionKey(escape));
            Assert.False(view.IsQuickInfoOpen);

            // Ctrl+K, Ctrl+I chord.
            view.RaiseEvent(MakeKey(Key.K, KeyModifiers.Control));
            view.RaiseEvent(MakeKey(Key.I, KeyModifiers.Control));
            await WaitUntilAsync(() => view.IsQuickInfoOpen, "Ctrl+K, Ctrl+I should show quick info.");
            Assert.True(view.IsQuickInfoOpen);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task QuickInfo_Hover_ShowsAfterDelay_AndDismissesOnPointerExit()
    {
        var calls = 0;
        var quickInfoProvider = (CompletionRequest request, CancellationToken _) =>
        {
            calls++;
            return Task.FromResult<CSharpQuickInfo?>(
                new CSharpQuickInfo("int total", "Hover documentation.", "Local", "int total"));
        };
        var view = CreateView("var total = 1;", quickInfoProvider: quickInfoProvider);
        var window = ShowView(view);
        try
        {
            var editor = FindEditor(view);
            var textView = editor.TextArea.TextView;
            view.FocusEditor();
            ForceRender(window);
            var visualPoint = textView.GetVisualPosition(new AvaloniaEdit.TextViewPosition(1, 7), AvaloniaEdit.Rendering.VisualYPosition.TextMiddle);
            var windowPoint = textView.TranslatePoint(visualPoint, window);
            Assert.NotNull(windowPoint);
            window.MouseMove(windowPoint!.Value, RawInputModifiers.None);
            await WaitUntilAsync(() => view.IsQuickInfoOpen, "Hovering an identifier should open quick info after the hover delay.", 4000);
            Assert.Equal("int total", view.QuickInfoText);
            Assert.True(calls >= 1);

            var outside = new Point(window.Bounds.Width - 4, window.Bounds.Height - 4);
            window.MouseMove(outside, RawInputModifiers.None);
            await WaitUntilAsync(() => !view.IsQuickInfoOpen, "Leaving the editor should dismiss hover quick info.", 4000);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public async Task AutoCompileState_DoesNotBlockCompletionOrClosePopup()
    {
        using var session = new EditCodeTestSession();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
        try
        {
            window.Show(session.Window);
            await window.InitializationTask;
            ForceRender(session.Window);
            await window.ViewModel.WaitForAutoCompileAsync(10000);
            ForceRender(session.Window);

            var view = window.GetVisualDescendants().OfType<EditableCodeView>().First();
            var editor = FindEditor(view);
            var original = window.CodeText;
            int lastBrace = original.LastIndexOf('}');
            window.CodeText = original.Insert(lastBrace,
                "\n    private void AutoCompileProbe()\n    {\n        _repository.Ad\n    }\n");
            ForceRender(session.Window);
            int offset = window.CodeText.LastIndexOf("_repository.Ad", StringComparison.Ordinal) + "_repository.Ad".Length;
            editor.CaretOffset = offset;
            editor.Select(offset, 0);
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();

            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.Contains(view.CompletionItems, i => i.InsertionText == "AddAsync");

            // Trigger auto compile and ensure it never closes the completion popup or blocks completion.
            window.ViewModel.ScheduleAutoCompile();
            await window.ViewModel.WaitForAutoCompileAsync(10000);
            ForceRender(session.Window);
            Assert.True(view.IsCompletionOpen, "Auto compile must not close the completion popup.");
            Assert.False(window.ViewModel.IsCompiling);
            Assert.True(window.IsVisible);

            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.Contains(view.CompletionItems, i => i.InsertionText == "AddAsync");
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }
}

/// <summary>Shared Edit Code test session (kept in this new test file so existing tests stay untouched).</summary>
internal sealed class EditCodeTestSession : IDisposable
{
    public string ProfileDirectory { get; }
    public SettingsService Settings { get; }
    public HeadlessDialogService Dialogs { get; }
    public MainWindowViewModel Vm { get; }
    public MainWindow Window { get; }

    public EditCodeTestSession(double width = 1360, double height = 860)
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

    public async Task<LoadedAssembly> LoadSampleAsync()
    {
        var ok = await Vm.OpenAssemblyAsync(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, showErrors: false);
        Assert.True(ok);
        return Vm.Workspace.Assemblies.Single();
    }

    public void Dispose()
    {
        try
        {
            Window.Close();
        }
        catch
        {
            // Headless host may already be torn down.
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
