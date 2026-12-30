using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using DnSpy.App.Services;
using DnSpy.App.ViewModels;
using DnSpy.Core;

namespace DnSpy.App.Views;

public partial class MainWindow
{
    private Grid? _toolWindowPool;
    private readonly Dictionary<string, Control> _toolWindowContent = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ToolWindowSide, Control> _toolDockHosts = new();
    private bool _toolWindowHostsInitialized;

    private static string LocKey(string key, string fallback) => Localization.KeyText(key, fallback);

    private void RegisterToolWindowContent(string id, Control content)
    {
        if (string.IsNullOrWhiteSpace(id) || content is null)
            return;
        if (_toolWindowContent.TryGetValue(id, out var old) && !ReferenceEquals(old, content))
        {
            try { DetachFromParent(old); } catch { }
            if (_toolWindowPool is not null)
                _toolWindowPool.Children.Remove(old);
        }
        _toolWindowContent[id] = content;
        EnsureToolWindowPool();
        if (_toolWindowPool is not null && old is not null && !_toolWindowPool.Children.Contains(old))
        {
            try { DetachFromParent(old); old.IsVisible = false; _toolWindowPool.Children.Add(old); } catch { }
        }
    }

    private void RemoveToolWindowContent(string id)
    {
        if (!_toolWindowContent.TryGetValue(id, out var control))
            return;
        _toolWindowContent.Remove(id);
        try { DetachFromParent(control); } catch { }
        if (_toolWindowPool is not null)
            _toolWindowPool.Children.Remove(control);
        _vm?.RemoveExtensionToolWindow(id);
    }

    private void EnsureToolWindowHosts()
    {
        if (_toolWindowHostsInitialized)
            return;
        _toolWindowHostsInitialized = true;
        EnsureToolWindowPool();
        void Register(string id, Control? control)
        {
            if (control is null)
                return;
            _toolWindowContent[id] = control;
            DetachFromParent(control);
            control.IsVisible = false;
            if (_toolWindowPool is not null && !_toolWindowPool.Children.Contains(control))
                _toolWindowPool.Children.Add(control);
        }
        Register(MainWindowViewModel.ToolWindowIds.Explorer, ExplorerPanel);
        Register(MainWindowViewModel.ToolWindowIds.Search, SearchPanelHost);
        Register(MainWindowViewModel.ToolWindowIds.Analyzer, AnalyzerPanelHost);
        Register(MainWindowViewModel.ToolWindowIds.Output, OutputPanelHost);
        Register(MainWindowViewModel.ToolWindowIds.Repl, ReplPanelHost);
        Register(MainWindowViewModel.ToolWindowIds.ReplVb, ReplVbPanelHost);
        Register(MainWindowViewModel.ToolWindowIds.Debug, DebugPanelHost);
        Register(MainWindowViewModel.ToolWindowIds.Bookmarks, BookmarksPanelHost);
        Register(MainWindowViewModel.ToolWindowIds.StringReferences, StringSearcherPanelHost);
        if (BottomDockPanel is not null && BottomDockPanel.Parent is Panel bottomParent)
            bottomParent.Children.Remove(BottomDockPanel);
        if (BottomDockSplitter is not null && BottomDockSplitter.Parent is Panel splitParent)
            splitParent.Children.Remove(BottomDockSplitter);
    }

    private void EnsureToolWindowPool()
    {
        if (_toolWindowPool is not null)
            return;
        if (Content is Grid root)
        {
            _toolWindowPool = new Grid
            {
                Name = "ToolWindowPool",
                IsVisible = false,
                IsHitTestVisible = false,
                Width = 0,
                Height = 0,
            };
            root.Children.Add(_toolWindowPool);
        }
    }

    private static void DetachFromParent(Control control)
    {
        switch (control.Parent)
        {
            case Panel panel:
                panel.Children.Remove(control);
                break;
            case ContentControl contentControl when ReferenceEquals(contentControl.Content, control):
                contentControl.Content = null;
                break;
            case Decorator decorator when ReferenceEquals(decorator.Child, control):
                decorator.Child = null;
                break;
        }
    }

    private void MoveToolWindowContentToPool(Control control)
    {
        if (_toolWindowPool is null)
            return;
        if (ReferenceEquals(control.Parent, _toolWindowPool) && !control.IsVisible)
            return;
        DetachFromParent(control);
        control.IsVisible = false;
        if (!_toolWindowPool.Children.Contains(control))
            _toolWindowPool.Children.Add(control);
    }

    private void ApplyToolWindowDocks()
    {
        if (_vm is null || MainAreaGrid is null || DocumentArea is null)
            return;
        try
        {
            EnsureToolWindowHosts();
            var activeControls = new HashSet<Control>();
            // Keep DocumentArea attached in place: detaching and re-adding it makes the
            // TabGroup ContentControl re-instantiate its CodeDocumentView (stale view refs).
            foreach (var existing in MainAreaGrid.Children.Where(c => !ReferenceEquals(c, DocumentArea)).ToList())
                MainAreaGrid.Children.Remove(existing);
            if (!MainAreaGrid.Children.Contains(DocumentArea))
            {
                if (DocumentArea.Parent is Panel oldParent)
                    oldParent.Children.Remove(DocumentArea);
                MainAreaGrid.Children.Add(DocumentArea);
            }
            MainAreaGrid.RowDefinitions = new RowDefinitions("0,0,*,0,0");
            MainAreaGrid.ColumnDefinitions = new ColumnDefinitions("0,0,*,0,0");
            DocumentArea.RowDefinitions = new RowDefinitions("*");
            DocumentArea.ColumnDefinitions = new ColumnDefinitions("*");
            DocumentArea.Height = double.NaN;
            DocumentArea.Width = double.NaN;
            if (TabGroupGrid is not null)
            {
                Grid.SetRow(TabGroupGrid, 0);
                Grid.SetColumn(TabGroupGrid, 0);
            }

            var splitterBrush = this.TryFindResource("BorderBrushX", out var brush) ? brush as IBrush : null;
            var leftGroups = _vm.GetToolWindowGroups(ToolWindowSide.Left);
            var rightGroups = _vm.GetToolWindowGroups(ToolWindowSide.Right);
            var topGroups = _vm.GetToolWindowGroups(ToolWindowSide.Top);
            var bottomGroups = _vm.GetToolWindowGroups(ToolWindowSide.Bottom);

            var cols = new ColumnDefinitions();
            if (leftGroups.Count > 0)
            {
                cols.Add(new ColumnDefinition(new GridLength(Math.Max(60, _vm.GetToolWindowSideSize(ToolWindowSide.Left)), GridUnitType.Pixel)));
                cols.Add(new ColumnDefinition(new GridLength(5, GridUnitType.Pixel)));
            }
            else
            {
                cols.Add(new ColumnDefinition(new GridLength(0, GridUnitType.Pixel)));
                cols.Add(new ColumnDefinition(new GridLength(0, GridUnitType.Pixel)));
            }
            cols.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            if (rightGroups.Count > 0)
            {
                cols.Add(new ColumnDefinition(new GridLength(5, GridUnitType.Pixel)));
                cols.Add(new ColumnDefinition(new GridLength(Math.Max(60, _vm.GetToolWindowSideSize(ToolWindowSide.Right)), GridUnitType.Pixel)));
            }
            else
            {
                cols.Add(new ColumnDefinition(new GridLength(0, GridUnitType.Pixel)));
                cols.Add(new ColumnDefinition(new GridLength(0, GridUnitType.Pixel)));
            }
            MainAreaGrid.ColumnDefinitions = cols;

            var rows = new RowDefinitions();
            if (topGroups.Count > 0)
            {
                rows.Add(new RowDefinition(new GridLength(Math.Max(60, _vm.GetToolWindowSideSize(ToolWindowSide.Top)), GridUnitType.Pixel)));
                rows.Add(new RowDefinition(new GridLength(5, GridUnitType.Pixel)));
            }
            else
            {
                rows.Add(new RowDefinition(new GridLength(0, GridUnitType.Pixel)));
                rows.Add(new RowDefinition(new GridLength(0, GridUnitType.Pixel)));
            }
            rows.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
            if (bottomGroups.Count > 0)
            {
                rows.Add(new RowDefinition(new GridLength(5, GridUnitType.Pixel)));
                rows.Add(new RowDefinition(new GridLength(Math.Max(60, _vm.GetToolWindowSideSize(ToolWindowSide.Bottom)), GridUnitType.Pixel)));
            }
            else
            {
                rows.Add(new RowDefinition(new GridLength(0, GridUnitType.Pixel)));
                rows.Add(new RowDefinition(new GridLength(0, GridUnitType.Pixel)));
            }
            MainAreaGrid.RowDefinitions = rows;

            _toolDockHosts.Clear();
            void AddSide(ToolWindowSide side, IReadOnlyList<ToolWindowGroupViewModel> groups, int row, int column, int rowSpan, bool horizontal)
            {
                if (groups.Count == 0)
                    return;
                var host = BuildToolWindowSideHost(side, groups, splitterBrush, activeControls);
                Grid.SetRow(host, row);
                Grid.SetColumn(host, column);
                if (side == ToolWindowSide.Left)
                    Grid.SetRowSpan(host, 5);
                else if (side == ToolWindowSide.Right)
                    Grid.SetRowSpan(host, 5);
                _toolDockHosts[side] = host;
                MainAreaGrid.Children.Add(host);
            }

            AddSide(ToolWindowSide.Left, leftGroups, 0, 0, 5, false);
            if (leftGroups.Count > 0)
            {
                var splitter = CreateToolDockSplitter(GridResizeDirection.Columns, splitterBrush, ToolWindowSide.Left);
                Grid.SetRow(splitter, 0);
                Grid.SetRowSpan(splitter, 5);
                Grid.SetColumn(splitter, 1);
                MainAreaGrid.Children.Add(splitter);
            }
            AddSide(ToolWindowSide.Top, topGroups, 0, 2, 1, true);
            if (topGroups.Count > 0)
            {
                var splitter = CreateToolDockSplitter(GridResizeDirection.Rows, splitterBrush, ToolWindowSide.Top);
                Grid.SetRow(splitter, 1);
                Grid.SetColumn(splitter, 2);
                MainAreaGrid.Children.Add(splitter);
            }

            Grid.SetRow(DocumentArea, 2);
            Grid.SetColumn(DocumentArea, 2);
            if (!MainAreaGrid.Children.Contains(DocumentArea))
                MainAreaGrid.Children.Add(DocumentArea);

            if (bottomGroups.Count > 0)
            {
                var splitter = CreateToolDockSplitter(GridResizeDirection.Rows, splitterBrush, ToolWindowSide.Bottom);
                Grid.SetRow(splitter, 3);
                Grid.SetColumn(splitter, 2);
                MainAreaGrid.Children.Add(splitter);
            }
            AddSide(ToolWindowSide.Bottom, bottomGroups, 4, 2, 1, true);
            if (rightGroups.Count > 0)
            {
                var splitter = CreateToolDockSplitter(GridResizeDirection.Columns, splitterBrush, ToolWindowSide.Right);
                Grid.SetRow(splitter, 0);
                Grid.SetRowSpan(splitter, 5);
                Grid.SetColumn(splitter, 3);
                MainAreaGrid.Children.Add(splitter);
            }
            AddSide(ToolWindowSide.Right, rightGroups, 0, 4, 5, false);

            // Keep inactive tool-window views alive in the hidden pool so state/visual-tree
            // queries (automation, settings updates, bookmark panels) still see them.
            foreach (var control in _toolWindowContent.Values.ToList())
            {
                if (!activeControls.Contains(control))
                    MoveToolWindowContentToPool(control);
            }
        }
        catch
        {
            // Layout fallback is best effort; rendering must never break the shell.
        }
    }

    private GridSplitter CreateToolDockSplitter(GridResizeDirection direction, IBrush? brush, ToolWindowSide side)
    {
        var splitter = new GridSplitter
        {
            Name = "ToolWindowSplitter_" + side,
            ResizeDirection = direction,
            Background = brush ?? Brushes.Transparent,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
        };
        splitter.DragCompleted += (_, _) => CaptureToolDockSizesFromLayout();
        return splitter;
    }

    private Control BuildToolWindowSideHost(ToolWindowSide side, IReadOnlyList<ToolWindowGroupViewModel> groups, IBrush? splitterBrush, HashSet<Control> activeControls)
    {
        var vm = _vm!;
        var orientation = vm.GetToolWindowSideOrientation(side);
        bool stacked = orientation == TabGroupOrientation.Horizontal;
        var grid = new Grid
        {
            Background = this.TryFindResource("PanelBackgroundBrush", out var bg) ? bg as IBrush : Brushes.Transparent,
        };
        if (groups.Count == 1)
        {
            grid.RowDefinitions = new RowDefinitions("*");
            grid.ColumnDefinitions = new ColumnDefinitions("*");
            var host = BuildToolWindowGroupHost(groups[0], activeControls);
            Grid.SetRow(host, 0);
            Grid.SetColumn(host, 0);
            grid.Children.Add(host);
            return grid;
        }
        if (stacked)
        {
            grid.RowDefinitions = new RowDefinitions();
            for (int i = 0; i < groups.Count; i++)
            {
                if (i > 0)
                    grid.RowDefinitions.Add(new RowDefinition(new GridLength(4, GridUnitType.Pixel)));
                grid.RowDefinitions.Add(new RowDefinition(new GridLength(1, GridUnitType.Star)));
            }
            grid.ColumnDefinitions = new ColumnDefinitions("*");
            for (int i = 0; i < groups.Count; i++)
            {
                int row = i * 2;
                var host = BuildToolWindowGroupHost(groups[i], activeControls);
                Grid.SetRow(host, row);
                grid.Children.Add(host);
                if (i < groups.Count - 1)
                {
                    var splitter = new GridSplitter
                    {
                        ResizeDirection = GridResizeDirection.Rows,
                        Background = splitterBrush ?? Brushes.Transparent,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Stretch,
                    };
                    Grid.SetRow(splitter, row + 1);
                    grid.Children.Add(splitter);
                }
            }
        }
        else
        {
            grid.ColumnDefinitions = new ColumnDefinitions();
            for (int i = 0; i < groups.Count; i++)
            {
                if (i > 0)
                    grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(4, GridUnitType.Pixel)));
                grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(1, GridUnitType.Star)));
            }
            grid.RowDefinitions = new RowDefinitions("*");
            for (int i = 0; i < groups.Count; i++)
            {
                int column = i * 2;
                var host = BuildToolWindowGroupHost(groups[i], activeControls);
                Grid.SetColumn(host, column);
                grid.Children.Add(host);
                if (i < groups.Count - 1)
                {
                    var splitter = new GridSplitter
                    {
                        ResizeDirection = GridResizeDirection.Columns,
                        Background = splitterBrush ?? Brushes.Transparent,
                        HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Stretch,
                    };
                    Grid.SetColumn(splitter, column + 1);
                    grid.Children.Add(splitter);
                }
            }
        }
        return grid;
    }

    private Control BuildToolWindowGroupHost(ToolWindowGroupViewModel group, HashSet<Control> activeControls)
    {
        var vm = _vm!;
        var root = new Grid
        {
            RowDefinitions = new RowDefinitions("Auto,*"),
            Background = this.TryFindResource("PanelBackgroundBrush", out var bg) ? bg as IBrush : Brushes.Transparent,
        };
        var header = new Border
        {
            Background = this.TryFindResource("DockHeaderBackgroundBrush", out var hb) ? hb as IBrush : Brushes.Transparent,
            BorderBrush = this.TryFindResource("BorderBrushX", out var bb) ? bb as IBrush : Brushes.Transparent,
            BorderThickness = new Thickness(0, 0, 0, 1),
            MinHeight = 31,
            Padding = new Thickness(4, 0),
        };
        var headerGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        var tabStrip = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1 };
        foreach (var item in group.Items.ToList())
        {
            var tab = new Button();
            tab.Classes.Add("dock-tab");
            if (ReferenceEquals(item, group.ActiveItem))
                tab.Classes.Add("active");
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            var icon = IconProvider.Get(item.IconHint);
            if (icon is not null)
                content.Children.Add(new Image { Source = icon, Width = 14, Height = 14, VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(new TextBlock { Text = item.Title, FontSize = 12, VerticalAlignment = VerticalAlignment.Center });
            tab.Content = content;
            var capturedItem = item;
            var capturedGroup = group;
            tab.Click += (_, _) =>
            {
                if (_vm is null)
                    return;
                _vm.ActivateToolWindowGroup(capturedGroup);
                _vm.ActivateToolWindowItem(capturedItem);
            };
            tab.ContextMenu = BuildToolWindowContextMenu(capturedItem, capturedGroup);
            tabStrip.Children.Add(tab);
        }
        headerGrid.Children.Add(tabStrip);
        var close = new Button
        {
            Classes = { "toolbar", "icon-only" },
            Content = "✕",
            Padding = new Thickness(3),
            MinWidth = 22,
            MinHeight = 22,
            FontSize = 10,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Right,
            [ToolTip.TipProperty] = LocKey("HideToolWindowCommand", "Hide"),
        };
        close.Click += (_, _) =>
        {
            if (_vm?.ActiveToolWindowGroup?.ActiveItem is { } active)
                _vm.HideToolWindow(active.Id);
            else if (group.ActiveItem is { } activeItem)
                _vm?.HideToolWindow(activeItem.Id);
        };
        Grid.SetColumn(close, 1);
        headerGrid.Children.Add(close);
        header.Child = headerGrid;
        Grid.SetRow(header, 0);
        root.Children.Add(header);

        var contentHost = new Grid
        {
            Background = this.TryFindResource("PanelBackgroundBrush", out var cb) ? cb as IBrush : Brushes.Transparent,
        };
        Grid.SetRow(contentHost, 1);
        if (group.ActiveItem is { } active && _toolWindowContent.TryGetValue(active.Id, out var view))
        {
            DetachFromParent(view);
            view.IsVisible = true;
            view.HorizontalAlignment = HorizontalAlignment.Stretch;
            view.VerticalAlignment = VerticalAlignment.Stretch;
            Grid.SetRow(view, 0);
            Grid.SetColumn(view, 0);
            contentHost.Children.Add(view);
            activeControls.Add(view);
        }
        else
        {
            contentHost.Children.Add(new TextBlock
            {
                Text = group.ActiveItem?.Title ?? "",
                Margin = new Thickness(12),
                Foreground = this.TryFindResource("TextSecondaryBrush", out var fg) ? fg as IBrush : Brushes.Gray,
            });
        }
        root.Children.Add(contentHost);
        return root;
    }

    private ContextMenu BuildToolWindowContextMenu(ToolWindowItem item, ToolWindowGroupViewModel group)
    {
        var vm = _vm!;
        var menu = new ContextMenu();
        void Add(string header, Action action, bool enabled = true, KeyGesture? gesture = null)
        {
            var mi = new MenuItem { Header = header, IsEnabled = enabled };
            if (gesture is not null)
                mi.InputGesture = gesture;
            mi.Click += (_, _) => action();
            menu.Items.Add(mi);
        }
        MenuItem Sub(string header)
        {
            var mi = new MenuItem { Header = header };
            menu.Items.Add(mi);
            return mi;
        }
        void AddMove(MenuItem parent, Action<ToolWindowSide> move, ToolWindowSide current, bool groupMove)
        {
            foreach (var side in new[] { ToolWindowSide.Top, ToolWindowSide.Left, ToolWindowSide.Right, ToolWindowSide.Bottom })
            {
                var key = side switch
                {
                    ToolWindowSide.Top => "MoveTopCommand",
                    ToolWindowSide.Left => "MoveLeftCommand",
                    ToolWindowSide.Right => "MoveRightCommand",
                    _ => "MoveBottomCommand",
                };
                var fallback = side.ToString();
                var mi = new MenuItem
                {
                    Header = LocKey(key, fallback),
                    IsEnabled = side != current,
                };
                var capturedSide = side;
                mi.Click += (_, _) => move(capturedSide);
                parent.Items.Add(mi);
            }
        }

        Add(LocKey("HideToolWindowCommand", "_Hide"), () => vm.HideToolWindow(item.Id));
        Add(LocKey("HideAllToolWindowsCommand", "Hide All Tabs"), vm.HideAllToolWindows);
        var moveItem = Sub(LocKey("MoveToolWindowCommand", "_Move"));
        AddMove(moveItem, side => vm.MoveToolWindow(item.Id, side), item.Side, groupMove: false);
        var moveGroupItem = Sub(LocKey("MoveToolWindowGroupCommand", "Move _Group"));
        moveGroupItem.IsEnabled = group.Items.Count > 1 || vm.GetToolWindowGroups(group.Side).Count > 1;
        AddMove(moveGroupItem, side => vm.MoveToolWindowGroup(group, side), group.Side, groupMove: true);
        menu.Items.Add(new Separator());
        Add(LocKey("NewHorizontalTabGroupCommand", "New Horizontal Tab Group"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.NewToolWindowGroup(TabGroupOrientation.Horizontal);
        });
        Add(LocKey("NewVerticalTabGroupCommand", "New Vertical Tab Group"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.NewToolWindowGroup(TabGroupOrientation.Vertical);
        });
        Add(LocKey("MoveToNextTabGroupCommand", "Move to Next Tab Group"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.MoveToolWindowToNextGroupCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        Add(LocKey("MoveAllTabsToNextTabGroupCommand", "Move All to Next Tab Group"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.MoveAllToolWindowTabsToNextGroupCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        Add(LocKey("MoveToPreviousTabGroupCommand", "Move to Previous Tab Group"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.MoveToolWindowToPreviousGroupCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        Add(LocKey("MoveAllToPreviousTabGroupCommand", "Move All to Previous Tab Group"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.MoveAllToolWindowTabsToPreviousGroupCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        Add(LocKey("UseVerticalTabGroupsCommand", "Use Vertical Tab Groups"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.UseVerticalToolWindowGroupsCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        Add(LocKey("UseHorizontalTabGroupsCommand", "Use Horizontal Tab Groups"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.UseHorizontalToolWindowGroupsCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        menu.Items.Add(new Separator());
        Add(LocKey("CloseTabGroupCommand", "Close Tab Group"), () => vm.CloseToolWindowGroup(group),
            vm.GetToolWindowGroups(group.Side).Count > 1 || ToolWindowGroupsHasMoreThanOneSide(vm, group));
        Add(LocKey("CloseAllTabGroupsButThisCommand", "Close All Tab Groups But This"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.CloseAllToolWindowGroupsButThisCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        Add(LocKey("MoveTabGroupAfterNextTabGroupCommand", "Move Tab Group After Next Tab Group"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.MoveToolWindowGroupAfterNextCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        Add(LocKey("MoveTabGroupBeforePreviousTabGroupCommand", "Move Tab Group Before Previous Tab Group"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.MoveToolWindowGroupBeforePreviousCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        Add(LocKey("MergeAllTabGroupsCommand", "Merge All Tab Groups"), () =>
        {
            vm.ActivateToolWindowGroup(group);
            vm.MergeAllToolWindowGroupsCommand.Execute(null);
        }, vm.GetToolWindowGroups(group.Side).Count > 1);
        return menu;
    }

    private static bool ToolWindowGroupsHasMoreThanOneSide(MainWindowViewModel vm, ToolWindowGroupViewModel group)
    {
        // A sole side group can still be closed when it is not the last tool window overall or has tabs.
        return group.Items.Count >= 1;
    }

    private void CaptureToolDockSizesFromLayout()
    {
        if (_vm is null)
            return;
        try
        {
            foreach (var pair in _toolDockHosts)
            {
                var side = pair.Key;
                var control = pair.Value;
                if (!control.IsVisible || control.Bounds.Width <= 0 || control.Bounds.Height <= 0)
                    continue;
                double size = side is ToolWindowSide.Left or ToolWindowSide.Right ? control.Bounds.Width : control.Bounds.Height;
                if (size >= 40)
                    _vm.SetToolWindowSideSize(side, size);
            }
            var settings = _vm.SettingsService.Current;
            if (_toolDockHosts.TryGetValue(ToolWindowSide.Left, out var left) && left.IsVisible && left.Bounds.Width >= 120)
                settings.ExplorerWidth = left.Bounds.Width;
            if (_toolDockHosts.TryGetValue(ToolWindowSide.Right, out var right) && right.IsVisible && right.Bounds.Width >= 120 && !_toolDockHosts.ContainsKey(ToolWindowSide.Left))
                settings.ExplorerWidth = right.Bounds.Width;
            if (_toolDockHosts.TryGetValue(ToolWindowSide.Bottom, out var bottom) && bottom.IsVisible && bottom.Bounds.Height >= 60)
            {
                settings.BottomDockHeight = bottom.Bounds.Height;
                _vm.SetToolWindowSideSize(ToolWindowSide.Bottom, bottom.Bounds.Height);
            }
            if (_toolDockHosts.TryGetValue(ToolWindowSide.Top, out var top) && top.IsVisible && top.Bounds.Height >= 60)
                _vm.SetToolWindowSideSize(ToolWindowSide.Top, top.Bounds.Height);
        }
        catch
        {
            // Geometry capture is best effort.
        }
    }
}
