using System.Globalization;
using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;

namespace DnSpy.App.Automation;

/// <summary>
/// Drives the real desktop window from a deterministic script. Commands operate on the window's
/// view model and always execute on the UI thread, so UI flows can be tested and screenshotted
/// under Xvfb without fragile coordinate clicking.
/// </summary>
public sealed class AutomationRunner
{
    private readonly MainWindow _window;
    private readonly MainWindowViewModel _vm;
    private readonly StringBuilder _log = new();
    private string? _logPath;
    private int _exitCode;
    private bool _exitRequested;
    private SettingsDialog? _settingsDialog;
    private EditCodeWindow? _editCodeWindow;
    private SaveAssemblyDialog? _saveAssemblyDialog;
    private DebuggerWindow? _debuggerWindow;

    public AutomationRunner(MainWindow window, MainWindowViewModel vm)
    {
        _window = window;
        _vm = vm;
    }

    public IReadOnlyList<string> LogLines => _log.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    public int ExitCode => _exitCode;

    private void Log(string message)
    {
        var line = message;
        _log.AppendLine(line);
        Console.WriteLine(line);
    }

    private void WriteLogFile(string result)
    {
        if (_logPath is null)
            return;
        try
        {
            var dir = Path.GetDirectoryName(_logPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.WriteAllText(_logPath, _log + result + "\n");
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"Could not write automation log: {ex.Message}");
        }
    }

    // ---------------------------------------------------------------------
    // Script execution
    // ---------------------------------------------------------------------

    public async Task<int> RunScriptAsync(string scriptPath)
    {
        var fullScript = Path.GetFullPath(scriptPath);
        _logPath = Path.ChangeExtension(fullScript, ".log");
        _log.AppendLine($"PROFILE: {_vm.Workspace.Assemblies.Count} assemblies loaded");
        _log.AppendLine($"SCRIPT: {fullScript}");
        try
        {
            var lines = await File.ReadAllLinesAsync(fullScript);
            await RunCommandsAsync(lines, fullScript);
        }
        catch (Exception ex)
        {
            _exitCode = 1;
            Log($"FAILED: {ex.Message}");
            await TrySaveFailureScreenshotAsync(fullScript);
        }

        var result = _exitCode == 0 ? "RESULT: OK" : $"RESULT: FAILED (exit {_exitCode})";
        Log(result);
        WriteLogFile(result);
        return _exitCode;
    }

    public async Task<int> RunDirectAsync(AppOptions options)
    {
        var commands = new List<string>();
        if (options.Theme is not null)
            commands.Add($"theme {options.Theme}");
        if (options.Language is not null)
            commands.Add($"language {options.Language}");
        foreach (var file in options.Files)
            commands.Add($"open {Quote(file)}");
        if (options.MetadataAssembly is not null)
            commands.Add(options.MetadataAssembly.Length == 0 ? "metadata" : $"metadata {Quote(options.MetadataAssembly)}");
        if (options.ModuleAssembly is not null)
            commands.Add(options.ModuleAssembly.Length == 0 ? "module" : $"module {Quote(options.ModuleAssembly)}");
        if (options.Select is not null)
            commands.Add($"select {Quote(options.Select)}");
        if (options.Analyze is not null)
            commands.Add(options.Analyze.Length == 0 ? "analyze" : $"analyze {Quote(options.Analyze)}");
        if (options.Search is not null)
            commands.Add($"search {Quote(options.Search)}");
        if (options.Find is not null)
            commands.Add($"find {Quote(options.Find)}");
        if (options.ExportDirectory is not null)
            commands.Add($"export {Quote(options.ExportDirectory)}");
        if (options.ScreenshotPath is not null)
            commands.Add($"screenshot {Quote(options.ScreenshotPath)}");

        if (commands.Count == 0)
            return 0;

        try
        {
            await RunCommandsAsync(commands, "direct");
        }
        catch (Exception ex)
        {
            _exitCode = 1;
            Log($"FAILED: {ex.Message}");
            await TrySaveFailureScreenshotAsync(_logPath);
        }
        return _exitCode;
    }

    private async Task RunCommandsAsync(IEnumerable<string> lines, string source)
    {
        var lineNumber = 0;
        foreach (var raw in lines)
        {
            lineNumber++;
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;
            if (line.StartsWith("sleep ", StringComparison.OrdinalIgnoreCase))
                line = "wait " + line[6..];
            _log.AppendLine($"[{lineNumber:D3}] {source}: {line}");
            try
            {
                await ExecuteCommandAsync(line);
            }
            catch (Exception ex)
            {
                _exitCode = 1;
                Log($"[{lineNumber:D3}] FAILED: {ex.Message}");
                await TrySaveFailureScreenshotAsync(source);
                break;
            }
            if (_exitRequested)
                break;
        }
    }

    private static string Quote(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private async Task TrySaveFailureScreenshotAsync(string? source)
    {
        if (_window.Bounds.Width < 10 || _window.Bounds.Height < 10)
            return;
        try
        {
            var dir = source is not null && Path.IsPathRooted(source) ? Path.GetDirectoryName(source)! : Path.GetTempPath();
            var path = Path.Combine(dir ?? Path.GetTempPath(), $"fail-{DateTime.Now:HHmmss}.png");
            await CaptureScreenshotAsync(path);
            Log($"Failure screenshot: {path}");
        }
        catch
        {
            // best effort
        }
    }

    // ---------------------------------------------------------------------
    // Commands
    // ---------------------------------------------------------------------

    private async Task ExecuteCommandAsync(string line)
    {
        var tokens = Tokenize(line);
        if (tokens.Count == 0)
            return;
        var command = tokens[0].ToLowerInvariant();
        var args = tokens.Skip(1).ToList();
        var rest = string.Join(" ", args);

        switch (command)
        {
            case "log":
                Log(rest);
                break;

            case "open":
            {
                RequireArgs(args, "open <assembly-path>");
                var path = Path.GetFullPath(rest);
                var ok = await _vm.OpenAssemblyAsync(path, showErrors: false);
                if (!ok)
                    throw new InvalidOperationException($"Could not open assembly '{path}'.");
                Log($"Opened {Path.GetFileName(path)} ({_vm.Workspace.Assemblies.Count} assemblies loaded)");
                break;
            }

            case "select":
            {
                RequireArgs(args, "select <type-or-member>");
                var (assembly, node) = ResolveTarget(rest);
                _vm.Explorer.SelectNode(node);
                var doc = await _vm.OpenEntityAsync(assembly, node, _vm.SelectedLanguage);
                if (doc is null)
                    throw new InvalidOperationException($"Could not open '{rest}'.");
                Log($"Active document: {doc.Title} ({doc.Language}, {doc.LineCount} lines)");
                break;
            }

            case "metadata":
            {
                var assembly = ResolveAssemblyOrCurrent(args.Count > 0 ? rest : null);
                var doc = await _vm.OpenMetadataAsync(assembly);
                Log($"Active document: {doc.Title} ({doc.LineCount} lines)");
                break;
            }

            case "module":
            {
                var language = _vm.SelectedLanguage;
                string? assemblyArg = null;
                if (args.Count > 0 && TryParseLanguage(args[0], out var parsedLang))
                {
                    language = parsedLang;
                    if (args.Count > 1)
                        assemblyArg = string.Join(" ", args.Skip(1));
                }
                else if (args.Count > 0)
                {
                    assemblyArg = rest;
                }
                var assembly = ResolveAssemblyOrCurrent(assemblyArg);
                await _vm.SwitchLanguageAsync(language);
                var doc = await _vm.OpenModuleAsync(assembly, language);
                Log($"Active document: {doc.Title} ({doc.Language}, {doc.LineCount} lines)");
                break;
            }

            case "language":
            {
                RequireArgs(args, "language <csharp|il>");
                if (!TryParseLanguage(args[0], out var language))
                    throw new ArgumentException($"Unknown language '{args[0]}'. Expected csharp or il.");
                await _vm.SwitchLanguageAsync(language);
                Log($"Language: {(_vm.SelectedLanguage == DecompilerLanguage.IL ? "IL" : "C#")}");
                break;
            }

            case "theme":
            {
                RequireArgs(args, "theme <dark|light|blue>");
                if (!Enum.TryParse<ThemeKind>(args[0], ignoreCase: true, out var theme))
                    throw new ArgumentException($"Unknown theme '{args[0]}'. Expected dark, light or blue.");
                _vm.ApplyTheme(theme);
                await SettleAsync();
                Log($"Theme: {ThemeManager.Current.DisplayName}");
                break;
            }

            case "save-as-dialog":
            {
                var assembly = _vm.CurrentAssembly ?? throw new InvalidOperationException("No assembly loaded.");
                _saveAssemblyDialog?.Close();
                _saveAssemblyDialog = new SaveAssemblyDialog(_vm, assembly);
                if (args.Count > 0)
                    _saveAssemblyDialog.SetTargetPath(rest);
                _saveAssemblyDialog.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
                _saveAssemblyDialog.Position = new PixelPoint(_window.Position.X + 180, _window.Position.Y + 160);
                _saveAssemblyDialog.Show();
                await SettleAsync(100);
                Log($"Save Assembly dialog opened for {assembly.Name}");
                break;
            }

            case "save-as-dialog-confirm":
            {
                var dialog = _saveAssemblyDialog ?? _window.ActiveSaveAssemblyDialog ?? throw new InvalidOperationException("No Save Assembly dialog is open.");
                var ok = await dialog.SaveAsync();
                await SettleAsync(100);
                if (!ok)
                    throw new InvalidOperationException("Save Assembly dialog reported an error.");
                _saveAssemblyDialog = null;
                Log("Save Assembly dialog confirmed");
                break;
            }

            case "save-as-dialog-close":
                (_saveAssemblyDialog ?? _window.ActiveSaveAssemblyDialog)?.Close();
                _saveAssemblyDialog = null;
                await SettleAsync();
                Log("Save Assembly dialog closed");
                break;

            case "save-module-dialog":
            {
                if (_vm.CurrentAssembly is null)
                    throw new InvalidOperationException("No assembly loaded.");
                if (!_vm.SaveModuleCommand.CanExecute(null))
                    throw new InvalidOperationException("Save Module is not available for the current assembly.");
                _vm.SaveModuleCommand.Execute(null);
                var deadline = Environment.TickCount64 + 4000;
                while (Environment.TickCount64 < deadline && _window.ActiveSaveModuleDialog is null)
                    await Task.Delay(10);
                var dialog = _window.ActiveSaveModuleDialog ?? throw new InvalidOperationException("The Save Module dialog did not open.");
                if (args.Count > 0 && dialog.ViewModel is not null)
                    dialog.ViewModel.FileName = rest.Trim('"');
                await SettleAsync(120);
                Log($"Save Module dialog opened ({dialog.ViewModel?.FileName})");
                break;
            }

            case "save-module-dialog-confirm":
            {
                var dialog = _window.ActiveSaveModuleDialog ?? throw new InvalidOperationException("No Save Module dialog is open.");
                var ok = await dialog.SaveAsync();
                await SettleAsync(120);
                if (!ok)
                    throw new InvalidOperationException($"Save Module failed: {dialog.ViewModel?.ErrorMessage}");
                Log("Save Module dialog confirmed");
                break;
            }

            case "save-module-dialog-close":
                _window.ActiveSaveModuleDialog?.Close();
                await SettleAsync(100);
                Log("Save Module dialog closed");
                break;

            case "export-dialog":
            {
                if (_vm.CurrentAssembly is null)
                    throw new InvalidOperationException("No assembly loaded.");
                if (!_vm.ExportCommand.CanExecute(null))
                    throw new InvalidOperationException("Export is not available for the current assembly.");
                _vm.ExportCommand.Execute(null);
                var deadline = Environment.TickCount64 + 4000;
                while (Environment.TickCount64 < deadline && _window.ActiveExportToProjectDialog is null)
                    await Task.Delay(10);
                var dialog = _window.ActiveExportToProjectDialog ?? throw new InvalidOperationException("The Export to Project dialog did not open.");
                if (args.Count > 0 && dialog.ViewModel is not null)
                    dialog.ViewModel.Directory = rest.Trim('"');
                await SettleAsync(120);
                Log($"Export to Project dialog opened ({dialog.ViewModel?.Directory})");
                break;
            }

            case "export-dialog-run":
            {
                var dialog = _window.ActiveExportToProjectDialog ?? throw new InvalidOperationException("No Export to Project dialog is open.");
                var result = await dialog.ExportAsync();
                await SettleAsync(150);
                if (result is null)
                    throw new InvalidOperationException($"Export failed: {dialog.ViewModel?.ErrorMessage}");
                Log($"Exported {result.Files.Count} file(s) to {result.ProjectDirectory}");
                break;
            }

            case "export-dialog-close":
                _window.ActiveExportToProjectDialog?.Close();
                await SettleAsync(100);
                Log("Export to Project dialog closed");
                break;

            case "edit-class":
            case "edit-method":
            {
                var node = (_vm.Explorer.SelectedNode is { IsPlaceholder: false } sv ? sv.Node : null) ?? _vm.ActiveDocument?.Node;
                if (node is null)
                    throw new InvalidOperationException("Select a type or member before opening the C# editor.");
                var methodContext = command == "edit-method";
                if (!_vm.RequestCodeEdit(node, methodContext))
                    throw new InvalidOperationException(methodContext
                        ? $"'{node.DisplayName}' is not a method/member; select a method or property to use edit-method."
                        : $"'{node.DisplayName}' cannot be opened in the C# editor.");
                _editCodeWindow = await WaitForEditWindowAsync();
                await SettleAsync(120);
                Log($"Edit window: {_editCodeWindow.Title} ({_editCodeWindow.CodeText.Split('\n').Length} lines)");
                break;
            }

            case "add-class":
            {
                if (_vm.AddClassCSharpCommand.CanExecute(null))
                    _vm.AddClassCSharpCommand.Execute(null);
                else
                    throw new InvalidOperationException("Open an assembly before adding a class.");
                var deadline = Environment.TickCount64 + 4000;
                while (Environment.TickCount64 < deadline && _window.ActiveAddTypeDialog is null)
                    await Task.Delay(10);
                if (_window.ActiveAddTypeDialog is null)
                    throw new InvalidOperationException("The Add Class / Add Type dialog did not open.");
                await SettleAsync(120);
                Log($"Add type dialog: {_window.ActiveAddTypeDialog.Title}");
                break;
            }

            case "add-type-set":
            {
                RequireArgs(args, "add-type-set <field> <value>");
                if (args.Count < 1)
                    throw new ArgumentException("Usage: add-type-set <field> <value>");
                var vm = _window.ActiveAddTypeViewModel ?? throw new InvalidOperationException("No Add Type dialog is open.");
                var field = args[0].ToLowerInvariant();
                var value = args.Count > 1 ? string.Join(" ", args.Skip(1)) : "";
                switch (field)
                {
                    case "name": vm.Name = value; break;
                    case "namespace": vm.Namespace = value; break;
                    case "kind":
                        var ki = Array.FindIndex(AddTypeDialogViewModel.KindNames, k => k.Equals(value, StringComparison.OrdinalIgnoreCase));
                        if (ki < 0) throw new InvalidOperationException($"Unknown type kind '{value}'.");
                        vm.KindIndex = ki; break;
                    case "accessibility":
                        var ai = Array.FindIndex(AddTypeDialogViewModel.AccessibilityNames, a => a.Equals(value, StringComparison.OrdinalIgnoreCase));
                        if (ai < 0) throw new InvalidOperationException($"Unknown accessibility '{value}'.");
                        vm.AccessibilityIndex = ai; break;
                    case "base-type": vm.BaseType = value; break;
                    case "sealed": vm.IsSealed = bool.Parse(value); break;
                    case "static": vm.IsStatic = bool.Parse(value); break;
                    case "abstract": vm.IsAbstract = bool.Parse(value); break;
                    case "partial": vm.IsPartial = bool.Parse(value); break;
                    default: throw new InvalidOperationException($"Unknown Add Type field '{field}'.");
                }
                await SettleAsync(50);
                Log($"Add type {field} = '{value}'");
                break;
            }

            case "add-type-accept":
            {
                if (!_window.ConfirmAddType())
                    throw new InvalidOperationException($"Add Type dialog could not be accepted: {_window.ActiveAddTypeViewModel?.ValidationError}");
                _editCodeWindow = await WaitForEditWindowAsync();
                await SettleAsync(100);
                Log($"Add class window: {_editCodeWindow.Title} ({_editCodeWindow.CodeText.Split('\n').Length} lines)");
                break;
            }

            case "add-type-cancel":
                _window.CancelAddType();
                await SettleAsync(100);
                Log("Add Type dialog cancelled");
                break;

            case "add-members":
            {
                if (_vm.AddClassMembersCSharpCommand.CanExecute(null))
                    _vm.AddClassMembersCSharpCommand.Execute(null);
                else
                    throw new InvalidOperationException("Select a type or member before opening Add Class Members.");
                _editCodeWindow = await WaitForEditWindowAsync();
                await SettleAsync(100);
                Log($"Add members window: {_editCodeWindow.Title} ({_editCodeWindow.CodeText.Split('\n').Length} lines)");
                break;
            }

            case "edit-code-set":
            {
                RequireArgs(args, "edit-code-set <csharp-source>");
                var window = _editCodeWindow ?? _window.ActiveEditCodeWindow ?? throw new InvalidOperationException("No Edit Code window is open.");
                // The tokenizer preserves \n escapes inside quoted arguments.
                window.CodeText = rest.Replace("\\n", "\n");
                await SettleAsync(80);
                Log($"Set C# editor text ({window.CodeText.Length} chars)");
                break;
            }

            case "edit-code-replace":
            {
                RequireArgs(args, "edit-code-replace <old> <new>");
                if (args.Count < 2)
                    throw new ArgumentException("Usage: edit-code-replace <old> <new>");
                var window = _editCodeWindow ?? _window.ActiveEditCodeWindow ?? throw new InvalidOperationException("No Edit Code window is open.");
                var oldText = args[0];
                var newText = args[1];
                var code = window.CodeText;
                var index = code.IndexOf(oldText, StringComparison.Ordinal);
                if (index < 0)
                    throw new InvalidOperationException($"Text '{oldText}' was not found in the C# editor.");
                window.CodeText = code[..index] + newText + code[(index + oldText.Length)..];
                await SettleAsync(80);
                Log($"Replaced '{oldText}' with '{newText}' in the C# editor");
                break;
            }

            case "edit-code-compile":
            case "edit-code-compile-fail":
            {
                var window = _editCodeWindow ?? _window.ActiveEditCodeWindow ?? throw new InvalidOperationException("No Edit Code window is open.");
                var expectSuccess = command == "edit-code-compile";
                var ok = await window.CompileAsync();
                await SettleAsync(160);
                Log($"Compile result: {(ok ? "success" : "failed")} (expected {(expectSuccess ? "success" : "failure")})");
                foreach (var diag in window.ViewModel.AllDiagnostics.Take(40))
                    Log($"  DIAG {diag.CopyLine}");
                if (ok)
                {
                    _editCodeWindow = null;
                    if (!expectSuccess)
                        throw new InvalidOperationException("Expected compilation to fail, but it succeeded.");
                }
                else
                {
                    if (expectSuccess)
                        throw new InvalidOperationException("Compilation failed. See diagnostics.");
                    await SettleAsync(120);
                    Log("Window stayed open with diagnostics");
                }
                break;
            }

            case "edit-code-caret":
            {
                RequireArgs(args, "edit-code-caret <line> <column>");
                if (args.Count < 2)
                    throw new ArgumentException("Usage: edit-code-caret <line> <column>");
                var window = _editCodeWindow ?? _window.ActiveEditCodeWindow ?? throw new InvalidOperationException("No Edit Code window is open.");
                window.SetCaretPosition(int.Parse(args[0], CultureInfo.InvariantCulture), int.Parse(args[1], CultureInfo.InvariantCulture));
                await SettleAsync(60);
                Log("Edit code caret updated");
                break;
            }

            case "edit-code-complete":
            {
                var window = _editCodeWindow ?? _window.ActiveEditCodeWindow ?? throw new InvalidOperationException("No Edit Code window is open.");
                var count = await window.TriggerCompletionAsync();
                await SettleAsync(120);
                Log($"Completion items: {count}");
                break;
            }

            case "edit-code-accept-completion":
            {
                var window = _editCodeWindow ?? _window.ActiveEditCodeWindow ?? throw new InvalidOperationException("No Edit Code window is open.");
                int? index = args.Count > 0 ? int.Parse(args[0], CultureInfo.InvariantCulture) : null;
                if (!window.AcceptCompletion(index))
                    throw new InvalidOperationException("Completion popup is not open.");
                await SettleAsync(100);
                Log($"Completion accepted (index={(index?.ToString(CultureInfo.InvariantCulture) ?? "selected")})");
                break;
            }

            case "metadata-dialog":
            {
                RequireArgs(args, "metadata-dialog <create-type|edit-type|duplicate-type|create-method|edit-method|create-field|edit-field|create-property|edit-property|create-event|edit-event|edit-assembly>");
                var kind = args[0].ToLowerInvariant();
                AsyncRelayCommand metadataCommand = kind switch
                {
                    "create-type" => _vm.CreateTypeCommand,
                    "edit-type" => _vm.EditTypeCommand,
                    "duplicate-type" => _vm.DuplicateTypeCommand,
                    "create-method" => _vm.CreateMethodCommand,
                    "edit-method" => _vm.EditMethodMetadataCommand,
                    "create-field" => _vm.CreateFieldCommand,
                    "edit-field" => _vm.EditFieldCommand,
                    "create-property" => _vm.CreatePropertyCommand,
                    "edit-property" => _vm.EditPropertyCommand,
                    "create-event" => _vm.CreateEventCommand,
                    "edit-event" => _vm.EditEventCommand,
                    "edit-assembly" => _vm.EditAssemblyCommand,
                    _ => throw new InvalidOperationException($"Unknown metadata dialog kind '{kind}'."),
                };
                if (!metadataCommand.CanExecute(null))
                    throw new InvalidOperationException($"Cannot open metadata dialog '{kind}' for the current selection.");
                metadataCommand.Execute(null);
                var deadline = Environment.TickCount64 + 4000;
                while (Environment.TickCount64 < deadline && _window.ActiveMetadataDialog is null)
                    await Task.Delay(10);
                var dialog = _window.ActiveMetadataDialog ?? throw new InvalidOperationException("The metadata dialog did not open.");
                await SettleAsync(140);
                Log($"Metadata dialog: {dialog.Title} ({dialog.ViewModel.Mode})");
                break;
            }

            case "metadata-dialog-ok":
            {
                var dialog = _window.ActiveMetadataDialog ?? throw new InvalidOperationException("No metadata dialog is open.");
                var ok = await dialog.SaveAsync();
                if (!ok)
                    throw new InvalidOperationException($"Metadata dialog could not be saved: {dialog.ViewModel.ErrorMessage}");
                await SettleAsync(160);
                Log("Metadata dialog applied");
                break;
            }

            case "metadata-dialog-close":
                _window.ActiveMetadataDialog?.Close();
                await SettleAsync(100);
                Log("Metadata dialog closed");
                break;

            case "edit-code-close":
                (_editCodeWindow ?? _window.ActiveEditCodeWindow)?.CloseWindow();
                _editCodeWindow = null;
                await SettleAsync();
                Log("Edit window closed");
                break;

            case "edit-il-instructions":
            {
                var node = (_vm.Explorer.SelectedNode is { IsPlaceholder: false } sv ? sv.Node : null) ?? _vm.ActiveDocument?.Node;
                if (node is null || !_vm.RequestIlInstructions(node))
                    throw new InvalidOperationException("Select a method with a CIL body before opening Edit IL Instructions.");
                var deadline = Environment.TickCount64 + 4000;
                while (Environment.TickCount64 < deadline && _window.ActiveIlInstructionsDialog is null)
                    await Task.Delay(10);
                var dialog = _window.ActiveIlInstructionsDialog ?? throw new InvalidOperationException("The IL Instructions dialog did not open.");
                await SettleAsync(140);
                Log($"IL Instructions dialog: {dialog.Title} ({dialog.ViewModel.Instructions.Count} instructions, {dialog.ViewModel.Locals.Count} locals, {dialog.ViewModel.ExceptionHandlers.Count} exception handlers)");
                break;
            }

            case "il-instructions-apply":
            {
                var dialog = _window.ActiveIlInstructionsDialog ?? throw new InvalidOperationException("No IL Instructions dialog is open.");
                var ok = await dialog.ApplyAsync();
                if (!ok)
                    throw new InvalidOperationException($"IL Instructions apply failed: {dialog.ViewModel.ApplyError ?? dialog.ViewModel.StatusText}");
                await SettleAsync(160);
                Log("IL Instructions applied");
                break;
            }

            case "il-instructions-close":
                _window.ActiveIlInstructionsDialog?.Close();
                await SettleAsync(100);
                Log("IL Instructions dialog closed");
                break;

            case "replace-method-body-stub":
            {
                var kind = IlStubKind.Default;
                if (args.Count > 0 && !Enum.TryParse<IlStubKind>(args[0], ignoreCase: true, out kind))
                    throw new InvalidOperationException($"Unknown stub kind '{args[0]}'.");
                var node = (_vm.Explorer.SelectedNode is { IsPlaceholder: false } sv ? sv.Node : null) ?? _vm.ActiveDocument?.Node;
                await _vm.ReplaceMethodBodyWithStubAsync(node, kind);
                await SettleAsync(140);
                Log($"Replace method body stub ({kind}): {_vm.StatusMessage}");
                break;
            }

            case "copy-il-bytes":
            {
                var node = (_vm.Explorer.SelectedNode is { IsPlaceholder: false } sv ? sv.Node : null) ?? _vm.ActiveDocument?.Node;
                var hex = _vm.TryGetIlBytesHex(node);
                if (hex is null)
                    throw new InvalidOperationException("Select a method with a CIL body to copy its IL bytes.");
                Log($"IL bytes ({hex.Length / 2} bytes): {(hex.Length > 64 ? hex[..64] + "…" : hex)}");
                break;
            }

            case "rename":
            {
                RequireArgs(args, "rename <new-name>");
                var ok = await _vm.RenameNodeWithNameAsync(_vm.SelectedRenameNode, rest);
                if (!ok)
                    throw new InvalidOperationException($"Rename to '{rest}' failed. See output log.");
                Log($"Renamed selected node to '{rest}'");
                break;
            }

            case "save-as":
            {
                RequireArgs(args, "save-as <path>");
                var path = Path.GetFullPath(rest.Trim('"'));
                var assembly = _vm.CurrentAssembly ?? throw new InvalidOperationException("No assembly loaded.");
                if (!await _vm.SaveAssemblyToPathAsync(assembly, path))
                    throw new InvalidOperationException($"Save As '{path}' failed.");
                Log($"Saved copy to {path}");
                break;
            }

            case "edit-il":
            {
                var doc = await _vm.OpenAssemblyIlEditorAsync(null);
                if (doc is null || !doc.IsEditableIl)
                    throw new InvalidOperationException("Could not open the editable IL document.");
                await SettleAsync();
                Log($"Editable IL opened: {doc.Title} ({doc.LineCount} lines)");
                break;
            }

            case "il-replace":
            {
                RequireArgs(args, "il-replace <old> <new>");
                if (args.Count < 2)
                    throw new ArgumentException("Usage: il-replace <old> <new>");
                var doc = _vm.ActiveDocument ?? throw new InvalidOperationException("No active document.");
                if (!doc.IsEditableIl)
                    throw new InvalidOperationException("Active document is not an editable IL document.");
                var oldText = args[0];
                var newText = args[1];
                var index = doc.EditableText.IndexOf(oldText, StringComparison.Ordinal);
                if (index < 0)
                    throw new InvalidOperationException($"Text '{oldText}' was not found in {doc.Title}.");
                doc.EditableText = doc.EditableText[..index] + newText + doc.EditableText[(index + oldText.Length)..];
                await SettleAsync();
                Log($"Replaced '{oldText}' with '{newText}' (modified={doc.IsModified})");
                break;
            }

            case "assemble-il":
            {
                var ok = await _vm.SaveAssemblyIlAsync();
                if (!ok)
                    throw new InvalidOperationException("Assembling/applying IL failed. See output log.");
                await SettleAsync();
                Log("IL assembled and applied to the assembly; workspace reloaded");
                break;
            }

            case "script":
            {
                RequireArgs(args, "script <csharp-code>");
                _vm.ScriptCode = rest;
                _vm.ShowBottomDock(BottomDockTab.Scripting);
                await _vm.RunScriptAsync();
                await SettleAsync();
                Log($"Script status: {_vm.ScriptStatus}");
                foreach (var outputLine in _vm.ScriptOutput.Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(8))
                    Log($"  | {outputLine}");
                break;
            }

            case "script-reset":
                _vm.ResetScriptCommand.Execute(null);
                await SettleAsync();
                Log("Script state reset");
                break;

            case "expect-script":
            {
                RequireArgs(args, "expect-script <substring>");
                if (_vm.ScriptOutput.IndexOf(rest, StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException($"Expected script output to contain '{rest}'. Output:\n{_vm.ScriptOutput}");
                Log($"OK script output contains '{rest}'");
                break;
            }

            case "expect-debug-session":
            {
                RequireArgs(args, "expect-debug-session <state>");
                var latest = _vm.DebugSessions.LastOrDefault() ?? throw new InvalidOperationException("No debug session has been launched.");
                if (!string.Equals(latest.State, args[0], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Expected latest debug session state '{args[0]}', got '{latest.State}'.");
                Log($"OK debug session state is {latest.State}");
                break;
            }

            case "debugger-open":
            {
                _vm.OpenDebuggerCommand.Execute(null);
                var deadline = Environment.TickCount64 + 4000;
                while (Environment.TickCount64 < deadline && _window.ActiveDebuggerWindow is null)
                    await Task.Delay(10);
                _debuggerWindow = _window.ActiveDebuggerWindow ?? throw new InvalidOperationException("The Debugger window did not open.");
                await _debuggerWindow.InitializationTask;
                await SettleAsync(120);
                Log($"Debugger window opened ({_debuggerWindow.ViewModel.CurrentStatus})");
                break;
            }

            case "debugger-break":
            {
                RequireArgs(args, "debugger-break <source-file> <line[;line...]>");
                if (args.Count < 2)
                    throw new ArgumentException("Usage: debugger-break <source-file> <line[;line...]>");
                var window = _debuggerWindow ?? _window.ActiveDebuggerWindow ?? throw new InvalidOperationException("Open the Debugger window first with 'debugger-open'.");
                var file = Path.GetFullPath(args[0]);
                var lines = args[1].Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Select(int.Parse).ToList();
                var ok = await window.SetBreakpointsAsync(file, lines);
                if (!ok)
                    throw new InvalidOperationException($"Setting breakpoints in {file} failed.");
                await SettleAsync(80);
                Log($"Breakpoints set: {Path.GetFileName(file)}:{string.Join(",", lines)}");
                break;
            }

            case "debugger-launch":
            {
                RequireArgs(args, "debugger-launch <true|false> <program> [args...]");
                var window = _debuggerWindow ?? _window.ActiveDebuggerWindow ?? throw new InvalidOperationException("Open the Debugger window first with 'debugger-open'.");
                var stopAtEntry = bool.Parse(args[0]);
                var program = Path.GetFullPath(args[1]);
                var programArgs = args.Count > 2 ? string.Join(" ", args.Skip(2)) : null;
                var ok = await window.LaunchAsync(program, programArgs, stopAtEntry);
                if (!ok)
                {
                    var status = window.ViewModel.CurrentStatus;
                    Log($"Debugger launch reported: {status}");
                    throw new InvalidOperationException($"Debugger launch failed: {status}");
                }
                await SettleAsync(120);
                Log($"Debugger launch started: {window.ViewModel.CurrentStatus}");
                break;
            }

            case "debugger-wait-stopped":
            {
                RequireArgs(args, "debugger-wait-stopped <timeout-ms>");
                var window = _debuggerWindow ?? _window.ActiveDebuggerWindow ?? throw new InvalidOperationException("The Debugger window is not open.");
                var timeout = int.Parse(args[0], CultureInfo.InvariantCulture);
                var stopped = await window.WaitForStoppedAsync(timeout);
                await SettleAsync(150);
                if (!stopped)
                    throw new InvalidOperationException($"Debugger did not stop within {timeout} ms. Status: {window.ViewModel.CurrentStatus}");
                Log($"Debugger stopped: {window.ViewModel.CurrentStatus}; frames={window.ViewModel.StackFrames.Count}");
                break;
            }

            case "debugger-wait-exit":
            {
                RequireArgs(args, "debugger-wait-exit <timeout-ms>");
                var window = _debuggerWindow ?? _window.ActiveDebuggerWindow ?? throw new InvalidOperationException("The Debugger window is not open.");
                var timeout = int.Parse(args[0], CultureInfo.InvariantCulture);
                var exited = await window.WaitForExitAsync(timeout);
                await SettleAsync(120);
                if (!exited)
                    throw new InvalidOperationException($"Debugger session did not exit within {timeout} ms. Status: {window.ViewModel.CurrentStatus}");
                Log($"Debugger exited: {window.ViewModel.CurrentStatus}");
                break;
            }

            case "debugger-continue":
            {
                var window = _debuggerWindow ?? _window.ActiveDebuggerWindow ?? throw new InvalidOperationException("The Debugger window is not open.");
                var ok = await window.ContinueAsync();
                if (!ok)
                    throw new InvalidOperationException($"Continue failed: {window.ViewModel.CurrentStatus}");
                await SettleAsync(80);
                Log("Debugger continued");
                break;
            }

            case "debugger-close":
                (_debuggerWindow ?? _window.ActiveDebuggerWindow)?.CloseWindow();
                _debuggerWindow = null;
                await SettleAsync();
                Log("Debugger window closed");
                break;

            case "debug":
                _vm.ShowBottomDock(BottomDockTab.Debug);
                _vm.RefreshProcesses();
                await SettleAsync();
                Log($"Debug: {_vm.DebugStatus} (dotnet processes: {_vm.DebugProcesses.Count(p => p.IsDotNet)})");
                break;

            case "debug-launch":
            {
                RequireArgs(args, "debug-launch <executable-or-dll> [args...]");
                var before = _vm.DebugSessions.Count;
                await _vm.LaunchDebugTargetWithArgsAsync(rest);
                await SettleAsync();
                if (_vm.DebugSessions.Count <= before)
                    throw new InvalidOperationException($"Debug launch failed for '{rest}'.");
                Log($"Debug launch started: {_vm.DebugStatus}");
                break;
            }

            case "debug-wait":
            {
                RequireArgs(args, "debug-wait <timeout-ms>");
                var timeout = int.Parse(args[0], CultureInfo.InvariantCulture);
                var deadline = Environment.TickCount64 + Math.Clamp(timeout, 0, 30000);
                while (Environment.TickCount64 < deadline)
                {
                    var latest = _vm.DebugSessions.LastOrDefault();
                    if (latest is not null && !string.Equals(latest.State, "Running", StringComparison.OrdinalIgnoreCase))
                        break;
                    await Task.Delay(80);
                }
                var session = _vm.DebugSessions.LastOrDefault();
                Log($"Debug session: {session?.State ?? "(none)"} exit={session?.ExitCode}");
                break;
            }

            case "debug-snapshot":
            {
                RequireArgs(args, "debug-snapshot <pid>");
                var pid = int.Parse(args[0], CultureInfo.InvariantCulture);
                var snapshot = await _vm.CaptureDiagnosticsAsync(pid);
                if (snapshot is null)
                    throw new InvalidOperationException($"Diagnostics snapshot failed for PID {pid}.");
                await SettleAsync();
                Log($"Diagnostics snapshot for PID {pid}: success={snapshot.Success}, runtime={snapshot.RuntimeVersion ?? "?"}, assemblies={snapshot.LoadedAssemblies.Count}, error={snapshot.Error ?? "(none)"}");
                break;
            }

            case "processes":
            {
                _vm.OpenProcessExplorerCommand.Execute(null);
                await SettleAsync();
                Log($"Active document: {_vm.ActiveDocument?.Title ?? "(none)"}");
                break;
            }

            case "resource":
            {
                RequireArgs(args, "resource <resource-name>");
                var assembly = _vm.CurrentAssembly ?? throw new InvalidOperationException("No assembly loaded.");
                var resourceName = rest.Trim('"');
                var assemblyNode = _vm.Workspace.Assemblies.FirstOrDefault(a => a.EnumerateAllNodes().Any(n => n.Kind == AssemblyNodeKind.Resource && n.Name == resourceName));
                if (assemblyNode is null)
                    throw new InvalidOperationException($"Resource '{resourceName}' was not found in loaded assemblies.");
                var node = assemblyNode.EnumerateAllNodes().First(n => n.Kind == AssemblyNodeKind.Resource && n.Name == resourceName);
                _vm.Explorer.SelectNode(node);
                await _vm.OpenNodeAsync(node, recordHistory: false);
                await SettleAsync();
                Log($"Resource document: {_vm.ActiveDocument?.Title ?? "(none)"} ({_vm.ActiveDocument?.LineCount ?? 0} lines)");
                break;
            }

            case "settings":
            {
                _settingsDialog?.Close();
                _settingsDialog = new SettingsDialog(_vm);
                _settingsDialog.WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.Manual;
                _settingsDialog.Position = new PixelPoint(_window.Position.X + 90, _window.Position.Y + 60);
                _settingsDialog.Show();
                await SettleAsync(120);
                Log("Settings dialog opened");
                break;
            }

            case "settings-close":
                _settingsDialog?.Close();
                _settingsDialog = null;
                await SettleAsync();
                Log("Settings dialog closed");
                break;

            case "select-settings-category":
            {
                RequireArgs(args, "select-settings-category <0-4>");
                if (_settingsDialog is not null)
                {
                    var index = int.Parse(args[0], CultureInfo.InvariantCulture);
                    _settingsDialog.SelectCategory(index);
                    await SettleAsync(100);
                }
                Log("Settings category selected");
                break;
            }

            case "select-settings-page":
            {
                RequireArgs(args, "select-settings-page <page-key>");
                if (_settingsDialog is not null)
                {
                    if (!_settingsDialog.SelectCategoryByKey(args[0]))
                        throw new InvalidOperationException($"Unknown settings page key '{args[0]}'.");
                    await SettleAsync(100);
                }
                Log($"Settings page selected: {args[0]}");
                break;
            }

            case "screenshot-dialog":
            {
                RequireArgs(args, "screenshot-dialog <file.png>");
                var path = Path.GetFullPath(rest.Trim('"'));
                Window? dialog = (Window?)_settingsDialog ?? (Window?)_saveAssemblyDialog ?? (Window?)_debuggerWindow ?? (Window?)_editCodeWindow ?? (Window?)_window.ActiveDebuggerWindow ?? (Window?)_window.ActiveSaveAssemblyDialog ?? (Window?)_window.ActiveMetadataDialog ?? (Window?)_window.ActiveIlInstructionsDialog ?? (Window?)_window.ActiveAddTypeDialog ?? (Window?)_window.ActiveExportToProjectDialog ?? (Window?)_window.ActiveSaveModuleDialog ?? _window.ActiveEditCodeWindow;
                if (dialog is null)
                    throw new InvalidOperationException("No dialog is open for 'screenshot-dialog'.");
                await CaptureWindowAsync(dialog, path);
                Log($"Dialog screenshot: {path}");
                break;
            }

            case "search":
            {
                RequireArgs(args, "search <query>");
                _vm.Search.Query = rest;
                await _vm.RunSearchAsync();
                var count = _vm.Search.Groups.Sum(g => g.Count);
                Log($"Search \"{rest}\": {count} result(s) · {_vm.Search.Status}");
                break;
            }

            case "search-option":
            {
                RequireArgs(args, "search-option <kind|scope|case|whole|regex> <value>");
                ApplySearchOption(args);
                break;
            }

            case "analyze":
            {
                AssemblyTreeNode node;
                if (args.Count > 0)
                {
                    var (assembly, target) = ResolveTarget(rest);
                    _vm.Explorer.SelectNode(target);
                    node = target;
                }
                else
                {
                    node = _vm.AnalyzeTargetNode ?? throw new InvalidOperationException("Select a node before running 'analyze'.");
                }
                await _vm.AnalyzeNodeAsync(node);
                Log($"Analyzer: {_vm.Analyzer.TargetTitle} — {_vm.Analyzer.Summary} ({_vm.Analyzer.Groups.Count} groups)");
                break;
            }

            case "dock":
            {
                RequireArgs(args, "dock <search|analyzer|output|close>");
                switch (args[0].ToLowerInvariant())
                {
                    case "search": _vm.ShowBottomDock(BottomDockTab.Search); break;
                    case "analyzer": _vm.ShowBottomDock(BottomDockTab.Analyzer); break;
                    case "output": _vm.ShowBottomDock(BottomDockTab.Output); break;
                    case "close": _vm.IsBottomDockVisible = false; break;
                    default: throw new ArgumentException($"Unknown dock panel '{args[0]}'.");
                }
                await SettleAsync();
                Log($"Dock: {(_vm.IsBottomDockVisible ? _vm.SelectedBottomTab.ToString() : "closed")}");
                break;
            }

            case "find":
            {
                RequireArgs(args, "find <query>");
                var doc = _vm.ActiveDocument ?? throw new InvalidOperationException("No active document for 'find'.");
                doc.OpenFind(rest);
                await SettleAsync();
                Log($"Find \"{rest}\": {doc.Matches.Count} match(es) · {doc.FindStatus}");
                break;
            }

            case "close-find":
            {
                _vm.ActiveDocument?.CloseFind();
                await SettleAsync();
                Log("Find bar closed");
                break;
            }

            case "export":
            {
                RequireArgs(args, "export <target-directory>");
                var dir = Path.GetFullPath(rest);
                var ok = await _vm.ExportToDirectoryAsync(dir);
                if (!ok)
                    throw new InvalidOperationException($"Export to '{dir}' failed. See output log.");
                Log($"Exported to {dir}");
                break;
            }

            case "reload":
            {
                var assembly = _vm.CurrentAssembly ?? throw new InvalidOperationException("No assembly loaded.");
                if (!await _vm.ReloadAssemblyAsync(assembly))
                    throw new InvalidOperationException("Reload failed.");
                Log($"Reloaded {Path.GetFileName(assembly.Path)}");
                break;
            }

            case "close-tab":
                _vm.CloseDocument(_vm.ActiveDocument);
                Log($"Active document: {_vm.ActiveDocument?.Title ?? "(none)"}");
                break;

            case "close-all":
            case "welcome":
                _vm.CloseAllDocuments();
                _vm.IsBottomDockVisible = false;
                Log("All documents closed; showing welcome page");
                break;

            case "resize":
            {
                RequireArgs(args, "resize <width> <height>");
                var w = double.Parse(args[0], CultureInfo.InvariantCulture);
                var h = double.Parse(args[1], CultureInfo.InvariantCulture);
                _window.Width = w;
                _window.Height = h;
                await SettleAsync();
                Log($"Resized window to {w:0}x{h:0}");
                break;
            }

            case "wait":
            {
                RequireArgs(args, "wait <milliseconds>");
                var ms = int.Parse(args[0], CultureInfo.InvariantCulture);
                await Task.Delay(Math.Clamp(ms, 0, 30000));
                break;
            }

            case "screenshot":
            {
                RequireArgs(args, "screenshot <file.png>");
                var path = Path.GetFullPath(rest.Trim('"'));
                await CaptureScreenshotAsync(path);
                Log($"Screenshot: {path}");
                break;
            }

            case "dump":
                DumpState();
                break;

            case "expect-doc":
            {
                RequireArgs(args, "expect-doc <substring>");
                var doc = _vm.ActiveDocument ?? throw new InvalidOperationException("Expected an active document, but none is open.");
                if (doc.Title.IndexOf(rest, StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException($"Expected active document title to contain '{rest}', got '{doc.Title}'.");
                Log($"OK document title contains '{rest}'");
                break;
            }

            case "expect-text":
            {
                RequireArgs(args, "expect-text <substring>");
                var doc = _vm.ActiveDocument ?? throw new InvalidOperationException("Expected an active document, but none is open.");
                if (doc.Text.IndexOf(rest, StringComparison.OrdinalIgnoreCase) < 0)
                    throw new InvalidOperationException($"Expected document text to contain '{rest}'.");
                Log($"OK document text contains '{rest}'");
                break;
            }

            case "expect-search":
            {
                RequireArgs(args, "expect-search <min-results>");
                var min = int.Parse(args[0], CultureInfo.InvariantCulture);
                var count = _vm.Search.Groups.Sum(g => g.Count);
                if (count < min)
                    throw new InvalidOperationException($"Expected at least {min} search result(s), got {count}.");
                Log($"OK search returned {count} result(s)");
                break;
            }

            case "expect-analyzer":
            {
                RequireArgs(args, "expect-analyzer <min-groups>");
                var min = int.Parse(args[0], CultureInfo.InvariantCulture);
                if (!_vm.Analyzer.HasResult || _vm.Analyzer.Groups.Count < min)
                    throw new InvalidOperationException($"Expected at least {min} analyzer group(s), got {_vm.Analyzer.Groups.Count} (has result: {_vm.Analyzer.HasResult}).");
                Log($"OK analyzer returned {_vm.Analyzer.Groups.Count} group(s)");
                break;
            }

            case "expect-workspace":
            {
                RequireArgs(args, "expect-workspace <min-assemblies>");
                var min = int.Parse(args[0], CultureInfo.InvariantCulture);
                if (_vm.Workspace.Assemblies.Count < min)
                    throw new InvalidOperationException($"Expected at least {min} loaded assembly(ies), got {_vm.Workspace.Assemblies.Count}.");
                Log($"OK workspace has {_vm.Workspace.Assemblies.Count} assembly(ies)");
                break;
            }

            case "expect-theme":
            {
                RequireArgs(args, "expect-theme <dark|light|blue>");
                if (!string.Equals(ThemeManager.CurrentKind.ToString(), args[0], StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException($"Expected theme '{args[0]}', got '{ThemeManager.CurrentKind}'.");
                Log($"OK theme is {ThemeManager.CurrentKind}");
                break;
            }

            case "expect-line-count":
            {
                RequireArgs(args, "expect-line-count <min-lines>");
                var min = int.Parse(args[0], CultureInfo.InvariantCulture);
                var doc = _vm.ActiveDocument ?? throw new InvalidOperationException("No active document.");
                if (doc.LineCount < min)
                    throw new InvalidOperationException($"Expected at least {min} lines, got {doc.LineCount}.");
                Log($"OK document has {doc.LineCount} lines");
                break;
            }

            case "exit":
            {
                if (args.Count > 0 && int.TryParse(args[0], out var code))
                    _exitCode = code;
                _exitRequested = true;
                break;
            }

            default:
                throw new ArgumentException($"Unknown automation command '{tokens[0]}'.");
        }
    }

    private void ApplySearchOption(List<string> args)
    {
        if (args.Count < 2)
            throw new ArgumentException("search-option requires <name> <value>.");
        switch (args[0].ToLowerInvariant())
        {
            case "kind":
                _vm.Search.KindIndex = args[1].ToLowerInvariant() switch
                {
                    "all" => 0, "types" => 1, "members" => 2, "strings" => 3,
                    _ => throw new ArgumentException($"Unknown search kind '{args[1]}'."),
                };
                break;
            case "scope":
                _vm.Search.ScopeIndex = args[1].ToLowerInvariant() switch
                {
                    "all" => 0, "current" => 1,
                    _ => throw new ArgumentException($"Unknown search scope '{args[1]}'."),
                };
                break;
            case "case":
                _vm.Search.MatchCase = ParseBool(args[1]);
                break;
            case "whole":
                _vm.Search.WholeWord = ParseBool(args[1]);
                break;
            case "regex":
                _vm.Search.UseRegex = ParseBool(args[1]);
                break;
            default:
                throw new ArgumentException($"Unknown search option '{args[0]}'.");
        }
        Log($"Search option {args[0]} = {args[1]}");
    }

    private static bool ParseBool(string value) => value.ToLowerInvariant() switch
    {
        "1" or "true" or "on" or "yes" => true,
        "0" or "false" or "off" or "no" => false,
        _ => throw new ArgumentException($"Expected true/false, got '{value}'."),
    };

    private void DumpState()
    {
        Log($"STATE assemblies={_vm.Workspace.Assemblies.Count} docs={_vm.Documents.Count} active=\"{_vm.ActiveDocument?.Title ?? "(none)"}\" " +
            $"theme={ThemeManager.CurrentKind} dock={(_vm.IsBottomDockVisible ? _vm.SelectedBottomTab.ToString() : "closed")} " +
            $"search={_vm.Search.Groups.Sum(g => g.Count)} analyzerGroups={_vm.Analyzer.Groups.Count}");
    }

    // ---------------------------------------------------------------------
    // Resolution helpers
    // ---------------------------------------------------------------------

    private LoadedAssembly ResolveAssemblyOrCurrent(string? nameOrPath)
    {
        if (!string.IsNullOrWhiteSpace(nameOrPath))
        {
            var text = nameOrPath.Trim();
            var byPath = _vm.Workspace.FindByPath(text);
            if (byPath is not null)
                return byPath;
            var byName = _vm.Workspace.FindByName(text);
            if (byName is not null)
                return byName;
            var candidate = _vm.Workspace.Assemblies.FirstOrDefault(a =>
                a.Path.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                a.Name.Contains(text, StringComparison.OrdinalIgnoreCase));
            if (candidate is not null)
                return candidate;
            throw new ArgumentException($"Assembly '{nameOrPath}' is not loaded.");
        }
        return _vm.CurrentAssembly ?? _vm.Workspace.Assemblies.LastOrDefault()
            ?? throw new InvalidOperationException("No assembly is loaded. Run 'open <path>' first.");
    }

    private (LoadedAssembly Assembly, AssemblyTreeNode Node) ResolveTarget(string target)
    {
        target = target.Trim().Trim('"');
        if (target.Length == 0)
            throw new ArgumentException("Target is empty.");

        if (target.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
            int.TryParse(target[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var tokenValue))
        {
            foreach (var assembly in PreferredAssemblies())
            {
                var node = assembly.FindNodeByToken(tokenValue);
                if (node is not null)
                    return (assembly, node);
            }
            throw new ArgumentException($"Token 0x{tokenValue:X8} was not found in any loaded assembly.");
        }

        var parts = target.Split("::", 2, StringSplitOptions.TrimEntries);
        if (parts.Length == 2)
        {
            var type = ResolveType(parts[0]);
            var memberName = parts[1];
            var children = type.Node.GetChildren();
            var member = children.FirstOrDefault(c =>
                string.Equals(c.Name, memberName, StringComparison.Ordinal) ||
                string.Equals(c.DisplayName, memberName, StringComparison.Ordinal) ||
                string.Equals(c.DisplayName, memberName + "()", StringComparison.Ordinal) ||
                (c.DisplayName.StartsWith(memberName + "(", StringComparison.Ordinal)) ||
                string.Equals(c.FullName, type.Node.FullName + "::" + memberName, StringComparison.Ordinal) ||
                (c.FullName is not null && c.FullName.EndsWith("::" + memberName, StringComparison.Ordinal)));
            if (member is null)
            {
                var candidates = string.Join(", ", children.Where(c => c.Kind != AssemblyNodeKind.Type).Select(c => c.DisplayName).Take(8));
                throw new ArgumentException($"Member '{memberName}' was not found on '{type.Node.FullName}'. Available: {candidates}");
            }
            return (type.Assembly, member);
        }

        var resolved = ResolveType(target);
        return (resolved.Assembly, resolved.Node);
    }

    private (LoadedAssembly Assembly, AssemblyTreeNode Node) ResolveType(string typeName)
    {
        var normalized = typeName.Replace('+', '/').Trim();
        foreach (var assembly in PreferredAssemblies())
        {
            var node = assembly.FindTypeNode(normalized);
            if (node is not null)
                return (assembly, node);
            // Also accept C#-style generic spelling without arity, e.g. TaskBoard or List
            var bySimple = assembly.EnumerateAllNodes().FirstOrDefault(n =>
                n.Kind == AssemblyNodeKind.Type &&
                (string.Equals(n.Name, normalized, StringComparison.Ordinal) ||
                 n.Name.StartsWith(normalized + "<", StringComparison.Ordinal) ||
                 string.Equals(n.FullName?.Replace('+', '/'), normalized.Replace("<", "`").Split('`')[0], StringComparison.Ordinal)));
            if (bySimple is not null)
                return (assembly, bySimple);
        }
        var loaded = string.Join(", ", _vm.Workspace.Assemblies.Select(a => a.Name));
        throw new ArgumentException($"Type '{typeName}' was not found in loaded assemblies ({loaded}).");
    }

    private IEnumerable<LoadedAssembly> PreferredAssemblies()
    {
        var current = _vm.CurrentAssembly;
        if (current is not null)
            yield return current;
        foreach (var assembly in _vm.Workspace.Assemblies)
        {
            if (!ReferenceEquals(assembly, current))
                yield return assembly;
        }
    }

    private static bool TryParseLanguage(string text, out DecompilerLanguage language)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "csharp":
            case "c#":
            case "cs":
                language = DecompilerLanguage.CSharp;
                return true;
            case "il":
                language = DecompilerLanguage.IL;
                return true;
            default:
                language = DecompilerLanguage.CSharp;
                return false;
        }
    }

    private static void RequireArgs(List<string> args, string usage)
    {
        if (args.Count == 0)
            throw new ArgumentException($"Missing arguments. Usage: {usage}");
    }

    // ---------------------------------------------------------------------
    // Rendering
    // ---------------------------------------------------------------------

    private static async Task SettleAsync(int delayMs = 90)
    {
        // Callers already awaited the real work (compile/decompile/search/render); a fixed
        // sleep-like delay only slows automation. One short yield lets queued timers/layout
        // run before the second render pass, regardless of the requested settle time.
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
        await Task.Delay(Math.Min(delayMs, 16));
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Render);
    }

    private async Task<EditCodeWindow> WaitForEditWindowAsync()
    {
        var deadline = Environment.TickCount64 + 4000;
        EditCodeWindow? window = null;
        while (Environment.TickCount64 < deadline)
        {
            window = _window.ActiveEditCodeWindow;
            if (window is not null)
                break;
            await Task.Delay(10);
        }
        if (window is null)
            throw new InvalidOperationException("The Edit Code window did not open.");
        await window.InitializationTask;
        await SettleAsync(100);
        return window;
    }

    private async Task CaptureScreenshotAsync(string path)
    {
        await SettleAsync(160);
        await CaptureWindowAsync(_window, path);
    }

    private async Task CaptureWindowAsync(Window window, string path)
    {
        if (window.Bounds.Width < 1 || window.Bounds.Height < 1)
            throw new InvalidOperationException("Window has no layout yet; cannot capture a screenshot.");
        var scale = window.RenderScaling > 0 ? window.RenderScaling : 1.0;
        var pixelWidth = Math.Max(1, (int)Math.Round(window.Bounds.Width * scale));
        var pixelHeight = Math.Max(1, (int)Math.Round(window.Bounds.Height * scale));
        var bitmap = new RenderTargetBitmap(new PixelSize(pixelWidth, pixelHeight), new Vector(96 * scale, 96 * scale));
        bitmap.Render(window);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
            Directory.CreateDirectory(directory);
        bitmap.Save(path, PngBitmapEncoderOptions.Default);
        await Task.CompletedTask;
    }

    // ---------------------------------------------------------------------
    // Tokenizer
    // ---------------------------------------------------------------------

    public static List<string> Tokenize(string line)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var inQuotes = false;
        var hasToken = false;

        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (inQuotes)
            {
                if (c == '\\' && i + 1 < line.Length)
                {
                    var next = line[i + 1];
                    switch (next)
                    {
                        case 'n': current.Append('\n'); i++; break;
                        case 'r': current.Append('\r'); i++; break;
                        case 't': current.Append('\t'); i++; break;
                        case '"': current.Append('"'); i++; break;
                        case '\\': current.Append('\\'); i++; break;
                        default: current.Append(c); break;
                    }
                }
                else if (c == '"')
                {
                    inQuotes = false;
                }
                else
                {
                    current.Append(c);
                }
            }
            else
            {
                if (c == '#')
                    break;
                if (c == '"')
                {
                    inQuotes = true;
                    hasToken = true;
                }
                else if (char.IsWhiteSpace(c))
                {
                    if (hasToken)
                    {
                        tokens.Add(current.ToString());
                        current.Clear();
                        hasToken = false;
                    }
                }
                else
                {
                    current.Append(c);
                    hasToken = true;
                }
            }
        }
        if (hasToken)
            tokens.Add(current.ToString());
        return tokens;
    }
}
