using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using DnSpy.App.Controls;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.App.Views;
using DnSpy.Core;
using DnSpy.Core.Text;
using DnSpy.Extensions;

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
	private static MainWindowViewModel? _srVm;
	private static HeadlessDialogService? _srDialogs;
	private static LoadedAssembly? _srAssembly;
	private static LoadedAssembly? _srAssemblyB;
	private static SettingsService? _srSettings;
	private static string? _srDir;
	private static JsonObject _srLast = new();
	private static int _srDirtySeq;
	private static bool _srOmitStatus;
	private static JsonObject _rmLast = new();
	private static string _rmSavedHex = "";
	private static bool _rmSavedTextHasMutation;
	private static SettingsService? _settings;
	private static string? _settingsProfile;
	private static MainWindowViewModel? _shellVm;
	private static MainWindow? _shellWindow;
	private static string? _shellProfile;
	private static MainWindowViewModel? _searchVm;
	private static MainWindow? _searchWindow;
	private static MainWindowViewModel? _editorUiVm;
	private static MainWindow? _editorUiWindow;
	private static Window? _editorUiReplWindow;
	private static string? _editorUiProfile;
	private static string? _searchProfile;
	private static string? _searchSecondDir;
	private static MainWindowViewModel? _vbeVm;
	private static MainWindow? _vbeWindow;
	private static EditCodeWindow? _vbeEditWindow;
	private static LoadedAssembly? _vbeAssembly;
	private static string? _vbeProfile;
	private static string? _vbeLastCompiledType;
	private static bool _vbeLastCompileOk;
	private static int _vbeCounter;
	private static HexView? _hexView;
	private static Window? _hexViewWindow;
	private static bool _hvLastReplaced;
	private static long _hvLastReplaceOffset = -1;
	private static int _hvLastReplaceCount;
	private static string? _hexClipboard;
	private static DateTime _hexChordNow = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
	private static readonly List<string> _hexCommands = new();
	private static HexDocument? _hexMetaDoc;
	private static HexMetadataTable? _hexMetaModel;
	private static MainWindowViewModel? _heVm;
	private static CodeDocumentViewModel? _heDoc;
	private static CodeDocumentView? _heView;
	private static Window? _heWindow;
	private static HeadlessDialogService? _heDialogs;
	private static string? _heSavePath;
	private static readonly Dictionary<string, SettingsService> _namedSettings = new(StringComparer.Ordinal);
	private static readonly Dictionary<string, string> _namedSettingsProfiles = new(StringComparer.Ordinal);
	private static string? _tearImageDir;
	private static string? _tearRedPng;
	private static string? _tearBluePng;
	private static string? _tearImageFolder;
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
			case "srResetDialogs": {
				var original = new ResourceElementOptions { Name = "Greeting", Type = ResourceElementType.String, StringValue = "hello" };
				var vm = new ResourceElementSettingsViewModel(original);
				vm.Name = "changed";
				vm.ValueText = "changed";
				vm.Reset();
				var built = vm.BuildOptions(out _);
				var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");
				var imageOriginal = SerializedImageUtilities.CreateSerializedImage(png, "logo.png");
				var imageVm = new ImageResourceElementSettingsViewModel(imageOriginal);
				var originalHex = Convert.ToHexString(imageVm.Data ?? Array.Empty<byte>());
				imageVm.Name = "changed.bmp";
				imageVm.SetImageBytes(TinyBmpBytes(16, 16, 1, 2, 3));
				imageVm.Reset();
				var imageBuilt = imageVm.BuildOptions(out _);
				bool textOk = built?.Name == "Greeting" && built.StringValue == "hello";
				bool imageOk = imageVm.Name == imageOriginal.Name &&
					Convert.ToHexString(imageVm.Data ?? Array.Empty<byte>()) == originalHex &&
					imageBuilt is not null &&
					Convert.ToHexString(ResourceOperations.GetElementFileBytes(imageBuilt)) == Convert.ToHexString(png);
				_srLast = new JsonObject { ["action"] = "resetDialogs", ["ok"] = textOk && imageOk, ["textOk"] = textOk, ["imageOk"] = imageOk };
				return SrSnapshot();
			}
			case "srSnapshot": {
				EnsureSr();
				return SrSnapshot();
			}
			case "rmReset":
				RmReset();
				return RmSnapshot();
			case "rmSetDisassemble": {
				EnsureSr();
				bool value = request["value"]?.GetValue<bool>() ?? true;
				int bamlCountBefore = _srVm!.AllDocuments.Count(d => d.Kind == CodeDocumentKind.Baml && d.Node is not null);
				var settings = _srVm.CreateSettingsSnapshot();
				bool settingChanged = settings.BamlDisassembleBaml != value;
				settings.BamlDisassembleBaml = value;
				_srVm.ApplySettings(settings);
				if (settingChanged && bamlCountBefore > 0) {
					var deadline = Environment.TickCount64 + 5000;
					while (true) {
						var bamlDocs = _srVm.AllDocuments.Where(d => d.Kind == CodeDocumentKind.Baml && d.Node is not null).ToList();
						if (bamlDocs.Count == bamlCountBefore && bamlDocs.All(d => d.BamlDisassemble == value))
							break;
						if (Environment.TickCount64 > deadline)
							break;
						Pump(5);
					}
				}
				Pump(0);
				return RmSnapshot();
			}
			case "rmOpenBaml": {
				EnsureSr();
				var node = RmFindResourceNode(_srAssembly!, "views/ui.baml", null);
				if (node is not null)
					Wait(_srVm!.OpenNodeAsync(node));
				Pump(0);
				return RmSnapshot();
			}
			case "rmOpenExtraBaml": {
				EnsureSr();
				var node = RmFindResourceNode(_srAssembly!, "views/extra.baml", "Extra.netmodule");
				if (node is not null)
					Wait(_srVm!.OpenNodeAsync(node));
				Pump(0);
				return RmSnapshot();
			}
			case "rmToggleDisassemble": {
				EnsureSr();
				if (_srVm!.ActiveDocument is { Kind: CodeDocumentKind.Baml } doc)
					Wait(_srVm.ToggleBamlDisassembleAsync(doc));
				Pump(0);
				return RmSnapshot();
			}
			case "rmMakeDirty": {
				EnsureSr();
				bool ok = false;
				if (_srVm!.ActiveDocument is { Kind: CodeDocumentKind.Baml } doc) {
					var text = doc.Text ?? "";
					var needle = text.Length == 0 ? "x" : text.Substring(0, Math.Min(4, text.Length));
					doc.FindQuery = needle;
					doc.ReplaceText = needle + "_changed";
					ok = doc.ReplaceAll() > 0 && doc.IsModified;
				}
				_rmLast = new JsonObject { ["action"] = "makeDirty", ["ok"] = ok };
				Pump(0);
				return RmSnapshot();
			}
			case "rmInlineSave": {
				EnsureSr();
				bool ok = false;
				if (_srVm!.ActiveDocument is { Kind: CodeDocumentKind.Baml } doc) {
					var path = Path.Combine(_srDir!, doc.BamlDisassemble ? "rm-inline.baml" : "rm-inline.xaml");
					_srDialogs!.NextSaveFile = path;
					int count = Wait(_srVm.SaveResourceDocumentAsync(doc));
					byte[] bytes = File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>();
					_rmSavedHex = Convert.ToHexString(bytes);
					_rmSavedTextHasMutation = System.Text.Encoding.UTF8.GetString(bytes).Contains("_changed", StringComparison.Ordinal);
					ok = count == 1 && bytes.Length > 0;
				}
				_rmLast = new JsonObject { ["action"] = "inlineSave", ["ok"] = ok };
				Pump(0);
				return RmSnapshot();
			}
			case "rmCodeSave": {
				EnsureSr();
				bool ok = false;
				if (_srVm!.ActiveDocument is { Kind: CodeDocumentKind.Baml } doc) {
					var path = Path.Combine(_srDir!, "rm-code.baml");
					_srDialogs!.NextSaveFile = path;
					Wait(_srVm.SaveCodeDocumentAsync(doc));
					byte[] bytes = File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>();
					_rmSavedHex = Convert.ToHexString(bytes);
					_rmSavedTextHasMutation = System.Text.Encoding.UTF8.GetString(bytes).Contains("_changed", StringComparison.Ordinal);
					ok = bytes.Length > 0;
				}
				_rmLast = new JsonObject { ["action"] = "codeSave", ["ok"] = ok };
				Pump(0);
				return RmSnapshot();
			}
			case "rmCreateScaledImageList": {
				EnsureSr();
				var vm = new ImageListSettingsViewModel("rm.ImageList");
				vm.AddImageFileBytes(RmBmp(8, 8, (_, _) => ((byte)10, (byte)20, (byte)30)));
				vm.AddImageFileBytes(RmBmp(32, 16, (x, _) => x < 16 ? ((byte)0, (byte)0, (byte)200) : ((byte)0, (byte)200, (byte)0)));
				vm.WidthText = "16";
				vm.HeightText = "16";
				vm.ColorDepthIndex = 4;
				vm.TransparentColorText = "Transparent";
				var node = RmFindResourceNode(_srAssembly!, "tear.resources", null);
				bool ok = node is not null && _srVm!.ApplyImageListResource(vm, node);
				_rmLast = new JsonObject { ["action"] = "createScaledImageList", ["ok"] = ok };
				Pump(0);
				return RmSnapshot();
			}
			case "rmEditExtraResource": {
				EnsureSr();
				bool ok = false;
				string targetModule = "";
				var node = RmFindResourceNode(_srAssembly!, "extra.resources", "Extra.netmodule");
				var model = node is null ? null : _srVm!.CreateResourceElementEditorModel(node);
				if (model?.SelectedElement is not null) {
					targetModule = model.TargetModule.Name?.String ?? "";
					model.SelectedElement.ValueText = "tear-extra-2";
					ok = _srVm!.ApplyResourceElementEditor(model, "Edited netmodule resource");
				}
				_rmLast = new JsonObject { ["action"] = "editExtraResource", ["ok"] = ok, ["module"] = targetModule };
				Pump(0);
				return RmSnapshot();
			}
			case "rmSaveExtraRaw": {
				EnsureSr();
				bool ok = false;
				var node = RmFindResourceNode(_srAssembly!, "extra.resources", "Extra.netmodule");
				if (node is not null) {
					var path = Path.Combine(_srDir!, "rm-extra-raw.resources");
					_srDialogs!.NextSaveFile = path;
					int count = Wait(_srVm!.SaveResourcesAsync(node, raw: true, useSubDirectories: false));
					byte[] bytes = File.Exists(path) ? File.ReadAllBytes(path) : Array.Empty<byte>();
					_rmSavedHex = Convert.ToHexString(bytes);
					var extra = _srAssembly!.AdditionalModules.FirstOrDefault();
					var resource = extra?.Resources.FirstOrDefault(r => r.Name == "extra.resources") as dnlib.DotNet.EmbeddedResource;
					var expected = resource?.CreateReader().ToArray() ?? Array.Empty<byte>();
					ok = count == 1 && expected.Length > 0 && bytes.AsSpan().SequenceEqual(expected);
				}
				_rmLast = new JsonObject { ["action"] = "saveExtraRaw", ["ok"] = ok };
				Pump(0);
				return RmSnapshot();
			}
			case "rmMergeWarnings": {
				EnsureSr();
				var sourcePath = Path.Combine(_srDir!, "rm-merge-source.dll");
				using (var sourceWs = new AssemblyWorkspace()) {
					var source = sourceWs.CreateAssembly("RmMergeSource", sourcePath);
					source.Module.Resources.Add(new dnlib.DotNet.EmbeddedResource("dup.bin", new byte[] { 1 }, dnlib.DotNet.ManifestResourceAttributes.Public));
					source.Module.Resources.Add(new dnlib.DotNet.EmbeddedResource("dup.bin", new byte[] { 2 }, dnlib.DotNet.ManifestResourceAttributes.Public));
					File.WriteAllBytes(sourcePath, ModuleUtils.SerializeModule(source.Module, preserveAll: true)!);
				}
				var result = Wait(_srVm!.MergeWithAssemblyAsync(_srAssembly!, sourcePath));
				_rmLast = new JsonObject { ["action"] = "mergeWarnings", ["ok"] = result.Success };
				Pump(0);
				return RmSnapshot();
			}
			case "rmSnapshot": {
				EnsureSr();
				return RmSnapshot();
			}
			case "srParityReset": {
				ResetSaveReloadParity(request["mode"]?.GetValue<string>() ?? "default");
				return SrSnapshot();
			}
			case "srSaveAs": {
				EnsureSr();
				string target = Path.Combine(_srDir!, "TearA-Copy.dll");
				bool ok = Wait(_srVm!.SaveAssemblyToPathAsync(_srAssembly!, target));
				if (ok) _srAssembly = _srVm.Workspace.FindByPath(target) ?? _srAssembly;
				_srLast = new JsonObject { ["action"] = "saveAs", ["ok"] = ok, ["path"] = target };
				return SrSnapshot();
			}
			case "srSaveOptions": {
				EnsureSr();
				string target = Path.Combine(_srDir!, "TearA-Options.dll");
				var options = ModuleSaveOptions.CreateDefault(_srAssembly!.Module);
				bool ok = Wait(_srVm!.SaveAssemblyWithOptionsAsync(_srAssembly, target, options));
				if (ok) _srAssembly = _srVm.Workspace.FindByPath(target) ?? _srAssembly;
				_srLast = new JsonObject { ["action"] = "saveOptions", ["ok"] = ok, ["path"] = target };
				return SrSnapshot();
			}
			case "srCorrupt": {
				EnsureSr();
				string target = _srAssembly!.Path;
				File.WriteAllBytes(target, new byte[] { 1, 2, 3, 4 });
				_srLast = new JsonObject { ["action"] = "corrupt", ["ok"] = true, ["path"] = target };
				return SrSnapshot();
			}
			case "srReloadA": {
				EnsureSr();
				string path = _srAssembly!.Path;
				bool ok = Wait(_srVm!.ReloadAssemblyAsync(_srAssembly));
				if (ok) _srAssembly = _srVm.Workspace.FindByPath(path) ?? _srAssembly;
				_srLast = new JsonObject { ["action"] = "reloadA", ["ok"] = ok, ["path"] = path };
				return SrSnapshot();
			}
			case "srOpenHexA": {
				EnsureSr();
				var existing = FindParityHexDoc(_srVm!, _srAssembly!);
				if (existing is not null) {
					_srVm!.ActivateDocument(existing);
					_srLast = new JsonObject { ["action"] = "openHexA", ["ok"] = true, ["reused"] = true };
				} else {
					var doc = Wait(_srVm!.OpenHexAsync(_srAssembly!, forceNewTab: true));
					_srLast = new JsonObject { ["action"] = "openHexA", ["ok"] = doc is not null, ["reused"] = false };
				}
				return SrSnapshot();
			}
			case "srEditHexA": {
				EnsureSr();
				var doc = FindParityHexDoc(_srVm!, _srAssembly!);
				bool ok = false;
				if (doc?.HexDocument is { } hex) {
					var bytes = hex.Bytes;
					var needle = System.Text.Encoding.ASCII.GetBytes("nSpy.SampleLibrary");
					for (int i = 1; i <= bytes.Length - needle.Length; i++) {
						bool match = true;
						for (int j = 0; j < needle.Length; j++)
							if (bytes[i + j] != needle[j]) { match = false; break; }
						if (!match) continue;
						byte current = bytes[i - 1];
						if (current is (byte)'D' or (byte)'E') {
							ok = hex.SetByte(i - 1, current == (byte)'D' ? (byte)'E' : (byte)'D');
							break;
						}
					}
				}
				_srLast = new JsonObject { ["action"] = "editHexA", ["ok"] = ok };
				return SrSnapshot();
			}
			case "srSaveHexSame": {
				EnsureSr();
				var doc = FindParityHexDoc(_srVm!, _srAssembly!);
				string path = _srAssembly!.Path;
				bool ok = doc is not null && Wait(_srVm!.SaveHexDocumentToPathAsync(doc, path));
				if (ok) _srAssembly = _srVm!.Workspace.FindByPath(path) ?? _srAssembly;
				_srLast = new JsonObject { ["action"] = "saveHexSame", ["ok"] = ok, ["path"] = path };
				return SrSnapshot();
			}
			case "srSaveHexOther": {
				EnsureSr();
				var doc = FindParityHexDoc(_srVm!, _srAssembly!);
				string path = Path.Combine(_srDir!, "TearA-HexSaved.dll");
				bool ok = doc is not null && Wait(_srVm!.SaveHexDocumentToPathAsync(doc, path));
				if (ok) _srAssembly = _srVm!.Workspace.FindByPath(path) ?? _srAssembly;
				_srLast = new JsonObject { ["action"] = "saveHexOther", ["ok"] = ok, ["path"] = path };
				return SrSnapshot();
			}
			case "srOpenIlA": {
				EnsureSr();
				var existing = FindParityIlDoc(_srVm!, _srAssembly!);
				if (existing is not null) {
					_srVm!.ActivateDocument(existing);
					_srLast = new JsonObject { ["action"] = "openIlA", ["ok"] = true, ["reused"] = true };
				} else {
					var doc = Wait(_srVm!.OpenAssemblyIlEditorAsync(_srAssembly!));
					_srLast = new JsonObject { ["action"] = "openIlA", ["ok"] = doc is not null, ["reused"] = false };
				}
				return SrSnapshot();
			}
			case "srEditIlA": {
				EnsureSr();
				var doc = FindParityIlDoc(_srVm!, _srAssembly!);
				bool ok = false;
				if (doc is not null) {
					_srVm!.ActivateDocument(doc);
					doc.EditableText += "\n// tear-il-edit\n";
					ok = doc.IsModified;
				}
				_srLast = new JsonObject { ["action"] = "editIlA", ["ok"] = ok };
				return SrSnapshot();
			}
			case "srFailIlReloadOnce": {
				EnsureSr();
				_srVm!.ReloadAssemblyLoaderOverride = _ => throw new InvalidDataException("simulated IL reload failure");
				_srLast = new JsonObject { ["action"] = "failIlReloadOnce", ["ok"] = true };
				return SrSnapshot();
			}
			case "srSaveIlA": {
				EnsureSr();
				var doc = FindParityIlDoc(_srVm!, _srAssembly!);
				if (doc is not null) _srVm!.ActivateDocument(doc);
				bool ok = false;
				string path = _srAssembly!.Path;
				try {
					if (doc is not null) ok = Wait(_srVm!.SaveAssemblyIlAsync());
				} finally {
					_srVm!.ReloadAssemblyLoaderOverride = null;
				}
				if (ok) _srAssembly = _srVm!.Workspace.FindByPath(path) ?? _srAssembly;
				_srLast = new JsonObject { ["action"] = "saveIlA", ["ok"] = ok, ["path"] = path };
				return SrSnapshot();
			}
			case "settingsReset": {
				var profileId = SettingsProfileId(request);
				string dir;
				if (profileId.Length > 0) {
					dir = Path.Combine(Path.GetTempPath(), $"dnspy-tear-settings-{Environment.ProcessId}-{profileId}");
				} else {
					_settingsProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-settings-{Environment.ProcessId}");
					dir = _settingsProfile;
				}
				try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
				Directory.CreateDirectory(dir);
				var service = new SettingsService(dir);
				service.Load();
				if (profileId.Length > 0) {
					_namedSettings[profileId] = service;
					_namedSettingsProfiles[profileId] = dir;
				} else {
					_settings = service;
				}
				return SettingsSnapshot(service.Current);
			}
			case "settingsSet": {
				var s = RequireSettings(request).Current;
				switch (request["field"]?.GetValue<string>() ?? "") {
					case "theme": s.Theme = request["value"]?.GetValue<string>() ?? ""; break;
					case "fontSize": s.FontSize = request["value"]?.GetValue<double>() ?? 0; break;
					case "outputTimestampFormat": s.OutputTimestampFormat = request["value"]?.GetValue<string>() ?? ""; break;
					case "maxRecentFiles": s.MaxRecentFiles = request["value"]?.GetValue<int>() ?? 0; break;
					case "language": s.Language = request["value"]?.GetValue<string>() ?? ""; break;
					case "hexBytesPerRow": s.HexBytesPerRow = request["value"]?.GetValue<int>() ?? 16; break;
					case "hexValueFormat": s.HexValueFormat = request["value"]?.GetValue<string>() ?? "HexByte"; break;
					case "hexOffsetFormat": s.HexOffsetFormat = request["value"]?.GetValue<string>() ?? "Hex"; break;
					case "hexColorization": s.HexEnableColorization = request["value"]?.GetValue<bool>() ?? true; break;
					case "hexColumnLines": s.HexShowColumnLines = request["value"]?.GetValue<bool>() ?? true; break;
					case "hexEncoding": s.HexEncodingCodePage = request["value"]?.GetValue<int>() ?? 65001; break;
					case "hexGroupSize": s.HexGroupSize = request["value"]?.GetValue<int>() ?? 8; break;
					case "hexBytesPerRowIndex": s.HexBytesPerRowIndex = request["value"]?.GetValue<int>() ?? 2; break;
					case "backgroundApplyHex": s.BackgroundImageApplyToHexEditor = request["value"]?.GetValue<bool>() ?? false; break;
					case "backgroundApplyHexViewer": s.BackgroundImageApplyToHexViewer = request["value"]?.GetValue<bool>() ?? false; break;
					case "showAllThemes": s.ShowAllThemes = request["value"]?.GetValue<bool>() ?? false; break;
					case "uiFontFamily": s.UiFontFamily = request["value"]?.GetValue<string>() ?? ""; break;
					case "uiFontSize": s.UiFontSize = request["value"]?.GetValue<double>() ?? 0; break;
					case "useMemoryMappedIO": s.UseMemoryMappedIO = request["value"]?.GetValue<bool>() ?? false; break;
					case "outputTabSize": s.OutputTabSize = request["value"]?.GetValue<int>() ?? 0; break;
					case "outputZoom": s.OutputZoom = request["value"]?.GetValue<double>() ?? 0; break;
					case "replVbZoom": s.ReplVbZoom = request["value"]?.GetValue<double>() ?? 0; break;
					case "replShowZoomControl": s.ReplShowZoomControl = request["value"]?.GetValue<bool>() ?? false; break;
					case "disassemblerShowCode": s.DisassemblerShowCode = request["value"]?.GetValue<bool>() ?? false; break;
					case "disassemblerOpenNewTab": s.DisassemblerOpenNewTab = request["value"]?.GetValue<bool>() ?? false; break;
					case "disassemblerMasmUppercaseMnemonics": s.DisassemblerMasmSettings.UppercaseMnemonics = request["value"]?.GetValue<bool>() ?? false; break;
					case "codeEditorHorizontalScrollBarVisibility": s.CodeEditorHorizontalScrollBarVisibility = request["value"]?.GetValue<int>() ?? 0; break;
					case "codeEditorVerticalScrollBarVisibility": s.CodeEditorVerticalScrollBarVisibility = request["value"]?.GetValue<int>() ?? 0; break;
					case "codeEditorVbHorizontalScrollBarVisibility": s.CodeEditorVbHorizontalScrollBarVisibility = request["value"]?.GetValue<int>() ?? 0; break;
					case "codeEditorVbVerticalScrollBarVisibility": s.CodeEditorVbVerticalScrollBarVisibility = request["value"]?.GetValue<int>() ?? 0; break;
					case "textViewerHorizontalScrollBarVisibility": s.TextViewerHorizontalScrollBarVisibility = request["value"]?.GetValue<int>() ?? 0; break;
					case "textViewerVerticalScrollBarVisibility": s.TextViewerVerticalScrollBarVisibility = request["value"]?.GetValue<int>() ?? 0; break;
					case "outputHorizontalScrollBar": s.OutputHorizontalScrollBar = request["value"]?.GetValue<bool>() ?? true; break;
					case "outputVerticalScrollBar": s.OutputVerticalScrollBar = request["value"]?.GetValue<bool>() ?? true; break;
					case "replHorizontalScrollBar": s.ReplHorizontalScrollBar = request["value"]?.GetValue<bool>() ?? true; break;
					case "replVerticalScrollBar": s.ReplVerticalScrollBar = request["value"]?.GetValue<bool>() ?? true; break;
					default: throw new InvalidOperationException("unknown settings field");
				}
				return SettingsSnapshot(s);
			}
			case "settingsAddNullEntries": {
				var s = RequireSettings(request).Current;
				s.SavedTabGroups = new List<SavedTabGroup> { new() { Orientation = "Vertical", Sizes = new List<double> { 1, 2 } }, null! };
				s.ToolWindows = new List<SavedToolWindowState> { new() { Id = "output", Side = "Bottom", Visible = true, Size = 180 }, null! };
				return SettingsSnapshot(s);
			}
			case "settingsNormalize": {
				var svc = RequireSettings(request);
				svc.Current.Normalize();
				return SettingsSnapshot(svc.Current);
			}
			case "settingsSave": {
				var svc = RequireSettings(request);
				svc.Save();
				return SettingsSnapshot(svc.Current);
			}
			case "settingsReload": {
				var profileId = SettingsProfileId(request);
				string? dir = profileId.Length > 0
					? (_namedSettingsProfiles.TryGetValue(profileId, out var namedDir) ? namedDir : null)
					: _settingsProfile;
				if (dir is null)
					throw new InvalidOperationException("settingsReset first");
				var service = new SettingsService(dir);
				var loaded = service.Load();
				if (profileId.Length > 0)
					_namedSettings[profileId] = service;
				else
					_settings = service;
				var snap = SettingsSnapshot(loaded);
				snap["lastLoadError"] = service.LastLoadError;
				return snap;
			}
			case "settingsSnapshot": {
				return SettingsSnapshot(RequireSettings(request).Current);
			}
			case "themeLoad": {
				ThemeManager.LoadThemes(null, forceReload: true);
				return ThemeSnapshot();
			}
			case "themeReset": {
				ThemeManager.SetSystemHighContrast(null);
				ThemeManager.LoadThemes(null, forceReload: true);
				ThemeManager.ShowAllThemes = false;
				ThemeManager.RefreshHighContrastDecision(false.ToString());
				ThemeManager.Apply(ThemeKind.Dark);
				return ThemeSnapshot();
			}
			case "themeSetSystemHighContrast": {
				bool? value = request["value"] is null ? null : request["value"]!.GetValue<bool>();
				ThemeManager.SetSystemHighContrast(value);
				return ThemeSnapshot();
			}
			case "themeApplyConfigured": {
				string value = request["theme"]?.GetValue<string>() ?? "";
				bool showAll = request["showAll"]?.GetValue<bool>() ?? false;
				bool applied = ThemeManager.ApplyConfiguredTheme(value, showAll);
				var snap = ThemeSnapshot();
				snap["applied"] = applied;
				return snap;
			}
			case "cultureApply": {
				string code = request["code"]?.GetValue<string>() ?? "";
				string? systemCulture = request["systemCulture"]?.GetValue<string>();
				bool applied = string.IsNullOrWhiteSpace(systemCulture)
					? CultureService.Apply(code)
					: CultureService.Apply(code, CultureInfo.GetCultureInfo(systemCulture));
				var snap = CultureSnapshot();
				snap["applied"] = applied;
				return snap;
			}
			case "cultureSnapshot": {
				return CultureSnapshot();
			}
			case "themeSetShowAll": {
				bool value = request["value"]?.GetValue<bool>() ?? false;
				ThemeManager.ShowAllThemes = value;
				ThemeManager.RefreshHighContrastDecision(value.ToString());
				return ThemeSnapshot();
			}
			case "themeApply": {
				string value = request["value"]?.GetValue<string>() ?? "";
				bool applied = ThemeManager.Apply(value);
				if (!applied)
					return new JsonObject { ["ok"] = false, ["error"] = "unknown theme " + value };
				var snap = ThemeSnapshot();
				snap["applied"] = true;
				return snap;
			}
			case "themeSnapshot": {
				return ThemeSnapshot();
			}
			case "backgroundReset": {
				BackgroundImageService.Reset();
				return BackgroundSnapshot();
			}
			case "backgroundSetImages": {
				var svc = RequireSettings(request);
				EnsureTearImages();
				string id = request["id"]?.GetValue<string>() ?? "";
				var profile = svc.Current.BackgroundImageProfiles.FirstOrDefault(p => p.Id == id)
					?? throw new InvalidOperationException("unknown background profile " + id);
				profile.Images.Clear();
				if (request["images"] is JsonArray array) {
					foreach (var node in array) {
						var token = node?.GetValue<string>() ?? "";
						profile.Images.Add(token switch {
							"red" => _tearRedPng!,
							"blue" => _tearBluePng!,
							"folder" => _tearImageFolder!,
							_ => token,
						});
					}
				}
				return SettingsSnapshot(svc.Current);
			}
			case "backgroundSetField": {
				var svc = RequireSettings(request);
				string id = request["id"]?.GetValue<string>() ?? "";
				var profile = svc.Current.BackgroundImageProfiles.FirstOrDefault(p => p.Id == id)
					?? throw new InvalidOperationException("unknown background profile " + id);
				string field = request["field"]?.GetValue<string>() ?? "";
				var value = request["value"];
				switch (field) {
					case "enabled": profile.IsEnabled = value?.GetValue<bool>() ?? false; break;
					case "stretch": profile.Stretch = value?.GetValue<string>() ?? "None"; break;
					case "placement": profile.ImagePlacement = value?.GetValue<string>() ?? "BottomRight"; break;
					case "direction": profile.StretchDirection = value?.GetValue<string>() ?? "Both"; break;
					case "opacity": profile.Opacity = value?.GetValue<double>() ?? 0.35; break;
					case "zoom": profile.Zoom = value?.GetValue<double>() ?? 100; break;
					case "random": profile.IsRandom = value?.GetValue<bool>() ?? false; break;
					default: throw new InvalidOperationException("unknown background field " + field);
				}
				return SettingsSnapshot(svc.Current);
			}
			case "backgroundConfigure": {
				BackgroundImageService.Configure(RequireSettings(request).Current);
				return BackgroundSnapshot();
			}
			case "backgroundSnapshot": {
				return BackgroundSnapshot();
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
			case "legacySettingsPagesOpen":
				return LegacyTearSupport.LegacySettingsPagesOpen();
			case "legacySettingsPagesSave":
				return LegacyTearSupport.LegacySettingsPagesSave();
			case "legacySettingsPagesCancel":
				return LegacyTearSupport.LegacySettingsPagesCancel();
			case "legacySettingsPagesSnapshot":
				return LegacyTearSupport.LegacySettingsPagesSnapshot();
			case "legacySettingsPagesShutdown":
				return LegacyTearSupport.LegacySettingsPagesShutdown();
			case "legacyRealPrime":
				return LegacyRealTearSupport.RealPrime();
			case "legacyRealSettingsOpen":
				return LegacyRealTearSupport.RealSettingsOpen();
			case "legacyRealSettingsSnapshot":
				return LegacyRealTearSupport.RealSettingsSnapshot();
			case "legacyRealSettingsToggleOption2":
				return LegacyRealTearSupport.RealSettingsToggleOption2();
			case "legacyRealSettingsSave":
				return LegacyRealTearSupport.RealSettingsSave();
			case "legacyRealSettingsShutdown":
				return LegacyRealTearSupport.RealSettingsShutdown();
			case "legacyRealExtensionWindowOpen":
				return LegacyRealTearSupport.RealExtensionWindowOpen();
			case "legacyRealExtensionWindowSnapshot":
				return LegacyRealTearSupport.RealExtensionWindowSnapshot();
			case "legacyRealExtensionOpenExample2":
				return Wait(LegacyRealTearSupport.RealExtensionOpenExample2Async());
			case "legacyRealExtensionOpenSnapshot":
				return LegacyRealTearSupport.RealExtensionOpenSnapshot();
			case "legacyRealExtensionOpenTreeChild":
				return LegacyRealTearSupport.RealExtensionOpenTreeChild();
			case "legacyRealExtensionShowToolWindow":
				return LegacyRealTearSupport.RealExtensionShowToolWindow();
			case "legacyRealExtensionCloseToolWindow":
				return LegacyRealTearSupport.RealExtensionCloseToolWindow();
			case "legacyRealExtensionWindowShutdown":
				return LegacyRealTearSupport.RealExtensionWindowShutdown();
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
			case "shellMoveGroupBefore": {
				EnsureShell();
				var target = _shellVm!.FindToolWindow(request["targetId"]?.GetValue<string>());
				if (target?.Group is not null && !ReferenceEquals(target.Group, _shellVm.ActiveToolWindowGroup))
					_shellVm.MoveToolWindowGroupRelative(target.Group, after: false);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellSetOrientation": {
				EnsureShell();
				var sideText = request["side"]?.GetValue<string>() ?? "Bottom";
				if (!Enum.TryParse<ToolWindowSide>(sideText, true, out var side))
					throw new InvalidOperationException("unknown side " + sideText);
				var orientation = string.Equals(request["orientation"]?.GetValue<string>(), "Vertical", StringComparison.OrdinalIgnoreCase)
					? TabGroupOrientation.Vertical : TabGroupOrientation.Horizontal;
				var group = _shellVm!.GetToolWindowGroups(side).FirstOrDefault();
				if (group is not null)
				{
					_shellVm.ActivateToolWindowGroup(group);
					_shellVm.SetToolWindowGroupOrientation(orientation);
				}
				Pump(0);
				return ShellSnapshot();
			}
			case "shellSetGroupSize": {
				EnsureShell();
				var item = _shellVm!.FindToolWindow(request["id"]?.GetValue<string>());
				double size = request["size"]?.GetValue<double>() ?? 1;
				if (item?.Group is not null)
					_shellVm.SetToolWindowGroupSize(item.Group, size);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellSetSideSize": {
				EnsureShell();
				var sideText = request["side"]?.GetValue<string>() ?? "Left";
				if (!Enum.TryParse<ToolWindowSide>(sideText, true, out var side))
					throw new InvalidOperationException("unknown side " + sideText);
				_shellVm!.SetToolWindowSideSize(side, request["size"]?.GetValue<double>() ?? 300);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellCloseAllGroupsButThis": {
				EnsureShell();
				var item = _shellVm!.FindToolWindow(request["id"]?.GetValue<string>());
				if (item?.Group is not null)
					_shellVm.ActivateToolWindowItem(item);
				_shellVm.CloseAllToolWindowGroupsButThisCommand.Execute(null);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellDragTab": {
				EnsureShell();
				var source = _shellVm!.FindToolWindow(request["sourceId"]?.GetValue<string>());
				var target = _shellVm.FindToolWindow(request["targetId"]?.GetValue<string>());
				if (source?.Group is not null && target?.Group is not null)
					_shellVm.MoveToolWindowTab(source, target.Group, request["append"]?.GetValue<bool>() == true ? null : target, activate: true);
				Pump(0);
				return ShellSnapshot();
			}
			case "shellSaveReload": {
				EnsureShell();
				_shellVm!.SaveSettings();
				try { _shellWindow?.Close(); } catch { }
				_shellVm.Workspace.Dispose();
				_shellProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-shell-{Environment.ProcessId}");
				var settings = new SettingsService(_shellProfile);
				settings.Load();
				_shellVm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
				_shellWindow = new MainWindow { DataContext = _shellVm, Width = 1360, Height = 860 };
				_shellWindow.Show();
				Pump(0);
				return ShellSnapshot();
			}
			case "shellSnapshot": {
				EnsureShell();
				return ShellSnapshot();
			}
			case "editorUiReset": {
				try { _editorUiWindow?.Close(); } catch { }
				try { _editorUiReplWindow?.Close(); } catch { }
				try { _editorUiVm?.Workspace.Dispose(); } catch { }
				_editorUiWindow = null;
				_editorUiReplWindow = null;
				_editorUiVm = null;
				_editorUiProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-editorui-{Environment.ProcessId}");
				try { if (Directory.Exists(_editorUiProfile)) Directory.Delete(_editorUiProfile, true); } catch { }
				Directory.CreateDirectory(_editorUiProfile);
				var settings = new SettingsService(_editorUiProfile);
				settings.Load();
				_editorUiVm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
				_editorUiVm.ApplyTheme(ThemeKind.Dark);
				_editorUiVm.Output.Clear();
				_editorUiVm.Output.CompressEmptyOrWhitespaceLines = true;
				_editorUiVm.Output.Add("alpha beta", OutputLevel.Info);
				_editorUiVm.Output.Add("alpha gamma", OutputLevel.Info);
				_editorUiVm.Output.Add("yield return", OutputLevel.Info);
				_editorUiVm.Output.Add("call(x)", OutputLevel.Info);
				_editorUiVm.Output.Add("see https://example.com/docs", OutputLevel.Info);
				_editorUiVm.Output.Add("\tindented", OutputLevel.Info);
				_editorUiVm.Output.Add("", OutputLevel.Info);
				_editorUiVm.Output.CurrentEntry = _editorUiVm.Output.FilteredEntries.First();
				_editorUiVm.ShowBottomDock(BottomDockTab.Output);
				_editorUiWindow = new MainWindow { DataContext = _editorUiVm, Width = 1200, Height = 760 };
				_editorUiWindow.Show();
				_editorUiReplWindow = new Window
				{
					Width = 640,
					Height = 360,
					Content = new ReplPanelView { Language = "C#", DataContext = _editorUiVm },
				};
				_editorUiReplWindow.Show();
				Pump(0);
				return EditorUiSnapshot();
			}
			case "editorUiSet": {
				EnsureEditorUi();
				string target = request["target"]?.GetValue<string>() ?? "output";
				string field = request["field"]?.GetValue<string>() ?? "";
				var value = request["value"];
				if (target == "output") {
					var o = _editorUiVm!.Output;
					switch (field) {
						case "currentEntry": o.CurrentEntry = o.FilteredEntries[Math.Clamp(value?.GetValue<int>() ?? 0, 0, o.FilteredEntries.Count - 1)]; break;
						case "highlightReferences": o.HighlightReferences = value?.GetValue<bool>() ?? false; break;
						case "highlightRelatedKeywords": o.HighlightRelatedKeywords = value?.GetValue<bool>() ?? false; break;
						case "braceMatching": o.BraceMatching = value?.GetValue<bool>() ?? false; break;
						case "displayUrlsAsHyperlinks": o.DisplayUrlsAsHyperlinks = value?.GetValue<bool>() ?? false; break;
						case "showBlockStructure": o.ShowBlockStructure = value?.GetValue<bool>() ?? false; break;
						case "blockStructureLineKind": o.BlockStructureLineKind = value?.GetValue<int>() ?? 0; break;
						case "indentationSize": o.IndentationSize = value?.GetValue<int>() ?? 4; break;
						case "wordWrap": o.WordWrap = value?.GetValue<bool>() ?? false; break;
						case "wordWrapVisualGlyphs": o.WordWrapVisualGlyphs = value?.GetValue<bool>() ?? false; break;
						case "forceClearTypeIfNeeded": o.ForceClearTypeIfNeeded = value?.GetValue<bool>() ?? false; break;
						case "cutOrCopyBlankLineIfNoSelection": o.CutOrCopyBlankLineIfNoSelection = value?.GetValue<bool>() ?? false; break;
						default: throw new InvalidOperationException("unknown output option " + field);
					}
				} else if (target == "repl") {
					var r = _editorUiVm!.CSharpRepl;
					switch (field) {
						case "forceClearTypeIfNeeded": r.ReplForceClearTypeIfNeeded = value?.GetValue<bool>() ?? false; break;
						case "cutOrCopyBlankLineIfNoSelection": r.ReplCutOrCopyBlankLineIfNoSelection = value?.GetValue<bool>() ?? false; break;
						case "wordWrapVisualGlyphs": r.ReplWordWrapVisualGlyphs = value?.GetValue<bool>() ?? false; break;
						case "showBlockStructure": r.ReplShowBlockStructure = value?.GetValue<bool>() ?? false; break;
						case "lineSeparators": r.ReplLineSeparators = value?.GetValue<bool>() ?? false; break;
						default: throw new InvalidOperationException("unknown repl option " + field);
					}
				} else {
					throw new InvalidOperationException("unknown target " + target);
				}
				Pump(0);
				return EditorUiSnapshot();
			}
			case "editorUiSnapshot": {
				EnsureEditorUi();
				Pump(0);
				return EditorUiSnapshot();
			}
			case "searchReset": {
				try { _searchWindow?.Close(); } catch { }
				try { _searchVm?.Workspace.Dispose(); } catch { }
				_searchWindow = null;
				_searchVm = null;
				_searchProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-search-{Environment.ProcessId}");
				try { if (Directory.Exists(_searchProfile)) Directory.Delete(_searchProfile, true); } catch { }
				Directory.CreateDirectory(_searchProfile);
				var settings = new SettingsService(_searchProfile);
				settings.Load();
				_searchVm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
				_searchVm.Search.LiveSearchEnabled = false;
				_searchVm.Search.KindIndex = 1; // Types keeps the Tear model fast and deterministic
				_searchVm.ShowBottomDock(BottomDockTab.Search);
				WaitTask(_searchVm.OpenAssemblyAsync(Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll"), showErrors: false));
				_searchWindow = new MainWindow { DataContext = _searchVm, Width = 1360, Height = 860 };
				_searchWindow.Show();
				Pump(0);
				return SearchSnapshot();
			}
			case "searchSetQuery": {
				EnsureSearch();
				_searchVm!.Search.Query = request["query"]?.GetValue<string>() ?? "";
				if (request["run"]?.GetValue<bool>() != false) {
					WaitTask(_searchVm.RunSearchAsync());
					WaitSearchIdle();
				}
				Pump(0);
				return SearchSnapshot();
			}
			case "searchSetKind": {
				EnsureSearch();
				_searchVm!.Search.KindIndex = request["index"]?.GetValue<int>() ?? 0;
				WaitSearchIdle();
				Pump(0);
				return SearchSnapshot();
			}
			case "searchSetScope": {
				EnsureSearch();
				_searchVm!.Search.ScopeIndex = request["index"]?.GetValue<int>() ?? 0;
				WaitSearchIdle();
				Pump(0);
				return SearchSnapshot();
			}
			case "searchSelectType": {
				EnsureSearch();
				var name = request["name"]?.GetValue<string>() ?? "";
				var assemblyName = request["assembly"]?.GetValue<string>() ?? "sample";
				var assembly = assemblyName.Equals("core", StringComparison.OrdinalIgnoreCase)
					? _searchVm!.Workspace.Assemblies.FirstOrDefault(a => a.ModuleName.Contains("DnSpy.Core", StringComparison.OrdinalIgnoreCase))
					: _searchVm!.Workspace.Assemblies.FirstOrDefault(a => a.ModuleName.Contains("SampleLibrary", StringComparison.OrdinalIgnoreCase));
				var node = assembly?.EnumerateAllNodes().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Type && (n.Name == name || (n.FullName ?? "").EndsWith("." + name, StringComparison.Ordinal)));
				if (node is not null) {
					_searchVm!.Explorer.SelectNode(node);
					WaitSearchIdle();
				}
				Pump(0);
				return SearchSnapshot();
			}
			case "searchModify": {
				EnsureSearch();
				var assembly = _searchVm!.Workspace.Assemblies.FirstOrDefault(a => a.ModuleName.Contains("SampleLibrary", StringComparison.OrdinalIgnoreCase));
				var types = assembly?.Module.GetTypes().Where(t => t.Name.String.Contains("TaskBoard", StringComparison.Ordinal)).ToList();
				if (types is { Count: > 0 }) {
					var newName = request["newName"]?.GetValue<string>() ?? "RenamedBoard";
					foreach (var type in types)
						type.Name = type.Name.String.Replace("TaskBoard", newName, StringComparison.Ordinal);
					assembly!.RefreshTree();
					WaitSearchIdle();
				}
				Pump(0);
				return SearchSnapshot();
			}
			case "searchOpenSecond": {
				EnsureSearch();
				_searchSecondDir ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-search-second-{Environment.ProcessId}");
				try { if (Directory.Exists(_searchSecondDir)) Directory.Delete(_searchSecondDir, true); } catch { }
				Directory.CreateDirectory(_searchSecondDir);
				var dest = Path.Combine(_searchSecondDir, "DnSpy.Core.dll");
				File.Copy(typeof(AssemblySearchService).Assembly.Location, dest, overwrite: true);
				WaitTask(_searchVm!.OpenAssemblyAsync(dest, showErrors: false, autoLoaded: request["autoLoaded"]?.GetValue<bool>() == true));
				WaitSearchIdle();
				Pump(0);
				return SearchSnapshot();
			}
			case "searchUnloadSecond": {
				EnsureSearch();
				var second = _searchVm!.Workspace.Assemblies.FirstOrDefault(a => a.Path.Contains("dnspy-tear-search-second", StringComparison.OrdinalIgnoreCase));
				if (second is not null)
					_searchVm.Workspace.UnloadAssembly(second);
				WaitSearchIdle();
				Pump(0);
				return SearchSnapshot();
			}
			case "searchClearAll": {
				EnsureSearch();
				WaitTask(_searchVm!.CloseAllAssembliesAsync());
				Pump(0);
				WaitSearchIdle();
				return SearchSnapshot();
			}
			case "searchClearCommand": {
				EnsureSearch();
				_searchVm!.Search.ClearCommand.Execute(null);
				Pump(0);
				return SearchSnapshot();
			}
			case "searchSnapshot": {
				EnsureSearch();
				return SearchSnapshot();
			}
			case "hvReset": {
				ResetHexView(request["hex"]?.GetValue<string>());
				return HexViewSnapshot();
			}
			case "hvSelect": {
				EnsureHexView();
				long selOffset = request["offset"]!.GetValue<long>();
				long selLength = request["length"]?.GetValue<long>() ?? 0;
				if (selLength <= 0)
					_hexView!.GoToOffset(selOffset);
				else
					_hexView!.SelectRange(selOffset, selLength);
				Pump(0);
				return HexViewSnapshot();
			}
			case "hvGoTo": {
				EnsureHexView();
				_hexView!.GoToOffset(request["offset"]!.GetValue<long>());
				Pump(0);
				return HexViewSnapshot();
			}
			case "hvKey": {
				EnsureHexView();
				_hexView!.Focus();
				Pump(0);
				Key key = Enum.Parse<Key>(request["key"]!.GetValue<string>(), ignoreCase: true);
				RawInputModifiers mods = RawInputModifiers.None;
				if (request["ctrl"]?.GetValue<bool>() == true) mods |= RawInputModifiers.Control;
				if (request["shift"]?.GetValue<bool>() == true) mods |= RawInputModifiers.Shift;
				if (request["alt"]?.GetValue<bool>() == true) mods |= RawInputModifiers.Alt;
				_hexViewWindow!.KeyPress(key, mods, PhysicalKey.None, null);
				Pump(0);
				return HexViewSnapshot();
			}
			case "hvSetClipboard": {
				_hexClipboard = request["text"]?.GetValue<string>() ?? "";
				return HexViewSnapshot();
			}
			case "hvShowOnly": {
				EnsureHexView();
				_hexView!.ShowOnlySelectedBytes();
				Pump(0);
				return HexViewSnapshot();
			}
			case "hvShowAll": {
				EnsureHexView();
				_hexView!.ShowAllBytes();
				Pump(0);
				return HexViewSnapshot();
			}
			case "hvClear": {
				EnsureHexView();
				_hexView!.ClearData();
				Pump(0);
				return HexViewSnapshot();
			}
			case "hvPaste": {
				EnsureHexView();
				string formatName = request["format"]?.GetValue<string>() ?? "Auto";
				var format = Enum.TryParse<HexPasteFormat>(formatName, ignoreCase: true, out var parsed) ? parsed : HexPasteFormat.Auto;
				bool insert = request["insert"]?.GetValue<bool>() ?? false;
				bool ok = WaitTask(_hexView!.PasteFromClipboardAsync(insert, format));
				Pump(0);
				var snap = HexViewSnapshot();
				snap["pasted"] = ok;
				return snap;
			}
			case "hvSet": {
				EnsureHexView();
				var view = _hexView!;
				string name = request["name"]?.GetValue<string>() ?? "";
				switch (name) {
					case "valueFormat": view.ValueFormat = Enum.Parse<HexValueFormat>(request["value"]!.GetValue<string>(), ignoreCase: true); break;
					case "offsetFormat": view.OffsetFormat = Enum.Parse<HexOffsetFormat>(request["value"]!.GetValue<string>(), ignoreCase: true); break;
					case "bytesPerRow": view.BytesPerRow = request["value"]!.GetValue<int>(); break;
					case "groupSize": view.GroupSize = request["value"]!.GetValue<int>(); break;
					case "relative": view.UseRelativePositions = request["value"]!.GetValue<bool>(); break;
					case "base": view.BasePosition = request["value"]!.GetValue<long>(); break;
					case "lowerCase": view.LowerCaseHex = request["value"]!.GetValue<bool>(); break;
					case "offsetLowerCase": view.OffsetLowerCaseHex = request["value"]!.GetValue<bool>(); break;
					case "colorization": view.EnableColorization = request["value"]!.GetValue<bool>(); break;
					case "showOffset": view.ShowOffset = request["value"]!.GetValue<bool>(); break;
					case "showValues": view.ShowValues = request["value"]!.GetValue<bool>(); break;
					case "showAscii": view.ShowAscii = request["value"]!.GetValue<bool>(); break;
					case "columnLines": view.ShowColumnLines = request["value"]!.GetValue<bool>(); break;
					case "encoding": view.EncodingCodePage = request["value"]!.GetValue<int>(); break;
					default: throw new InvalidOperationException("unknown hex view option " + name);
				}
				Pump(0);
				return HexViewSnapshot();
			}
			case "hvChordExpire": {
				EnsureHexView();
				_hexChordNow = _hexChordNow.AddSeconds(5);
				return HexViewSnapshot();
			}
			case "hvSearch": {
				EnsureHexView();
				string action = request["action"]?.GetValue<string>() ?? "find";
				string kindName = request["kind"]?.GetValue<string>() ?? "Bytes";
				if (!HexSearchCatalog.TryParseName(kindName, out var kind))
					throw new InvalidOperationException("unknown hex data kind " + kindName);
				string search = request["search"]?.GetValue<string>() ?? "";
				string replace = request["replace"]?.GetValue<string>() ?? "";
				bool matchCase = request["matchCase"]?.GetValue<bool>() ?? false;
				bool bigEndian = request["bigEndian"]?.GetValue<bool>() ?? false;
				bool forward = request["forward"]?.GetValue<bool>() ?? true;
				_hvLastReplaced = false;
				_hvLastReplaceOffset = -1;
				_hvLastReplaceCount = 0;
				string? error = null;
				long offset = -1;
				switch (action) {
					case "configure":
						_hexView!.TrySetSearch(kind, search, matchCase, bigEndian, out error);
						break;
					case "find":
						offset = _hexView!.FindNext(kind, search, matchCase, bigEndian, forward, wrap: true);
						error = _hexView.LastSearchError;
						break;
					case "findSelected":
						offset = _hexView!.FindNextSelected(forward);
						error = _hexView.LastSearchError;
						break;
					case "replaceNext":
						offset = _hexView!.ReplaceNext(kind, search, replace, matchCase, bigEndian, out _hvLastReplaced, out error);
						_hvLastReplaceOffset = offset;
						break;
					case "replaceAll":
						_hvLastReplaceCount = _hexView!.ReplaceAll(kind, search, replace, matchCase, bigEndian, out error);
						break;
					case "clear":
						_hexView!.ClearSearch();
						break;
					default:
						throw new InvalidOperationException("unknown hex search action " + action);
				}
				Pump(0);
				var snap = HexViewSnapshot();
				snap["action"] = action;
				snap["offset"] = offset;
				snap["error"] = error ?? "";
				snap["replaced"] = _hvLastReplaced;
				snap["replaceCount"] = _hvLastReplaceCount;
				return snap;
			}
			case "hvSnapshot":
				EnsureHexView();
				return HexViewSnapshot();
			case "hmReset": {
				_hexClipboard = "";
				_hexMetaDoc?.Dispose();
				var bytes = request["assemblyBytes"]?.GetValue<bool>() == true
					? File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll"))
					: Convert.FromHexString(request["hex"]?.GetValue<string>() ?? "01020304");
				_hexMetaDoc = HexDocument.FromBytes(bytes, "tear.dll");
				_hexMetaModel = new HexMetadataTable(_hexMetaDoc, request["table"]?.GetValue<string>());
				return HexMetaSnapshot();
			}
			case "hmSelectTable": {
				EnsureHexMeta();
				bool ok = _hexMetaModel!.SelectTable(request["table"]?.GetValue<string>());
				var snap = HexMetaSnapshot();
				snap["selected"] = ok;
				return snap;
			}
			case "hmSortTable": {
				EnsureHexMeta();
				bool ok = _hexMetaModel!.SortTable(out var err);
				var snap = HexMetaSnapshot();
				snap["sorted"] = ok;
				snap["error"] = err;
				return snap;
			}
			case "hmSortSelection": {
				EnsureHexMeta();
				var indices = request["rows"]?.AsArray().Select(n => n!.GetValue<int>()).ToList() ?? new List<int>();
				var rows = indices.Where(i => i >= 0 && i < _hexMetaModel!.Rows.Count).Select(i => _hexMetaModel!.Rows[i]);
				bool ok = _hexMetaModel!.SortSelection(rows, out var err);
				var snap = HexMetaSnapshot();
				snap["sorted"] = ok;
				snap["error"] = err;
				return snap;
			}
			case "hmCopy": {
				EnsureHexMeta();
				var indices = request["rows"]?.AsArray().Select(n => n!.GetValue<int>()).ToList() ?? new List<int>();
				var rows = indices.Where(i => i >= 0 && i < _hexMetaModel!.Rows.Count).Select(i => _hexMetaModel!.Rows[i]);
				_hexClipboard = _hexMetaModel!.CopyRecordsHex(rows);
				return HexMetaSnapshot();
			}
			case "hmPaste": {
				EnsureHexMeta();
				int rowIndex = request["row"]?.GetValue<int>() ?? 0;
				var startRow = rowIndex >= 0 && rowIndex < _hexMetaModel!.Rows.Count ? _hexMetaModel.Rows[rowIndex] : null;
				bool ok = _hexMetaModel!.PasteRecordsHex(request["text"]?.GetValue<string>() ?? _hexClipboard, startRow, out int pasted, out var err);
				var snap = HexMetaSnapshot();
				snap["pasted"] = ok;
				snap["pastedRows"] = pasted;
				snap["error"] = err;
				return snap;
			}
			case "hmGoToRid": {
				EnsureHexMeta();
				bool ok = _hexMetaModel!.TryGoToRid(request["rid"]!.GetValue<uint>(), out var row, out var err);
				var snap = HexMetaSnapshot();
				snap["found"] = ok;
				snap["error"] = err;
				snap["rid"] = row?.Rid ?? 0;
				snap["token"] = row?.Token ?? 0;
				snap["offset"] = row?.FileOffset ?? -1;
				return snap;
			}
			case "hmSnapshot":
				EnsureHexMeta();
				return HexMetaSnapshot();
			case "heReset": {
				ResetHexEditor();
				return HexEditorSnapshot();
			}
			case "heSelect": {
				EnsureHexEditor();
				GetHexView().SelectRange(request["offset"]!.GetValue<long>(), request["length"]!.GetValue<long>());
				Pump(0);
				return HexEditorSnapshot();
			}
			case "heSaveSelection": {
				EnsureHexEditor();
				_heDialogs!.NextSaveFile = _heSavePath;
				bool ok = WaitTask(_heVm!.SaveHexSelectionAsync(_heDoc));
				var snap = HexEditorSnapshot();
				snap["saved"] = ok;
				snap["savedHex"] = _heSavePath is not null && File.Exists(_heSavePath) ? Convert.ToHexString(File.ReadAllBytes(_heSavePath)) : "";
				return snap;
			}
			case "heIncrementalBegin": {
				EnsureHexEditor();
				_heView!.BeginHexIncrementalSearch();
				Pump(0);
				return HexEditorSnapshot();
			}
			case "heIncrementalQuery": {
				EnsureHexEditor();
				var box = GetHexSearchBox();
				box.Text = request["query"]?.GetValue<string>() ?? "";
				Pump(0);
				return HexEditorSnapshot();
			}
			case "heIncrementalCommit": {
				EnsureHexEditor();
				_heView!.CommitHexIncrementalSearch();
				Pump(0);
				return HexEditorSnapshot();
			}
			case "heIncrementalCancel": {
				EnsureHexEditor();
				_heView!.CancelHexIncrementalSearch();
				Pump(0);
				return HexEditorSnapshot();
			}
			case "heSnapshot":
				EnsureHexEditor();
				return HexEditorSnapshot();
			case "vbeReset": {
				ResetVbEdit();
				return VbEditSnapshot();
			}
			case "vbeSet": {
				EnsureVbEdit();
				var fields = request["fields"] as JsonObject;
				if (fields is null)
					throw new InvalidOperationException("fields required");
				foreach (var kv in fields) {
					var property = typeof(AppSettings).GetProperty(kv.Key, BindingFlags.Public | BindingFlags.Instance);
					if (property is null || !property.CanWrite)
						throw new InvalidOperationException("unknown AppSettings field " + kv.Key);
					var value = kv.Value is null ? null : JsonSerializer.Deserialize(kv.Value.ToJsonString(), property.PropertyType, JsonOptions);
					property.SetValue(_vbeVm!.Settings, value);
				}
				_vbeVm!.ApplySettings(_vbeVm.CreateSettingsSnapshot());
				Pump(0);
				return VbEditSnapshot();
			}
			case "vbeOpenMethod": {
				EnsureVbEdit();
				OpenVbEditMethod();
				return VbEditSnapshot();
			}
			case "vbeOpenAddClass": {
				EnsureVbEdit();
				OpenVbEditAddClass(request["namespace"]?.GetValue<string>() ?? "DnSpy.SampleLibrary");
				return VbEditSnapshot();
			}
			case "vbeSetCode": {
				EnsureVbEdit();
				if (_vbeEditWindow is not { IsVisible: true })
					OpenVbEditAddClass("DnSpy.SampleLibrary");
				_vbeEditWindow!.CodeText = request["text"]?.GetValue<string>() ?? "";
				Pump(0);
				return VbEditSnapshot();
			}
			case "vbeCompile": {
				EnsureVbEdit();
				if (_vbeEditWindow is not { IsVisible: true })
					OpenVbEditAddClass("DnSpy.SampleLibrary");
				_vbeLastCompileOk = WaitTask(_vbeEditWindow!.CompileAsync());
				Pump(0);
				return VbEditSnapshot();
			}
			case "vbeSnapshot":
				EnsureVbEdit();
				Pump(0);
				return VbEditSnapshot();
			default:
				if (op.StartsWith("dbg", StringComparison.Ordinal))
					return DebuggerTearHost.Handle(request);
				return new JsonObject { ["ok"] = false, ["error"] = "unknown op " + op };
		}
	}

	private static void ResetSaveResources()
	{
		_srVm?.Workspace.Dispose();
		_srOmitStatus = false;
		_srAssemblyB = null;
		_srDir = Path.Combine(Path.GetTempPath(), $"dnspy-tear-sr-{Environment.ProcessId}");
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

	private static void ResetSaveReloadParity(string mode)
	{
		_srVm?.Workspace.Dispose();
		_srOmitStatus = true;
		string safeMode = string.Concat(mode.Where(char.IsLetterOrDigit));
		if (safeMode.Length == 0) safeMode = "default";
		_srDir = Path.Combine(Path.GetTempPath(), $"dnspy-tear-sr-parity-{Environment.ProcessId}-" + safeMode);
		try { if (Directory.Exists(_srDir)) Directory.Delete(_srDir, true); } catch { }
		Directory.CreateDirectory(_srDir);
		string profile = Path.Combine(_srDir, "profile");
		Directory.CreateDirectory(profile);
		string pathA = Path.Combine(_srDir, "TearA.dll");
		string pathB = Path.Combine(_srDir, "TearB.dll");
		File.Copy(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, pathA, overwrite: true);
		File.Copy(typeof(DnSpy.SampleLibrary.TaskBoard).Assembly.Location, pathB, overwrite: true);
		_srSettings = new SettingsService(profile);
		_srDialogs = new HeadlessDialogService();
		_srVm = new MainWindowViewModel(_srSettings, _srDialogs, suppressStartupRestore: true);
		Wait(_srVm.OpenAssemblyAsync(pathA, showErrors: false));
		Wait(_srVm.OpenAssemblyAsync(pathB, showErrors: false));
		_srAssembly = _srVm.Workspace.FindByPath(pathA)!;
		_srAssemblyB = _srVm.Workspace.FindByPath(pathB)!;
		if (_srAssembly is null || _srAssemblyB is null)
			throw new InvalidOperationException("parity reset failed to load assemblies");
		Wait(_srVm.OpenEntityAsync(_srAssembly, _srAssembly.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true));
		Wait(_srVm.OpenEntityAsync(_srAssemblyB, _srAssemblyB.FindTypeNode("DnSpy.SampleLibrary.TaskBoard")!, DecompilerLanguage.CSharp, forceNewTab: true));
		_srLast = new JsonObject();
		_srDirtySeq = 0;
	}

	private static CodeDocumentViewModel? FindParityHexDoc(MainWindowViewModel vm, LoadedAssembly assembly) =>
		vm.AllDocuments.FirstOrDefault(d => d.Kind == CodeDocumentKind.Hex && ReferenceEquals(d.Assembly, assembly));

	private static CodeDocumentViewModel? FindParityIlDoc(MainWindowViewModel vm, LoadedAssembly assembly) =>
		vm.AllDocuments.FirstOrDefault(d => d.IsEditableIl && ReferenceEquals(d.Assembly, assembly));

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
		var secondAssembly = vm.Workspace.Assemblies.FirstOrDefault(a => !ReferenceEquals(a, assembly));
		var parityHex = assembly is null ? null : FindParityHexDoc(vm, assembly);
		var parityIl = assembly is null ? null : FindParityIlDoc(vm, assembly);
		var snapshot = new JsonObject
		{
			["ok"] = true,
			["assemblyCount"] = vm.Workspace.Assemblies.Count,
			["dirty"] = assembly?.IsDirty ?? false,
			["hasInMemory"] = assembly?.HasInMemoryEdits ?? false,
			["pathName"] = assembly?.Path is { Length: > 0 } p ? Path.GetFileName(p) : "",
			["types"] = assembly?.Module.Types.Count ?? 0,
			["resourceElements"] = elements,
			["prompts"] = _srDialogs!.SaveChangesCalls.Count,
			["lastPrompt"] = _srDialogs.SaveChangesCalls.Count > 0 ? _srDialogs.SaveChangesCalls[^1].Message : "",
			["docCount"] = vm.AllDocuments.Count(),
			["aDocCount"] = assembly is null ? 0 : vm.AllDocuments.Count(d => ReferenceEquals(d.Assembly, assembly)),
			["bDocCount"] = secondAssembly is null ? 0 : vm.AllDocuments.Count(d => ReferenceEquals(d.Assembly, secondAssembly)),
			["tabGroups"] = vm.TabGroups.Count,
			["hexOpen"] = parityHex is not null,
			["hexDirty"] = parityHex?.HexDocument?.IsDirty ?? false,
			["hexPathName"] = parityHex?.HexDocument?.Path is { Length: > 0 } hp ? Path.GetFileName(hp) : "",
			["ilOpen"] = parityIl is not null,
			["ilDirty"] = parityIl?.IsModified ?? false,
			["backupExists"] = assembly?.Path is { Length: > 0 } bp && File.Exists(bp + ".bak"),
			["last"] = _srLast.DeepClone(),
		};
		if (!_srOmitStatus)
			snapshot["status"] = vm.StatusMessage;
		return snapshot;
	}

	private static void RmReset()
	{
		ResetSaveResources();
		_rmLast = new JsonObject();
		_rmSavedHex = "";
		_rmSavedTextHasMutation = false;
		var settings = _srVm!.CreateSettingsSnapshot();
		settings.BamlDisassembleBaml = false;
		_srVm.ApplySettings(settings);
		var createBaml = new MetadataEditor().CreateResource(_srAssembly!, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "views/ui.baml",
			Data = RmBuildBaml("UiText"),
			Attributes = dnlib.DotNet.ManifestResourceAttributes.Public,
		});
		if (!createBaml.Success) throw new InvalidOperationException(createBaml.Error ?? "create ui baml failed");
		var add = new MetadataEditor().AddNewNetModuleToAssembly(_srAssembly!, "Extra.netmodule", Guid.NewGuid());
		if (!add.Success) throw new InvalidOperationException(add.Error ?? "add netmodule failed");
		var extra = _srAssembly!.AdditionalModules.Single();
		var createExtra = new MetadataEditor().CreateResource(_srAssembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "extra.resources",
			Elements = new List<ResourceElementOptions>
			{
				new() { Name = "Greeting", Type = ResourceElementType.String, StringValue = "tear-extra-1" },
			},
		}, extra);
		if (!createExtra.Success) throw new InvalidOperationException(createExtra.Error ?? "create extra resource failed");
		extra = _srAssembly.AdditionalModules.Single();
		var createExtraBaml = new MetadataEditor().CreateResource(_srAssembly, new ResourceOptions
		{
			Kind = MetadataResourceKind.Embedded,
			Name = "views/extra.baml",
			Data = RmBuildBaml("NetModuleText"),
			Attributes = dnlib.DotNet.ManifestResourceAttributes.Public,
		}, extra);
		if (!createExtraBaml.Success) throw new InvalidOperationException(createExtraBaml.Error ?? "create extra baml failed");
		_srAssembly.RefreshTree();
		Pump(0);
	}

	private static AssemblyTreeNode? RmFindResourceNode(LoadedAssembly assembly, string resourceName, string? moduleName)
	{
		foreach (var moduleNode in assembly.Tree.GetChildren().Where(n => n.Category == AssemblyNodeCategory.Module))
		{
			var moduleActual = (moduleNode.MetadataObject as dnlib.DotNet.ModuleDef)?.Name?.String;
			if (moduleName is not null && !string.Equals(moduleActual, moduleName, StringComparison.Ordinal))
				continue;
			var resources = moduleNode.GetChildren().FirstOrDefault(n => n.FullName == "Resources");
			var node = resources?.GetChildren().FirstOrDefault(n => string.Equals(n.Name, resourceName, StringComparison.Ordinal));
			if (node is not null)
				return node;
		}
		return null;
	}

	private static byte[] RmBmp(int w, int h, Func<int, int, (byte B, byte G, byte R)> pixel)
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
				var (b, g, r) = pixel(x, y);
				data[row + x * 3] = b; data[row + x * 3 + 1] = g; data[row + x * 3 + 2] = r;
			}
		}
		return data;
	}

	private static void RmFixedRecord(MemoryStream ms, byte type, Action<BinaryWriter>? payload = null)
	{
		ms.WriteByte(type);
		using var pms = new MemoryStream();
		using (var bw = new BinaryWriter(pms, System.Text.Encoding.UTF8, leaveOpen: true))
			payload?.Invoke(bw);
		ms.Write(pms.ToArray());
	}

	private static void RmSizedRecord(MemoryStream ms, byte type, Action<BinaryWriter> payload)
	{
		byte[] data;
		using (var pms = new MemoryStream())
		{
			using (var bw = new BinaryWriter(pms, System.Text.Encoding.UTF8, leaveOpen: true))
				payload(bw);
			data = pms.ToArray();
		}
		int encodedSizeSize = 1;
		for (int v = data.Length; (v & ~0x7F) != 0; v >>= 7) encodedSizeSize++;
		int size = data.Length + encodedSizeSize;
		int totalSizeSize = 1;
		for (int v = size; (v & ~0x7F) != 0; v >>= 7) totalSizeSize++;
		size = data.Length + totalSizeSize;
		ms.WriteByte(type);
		using var wms = new MemoryStream();
		using (var bw = new BinaryWriter(wms, System.Text.Encoding.UTF8, leaveOpen: true))
		{
			uint v = unchecked((uint)size);
			while (v >= 0x80) { bw.Write((byte)(v | 0x80)); v >>= 7; }
			bw.Write((byte)v);
		}
		ms.Write(wms.ToArray());
		ms.Write(data);
	}

	private static byte[] RmBuildBaml(string text)
	{
		const string presentationNs = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
		using var ms = new MemoryStream();
		using (var bw = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
		{
			bw.Write((uint)12);
			bw.Write(System.Text.Encoding.Unicode.GetBytes("MSBAML"));
			for (int i = 0; i < 3; i++) { bw.Write((ushort)0); bw.Write((ushort)0x60); }
		}
		RmFixedRecord(ms, 0x01, bw => { bw.Write(false); bw.Write((uint)0); bw.Write(false); });
		RmSizedRecord(ms, 0x1c, bw => { bw.Write((ushort)0); bw.Write("TearAssembly, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null"); });
		RmSizedRecord(ms, 0x1b, bw => { bw.Write(presentationNs); bw.Write("System.Windows.Controls"); bw.Write((ushort)0); });
		RmSizedRecord(ms, 0x1d, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write("System.Windows.Controls.TextBlock"); });
		RmSizedRecord(ms, 0x1f, bw => { bw.Write((ushort)0); bw.Write((ushort)0); bw.Write((byte)0); bw.Write("Text"); });
		RmSizedRecord(ms, 0x14, bw => { bw.Write(""); bw.Write(presentationNs); bw.Write((ushort)0); });
		RmFixedRecord(ms, 0x03, bw => { bw.Write((ushort)0); bw.Write((byte)0); });
		RmSizedRecord(ms, 0x05, bw => { bw.Write((ushort)0); bw.Write(text); });
		RmFixedRecord(ms, 0x1a);
		RmSizedRecord(ms, 0x10, bw => bw.Write("Element text"));
		RmFixedRecord(ms, 0x39);
		RmFixedRecord(ms, 0x04);
		RmFixedRecord(ms, 0x02);
		return ms.ToArray();
	}

	private static JsonObject RmSnapshot()
	{
		var vm = _srVm!;
		var assembly = vm.Workspace.Assemblies.FirstOrDefault();
		var elements = new JsonArray();
		var extraElements = new JsonArray();
		JsonObject? imageList = null;
		if (assembly is not null)
		{
			var read = MetadataEditor.ReadResourceElements(assembly, "tear.resources");
			if (read.Success)
			{
				foreach (var e in read.Elements)
				{
					elements.Add(new JsonObject { ["name"] = e.Name, ["type"] = e.Type.ToString(), ["typeName"] = e.TypeName ?? "" });
					if (ResourceOperations.IsImageListStreamerElement(e) && ImageListStreamerCodec.TryParse(e.Data ?? Array.Empty<byte>(), out var doc, out _) && doc is not null && doc.FrameCount >= 2)
					{
						var f0 = doc.Frames[0].Bgra;
						var f1 = doc.Frames[1].Bgra;
						int left = (8 * 16 + 3) * 4;
						int right = (8 * 16 + 12) * 4;
						imageList = new JsonObject
						{
							["frameCount"] = doc.FrameCount,
							["width"] = doc.ImageWidth,
							["height"] = doc.ImageHeight,
							["frame0"] = new JsonArray(f0[0], f0[1], f0[2], f0[3]),
							["frame1Left"] = new JsonArray(f1[left], f1[left + 1], f1[left + 2], f1[left + 3]),
							["frame1Right"] = new JsonArray(f1[right], f1[right + 1], f1[right + 2], f1[right + 3]),
						};
					}
				}
			}
			var extra = assembly.AdditionalModules.FirstOrDefault();
			if (extra is not null)
			{
				var extraRead = MetadataEditor.ReadResourceElements(assembly, "extra.resources", extra);
				if (extraRead.Success)
				{
					foreach (var e in extraRead.Elements)
					{
						var value = e.Type == ResourceElementType.String ? e.StringValue : e.Type == ResourceElementType.Int32 ? e.Value?.ToString() : "";
						extraElements.Add(new JsonObject { ["name"] = e.Name, ["type"] = e.Type.ToString(), ["value"] = value ?? "" });
					}
				}
			}
		}
		var doc2 = vm.ActiveDocument;
		var bamlDoc = doc2 is { Kind: CodeDocumentKind.Baml } ? doc2 : null;
		var outputWarnings = new JsonArray();
		var outputDump = new JsonArray();
		foreach (var entry in vm.Output.Entries)
		{
			if (outputDump.Count < 20)
				outputDump.Add(entry.Message);
			if (entry.Message.Contains("dup.bin", StringComparison.Ordinal) && entry.Message.Contains(Localization.T("Warning"), StringComparison.Ordinal))
				outputWarnings.Add(entry.Message);
		}
		return new JsonObject
		{
			["ok"] = true,
			["assemblyCount"] = vm.Workspace.Assemblies.Count,
			["dirty"] = assembly?.IsDirty ?? false,
			["resourceElements"] = elements,
			["extraElements"] = extraElements,
			["imageList"] = imageList,
			["bamlOpen"] = bamlDoc is not null,
			["bamlDisassemble"] = bamlDoc?.BamlDisassemble ?? false,
			["bamlLanguage"] = bamlDoc?.Highlighted.Language.ToString() ?? "",
			["bamlModified"] = bamlDoc?.IsModified ?? false,
			["bamlRawHex"] = bamlDoc?.BamlRawBytes is { } raw ? Convert.ToHexString(raw) : "",
			["bamlTextHasUi"] = bamlDoc?.Text.Contains("UiText", StringComparison.Ordinal) ?? false,
			["bamlTextHasExtra"] = bamlDoc?.Text.Contains("NetModuleText", StringComparison.Ordinal) ?? false,
			["savedHex"] = _rmSavedHex,
			["savedTextHasMutation"] = _rmSavedTextHasMutation,
			["outputDupWarnings"] = outputWarnings,
			["outputDump"] = outputDump,
			["status"] = vm.StatusMessage,
			["last"] = _rmLast.DeepClone(),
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

	private static void EnsureHexView()
	{
		if (_hexView is null || _hexViewWindow is null)
			throw new InvalidOperationException("hvReset first");
	}

	private static void ResetHexView(string? hex)
	{
		try { _hexViewWindow?.Close(); } catch { }
		_hexViewWindow = null;
		_hexView = null;
		_hvLastReplaced = false;
		_hvLastReplaceOffset = -1;
		_hvLastReplaceCount = 0;
		_hexCommands.Clear();
		_hexClipboard = "";
		Dispatcher.UIThread.RunJobs();
		byte[] data;
		if (!string.IsNullOrEmpty(hex))
			data = Convert.FromHexString(hex);
		else
		{
			data = new byte[96];
			for (int i = 0; i < data.Length; i++)
				data[i] = (byte)(i + 1);
		}
		_hexChordNow = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
		_hexView = new HexView { Width = 820, Height = 380, Bytes = data, BytesPerRow = 16, UtcNowProvider = () => _hexChordNow };
		_hexView.ClipboardWriter = text => { _hexClipboard = text; return Task.CompletedTask; };
		_hexView.ClipboardReader = () => Task.FromResult<string?>(_hexClipboard);
		_hexView.CommandExecutor = cmd => { _hexCommands.Add(cmd.ToString()); return true; };
		_hexViewWindow = new Window { Width = 840, Height = 420, Content = _hexView };
		_hexViewWindow.Show();
		Pump(0);
		_hexView.Focus();
		Pump(0);
	}

	private static JsonObject HexViewSnapshot()
	{
		var v = _hexView!;
		string valueFormat = v.ValueFormat.ToString();
		if (valueFormat == "Hex") valueFormat = "HexByte";
		else if (valueFormat == "Decimal") valueFormat = "DecimalByte";
		return new JsonObject {
			["ok"] = true,
			["bytes"] = Convert.ToHexString(v.Document?.Bytes ?? Array.Empty<byte>()),
			["caret"] = v.CaretOffset,
			["hasSelection"] = v.HasSelection,
			["selectionStart"] = v.HasSelection ? v.SelectionStartOffset : v.CaretOffset,
			["selectionEnd"] = v.HasSelection ? v.SelectionEndOffset : v.CaretOffset,
			["selectionLength"] = v.SelectionLength,
			["isFiltered"] = v.IsFiltered,
			["filterStart"] = v.FilterStartOffset,
			["filterEnd"] = v.FilterEndOffset,
			["relative"] = v.UseRelativePositions,
			["base"] = v.BasePosition,
			["valueFormat"] = valueFormat,
			["offsetFormat"] = v.OffsetFormat.ToString(),
			["bytesPerRow"] = v.BytesPerRow,
			["effectiveBytesPerRow"] = v.EffectiveBytesPerRow,
			["groupSize"] = v.GroupSize,
			["lowerCase"] = v.LowerCaseHex,
			["offsetLowerCase"] = v.OffsetLowerCaseHex,
			["colorization"] = v.EnableColorization,
			["showOffset"] = v.ShowOffset,
			["showValues"] = v.ShowValues,
			["showAscii"] = v.ShowAscii,
			["columnLines"] = v.ShowColumnLines,
			["encoding"] = v.EncodingCodePage,
			["dirty"] = v.IsDirty,
			["isWaitingForChord"] = v.IsWaitingForChord,
			["clipboard"] = _hexClipboard ?? "",
			["lastStatus"] = v.LastCommandStatus ?? "",
			["commands"] = new JsonArray(_hexCommands.Select(c => (JsonNode?)JsonValue.Create(c)).ToArray()),
			["searchKind"] = v.SearchDataKind.ToString(),
			["searchMatchCase"] = v.SearchMatchCase,
			["searchBigEndian"] = v.SearchBigEndian,
			["searchPatternBytes"] = v.SearchPatternByteCount,
			["searchMatchCount"] = v.SearchMatchCount,
			["activeSearchOffset"] = v.ActiveSearchOffset,
			["activeSearchMatchNumber"] = v.ActiveSearchMatchNumber,
			["searchMatchOffsets"] = new JsonArray(v.SearchMatchOffsets.Select(o => (JsonNode?)JsonValue.Create(o)).ToArray()),
			["lastSearchError"] = v.LastSearchError ?? "",
			["lastReplaced"] = _hvLastReplaced,
			["lastReplaceOffset"] = _hvLastReplaceOffset,
			["lastReplaceCount"] = _hvLastReplaceCount,
		};
	}

	private static void EnsureHexMeta()
	{
		if (_hexMetaModel is null || _hexMetaDoc is null)
			throw new InvalidOperationException("hmReset first");
	}

	private static JsonObject HexMetaSnapshot()
	{
		var doc = _hexMetaDoc!;
		var model = _hexMetaModel!;
		return new JsonObject {
			["ok"] = true,
			["table"] = model.TableName ?? "",
			["tables"] = new JsonArray(model.TableNames.Select(t => (JsonNode?)JsonValue.Create(t)).ToArray()),
			["rowCount"] = model.RowCount,
			["rowSize"] = model.RowSize,
			["canSort"] = model.CanSort,
			["dirty"] = doc.IsDirty,
			["bytes"] = Convert.ToHexString(doc.Bytes),
			["firstRowOffset"] = model.Rows.Count > 0 ? model.Rows[0].FileOffset : -1,
			["firstRowRid"] = model.Rows.Count > 0 ? model.Rows[0].Rid : 0,
			["firstRowToken"] = model.Rows.Count > 0 ? model.Rows[0].Token : 0,
			["firstRowHex"] = model.Rows.Count > 0 ? model.CopyRecordsHex(new[] { model.Rows[0] }) : "",
			["secondRowHex"] = model.Rows.Count > 1 ? model.CopyRecordsHex(new[] { model.Rows[1] }) : "",
			["thirdRowHex"] = model.Rows.Count > 2 ? model.CopyRecordsHex(new[] { model.Rows[2] }) : "",
			["clipboard"] = _hexClipboard ?? "",
		};
	}

	private static void ResetHexEditor()
	{
		try { _heWindow?.Close(); } catch { }
		_heWindow = null;
		_heView = null;
		_heDoc = null;
		_heVm?.Workspace.Dispose();
		_heVm = null;
		Dispatcher.UIThread.RunJobs();
		string profile = Path.Combine(Path.GetTempPath(), $"dnspy-tear-he-{Environment.ProcessId}");
		try { if (Directory.Exists(profile)) Directory.Delete(profile, true); } catch { }
		Directory.CreateDirectory(profile);
		_heDialogs = new HeadlessDialogService();
		_heSavePath = Path.Combine(profile, "selection.bin");
		var settings = new SettingsService(profile);
		settings.Load();
		_heVm = new MainWindowViewModel(settings, _heDialogs, suppressStartupRestore: true);
		string sample = Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll");
		WaitTask(_heVm.OpenAssemblyAsync(sample, showErrors: false));
		var assembly = _heVm.Workspace.Assemblies.First();
		var doc = WaitTask(_heVm.OpenHexAsync(assembly, offset: 0));
		_heDoc = doc ?? throw new InvalidOperationException("could not open hex document");
		var mainWindow = new MainWindow { DataContext = _heVm, Width = 1000, Height = 640 };
		_heWindow = mainWindow;
		mainWindow.Show();
		Pump(0);
		_heView = mainWindow.GetVisualDescendants().OfType<CodeDocumentView>().FirstOrDefault(v => ReferenceEquals(v.DataContext, _heDoc))
			?? throw new InvalidOperationException("hex CodeDocumentView was not created");
		Pump(0);
	}

	private static void EnsureHexEditor()
	{
		if (_heView is null || _heDoc is null || _heWindow is null || _heVm is null || _heDialogs is null)
			throw new InvalidOperationException("heReset first");
	}

	private static HexView GetHexView() =>
		_heView!.GetVisualDescendants().OfType<HexView>().First();

	private static TextBox GetHexSearchBox() =>
		_heView!.GetVisualDescendants().OfType<TextBox>().First(t => t.Name == "HexSearchBox");

	private static JsonObject HexEditorSnapshot()
	{
		var hex = GetHexView();
		return new JsonObject {
			["ok"] = true,
			["selectionBytes"] = _heDoc!.HexSelectionBytes is null ? "" : Convert.ToHexString(_heDoc.HexSelectionBytes),
			["selectionStart"] = _heDoc.HexSelectionStart,
			["selectionEnd"] = _heDoc.HexSelectionEnd,
			["hexSelectionStart"] = hex.HasSelection ? hex.SelectionStartOffset : hex.CaretOffset,
			["hexSelectionEnd"] = hex.HasSelection ? hex.SelectionEndOffset : hex.CaretOffset,
			["hasSelection"] = hex.HasSelection,
			["incremental"] = _heView!.IsHexIncrementalSearchActive,
			["matches"] = hex.SearchMatchCount,
			["activeSearchOffset"] = hex.ActiveSearchOffset,
			["caret"] = hex.CaretOffset,
			["searchStatus"] = _heVm!.HexSearchStatus,
		};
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

	private static string SettingsProfileId(JsonObject request) =>
		request["profile"]?.GetValue<string>() ?? "";

	private static SettingsService RequireSettings(JsonObject request)
	{
		var profileId = SettingsProfileId(request);
		if (profileId.Length > 0) {
			if (_namedSettings.TryGetValue(profileId, out var named))
				return named;
			throw new InvalidOperationException("settingsReset first");
		}
		return _settings ?? throw new InvalidOperationException("settingsReset first");
	}

	private static JsonObject SettingsSnapshot(AppSettings s)
	{
		var profiles = new JsonArray();
		foreach (var p in s.BackgroundImageProfiles) {
			profiles.Add(new JsonObject {
				["id"] = p.Id,
				["enabled"] = p.IsEnabled,
				["stretch"] = p.Stretch,
				["direction"] = p.StretchDirection,
				["placement"] = p.ImagePlacement,
				["opacity"] = p.Opacity,
				["zoom"] = p.Zoom,
				["random"] = p.IsRandom,
				["images"] = new JsonArray(p.Images.Select(i => (JsonNode?)JsonValue.Create(i)).ToArray()),
			});
		}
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
			["hexBytesPerRow"] = s.HexBytesPerRow,
			["hexBytesPerRowIndex"] = s.HexBytesPerRowIndex,
			["hexValueFormat"] = s.HexValueFormat,
			["hexOffsetFormat"] = s.HexOffsetFormat,
			["hexValueFormatIndex"] = s.HexValueFormatIndex,
			["hexOffsetFormatIndex"] = s.HexOffsetFormatIndex,
			["hexColorization"] = s.HexEnableColorization,
			["hexColumnLines"] = s.HexShowColumnLines,
			["hexEncoding"] = s.HexEncodingCodePage,
			["hexGroupSize"] = s.HexGroupSize,
			["backgroundApplyHex"] = s.BackgroundImageApplyToHexEditor,
			["backgroundApplyHexViewer"] = s.BackgroundImageApplyToHexViewer,
			["showAllThemes"] = s.ShowAllThemes,
			["uiFontFamily"] = s.UiFontFamily,
			["uiFontSize"] = s.UiFontSize,
			["useMemoryMappedIO"] = s.UseMemoryMappedIO,
			["outputTabSize"] = s.OutputTabSize,
			["outputZoom"] = s.OutputZoom,
			["replVbZoom"] = s.ReplVbZoom,
			["replShowZoomControl"] = s.ReplShowZoomControl,
			["disassemblerShowCode"] = s.DisassemblerShowCode,
			["disassemblerOpenNewTab"] = s.DisassemblerOpenNewTab,
			["disassemblerMasmUppercaseMnemonics"] = s.DisassemblerMasmSettings.UppercaseMnemonics,
			["codeEditorHorizontalScrollBarVisibility"] = s.CodeEditorHorizontalScrollBarVisibility,
			["codeEditorVerticalScrollBarVisibility"] = s.CodeEditorVerticalScrollBarVisibility,
			["codeEditorVbHorizontalScrollBarVisibility"] = s.CodeEditorVbHorizontalScrollBarVisibility,
			["codeEditorVbVerticalScrollBarVisibility"] = s.CodeEditorVbVerticalScrollBarVisibility,
			["textViewerHorizontalScrollBarVisibility"] = s.TextViewerHorizontalScrollBarVisibility,
			["textViewerVerticalScrollBarVisibility"] = s.TextViewerVerticalScrollBarVisibility,
			["outputHorizontalScrollBar"] = s.OutputHorizontalScrollBar,
			["outputVerticalScrollBar"] = s.OutputVerticalScrollBar,
			["replHorizontalScrollBar"] = s.ReplHorizontalScrollBar,
			["replVerticalScrollBar"] = s.ReplVerticalScrollBar,
			["backgroundProfiles"] = profiles,
		};
	}

	private static JsonObject ThemeSnapshot()
	{
		var current = ThemeManager.Current;
		var visible = new JsonArray();
		foreach (var t in ThemeManager.VisibleThemes)
			visible.Add(t.Kind.ToString());
		return new JsonObject {
			["ok"] = true,
			["themeId"] = ThemeManager.CurrentThemeId,
			["configuredThemeId"] = ThemeManager.ConfiguredThemeId,
			["kind"] = current.Kind.ToString(),
			["isHighContrast"] = current.IsHighContrast,
			["osHighContrast"] = ThemeManager.IsHighContrast,
			["systemHighContrast"] = ThemeManager.SystemHighContrastOverride,
			["showAllThemes"] = ThemeManager.ShowAllThemes,
			["visibleThemes"] = visible,
			["highContrastExists"] = ThemeManager.All.Any(t => t.Kind == ThemeKind.HighContrast && t.IsHighContrast),
			["windowBackground"] = current.WindowBackground.ToString(),
			["textPrimary"] = current.TextPrimary.ToString(),
		};
	}

	private static JsonObject CultureSnapshot()
	{
		var codes = new JsonArray();
		foreach (var option in CultureService.AvailableCultures)
			codes.Add(option.Code);
		return new JsonObject {
			["ok"] = true,
			["currentCode"] = CultureService.CurrentCode,
			["resolvedCode"] = CultureService.ResolvedCatalogCode,
			["menuEdit"] = CultureService.GetString("Menu_Edit"),
			["availableCodes"] = codes,
			["cultureName"] = CultureService.CurrentCulture.Name,
		};
	}

	private static JsonObject BackgroundSnapshot()
	{
		var targets = new JsonObject();
		foreach (var target in Enum.GetValues<BackgroundImageTarget>())
			targets[target.ToString()] = BackgroundImageService.CurrentImagePath(target);
		return new JsonObject {
			["ok"] = true,
			["targets"] = targets,
			["hexEditorMainEnabled"] = BackgroundImageService.IsEnabledFor(BackgroundImageTarget.HexEditor, debuggerMemory: false),
			["hexEditorMemoryEnabled"] = BackgroundImageService.IsEnabledFor(BackgroundImageTarget.HexEditor, debuggerMemory: true),
		};
	}

	private static void EnsureTearImages()
	{
		if (_tearImageDir is not null && File.Exists(_tearRedPng) && File.Exists(_tearBluePng))
			return;
		_tearImageDir = Path.Combine(Path.GetTempPath(), "dnspy-tear-images-" + Environment.ProcessId);
		Directory.CreateDirectory(_tearImageDir);
		const string redPng = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAIUlEQVR4nGP8z0AaYCJRPcOoBmIAE1GqkMCoBmIAyaEEAEAuAR9UPEsJAAAAAElFTkSuQmCC";
		const string bluePng = "iVBORw0KGgoAAAANSUhEUgAAABAAAAAQCAIAAACQkWg2AAAAI0lEQVR4nGNkYPjPQApgIkk1w6gG4gATkergYFQDMYDkUAIAPjABH26QQDYAAAAASUVORK5CYII=";
		_tearRedPng = Path.Combine(_tearImageDir, "red.png");
		_tearBluePng = Path.Combine(_tearImageDir, "blue.png");
		File.WriteAllBytes(_tearRedPng, Convert.FromBase64String(redPng));
		File.WriteAllBytes(_tearBluePng, Convert.FromBase64String(bluePng));
		_tearImageFolder = Path.Combine(_tearImageDir, "folder");
		Directory.CreateDirectory(_tearImageFolder);
		File.Copy(_tearRedPng, Path.Combine(_tearImageFolder, "a.png"), true);
		File.Copy(_tearBluePng, Path.Combine(_tearImageFolder, "b.png"), true);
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

	private static void CloseVbEditWindow()
	{
		try { if (_vbeEditWindow is not null) _vbeEditWindow.CloseWindow(); } catch { }
		_vbeEditWindow = null;
		Pump(0);
	}

	private static void ResetVbEdit()
	{
		CloseVbEditWindow();
		try { _vbeWindow?.Close(); } catch { }
		try { _vbeVm?.Workspace.Dispose(); } catch { }
		_vbeWindow = null;
		_vbeVm = null;
		_vbeAssembly = null;
		_vbeLastCompiledType = null;
		_vbeLastCompileOk = false;
		_vbeCounter = 0;
		_vbeProfile ??= Path.Combine(Path.GetTempPath(), $"dnspy-tear-vbedit-{Environment.ProcessId}");
		try { if (Directory.Exists(_vbeProfile)) Directory.Delete(_vbeProfile, true); } catch { }
		Directory.CreateDirectory(_vbeProfile);
		var settings = new SettingsService(_vbeProfile);
		settings.Load();
		_vbeVm = new MainWindowViewModel(settings, new HeadlessDialogService(), suppressStartupRestore: true);
		_vbeVm.ApplyTheme(ThemeKind.Dark);
		_vbeWindow = new MainWindow { DataContext = _vbeVm, Width = 1360, Height = 860 };
		_vbeWindow.Show();
		WaitTask(_vbeVm.OpenAssemblyAsync(Path.Combine(AppContext.BaseDirectory, "DnSpy.SampleLibrary.dll"), showErrors: false));
		_vbeAssembly = _vbeVm.Workspace.Assemblies.Single();
		Pump(0);
		OpenVbEditMethod();
	}

	private static void EnsureVbEdit()
	{
		if (_vbeVm is null || _vbeWindow is null || _vbeAssembly is null)
			throw new InvalidOperationException("vbeReset first");
	}

	private static void OpenVbEditMethod()
	{
		EnsureVbEdit();
		CloseVbEditWindow();
		var owner = _vbeWindow ?? throw new InvalidOperationException("VB edit owner window missing");
		var typeNode = _vbeAssembly!.FindTypeNode("DnSpy.SampleLibrary.WorkItem")
			?? throw new InvalidOperationException("WorkItem type not found");
		var memberNode = typeNode.GetChildren().FirstOrDefault(n => n.Kind == AssemblyNodeKind.Method && n.Name == "IsOverdue")
			?? throw new InvalidOperationException("IsOverdue method not found");
		_vbeEditWindow = new EditCodeWindow(_vbeVm!, _vbeAssembly, typeNode.Token, memberNode.Token, language: DecompilerLanguage.VisualBasic);
		_vbeLastCompiledType = "DnSpy.SampleLibrary.WorkItem";
		_vbeLastCompileOk = false;
		_vbeEditWindow.Show(owner);
		WaitTask(_vbeEditWindow.InitializationTask);
		WaitTask(_vbeEditWindow.ViewModel.WaitForAutoCompileAsync(15000));
		Pump(0);
	}

	private static void OpenVbEditAddClass(string ns)
	{
		EnsureVbEdit();
		CloseVbEditWindow();
		var owner = _vbeWindow ?? throw new InvalidOperationException("VB edit owner window missing");
		var name = "TearVbEditProbe" + (++_vbeCounter);
		_vbeEditWindow = new EditCodeWindow(_vbeVm!, _vbeAssembly!, ns, name, DecompilerLanguage.VisualBasic);
		_vbeLastCompiledType = string.IsNullOrEmpty(ns) ? name : ns + "." + name;
		_vbeLastCompileOk = false;
		_vbeEditWindow.Show(owner);
		WaitTask(_vbeEditWindow.InitializationTask);
		WaitTask(_vbeEditWindow.ViewModel.WaitForAutoCompileAsync(15000));
		Pump(0);
	}

	private static JsonObject VbOptionsJson(VisualBasicCompileOptions? options)
	{
		options ??= VisualBasicCompileOptions.Default;
		return new JsonObject {
			["preprocessorSymbols"] = options.PreprocessorSymbols,
			["optimize"] = options.Optimize,
			["optionExplicit"] = options.OptionExplicit,
			["optionInfer"] = options.OptionInfer,
			["optionStrict"] = options.OptionStrict,
			["optionCompareBinary"] = options.OptionCompareBinary,
			["embedVbCoreRuntime"] = options.EmbedVbCoreRuntime,
		};
	}

	private static JsonObject VbEditSnapshot()
	{
		JsonObject? editor = null;
		var windowOpen = _vbeEditWindow is { IsVisible: true };
		if (windowOpen && _vbeEditWindow is not null) {
			var win = _vbeEditWindow;
			var evm = win.ViewModel;
			var view = win.GetVisualDescendants().OfType<EditableCodeView>().FirstOrDefault();
			var documentNames = new JsonArray();
			foreach (var doc in evm.Documents)
				documentNames.Add(doc.Name);
			var diagnostics = new JsonArray();
			foreach (var diag in evm.AllDiagnostics)
				diagnostics.Add(new JsonObject { ["id"] = diag.Id, ["severity"] = diag.Severity, ["isError"] = diag.IsError });
			editor = new JsonObject {
				["title"] = win.Title,
				["badge"] = win.GetVisualDescendants().OfType<TextBlock>().FirstOrDefault(t => t.Name == "LanguageBadge")?.Text,
				["isVisualBasic"] = evm.IsVisualBasic,
				["code"] = win.CodeText,
				["mainText"] = evm.Documents.FirstOrDefault(d => d.IsMain)?.Text ?? evm.CodeText,
				["contextText"] = evm.Documents.FirstOrDefault(d => d.IsGenerated)?.Text ?? "",
				["documentNames"] = documentNames,
				["contextPresent"] = evm.HasContextDocument,
				["targetLine"] = evm.TargetLine,
				["editorFontFamily"] = evm.EditorFontFamily,
				["editorFontSize"] = evm.EditorFontSize,
				["showLineNumbers"] = evm.ShowLineNumbers,
				["wordWrap"] = evm.WordWrap,
				["tabSize"] = evm.TabSize,
				["indentationSize"] = evm.IndentationSize,
				["showSpaces"] = evm.ShowSpaces,
				["braceMatching"] = evm.BraceMatching,
				["controlShowLineNumbers"] = view?.ShowLineNumbers,
				["controlTabSize"] = view?.TabSize,
				["controlShowSpaces"] = view?.ShowSpaces,
				["controlWordWrap"] = view?.WordWrap,
				["options"] = VbOptionsJson(evm.VisualBasicCompileOptions),
				["diagnostics"] = diagnostics,
			};
		}
		var settingsOptions = _vbeVm?.CreateVisualBasicCompileOptions();
		return new JsonObject {
			["ok"] = true,
			["windowOpen"] = windowOpen,
			["settingsOptions"] = VbOptionsJson(settingsOptions),
			["editor"] = editor,
			["lastCompileOk"] = _vbeLastCompileOk,
			["compiledType"] = _vbeLastCompiledType,
			["typeExists"] = _vbeLastCompiledType is not null && _vbeAssembly?.FindTypeNode(_vbeLastCompiledType) is not null,
		};
	}

	private static void EnsureEditorUi()
	{
		if (_editorUiVm is null || _editorUiWindow is null)
			throw new InvalidOperationException("editorUiReset first");
	}

	private static JsonObject EditorUiSnapshot()
	{
		var vm = _editorUiVm!;
		var window = _editorUiWindow!;
		var output = vm.Output;
		var outputView = window.GetVisualDescendants().OfType<OutputPanelView>().FirstOrDefault();
		var controls = new JsonArray();
		if (outputView is not null) {
			foreach (var c in outputView.GetVisualDescendants().OfType<OutputMessageText>()) {
				controls.Add(new JsonObject {
					["text"] = c.Text ?? "",
					["referenceWord"] = c.ReferenceWord ?? "",
					["relatedKeyword"] = c.RelatedKeyword ?? "",
					["highlightRanges"] = c.HighlightRangeCount,
					["detectedUrls"] = c.DetectedUrlCount,
					["showBlockStructure"] = c.ShowBlockStructure,
					["blockStructureLineKind"] = c.BlockStructureLineKind,
					["indentationSize"] = c.IndentationSize,
					["wordWrapVisualGlyphs"] = c.WordWrapVisualGlyphs,
					["compressed"] = c.Compressed,
				});
			}
		}
		var repl = vm.CSharpRepl;
		var replView = window.GetVisualDescendants().OfType<ReplEditorView>().FirstOrDefault();
		if (replView is null)
			replView = window.GetLogicalDescendants().OfType<ReplEditorView>().FirstOrDefault();
		if (replView is null && _editorUiReplWindow is not null)
			replView = _editorUiReplWindow.GetVisualDescendants().OfType<ReplEditorView>().FirstOrDefault()
				?? _editorUiReplWindow.GetLogicalDescendants().OfType<ReplEditorView>().FirstOrDefault();
		if (replView is null && window.FindControl<ReplPanelView>("ReplPanelHost") is { } replPanel)
			replView = replPanel.Editor;
		return new JsonObject {
			["ok"] = true,
			["output"] = new JsonObject {
				["highlightReferences"] = output.HighlightReferences,
				["highlightRelatedKeywords"] = output.HighlightRelatedKeywords,
				["braceMatching"] = output.BraceMatching,
				["displayUrlsAsHyperlinks"] = output.DisplayUrlsAsHyperlinks,
				["showBlockStructure"] = output.ShowBlockStructure,
				["blockStructureLineKind"] = output.BlockStructureLineKind,
				["indentationSize"] = output.IndentationSize,
				["wordWrap"] = output.WordWrap,
				["wordWrapVisualGlyphs"] = output.WordWrapVisualGlyphs,
				["forceClearTypeIfNeeded"] = output.ForceClearTypeIfNeeded,
				["cutOrCopyBlankLineIfNoSelection"] = output.CutOrCopyBlankLineIfNoSelection,
				["currentEntryMessage"] = output.CurrentEntryMessage,
				["forceClearTypeMode"] = outputView is null ? "" : TextOptions.GetTextRenderingMode(outputView).ToString(),
				["controls"] = controls,
			},
			["repl"] = new JsonObject {
				["forceClearTypeIfNeeded"] = repl.ReplForceClearTypeIfNeeded,
				["cutOrCopyBlankLineIfNoSelection"] = repl.ReplCutOrCopyBlankLineIfNoSelection,
				["wordWrapVisualGlyphs"] = repl.ReplWordWrapVisualGlyphs,
				["forceClearTypeMode"] = replView is null ? "" : TextOptions.GetTextRenderingMode(replView).ToString(),
				["hasView"] = replView is not null,
			},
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
				["size"] = group.Size,
				["items"] = new JsonArray(group.Items.Select(i => (JsonNode?)JsonValue.Create(i.Id)).ToArray()),
			});
		}
		var orientations = new JsonObject();
		var sideSizes = new JsonObject();
		foreach (var side in new[] { ToolWindowSide.Left, ToolWindowSide.Right, ToolWindowSide.Top, ToolWindowSide.Bottom }) {
			orientations[side.ToString()] = vm.GetToolWindowSideOrientation(side).ToString();
			sideSizes[side.ToString()] = vm.GetToolWindowSideSize(side);
		}
		return new JsonObject {
			["ok"] = true,
			["items"] = items,
			["groups"] = groups,
			["orientations"] = orientations,
			["sideSizes"] = sideSizes,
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

	private static void EnsureSearch()
	{
		if (_searchVm is null || _searchWindow is null)
			throw new InvalidOperationException("searchReset first");
	}

	private static void WaitSearchIdle()
	{
		var sw = Stopwatch.StartNew();
		while (sw.ElapsedMilliseconds < 15000) {
			Dispatcher.UIThread.RunJobs();
			AvaloniaHeadlessPlatform.ForceRenderTimerTick(1);
			Dispatcher.UIThread.RunJobs();
			if (!_searchVm!.Search.IsSearching) {
				// Let posted workspace/selection restart callbacks enqueue before deciding it is idle.
				Dispatcher.UIThread.RunJobs();
				if (!_searchVm.Search.IsSearching)
					return;
			}
			Thread.Sleep(2);
		}
		throw new TimeoutException("search did not settle");
	}

	private static JsonObject SearchSnapshot()
	{
		var vm = _searchVm!;
		var search = vm.Search;
		var selected = vm.Explorer.SelectedNode is { IsPlaceholder: false } n ? n.Node : null;
		var selectedType = selected;
		while (selectedType is not null && selectedType.Kind != AssemblyNodeKind.Type)
			selectedType = selectedType.Parent;
		var sample = vm.Workspace.Assemblies.FirstOrDefault(a => a.ModuleName.Contains("SampleLibrary", StringComparison.OrdinalIgnoreCase));
		var core = vm.Workspace.Assemblies.FirstOrDefault(a => a.ModuleName.Contains("DnSpy.Core", StringComparison.OrdinalIgnoreCase));
		return new JsonObject {
			["ok"] = true,
			["query"] = search.Query,
			["kindIndex"] = search.KindIndex,
			["scopeIndex"] = search.ScopeIndex,
			["isSearching"] = search.IsSearching,
			["hasSearched"] = search.HasSearched,
			["resultCount"] = search.ResultCount,
			["groupCount"] = search.Groups.Count,
			["status"] = search.Status,
			["assemblyCount"] = vm.Workspace.Assemblies.Count,
			["sampleLoaded"] = sample is not null,
			["sampleHasTaskBoard"] = sample?.Module.GetTypes().Any(t => t.Name == "TaskBoard") == true,
			["coreLoaded"] = core is not null,
			["selectedTypeName"] = selectedType?.Name,
		};
	}

	private static void Close()
	{
		try { if (_vbeEditWindow is not null) _vbeEditWindow.CloseWindow(); } catch { }
		try { _vbeWindow?.Close(); } catch { }
		try { _vbeVm?.Workspace.Dispose(); } catch { }
		_vbeEditWindow = null;
		_vbeWindow = null;
		_vbeVm = null;
		_vbeAssembly = null;
		try { _searchWindow?.Close(); } catch { }
		try { _searchVm?.Workspace.Dispose(); } catch { }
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
		try { _hexViewWindow?.Close(); } catch { }
		_hexViewWindow = null;
		_hexView = null;
		try { _hexMetaDoc?.Dispose(); } catch { }
		_hexMetaDoc = null;
		_hexMetaModel = null;
		try { _heWindow?.Close(); } catch { }
		_heWindow = null;
		_heView = null;
		_heDoc = null;
		try { _heVm?.Workspace.Dispose(); } catch { }
		_heVm = null;
		_heDialogs = null;
		Dispatcher.UIThread.RunJobs();
	}
}
