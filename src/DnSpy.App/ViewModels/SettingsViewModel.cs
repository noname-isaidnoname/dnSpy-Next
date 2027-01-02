using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using DnSpy.App.Services;

namespace DnSpy.App.ViewModels;

/// <summary>
/// A group or page node shown in the Settings dialog category tree. Pages carry a stable
/// <see cref="PageKey"/>; group nodes have <see cref="PageKey"/> null and only expand/collapse.
/// </summary>
public sealed class SettingsCategoryNode : ObservableObject
{
    private bool _isExpanded = true;
    private bool _isVisible = true;
    private bool _isSearchMatch;
    private string _searchQuery = "";

    public string Title { get; init; } = "";
    public string? PageKey { get; init; }
    public string IconHint { get; init; } = "";
    /// <summary>Classic settings ordering among siblings; built-in nodes default to 0.</summary>
    public double Order { get; set; }
    public Avalonia.Media.Imaging.Bitmap? Icon => string.IsNullOrEmpty(IconHint) ? null : Services.IconProvider.Get(IconHint);
    public ObservableCollection<SettingsCategoryNode> Children { get; } = new();
    public bool IsGroup => PageKey is null;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    /// <summary>True when the node survives the current Options search filter.</summary>
    public bool IsVisible
    {
        get => _isVisible;
        set => SetProperty(ref _isVisible, value);
    }

    /// <summary>True when a page/group matched the active Options search.</summary>
    public bool IsSearchMatch
    {
        get => _isSearchMatch;
        set => SetProperty(ref _isSearchMatch, value);
    }

    /// <summary>Current search query used to highlight matched substrings in the tree title.</summary>
    public string SearchQuery
    {
        get => _searchQuery;
        set => SetProperty(ref _searchQuery, value ?? "");
    }
}

/// <summary>
/// TextBlock used by the Options dialog category tree to highlight matched search substrings
/// without losing the modern theme colors.
/// </summary>
public sealed class SettingsHighlightTextBlock : TextBlock
{
    public static readonly StyledProperty<string?> FullTextProperty =
        AvaloniaProperty.Register<SettingsHighlightTextBlock, string?>(nameof(FullText), "");

    public static readonly StyledProperty<string?> QueryProperty =
        AvaloniaProperty.Register<SettingsHighlightTextBlock, string?>(nameof(Query), "");

    public static readonly StyledProperty<bool> IsMatchedProperty =
        AvaloniaProperty.Register<SettingsHighlightTextBlock, bool>(nameof(IsMatched), false);

    public SettingsHighlightTextBlock()
    {
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center;
    }

    public string? FullText
    {
        get => GetValue(FullTextProperty);
        set => SetValue(FullTextProperty, value);
    }

    public string? Query
    {
        get => GetValue(QueryProperty);
        set => SetValue(QueryProperty, value);
    }

    public bool IsMatched
    {
        get => GetValue(IsMatchedProperty);
        set => SetValue(IsMatchedProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == FullTextProperty || change.Property == QueryProperty || change.Property == IsMatchedProperty)
        {
            RebuildInlines();
            if (IsMatched)
                Foreground = new SolidColorBrush(ThemeManager.Current.Accent);
            else
                ClearValue(ForegroundProperty);
        }
    }

    private void RebuildInlines()
    {
        var text = FullText ?? "";
        var query = (Query ?? "").Trim();
        Inlines ??= new InlineCollection();
        Inlines.Clear();
        if (query.Length == 0)
        {
            Inlines.Add(new Run(text));
            return;
        }

        var terms = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (terms.Length == 0)
        {
            Inlines.Add(new Run(text));
            return;
        }

        var accent = new SolidColorBrush(ThemeManager.Current.Accent);
        int index = 0;
        while (index < text.Length)
        {
            int matchStart = -1;
            string? matchedTerm = null;
            for (int i = index; i < text.Length && matchStart < 0; i++)
            {
                foreach (var term in terms)
                {
                    if (term.Length > 0 && i + term.Length <= text.Length &&
                        string.Compare(text, i, term, 0, term.Length, StringComparison.OrdinalIgnoreCase) == 0)
                    {
                        matchStart = i;
                        matchedTerm = term;
                        break;
                    }
                }
            }
            if (matchStart < 0 || matchedTerm is null)
            {
                Inlines.Add(new Run(text[index..]));
                break;
            }
            if (matchStart > index)
                Inlines.Add(new Run(text[index..matchStart]));
            Inlines.Add(new Run(text.Substring(matchStart, matchedTerm.Length))
            {
                FontWeight = FontWeight.SemiBold,
                Foreground = accent,
            });
            index = matchStart + matchedTerm.Length;
        }
    }
}
