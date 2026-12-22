using DnSpy.Extensions;

namespace DnSpy.Extension.Scripting;

/// <summary>Static bridge exposing ScriptGlobals methods to Visual Basic script submissions.</summary>
public static class VbScriptGlobals
{
    internal static ScriptGlobals? Current { get; set; }

    public static ScriptPrintOptions PrintOptions => Current?.PrintOptions ?? new ScriptPrintOptions();
    public static CancellationToken Token => Current?.Token ?? CancellationToken.None;
    public static Action<Action> UIDispatcher => Current?.UIDispatcher ?? (action => action());

    public static void Print(string? text) => Current?.Print(text);
    public static void Print(string? text, ScriptColorKind color) => Current?.Print(text, color);
    public static void Print(string fmt, params object[] args) => Current?.Print(fmt, args);
    public static void Print(object? value) => Current?.Print(value);
    public static void Print(object? value, ScriptColorKind color) => Current?.Print(value, color);
    public static void Print(Exception ex) => Current?.Print(ex);
    public static void Print(Exception ex, ScriptColorKind color) => Current?.Print(ex, color);

    public static void PrintLine() => Current?.PrintLine();
    public static void PrintLine(string? text) => Current?.PrintLine(text);
    public static void PrintLine(string? text, ScriptColorKind color) => Current?.PrintLine(text, color);
    public static void PrintLine(string fmt, params object[] args) => Current?.PrintLine(fmt, args);
    public static void PrintLine(object? value) => Current?.PrintLine(value);
    public static void PrintLine(object? value, ScriptColorKind color) => Current?.PrintLine(value, color);
    public static void PrintLine(Exception ex) => Current?.PrintLine(ex);
    public static void PrintLine(Exception ex, ScriptColorKind color) => Current?.PrintLine(ex, color);

    public static void PrintError(string? text) => Current?.PrintError(text);
    public static void PrintError(string fmt, params object[] args) => Current?.PrintError(fmt, args);
    public static void PrintLineError(string? text) => Current?.PrintLineError(text);
    public static void PrintLineError(string fmt, params object[] args) => Current?.PrintLineError(fmt, args);

    public static CachedScriptWriter? CreateWriter() => Current?.CreateWriter();
    public static void UI(Action action) => Current?.UI(action);
    public static T UI<T>(Func<T> func) => Current is null ? func() : Current.UI(func);
    public static void Break() => Current?.Break();
    public static T Resolve<T>() where T : class => Current is null ? throw new InvalidOperationException($"Service '{typeof(T).FullName}' was not found.") : Current.Resolve<T>();
    public static T? TryResolve<T>() where T : class => Current?.TryResolve<T>();
    public static string? Show(string message, string title = "dnSpy Next") => Current?.Show(message, title);
    public static bool ShowOKCancel(string message, string title = "dnSpy Next") => Current?.ShowOKCancel(message, title) == true;
    public static bool ShowYesNo(string message, string title = "dnSpy Next") => Current?.ShowYesNo(message, title) == true;
    public static bool ShowYesNoCancel(string message, string title = "dnSpy Next") => Current?.ShowYesNoCancel(message, title) == true;
    public static string? ShowInput(string title, string prompt, string? defaultValue = null) => Current?.ShowInput(title, prompt, defaultValue);
    public static T? Ask<T>(string labelMessage, string? defaultText = null, string? title = null, Func<string, T>? converter = null, Func<string, string>? verifier = null) =>
        Current is null ? default : Current.Ask(labelMessage, defaultText, title, converter, verifier);
}
