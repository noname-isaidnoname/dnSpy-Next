// GPLv3-compatible expanded classic dnSpy contract surface (subset adapted from dnSpy,
// Copyright (C) 2014-2019 de4dot@gmail.com). The reflection-based host implements these services
// over the Avalonia rebuild; unsupported UI/XAML features are reported instead of silently ignored.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using dnSpy.Contracts.Documents;
using dnSpy.Contracts.Documents.Tabs;
using dnSpy.Contracts.Documents.Tabs.DocViewer;
using dnSpy.Contracts.Documents.TreeView;
using dnSpy.Contracts.Images;
using dnSpy.Contracts.Settings;
using dnSpy.Contracts.Text;
using dnSpy.Contracts.TreeView;

namespace dnSpy.Contracts.App
{
    public interface IAppStatusBar
    {
        void Open();
        void Show(string text);
        void Close();
    }

    public enum InfoBarIcon { Information, Warning, Error }

    public interface IInfoBarElement
    {
        string Message { get; }
        InfoBarIcon Icon { get; }
        void Close();
    }

    public interface IInfoBarInteractionContext
    {
        string InteractionText { get; }
        void CloseElement();
        void RemoveInteraction();
    }

    public readonly struct InfoBarInteraction
    {
        public string Text { get; }
        public Action<IInfoBarInteractionContext> Action { get; }
        public InfoBarInteraction(string text, Action<IInfoBarInteractionContext> action)
        {
            Text = text;
            Action = action;
        }
    }

    public interface IAppInfoBar
    {
        IInfoBarElement Show(string message, InfoBarIcon icon = InfoBarIcon.Information, params InfoBarInteraction[] interactions);
    }

    public interface IAppWindow
    {
        event EventHandler<CancelEventArgs>? MainWindowClosing;
        event EventHandler<EventArgs>? MainWindowClosed;
        Window MainWindow { get; }
        dnSpy.Contracts.Controls.IWpfCommands MainWindowCommands { get; }
        IAppStatusBar StatusBar { get; }
        IAppInfoBar InfoBar { get; }
        bool AppLoaded { get; }
        void AddTitleInfo(string info);
        void RemoveTitleInfo(string info);
        void RefreshToolBar();
        string AssemblyInformationalVersion { get; }
        IAppCommandLineArgs CommandLineArgs { get; }
    }
}

namespace dnSpy.Contracts.Controls
{
    public interface IUIObjectProvider
    {
        object? UIObject { get; }
        IInputElement? FocusedElement { get; }
        FrameworkElement? ZoomElement { get; }
    }

    public interface IUIObjectProvider2 : IUIObjectProvider
    {
        object? Tag { get; set; }
    }

    public interface IFocusable
    {
        IInputElement? FocusedElement { get; }
    }

    public static class ControlConstants
    {
        public static readonly Guid GUID_MAINWINDOW = new("6C6DF6A3-2681-4A17-B81C-7EF8ABAC845C");
        public static readonly Guid GUID_DOCUMENTVIEWER_UICONTEXT = new("38542BD9-D8E0-4281-8B71-6470F1342689");
        public static readonly Guid GUID_DOCUMENT_TREEVIEW = new("E0ABA20F-5CD7-4CFD-A9D4-F9F3C655DD4A");
        public static readonly Guid GUID_ANALYZER_TREEVIEW = new("6C62342D-8CBE-4EC4-9E05-828DDCCFE934");
        public static readonly Guid GUID_SEARCH_CONTROL = new("D2699C68-1A08-4522-9A2D-C5DF6002F5FC");
        public static readonly Guid GUID_OUTPUT_CONTROL = new("0DD9693D-DA25-40A0-A9AC-4393D5819969");
        public static readonly Guid GUID_SEARCH_LISTBOX = new("651FC97F-A9A7-4649-97AC-FC942168E6E2");
        public static readonly Guid GUID_DEBUGGER_CODEBREAKPOINTS_CONTROL = new("00EC8F82-086C-4305-A07D-CC43CB035905");
        public static readonly Guid GUID_DEBUGGER_CODEBREAKPOINTS_LISTVIEW = new("E178917C-199C-4A99-95F9-9724806E528F");
        public static readonly Guid GUID_DEBUGGER_MODULEBREAKPOINTS_CONTROL = new("D64862B4-6282-4579-BE84-41B1D629F980");
        public static readonly Guid GUID_DEBUGGER_MODULEBREAKPOINTS_LISTVIEW = new("DAB850F0-BA82-454E-9C00-2EF9C12CCF7F");
        public static readonly Guid GUID_DEBUGGER_CALLSTACK_CONTROL = new("D0EDBB27-8367-4806-BB03-03B6990A7D32");
        public static readonly Guid GUID_DEBUGGER_CALLSTACK_LISTVIEW = new("7E39E2DD-666C-4309-867E-9460D97361D2");
        public static readonly Guid GUID_DEBUGGER_EXCEPTIONS_CONTROL = new("FD139D3D-2C84-40C1-B088-11BD99840956");
        public static readonly Guid GUID_DEBUGGER_EXCEPTIONS_LISTVIEW = new("02BC921F-A601-456A-8C4F-84256C34A2A0");
        public static readonly Guid GUID_DEBUGGER_THREADS_CONTROL = new("19AB4CCD-65AB-46B1-9855-79BDABBCDFFB");
        public static readonly Guid GUID_DEBUGGER_THREADS_LISTVIEW = new("44EB5AF6-D9D3-44AD-ABB0-288C6F95EE29");
        public static readonly Guid GUID_DEBUGGER_MODULES_CONTROL = new("131B8A8D-771B-46DE-A8D4-20D4BBEBF2B1");
        public static readonly Guid GUID_DEBUGGER_MODULES_LISTVIEW = new("F91D9EA8-614D-4B36-AE27-B4EA541F6992");
        public static readonly Guid GUID_DEBUGGER_PROCESSES_CONTROL = new("418382F3-596E-485E-BF56-6FAF156EAA34");
        public static readonly Guid GUID_DEBUGGER_PROCESSES_LISTVIEW = new("A26EA8A2-64EE-4311-B365-789C26D86711");
        public static readonly Guid GUID_DEBUGGER_MEMORY_CONTROL = new("D638F6E0-EA1E-4E2C-9969-A14751C800D1");
        public static readonly Guid GUID_DEBUGGER_MEMORY_WPFHEXVIEWHOST = new("9A82A54B-B5FC-4EA4-B825-45DD32C1695D");
    }

    public interface IWpfCommands
    {
        Guid Guid { get; }
        void Add(ICommand command, ModifierKeys modifiers, Key key);
        void Add(RoutedCommand command, ICommand realCommand, ModifierKeys modifiers = ModifierKeys.None, Key key = Key.None);
        void Add(RoutedCommand command, ExecutedRoutedEventHandler exec, CanExecuteRoutedEventHandler canExec, ModifierKeys modifiers1 = ModifierKeys.None, Key key1 = Key.None, ModifierKeys modifiers2 = ModifierKeys.None, Key key2 = Key.None, ModifierKeys modifiers3 = ModifierKeys.None, Key key3 = Key.None);
    }

    public interface IWpfCommandService
    {
        void Add(Guid guid, UIElement elem);
        void Remove(Guid guid, UIElement elem);
        IWpfCommands GetCommands(Guid guid);
    }
}

namespace dnSpy.Contracts.Command
{
    public interface ICommandHolder
    {
        ICommand Command { get; }
    }
}

namespace dnSpy.Contracts.Menus
{
    using dnSpy.Contracts.Command;

    public abstract class MenuItemCommand : MenuItemBase, ICommandHolder
    {
        readonly ICommand realCommand;
        protected MenuItemCommand(ICommand realCommand) => this.realCommand = realCommand;
        public ICommand Command => realCommand;
        public override void Execute(IMenuItemContext context) => realCommand.Execute(context);
        public override bool IsEnabled(IMenuItemContext context) => realCommand.CanExecute(context);
    }

    public abstract class MenuItemCommand<TContext> : MenuItemBase<TContext>, ICommandHolder where TContext : class
    {
        readonly ICommand realCommand;
        protected MenuItemCommand(ICommand realCommand) => this.realCommand = realCommand;
        public ICommand Command => realCommand;
        public sealed override void Execute(TContext context) => realCommand.Execute(context);
        public override bool IsEnabled(TContext context) => realCommand.CanExecute(context);
    }
}

namespace dnSpy.Contracts.Documents
{
    public interface IDsDocument : IAnnotations
    {
        DsDocumentInfo? SerializedDocument => null;
        IDsDocumentNameKey Key => new FilenameKey(Filename ?? string.Empty);
        dnlib.DotNet.AssemblyDef? AssemblyDef => null;
        dnlib.DotNet.ModuleDef? ModuleDef => null;
        dnlib.PE.IPEImage? PEImage => (ModuleDef as dnlib.DotNet.ModuleDefMD)?.Metadata?.PEImage;
        string? Filename { get => null; set { } }
        bool IsAutoLoaded { get => false; set { } }
        TList<IDsDocument> Children => new TList<IDsDocument>();
        bool ChildrenLoaded => false;
    }

    public interface IDsDocument2 : IDsDocument
    {
        void OnAdded() { }
    }

    public interface IDsDotNetDocument : IDsDocument
    {
    }
}

namespace dnSpy.Contracts.Documents.TreeView
{
    public abstract class DsDocumentNode : DocumentTreeNodeData
    {
        public IDsDocument Document { get; }
        protected DsDocumentNode(IDsDocument? document) => Document = document ?? new LegacyDocumentInfo();
        public override NodePathName NodePathName => new(Guid, (Document.Filename ?? string.Empty).ToUpperInvariant());
        public override FilterType GetFilterType(IDocumentTreeNodeFilter filter) => filter.GetResult(Document).FilterType;
    }

    internal sealed class LegacyDocumentInfo : IDsDotNetDocument
    {
        public string? Filename { get; set; }
        public bool IsAutoLoaded { get; set; }
        public dnlib.DotNet.AssemblyDef? AssemblyDef { get; init; }
        public dnlib.DotNet.ModuleDef? ModuleDef { get; init; }
    }

    public interface IDocumentTreeView
    {
        IDsDocumentService DocumentService => throw new NotSupportedException();
        ITreeView TreeView { get; }
        IDotNetImageService DotNetImageService { get; }
        dnSpy.Contracts.Controls.IWpfCommands WpfCommands { get; }
        event EventHandler<NotifyDocumentTreeViewCollectionChangedEventArgs>? CollectionChanged { add { } remove { } }
        event EventHandler<EventArgs>? NodesTextChanged { add { } remove { } }
        event EventHandler<DocumentTreeNodeActivatedEventArgs>? NodeActivated;
        event EventHandler<TreeViewSelectionChangedEventArgs>? SelectionChanged;
        bool RaiseNodeActivated(DocumentTreeNodeData node);
        DsDocumentNode? FindNode(IDsDocument? document);
        DsDocumentNode CreateNode(DsDocumentNode? owner, IDsDocument document) => throw new NotSupportedException();
        void Remove(IEnumerable<DsDocumentNode> nodes) { }
        DocumentTreeNodeData? FindNode(object? @ref) => null;
        IDocumentTreeNodeGroups DocumentTreeNodeGroups => throw new NotSupportedException();
        void AddNode(DsDocumentNode documentNode, int index) { }
        void Dispose() { }
        NamespaceNode Create(string name) => throw new NotSupportedException();
        TypeNode Create(dnlib.DotNet.TypeDef type) => throw new NotSupportedException();
        TypeNode CreateNested(dnlib.DotNet.TypeDef type) => throw new NotSupportedException();
        MethodNode Create(dnlib.DotNet.MethodDef method) => throw new NotSupportedException();
        FieldNode Create(dnlib.DotNet.FieldDef field) => throw new NotSupportedException();
        PropertyNode Create(dnlib.DotNet.PropertyDef property) => throw new NotSupportedException();
        EventNode Create(dnlib.DotNet.EventDef @event) => throw new NotSupportedException();
        MethodNode CreateProperty(dnlib.DotNet.MethodDef method) => throw new NotSupportedException();
        MethodNode CreateEvent(dnlib.DotNet.MethodDef method) => throw new NotSupportedException();
        AssemblyReferenceNode Create(dnlib.DotNet.AssemblyRef asmRef, dnlib.DotNet.ModuleDef module) => throw new NotSupportedException();
        ModuleReferenceNode Create(dnlib.DotNet.ModuleRef moduleRef) => throw new NotSupportedException();
        AssemblyDocumentNode CreateAssembly(IDsDotNetDocument document) => throw new NotSupportedException();
        ModuleDocumentNode CreateModule(IDsDotNetDocument document) => throw new NotSupportedException();
        AssemblyDocumentNode? FindNode(dnlib.DotNet.AssemblyDef? assembly);
        ModuleDocumentNode? FindNode(dnlib.DotNet.ModuleDef? module);
        TypeNode? FindNode(dnlib.DotNet.TypeDef? type);
        MethodNode? FindNode(dnlib.DotNet.MethodDef? method);
        FieldNode? FindNode(dnlib.DotNet.FieldDef? field);
        PropertyNode? FindNode(dnlib.DotNet.PropertyDef? property);
        EventNode? FindNode(dnlib.DotNet.EventDef? @event);
        NamespaceNode? FindNamespaceNode(IDsDocument? module, string? @namespace);
        IEnumerable<ModuleDocumentNode> GetAllModuleNodes();
        IEnumerable<DsDocumentNode> GetAllCreatedDocumentNodes();
        void SetDecompiler(dnSpy.Contracts.Decompiler.IDecompiler decompiler);
        bool CanSortTopNodes { get; }
        void SortTopNodes();
    }

    public sealed class DocumentTreeNodeActivatedEventArgs : EventArgs
    {
        public DocumentTreeNodeData Node { get; }
        public DocumentTreeNodeActivatedEventArgs(DocumentTreeNodeData node) => Node = node;
    }
}

namespace dnSpy.Contracts.Documents.Tabs.DocViewer
{
    public sealed class TextReference
    {
        public object? Reference { get; }
        public string? Text { get; }
        public bool IsDefinition { get; }
        public TextReference(object? reference, string? text = null, bool isDefinition = false)
        {
            Reference = reference;
            Text = text;
            IsDefinition = isDefinition;
        }
    }

    public interface IDocumentViewer
    {
        DocumentTabContent? Content { get; }
        IDocumentTab? DocumentTab => null;
        string? Title { get; }
        string? Text { get; }
        object? UIObject { get; }
        Microsoft.VisualStudio.Text.Editor.ITextCaret? Caret => null;
        dnSpy.Contracts.Text.Editor.IDsWpfTextView? TextView => null;
        dnSpy.Contracts.Text.SpanDataCollection<ReferenceInfo> ReferenceCollection => dnSpy.Contracts.Text.SpanDataCollection<ReferenceInfo>.Empty;
        dnSpy.Contracts.Text.SpanData<ReferenceInfo>? SelectedReference => null;
        IEnumerable<dnSpy.Contracts.Text.SpanData<ReferenceInfo>> GetSelectedReferences() => Array.Empty<dnSpy.Contracts.Text.SpanData<ReferenceInfo>>();
        void MoveCaretToPosition(int position, MoveCaretOptions options) { }
        void ShowCancelButton(string text, Action onClick) { }
        void HideCancelButton() { }
    }
}

namespace dnSpy.Contracts.Documents.Tabs
{
    using dnSpy.Contracts.Tabs;
    public interface IDocumentTab
    {
        DocumentTabContent Content { get; }
        DocumentTabUIContext UIContext { get; }
        IDocumentTabService DocumentTabService { get; }
        bool IsActiveTab { get; }
        void DeserializeUI(ISettingsSection tabContentUI);
        void SerializeUI(ISettingsSection tabContentUI);
        void Show(DocumentTabContent tabContent, object? uiState, Action<ShowTabContentEventArgs>? onShown);
        void TrySetFocus();
        void Close();
        void AsyncExec(Action<CancellationTokenSource> onExecuting, Action onExecuted, Action<IAsyncShowResult>? onShown = null) { }
        void FollowReference(object? @ref, bool newTab = false, Action<ShowTabContentEventArgs>? onShown = null) { }
        bool IsAsyncExecInProgress => false;
    }

    public interface IDocumentTabService
    {
        IDocumentTreeView DocumentTreeView { get; }
        IEnumerable<IDocumentTab> SortedTabs { get; }
        IEnumerable<IDocumentTab> VisibleFirstTabs { get; }
        IDocumentTab? ActiveTab { get; set; }
        IDocumentTab GetOrCreateActiveTab();
        IDocumentTab OpenEmptyTab();
        void SetFocus(IDocumentTab tab);
        void Refresh(IEnumerable<IDocumentTab> tabs);
        void Refresh<T>() where T : DocumentTreeNodeData;
        void Refresh(Predicate<DocumentTreeNodeData> pred);
        void Close(IDocumentTab tab);
        void CloseAll();
        DocumentTabContent? TryCreateContent(DocumentTreeNodeData[] nodes);
        void FollowReference(object? @ref, bool newTab = false, bool useNewTabGroup = false, Action<ShowTabContentEventArgs>? onShown = null) { }
        void RefreshModifiedDocument(IDsDocument document) { }
        event EventHandler<NotifyDocumentCollectionChangedEventArgs>? DocumentCollectionChanged { add { } remove { } }
        event EventHandler<DocumentModifiedEventArgs>? DocumentModified { add { } remove { } }
        ITabGroupService TabGroupService => throw new NotSupportedException();
    }

    public static class DocumentTabExtensions
    {
        public static IDocumentViewer? TryGetDocumentViewer(this IDocumentTab? tab) => tab?.UIContext as IDocumentViewer;
    }
}

namespace dnSpy.Contracts.Tabs
{
    public interface ITabGroup
    {
        IEnumerable<IDocumentTab> TabContents { get; }
        IDocumentTab? ActiveTabContent { get; set; }
    }

    public interface ITabGroupService
    {
        IEnumerable<ITabGroup> TabGroups { get; }
        ITabGroup? ActiveTabGroup { get; set; }
        bool IsHorizontal { get; set; }
    }
}

namespace dnSpy.Contracts.ToolWindows
{
    public interface IToolWindowGroup
    {
        IToolWindowGroupService ToolWindowGroupService { get; }
        IEnumerable<ToolWindowContent> TabContents { get; }
        ToolWindowContent? ActiveTabContent { get; set; }
        void Add(ToolWindowContent content);
        void Close(ToolWindowContent content);
        void MoveTo(IToolWindowGroup destGroup, ToolWindowContent content);
        void SetFocus(ToolWindowContent content);
        bool CloseActiveTabCanExecute { get; }
        void CloseActiveTab();
    }

    public interface IToolWindowGroupService
    {
        IEnumerable<IToolWindowGroup> TabGroups { get; }
        IToolWindowGroup? ActiveTabGroup { get; set; }
        bool IsHorizontal { get; set; }
        IToolWindowGroup Create();
        object? UIObject { get; }
        event EventHandler<EventArgs>? TabSelectionChanged;
        event EventHandler<EventArgs>? TabGroupSelectionChanged;
        event EventHandler<EventArgs>? TabGroupCollectionChanged;
        void Close(IToolWindowGroup group);
        bool CloseAllTabsCanExecute { get; }
        void CloseAllTabs();
    }
}

namespace dnSpy.Contracts.TreeView
{
    using System.Windows.Controls;

    public sealed class TreeViewSelectionChangedEventArgs : EventArgs
    {
        public TreeNodeData[] SelectedItems { get; }
        public TreeViewSelectionChangedEventArgs(TreeNodeData[] selectedItems) => SelectedItems = selectedItems;
    }

    public sealed class TreeViewNodeRemovedEventArgs : EventArgs
    {
        public ITreeNode Node { get; }
        public TreeViewNodeRemovedEventArgs(ITreeNode node) => Node = node;
    }
}

namespace dnSpy.Contracts.MVVM
{
    public sealed class RelayCommand : ICommand
    {
        readonly Action<object?> exec;
        readonly Predicate<object?>? canExec;
        public RelayCommand(Action<object?> exec, Predicate<object?>? canExec = null)
        {
            this.exec = exec ?? throw new ArgumentNullException(nameof(exec));
            this.canExec = canExec;
        }
        public bool CanExecute(object? parameter) => canExec is null || canExec(parameter);
        public event EventHandler? CanExecuteChanged;
        public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
        public void Execute(object? parameter) => exec(parameter);
    }
}

namespace dnSpy.Contracts.Decompiler
{
    public interface IDecompilerService
    {
        IEnumerable<IDecompiler> AllDecompilers { get; }
        IDecompiler Decompiler { get; set; }
        event EventHandler<EventArgs>? DecompilerChanged;
        IDecompiler? Find(Guid guid);
        IDecompiler FindOrDefault(Guid guid);
    }
}
