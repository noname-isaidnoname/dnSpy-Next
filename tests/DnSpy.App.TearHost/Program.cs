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
				_window.MouseDown(p, MouseButton.Left, RawInputModifiers.None);
				_window.MouseUp(p, MouseButton.Left, RawInputModifiers.None);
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
			default:
				return new JsonObject { ["ok"] = false, ["error"] = "unknown op " + op };
		}
	}

	private static void EnsureOpen()
	{
		if (_window is null || _code is null)
			throw new InvalidOperationException("open first");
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
		return origin + _code.GetPointForPosition(line, column);
	}

	private static Point GlyphPointFor(int line)
	{
		var origin = _code!.TranslatePoint(new Point(0, 0), _window!) ?? new Point(0, 0);
		return origin + _code.GetGlyphMarginPoint(line);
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
		Dispatcher.UIThread.RunJobs();
	}
}
