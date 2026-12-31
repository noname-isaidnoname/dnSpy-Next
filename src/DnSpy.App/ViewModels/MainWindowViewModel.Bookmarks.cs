using System.Collections.ObjectModel;
using System.IO;
using dnlib.DotNet;
using DnSpy.App.Services;
using DnSpy.Core;

namespace DnSpy.App.ViewModels;

/// <summary>
/// Bookmark commands, document token/line resolution, navigation and persistence wiring.
/// Bookmarks are persisted per profile in <see cref="AppSettings.Bookmarks"/> and mapped to the
/// open document line through TokenLines/DecompiledMemberLocator when a document is opened or
/// its decompiled text is refreshed.
/// </summary>
public sealed partial class MainWindowViewModel
{
    private bool _syncingBookmarks;

    public BookmarkPanelViewModel Bookmarks { get; private set; } = null!;

    public RelayCommand ToggleBookmarkCommand { get; private set; } = null!;
    public RelayCommand NextBookmarkCommand { get; private set; } = null!;
    public RelayCommand PreviousBookmarkCommand { get; private set; } = null!;
    public RelayCommand RemoveBookmarkCommand { get; private set; } = null!;
    public RelayCommand RemoveSelectedBookmarkCommand { get; private set; } = null!;
    public RelayCommand ClearDocumentBookmarksCommand { get; private set; } = null!;
    public RelayCommand RemoveAllBookmarksCommand { get; private set; } = null!;
    public RelayCommand ToggleEnableBookmarkCommand { get; private set; } = null!;
    public RelayCommand ShowBookmarksDockCommand { get; private set; } = null!;
    public RelayCommand NextBookmarkInDocumentCommand { get; private set; } = null!;
    public RelayCommand PreviousBookmarkInDocumentCommand { get; private set; } = null!;
    public RelayCommand NextBookmarkWithSameLabelCommand { get; private set; } = null!;
    public RelayCommand PreviousBookmarkWithSameLabelCommand { get; private set; } = null!;
    public RelayCommand EnableAllBookmarksCommand { get; private set; } = null!;
    public RelayCommand DisableAllBookmarksCommand { get; private set; } = null!;
    public RelayCommand RemoveSelectedBookmarksCommand { get; private set; } = null!;
    public RelayCommand RemoveMatchingBookmarksCommand { get; private set; } = null!;
    public RelayCommand ToggleMatchingBookmarksCommand { get; private set; } = null!;
    public AsyncRelayCommand ExportBookmarksCommand { get; private set; } = null!;
    public AsyncRelayCommand ImportBookmarksCommand { get; private set; } = null!;
    public AsyncRelayCommand CopyFormattedBookmarksCommand { get; private set; } = null!;
    public AsyncRelayCommand CopyBookmarksCommand { get; private set; } = null!;
    public RelayCommand EnableSelectedBookmarksCommand { get; private set; } = null!;
    public RelayCommand DisableSelectedBookmarksCommand { get; private set; } = null!;

    private void InitializeBookmarks()
    {
        Bookmarks = new BookmarkPanelViewModel(_settingsService);
        Bookmarks.GoToRequested += (_, entry) => _ = GoToBookmarkAsync(entry);
        Bookmarks.Changed += (_, _) => OnBookmarksChanged();
    }

    private void InitializeBookmarkCommands()
    {
        ToggleBookmarkCommand = new RelayCommand(() => ToggleBookmarkAtActiveContext(), CanToggleBookmark);
        NextBookmarkCommand = new RelayCommand(() => _ = GoToNextBookmarkAsync(), CanNavigateBookmarks);
        PreviousBookmarkCommand = new RelayCommand(() => _ = GoToPreviousBookmarkAsync(), CanNavigateBookmarks);
        RemoveBookmarkCommand = new RelayCommand(() => RemoveBookmarkAtActiveContext(), CanRemoveBookmark);
        RemoveSelectedBookmarkCommand = new RelayCommand(() => Bookmarks.Remove(Bookmarks.SelectedItem), () => Bookmarks.SelectedItem is not null);
        ClearDocumentBookmarksCommand = new RelayCommand(() => ClearBookmarksInActiveDocument(), CanClearDocumentBookmarks);
        RemoveAllBookmarksCommand = new RelayCommand(() => Bookmarks.Clear(), () => Bookmarks.HasBookmarks);
        ToggleEnableBookmarkCommand = new RelayCommand(() => ToggleEnableBookmarkAtActiveContext(), CanToggleEnableBookmark);
        ShowBookmarksDockCommand = new RelayCommand(() => ShowBottomDock(BottomDockTab.Bookmarks));
        NextBookmarkInDocumentCommand = new RelayCommand(() => _ = GoToNextBookmarkInDocumentAsync(), CanNavigateBookmarks);
        PreviousBookmarkInDocumentCommand = new RelayCommand(() => _ = GoToPreviousBookmarkInDocumentAsync(), CanNavigateBookmarks);
        NextBookmarkWithSameLabelCommand = new RelayCommand(() => _ = GoToNextBookmarkWithSameLabelAsync(), () => Bookmarks.Items.Any(b => b.Enabled && b.Labels.Count > 0));
        PreviousBookmarkWithSameLabelCommand = new RelayCommand(() => _ = GoToPreviousBookmarkWithSameLabelAsync(), () => Bookmarks.Items.Any(b => b.Enabled && b.Labels.Count > 0));
        EnableAllBookmarksCommand = new RelayCommand(() => { Bookmarks.SetAllEnabled(true); StatusMessage = Localization.T("Enabled all bookmarks."); }, () => Bookmarks.Items.Any(b => !b.Enabled));
        DisableAllBookmarksCommand = new RelayCommand(() => { Bookmarks.SetAllEnabled(false); StatusMessage = Localization.T("Disabled all bookmarks."); }, () => Bookmarks.Items.Any(b => b.Enabled));
        RemoveSelectedBookmarksCommand = new RelayCommand(RemoveSelectedBookmarks, () => Bookmarks.SelectedItem is not null || Bookmarks.SelectedItems.Count > 0);
        RemoveMatchingBookmarksCommand = new RelayCommand(RemoveMatchingBookmarks, () => Bookmarks.FilteredItems.Count > 0 && Bookmarks.HasBookmarks);
        ToggleMatchingBookmarksCommand = new RelayCommand(ToggleMatchingBookmarks, () => Bookmarks.HasBookmarks && Bookmarks.FilteredItems.Count > 0);
        ExportBookmarksCommand = new AsyncRelayCommand(ExportBookmarksAsync, () => Bookmarks.HasBookmarks);
        ImportBookmarksCommand = new AsyncRelayCommand(ImportBookmarksAsync);
        CopyFormattedBookmarksCommand = new AsyncRelayCommand(CopyFormattedBookmarksAsync, () => Bookmarks.HasBookmarks);
        CopyBookmarksCommand = new AsyncRelayCommand(CopySelectedBookmarksAsync, () => Bookmarks.SelectedItem is not null || Bookmarks.SelectedItems.Count > 0);
        EnableSelectedBookmarksCommand = new RelayCommand(() => SetSelectedBookmarksEnabled(true), () => GetSelectedBookmarkEntries().Any(b => !b.Enabled));
        DisableSelectedBookmarksCommand = new RelayCommand(() => SetSelectedBookmarksEnabled(false), () => GetSelectedBookmarkEntries().Any(b => b.Enabled));
    }

    private List<BookmarkEntry> GetSelectedBookmarkEntries()
    {
        if (Bookmarks.SelectedItems.Count > 0)
            return Bookmarks.SelectedItems.ToList();
        return Bookmarks.SelectedItem is { } selected ? new List<BookmarkEntry> { selected } : new List<BookmarkEntry>();
    }

    private async Task CopySelectedBookmarksAsync()
    {
        var entries = GetSelectedBookmarkEntries();
        if (entries.Count == 0)
            return;
        var text = BookmarkPanelViewModel.FormatClipboardColumns(entries);
        await CopyTextToClipboardAsync(text);
        StatusMessage = entries.Count == 1 ? Localization.T("Copied bookmark.") : string.Format(Localization.T("Copied {0} bookmarks."), entries.Count);
    }

    private void SetSelectedBookmarksEnabled(bool enabled)
    {
        var entries = GetSelectedBookmarkEntries();
        if (entries.Count == 0)
            return;
        int changed = Bookmarks.SetSelectionEnabled(entries, enabled);
        StatusMessage = enabled ? Localization.T("Enabled selected bookmark(s).") : Localization.T("Disabled selected bookmark(s).");
        RaiseBookmarkCommandStates();
    }

    public int ApplyBookmarkLabels(IEnumerable<BookmarkEntry> entries, string? labelsText)
    {
        int count = Bookmarks.SetLabelsForEntries(entries, labelsText);
        if (count > 0)
            StatusMessage = count == 1 ? Localization.T("Updated bookmark labels.") : string.Format(Localization.T("Updated labels for {0} bookmarks."), count);
        return count;
    }

    private void OnBookmarksChanged()
    {
        RaiseBookmarkCommandStates();
        OnPropertyChanged(nameof(BookmarkStatusText));
    }

    public string BookmarkStatusText => Bookmarks.CountText;

    private void RaiseBookmarkCommandStates()
    {
        ToggleBookmarkCommand?.RaiseCanExecuteChanged();
        NextBookmarkCommand?.RaiseCanExecuteChanged();
        PreviousBookmarkCommand?.RaiseCanExecuteChanged();
        RemoveBookmarkCommand?.RaiseCanExecuteChanged();
        RemoveSelectedBookmarkCommand?.RaiseCanExecuteChanged();
        ClearDocumentBookmarksCommand?.RaiseCanExecuteChanged();
        RemoveAllBookmarksCommand?.RaiseCanExecuteChanged();
        ToggleEnableBookmarkCommand?.RaiseCanExecuteChanged();
        NextBookmarkInDocumentCommand?.RaiseCanExecuteChanged();
        PreviousBookmarkInDocumentCommand?.RaiseCanExecuteChanged();
        NextBookmarkWithSameLabelCommand?.RaiseCanExecuteChanged();
        PreviousBookmarkWithSameLabelCommand?.RaiseCanExecuteChanged();
        EnableAllBookmarksCommand?.RaiseCanExecuteChanged();
        DisableAllBookmarksCommand?.RaiseCanExecuteChanged();
        RemoveSelectedBookmarksCommand?.RaiseCanExecuteChanged();
        RemoveMatchingBookmarksCommand?.RaiseCanExecuteChanged();
        ToggleMatchingBookmarksCommand?.RaiseCanExecuteChanged();
        ExportBookmarksCommand?.RaiseCanExecuteChanged();
        CopyFormattedBookmarksCommand?.RaiseCanExecuteChanged();
        CopyBookmarksCommand?.RaiseCanExecuteChanged();
        EnableSelectedBookmarksCommand?.RaiseCanExecuteChanged();
        DisableSelectedBookmarksCommand?.RaiseCanExecuteChanged();
    }

    private bool CanToggleBookmark() =>
        ActiveDocument is not null || ResolveSelectedBookmarkNode() is not null;

    private bool CanNavigateBookmarks() => Bookmarks.Items.Any(b => b.Enabled);

    private bool CanRemoveBookmark() =>
        ActiveDocument is not null || ResolveSelectedBookmarkNode() is not null || Bookmarks.SelectedItem is not null;

    private bool CanClearDocumentBookmarks() =>
        ActiveDocument is not null || ResolveSelectedBookmarkNode() is not null;

    private bool CanToggleEnableBookmark() =>
        ActiveDocument is not null || Bookmarks.SelectedItem is not null;

    /// <summary>Loads persisted bookmarks for the profile (called from LoadSettings).</summary>
    private void InitializeBookmarkState(AppSettings settings)
    {
        Bookmarks.Initialize(settings);
        Bookmarks.SyntaxHighlight = settings.BookmarksSyntaxHighlight;
        Bookmarks.ApplyDisplaySettings(settings);
    }

    private static bool PathsEqual(string? a, string? b)
    {
        if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b))
            return false;
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Stable logical key used to match bookmarks to document tabs across sessions.</summary>
    public static string GetBookmarkDocumentKey(CodeDocumentViewModel doc)
    {
        string kind = doc.Kind.ToString();
        if (doc.Kind is CodeDocumentKind.CSharp or CodeDocumentKind.IL && doc.EntityToken != 0)
            return $"entity|{kind}|{doc.EntityToken}";
        if (doc.Kind == CodeDocumentKind.Metadata)
            return "metadata";
        if (doc.Node is not null)
            return $"{kind}|node|{doc.Node.Kind}|{doc.Node.FullName ?? doc.Node.Name}";
        if (doc.Kind is CodeDocumentKind.CSharp or CodeDocumentKind.IL)
            return $"module|{kind}";
        return $"{kind}|doc|{doc.Title}";
    }

    private static bool BookmarkMatchesDocument(BookmarkEntry entry, CodeDocumentViewModel doc)
    {
        if (!PathsEqual(entry.AssemblyPath, doc.Assembly.Path))
            return false;
        string key = GetBookmarkDocumentKey(doc);
        if (string.Equals(entry.DocumentKey, key, StringComparison.Ordinal))
            return true;
        if (!string.IsNullOrEmpty(entry.DocumentKey))
            return false;
        if (entry.Token != 0 && (doc.EntityToken == entry.Token || doc.GetTokenLine(entry.Token) is not null))
            return true;
        return !string.IsNullOrEmpty(entry.DocumentTitle) &&
            string.Equals(entry.DocumentTitle, doc.Title, StringComparison.Ordinal);
    }

    private static (int Token, int TokenLine, int LineOffset) FindTokenForLine(CodeDocumentViewModel doc, int line)
    {
        var map = doc.TokenLines;
        if (map is { Count: > 0 })
        {
            int bestToken = 0;
            int bestLine = -1;
            foreach (var pair in map)
            {
                int tokenLine = pair.Value;
                if (tokenLine <= 0 || tokenLine > line)
                    continue;
                // Prefer the nearest declaration at or above the caret; at the same line prefer a
                // member token over the enclosing type declaration when possible.
                if (tokenLine > bestLine ||
                    (tokenLine == bestLine && bestToken == doc.EntityToken && pair.Key != doc.EntityToken))
                {
                    bestLine = tokenLine;
                    bestToken = pair.Key;
                }
            }
            if (bestToken != 0 && bestLine > 0)
                return (bestToken, bestLine, line - bestLine);
        }
        return (0, 0, 0);
    }

    private static int ResolveBookmarkLine(CodeDocumentViewModel doc, BookmarkEntry entry, out int resolvedTokenLine)
    {
        resolvedTokenLine = 0;
        if (entry.Token != 0)
        {
            int? mapped = doc.GetTokenLine(entry.Token);
            if (mapped is null or <= 0)
            {
                try
                {
                    mapped = DecompiledMemberLocator.FindDeclarationLine(
                        doc.Text, doc.Assembly, entry.Token, doc.Language ?? DecompilerLanguage.CSharp);
                }
                catch
                {
                    mapped = null;
                }
            }
            if (mapped is > 0)
            {
                resolvedTokenLine = mapped.Value;
                int offset = entry.TokenLine > 0 ? entry.LineOffset : 0;
                int line = resolvedTokenLine + offset;
                return Math.Clamp(line, 1, Math.Max(1, doc.LineCount));
            }
        }
        resolvedTokenLine = entry.TokenLine;
        return Math.Clamp(entry.Line, 1, Math.Max(1, doc.LineCount));
    }

    /// <summary>Maps all bookmarks matching a document onto its current lines.</summary>
    public void SyncDocumentBookmarks(CodeDocumentViewModel doc)
    {
        if (_syncingBookmarks || doc is null)
            return;
        _syncingBookmarks = true;
        Bookmarks.BeginResolution();
        try
        {
            foreach (var entry in Bookmarks.Items)
            {
                if (BookmarkMatchesDocument(entry, doc))
                {
                    int resolvedLine = ResolveBookmarkLine(doc, entry, out int tokenLine);
                    int offset = tokenLine > 0 ? resolvedLine - tokenLine : 0;
                    Bookmarks.ApplyResolvedLocation(entry, doc, resolvedLine, Math.Max(1, entry.Column), tokenLine, offset);
                }
                else if (ReferenceEquals(entry.Document, doc))
                {
                    Bookmarks.ApplyResolvedLocation(entry, null, entry.Line, entry.Column, entry.TokenLine, entry.LineOffset);
                }
            }
        }
        finally
        {
            Bookmarks.EndResolution();
            _syncingBookmarks = false;
        }
    }

    public void SyncBookmarksForOpenDocuments()
    {
        foreach (var doc in AllDocuments.ToList())
            SyncDocumentBookmarks(doc);
    }

    private void OnDocumentOpenedForBookmarks(CodeDocumentViewModel doc)
    {
        doc.PropertyChanged -= OnDocumentPropertyChangedForBookmarks;
        doc.PropertyChanged += OnDocumentPropertyChangedForBookmarks;
        SyncDocumentBookmarks(doc);
    }

    private void OnDocumentClosingForBookmarks(CodeDocumentViewModel doc)
    {
        doc.PropertyChanged -= OnDocumentPropertyChangedForBookmarks;
        if (_syncingBookmarks)
            return;
        if (Bookmarks.Items.Any(b => ReferenceEquals(b.Document, doc)))
        {
            _syncingBookmarks = true;
            Bookmarks.BeginResolution();
            try
            {
                foreach (var entry in Bookmarks.Items.Where(b => ReferenceEquals(b.Document, doc)).ToList())
                    Bookmarks.ApplyResolvedLocation(entry, null, entry.Line, entry.Column, entry.TokenLine, entry.LineOffset);
            }
            finally
            {
                Bookmarks.EndResolution();
                _syncingBookmarks = false;
            }
        }
    }

    private void OnDocumentPropertyChangedForBookmarks(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not CodeDocumentViewModel doc)
            return;
        if (string.IsNullOrEmpty(e.PropertyName))
            return;
        if (e.PropertyName == nameof(CodeDocumentViewModel.IsActive))
        {
            if (doc.IsActive)
                SyncDocumentBookmarks(doc);
            return;
        }
        if (e.PropertyName is nameof(CodeDocumentViewModel.Highlighted) or
            nameof(CodeDocumentViewModel.Text) or
            nameof(CodeDocumentViewModel.LineCount))
        {
            SyncDocumentBookmarks(doc);
        }
    }

    private void RestoreBookmarksForAssembly(LoadedAssembly assembly)
    {
        bool changed = false;
        foreach (var entry in Bookmarks.Items)
        {
            if (!PathsEqual(entry.AssemblyPath, assembly.Path))
                continue;
            if (string.IsNullOrWhiteSpace(entry.ModuleName))
            {
                entry.ModuleName = assembly.Name;
                changed = true;
            }
        }
        if (changed)
            Bookmarks.RaiseChanged();
        SyncBookmarksForOpenDocuments();
    }

    private (AssemblyTreeNode TargetNode, DecompilerLanguage Language)? ResolveSelectedBookmarkNode()
    {
        if (Explorer.SelectedNode is not { IsPlaceholder: false } vmNode)
            return null;
        var node = vmNode.Node;
        if (!IsEntityNode(node) || node.Token == 0)
            return null;
        var assembly = node.Assembly;
        var language = SelectedLanguage;
        var targetNode = ResolveBookmarkTargetNode(assembly, node);
        return (targetNode, language);
    }

    private AssemblyTreeNode ResolveBookmarkTargetNode(LoadedAssembly assembly, AssemblyTreeNode node)
    {
        if (!_settingsService.Current.DecompileFullType)
            return node;
        if (node.Kind is not (AssemblyNodeKind.Method or AssemblyNodeKind.Property or AssemblyNodeKind.Event or AssemblyNodeKind.Field))
            return node;
        TypeDef? declaringType = null;
        try
        {
            declaringType = node.MetadataObject switch
            {
                IMemberDef member => member.DeclaringType,
                _ => null,
            };
        }
        catch
        {
            declaringType = null;
        }
        if (declaringType is null)
            return node;
        int typeToken = unchecked((int)declaringType.MDToken.Raw);
        return assembly.FindNodeByToken(typeToken) ?? AssemblyTreeLookup.FindNodeByToken(assembly, typeToken) ?? node;
    }

    public bool ToggleBookmarkAtActiveContext(int? lineOverride = null, int? columnOverride = null)
    {
        if (ActiveDocument is { } doc)
            return ToggleBookmarkAt(doc, lineOverride, columnOverride);
        if (ToggleBookmarkAtSelectedExplorerNode())
            return true;
        if (ResolveSelectedBookmarkNode() is null)
            StatusMessage = Localization.T("Open a document or select a type/member to add a bookmark.");
        return false;
    }

    private static void PopulateBookmarkMetadata(BookmarkEntry entry, AssemblyTreeNode? node, LoadedAssembly? fallbackAssembly = null, int fallbackToken = 0)
    {
        object? metadata = node?.MetadataObject;
        if (metadata is null && fallbackAssembly is not null && fallbackToken != 0)
        {
            try { metadata = fallbackAssembly.ResolveToken(fallbackToken); } catch { metadata = null; }
        }
        if (metadata is null)
            return;
        try
        {
            switch (metadata)
            {
                case dnlib.DotNet.MethodDef method:
                    entry.MemberKind = "Method";
                    entry.MemberName = method.Name ?? "";
                    entry.DeclaringType = method.DeclaringType?.Name ?? "";
                    entry.Namespace = method.DeclaringType?.Namespace ?? "";
                    entry.ReturnType = method.ReturnType?.FullName ?? "";
                    entry.ParameterTypes = method.Parameters.Where(p => !p.IsHiddenThisParameter)
                        .Select(p => p.Type?.FullName ?? "").ToList();
                    entry.ParameterNames = method.Parameters.Where(p => !p.IsHiddenThisParameter)
                        .Select(p => p.Name ?? "").ToList();
                    break;
                case dnlib.DotNet.PropertyDef property:
                    entry.MemberKind = "Property";
                    entry.MemberName = property.Name ?? "";
                    entry.DeclaringType = property.DeclaringType?.Name ?? "";
                    entry.Namespace = property.DeclaringType?.Namespace ?? "";
                    entry.ReturnType = property.PropertySig?.RetType?.FullName ?? "";
                    try
                    {
                        entry.ParameterTypes = property.PropertySig?.Params?.Select(t => t.FullName ?? "").ToList() ?? new List<string>();
                        entry.ParameterNames = property.PropertySig?.Params?.Select((t, i) => "p" + i).ToList() ?? new List<string>();
                    }
                    catch { }
                    break;
                case dnlib.DotNet.EventDef evt:
                    entry.MemberKind = "Event";
                    entry.MemberName = evt.Name ?? "";
                    entry.DeclaringType = evt.DeclaringType?.Name ?? "";
                    entry.Namespace = evt.DeclaringType?.Namespace ?? "";
                    entry.ReturnType = evt.EventType?.FullName ?? "";
                    break;
                case dnlib.DotNet.FieldDef field:
                    entry.MemberKind = "Field";
                    entry.MemberName = field.Name ?? "";
                    entry.DeclaringType = field.DeclaringType?.Name ?? "";
                    entry.Namespace = field.DeclaringType?.Namespace ?? "";
                    entry.ReturnType = field.FieldType?.FullName ?? "";
                    break;
                case dnlib.DotNet.TypeDef type:
                    entry.MemberKind = "Type";
                    entry.MemberName = type.Name ?? "";
                    entry.DeclaringType = type.DeclaringType?.Name ?? "";
                    entry.Namespace = type.Namespace ?? "";
                    break;
            }
        }
        catch
        {
            // Bookmark metadata enrichment is best effort.
        }
    }

    /// <summary>Toggles a bookmark for the selected explorer type/member, independent of the active document.</summary>    /// <summary>Toggles a bookmark for the selected explorer type/member, independent of the active document.</summary>
    public bool ToggleBookmarkAtSelectedExplorerNode()
    {
        if (Explorer.SelectedNode is not { IsPlaceholder: false } vmNode || !IsEntityNode(vmNode.Node) || vmNode.Node.Token == 0)
            return false;
        var assembly = vmNode.Node.Assembly;
        var node = vmNode.Node;
        var language = SelectedLanguage;
        var targetNode = ResolveBookmarkTargetNode(assembly, node);
        var kind = language == DecompilerLanguage.IL ? CodeDocumentKind.IL : CodeDocumentKind.CSharp;
        string key = $"entity|{kind}|{targetNode.Token}";
        var existing = Bookmarks.Items.FirstOrDefault(b =>
            PathsEqual(b.AssemblyPath, assembly.Path) &&
            string.Equals(b.DocumentKey, key, StringComparison.Ordinal) &&
            b.Token == node.Token);
        if (existing is not null)
        {
            Bookmarks.Remove(existing);
            StatusMessage = string.Format(Localization.T("Removed bookmark for {0}"), node.DisplayName);
            return true;
        }
        var entry = new BookmarkEntry
        {
            AssemblyPath = assembly.Path,
            ModuleName = assembly.Name,
            Token = node.Token,
            DocumentKey = key,
            DocumentTitle = BuildEntityTitle(assembly, targetNode, language),
            DocumentKind = kind.ToString(),
            Line = 1,
            Column = 1,
            Enabled = true,
        };
        PopulateBookmarkMetadata(entry, node);
        Bookmarks.Add(entry);
        Bookmarks.SelectedItem = entry;
        StatusMessage = string.Format(Localization.T("Added bookmark for {0}"), node.DisplayName);
        return true;
    }

    public bool ToggleBookmarkAt(CodeDocumentViewModel doc, int? lineOverride = null, int? columnOverride = null)
    {
        int lineCount = Math.Max(1, doc.LineCount);
        int line = Math.Clamp(lineOverride ?? doc.CaretLine, 1, lineCount);
        int column = Math.Max(1, columnOverride ?? doc.CaretColumn);
        SyncDocumentBookmarks(doc);
        var existing = Bookmarks.FindAtDocumentLine(doc, line);
        if (existing is not null)
        {
            Bookmarks.Remove(existing);
            StatusMessage = string.Format(Localization.T("Removed bookmark at {0}:{1}"), doc.Title, line);
            return false;
        }
        var token = FindTokenForLine(doc, line);
        var entry = new BookmarkEntry
        {
            AssemblyPath = doc.Assembly.Path,
            ModuleName = doc.Assembly.Name,
            Token = token.Token,
            TokenLine = token.TokenLine,
            LineOffset = token.LineOffset,
            DocumentKey = GetBookmarkDocumentKey(doc),
            DocumentTitle = doc.Title,
            DocumentKind = doc.Kind.ToString(),
            Line = line,
            Column = column,
            Enabled = true,
        };
        PopulateBookmarkMetadata(entry, token.Token != 0
            ? (doc.Assembly.FindNodeByToken(token.Token) ?? AssemblyTreeLookup.FindNodeByToken(doc.Assembly, token.Token))
            : null, doc.Assembly, token.Token);
        Bookmarks.Add(entry, doc);
        Bookmarks.SelectedItem = entry;
        StatusMessage = string.Format(Localization.T("Added bookmark at {0}:{1}"), doc.Title, line);
        return true;
    }

    public bool RemoveBookmarkAtActiveContext(int? lineOverride = null)
    {
        if (ActiveDocument is { } doc)
        {
            int line = Math.Clamp(lineOverride ?? doc.CaretLine, 1, Math.Max(1, doc.LineCount));
            SyncDocumentBookmarks(doc);
            var existing = Bookmarks.FindAtDocumentLine(doc, line);
            if (existing is not null)
            {
                Bookmarks.Remove(existing);
                StatusMessage = string.Format(Localization.T("Removed bookmark at {0}:{1}"), doc.Title, line);
                return true;
            }
        }
        if (Explorer.SelectedNode is { IsPlaceholder: false } vmNode && IsEntityNode(vmNode.Node) && vmNode.Node.Token != 0)
        {
            var node = vmNode.Node;
            var targetNode = ResolveBookmarkTargetNode(node.Assembly, node);
            string key = $"entity|{(SelectedLanguage == DecompilerLanguage.IL ? CodeDocumentKind.IL : CodeDocumentKind.CSharp)}|{targetNode.Token}";
            var existing = Bookmarks.Items.FirstOrDefault(b =>
                PathsEqual(b.AssemblyPath, node.Assembly.Path) &&
                string.Equals(b.DocumentKey, key, StringComparison.Ordinal) &&
                b.Token == node.Token);
            if (existing is not null)
            {
                Bookmarks.Remove(existing);
                StatusMessage = string.Format(Localization.T("Removed bookmark for {0}"), node.DisplayName);
                return true;
            }
        }
        if (Bookmarks.SelectedItem is { } selected)
        {
            Bookmarks.Remove(selected);
            return true;
        }
        return false;
    }

    public int ClearBookmarksInActiveDocument()
    {
        if (ActiveDocument is { } doc)
        {
            SyncDocumentBookmarks(doc);
            int removed = Bookmarks.RemoveForDocument(doc);
            StatusMessage = removed > 0 ? string.Format(Localization.T("Removed {0} bookmark(s) from {1}"), removed, doc.Title) : Localization.T("No bookmarks in the active document.");
            return removed;
        }
        return 0;
    }

    public void ClearAllBookmarks()
    {
        int count = Bookmarks.Count;
        Bookmarks.Clear();
        if (count > 0)
            StatusMessage = string.Format(Localization.T("Removed all {0} bookmark(s)."), count);
    }

    public bool ToggleEnableBookmarkAtActiveContext(int? lineOverride = null)
    {
        BookmarkEntry? target = null;
        if (ActiveDocument is { } doc)
        {
            int line = Math.Clamp(lineOverride ?? doc.CaretLine, 1, Math.Max(1, doc.LineCount));
            SyncDocumentBookmarks(doc);
            target = Bookmarks.FindAtDocumentLine(doc, line);
        }
        target ??= Bookmarks.SelectedItem;
        if (target is null)
            return false;
        target.Enabled = !target.Enabled;
        StatusMessage = target.Enabled ? string.Format(Localization.T("Enabled bookmark {0}"), target.DisplayName) : string.Format(Localization.T("Disabled bookmark {0}"), target.DisplayName);
        return true;
    }

    public Task<bool> GoToNextBookmarkAsync() => NavigateBookmarkAsync(forward: true);

    public Task<bool> GoToPreviousBookmarkAsync() => NavigateBookmarkAsync(forward: false);

    private Task<bool> NavigateBookmarkAsync(bool forward)
    {
        if (ActiveDocument is { } activeDoc)
            SyncDocumentBookmarks(activeDoc);
        var ordered = GetOrderedEnabledBookmarks();
        if (ordered.Count == 0)
        {
            StatusMessage = Localization.T("No enabled bookmarks.");
            return Task.FromResult(false);
        }
        int index = FindBookmarkNavigationStart(ordered, forward);
        return GoToBookmarkAsync(ordered[index]);
    }

    private List<BookmarkEntry> GetOrderedEnabledBookmarks()
    {
        var scopePath = ActiveDocument?.Assembly.Path ?? CurrentAssembly?.Path;
        var candidates = Bookmarks.Items.Where(b => b.Enabled).ToList();
        if (!string.IsNullOrWhiteSpace(scopePath))
        {
            var scoped = candidates.Where(b => PathsEqual(b.AssemblyPath, scopePath)).ToList();
            candidates = scoped;
        }
        if (candidates.Count == 0)
            return candidates;

        var openDocs = AllDocuments.ToList();
        int OpenDocIndex(BookmarkEntry entry)
        {
            if (entry.Document is not null)
            {
                int index = openDocs.IndexOf(entry.Document);
                if (index >= 0)
                    return index;
            }
            for (int i = 0; i < openDocs.Count; i++)
            {
                if (BookmarkMatchesDocument(entry, openDocs[i]))
                    return i;
            }
            return int.MaxValue;
        }

        return candidates
            .OrderBy(OpenDocIndex)
            .ThenBy(b => b.DocumentTitle, StringComparer.OrdinalIgnoreCase)
            .ThenBy(b => b.Line)
            .ThenBy(b => b.Column)
            .ThenBy(b => b.Id, StringComparer.Ordinal)
            .ToList();
    }

    private int FindBookmarkNavigationStart(IReadOnlyList<BookmarkEntry> ordered, bool forward)
    {
        var activeDoc = ActiveDocument;
        if (activeDoc is null)
            return forward ? 0 : ordered.Count - 1;
        var openDocs = AllDocuments.ToList();
        int activeDocIndex = openDocs.IndexOf(activeDoc);
        if (activeDocIndex < 0)
            activeDocIndex = 0;
        int caretLine = activeDoc.CaretLine;
        int caretColumn = activeDoc.CaretColumn;

        int CompareToCaret(BookmarkEntry entry)
        {
            if (ReferenceEquals(entry.Document, activeDoc))
            {
                int lineCmp = entry.Line.CompareTo(caretLine);
                if (lineCmp != 0)
                    return lineCmp;
                return entry.Column.CompareTo(caretColumn);
            }
            int docIndex = entry.Document is not null ? openDocs.IndexOf(entry.Document) : -1;
            bool matchesActive = entry.Document is null && BookmarkMatchesDocument(entry, activeDoc);
            if (docIndex < 0 && !matchesActive)
            {
                if (entry.Document is null)
                {
                    for (int i = 0; i < openDocs.Count; i++)
                    {
                        if (BookmarkMatchesDocument(entry, openDocs[i]))
                        {
                            docIndex = i;
                            break;
                        }
                    }
                }
            }
            if (matchesActive)
            {
                int lineCmp = entry.Line.CompareTo(caretLine);
                if (lineCmp != 0)
                    return lineCmp;
                return entry.Column.CompareTo(caretColumn);
            }
            if (docIndex < 0)
                return 1;
            return docIndex.CompareTo(activeDocIndex);
        }

        if (forward)
        {
            for (int i = 0; i < ordered.Count; i++)
            {
                if (CompareToCaret(ordered[i]) > 0)
                    return i;
            }
            return 0;
        }
        for (int i = ordered.Count - 1; i >= 0; i--)
        {
            if (CompareToCaret(ordered[i]) < 0)
                return i;
        }
        return ordered.Count - 1;
    }

    public Task<bool> GoToNextBookmarkInDocumentAsync() => NavigateBookmarkInDocumentAsync(forward: true);

    public Task<bool> GoToPreviousBookmarkInDocumentAsync() => NavigateBookmarkInDocumentAsync(forward: false);

    private Task<bool> NavigateBookmarkInDocumentAsync(bool forward)
    {
        var doc = ActiveDocument;
        if (doc is null)
        {
            StatusMessage = Localization.T("Open a document to navigate bookmarks in the document.");
            return Task.FromResult(false);
        }
        SyncDocumentBookmarks(doc);
        var items = Bookmarks.GetForDocument(doc).Where(b => b.Enabled).ToList();
        if (items.Count == 0)
        {
            StatusMessage = Localization.T("No enabled bookmarks in the active document.");
            return Task.FromResult(false);
        }
        int caretLine = doc.CaretLine;
        int caretColumn = doc.CaretColumn;
        BookmarkEntry? target;
        if (forward)
        {
            target = items.FirstOrDefault(b => b.Line > caretLine || (b.Line == caretLine && b.Column > caretColumn)) ?? items[0];
        }
        else
        {
            target = items.LastOrDefault(b => b.Line < caretLine || (b.Line == caretLine && b.Column < caretColumn)) ?? items[^1];
        }
        return GoToBookmarkAsync(target);
    }

    public Task<bool> GoToNextBookmarkWithSameLabelAsync() => NavigateBookmarkWithSameLabelAsync(forward: true);

    public Task<bool> GoToPreviousBookmarkWithSameLabelAsync() => NavigateBookmarkWithSameLabelAsync(forward: false);

    private IReadOnlyList<string> ResolveReferenceLabels()
    {
        if (Bookmarks.SelectedItem is { Labels.Count: > 0 } selected)
            return selected.Labels;
        if (ActiveDocument is { } doc)
        {
            SyncDocumentBookmarks(doc);
            var atCaret = Bookmarks.FindAtDocumentLine(doc, doc.CaretLine);
            if (atCaret is { Labels.Count: > 0 })
                return atCaret.Labels;
        }
        if (ExploreBookmarkTarget() is { } entry && entry.Labels.Count > 0)
            return entry.Labels;
        return Array.Empty<string>();
    }

    private BookmarkEntry? ExploreBookmarkTarget()
    {
        if (Explorer.SelectedNode is not { IsPlaceholder: false } vmNode || !IsEntityNode(vmNode.Node) || vmNode.Node.Token == 0)
            return null;
        var node = vmNode.Node;
        var assembly = node.Assembly;
        var targetNode = ResolveBookmarkTargetNode(assembly, node);
        var kind = SelectedLanguage == DecompilerLanguage.IL ? CodeDocumentKind.IL : CodeDocumentKind.CSharp;
        string key = $"entity|{kind}|{targetNode.Token}";
        return Bookmarks.Items.FirstOrDefault(b =>
            PathsEqual(b.AssemblyPath, assembly.Path) &&
            string.Equals(b.DocumentKey, key, StringComparison.Ordinal) &&
            b.Token == node.Token);
    }

    private Task<bool> NavigateBookmarkWithSameLabelAsync(bool forward)
    {
        var labels = ResolveReferenceLabels();
        if (labels.Count == 0)
        {
            StatusMessage = Localization.T("No bookmark labels selected for same-label navigation.");
            return Task.FromResult(false);
        }
        if (ActiveDocument is { } activeDoc)
            SyncDocumentBookmarks(activeDoc);
        var labelSet = new HashSet<string>(labels, StringComparer.OrdinalIgnoreCase);
        var ordered = GetOrderedEnabledBookmarks()
            .Where(b => b.Labels.Any(l => labelSet.Contains(l)))
            .ToList();
        if (ordered.Count == 0)
        {
            StatusMessage = Localization.T("No enabled bookmarks share the selected label.");
            return Task.FromResult(false);
        }
        int index = FindBookmarkNavigationStart(ordered, forward);
        return GoToBookmarkAsync(ordered[index]);
    }

    private IEnumerable<BookmarkEntry> SelectedOrMatchingBookmarks()
    {
        if (Bookmarks.SelectedItems.Count > 0)
            return Bookmarks.SelectedItems.ToList();
        if (Bookmarks.SelectedItem is { } selected)
            return new[] { selected };
        return Bookmarks.FilteredItems.ToList();
    }

    private void RemoveSelectedBookmarks()
    {
        var targets = Bookmarks.SelectedItems.Count > 0
            ? Bookmarks.SelectedItems.ToList()
            : Bookmarks.SelectedItem is { } selected ? new List<BookmarkEntry> { selected } : new List<BookmarkEntry>();
        if (targets.Count == 0)
            return;
        foreach (var entry in targets)
            Bookmarks.Remove(entry);
        StatusMessage = targets.Count == 1 ? Localization.T("Removed bookmark.") : string.Format(Localization.T("Removed {0} bookmarks."), targets.Count);
    }

    private void RemoveMatchingBookmarks()
    {
        int removed = Bookmarks.RemoveMatching();
        StatusMessage = removed > 0 ? string.Format(Localization.T("Removed {0} matching bookmark(s)."), removed) : Localization.T("No matching bookmarks to remove.");
    }

    private void ToggleMatchingBookmarks()
    {
        var matching = Bookmarks.FilteredItems.ToList();
        if (matching.Count == 0)
            return;
        bool enable = matching.Any(b => !b.Enabled);
        Bookmarks.SetMatchingEnabled(enable);
        StatusMessage = enable ? string.Format(Localization.T("Enabled {0} matching bookmark(s)."), matching.Count) : string.Format(Localization.T("Disabled {0} matching bookmark(s)."), matching.Count);
    }

    private async Task ExportBookmarksAsync()
    {
        var entries = SelectedOrMatchingBookmarks().ToList();
        if (entries.Count == 0)
        {
            StatusMessage = Localization.T("No bookmarks to export.");
            return;
        }
        var path = await _dialogs.PickSaveFileAsync(Localization.T("Export Bookmarks"), "bookmarks.json", ".json");
        if (string.IsNullOrWhiteSpace(path))
            return;
        try
        {
            int count = Bookmarks.ExportToFile(entries, path);
            StatusMessage = string.Format(Localization.T("Exported {0} bookmark(s) to {1}."), count, path);
            Output.Add(StatusMessage, OutputLevel.Success, "Application");
        }
        catch (Exception ex)
        {
            StatusMessage = string.Format(Localization.T("Bookmark export failed: {0}"), ex.Message);
            await _dialogs.ShowMessageAsync(Localization.T("Export Bookmarks"), string.Format(Localization.T("Failed to export bookmarks: {0}"), ex.Message), isError: true);
        }
    }

    private async Task ImportBookmarksAsync()
    {
        var files = await _dialogs.PickFilesAsync(Localization.T("Import Bookmarks"));
        if (files is null || files.Length == 0)
            return;
        int total = 0;
        foreach (var path in files)
        {
            try
            {
                total += Bookmarks.ImportFromFile(path);
            }
            catch (Exception ex)
            {
                Output.Add(string.Format(Localization.T("Bookmark import failed for {0}: {1}"), path, ex.Message), OutputLevel.Warning, "Application");
            }
        }
        StatusMessage = total > 0 ? string.Format(Localization.T("Imported {0} bookmark(s)."), total) : Localization.T("No bookmarks were imported.");
    }

    private async Task CopyFormattedBookmarksAsync()
    {
        var entries = SelectedOrMatchingBookmarks().ToList();
        if (entries.Count == 0)
            return;
        var text = BookmarkPanelViewModel.FormatEntries(entries);
        await CopyTextToClipboardAsync(text);
        StatusMessage = string.Format(Localization.T("Copied {0} formatted bookmark(s)."), entries.Count);
    }

    public async Task<bool> GoToBookmarkAsync(BookmarkEntry entry)
    {
        if (entry is null || !Bookmarks.Items.Contains(entry))
            return false;
        Bookmarks.SelectedItem = entry;

        CodeDocumentViewModel? doc = null;
        if (entry.Document is not null && IsDocumentOpen(entry.Document))
            doc = entry.Document;
        if (doc is null)
        {
            foreach (var open in AllDocuments.ToList())
            {
                if (BookmarkMatchesDocument(entry, open))
                {
                    SyncDocumentBookmarks(open);
                    doc = entry.Document is not null && ReferenceEquals(entry.Document, open) ? entry.Document : open;
                    break;
                }
            }
        }
        if (doc is null)
            doc = await OpenBookmarkDocumentAsync(entry);
        if (doc is null)
        {
            StatusMessage = string.Format(Localization.T("Cannot open bookmark location for {0}."), entry.DisplayName);
            return false;
        }
        if (!IsDocumentOpen(doc))
        {
            StatusMessage = string.Format(Localization.T("Bookmark document is no longer open for {0}."), entry.DisplayName);
            return false;
        }
        SyncDocumentBookmarks(doc);
        ActivateDocument(doc);
        int line = Math.Clamp(entry.Line, 1, Math.Max(1, doc.LineCount));
        int column = Math.Max(1, entry.Column);
        var lines = doc.Highlighted.Lines;
        if (line - 1 < lines.Count)
            column = Math.Clamp(column, 1, Math.Max(1, (lines[line - 1]?.Length ?? 0) + 1));
        doc.CaretLine = line;
        doc.CaretColumn = column;
        doc.RequestCaretMove(line, column);
        StatusMessage = string.Format(Localization.T("Bookmark {0} — {1}:{2}"), entry.DisplayName, doc.Title, line);
        return true;
    }

    private async Task<CodeDocumentViewModel?> OpenBookmarkDocumentAsync(BookmarkEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.AssemblyPath))
            return null;
        var assembly = Workspace.Assemblies.FirstOrDefault(a => PathsEqual(a.Path, entry.AssemblyPath));
        if (assembly is null && File.Exists(entry.AssemblyPath))
        {
            if (!await OpenAssemblyAsync(entry.AssemblyPath, showErrors: false))
                return null;
            assembly = Workspace.Assemblies.FirstOrDefault(a => PathsEqual(a.Path, entry.AssemblyPath));
        }
        if (assembly is null)
            return null;

        var parts = (entry.DocumentKey ?? "").Split('|');
        if (string.Equals(entry.DocumentKey, "metadata", StringComparison.Ordinal))
            return await OpenMetadataAsync(assembly);

        if (parts.Length >= 2 && parts[0] == "module" &&
            Enum.TryParse<CodeDocumentKind>(parts[1], ignoreCase: true, out var moduleKind) &&
            moduleKind is CodeDocumentKind.CSharp or CodeDocumentKind.IL)
            return await OpenModuleAsync(assembly, moduleKind == CodeDocumentKind.IL ? DecompilerLanguage.IL : DecompilerLanguage.CSharp);

        if (parts.Length >= 3 && parts[0] == "entity" &&
            Enum.TryParse<CodeDocumentKind>(parts[1], ignoreCase: true, out var entityKind) &&
            int.TryParse(parts[2], out int docToken))
        {
            var node = assembly.FindNodeByToken(docToken) ?? AssemblyTreeLookup.FindNodeByToken(assembly, docToken);
            if (node is not null && IsEntityNode(node))
                return await OpenEntityAsync(assembly, node, entityKind == CodeDocumentKind.IL ? DecompilerLanguage.IL : DecompilerLanguage.CSharp, recordHistory: true);
        }

        if (parts.Length >= 2 && parts[1] == "node")
        {
            string nodeKindText = parts.Length >= 3 ? parts[2] : "";
            string nodeName = string.Join("|", parts.Skip(Math.Min(parts.Length, 4)));
            var node = assembly.EnumerateAllNodes().FirstOrDefault(n =>
                string.Equals(n.Kind.ToString(), nodeKindText, StringComparison.OrdinalIgnoreCase) &&
                string.Equals(n.FullName ?? n.Name, nodeName, StringComparison.Ordinal));
            if (node is not null)
            {
                if (node.Kind == AssemblyNodeKind.Resource)
                    return await OpenResourceAsync(assembly, node, recordHistory: true);
                if (node.Kind is AssemblyNodeKind.Assembly or AssemblyNodeKind.Namespace or AssemblyNodeKind.Folder)
                    return await OpenSummaryAsync(assembly, node, recordHistory: true);
            }
        }

        if (entry.Token != 0)
        {
            var node = assembly.FindNodeByToken(entry.Token) ?? AssemblyTreeLookup.FindNodeByToken(assembly, entry.Token);
            if (node is not null && IsEntityNode(node))
            {
                var language = entry.DocumentKind.Equals(nameof(CodeDocumentKind.IL), StringComparison.OrdinalIgnoreCase)
                    ? DecompilerLanguage.IL
                    : DecompilerLanguage.CSharp;
                return await OpenEntityAsync(assembly, node, language, recordHistory: true);
            }
        }
        return null;
    }
}
