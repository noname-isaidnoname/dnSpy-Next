using System.Collections;
using System.ComponentModel;
using System.Globalization;
using System.Reflection;
using System.Text;
using DnSpy.Extensions;
using Microsoft.CodeAnalysis.Scripting.Hosting;

namespace DnSpy.Extension.Scripting;

public enum MemberDisplayFormat
{
    SingleLine,
    SeparateLines,
    Hidden,
}

/// <summary>Print options mirroring baseline dnSpy IPrintOptions.</summary>
public sealed class ScriptPrintOptions
{
    private string _ellipsis = "...";
    private bool _escapeNonPrintable = true;
    private int _maximumOutputLength = 10000;
    private MemberDisplayFormat _memberDisplayFormat = MemberDisplayFormat.SingleLine;
    private int _numberRadix = 10;
    private bool _autoColorizeObjects = true;

    public string Ellipsis { get => _ellipsis; set => _ellipsis = value ?? "..."; }
    public bool EscapeNonPrintableCharacters { get => _escapeNonPrintable; set => _escapeNonPrintable = value; }
    public int MaximumOutputLength { get => _maximumOutputLength; set => _maximumOutputLength = Math.Max(100, value); }
    public MemberDisplayFormat MemberDisplayFormat { get => _memberDisplayFormat; set => _memberDisplayFormat = value; }
    public int NumberRadix { get => _numberRadix; set => _numberRadix = Math.Clamp(value, 2, 36); }
    public bool AutoColorizeObjects { get => _autoColorizeObjects; set => _autoColorizeObjects = value; }

    /// <summary>Baseline property alias (AutoColorizeObjects).</summary>
    public bool AutoColorize { get => _autoColorizeObjects; set => _autoColorizeObjects = value; }

    public ScriptPrintOptions Clone() => new()
    {
        Ellipsis = Ellipsis,
        EscapeNonPrintableCharacters = EscapeNonPrintableCharacters,
        MaximumOutputLength = MaximumOutputLength,
        MemberDisplayFormat = MemberDisplayFormat,
        NumberRadix = NumberRadix,
        AutoColorizeObjects = AutoColorizeObjects,
    };

    public Microsoft.CodeAnalysis.Scripting.Hosting.PrintOptions ToRoslynOptions() => new()
    {
        Ellipsis = Ellipsis,
        EscapeNonPrintableCharacters = EscapeNonPrintableCharacters,
        MaximumOutputLength = MaximumOutputLength,
        MemberDisplayFormat = (Microsoft.CodeAnalysis.Scripting.Hosting.MemberDisplayFormat)MemberDisplayFormat,
        NumberRadix = NumberRadix,
    };
}

/// <summary>Optional interface implemented by script objects to emit colored output.</summary>
public interface IScriptOutputWritable
{
    void WriteTo(ScriptOutputWriter writer);
}

public sealed class ScriptOutputWriter
{
    private readonly Action<string, ScriptColorKind> _write;

    public ScriptOutputWriter(Action<string, ScriptColorKind> write) => _write = write;
    public ScriptPrintOptions PrintOptions { get; } = new();
    public void Write(string? text, ScriptColorKind color = ScriptColorKind.Text) { if (text is not null) _write(text, color); }
    public void WriteLine(string? text = null, ScriptColorKind color = ScriptColorKind.Text) => Write((text ?? "") + "\n", color);
}

/// <summary>Cached output writer returned by ScriptGlobals.CreateWriter().</summary>
public sealed class CachedScriptWriter : IDisposable
{
    private readonly List<ScriptTextRun> _runs = new();
    private readonly Action<IReadOnlyList<ScriptTextRun>> _flush;

    internal CachedScriptWriter(ScriptGlobals owner, Action<IReadOnlyList<ScriptTextRun>> flush)
    {
        PrintOptions = owner.PrintOptions.Clone();
        Owner = owner;
        _flush = flush;
    }

    internal ScriptGlobals Owner { get; }
    public ScriptPrintOptions PrintOptions { get; }

    public void Print(string? text, ScriptColorKind color = ScriptColorKind.Text) => _runs.Add(new ScriptTextRun(text ?? "", color));
    public void PrintLine(string? text = null, ScriptColorKind color = ScriptColorKind.Text) => Print((text ?? "") + "\n", color);
    public void Print(object? value, ScriptColorKind color = ScriptColorKind.Text) => Print(Owner.FormatValue(value, PrintOptions), color);
    public void PrintLine(object? value, ScriptColorKind color = ScriptColorKind.Text) { Print(value, color); PrintLine("", color); }
    public void Print(Exception ex, ScriptColorKind color = ScriptColorKind.Error) => Print(Owner.FormatException(ex), color);
    public void PrintLine(Exception ex, ScriptColorKind color = ScriptColorKind.Error) => PrintLine(Owner.FormatException(ex), color);
    public void Write(string? text, ScriptColorKind color = ScriptColorKind.Text) => Print(text, color);
    public void Write(string? text, object? color) => Print(text, ToColor(color));
    public void WriteLine(string? text = null) => PrintLine(text);
    public void WriteLine(string? text, object? color) => PrintLine(text, ToColor(color));
    public void Flush() { if (_runs.Count > 0) { _flush(_runs.ToArray()); _runs.Clear(); } }
    public void Dispose() => Flush();

    internal static ScriptColorKind ToColor(object? color) =>
        color is ScriptColorKind kind ? kind :
        color is string s && Enum.TryParse<ScriptColorKind>(s, true, out var parsed) ? parsed :
        ScriptColorKind.Text;
}

/// <summary>
/// Globals passed to every script submission. Mirrors baseline dnSpy ScriptGlobals: printing with
/// color runs, print options, cancel token, UI dispatch, service resolution, dialogs and Break().
/// </summary>
public sealed class ScriptGlobals
{
    private readonly Action<string, ScriptColorKind, bool> _emit;
    private readonly Func<CancellationToken> _token;
    private readonly IExtensionHost? _host;

    internal ScriptGlobals(IExtensionHost? host, Action<string, ScriptColorKind, bool> emit, Func<CancellationToken> token)
    {
        _host = host;
        _emit = emit;
        _token = token;
    }

    public ScriptPrintOptions PrintOptions { get; } = new();
    public CancellationToken Token => _token();
    internal Func<object?, ScriptPrintOptions, string>? ValueFormatter { get; set; }
    internal Func<Exception, string>? ExceptionFormatter { get; set; }
    public event EventHandler? ScriptResetting;

    internal void RaiseScriptResetting() => ScriptResetting?.Invoke(this, EventArgs.Empty);

    public void PrintError(string? text) => Print(text, ScriptColorKind.Error);
    public void PrintError(string fmt, params object[] args) => Print(string.Format(CultureInfo.InvariantCulture, fmt, args), ScriptColorKind.Error);
    public void PrintLineError(string? text) => PrintLine(text, ScriptColorKind.Error);
    public void PrintLineError(string fmt, params object[] args) => PrintLine(string.Format(CultureInfo.InvariantCulture, fmt, args), ScriptColorKind.Error);

    public void Print(string? text) => Print(text, ScriptColorKind.Text);
    public void Print(string? text, ScriptColorKind color) => Emit(text, color, false);
    public void Print(string? text, object? color) => Print(text, CachedScriptWriter.ToColor(color));
    public void Print(ScriptColorKind color, string? text) => Print(text, color);
    public void Print(object? color, string? text) => Print(text, CachedScriptWriter.ToColor(color));
    public void Print(string fmt, params object[] args) => Print(string.Format(CultureInfo.InvariantCulture, fmt, args));
    public void Print(ScriptColorKind color, string fmt, params object[] args) => Print(string.Format(CultureInfo.InvariantCulture, fmt, args), color);
    public void Print(object? color, string fmt, params object[] args) => Print(string.Format(CultureInfo.InvariantCulture, fmt, args), CachedScriptWriter.ToColor(color));

    public void PrintLine() => PrintLine((string?)null);
    public void PrintLine(string? text) => PrintLine(text, ScriptColorKind.Text);
    public void PrintLine(string? text, ScriptColorKind color)
    {
        Emit(text, color, false);
        Emit("\n", color, false);
    }
    public void PrintLine(string? text, object? color) => PrintLine(text, CachedScriptWriter.ToColor(color));
    public void PrintLine(ScriptColorKind color, string? text) => PrintLine(text, color);
    public void PrintLine(object? color, string? text) => PrintLine(text, CachedScriptWriter.ToColor(color));
    public void PrintLine(string fmt, params object[] args) => PrintLine(string.Format(CultureInfo.InvariantCulture, fmt, args));
    public void PrintLine(ScriptColorKind color, string fmt, params object[] args) => PrintLine(string.Format(CultureInfo.InvariantCulture, fmt, args), color);
    public void PrintLine(object? color, string fmt, params object[] args) => PrintLine(string.Format(CultureInfo.InvariantCulture, fmt, args), CachedScriptWriter.ToColor(color));

    public void Print(object? value) => PrintValue(value, ScriptColorKind.Text, newline: false);
    public void Print(object? value, ScriptColorKind color) => PrintValue(value, color, newline: false);
    public void Print(object? value, object? color) => PrintValue(value, CachedScriptWriter.ToColor(color), newline: false);
    public void Print(ScriptColorKind color, object? value) => PrintValue(value, color, newline: false);

    public void PrintLine(object? value) => PrintValue(value, ScriptColorKind.Text, newline: true);
    public void PrintLine(object? value, ScriptColorKind color) => PrintValue(value, color, newline: true);
    public void PrintLine(object? value, object? color) => PrintValue(value, CachedScriptWriter.ToColor(color), newline: true);
    public void PrintLine(ScriptColorKind color, object? value) => PrintValue(value, color, newline: true);

    public void Print(Exception ex) => Print(ex, ScriptColorKind.Error);
    public void Print(Exception ex, ScriptColorKind color) => Emit(FormatException(ex), color, true);
    public void Print(Exception ex, object? color) => Print(ex, CachedScriptWriter.ToColor(color ?? ScriptColorKind.Error));
    public void PrintLine(Exception ex) => PrintLine(ex, ScriptColorKind.Error);
    public void PrintLine(Exception ex, ScriptColorKind color)
    {
        Emit(FormatException(ex), color, true);
        Emit("\n", color, true);
    }
    public void PrintLine(Exception ex, object? color) => PrintLine(ex, CachedScriptWriter.ToColor(color ?? ScriptColorKind.Error));

    public void Write(string? text, ScriptColorKind color = ScriptColorKind.Text) => Emit(text, color, false);
    public void Write(string? text, object? color) => Emit(text, CachedScriptWriter.ToColor(color), false);
    public void Write(Exception ex, ScriptColorKind color = ScriptColorKind.Error) => Emit(FormatException(ex), color, true);
    public void WriteLine() => Emit("\n", ScriptColorKind.Text, false);
    public void WriteLine(string? text) => PrintLine(text);
    public void WriteList(IEnumerable<ScriptTextRun> runs)
    {
        foreach (var run in runs)
            Emit(run.Text, run.Color, false);
    }

    public CachedScriptWriter CreateWriter() => new(this, runs =>
    {
        foreach (var run in runs)
            Emit(run.Text, run.Color, false);
    });

    public void UI(Action action)
    {
        if (_host is not null) _host.RunOnUIThread(action);
        else action();
    }

    public T UI<T>(Func<T> func) => _host is not null ? _host.RunOnUIThread(func) : func();

    public Action<Action> UIDispatcher => UI;

    public void Break() => System.Diagnostics.Debugger.Break();

    public T Resolve<T>() where T : class =>
        TryResolve<T>() ?? throw new InvalidOperationException($"Service '{typeof(T).FullName}' was not found.");

    public T? TryResolve<T>() where T : class => _host?.GetService<T>();

    public string? Show(string message, string title = "dnSpy Next")
    {
        _host?.ShowMessageAsync(message, title).GetAwaiter().GetResult();
        return null;
    }

    public bool ShowOKCancel(string message, string title = "dnSpy Next") =>
        _host?.ShowConfirmAsync(message, title).GetAwaiter().GetResult() == true;

    public bool ShowOC(string message, string title = "dnSpy Next") => ShowOKCancel(message, title);
    public bool ShowYesNo(string message, string title = "dnSpy Next") => ShowOKCancel(message, title);
    public bool ShowYN(string message, string title = "dnSpy Next") => ShowYesNo(message, title);
    public bool ShowYesNoCancel(string message, string title = "dnSpy Next") => ShowOKCancel(message, title);
    public bool ShowYNC(string message, string title = "dnSpy Next") => ShowYesNoCancel(message, title);

    public string? ShowInput(string title, string prompt, string? defaultValue = null) =>
        _host?.ShowInputAsync(title, prompt, defaultValue).GetAwaiter().GetResult();

    public T? Ask<T>(string labelMessage, string? defaultText = null, string? title = null, Func<string, T>? converter = null, Func<string, string>? verifier = null)
    {
        var input = ShowInput(title ?? "dnSpy Next", labelMessage, defaultText);
        if (input is null)
            return default;
        if (verifier is not null && !string.IsNullOrEmpty(verifier(input)))
            return default;
        if (converter is not null)
        {
            try { return converter(input); }
            catch { return default; }
        }
        try
        {
            var target = Nullable.GetUnderlyingType(typeof(T)) ?? typeof(T);
            if (target == typeof(string))
                return (T)(object)input;
            return (T?)Convert.ChangeType(input, target, CultureInfo.InvariantCulture);
        }
        catch
        {
            return default;
        }
    }

    public void Show(Exception exception, string? msg = null, string? title = null) =>
        Show((msg is null ? "" : msg + "\n\n") + FormatException(exception), title ?? "Error");

    private void PrintValue(object? value, ScriptColorKind color, bool newline)
    {
        if (PrintOptions.AutoColorizeObjects && value is IScriptOutputWritable writable)
        {
            var writer = new ScriptOutputWriter((text, runColor) => Emit(text, runColor, false)) { };
            writer.PrintOptions.CopyFrom(PrintOptions);
            writable.WriteTo(writer);
            if (newline) Emit("\n", color, false);
            return;
        }
        Emit(FormatValue(value, PrintOptions), color, false);
        if (newline) Emit("\n", color, false);
    }

    private void Emit(string? text, ScriptColorKind color, bool isError)
    {
        if (string.IsNullOrEmpty(text))
            return;
        _emit(text!, color, isError);
    }

    internal string FormatValue(object? value, ScriptPrintOptions options)
    {
        if (value is null)
            return "null";
        try
        {
            if (ValueFormatter is not null)
                return ValueFormatter(value, options);
        }
        catch
        {
            // fall through to simple formatter
        }
        return FormatSimpleValue(value, options);
    }

    internal string FormatException(Exception ex)
    {
        try
        {
            if (ExceptionFormatter is not null)
                return ExceptionFormatter(ex);
        }
        catch
        {
            // fall through
        }
        return ex.ToString();
    }

    private static string FormatSimpleValue(object? value, ScriptPrintOptions options)
    {
        if (value is null) return "null";
        if (value is string s) return "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
        if (value is char c) return $"'{c}'";
        if (value is bool b) return b ? "true" : "false";
        if (value is IFormattable f && options.NumberRadix != 10 && IsIntegral(value))
            return Convert.ToString(Convert.ToInt64(value, CultureInfo.InvariantCulture), options.NumberRadix);
        if (value is IEnumerable enumerable)
        {
            var parts = new List<string>();
            int count = 0;
            try
            {
                foreach (var item in enumerable)
                {
                    if (count++ >= 100) { parts.Add("..."); break; }
                    parts.Add(FormatSimpleValue(item, options));
                }
                if (count > 0 || value is not string)
                    return "[" + string.Join(", ", parts) + "]";
            }
            catch { }
        }
        var text = value.ToString() ?? "";
        if (options.MaximumOutputLength > 0 && text.Length > options.MaximumOutputLength)
            text = text[..options.MaximumOutputLength] + options.Ellipsis;
        return text;
    }

    private static bool IsIntegral(object value) =>
        value is byte or sbyte or short or ushort or int or uint or long or ulong;

    private static void CopyFrom(ScriptPrintOptions target, ScriptPrintOptions source)
    {
        target.Ellipsis = source.Ellipsis;
        target.EscapeNonPrintableCharacters = source.EscapeNonPrintableCharacters;
        target.MaximumOutputLength = source.MaximumOutputLength;
        target.MemberDisplayFormat = source.MemberDisplayFormat;
        target.NumberRadix = source.NumberRadix;
        target.AutoColorizeObjects = source.AutoColorizeObjects;
    }
}

internal static class ScriptPrintOptionsExtensions
{
    public static void CopyFrom(this ScriptPrintOptions target, ScriptPrintOptions source)
    {
        target.Ellipsis = source.Ellipsis;
        target.EscapeNonPrintableCharacters = source.EscapeNonPrintableCharacters;
        target.MaximumOutputLength = source.MaximumOutputLength;
        target.MemberDisplayFormat = source.MemberDisplayFormat;
        target.NumberRadix = source.NumberRadix;
        target.AutoColorizeObjects = source.AutoColorizeObjects;
    }
}
