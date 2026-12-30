using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;

namespace DnSpy.App.TearHost;

/// <summary>Line-oriented headless harness used by the Tear model tests (tests/tear).</summary>
internal static class Program
{
	private const string SampleText =
		"class Demo\n" +
		"{\n" +
		"    int alpha = 1;\n" +
		"    int beta = 2;\n" +
		"    string link = \"https://example.com/path\";\n" +
		"}\n";

	private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = false };
	private static Window? _window;
	private static CodeView? _code;
	private static HighlightedDocument? _document;
	private static HexDocument? _hex;
	private static AssemblyWorkspace? _ilWorkspace;
	private static LoadedAssembly? _ilAssembly;
	private static IlInstructionsViewModel? _ilVm;
	private static string? _ilCachedPath;
	private static int _ilCachedToken;
	private static ReplHistory? _repl;
	private static int _replAutoId;
	private static MainWindowViewModel? _ssVm;
	private static string? _ssProfile;
	private static BookmarkPanelViewModel? _bookmarkPanel;
	private static SettingsService? _bookmarkSettings;
	private static string? _bookmarkProfile;
	private static CodeDocumentViewModel? _bookmarkDocument;
	private static CodeDocumentViewModel? _docVm;
	private static CodeDocumentView? _docView;
	private static Window? _docWindow;
	private static AssemblyWorkspace? _sampleWorkspace;
	private static LoadedAssembly? _sampleAssembly;
	private static MainWindowViewModel? _srVm;
	private static HeadlessDialogService? _srDialogs;
	private static LoadedAssembly? _srAssembly;
	private static SettingsService? _srSettings;
	private static string? _srDir;
	private static JsonObject _srLast = new();
	private static int _srDirtySeq;
	private static SettingsService? _settings;
	private static string? _settingsProfile;
	private static MainWindowViewModel? _shellVm;
	private static MainWindow? _shellWindow;
	private static string? _shellProfile;
	private static string DocSampleText =>
		"alpha beta alpha gamma\n" +
		"alpha beta alpha\n";

	private static int Main()
	{
		AppBuilder.Configure<App>()
			.UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false, ShouldRenderOnUIThread = true })
			.UseSkia()
			.WithInterFont()
			.SetupWithoutStarting();
		string? line;
		while ((line = Console.ReadLine()) is not null) {
			if (string.IsNullOrWhiteSpace(line))
				continue;
			JsonObject reply;
			try {
				var request = JsonNode.Parse(line)!.AsObject();
				reply = Handle(request);
			}
			catch (Exception ex) {
				reply = new JsonObject { ["ok"] = false, ["error"] = ex.Message };
			}
			reply["ok"] = reply.TryGetPropertyValue("ok", out var ok) && ok?.GetValue<bool>() == true;
			Console.WriteLine(reply.ToJsonString(JsonOptions));
			Console.Out.Flush();
		}
		Close();
		return 0;
	}

	private static JsonObject Handle(JsonObject request)
	{
		string op = request["op"]?.GetValue<string>() ?? "";
		switch (op) {
			case "reset":
				Reset(request["hoverDelayMs"]?.GetValue<int>() ?? 20);
				return new JsonObject { ["ok"] = true };
			case "move": {
				EnsureOpen();
				var p = PointFor(request["line"]!.GetValue<int>(), request["column"]!.GetValue<int>());
				_window!.MouseMove(p, RawInputModifiers.None);
				Pump(0);
				return new JsonObject { ["ok"] = true };
			}
			case "leave":
				EnsureOpen();
				_window!.MouseMove(new Point(3, 3), RawInputModifiers.None);
				Pump(0);
				return new JsonObject { ["ok"] = true };
			case "click": {
				EnsureOpen();
				var p = PointFor(request["line"]!.GetValue<int>(), request["column"]!.GetValue<int>());
				_window!.MouseMove(p, RawInputModifiers.None);
				_window!.MouseDown(p, MouseButton.Left, RawInputModifiers.None);
				_window!.MouseUp(p, MouseButton.Left, RawInputModifiers.None);
				Pump(0);
				return new JsonObject { ["ok"] = true };
			}
			case "hoverTick": {
				EnsureOpen();
				FireHoverTimerIfPending();
				return new JsonObject { ["ok"] = true };
			}
			case "moveGlyph": {
				EnsureOpen();
				var p = GlyphPointFor(request["line"]!.GetValue<int>());
				_window!.MouseMove(p, RawInputModifiers.None);
				Pump(0);
				return new JsonObject { ["ok"] = true };
			}
			case "glyphTick": {
				EnsureOpen();
				FireGlyphHoverTimerIfPending();
				return new JsonObject { ["ok"] = true };
			}
			case "glyphHideTick": {
				EnsureOpen();
				FireGlyphHideTimerIfPending();
				return new JsonObject { ["ok"] = true };
			}
			case "snapshot": {
				EnsureOpen();
				return Snapshot();
			}
			case "hexReset": {
				_hex?.Dispose();
				string hex = request["hex"]?.GetValue<string>() ?? "";
				_hex = HexDocument.FromBytes(Convert.FromHexString(hex), "tear.bin");
				return new JsonObject { ["ok"] = true };
			}
			case "hexSet": {
				EnsureHex();
				bool changed = _hex!.SetByte(request["offset"]!.GetValue<long>(), (byte)request["value"]!.GetValue<int>());
				return new JsonObject { ["ok"] = true, ["changed"] = changed };
			}
			case "hexInsert": {
				EnsureHex();
				var data = Convert.FromHexString(request["hex"]!.GetValue<string>());
				bool changed = _hex!.InsertBytes(request["offset"]!.GetValue<long>(), data);
				return new JsonObject { ["ok"] = true, ["changed"] = changed };
			}
			case "hexReplace": {
				EnsureHex();
				var data = Convert.FromHexString(request["hex"]?.GetValue<string>() ?? "");
				bool changed = _hex!.ReplaceBytes(
					request["offset"]!.GetValue<long>(),
					request["remove"]!.GetValue<long>(),
					data);
				return new JsonObject { ["ok"] = true, ["changed"] = changed };
			}
			case "hexDelete": {
				EnsureHex();
				bool changed = _hex!.DeleteBytes(request["offset"]!.GetValue<long>(), request["count"]!.GetValue<long>());
				return new JsonObject { ["ok"] = true, ["changed"] = changed };
			}
			case "hexUndo": {
				EnsureHex();
				return new JsonObject { ["ok"] = true, ["changed"] = _hex!.Undo() };
			}
			case "hexRedo": {
				EnsureHex();
				return new JsonObject { ["ok"] = true, ["changed"] = _hex!.Redo() };
			}
			case "hexSave": {
				EnsureHex();
				_hex!.MarkSaved();
				return new JsonObject { ["ok"] = true };
			}
			case "hexSnapshot": {
				EnsureHex();
				return new JsonObject {
					["ok"] = true,
					["bytes"] = Convert.ToHexString(_hex!.Bytes),
					["dirty"] = _hex.IsDirty,
					["canUndo"] = _hex.CanUndo,
					["canRedo"] = _hex.CanRedo,
					["undoCount"] = _hex.UndoCount,
				};
			}
			case "ilReset": {
				ResetIl(request["assembly"]?.GetValue<string>());
				return IlSnapshot();
			}
			case "ilAddNop": {
				EnsureIl();
				_ilVm!.AddInstructionCommand.Execute(null);
				return IlSnapshot();
			}
			case "ilUndo": {
				EnsureIl();
				_ilVm!.UndoCommand.Execute(null);
				return IlSnapshot();
			}
			case "ilRedo": {
				EnsureIl();
				_ilVm!.RedoCommand.Execute(null);
				return IlSnapshot();
			}
			case "ilApply": {
				EnsureIl(afterUndo: true);
				_ilVm!.Apply();
				return IlSnapshot();
			}
			case "ilSnapshot": {
				EnsureIl();
				return IlSnapshot();
			}
			case "replReset": {
				_repl = new ReplHistory();
				_replAutoId = 0;
				if (request["commands"] is JsonArray commands) {
					foreach (var command in commands)
						_repl.Add(command?.GetValue<string>() ?? "");
				}
				return ReplSnapshot();
			}
			case "replAdd": {
				EnsureRepl();
				string command = request["command"]?.GetValue<string>() ?? "";
				if (command.Length == 0)
					command = "new-" + _replAutoId++;
				_repl!.Add(command);
				var snap = ReplSnapshot();
				snap["added"] = command;
				return snap;
			}
			case "replPrev": {
				EnsureRepl();
				bool moved = _repl!.SelectPrevious(request["text"]?.GetValue<string>());
				var snap = ReplSnapshot();
				snap["moved"] = moved;
				return snap;
			}
			case "replNext": {
				EnsureRepl();
				bool moved = _repl!.SelectNext(request["text"]?.GetValue<string>());
				var snap = ReplSnapshot();
				snap["moved"] = moved;
				return snap;
			}
			case "replResetSelection": {
				EnsureRepl();
				_repl!.ResetSelection();
				return ReplSnapshot();
			}
			case "replClear": {
				EnsureRepl();
				_repl!.Clear();
				return ReplSnapshot();
			}
			case "replSnapshot": {
				EnsureRepl();
				return ReplSnapshot();
			}
			case "ssReset": {
				_ssVm?.Workspace.Dispose();
				_ssProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-ss-{Environment.ProcessId}");
				try { if (Directory.Exists(_ssProfile)) Directory.Delete(_ssProfile, true); } catch { }
				Directory.CreateDirectory(_ssProfile);
				var settings = new SettingsService(_ssProfile);
				settings.Load();
				settings.Current.StringSearcherFilterText = "critical:";
				settings.Save();
				_ssVm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
				WaitTask(_ssVm.OpenAssemblyAsync(Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll"), showErrors: false));
				return StringSearcherSnapshot();
			}
			case "ssSetQuery": {
				EnsureSs();
				_ssVm!.StringSearcher.Query = request["query"]?.GetValue<string>() ?? "";
				WaitTask(_ssVm.StringSearcher.RunSearchAsync());
				return StringSearcherSnapshot();
			}
			case "ssSetFilter": {
				EnsureSs();
				_ssVm!.StringSearcher.FilterText = request["filter"]?.GetValue<string>() ?? "";
				Pump(0);
				return StringSearcherSnapshot();
			}
			case "ssSetOption": {
				EnsureSs();
				var ss = _ssVm!.StringSearcher;
				bool value = request["value"]?.GetValue<bool>() ?? false;
				switch (request["name"]?.GetValue<string>() ?? "") {
					case "matchCase": ss.MatchCase = value; break;
					case "wholeWord": ss.WholeWord = value; break;
					case "useRegex": ss.UseRegex = value; break;
					case "matchFormattedString": ss.MatchFormattedString = value; break;
					case "showCompilerGenerated": ss.ShowCompilerGenerated = value; break;
					default: throw new InvalidOperationException("unknown string searcher option");
				}
				Pump(0);
				return StringSearcherSnapshot();
			}
			case "ssSort": {
				EnsureSs();
				_ssVm!.StringSearcher.SortBy(request["column"]?.GetValue<string>() ?? "");
				Pump(0);
				return StringSearcherSnapshot();
			}
			case "ssReload": {
				if (_ssProfile is null)
					throw new InvalidOperationException("ssReset first");
				_ssVm?.Workspace.Dispose();
				var settings = new SettingsService(_ssProfile);
				_ssVm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
				WaitTask(_ssVm.OpenAssemblyAsync(Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll"), showErrors: false));
				return StringSearcherSnapshot();
			}
			case "ssSnapshot": {
				EnsureSs();
				return StringSearcherSnapshot();
			}
			case "bmReset": {
				_bookmarkProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-bookmarks-{Environment.ProcessId}");
				try { if (Directory.Exists(_bookmarkProfile)) Directory.Delete(_bookmarkProfile, true); } catch { }
				Directory.CreateDirectory(_bookmarkProfile);
				_bookmarkSettings = new SettingsService(_bookmarkProfile);
				_bookmarkSettings.Load();
				_bookmarkPanel = new BookmarkPanelViewModel(_bookmarkSettings);
				_bookmarkPanel.Initialize(_bookmarkSettings.Current);
				_bookmarkDocument = CreateSyntheticDocument();
				_bookmarkPanel.Add(MakeBookmark("Alpha report", "hot fix, review", 0x06000001, 10, 2, "/tmp/tear/Alpha.dll", "Alpha.dll", "Alpha.cs"), _bookmarkDocument);
				_bookmarkPanel.Add(MakeBookmark("Beta", "backend", 0x06000002, 20, 1, "/tmp/tear/Beta.dll", "Beta.dll", "Beta.cs"), _bookmarkDocument);
				_bookmarkPanel.Add(MakeBookmark("hot fix notes", "misc", 0x06000003, 30, 1, "/tmp/tear/Notes.dll", "Notes.dll", "Notes.cs"), _bookmarkDocument);
				return BookmarkSnapshot();
			}
			case "bmAdd": {
				EnsureBookmarks();
				var entry = MakeBookmark(
					request["name"]?.GetValue<string>() ?? "Gamma added",
					request["labels"]?.GetValue<string>() ?? "new",
					request["token"]?.GetValue<int>() ?? 0x06000009,
					request["line"]?.GetValue<int>() ?? 40,
					request["column"]?.GetValue<int>() ?? 1,
					"/tmp/tear/Gamma.dll", "Gamma.dll", "Gamma.cs");
				_bookmarkPanel!.Add(entry, _bookmarkDocument);
				return BookmarkSnapshot();
			}
			case "bmSetFilter": {
				EnsureBookmarks();
				_bookmarkPanel!.FilterText = request["filter"]?.GetValue<string>() ?? "";
				return BookmarkSnapshot();
			}
			case "bmSort": {
				EnsureBookmarks();
				_bookmarkPanel!.SortBy(request["column"]?.GetValue<string>() ?? "Name");
				return BookmarkSnapshot();
			}
			case "bmSetOption": {
				EnsureBookmarks();
				bool value = request["value"]?.GetValue<bool>() ?? false;
				switch (request["name"]?.GetValue<string>() ?? "") {
					case "showTokens": _bookmarkPanel!.ShowTokens = value; break;
					case "showModuleNames": _bookmarkPanel!.ShowModuleNames = value; break;
					case "showParameterTypes": _bookmarkPanel!.ShowParameterTypes = value; break;
					case "showParameterNames": _bookmarkPanel!.ShowParameterNames = value; break;
					case "showDeclaringTypes": _bookmarkPanel!.ShowDeclaringTypes = value; break;
					case "showReturnTypes": _bookmarkPanel!.ShowReturnTypes = value; break;
					case "showNamespaces": _bookmarkPanel!.ShowNamespaces = value; break;
					case "showIntrinsicTypeKeywords": _bookmarkPanel!.ShowIntrinsicTypeKeywords = value; break;
					case "syntaxHighlight": _bookmarkPanel!.SyntaxHighlight = value; break;
					default: throw new InvalidOperationException("unknown bookmark option");
				}
				return BookmarkSnapshot();
			}
			case "bmSelectFiltered": {
				EnsureBookmarks();
				_bookmarkPanel!.SetFilteredSelection(_bookmarkPanel.FilteredItems.Take(1));
				return BookmarkSnapshot();
			}
			case "bmRemoveForDocument": {
				EnsureBookmarks();
				_bookmarkPanel!.RemoveForDocument(_bookmarkDocument!);
				return BookmarkSnapshot();
			}
			case "bmRemoveMatching": {
				EnsureBookmarks();
				int removed = _bookmarkPanel!.RemoveMatching();
				var snap = BookmarkSnapshot();
				snap["removed"] = removed;
				return snap;
			}
			case "bmSetMatchingEnabled": {
				EnsureBookmarks();
				_bookmarkPanel!.SetMatchingEnabled(request["enabled"]?.GetValue<bool>() ?? true);
				return BookmarkSnapshot();
			}
			case "bmSetAllEnabled": {
				EnsureBookmarks();
				_bookmarkPanel!.SetAllEnabled(request["enabled"]?.GetValue<bool>() ?? true);
				return BookmarkSnapshot();
			}
			case "bmClear": {
				EnsureBookmarks();
				_bookmarkPanel!.Clear();
				return BookmarkSnapshot();
			}
			case "bmSnapshot": {
				EnsureBookmarks();
				return BookmarkSnapshot();
			}
			case "docReset": {
				ResetDoc();
				return DocSnapshot();
			}
			case "docSetCaret": {
				EnsureDoc();
				_docView!.Viewer.SetCaret(request["line"]!.GetValue<int>() - 1, request["column"]!.GetValue<int>() - 1);
				Pump(0);
				return DocSnapshot();
			}
			case "docSelectRange": {
				EnsureDoc();
				_docView!.Viewer.SelectRange(
					request["startLine"]!.GetValue<int>() - 1, request["startColumn"]!.GetValue<int>() - 1,
					request["endLine"]!.GetValue<int>() - 1, request["endColumn"]!.GetValue<int>() - 1);
				Pump(0);
				return DocSnapshot();
			}
			case "docSetFind": {
				EnsureDoc();
				if (request["query"] is { } q) _docVm!.FindQuery = q.GetValue<string>() ?? "";
				if (request["replace"] is { } rep) _docVm!.ReplaceText = rep.GetValue<string>() ?? "";
				if (request["matchCase"] is { } mc) _docVm!.FindMatchCase = mc.GetValue<bool>();
				if (request["wholeWord"] is { } ww) _docVm!.FindWholeWord = ww.GetValue<bool>();
				if (request["useRegex"] is { } rx) _docVm!.FindUseRegex = rx.GetValue<bool>();
				Pump(0);
				return DocSnapshot();
			}
			case "docOpenFind": {
				EnsureDoc();
				_docVm!.OpenFind(request["query"]?.GetValue<string>());
				Pump(0);
				return DocSnapshot();
			}
			case "docReplaceNext": {
				EnsureDoc();
				_docVm!.ReplaceNext();
				Pump(0);
				return DocSnapshot();
			}
			case "docReplaceAll": {
				EnsureDoc();
				int count = _docVm!.ReplaceAll();
				Pump(0);
				var snap = DocSnapshot();
				snap["replaced"] = count;
				return snap;
			}
			case "docUndo": {
				EnsureDoc();
				bool moved = _docVm!.UndoTextEdit();
				Pump(0);
				var snap = DocSnapshot();
				snap["moved"] = moved;
				return snap;
			}
			case "docRedo": {
				EnsureDoc();
				bool moved = _docVm!.RedoTextEdit();
				Pump(0);
				var snap = DocSnapshot();
				snap["moved"] = moved;
				return snap;
			}
			case "docRevert": {
				EnsureDoc();
				_docVm!.RevertText();
				Pump(0);
				return DocSnapshot();
			}
			case "docOpenIncremental": {
				EnsureDoc();
				bool forward = request["forward"]?.GetValue<bool>() ?? true;
				string? query = request["query"]?.GetValue<string>();
				if (forward)
					_docVm!.OpenIncrementalSearch(query);
				else
					_docVm!.OpenIncrementalSearchBackward(query);
				Pump(0);
				return DocSnapshot();
			}
			case "docAcceptIncremental": {
				EnsureDoc();
				bool forward = request["forward"]?.GetValue<bool>() ?? true;
				bool accepted = _docVm!.AcceptIncrementalSearch(forward);
				Pump(0);
				var snap = DocSnapshot();
				snap["accepted"] = accepted;
				return snap;
			}
			case "docCancelIncremental": {
				EnsureDoc();
				_docVm!.CancelIncrementalSearch(restoreCaret: true);
				Pump(0);
				return DocSnapshot();
			}
			case "docFindSelected": {
				EnsureDoc();
				bool forward = request["forward"]?.GetValue<bool>() ?? true;
				_docView!.Viewer.Focus();
				Pump(0);
				_docWindow!.KeyPress(Key.F3,
					forward ? RawInputModifiers.Control : RawInputModifiers.Control | RawInputModifiers.Shift,
					PhysicalKey.F3, null);
				Pump(0);
				return DocSnapshot();
			}
			case "docSnapshot": {
				EnsureDoc();
				return DocSnapshot();
			}
			case "srReset": {
				ResetSaveResources();
				return SrSnapshot();
			}
			case "srMakeDirty": {
				EnsureSr();
				if (!_srVm!.Workspace.Assemblies.Contains(_srAssembly!))
					return SrSnapshot();
				_srDirtySeq++;
				var created = new MetadataEditor().CreateType(_srAssembly!, new TypeDefOptions { Namespace = "TearNs", Name = "TearType" + _srDirtySeq });
				if (!created.Success) throw new InvalidOperationException(created.Error ?? "create type failed");
				return SrSnapshot();
			}
			case "srPrompt": {
				EnsureSr();
				string action = request["action"]?.GetValue<string>() ?? "Cancel";
				var parsed = action.Equals("Save", StringComparison.OrdinalIgnoreCase) ? UnsavedChangesAction.Save
					: action.Equals("DontSave", StringComparison.OrdinalIgnoreCase) ? UnsavedChangesAction.DontSave : UnsavedChangesAction.Cancel;
				_srDialogs!.UnsavedChangesResponses.Enqueue(parsed);
				return SrSnapshot();
			}
			case "srCloseAssembly": {
				EnsureSr();
				bool ok = Wait(_srVm!.CloseAssemblyAsync(_srAssembly!));
				_srLast = new JsonObject { ["action"] = "closeAssembly", ["ok"] = ok };
				return SrSnapshot();
			}
			case "srReloadAssembly": {
				EnsureSr();
				if (!_srVm!.Workspace.Assemblies.Contains(_srAssembly!))
				{
					_srLast = new JsonObject { ["action"] = "reloadAssembly", ["ok"] = false };
					return SrSnapshot();
				}
				bool ok = Wait(_srVm!.ReloadAssemblyAsync(_srAssembly!));
				_srAssembly = _srVm!.Workspace.Assemblies.FirstOrDefault();
				_srLast = new JsonObject { ["action"] = "reloadAssembly", ["ok"] = ok };
				return SrSnapshot();
			}
			case "srSaveElement": {
				EnsureSr();
				string elementName = request["element"]?.GetValue<string>() ?? "";
				bool raw = request["raw"]?.GetValue<bool>() ?? false;
				if (!_srVm!.Workspace.Assemblies.Contains(_srAssembly!))
				{
					_srLast = new JsonObject { ["action"] = "saveElement", ["ok"] = false };
					return SrSnapshot();
				}
				var resNode = _srAssembly!.EnumerateAllNodes().FirstOrDefault(n => n.Name == "tear.resources");
				var node = resNode?.GetChildren().FirstOrDefault(n => n.Name == elementName);
				if (node is null)
				{
					_srLast = new JsonObject { ["action"] = "saveElement", ["ok"] = false };
					return SrSnapshot();
				}
				string outPath = Path.Combine(_srDir!, raw ? "element-raw.bin" : "element-deser.bin");
				_srDialogs!.NextSaveFile = outPath;
				int count = Wait(_srVm!.SaveResourcesAsync(node, raw: raw, useSubDirectories: false));
				byte[] bytes = File.Exists(outPath) ? File.ReadAllBytes(outPath) : Array.Empty<byte>();
				_srLast = new JsonObject { ["action"] = "saveElement", ["ok"] = count > 0, ["count"] = count, ["path"] = outPath, ["hex"] = Convert.ToHexString(bytes) };
				return SrSnapshot();
			}
			case "srSaveContainer": {
				EnsureSr();
				bool raw = request["raw"]?.GetValue<bool>() ?? false;
				if (!_srVm!.Workspace.Assemblies.Contains(_srAssembly!))
				{
					_srLast = new JsonObject { ["action"] = "saveContainer", ["ok"] = false };
					return SrSnapshot();
				}
				var resNode = _srAssembly!.EnumerateAllNodes().FirstOrDefault(n => n.Name == "tear.resources");
				if (resNode is null)
				{
					_srLast = new JsonObject { ["action"] = "saveContainer", ["ok"] = false };
					return SrSnapshot();
				}
				string outPath = Path.Combine(_srDir!, raw ? "container-raw.resources" : "container-out");
				if (Directory.Exists(outPath)) Directory.Delete(outPath, true);
				if (raw)
				{
					_srDialogs!.NextSaveFile = outPath;
				}
				else
				{
					Directory.CreateDirectory(outPath);
					_srDialogs!.NextFolder = outPath;
				}
				int count = Wait(_srVm!.SaveResourcesAsync(resNode, raw: raw, useSubDirectories: false));
				var files = new JsonArray();
				if (raw)
				{
					if (File.Exists(outPath)) files.Add(new JsonObject { ["name"] = Path.GetFileName(outPath), ["size"] = new FileInfo(outPath).Length });
				}
				else if (Directory.Exists(outPath))
				{
					foreach (var f in Directory.GetFiles(outPath))
						files.Add(new JsonObject { ["name"] = Path.GetFileName(f), ["size"] = new FileInfo(f).Length });
				}
				_srLast = new JsonObject { ["action"] = "saveContainer", ["ok"] = count > 0, ["count"] = count, ["files"] = files };
				return SrSnapshot();
			}
			case "srCreateBitmap": {
				EnsureSr();
				if (!_srVm!.Workspace.Assemblies.Contains(_srAssembly!))
				{
					_srLast = new JsonObject { ["action"] = "createBitmap", ["ok"] = false };
					return SrSnapshot();
				}
				string file = Path.Combine(_srDir!, "icon.bmp");
				File.WriteAllBytes(file, TinyBmpBytes(16, 16, 40, 60, 80));
				_srDialogs!.NextFiles = new[] { file };
				var node = _srAssembly!.EnumerateAllNodes().FirstOrDefault(n => n.Name == "tear.resources");
				if (node is null)
				{
					_srLast = new JsonObject { ["action"] = "createBitmap", ["ok"] = false };
					return SrSnapshot();
				}
				bool ok = Wait(_srVm!.CreateBitmapResourceAsync(node));
				_srLast = new JsonObject { ["action"] = "createBitmap", ["ok"] = ok };
				return SrSnapshot();
			}
			case "srCreateImageList": {
				EnsureSr();
				if (!_srVm!.Workspace.Assemblies.Contains(_srAssembly!))
				{
					_srLast = new JsonObject { ["action"] = "createImageList", ["ok"] = false };
					return SrSnapshot();
				}
				string file = Path.Combine(_srDir!, "frame.bmp");
				File.WriteAllBytes(file, TinyBmpBytes(16, 16, 10, 20, 30));
				var vm = new ImageListSettingsViewModel("tear.ImageList");
				vm.AddImageFile(file);
				var node = _srAssembly!.EnumerateAllNodes().FirstOrDefault(n => n.Name == "tear.resources");
				if (node is null)
				{
					_srLast = new JsonObject { ["action"] = "createImageList", ["ok"] = false };
					return SrSnapshot();
				}
				bool ok = _srVm!.ApplyImageListResource(vm, node);
				_srLast = new JsonObject { ["action"] = "createImageList", ["ok"] = ok };
				return SrSnapshot();
			}
			case "srEditImageListEmpty": {
				EnsureSr();
				var res = _srVm!.Workspace.Assemblies.Contains(_srAssembly!)
					? MetadataEditor.ReadResourceElements(_srAssembly!, "tear.resources")
					: new ResourceElementReadResult(false, null, Array.Empty<ResourceElementOptions>());
				var elem = res.Elements.FirstOrDefault(e => ImageListStreamerCodec.IsImageListStreamerType(e.TypeName));
				if (elem is null)
				{
					_srLast = new JsonObject { ["action"] = "editImageListEmpty", ["ok"] = false };
					return SrSnapshot();
				}
				var vm = new ImageListSettingsViewModel(elem.Name, elem);
				vm.RemoveImageAt(0);
				bool canSave = vm.CanSave;
				var opts = vm.BuildOptions(out _);
				_srLast = new JsonObject { ["action"] = "editImageListEmpty", ["canSave"] = canSave, ["built"] = opts is not null, ["error"] = vm.Error ?? "" };
				return SrSnapshot();
			}
			case "srSnapshot": {
				EnsureSr();
				return SrSnapshot();
			}
			case "settingsReset": {
				_settingsProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-settings-{Environment.ProcessId}");
				try { if (Directory.Exists(_settingsProfile)) Directory.Delete(_settingsProfile, true); } catch { }
				Directory.CreateDirectory(_settingsProfile);
				_settings = new SettingsService(_settingsProfile);
				_settings.Load();
				return SettingsSnapshot(_settings.Current);
			}
			case "settingsSet": {
				EnsureSettings();
				var s = _settings!.Current;
				switch (request["field"]?.GetValue<string>() ?? "") {
					case "theme": s.Theme = request["value"]?.GetValue<string>() ?? ""; break;
					case "fontSize": s.FontSize = request["value"]?.GetValue<double>() ?? 0; break;
					case "outputTimestampFormat": s.OutputTimestampFormat = request["value"]?.GetValue<string>() ?? ""; break;
					case "maxRecentFiles": s.MaxRecentFiles = request["value"]?.GetValue<int>() ?? 0; break;
					case "language": s.Language = request["value"]?.GetValue<string>() ?? ""; break;
					default: throw new InvalidOperationException("unknown settings field");
				}
				return SettingsSnapshot(s);
			}
			case "settingsAddNullEntries": {
				EnsureSettings();
				var s = _settings!.Current;
				s.SavedTabGroups = new List<SavedTabGroup> { new() { Orientation = "Vertical", Sizes = new List<double> { 1, 2 } }, null! };
				s.ToolWindows = new List<SavedToolWindowState> { new() { Id = "output", Side = "Bottom", Visible = true, Size = 180 }, null! };
				return SettingsSnapshot(s);
			}
			case "settingsNormalize": {
				EnsureSettings();
				_settings!.Current.Normalize();
				return SettingsSnapshot(_settings.Current);
			}
			case "settingsSave": {
				EnsureSettings();
				_settings!.Save();
				return SettingsSnapshot(_settings.Current);
			}
			case "settingsReload": {
				if (_settingsProfile is null)
					throw new InvalidOperationException("settingsReset first");
				_settings = new SettingsService(_settingsProfile);
				var loaded = _settings.Load();
				var snap = SettingsSnapshot(loaded);
				snap["lastLoadError"] = _settings.LastLoadError;
				return snap;
			}
			case "settingsSnapshot": {
				EnsureSettings();
				return SettingsSnapshot(_settings!.Current);
			}
			case "legacyMigrationReset":
				return LegacyTearSupport.MigrationReset();
			case "legacyMigrationModifyOld":
				return LegacyTearSupport.MigrationModifyOld();
			case "legacyExtensionReset":
				return LegacyTearSupport.ExtensionReset();
			case "legacyExtensionCommand":
				return LegacyTearSupport.ExtensionCommand();
			case "legacyExtensionAppLoaded":
				return LegacyTearSupport.ExtensionAppLoaded();
			case "legacyExtensionSaveSettings":
				return LegacyTearSupport.ExtensionSaveSettings();
			case "legacyExtensionShutdown":
				return LegacyTearSupport.ExtensionShutdown();
			case "legacyExtensionRediscover":
				return LegacyTearSupport.ExtensionRediscover();
			case "legacySnapshot":
				return LegacyTearSupport.CurrentSnapshot();
			case "shellReset": {
				try { _shellWindow?.Close(); } catch { }
				_shellVm?.Workspace.Dispose();
				_shellWindow = null;
				_shellVm = null;
				_shellProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-shell-{Environment.ProcessId}");
				try { if (Directory.Exists(_shellProfile)) Directory.Delete(_shellProfile, true); } catch { }
				Directory.CreateDirectory(_shellProfile);
				var settings = new SettingsService(_shellProfile);
				settings.Load();
				_shellVm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
				_shellWindow = new MainWindow { DataContext = _shellVm, Width = 1360, Height = 860 };
				_shellWindow.Show();
				Pump(0);
				return ShellSnapshot();
			}
			case "shellShow": {
				EnsureShell();
				_shellVm!.ShowToolWindow(request["id"]?.GetValue<string>());
				Pump(0);
				return ShellSnapshot();
			}
			case "shellMove": {
				EnsureShell();
				var id = request["id"]?.GetValue<string>() ?? "";
				var sideText = request["side"]?.GetValue<string>() ?? "Bottom";
				if (!Enum.TryParse<ToolWindowSide>(sideText, true, out var side))
					throw new InvalidOperationException("unknown side " + sideText);
				_shellVm!.MoveToolWindow(id, side);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellHide": {
				EnsureShell();
				_shellVm!.HideToolWindow(request["id"]?.GetValue<string>());
				Pump(0);
				return ShellSnapshot();
			}
			case "shellHideAll": {
				EnsureShell();
				_shellVm!.HideAllToolWindows();
				Pump(0);
				return ShellSnapshot();
			}
			case "shellNewGroup": {
				EnsureShell();
				var orientation = string.Equals(request["orientation"]?.GetValue<string>(), "Vertical", StringComparison.OrdinalIgnoreCase)
					? TabGroupOrientation.Vertical : TabGroupOrientation.Horizontal;
				_shellVm!.NewToolWindowGroup(orientation);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellMoveAllNext": {
				EnsureShell();
				_shellVm!.MoveAllToolWindowTabsToNextGroupCommand.Execute(null);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellCloseGroup": {
				EnsureShell();
				_shellVm!.CloseToolWindowGroup(_shellVm.ActiveToolWindowGroup);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellMergeGroups": {
				EnsureShell();
				_shellVm!.MergeAllToolWindowGroups();
				Pump(0);
				return ShellSnapshot();
			}
			case "shellSetRepl": {
				EnsureShell();
				string lang = request["language"]?.GetValue<string>() ?? "C#";
				string code = request["code"]?.GetValue<string>() ?? "";
				if (string.Equals(lang, "VB", StringComparison.OrdinalIgnoreCase))
					_shellVm!.VisualBasicRepl.ScriptCode = code;
				else
					_shellVm!.CSharpRepl.ScriptCode = code;
				return ShellSnapshot();
			}
			case "shellSnapshot": {
				EnsureShell();
				return ShellSnapshot();
			}
			default:
				return new JsonObject { ["ok"] = false, ["error"] = "unknown op " + op };
		}
	}

	private static void ResetSaveResources()
	{
		_srVm?.Workspace.Dispose();
		_srDir = Path.Combine(Path.GetTempPath(), "dnspy-tear-sr");
		try { if (Directory.Exists(_srDir)) Directory.Delete(_srDir, true); } catch { }
		Directory.CreateDirectory(_srDir);
		string profile = Path.Combine(_srDir, "profile");
		Directory.CreateDirectory(profile);
		string asmPath = Path.Combine(_srDir, "TearSample.dll");
		File.Copy(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, asmPath, overwrite: true);
		_srSettings = new SettingsService(profile);
		_srDialogs = new HeadlessDialogService();
		_srVm = new MainWindowViewModel(_srSettings, _srDialogs, suppressStartupRestore: true);
		Wait(_srVm.OpenAssemblyAsync(asmPath, showErrors: false));
		_srAssembly = _srVm.Workspace.Assemblies.Single();
		var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
		var elements = new List<ResourceElementOptions>
		{
			new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "hello" },
			new() { Name = "data.json", Type = ResourceElementType.ByteArray, Data = System.Text.Encoding.UTF8.GetBytes("{\"a\":1}") },
			SerializedImageUtilities.CreateSerializedImage(png, "logo.png"),
		};
		var create = new MetadataEditor().CreateResource(_srAssembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "tear.resources",
			Elements = elements,
		});
		if (!create.Success) throw new InvalidOperationException(create.Error ?? "create resource failed");
		_srLast = new JsonObject();
		_srDirtySeq = 0;
	}

	private static void EnsureSr()
	{
		if (_srVm is null || _srAssembly is null || _srDialogs is null || _srDir is null)
			throw new InvalidOperationException("srReset first");
	}

	private static JsonObject SrSnapshot()
	{
		var vm = _srVm!;
		var elements = new JsonArray();
		var assembly = vm.Workspace.Assemblies.FirstOrDefault();
		if (assembly is not null)
		{
			var read = MetadataEditor.ReadResourceElements(assembly, "tear.resources");
			if (read.Success)
			{
				foreach (var e in read.Elements)
					elements.Add(new JsonObject { ["name"] = e.Name, ["type"] = e.Type.ToString(), ["typeName"] = e.TypeName ?? "" });
			}
		}
		return new JsonObject
		{
			["ok"] = true,
			["assemblyCount"] = vm.Workspace.Assemblies.Count,
			["dirty"] = assembly?.IsDirty ?? false,
			["types"] = assembly?.Module.Types.Count ?? 0,
			["resourceElements"] = elements,
			["prompts"] = _srDialogs!.SaveChangesCalls.Count,
			["lastPrompt"] = _srDialogs.SaveChangesCalls.Count > 0 ? _srDialogs.SaveChangesCalls[^1].Message : "",
			["status"] = vm.StatusMessage,
			["last"] = _srLast.DeepClone(),
		};
	}

	private static byte[] TinyBmpBytes(int w, int h, byte b, byte g, byte r)
	{
		int stride = ((w * 24 + 31) / 32) * 4;
		int size = 54 + stride * h;
		var data = new byte[size];
		data[0] = (byte)'B'; data[1] = (byte)'M';
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(2), size);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(10), 54);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(14), 40);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(18), w);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(22), h);
		System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(26), 1);
		System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(data.AsSpan(28), 24);
		System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(34), stride * h);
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

	private static T Wait<T>(Task<T> task)
	{
		while (!task.IsCompleted)
		{
			Dispatcher.UIThread.RunJobs();
			Thread.Sleep(2);
		}
		return task.GetAwaiter().GetResult();
	}

	private static void Wait(Task task)
	{
		while (!task.IsCompleted)
		{
			Dispatcher.UIThread.RunJobs();
			Thread.Sleep(2);
		}
		task.GetAwaiter().GetResult();
	}

	private static void EnsureOpen()
	{
		if (_window is null || _code is null)
			throw new InvalidOperationException("open first");
	}

	private static void EnsureHex()
	{
		if (_hex is null)
			throw new InvalidOperationException("hexReset first");
	}

	private static void EnsureIl(bool afterUndo = false)
	{
		if (_ilVm is null)
			throw new InvalidOperationException("ilReset first");
		if (afterUndo && _ilVm!.HasErrors)
			throw new InvalidOperationException("IL view model has validation errors before Apply: " + _ilVm.ErrorSummary);
	}

	private static void ResetIl(string? assemblyPath)
	{
		string path = Path.GetFullPath(assemblyPath ?? Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll"));
		if (_ilVm is not null && _ilAssembly is not null &&
			string.Equals(_ilCachedPath, path, StringComparison.OrdinalIgnoreCase))
		{
			_ilVm = new IlInstructionsViewModel(_ilAssembly, _ilCachedToken, new IlMethodEditor());
			return;
		}
		_ilVm = null;
		_ilAssembly = null;
		_ilCachedPath = null;
		_ilWorkspace?.Dispose();
		_ilWorkspace = new AssemblyWorkspace();
		_ilAssembly = _ilWorkspace.LoadAssembly(path);
		var editor = new IlMethodEditor();
		foreach (var type in _ilAssembly.Module.GetTypes()) {
			foreach (var method in type.Methods) {
				if (method.Body is not dnlib.DotNet.Emit.CilBody)
					continue;
				IlMethodBodyModel model;
				try {
					model = editor.Load(_ilAssembly, (int)method.MDToken.Raw);
				}
				catch {
					continue;
				}
				if (!model.Locals.Any(l => l.TypeText.Contains('<')))
					continue;
				_ilCachedPath = path;
				_ilCachedToken = (int)method.MDToken.Raw;
				_ilVm = new IlInstructionsViewModel(_ilAssembly, _ilCachedToken, editor);
				return;
			}
		}
		throw new InvalidOperationException("No method with a compiler-generated local type was found in " + path);
	}

	private static JsonObject IlSnapshot()
	{
		var vm = _ilVm!;
		return new JsonObject {
			["ok"] = true,
			["methodToken"] = vm.MethodToken,
			["methodSignature"] = vm.MethodSignature,
			["hasErrors"] = vm.HasErrors,
			["errorSummary"] = vm.ErrorSummary,
			["canUndo"] = vm.CanUndo,
			["canRedo"] = vm.CanRedo,
			["canApply"] = vm.CanApply,
			["instructionCount"] = vm.Instructions.Count,
			["localTypes"] = new JsonArray(vm.Locals.Select(l => (JsonNode?)JsonValue.Create(l.Model.TypeText)).ToArray()),
			["issues"] = new JsonArray(vm.CurrentValidationIssues.Select(i => (JsonNode?)JsonValue.Create(i.IsError + ": " + i.Message)).ToArray()),
		};
	}


	private static void EnsureRepl()
	{
		if (_repl is null)
			throw new InvalidOperationException("replReset first");
	}

	private static JsonObject ReplSnapshot()
	{
		var r = _repl!;
		return new JsonObject {
			["ok"] = true,
			["count"] = r.Count,
			["canSelectPrevious"] = r.CanSelectPrevious,
			["canSelectNext"] = r.CanSelectNext,
			["selectedCommand"] = r.SelectedCommand,
			["items"] = new JsonArray(r.Items.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray()),
		};
	}

	private static void EnsureSs()
	{
		if (_ssVm is null)
			throw new InvalidOperationException("ssReset first");
	}

	private static JsonObject StringSearcherSnapshot()
	{
		var ss = _ssVm!.StringSearcher;
		return new JsonObject {
			["ok"] = true,
			["query"] = ss.Query,
			["filterText"] = ss.FilterText,
			["resultCount"] = ss.Results.Count,
			["literals"] = new JsonArray(ss.Results.Take(100).Select(r => (JsonNode?)JsonValue.Create(r.RawLiteral)).ToArray()),
			["hasSearched"] = ss.HasSearched,
			["isScanning"] = ss.IsScanning,
			["regexError"] = ss.RegexError,
			["matchCase"] = ss.MatchCase,
			["wholeWord"] = ss.WholeWord,
			["useRegex"] = ss.UseRegex,
			["matchFormattedString"] = ss.MatchFormattedString,
			["showCompilerGenerated"] = ss.ShowCompilerGenerated,
			["sortColumn"] = ss.SortColumn,
			["sortAscending"] = ss.SortAscending,
			["settingsQuery"] = _ssVm.Settings.StringSearcherFilterText,
		};
	}

	private static T WaitTask<T>(Task<T> task, int timeoutMs = 60000)
	{
		var sw = Stopwatch.StartNew();
		while (!task.IsCompleted) {
			Dispatcher.UIThread.RunJobs();
			if (sw.ElapsedMilliseconds > timeoutMs)
				throw new TimeoutException("background task timed out");
			Thread.Sleep(2);
		}
		return task.GetAwaiter().GetResult();
	}

	private static void WaitTask(Task task, int timeoutMs = 60000)
	{
		var sw = Stopwatch.StartNew();
		while (!task.IsCompleted) {
			Dispatcher.UIThread.RunJobs();
			if (sw.ElapsedMilliseconds > timeoutMs)
				throw new TimeoutException("background task timed out");
			Thread.Sleep(2);
		}
		task.GetAwaiter().GetResult();
	}

	private static LoadedAssembly GetSampleAssembly()
	{
		if (_sampleAssembly is not null)
			return _sampleAssembly;
		_sampleWorkspace = new AssemblyWorkspace();
		string path = Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll");
		_sampleAssembly = _sampleWorkspace.LoadAssembly(path);
		return _sampleAssembly;
	}

	private static CodeDocumentViewModel CreateSyntheticDocument()
	{
		CodeDocumentViewModel.ResetSharedSearchState();
		var assembly = GetSampleAssembly();
		var node = assembly.FindTypeNode("DnSpy.SampleLibrary.WorkItem")
			?? assembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")
			?? throw new InvalidOperationException("sample type node not found");
		var highlighted = HighlightedDocument.Create(DocSampleText, CodeLanguage.CSharp);
		return new CodeDocumentViewModel(
			assembly,
			node,
			node.Token,
			CodeDocumentKind.CSharp,
			"tear.cs",
			"Class",
			highlighted,
			TimeSpan.Zero);
	}

	private static void EnsureBookmarks()
	{
		if (_bookmarkPanel is null || _bookmarkSettings is null || _bookmarkDocument is null)
			throw new InvalidOperationException("bmReset first");
	}

	private static BookmarkEntry MakeBookmark(string name, string labels, int token, int line, int column,
		string assemblyPath, string moduleName, string documentTitle)
	{
		return new BookmarkEntry {
			Id = "tear-" + name.Replace(' ', '-'),
			AssemblyPath = assemblyPath,
			ModuleName = moduleName,
			Token = token,
			DocumentKey = assemblyPath + "::" + documentTitle,
			DocumentTitle = documentTitle,
			DocumentKind = "CSharp",
			Line = line,
			Column = column,
			Name = name,
			LabelsText = labels,
			MemberKind = "Method",
			MemberName = "Run",
			DeclaringType = "Demo",
			Namespace = "Demo",
			ReturnType = "System.Int32",
			ParameterTypes = new List<string> { "System.String" },
			ParameterNames = new List<string> { "name" },
		};
	}

	private static JsonObject BookmarkSnapshot()
	{
		var p = _bookmarkPanel!;
		var items = new JsonArray(p.Items.Select(e => (JsonNode?)new JsonObject {
			["name"] = e.Name,
			["labels"] = e.LabelsDisplay,
			["location"] = e.LocationText,
			["displayName"] = e.DisplayName,
			["module"] = e.ModuleText,
			["enabled"] = e.Enabled,
			["glyph"] = e.GlyphKind.ToString(),
			["showTokens"] = e.ShowTokens,
			["showModuleNames"] = e.ShowModuleNames,
			["showParameterTypes"] = e.ShowParameterTypes,
			["showParameterNames"] = e.ShowParameterNames,
			["showDeclaringTypes"] = e.ShowDeclaringTypes,
			["showReturnTypes"] = e.ShowReturnTypes,
			["showNamespaces"] = e.ShowNamespaces,
			["showIntrinsicTypeKeywords"] = e.ShowIntrinsicTypeKeywords,
		}).ToArray());
		return new JsonObject {
			["ok"] = true,
			["count"] = p.Count,
			["filterText"] = p.FilterText,
			["filteredCount"] = p.FilteredItems.Count,
			["filteredNames"] = new JsonArray(p.FilteredItems.Select(e => (JsonNode?)JsonValue.Create(e.Name)).ToArray()),
			["filterStatusText"] = p.FilterStatusText,
			["selectedName"] = p.SelectedItem?.Name,
			["selectedCount"] = p.SelectedItems.Count,
			["sortColumn"] = p.SortColumn,
			["sortAscending"] = p.SortAscending,
			["syntaxHighlight"] = p.SyntaxHighlight,
			["showTokens"] = p.ShowTokens,
			["showModuleNames"] = p.ShowModuleNames,
			["showParameterTypes"] = p.ShowParameterTypes,
			["showParameterNames"] = p.ShowParameterNames,
			["showDeclaringTypes"] = p.ShowDeclaringTypes,
			["showReturnTypes"] = p.ShowReturnTypes,
			["showNamespaces"] = p.ShowNamespaces,
			["showIntrinsicTypeKeywords"] = p.ShowIntrinsicTypeKeywords,
			["settingsBookmarkCount"] = _bookmarkSettings!.Current.Bookmarks.Count,
			["items"] = items,
		};
	}

	private static void ResetDoc()
	{
		try { _docWindow?.Close(); } catch { }
		_docWindow = null;
		_docView = null;
		_docVm = null;
		Dispatcher.UIThread.RunJobs();
		var doc = CreateSyntheticDocument();
		_docVm = doc;
		_docView = new CodeDocumentView { DataContext = doc };
		_docWindow = new Window {
			Content = _docView,
			Width = 900,
			Height = 600,
		};
		_docWindow.Show();
		Pump(0);
	}

	private static void EnsureDoc()
	{
		if (_docVm is null || _docView is null || _docWindow is null)
			throw new InvalidOperationException("docReset first");
	}

	private static JsonObject DocSnapshot()
	{
		var vm = _docVm!;
		var viewer = _docView!.Viewer;
		return new JsonObject {
			["ok"] = true,
			["text"] = vm.Text,
			["originalText"] = vm.OriginalText,
			["modified"] = vm.IsModified,
			["tabTitle"] = vm.TabTitle,
			["lineCount"] = vm.LineCount,
			["findQuery"] = vm.FindQuery,
			["replaceText"] = vm.ReplaceText,
			["findMatchCase"] = vm.FindMatchCase,
			["findWholeWord"] = vm.FindWholeWord,
			["findUseRegex"] = vm.FindUseRegex,
			["matches"] = vm.Matches.Count,
			["activeIndex"] = vm.ActiveMatchIndex,
			["findStatus"] = vm.FindStatus,
			["isFindVisible"] = vm.IsFindVisible,
			["isIncrementalSearchActive"] = vm.IsIncrementalSearchActive,
			["incrementalForward"] = vm.IncrementalSearchForward,
			["canUndo"] = vm.CanUndoTextEdit,
			["canRedo"] = vm.CanRedoTextEdit,
			["caretLine"] = vm.CaretLine,
			["caretColumn"] = vm.CaretColumn,
			["viewerCaretLine"] = viewer.CaretLine,
			["viewerCaretColumn"] = viewer.CaretColumn,
			["selectedText"] = viewer.SelectedText,
			["hasSelection"] = viewer.HasSelection,
		};
	}

	private static void EnsureSettings()
	{
		if (_settings is null)
			throw new InvalidOperationException("settingsReset first");
	}

	private static JsonObject SettingsSnapshot(AppSettings s)
	{
		return new JsonObject {
			["ok"] = true,
			["theme"] = s.Theme,
			["fontSize"] = s.FontSize,
			["outputTimestampFormat"] = s.OutputTimestampFormat,
			["maxRecentFiles"] = s.MaxRecentFiles,
			["language"] = s.Language,
			["tabGroupCount"] = s.SavedTabGroups.Count,
			["tabGroupOrientations"] = new JsonArray(s.SavedTabGroups.Where(g => g is not null).Select(g => (JsonNode?)JsonValue.Create(g.Orientation)).ToArray()),
			["toolWindowCount"] = s.ToolWindows.Count,
			["toolWindowIds"] = new JsonArray(s.ToolWindows.Where(w => w is not null).Select(w => (JsonNode?)JsonValue.Create(w.Id)).ToArray()),
			["recentFiles"] = new JsonArray(s.RecentFiles.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray()),
		};
	}

	private static void Reset(int hoverDelayMs)
	{
		Close();
		_document = HighlightedDocument.Create(SampleText, CodeLanguage.CSharp);
		_code = new CodeView {
			Document = _document,
			Width = 720,
			Height = 520,
			FontSize = 13,
			WordWrap = true,
		};
		var doc = _document;
		_code.GlyphMarkers = new[] { new CodeGlyphMarker(3, CodeGlyphKind.BreakpointEnabled, "Breakpoint at line 3") };
		_code.SymbolTooltipProvider = (line, column) => {
			if (line < 0 || line >= doc.Lines.Count)
				return null;
			string text = doc.Lines[line];
			int pos = Math.Clamp(column, 0, text.Length);
			int probe = pos;
			if (probe >= text.Length || !IsWordChar(text[probe])) {
				if (probe > 0 && IsWordChar(text[probe - 1]))
					probe--;
				else
					return null;
			}
			if (probe >= text.Length || !IsWordChar(text[probe]))
				return null;
			int start = probe;
			while (start > 0 && IsWordChar(text[start - 1]))
				start--;
			int end = probe;
			while (end < text.Length && IsWordChar(text[end]))
				end++;
			string word = text[start..end];
			return new SymbolTooltipInfo(word, "field", "Demo." + word, "Demo", 0x06000001, "int " + word, line + 1, "Ctrl+Click to go to definition");
		};
		// Shorten the real hover debounce for model tests; the pointer/tooltip logic is unchanged.
		var timerField = typeof(CodeView).GetField("_hoverTimer", BindingFlags.Instance | BindingFlags.NonPublic);
		if (timerField?.GetValue(_code) is DispatcherTimer timer)
			timer.Interval = TimeSpan.FromMilliseconds(Math.Max(1, hoverDelayMs));
		var root = new Grid { Margin = new Thickness(30), Children = { _code } };
		_window = new Window {
			Content = root,
			Width = 800,
			Height = 600,
		};
		_window.Show();
		Pump(0);
	}

	private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

	private static Point PointFor(int line, int column)
	{
		var origin = _code!.TranslatePoint(new Point(0, 0), _window!) ?? new Point(0, 0);
		return origin + _code!.GetPointForPosition(line, column);
	}

	private static Point GlyphPointFor(int line)
	{
		var origin = _code!.TranslatePoint(new Point(0, 0), _window!) ?? new Point(0, 0);
		return origin + _code!.GetGlyphMarginPoint(line);
	}

	private static void Pump(int waitMs)
	{
		var sw = Stopwatch.StartNew();
		do {
			Dispatcher.UIThread.RunJobs();
			AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
			Dispatcher.UIThread.RunJobs();
			if (waitMs > 0)
				Thread.Sleep(2);
		} while (sw.ElapsedMilliseconds < waitMs);
	}

	private static void FireHoverTimerIfPending()
	{
		var timer = typeof(CodeView).GetField("_hoverTimer", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_code) as DispatcherTimer;
		if (timer is null || !timer.IsEnabled)
			return;
		var tick = typeof(CodeView).GetMethod("OnHoverTimerTick", BindingFlags.Instance | BindingFlags.NonPublic);
		tick?.Invoke(_code, new object?[] { timer, EventArgs.Empty });
		Pump(0);
	}

	private static void FireGlyphHoverTimerIfPending()
	{
		var timer = typeof(CodeView).GetField("_glyphHoverTimer", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_code) as DispatcherTimer;
		if (timer is null || !timer.IsEnabled)
			return;
		var tick = typeof(CodeView).GetMethod("OnGlyphHoverTimerTick", BindingFlags.Instance | BindingFlags.NonPublic);
		tick?.Invoke(_code, new object?[] { timer, EventArgs.Empty });
		Pump(0);
	}

	private static void FireGlyphHideTimerIfPending()
	{
		var timer = typeof(CodeView).GetField("_glyphTooltipHideTimer", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_code) as DispatcherTimer;
		if (timer is null || !timer.IsEnabled)
			return;
		timer.Stop();
		bool pointerInPopup = typeof(CodeView).GetField("_pointerInGlyphPopup", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(_code) is true;
		if (!pointerInPopup)
			_code!.HideGlyphTooltip();
		Pump(0);
	}

	private static JsonObject Snapshot()
	{
		EnsureOpen();
		var info = _code!.ActiveTooltip;
		return new JsonObject {
			["ok"] = true,
			["open"] = _code.IsSymbolTooltipOpen,
			["header"] = info?.Header,
			["kind"] = info?.Kind,
			["text"] = info?.Text,
			["glyphOpen"] = _code.IsGlyphTooltipOpen,
			["glyphText"] = _code.ActiveGlyphTooltipText,
		};
	}

	private static void EnsureShell()
	{
		if (_shellVm is null || _shellWindow is null)
			throw new InvalidOperationException("shellReset first");
	}

	private static JsonObject ShellSnapshot()
	{
		var vm = _shellVm!;
		var items = new JsonArray();
		foreach (var item in vm.ToolWindows) {
			var group = item.Group;
			int groupIndex = group is null ? -1 : vm.ToolWindowGroups.IndexOf(group);
			items.Add(new JsonObject {
				["id"] = item.Id,
				["side"] = item.Side.ToString(),
				["visible"] = item.IsVisible,
				["active"] = item.IsActive,
				["groupIndex"] = groupIndex,
			});
		}
		var groups = new JsonArray();
		foreach (var group in vm.ToolWindowGroups) {
			groups.Add(new JsonObject {
				["side"] = group.Side.ToString(),
				["order"] = group.Order,
				["active"] = group.IsActive,
				["activeId"] = group.ActiveItem?.Id,
				["items"] = new JsonArray(group.Items.Select(i => (JsonNode?)JsonValue.Create(i.Id)).ToArray()),
			});
		}
		return new JsonObject {
			["ok"] = true,
			["items"] = items,
			["groups"] = groups,
			["activeId"] = vm.ActiveToolWindow?.Id,
			["activeGroupSide"] = vm.ActiveToolWindowGroup?.Side.ToString(),
			["csharpCode"] = vm.CSharpRepl.ScriptCode,
			["vbCode"] = vm.VisualBasicRepl.ScriptCode,
			["csharpOutput"] = vm.CSharpRepl.ScriptOutput,
			["vbOutput"] = vm.VisualBasicRepl.ScriptOutput,
			["legacyReplLanguage"] = vm.ReplLanguage,
			["settingsReplLanguage"] = vm.Settings.ReplLanguage,
		};
	}

	private static void Close()
	{
		try { _shellWindow?.Close(); } catch { }
		try { _window?.Close(); } catch { }
		try { _docWindow?.Close(); } catch { }
		_window = null;
		_code = null;
		_document = null;
		_docWindow = null;
		_docView = null;
		_docVm = null;
		_ilVm = null;
		_ilAssembly = null;
		_ilWorkspace?.Dispose();
		_ilWorkspace = null;
		_ilCachedPath = null;
		_sampleWorkspace?.Dispose();
		_sampleWorkspace = null;
		_sampleAssembly = null;
		try { _ssVm?.Workspace.Dispose(); } catch { }
		_ssVm = null;
		_repl = null;
		_bookmarkPanel = null;
		_bookmarkSettings = null;
		_bookmarkDocument = null;
		_settings = null;
		Dispatcher.UIThread.RunJobs();
	}
}
