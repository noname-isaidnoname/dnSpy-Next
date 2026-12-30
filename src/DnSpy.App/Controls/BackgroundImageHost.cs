using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Metadata;
using DnSpy.App.Services;

namespace DnSpy.App.Controls;

/// <summary>Container that paints the configured background image for a target surface behind its child.</summary>
public sealed class BackgroundImageHost : Control
{
    public static readonly StyledProperty<BackgroundImageTarget> TargetProperty =
        AvaloniaProperty.Register<BackgroundImageHost, BackgroundImageTarget>(nameof(Target), BackgroundImageTarget.Default);

    public static readonly StyledProperty<IBrush?> BackgroundProperty =
        AvaloniaProperty.Register<BackgroundImageHost, IBrush?>(nameof(Background));

    private Control? _child;

    public BackgroundImageTarget Target
    {
        get => GetValue(TargetProperty);
        set => SetValue(TargetProperty, value);
    }

    public IBrush? Background
    {
        get => GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    [Content]
    public Control? Child
    {
        get => _child;
        set
        {
            if (ReferenceEquals(_child, value))
                return;
            if (_child is not null)
                LogicalChildren.Remove(_child);
            _child = value;
            if (_child is not null)
            {
                LogicalChildren.Add(_child);
                VisualChildren.Add(_child);
            }
            InvalidateMeasure();
            InvalidateVisual();
        }
    }

    public BackgroundImageHost()
    {
        ClipToBounds = true;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var child = _child;
        if (child is null)
            return default;
        child.Measure(availableSize);
        return child.DesiredSize;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        _child?.Arrange(new Rect(finalSize));
        return finalSize;
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        BackgroundImageService.Changed -= OnBackgroundImageChanged;
        BackgroundImageService.Changed += OnBackgroundImageChanged;
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        BackgroundImageService.Changed -= OnBackgroundImageChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnBackgroundImageChanged(object? sender, EventArgs e)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
            InvalidateVisual();
        else
            Avalonia.Threading.Dispatcher.UIThread.Post(InvalidateVisual);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == TargetProperty || change.Property == BackgroundProperty)
            InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;
        if (Background is { } background)
            context.FillRectangle(background, bounds);
        try { BackgroundImageService.Draw(context, bounds, Target); }
        catch { }
    }
}
