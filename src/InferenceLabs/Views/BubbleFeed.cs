using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace InferenceLabs;

/// <summary>
/// Explanations that pop in as the run produces output ("learning on the go").
/// Each bubble can point back at the console line that triggered it.
/// </summary>
public sealed class BubbleFeed : Border
{
    readonly StackPanel _stack = new() { Spacing = 8 };
    readonly ScrollViewer _sv;

    public BubbleFeed()
    {
        _sv = new ScrollViewer { Content = _stack, Padding = new Thickness(0, 0, 8, 0) };
        Child = _sv;
    }

    public int Count => _stack.Children.Count;

    public void Clear() => _stack.Children.Clear();

    public void Add(string kind, string title, string text, string? stamp = null, Action? onClick = null)
    {
        var (brush, icon) = Skin.Kind(kind);

        var iconBadge = new Border
        {
            Width = 26,
            Height = 26,
            CornerRadius = new CornerRadius(13),
            Background = brush,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = icon,
                FontSize = 14,
                FontWeight = FontWeight.Bold,
                Foreground = Skin.OnNv,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };

        var head = new DockPanel();
        if (stamp != null)
        {
            var st = Ui.T(stamp, 11.5, Skin.Dim, wrap: false);
            st.VerticalAlignment = VerticalAlignment.Top;
            st.Margin = new Thickness(8, 1, 0, 0);
            DockPanel.SetDock(st, Dock.Right);
            head.Children.Add(st);
        }
        head.Children.Add(Ui.T(title, 14, Skin.Ink, FontWeight.SemiBold));

        var body = new StackPanel { Spacing = 3, Children = { head } };
        if (!string.IsNullOrWhiteSpace(text)) body.Children.Add(Ui.T(text, 13.5, Skin.Soft));
        if (onClick != null) body.Children.Add(Ui.T("↳ show the line", 12, Skin.Dim));

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        grid.Children.Add(iconBadge);
        Grid.SetColumn(body, 1);
        body.Margin = new Thickness(10, 0, 0, 0);
        grid.Children.Add(body);

        var card = new Border
        {
            Background = Skin.CardHi,
            BorderBrush = brush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4, 14, 14, 14),
            Padding = new Thickness(10, 9),
            Child = grid,
            Opacity = 0,
            RenderTransform = new TranslateTransform(0, 14),
        };
        if (onClick != null)
        {
            card.Cursor = new Cursor(StandardCursorType.Hand);
            card.PointerPressed += (_, _) => onClick();
        }

        var tt = (TranslateTransform)card.RenderTransform;
        card.Transitions = new Transitions
        {
            new DoubleTransition { Property = Visual.OpacityProperty, Duration = TimeSpan.FromMilliseconds(380), Easing = new CubicEaseOut() },
        };
        tt.Transitions = new Transitions
        {
            new DoubleTransition { Property = TranslateTransform.YProperty, Duration = TimeSpan.FromMilliseconds(420), Easing = new CubicEaseOut() },
        };
        card.AttachedToVisualTree += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            card.Opacity = 1;
            tt.Y = 0;
        }, DispatcherPriority.Background);

        _stack.Children.Add(card);
        Dispatcher.UIThread.Post(() => _sv.ScrollToEnd(), DispatcherPriority.Background);
    }
}
