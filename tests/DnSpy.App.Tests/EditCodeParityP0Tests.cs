using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Extensions;
using Xunit;

namespace DnSpy.App.Tests;

public sealed class EditCodeParityP0Tests
{
    private static string SampleAssemblyPath => typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location;
    private static string ArtifactDirectory => Path.Combine(Path.GetTempPath(), "dnspy-next-headless-tests");

    private static void ForceRender(Window window)
    {
        Dispatcher.UIThread.RunJobs();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick(2);
        Dispatcher.UIThread.RunJobs();
    }

    private static async Task WaitReadyAsync(EditCodeWindow window, int timeoutMs = 30000)
    {
        var completed = await Task.WhenAny(window.InitializationTask, Task.Delay(timeoutMs));
        Assert.True(ReferenceEquals(completed, window.InitializationTask), "EditCodeWindow initialization timed out.");
        await window.InitializationTask;
        ForceRender(window);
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

    private static Button FindButton(Window window, string content)
    {
        var button = window.GetVisualDescendants().OfType<Button>()
            .FirstOrDefault(b => string.Equals(b.Content as string, content, StringComparison.Ordinal));
        Assert.NotNull(button);
        return button!;
    }

    [AvaloniaFact]
    public async Task EditCode_LoadingOverlay_Documents_Context_AddSource_AndReferences()
    {
        using var session = new EditCodeTestSession();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var methodNode = typeNode.GetChildren().First(n => n.Kind == AssemblyNodeKind.Method && n.Name == "Subscribe");
        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token, methodNode.Token);
        var overlay = window.FindControl<Border>("DecompilingOverlay");
        Assert.NotNull(overlay);
        Assert.True(window.ViewModel.IsLoading);
        try
        {
            window.Show(session.Window);
            await WaitReadyAsync(window);
            await window.ViewModel.WaitForAutoCompileAsync(10000);
            ForceRender(window);

            Assert.False(window.ViewModel.IsLoading);
            Assert.False(overlay!.IsVisible);
            Assert.StartsWith("Edit Code - Subscribe(", window.Title);
            Assert.NotEmpty(window.ViewModel.Documents);
            var main = window.ViewModel.Documents[0];
            Assert.Equal("main.cs", main.Name);
            Assert.True(main.IsMain);
            Assert.Equal(2, window.ViewModel.Documents.Count);
            var generated = window.ViewModel.Documents[1];
            Assert.Equal("main.g.cs", generated.Name);
            Assert.True(generated.IsGenerated);
            Assert.Equal("main.g.cs (generated)", generated.DisplayName);
            Assert.Contains("Subscribe", main.Text);
            Assert.Contains("BuildReportAsync", generated.Text);

            // The generated context document is selectable in the document combo and shows its source.
            var selector = window.FindControl<ComboBox>("DocumentSelector");
            Assert.NotNull(selector);
            Assert.Equal(2, window.ViewModel.Documents.Count);
            window.ViewModel.SelectedDocument = generated;
            ForceRender(window);
            var view = window.GetVisualDescendants().OfType<EditableCodeView>().First();
            Assert.Contains("BuildReportAsync", view.Text);
            window.ViewModel.SelectedDocument = main;
            ForceRender(window);
            Assert.Contains("Subscribe", view.Text);

            // Add Source Code via Ctrl+Shift+A (headless dialog returns NextFiles).
            var tempDir = Path.Combine(Path.GetTempPath(), "dnspy-editcode-src-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var extraPath = Path.Combine(tempDir, "extra.cs");
                File.WriteAllText(extraPath,
                    "namespace DnSpy.SampleLibrary;\npublic partial class TaskBoard { public int ExtraDiagnostic() { return unknownName; } }\n");
                session.Dialogs.NextFiles = [extraPath];
                window.KeyPress(Key.A, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.A, null);
                await WaitUntilAsync(() => window.ViewModel.Documents.Count == 3, "Ctrl+Shift+A should add the selected source document.");
                var extra = window.ViewModel.Documents[2];
                Assert.Equal("extra.cs", extra.Name);
                Assert.Contains("ExtraDiagnostic", extra.Text);

                // The extra document is part of the compilation and its diagnostics can be navigated to.
                window.ViewModel.ScheduleAutoCompile(immediately: true);
                await window.ViewModel.WaitForAutoCompileAsync(10000);
                ForceRender(window);
                Assert.Contains(window.ViewModel.AllDiagnostics, d => d.Id == "CS0103" && d.FileDisplay == "extra.cs");
                var diag = window.ViewModel.AllDiagnostics.First(d => d.FileDisplay == "extra.cs");
                window.ViewModel.SelectedDiagnostic = diag;
                await WaitUntilAsync(() => ReferenceEquals(window.ViewModel.SelectedDocument, extra),
                    "Selecting a diagnostic should switch to its document.");
            }
            finally
            {
                try { Directory.Delete(tempDir, recursive: true); } catch { }
            }

            // Add Assembly Reference via Ctrl+O and GAC picker via Ctrl+Shift+O.
            var xmlPath = FindTpaAssembly("System.Xml.Linq.dll");
            Assert.True(File.Exists(xmlPath), "System.Xml.Linq.dll should be in the runtime TPA list.");
            session.Dialogs.NextOpenAssemblies = [xmlPath];
            await window.ViewModel.PickAndAddAssemblyReferencesAsync();
            Assert.Contains(window.ViewModel.AdditionalReferences, r => string.Equals(r, xmlPath, StringComparison.OrdinalIgnoreCase));

            var otherRefPath = FindTpaAssembly("System.Xml.XDocument.dll");
            window.KeyPress(Key.O, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.O, null);
            await WaitUntilAsync(() => window.ActiveGacReferenceDialog is not null, "Ctrl+Shift+O should open the GAC reference picker.");
            var gac = window.ActiveGacReferenceDialog!;
            gac.SearchText = Path.GetFileNameWithoutExtension(otherRefPath);
            await WaitUntilAsync(() => gac.VisibleEntries.Any(e => string.Equals(e.Path, otherRefPath, StringComparison.OrdinalIgnoreCase)),
                "Searching the GAC dialog should find System.Xml.XDocument.");
            Assert.All(gac.VisibleEntries, e =>
                Assert.True(e.Name.Contains("System.Xml.XDocument", StringComparison.OrdinalIgnoreCase) ||
                            e.Path.Contains("System.Xml.XDocument", StringComparison.OrdinalIgnoreCase)));
            gac.SelectPaths([otherRefPath]);
            ForceRender(gac);
            CapturePng(gac, "edit-code-p0-gac-reference");
            Assert.True(gac.ConfirmSelection());
            await WaitUntilAsync(() => window.ViewModel.AdditionalReferences.Any(r => string.Equals(r, otherRefPath, StringComparison.OrdinalIgnoreCase)),
                "Confirming the GAC dialog should add the reference.");

            CapturePng(window, "edit-code-p0-documents");
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task EditCode_ExtraAssemblyReference_AllowsCompilingCodeUsingIt()
    {
        using var session = new EditCodeTestSession();
        var assembly = await session.LoadSampleAsync();
        var window = new EditCodeWindow(session.Vm, assembly, "DnSpy.SampleLibrary", "XmlProbe");
        window.Show(session.Window);
        await WaitReadyAsync(window);
        try
        {
            await window.ViewModel.WaitForAutoCompileAsync(10000);
            window.CodeText =
                "namespace DnSpy.SampleLibrary\n" +
                "{\n" +
                "    public class XmlProbe\n" +
                "    {\n" +
                "        public static string Make() => System.Text.Json.JsonSerializer.Serialize(123);\n" +
                "    }\n" +
                "}\n";
            window.ViewModel.ScheduleAutoCompile(immediately: true);
            await window.ViewModel.WaitForAutoCompileAsync(10000);
            ForceRender(window);
            Assert.Contains(window.ViewModel.AllDiagnostics, d => d.IsError);

            var xmlPath = FindTpaAssembly("System.Text.Json.dll");
            Assert.True(File.Exists(xmlPath));
            Assert.True(window.ViewModel.AddReferencePaths([xmlPath]) >= 0);
            Assert.Contains(window.ViewModel.AdditionalReferences, r => string.Equals(r, xmlPath, StringComparison.OrdinalIgnoreCase));
            window.ViewModel.ScheduleAutoCompile(immediately: true);
            await window.ViewModel.WaitForAutoCompileAsync(10000);
            ForceRender(window);
            Assert.DoesNotContain(window.ViewModel.AllDiagnostics, d => d.IsError);
            Assert.True(await window.CompileAsync());
            Assert.NotNull(assembly.FindTypeNode("DnSpy.SampleLibrary.XmlProbe"));
        }
        finally
        {
            if (window.IsVisible)
                window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task EditCode_DiagnosticsTsvCopy_HelpUri_F4Navigation_AndEscape()
    {
        using var session = new EditCodeTestSession();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
        window.Show(session.Window);
        await WaitReadyAsync(window);
        try
        {
            await window.ViewModel.WaitForAutoCompileAsync(10000);
            window.CodeText =
                "public sealed class TaskBoard\n" +
                "{\n" +
                "\tvoid M()\n" +
                "\t{\n" +
                "\t\tint x = unknownOne;\n" +
                "\t\tint y = unknownTwo;\n" +
                "\t}\n" +
                "}\n";
            Assert.False(await window.CompileAsync());
            ForceRender(window);
            Assert.True(window.ViewModel.AllDiagnostics.Count >= 2);
            var errors = window.ViewModel.AllDiagnostics.Where(d => d.IsError).ToList();
            Assert.True(errors.Count >= 2);
            Assert.All(errors, e => Assert.False(string.IsNullOrWhiteSpace(e.HelpUri)));
            Assert.StartsWith("https://", errors[0].HelpUri);

            // Copy all: TSV without header, joined by '\n', ignoring the active filter.
            var all = window.ViewModel.FormatDiagnosticsForClipboard();
            Assert.DoesNotContain("\r", all);
            Assert.False(all.StartsWith("Severity\t", StringComparison.Ordinal));
            var allLines = all.Split('\n');
            Assert.Equal(window.ViewModel.AllDiagnostics.Count, allLines.Length);
            Assert.All(allLines, line =>
            {
                var fields = line.Split('\t');
                Assert.Equal(5, fields.Length);
                Assert.True(fields[0] is "Error" or "Warning" or "Info");
                Assert.Equal("main.cs", fields[3]);
                Assert.True(int.TryParse(fields[4], out _));
            });

            // Selected copy: header row Severity\tCode\tDescription\tFile\tLine + selected diagnostics.
            window.ViewModel.SelectedDiagnostic = errors[0];
            ForceRender(window);
            var selected = window.GetSelectedDiagnosticsClipboardText();
            Assert.StartsWith("Severity\tCode\tDescription\tFile\tLine\n", selected);
            Assert.Equal(2, selected.Split('\n').Length);

            // Missing code help hyperlink is rendered as a link button in the diagnostics row.
            var linkButtons = window.GetVisualDescendants().OfType<Button>()
                .Where(b => b.Classes.Contains("link") && b.DataContext is DiagnosticItemViewModel)
                .ToList();
            Assert.NotEmpty(linkButtons);

            // F4 / Shift+F4 navigate diagnostics like F8.
            Assert.True(window.GoToNextDiagnostic());
            var first = window.ViewModel.SelectedDiagnostic;
            Assert.NotNull(first);
            var secondBefore = window.ViewModel.Diagnostics[1];
            window.KeyPress(Key.F4, RawInputModifiers.None, PhysicalKey.F4, null);
            ForceRender(window);
            Assert.NotSame(first, window.ViewModel.SelectedDiagnostic);
            window.KeyPress(Key.F4, RawInputModifiers.Shift, PhysicalKey.F4, null);
            ForceRender(window);
            Assert.Same(first, window.ViewModel.SelectedDiagnostic);
            Assert.NotNull(secondBefore);

            // Escape with no popup open must not close the Edit Code window.
            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            Dispatcher.UIThread.RunJobs();
            Assert.True(window.IsVisible);
            Assert.NotEmpty(window.CodeText);

            CapturePng(window, "edit-code-p0-diagnostics");

            // Cancel still closes the window.
            var cancel = FindButton(window, "Cancel");
            cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.False(window.IsVisible);
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task EditCode_RealIntellisense_SignatureHelp_AndQuickInfo_WorkInWindow()
    {
        using var session = new EditCodeTestSession();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        var window = new EditCodeWindow(session.Vm, assembly, typeNode.Token);
        window.Show(session.Window);
        await WaitReadyAsync(window);
        try
        {
            await window.ViewModel.WaitForAutoCompileAsync(10000);
            var original = window.CodeText;
            int lastBrace = original.LastIndexOf('}');
            window.CodeText = original.Insert(lastBrace,
                "\n    private void IntellisenseProbe()\n    {\n        _repository.Ad\n    }\n");
            ForceRender(window);
            var view = window.GetVisualDescendants().OfType<EditableCodeView>().First();
            var editor = window.GetVisualDescendants().OfType<AvaloniaEdit.TextEditor>().First();

            // Completion via real Ctrl+Space with instance-member filtering and description popup.
            int offset = window.CodeText.LastIndexOf("_repository.Ad", StringComparison.Ordinal) + "_repository.Ad".Length;
            editor.Select(offset, 0);
            editor.CaretOffset = offset;
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();
            await view.TriggerCompletionAsync();
            Assert.True(view.IsCompletionOpen);
            Assert.Contains(view.CompletionItems, i => i.InsertionText == "AddAsync" && i.Kind == "Method");
            Assert.DoesNotContain(view.CompletionItems, i => i.InsertionText == "ReferenceEquals");
            Assert.DoesNotContain(view.CompletionItems, i => i.InsertionText == "Equals" && i.Description?.Contains("Object", StringComparison.OrdinalIgnoreCase) == true);
            Assert.True(view.IsCompletionDescriptionVisible);
            Assert.Contains("AddAsync(", view.CompletionDescriptionText);
            Assert.Contains("ITaskRepository.AddAsync", view.CompletionDescriptionText);
            Assert.Contains("WorkItem item", view.CompletionDescriptionText);
            Assert.Contains("CancellationToken", view.CompletionDescriptionText);

            // Accept AddAsync, then type '(' to trigger real signature help.
            view.AcceptCompletion();
            Assert.Contains("_repository.AddAsync", window.CodeText);
            editor.TextArea.PerformTextInput("(");
            await WaitUntilAsync(() => view.IsSignatureHelpOpen, "Typing '(' after AddAsync should open signature help.");
            Assert.NotNull(view.SignatureHelp);
            Assert.Contains("AddAsync(", view.SignatureHelpText);
            Assert.Contains(view.SignatureHelp!.Signatures, s => s.Signature.Contains("AddAsync(", StringComparison.Ordinal));
            Assert.NotEmpty(view.SignatureHelp.Signatures[0].Parameters!);
            var escape = new KeyEventArgs
            {
                RoutedEvent = InputElement.KeyDownEvent,
                Key = Key.Escape,
                PhysicalKey = PhysicalKey.Escape,
            };
            Assert.True(view.HandleCompletionKey(escape));
            Assert.False(view.IsSignatureHelpOpen);

            // Real quick info on _repository.
            int repoStart = window.CodeText.LastIndexOf("_repository", StringComparison.Ordinal);
            editor.Select(repoStart + 3, 0);
            editor.CaretOffset = repoStart + 3;
            view.FocusEditor();
            Dispatcher.UIThread.RunJobs();
            await view.TriggerQuickInfoAsync();
            Assert.True(view.IsQuickInfoOpen);
            Assert.Contains("_repository", view.QuickInfoText);
            Assert.Contains("ITaskRepository", view.QuickInfoText);
            view.DismissQuickInfo();
        }
        finally
        {
            window.CloseWindow();
            Dispatcher.UIThread.RunJobs();
        }
    }

    [AvaloniaFact]
    public async Task SettingsDialog_TokenCommentOptions_FlowToDecompilerAndEditCode()
    {
        using var session = new EditCodeTestSession();
        var assembly = await session.LoadSampleAsync();
        var typeNode = assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!;
        Assert.True(session.Vm.Workspace.Decompiler.Preferences.ShowTokenAndRvaComments);
        Assert.True(session.Vm.Workspace.Decompiler.Preferences.ILShowTokenAndRvaComments);

        var dialog = new SettingsDialog(session.Vm);
        dialog.Show(session.Window);
        try
        {
            dialog.SelectCategoryByKey("decompiler.csharp");
            ForceRender(dialog);
            var csharpPage = dialog.FindControl<ScrollViewer>("PageDecompilerCSharp")!;
            var csharpBox = csharpPage.GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(c => string.Equals(c.Content as string, "Show tokens, RVAs and file offsets", StringComparison.Ordinal));
            Assert.NotNull(csharpBox);
            Assert.True(csharpBox!.IsChecked == true);
            csharpBox.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.ShowTokenAndRvaComments);

            dialog.SelectCategoryByKey("decompiler.il");
            ForceRender(dialog);
            var ilPage = dialog.FindControl<ScrollViewer>("PageDecompilerIL")!;
            var ilBox = ilPage.GetVisualDescendants().OfType<CheckBox>()
                .FirstOrDefault(c => string.Equals(c.Content as string, "Show tokens, RVAs and file offsets", StringComparison.Ordinal));
            Assert.NotNull(ilBox);
            Assert.True(ilBox!.IsChecked == true);
            ilBox.IsChecked = false;
            Dispatcher.UIThread.RunJobs();
            Assert.False(dialog.WorkingSettings.ILShowTokenAndRvaComments);

            Assert.True(dialog.SaveSettings());
            Assert.False(session.Vm.Workspace.Decompiler.Preferences.ShowTokenAndRvaComments);
            Assert.False(session.Vm.Workspace.Decompiler.Preferences.ILShowTokenAndRvaComments);
            var asmEditor = session.Vm.Extensions.Get<IAsmEditorExtension>()!;
            var editor = asmEditor.CSharpEditor;
            var vbEditor = asmEditor.VisualBasicEditor;
            Assert.False(editor.DecompilerPreferences.ShowTokenAndRvaComments);
            Assert.False(editor.DecompilerPreferences.ILShowTokenAndRvaComments);
            Assert.False(vbEditor.DecompilerPreferences.ShowTokenAndRvaComments);
            Assert.False(vbEditor.DecompilerPreferences.ILShowTokenAndRvaComments);

            var noComment = session.Vm.Workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.CSharp);
            Assert.True(noComment.Success, noComment.Error);
            Assert.DoesNotContain("// Token: 0x", noComment.Text);

            // Re-enable through a settings object applied on the live view model (raises Changed).
            var enabled = session.Vm.CreateSettingsSnapshot();
            enabled.ShowTokenAndRvaComments = true;
            enabled.ILShowTokenAndRvaComments = true;
            session.Vm.ApplySettings(enabled);
            Assert.True(session.Vm.Workspace.Decompiler.Preferences.ShowTokenAndRvaComments);
            Assert.True(session.Vm.Workspace.Decompiler.Preferences.ILShowTokenAndRvaComments);
            Assert.True(editor.DecompilerPreferences.ShowTokenAndRvaComments);
            Assert.True(vbEditor.DecompilerPreferences.ShowTokenAndRvaComments);
            var withComment = session.Vm.Workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.CSharp);
            Assert.True(withComment.Success, withComment.Error);
            Assert.Contains("// Token: 0x", withComment.Text);
            Assert.Contains("RVA: 0x", withComment.Text);
            Assert.Contains("File Offset: 0x", withComment.Text);

            var il = session.Vm.Workspace.Decompiler.Decompile(assembly, typeNode.Token, DecompilerLanguage.IL);
            Assert.True(il.Success, il.Error);
            Assert.Contains("// Token: 0x", il.Text);
        }
        finally
        {
            dialog.Close();
            Dispatcher.UIThread.RunJobs();
        }
    }

    private static string FindTpaAssembly(string fileName)
    {
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
        {
            foreach (var path in tpa.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                if (string.Equals(Path.GetFileName(path), fileName, StringComparison.OrdinalIgnoreCase))
                    return path;
            }
        }
        return fileName;
    }
}
