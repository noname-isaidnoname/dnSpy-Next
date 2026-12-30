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
    public interface IDsDocument
    {
        string? Filename { get; }
        bool IsAutoLoaded { get; }
    }

    public interface IDsDotNetDocument : IDsDocument
    {
        dnlib.DotNet.AssemblyDef? AssemblyDef { get; }
        dnlib.DotNet.ModuleDef? ModuleDef { get; }
    }
}

namespace dnSpy.Contracts.Documents.TreeView
{
    public abstract class DsDocumentNode : DocumentTreeNodeData
    {
        public IDsDocument Document { get; }
        protected DsDocumentNode(IDsDocument? document) => Document = document ?? new LegacyDocumentInfo();
        public override NodePathName NodePathName => new(Guid, (Document.Filename ?? string.Empty).ToUpperInvariant());
    }

    internal sealed class LegacyDocumentInfo : IDsDotNetDocument
    {
        public string? Filename { get; init; }
        public bool IsAutoLoaded { get; init; }
        public dnlib.DotNet.AssemblyDef? AssemblyDef { get; init; }
        public dnlib.DotNet.ModuleDef? ModuleDef { get; init; }
    }

    public interface IDocumentTreeView
    {
        ITreeView TreeView { get; }
        IDotNetImageService DotNetImageService { get; }
        dnSpy.Contracts.Controls.IWpfCommands WpfCommands { get; }
        event EventHandler<DocumentTreeNodeActivatedEventArgs>? NodeActivated;
        event EventHandler<TreeViewSelectionChangedEventArgs>? SelectionChanged;
        bool RaiseNodeActivated(DocumentTreeNodeData node);
        DsDocumentNode? FindNode(IDsDocument? document);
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
        public TextReference(object? reference, string? text = null)
        {
            Reference = reference;
            Text = text;
        }
    }

    public interface IDocumentViewer
    {
        DocumentTabContent? Content { get; }
        string? Title { get; }
        string? Text { get; }
        object? UIObject { get; }
    }
}

namespace dnSpy.Contracts.Documents.Tabs
{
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
