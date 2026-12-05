using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Flowy.App.Canvas;
using Flowy.Core;
using CorePt = Flowy.Core.Pt;

namespace Flowy.App;

/// <summary>
/// Focused overlay showing every connection between two shapes side by side with full communication pattern colours, marks, labels and payloads.
/// Twin of PairOverlay in ui/src/PairOverlay.tsx.
/// </summary>
internal sealed class PairOverlay : Grid
{
    private readonly Action _close;

    public PairOverlay(Model model, string view, string from, string to, Action close)
    {
        _close = close;
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Stretch;

        var lines = Navigation.ConnectionsOf(model, view, from, to);
        var ahead = lines.Where(l => !l.Back).ToList();
        var (leftId, rightId, flip) = ahead.Count == 0 ? (to, from, true) : (from, to, false);
        var leftName = Views.NameOf(model, leftId);
        var rightName = Views.NameOf(model, rightId);

        // Translucent backdrop: a press outside the card closes it.
        var backdrop = new Border { Background = new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)) };
        backdrop.PointerPressed += (_, e) =>
        {
            e.Handled = true;
            _close();
        };
        Children.Add(backdrop);

        var closeBtn = new Button { Classes = { "icon" } };
        Chrome.Fill(closeBtn, Icons.Close, null, "Close");
        ToolTip.SetTip(closeBtn, "Close (Esc)");
        closeBtn.Click += (_, _) => _close();

        var title = new TextBlock { Text = $"{leftName} and {rightName}", FontSize = 15, FontWeight = FontWeight.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        var headGrid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], Children = { title, closeBtn } };
        Grid.SetColumn(closeBtn, 1);
        var head = new Border { Padding = new Thickness(16, 12), BorderThickness = new Thickness(0, 0, 0, 1), Child = headGrid };
        head.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LineBrush"));

        var lanes = new StackPanel { Spacing = 14 };
        foreach (var (_, c, back) in lines)
        {
            var kind = Kinds.KindOf(c);
            var reverse = flip ? !back : back;
            var (endA, endB) = reverse ? (rightId, leftId) : (leftId, rightId);

            var labelText = string.IsNullOrEmpty(c.Label)
                ? new TextBlock { Text = "No label", FontSize = 12.5, FontStyle = FontStyle.Italic, Classes = { "muted" } }
                : new TextBlock { Text = c.Label, FontSize = 12.5, FontWeight = FontWeight.Medium, TextWrapping = TextWrapping.Wrap };
            var topRow = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 8, Margin = new Thickness(6, 0) };
            topRow.Children.Add(labelText);
            if (kind is not null)
            {
                var kindTag = new TextBlock { Text = Kinds.NameOf(kind), FontSize = 11, Classes = { "muted" }, VerticalAlignment = VerticalAlignment.Center };
                Grid.SetColumn(kindTag, 1);
                topRow.Children.Add(kindTag);
            }

            var row = new StackPanel { Spacing = 3, Children = { topRow, new PairArrow(Kinds.LookOf(c), kind, reverse) } };
            if ((c.From != endA || c.To != endB) && c.From is { } cf && c.To is { } ct)
                row.Children.Add(new TextBlock { Text = $"{Views.NameOf(model, cf)} → {Views.NameOf(model, ct)}", FontSize = 11, Classes = { "muted" }, Margin = new Thickness(6, 0) });
            var payloads = Payloads.OfConnection(model, c).Select(p => p.Name).Where(n => !string.IsNullOrEmpty(n)).ToList();
            if (payloads.Count > 0)
                row.Children.Add(new TextBlock { Text = $"Payloads: {string.Join(", ", payloads)}", FontSize = 11, Classes = { "muted" }, Margin = new Thickness(6, 0), TextWrapping = TextWrapping.Wrap });
            lanes.Children.Add(row);
        }

        var bodyGrid = new Grid
        {
            ColumnDefinitions = [new ColumnDefinition(168, GridUnitType.Pixel), new ColumnDefinition(GridLength.Star), new ColumnDefinition(168, GridUnitType.Pixel)],
            ColumnSpacing = 12,
            Margin = new Thickness(18, 20),
            Children = { EndCard(model, leftId), lanes, EndCard(model, rightId) },
        };
        Grid.SetColumn(lanes, 1);
        Grid.SetColumn(bodyGrid.Children[2], 2);
        var scroller = new ScrollViewer { Content = bodyGrid, MaxHeight = 480 };

        var stack = new StackPanel { Children = { head, scroller } };
        var kindsPresent = Kinds.All.Select(k => k.Id).Where(id => lines.Any(l => Kinds.KindOf(l.Connection) == id)).ToList();
        if (kindsPresent.Count > 0 && KindKeyView.Of(kindsPresent) is { } key)
        {
            var foot = new Border { Padding = new Thickness(16, 10, 16, 4), BorderThickness = new Thickness(0, 1, 0, 0), Child = key };
            foot.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LineBrush"));
            foot.Bind(Border.BackgroundProperty, this.GetResourceObservable("BgBrush"));
            stack.Children.Add(foot);
        }

        var card = new Border
        {
            Classes = { "card" },
            Width = 720,
            MaxWidth = 760,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Padding = new Thickness(0),
            Child = stack,
        };
        AutomationProperties.SetName(card, $"Communication between {leftName} and {rightName}");
        Children.Add(card);

        KeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            e.Handled = true;
            _close();
        };
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => closeBtn.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    private Control EndCard(Model model, string id)
    {
        var o = model.GetObject(id);
        var tile = Chrome.ObjectTile(model, o, 40);
        tile.HorizontalAlignment = HorizontalAlignment.Center;
        var name = new TextBlock { Text = Views.NameOf(model, id), FontSize = 14, FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
        var box = new StackPanel { Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { tile, name } };
        if (o?.Tech is { Length: > 0 } tech)
            box.Children.Add(new TextBlock { Text = tech, FontSize = 12, Classes = { "muted" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        var border = new Border { Padding = new Thickness(12, 16), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1.5), VerticalAlignment = VerticalAlignment.Center, Child = box };
        border.Bind(Border.BackgroundProperty, this.GetResourceObservable("BgBrush"));
        border.Bind(Border.BorderBrushProperty, this.GetResourceObservable("LineBrush"));
        return border;
    }

    /// <summary>Full-width horizontal arrow spanning between the two end cards in its kind's colour and marks.</summary>
    private sealed class PairArrow : Control
    {
        private readonly LineLook _look;
        private readonly string? _kind;
        private readonly bool _reverse;

        public PairArrow(LineLook look, string? kind, bool reverse)
        {
            _look = look;
            _kind = kind;
            _reverse = reverse;
            Height = 20;
            IsHitTestVisible = false;
            ActualThemeVariantChanged += (_, _) => InvalidateVisual();
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var w = Bounds.Width;
            if (w <= 12) return;
            var y = Height / 2;
            var x0 = 6.0;
            var x1 = w - 6.0;
            var (startX, endX, dir) = _reverse ? (x1, x0, -1.0) : (x0, x1, 1.0);
            var ink = AppTheme.Brush(this, KindMarks.BrushKey(_kind));
            var ground = AppTheme.Brush(this, "BoxBrush");
            const double thickness = 2;
            context.DrawLine(new Pen(ink, thickness, KindMarks.Dash(Kinds.Dashes(_look.Pattern), thickness), PenLineCap.Flat), new Point(startX, y), new Point(endX, y));
            var marks = KindKey.MarksOf(_look, false);
            if (marks.Tail is { } tail) KindMarks.Draw(context, tail, ink, ground, new CorePt(startX, y), new CorePt(-dir, 0));
            KindMarks.Draw(context, marks.Head, ink, ground, new CorePt(endX, y), new CorePt(dir, 0));
        }
    }
}
