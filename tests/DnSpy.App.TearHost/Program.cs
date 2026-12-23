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
			["localTypes"] = new JsonArray(vm.Locals.Select(l => (JsonNode?)JsonValue.Create(l.Model.TypeText)).ToArray()),
			["issues"] = new JsonArray(vm.CurrentValidationIssues.Select(i => (JsonNode?)JsonValue.Create(i.IsError + ": " + i.Message)).ToArray()),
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
		_window = null;
		_code = null;
		_document = null;
		_ilVm = null;
		_ilAssembly = null;
		_ilWorkspace?.Dispose();
		_ilWorkspace = null;
		_ilCachedPath = null;
		Dispatcher.UIThread.RunJobs();
	}
}
