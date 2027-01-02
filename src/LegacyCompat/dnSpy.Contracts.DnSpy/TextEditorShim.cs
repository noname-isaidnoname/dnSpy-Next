// GPLv3-compatible classic dnSpy Text.Editor contract shim (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com).
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using dnSpy.Contracts.Command;
using dnSpy.Contracts.Controls;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Menus;
using dnSpy.Contracts.Metadata;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.Text.Classification;
using dnSpy.Contracts.Text.Operations;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Classification;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Text.Formatting;
using Microsoft.VisualStudio.Text.Operations;
using Microsoft.VisualStudio.Text.Tagging;
using Microsoft.VisualStudio.Utilities;

namespace dnSpy.Contracts.Text.Editor
{
    public abstract class GlyphTextMarkerLocationInfo { }

    public sealed class DotNetMethodBodyGlyphTextMarkerLocationInfo : GlyphTextMarkerLocationInfo
    {
        public ModuleId Module { get; }
        public uint Token { get; }
        public uint ILOffset { get; }
        public DotNetMethodBodyGlyphTextMarkerLocationInfo(ModuleId module, uint token, uint ilOffset)
        {
            Module = module; Token = token; ILOffset = ilOffset;
        }
        public DotNetMethodBodyGlyphTextMarkerLocationInfo(ModuleId module, int token, uint ilOffset)
            : this(module, (uint)token, ilOffset) { }
    }

    public sealed class DotNetTokenGlyphTextMarkerLocationInfo : GlyphTextMarkerLocationInfo
    {
        public ModuleId Module { get; }
        public uint Token { get; }
        public DotNetTokenGlyphTextMarkerLocationInfo(ModuleId module, uint token)
        {
            Module = module; Token = token;
        }
        public DotNetTokenGlyphTextMarkerLocationInfo(ModuleId module, int token)
            : this(module, (uint)token) { }
    }

    public interface IGlyphTextMarkerService
    {
        void SetDotNetSpanMap(ITextView textView, IDotNetSpanMap? map);
        IGlyphTextMethodMarker AddMarker(ModuleTokenId tokenId, uint ilOffset, ImageReference? glyphImage, string? markerTypeName, string? selectedMarkerTypeName, IClassificationType? classificationType, int zIndex, object? tag = null, IGlyphTextMarkerHandler? handler = null, Func<ITextView, bool>? textViewFilter = null);
        IGlyphTextMarker AddMarker(GlyphTextMarkerLocationInfo location, ImageReference? glyphImage, string? markerTypeName, string? selectedMarkerTypeName, IClassificationType? classificationType, int zIndex, object? tag = null, IGlyphTextMarkerHandler? handler = null, Func<ITextView, bool>? textViewFilter = null);
        void Remove(IGlyphTextMarker marker);
        void Remove(IEnumerable<IGlyphTextMarker> markers);
        GlyphTextMarkerAndSpan[] GetMarkers(ITextView textView, SnapshotSpan span);
    }

    public readonly struct GlyphTextMarkerAndSpan
    {
        public IGlyphTextMarker Marker { get; }
        public SnapshotSpan Span { get; }
        public GlyphTextMarkerAndSpan(IGlyphTextMarker marker, SnapshotSpan span)
        {
            if (span.Snapshot is null)
                throw new ArgumentException();
            Marker = marker ?? throw new ArgumentNullException(nameof(marker));
            Span = span;
        }
    }

    public interface IGlyphTextMarker
    {
        ImageReference? GlyphImageReference { get; }
        string? MarkerTypeName { get; }
        string? SelectedMarkerTypeName { get; }
        IClassificationType? ClassificationType { get; }
        int ZIndex { get; }
        object? Tag { get; }
    }

    public interface IGlyphTextMethodMarker : IGlyphTextMarker
    {
        ModuleTokenId Method { get; }
        uint ILOffset { get; }
    }

    public interface IGlyphTextDotNetTokenMarker : IGlyphTextMarker
    {
        ModuleId Module { get; }
        uint Token { get; }
    }

    public interface IDotNetSpanMap
    {
        Span? ToSpan(ModuleId module, uint token, uint ilOffset);
        Span? ToSpan(ModuleId module, uint token);
    }

    public interface IGlyphTextMarkerTag : ITag
    {
        string MarkerTypeName { get; }
        string? SelectedMarkerTypeName { get; }
        int ZIndex { get; }
    }

    public interface IGlyphTextMarkerHandler
    {
        IGlyphTextMarkerHandlerMouseProcessor? MouseProcessor { get; }
        IEnumerable<GuidObject> GetContextMenuObjects(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Point marginRelativePoint);
        GlyphTextMarkerToolTip? GetToolTipContent(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker);
        System.Windows.FrameworkElement? GetPopupContent(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker);
    }

    public sealed class GlyphTextMarkerToolTip
    {
        public object Content { get; }
        public object? Style { get; }
        public GlyphTextMarkerToolTip(string content, object? style = null)
        {
            Content = content;
            Style = style;
        }
        public GlyphTextMarkerToolTip(object content, object? style = null)
        {
            Content = content;
            Style = style;
        }
    }

    public interface IGlyphTextMarkerSpanProvider
    {
        SnapshotSpan GetSpan(IGlyphTextMarker marker);
    }

    public interface IGlyphTextMarkerHandlerContext
    {
        IWpfTextViewMargin Margin { get; }
        IWpfTextViewHost Host { get; }
        IWpfTextView TextView { get; }
        IWpfTextViewLine Line { get; }
        IGlyphTextMarkerSpanProvider SpanProvider { get; }
    }

    public interface IGlyphTextMarkerHandlerMouseProcessor
    {
        void OnMouseDown(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseUp(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseLeftButtonDown(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseLeftButtonUp(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseRightButtonDown(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseRightButtonUp(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseMove(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseEventArgs e);
    }

    public class GlyphTextMarkerMouseProcessorBase : IGlyphTextMarkerHandlerMouseProcessor
    {
        public GlyphTextMarkerMouseProcessorBase() { }
        public virtual void OnMouseDown(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e) { }
        public virtual void OnMouseUp(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e) { }
        public virtual void OnMouseLeftButtonDown(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e) { }
        public virtual void OnMouseLeftButtonUp(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e) { }
        public virtual void OnMouseRightButtonDown(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e) { }
        public virtual void OnMouseRightButtonUp(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseButtonEventArgs e) { }
        public virtual void OnMouseMove(IGlyphTextMarkerHandlerContext context, IGlyphTextMarker marker, System.Windows.Input.MouseEventArgs e) { }
    }

    public interface IGlyphTextMarkerMouseProcessorContext
    {
        IWpfTextViewMargin Margin { get; }
        IWpfTextViewHost Host { get; }
        IWpfTextView TextView { get; }
        IWpfTextViewLine Line { get; }
        IGlyphTextMarkerSpanProvider SpanProvider { get; }
        IGlyphTextMarker[] Markers { get; }
    }

    public interface IGlyphTextMarkerMouseProcessor
    {
        void OnMouseDown(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseUp(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseLeftButtonDown(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseLeftButtonUp(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseRightButtonDown(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseRightButtonUp(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseButtonEventArgs e);
        void OnMouseMove(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseEventArgs e);
        void OnMouseEnter(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseEventArgs e);
        void OnMouseLeave(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Input.MouseEventArgs e);
        IEnumerable<GuidObject> GetContextMenuObjects(IGlyphTextMarkerMouseProcessorContext context, System.Windows.Point point);
    }

    public interface IGlyphTextMarkerMouseProcessorProvider
    {
        IGlyphTextMarkerMouseProcessor? GetAssociatedMouseProcessor(IWpfTextViewHost textViewHost, IWpfTextViewMargin margin);
    }

    public interface ICodeEditor : IUIObjectProvider2, IDisposable
    {
        ITextBuffer TextBuffer { get; }
        IDsWpfTextView TextView { get; }
        IDsWpfTextViewHost TextViewHost { get; }
    }

    public static class TextViewExtensions
    {
        public static void EnsureCaretVisible(this ITextView textView, bool center = false)
        {
            if (textView is null)
                throw new ArgumentNullException(nameof(textView));
            textView.Caret.EnsureVisible();
        }
    }

    public interface IReplCommandInput
    {
        string Input { get; }
        void AddClassification(int start, int length, IClassificationType classificationType);
    }

    public interface IReplCommandHandler
    {
        bool IsCommand(string input);
        void ExecuteCommand(string input);
        Task OnCommandUpdatedAsync(IReplCommandInput input, CancellationToken cancellationToken);
        void OnNewCommand();
    }

    public interface IReplEditorProvider
    {
        IReplEditor? Create(ReplEditorOptions options);
    }

    public class TextViewCreatorOptions
    {
        public Guid? MenuGuid { get; set; }
        public Func<GuidObjectsProviderArgs, IEnumerable<GuidObject>>? CreateGuidObjects { get; set; }
        public bool EnableUndoHistory { get; set; } = true;
        public TextViewCreatorOptions() { }
        public TextViewCreatorOptions Clone() => CopyTo(new TextViewCreatorOptions());
        public TextViewCreatorOptions CopyTo(TextViewCreatorOptions other)
        {
            if (other is null)
                throw new ArgumentNullException(nameof(other));
            other.MenuGuid = MenuGuid;
            other.CreateGuidObjects = CreateGuidObjects;
            other.EnableUndoHistory = EnableUndoHistory;
            return other;
        }
    }

    public class CommonTextEditorOptions : TextViewCreatorOptions
    {
        public IContentType? ContentType { get; set; }
        public string? ContentTypeString { get; set; }
        public CommonTextEditorOptions() { }
        public new CommonTextEditorOptions Clone() => CopyTo(new CommonTextEditorOptions());
        public CommonTextEditorOptions CopyTo(CommonTextEditorOptions other)
        {
            base.CopyTo(other);
            other.ContentType = ContentType;
            other.ContentTypeString = ContentTypeString;
            return other;
        }
    }

    public class ReplEditorOptions : CommonTextEditorOptions
    {
        public static readonly string DEFAULT_PRIMARY_PROMPT_TEXT = "> ";
        public static readonly string DEFAULT_SECONDARY_PROMPT_TEXT = ". ";
        private string? _primaryPrompt;
        private string? _secondaryPrompt;
        public string PrimaryPrompt
        {
            get => _primaryPrompt ?? DEFAULT_PRIMARY_PROMPT_TEXT;
            set => _primaryPrompt = value;
        }
        public string SecondaryPrompt
        {
            get => _secondaryPrompt ?? DEFAULT_SECONDARY_PROMPT_TEXT;
            set => _secondaryPrompt = value;
        }
        public HashSet<string> Roles { get; }
        public ReplEditorOptions() => Roles = new HashSet<string>(StringComparer.InvariantCultureIgnoreCase);
        public new ReplEditorOptions Clone() => CopyTo(new ReplEditorOptions());
        public ReplEditorOptions CopyTo(ReplEditorOptions other)
        {
            base.CopyTo(other);
            other.PrimaryPrompt = PrimaryPrompt;
            other.SecondaryPrompt = SecondaryPrompt;
            other.Roles.Clear();
            foreach (var r in Roles)
                other.Roles.Add(r);
            return other;
        }
    }

    public interface IReplEditor : ICommandTargetCollectionProvider, IUIObjectProvider2, IDisposable
    {
        bool CanClearScreen { get; }
        void ClearScreen();
        bool CanSaveText { get; }
        void SaveText(string filenameNoExtension, string fileExtension, string filesFilter);
        bool CanSaveCode { get; }
        void SaveCode(string filenameNoExtension, string fileExtension, string filesFilter);
        bool CanCopyCode { get; }
        void CopyCode();
        bool CanSelectPreviousCommand { get; }
        void SelectPreviousCommand();
        bool CanSelectNextCommand { get; }
        void SelectNextCommand();
        string GetCode();
        void OutputPrint(string? text, object color, bool startOnNewLine = false);
        void OutputPrint(string? text, TextColor color, bool startOnNewLine = false);
        void OutputPrintLine(string? text, object color, bool startOnNewLine = false);
        void OutputPrintLine(string? text, TextColor color, bool startOnNewLine = false);
        void OutputPrint(IEnumerable<ColorAndText> text);
        IReplCommandHandler? CommandHandler { get; set; }
        void OnCommandExecuted();
        void Reset();
        IReplEditorOperations ReplEditorOperations { get; }
        IDsWpfTextView TextView { get; }
        IDsWpfTextViewHost TextViewHost { get; }
    }
}

namespace dnSpy.Contracts.Text.Editor.Operations
{
    public interface ITextViewUndoManager
    {
        IDsWpfTextView TextView { get; }
        ITextUndoHistory TextViewUndoHistory { get; }
        void ClearUndoHistory();
    }

    public interface ITextViewUndoManagerProvider
    {
        ITextViewUndoManager GetTextViewUndoManager(IDsWpfTextView textView);
        bool TryGetTextViewUndoManager(IDsWpfTextView textView, out ITextViewUndoManager? manager);
        void RemoveTextViewUndoManager(IDsWpfTextView textView);
    }
}

namespace dnSpy.Contracts.Text.Operations
{
    public interface IReplEditorOperations
    {
        dnSpy.Contracts.Text.Editor.IReplEditor ReplEditor { get; }
        bool CanCopyCode { get; }
        void CopyCode();
        bool Submit();
        bool InsertNewLineDontSubmit();
        void ClearInput();
        void ClearScreen();
        void Reset();
        void SelectPreviousCommand();
        void SelectNextCommand();
        bool CanSelectPreviousCommand { get; }
        bool CanSelectNextCommand { get; }
        void SelectSameTextPreviousCommand();
        void SelectSameTextNextCommand();
        void AddUserInput(string text, bool clearSearchText = true);
        void AddUserInput(Span span, string text, bool clearSearchText = true);
    }
}
