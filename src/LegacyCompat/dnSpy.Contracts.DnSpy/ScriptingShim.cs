// GPLv3-compatible classic dnSpy Scripting contract shim (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.Threading;
using dnSpy.Contracts.App;
using dnSpy.Contracts.Text;

namespace dnSpy.Contracts.Scripting
{
    public interface IOutputWritable
    {
        void WriteTo(IOutputWriter output);
    }

    public interface IOutputWriter
    {
        void Write(string text, object color);
        void Write(string text, TextColor color);
    }

    public static class UIUtils
    {
        public static T UI<T>(System.Windows.Threading.Dispatcher dispatcher, Func<T> func) => func();
        public static void UI(System.Windows.Threading.Dispatcher dispatcher, Action action) => action();
        public static IEnumerable<T> UIIter<T>(System.Windows.Threading.Dispatcher dispatcher, Func<IEnumerable<T>> func) => func();
    }
}

namespace dnSpy.Contracts.Scripting.Roslyn
{
    public enum MemberDisplayFormat { Hidden, SingleLine, SeparateLines }

    public interface ICachedWriter
    {
        void Flush();
    }

    public interface IPrintOptions
    {
        bool AutoColorizeObjects { get; set; }
        bool EscapeNonPrintableCharacters { get; set; }
        int MaximumOutputLength { get; set; }
        string Ellipsis { get; set; }
        MemberDisplayFormat MemberDisplayFormat { get; set; }
        int NumberRadix { get; set; }
    }

    public interface ITextPrinter
    {
        IPrintOptions PrintOptions { get; }
        void Print(string text);
        void Print(string text, params object[] args);
        void Print(string text, TextColor color);
        void Print(string text, TextColor color, params object[] args);
        void Print(object value, string? format = null);
        void Print(object value, string? format, params object[] args);
        void Print(object value, TextColor color);
        void Print(Exception ex, TextColor color = TextColor.Error);
        void PrintLine(string text);
        void PrintLine(string text, params object[] args);
        void PrintLine(string text, TextColor color);
        void PrintLine(string text, TextColor color, params object[] args);
        void PrintLine(object value, string? format = null);
        void PrintLine(object value, string? format, params object[] args);
        void PrintLine(object value, TextColor color);
        void PrintLine(Exception ex, TextColor color = TextColor.Error);
        void PrintError(string text);
        void PrintError(string text, params object[] args);
        void PrintLineError(string text);
        void PrintLineError(string text, params object[] args);
    }

    public interface IScriptGlobals : ITextPrinter
    {
        event EventHandler? ScriptResetting;
        IScriptGlobals Instance { get; }
        CancellationToken Token { get; }
        System.Windows.Threading.Dispatcher UIDispatcher { get; }
        ICachedWriter CreateWriter();
        void Break();
        void Show(Exception ex, string? msg = null, System.Windows.Window? ownerWindow = null);
        MsgBoxButton Show(string message, MsgBoxButton buttons, System.Windows.Window? ownerWindow = null);
        MsgBoxButton ShowOC(string message, System.Windows.Window? ownerWindow = null);
        MsgBoxButton ShowOKCancel(string message, System.Windows.Window? ownerWindow = null);
        MsgBoxButton ShowYN(string message, System.Windows.Window? ownerWindow = null);
        MsgBoxButton ShowYNC(string message, System.Windows.Window? ownerWindow = null);
        MsgBoxButton ShowYesNo(string message, System.Windows.Window? ownerWindow = null);
        MsgBoxButton ShowYesNoCancel(string message, System.Windows.Window? ownerWindow = null);
        T Ask<T>(string labelMessage, string? defaultText = null, string? title = null, Func<string, T>? converter = null, Func<string, string?>? verifier = null, System.Windows.Window? ownerWindow = null);
        T Resolve<T>() where T : class;
        T? TryResolve<T>() where T : class;
        T UI<T>(Func<T> func);
        void UI(Action action);
    }
}
