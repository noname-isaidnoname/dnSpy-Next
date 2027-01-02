using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using AvaloniaEdit;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.Core.Text;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class EditableCodeViewTests
{
    private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

    private sealed class TestViewModel : INotifyPropertyChanged
    {
        private string? _text;

        public string? Text
        {
            get => _text;
            set
            {
                if (_text == value)
                    return;
                _text = value;
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Text)));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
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

    private static TextEditor FindEditor(EditableCodeView view)
    {
        var editor = view.GetVisualDescendants().OfType<TextEditor>().FirstOrDefault();
        Assert.NotNull(editor);
        return editor!;
    }

    private static IReadOnlyList<Color> GetLineColors(TextEditor editor, int lineNumber)
    {
        var textView = editor.TextArea.TextView;
        textView.EnsureVisualLines();
        var visualLine = textView.VisualLines.FirstOrDefault(v =>
            v.FirstDocumentLine.LineNumber <= lineNumber && lineNumber <= v.LastDocumentLine.LineNumber);
        Assert.NotNull(visualLine);
        return visualLine!.Elements
            .Where(e => e.DocumentLength > 0)
            .Select(e => (e.TextRunProperties.ForegroundBrush as ISolidColorBrush)?.Color ?? default)
            .ToList();
    }

    private static void AssertLineHasColor(TextEditor editor, int lineNumber, Color expected)
    {
        var colors = GetLineColors(editor, lineNumber);
        Assert.Contains(expected, colors);
    }

    private static void AssertLineAllColor(TextEditor editor, int lineNumber, Color expected)
    {
        var colors = GetLineColors(editor, lineNumber);
        Assert.NotEmpty(colors);
        Assert.All(colors, color => Assert.Equal(expected, color));
    }

    private static void KeyPress(Window window, Key key, RawInputModifiers modifiers = RawInputModifiers.None) =>
        window.KeyPress(key, modifiers, PhysicalKey.None, null);

    [AvaloniaFact]
    public void MultiKeyChords_Expire_CancelOnFocusLossAndDocumentSwitch_AndDoNotSwallowLaterKeys()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 300,
            Text = "class C { }",
            Language = CodeLanguage.CSharp,
            UtcNowProvider = () => now,
        };
        var other = new Button { Content = "Other" };
        var panel = new StackPanel();
        panel.Children.Add(view);
        panel.Children.Add(other);
        var window = new Window { Width = 760, Height = 460, Content = panel };
        window.Show();
        try
        {
            ForceRender(window);
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();

            bool? bareCtrlRHandled = null;
            bool? bareCtrlEHandled = null;
            window.AddHandler(InputElement.KeyDownEvent, (_, e) =>
            {
                if (e.Key == Key.R && e.KeyModifiers == KeyModifiers.Control)
                    bareCtrlRHandled = e.Handled;
                if (e.Key == Key.E && e.KeyModifiers == KeyModifiers.Control)
                    bareCtrlEHandled = e.Handled;
            }, RoutingStrategies.Bubble, handledEventsToo: true);

            KeyPress(window, Key.R, RawInputModifiers.Control);
            Assert.True(view.IsWaitingForChord);
            Assert.False(bareCtrlRHandled ?? true, "Bare Ctrl+R prefix was consumed by the editor.");
            KeyPress(window, Key.W, RawInputModifiers.Control);
            Assert.True(view.ShowWhitespace);
            Assert.False(view.IsWaitingForChord);
            view.ShowWhitespace = false;

            // Expired Ctrl+R followed by plain w must not toggle whitespace or swallow the key.
            now = now.AddSeconds(4);
            KeyPress(window, Key.R, RawInputModifiers.Control);
            Assert.True(view.IsWaitingForChord);
            now = now.AddSeconds(3);
            view.CaretOffset = view.Text!.Length;
            KeyPress(window, Key.W, RawInputModifiers.None);
            Assert.False(view.ShowWhitespace);
            Assert.False(view.IsWaitingForChord);
            window.KeyTextInput("w");
            Dispatcher.UIThread.RunJobs();
            Assert.EndsWith("w", view.Text!, StringComparison.Ordinal);

            // Expired Ctrl+E followed by plain w/s must not toggle word wrap or whitespace.
            now = now.AddSeconds(1);
            KeyPress(window, Key.E, RawInputModifiers.Control);
            Assert.True(view.IsWaitingForChord);
            Assert.False(bareCtrlEHandled ?? true, "Bare Ctrl+E prefix was consumed by the editor.");
            now = now.AddSeconds(3);
            KeyPress(window, Key.W, RawInputModifiers.None);
            Assert.False(view.WordWrap);
            Assert.False(view.IsWaitingForChord);
            now = now.AddSeconds(1);
            KeyPress(window, Key.E, RawInputModifiers.Control);
            now = now.AddSeconds(3);
            KeyPress(window, Key.S, RawInputModifiers.None);
            Assert.False(view.ShowWhitespace);
            Assert.False(view.IsWaitingForChord);

            // Focus loss clears pending chords.
            now = now.AddSeconds(1);
            KeyPress(window, Key.K, RawInputModifiers.Control);
            Assert.True(view.IsWaitingForChord);
            other.Focus();
            Dispatcher.UIThread.RunJobs();
            Assert.False(view.IsWaitingForChord);

            // Document switch (programmatic Text change) clears pending chords.
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();
            KeyPress(window, Key.R, RawInputModifiers.Control);
            Assert.True(view.IsWaitingForChord);
            view.Text = "class D { }";
            Assert.False(view.IsWaitingForChord);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void Renders_Il_Text_To_Real_Pixels()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = "ldstr \"hello\"\nret",
            Language = CodeLanguage.IL,
        };
        var window = ShowWindow(view);
        try
        {
            var bytes = CapturePng(window, "editable-codeview-il");
            Assert.Equal(0x89, bytes[0]);
            Assert.Equal((byte)'P', bytes[1]);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void TwoWay_Binding_Updates_From_Vm_And_User_Edits()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var vm = new TestViewModel { Text = "initial" };
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Language = CodeLanguage.IL,
        };
        view.Bind(EditableCodeView.TextProperty, new Binding(nameof(TestViewModel.Text))
        {
            Mode = BindingMode.TwoWay,
            Source = vm,
        });
        var window = ShowWindow(view);
        try
        {
            Assert.Equal("initial", view.Text);
            Assert.Equal("initial", FindEditor(view).Text);

            int modifiedCount = 0;
            view.TextModified += (_, _) => modifiedCount++;

            vm.Text = "from vm";
            ForceRender(window);
            Assert.Equal("from vm", view.Text);
            Assert.Equal("from vm", FindEditor(view).Text);
            Assert.Equal(0, modifiedCount);

            // Programmatic Text set (view -> editor) is not a user modification.
            view.Text = "second";
            Assert.Equal("second", vm.Text);
            Assert.Equal(0, modifiedCount);

            view.SelectAll();
            view.InsertTextAtCaret("user edit");
            Assert.Equal("user edit", view.Text);
            Assert.Equal("user edit", vm.Text);
            Assert.Equal("user edit", FindEditor(view).Text);
            Assert.Equal(1, modifiedCount);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void CaretPositionChanged_Fires_With_OneBased_Position()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = "line1\nline2\nline3",
            Language = CodeLanguage.IL,
        };
        var window = ShowWindow(view);
        try
        {
            int events = 0;
            (int Line, int Column) last = default;
            view.CaretPositionChanged += (_, position) =>
            {
                events++;
                last = position;
            };

            view.GoToLine(2);

            Assert.Equal((2, 1), view.GetCaretPosition());
            Assert.True(events > 0);
            Assert.Equal((2, 1), last);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void IsReadOnly_Toggles_Editor_And_Blocks_InsertTextAtCaret()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = "abc",
            Language = CodeLanguage.IL,
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            Assert.False(editor.IsReadOnly);

            int modifiedCount = 0;
            view.TextModified += (_, _) => modifiedCount++;

            view.IsReadOnly = true;
            Assert.True(view.IsReadOnly);
            Assert.True(editor.IsReadOnly);

            view.GoToLine(1);
            view.InsertTextAtCaret("X");
            Assert.Equal("abc", view.Text);
            Assert.Equal(0, modifiedCount);

            view.IsReadOnly = false;
            Assert.False(editor.IsReadOnly);
            view.InsertTextAtCaret("X");
            Assert.Equal("Xabc", view.Text);
            Assert.Equal(1, modifiedCount);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void Language_And_Theme_Switches_Rerender()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = ".method public void Foo()\n{\n    ldstr \"hello\"\n    ret\n}",
            Language = CodeLanguage.IL,
        };
        var window = ShowWindow(view);
        try
        {
            CapturePng(window, "editable-codeview-switch-dark-il");

            view.Language = CodeLanguage.CSharp;
            view.Text = "public sealed class Foo\n{\n    public int Value => 42;\n}";
            CapturePng(window, "editable-codeview-switch-dark-csharp");

            ThemeManager.Apply(ThemeKind.Light);
            ForceRender(window);
            CapturePng(window, "editable-codeview-switch-light-csharp");

            view.Language = CodeLanguage.IL;
            view.Text = ".method public void Foo()\n{\n    ldstr \"hello\"\n    ret\n}";
            CapturePng(window, "editable-codeview-switch-light-il");

            ThemeManager.Apply(ThemeKind.Dark);
            ForceRender(window);
            Assert.Equal(ThemeKind.Dark, ThemeManager.CurrentKind);
            Assert.Equal(CodeLanguage.IL, view.Language);
            Assert.Equal(".method public void Foo()\n{\n    ldstr \"hello\"\n    ret\n}", view.Text);
        }
        finally
        {
            ThemeManager.Apply(ThemeKind.Dark);
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void Indentation_Uses_Spaces_And_Indents_After_Opening_Brace()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = "{\nfoo();",
            Language = CodeLanguage.CSharp,
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            Assert.Equal(4, editor.Options.IndentationSize);
            Assert.True(editor.Options.ConvertTabsToSpaces);
            Assert.True(editor.Options.AllowScrollBelowDocument);
            Assert.False(editor.WordWrap);
            Assert.True(editor.ShowLineNumbers);
            Assert.Null(editor.SyntaxHighlighting);

            var doc = editor.Document;
            editor.TextArea.IndentationStrategy!.IndentLine(doc, doc.GetLineByNumber(2));
            Assert.Equal("{\n    foo();", doc.Text);

            doc.Replace(0, doc.TextLength, "{\n        bar();\n}");
            var line3 = doc.GetLineByNumber(3);
            editor.TextArea.IndentationStrategy!.IndentLine(doc, line3);
            Assert.Equal("{\n        bar();\n    }", doc.Text);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void Edit_Updates_Line_Token_Colors_Immediately()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = "int value = 1;",
            Language = CodeLanguage.CSharp,
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            int end = editor.Document.GetLineByNumber(1).EndOffset;
            view.SetCaretPosition(1, end - editor.Document.GetLineByNumber(1).Offset + 1);
            view.InsertTextAtCaret(" // note");
            Assert.Equal("int value = 1; // note", editor.Document.Text);

            var palette = ThemeManager.Current;
            AssertLineHasColor(editor, 1, palette.SyntaxKeyword);
            AssertLineHasColor(editor, 1, palette.SyntaxNumber);
            AssertLineHasColor(editor, 1, palette.SyntaxComment);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void Edit_Newline_Insertion_And_Deletion_Update_Colors_Immediately()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = "int a = 1;\nint b = 2;",
            Language = CodeLanguage.CSharp,
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            var doc = editor.Document;
            var palette = ThemeManager.Current;

            int line2Start = doc.GetLineByNumber(2).Offset;
            doc.Insert(line2Start, "\n");
            Assert.Equal("int a = 1;\n\nint b = 2;", doc.Text);
            AssertLineHasColor(editor, 3, palette.SyntaxKeyword);
            AssertLineHasColor(editor, 3, palette.SyntaxNumber);

            int firstLineEnd = doc.GetLineByNumber(1).EndOffset;
            int delimiterLength = doc.GetLineByNumber(1).DelimiterLength;
            doc.Remove(firstLineEnd, delimiterLength);
            doc.Remove(doc.GetLineByNumber(1).EndOffset, doc.GetLineByNumber(1).DelimiterLength);
            Assert.Equal("int a = 1;int b = 2;", doc.Text);
            AssertLineHasColor(editor, 1, palette.SyntaxKeyword);
            AssertLineHasColor(editor, 1, palette.SyntaxNumber);
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void Edit_BlockComment_State_Propagates_To_Following_Lines_Immediately()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = "int a = 1;\nint b = 2;\nint c = 3;",
            Language = CodeLanguage.CSharp,
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            var doc = editor.Document;
            var palette = ThemeManager.Current;

            doc.Insert(doc.GetLineByNumber(2).Offset, "/* ");
            Assert.Equal("int a = 1;\n/* int b = 2;\nint c = 3;", doc.Text);
            AssertLineAllColor(editor, 3, palette.SyntaxComment);

            doc.Insert(doc.GetLineByNumber(2).EndOffset, " */");
            Assert.Equal("int a = 1;\n/* int b = 2; */\nint c = 3;", doc.Text);
            AssertLineHasColor(editor, 3, palette.SyntaxKeyword);
            Assert.DoesNotContain(palette.SyntaxComment, GetLineColors(editor, 3));
        }
        finally
        {
            CloseWindow(window);
        }
    }

    [AvaloniaFact]
    public void Edit_Newline_Inside_Verbatim_And_Raw_Strings_Updates_Colors_Immediately()
    {
        ThemeManager.Apply(ThemeKind.Dark);
        var view = new EditableCodeView
        {
            Width = 700,
            Height = 400,
            Text = "var text = @\"hello\";\nvar raw = \"\"\"raw\"\"\";\nint after = 1;",
            Language = CodeLanguage.CSharp,
        };
        var window = ShowWindow(view);
        try
        {
            var editor = FindEditor(view);
            var doc = editor.Document;
            var palette = ThemeManager.Current;

            int verbatimQuote = doc.GetText(0, doc.GetLineByNumber(1).Length).LastIndexOf('"');
            doc.Insert(verbatimQuote, "\n");
            Assert.Equal("var text = @\"hello\n\";\nvar raw = \"\"\"raw\"\"\";\nint after = 1;", doc.Text);
            AssertLineHasColor(editor, 2, palette.SyntaxString);
            AssertLineHasColor(editor, 4, palette.SyntaxKeyword);

            int rawClosingStart = doc.GetText(doc.GetLineByNumber(3).Offset, doc.GetLineByNumber(3).Length).LastIndexOf("\"\"\"");
            doc.Insert(doc.GetLineByNumber(3).Offset + rawClosingStart, "\n");
            AssertLineHasColor(editor, 4, palette.SyntaxString);
            AssertLineHasColor(editor, 5, palette.SyntaxKeyword);
        }
        finally
        {
            CloseWindow(window);
        }
    }
}
