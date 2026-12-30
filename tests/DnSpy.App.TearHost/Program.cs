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
	private static AssemblyWorkspace? _metaWorkspace;
	private static LoadedAssembly? _metaAssembly;
	private static MetadataEditorViewModel? _metaVm;
	private static bool _metaLastApplySuccess;
	private static string _metaLastApplyError = "";
	private static CodeDocumentViewModel? _docVm;
	private static CodeDocumentView? _docView;
	private static Window? _docWindow;
	private static AssemblyWorkspace? _sampleWorkspace;
	private static LoadedAssembly? _sampleAssembly;
	private static SettingsService? _settings;
	private static string? _settingsProfile;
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
			case "ilSelectCalls": {
				EnsureIl();
				int take = request["count"]?.GetValue<int>() ?? 2;
				var rows = _ilVm!.Instructions
					.Where(r => r.Model.OpCode.Code is dnlib.DotNet.Emit.Code.Call or dnlib.DotNet.Emit.Code.Callvirt)
					.Take(take)
					.ToList();
				_ilVm.SetSelectedInstructions(rows);
				return IlSnapshot();
			}
			case "ilRemoveAddPops": {
				EnsureIl();
				_ilVm!.RemoveInstructionAndAddPopsCommand.Execute(null);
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
			case "metaReset": {
				_metaWorkspace?.Dispose();
				_metaWorkspace = new AssemblyWorkspace();
				_metaAssembly = _metaWorkspace.LoadAssembly(Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll"));
				var board = _metaAssembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")
					?? throw new InvalidOperationException("TaskBoard not found");
				_metaVm = MetadataEditorViewModel.ForCreateMethod(_metaAssembly, board.Token, _metaAssembly.Module);
				_metaVm.Name = "TearP1Method";
				_metaVm.MethodStatic = true;
				_metaVm.ReturnTypeText = "void";
				_metaVm.MethodGenericFlag = true;
				_metaVm.MethodGenericParameterCountText = "1";
				_metaVm.AddGenericParam();
				_metaVm.GenericParameters[0].Name = "T";
				_metaVm.AddParameter();
				_metaVm.Parameters[0].Name = "first";
				_metaVm.Parameters[0].Type = "int";
				_metaVm.RevalidateNow();
				_metaLastApplySuccess = false;
				_metaLastApplyError = "";
				return MetaSnapshot();
			}
			case "metaAddParam": {
				EnsureMeta();
				if (_metaVm!.Parameters.Count < 3) {
					_metaVm.AddParameter();
					var row = _metaVm.Parameters[^1];
					row.Name = "arg" + (_metaVm.Parameters.Count - 1);
					row.Type = "int";
				}
				_metaVm!.RevalidateNow();
				return MetaSnapshot();
			}
			case "metaMoveSecondUp": {
				EnsureMeta();
				if (_metaVm!.Parameters.Count >= 2)
					_metaVm.MoveParameterUp(_metaVm.Parameters[1]);
				_metaVm.RevalidateNow();
				return MetaSnapshot();
			}
			case "metaSetBadGenericCount": {
				EnsureMeta();
				_metaVm!.MethodGenericParameterCountText = "bad";
				_metaVm.RevalidateNow();
				return MetaSnapshot();
			}
			case "metaSetValidGenericCount": {
				EnsureMeta();
				_metaVm!.MethodGenericParameterCountText = "1";
				_metaVm.RevalidateNow();
				return MetaSnapshot();
			}
			case "metaApply": {
				EnsureMeta();
				var result = _metaVm!.Apply(new MetadataEditor());
				_metaLastApplySuccess = result.Success;
				_metaLastApplyError = result.Error ?? "";
				if (result.Success)
				{
					_metaAssembly!.RefreshTree();
					var saved = _metaAssembly.Module.GetTypes().FirstOrDefault(t => t.Name == "TaskBoard")?.Methods.FirstOrDefault(m => m.Name == "TearP1Method");
					if (saved is not null)
					{
						_metaVm = MetadataEditorViewModel.ForEditMethod(_metaAssembly, (int)saved.MDToken.Raw, _metaAssembly.Module);
						_metaVm.Workspace = _metaWorkspace;
						_metaVm.RevalidateNow();
					}
				}
				return MetaSnapshot();
			}
			case "metaSnapshot": {
				EnsureMeta();
				return MetaSnapshot();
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
			default:
				return new JsonObject { ["ok"] = false, ["error"] = "unknown op " + op };
		}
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
			["selectedCount"] = vm.SelectedInstructions.Count,
			["callCount"] = vm.Instructions.Count(r => r.Model.OpCode.Code is dnlib.DotNet.Emit.Code.Call or dnlib.DotNet.Emit.Code.Callvirt),
			["canRemoveAddPops"] = vm.RemoveInstructionAndAddPopsCommand.CanExecute(null),
			["statusText"] = vm.StatusText,
			["localTypes"] = new JsonArray(vm.Locals.Select(l => (JsonNode?)JsonValue.Create(l.Model.TypeText)).ToArray()),
			["issues"] = new JsonArray(vm.CurrentValidationIssues.Select(i => (JsonNode?)JsonValue.Create(i.IsError + ": " + i.Message)).ToArray()),
		};
	}

	private static void EnsureMeta()
	{
		if (_metaVm is null || _metaAssembly is null)
			throw new InvalidOperationException("metaReset first");
	}

	private static JsonObject MetaSnapshot()
	{
		var vm = _metaVm!;
		var board = _metaAssembly!.FindTypeNode("DnSpy.SampleLibrary.TaskBoard");
		var method = _metaAssembly.Module.GetTypes().FirstOrDefault(t => t.Name == "TaskBoard")?.Methods.FirstOrDefault(m => m.Name == "TearP1Method");
		return new JsonObject {
			["ok"] = true,
			["name"] = vm.Name,
			["mode"] = vm.Mode.ToString(),
			["canSave"] = vm.CanSave,
			["hasError"] = vm.HasError,
			["error"] = vm.ErrorMessage,
			["paramCount"] = vm.Parameters.Count,
			["paramOrder"] = new JsonArray(vm.Parameters.Select(p => (JsonNode?)JsonValue.Create(p.Name)).ToArray()),
			["genericParamCount"] = vm.GenericParameters.Count,
			["genericCountText"] = vm.MethodGenericParameterCountText,
			["lastApplySuccess"] = _metaLastApplySuccess,
			["lastApplyError"] = _metaLastApplyError,
			["methodExists"] = method is not null,
			["methodGenericCount"] = method?.MethodSig?.GenParamCount ?? 0,
			["hasBoardNode"] = board is not null,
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

	private static void Close()
	{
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
