using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Flowy.App.Canvas;
using Flowy.Core;

namespace Flowy.App;

/// <summary>The flow a step says its story continues in: its id and name, and whether it can play (it has steps, and its view opens).</summary>
internal sealed record LinkedFlow(string Id, string Name, bool Playable);

/// <summary>One step of the stop on show, as the card tells it. <c>Lane</c> is "" unless the stop is in a parallel group; <c>Outcome</c> is how its request ended, in the words of <see cref="Animations.OutcomeLine"/>.</summary>
internal sealed record PlayerStep(string Ends, string Text, string? Description, string Lane, LinkedFlow? Link, string? Outcome = null, bool IsChannel = false)
{
    /// <summary>What the step sends and what comes back (see <see cref="Payloads"/>), each a row that folds out; null when it names none, or one that is not there.</summary>
    public Payloads.Shown? Sends { get; init; }

    public Payloads.Shown? Reply { get; init; }

    /// <summary>The step's <c>code</c> as the file held it, drawn as its paths (see <see cref="SourceList"/>).</summary>
    public object? Code { get; init; }
}

/// <summary>
/// Everything the card shows: where the flow is (a stop of <c>Count</c>), the group the stop is in, the progress bar, the steps, the trail back, and the states on the canvas now (for the key), and <c>ChannelKinds</c> the kinds of channel open now (for the key below it).
/// <c>Changes</c> is the kind of change each cell of the progress bar carries (one for each of its cells, null for none), while a comparison has Show changes on.
/// </summary>
internal sealed record PlayerView(
    string FlowName, int Stop, int Count, string? Kind, Caption Caption, Progress Progress, bool ShowsPause, bool Moving, (string Name, int Step)? Trail, IReadOnlyList<PlayerStep> Steps,
    IReadOnlyList<StateMark>? States = null, IReadOnlyList<Change?>? Changes = null, IReadOnlyList<string>? ChannelKinds = null, bool Auto = false)
{
    /// <summary>The flow's <c>code</c> as the file held it, drawn at the foot of the card under Flow source.</summary>
    public object? Code { get; init; }
}

/// <summary>
/// The strip docked at the foot of the canvas while a flow plays, as wide as the room between the panels: which stop and the group it is in, who talks to whom and what
/// happens (the step, which the fold button hides), and one line of controls with the bar. Under <see cref="Narrow"/> wide the bar takes a row of its own.
/// </summary>
internal sealed class PlayerCard : Border
{
    public event Action? Back;
    public event Action? Next;
    public event Action? Stop;
    public event Action? Play;
    public event Action? Autoplay;
    /// <summary>Back on a step that moves: the step plays again from its start.</summary>
    public event Action? Replay;
    /// <summary>The bar is taken hold of, dragged to a stop and a fraction of the way through it, and let go of (see <see cref="Playback.ScrubStart"/>).</summary>
    public event Action? ScrubStart;
    public event Action<int, double>? ScrubTo;
    public event Action? ScrubEnd;
    /// <summary>A speed was chosen (one of <see cref="PlayerClock.Speeds"/>).</summary>
    public event Action<double>? Speed;

    /// <summary>The player's time: the cell of the stop on show fills as far as its motion has got, and the speed buttons show its speed.</summary>
    public PlayerClock? Clock { get; set; }

    /// <summary>A cell of the bar as the pointer finds it: its place on the card and the stop it stands for.</summary>
    internal readonly record struct CellBox(double X, double Y, double Width, double Height, int Stop);

    /// <summary>
    /// The cell under the pointer at (<paramref name="x"/>, <paramref name="y"/>), or the nearest one (a cell is four pixels high, so a drag strays off it), and how far
    /// along it the pointer is. Cells of another lane of a branch count too: a drag can go into any of them. The browser's bar (ui/src/Player.tsx) finds it the same way.
    /// </summary>
    internal static (int Stop, double Fraction)? CellAt(IReadOnlyList<CellBox> cells, double x, double y)
    {
        (int Stop, double Fraction, double Score)? best = null;
        foreach (var c in cells)
        {
            var dx = Math.Max(Math.Max(c.X - x, 0), x - (c.X + c.Width));
            var dy = Math.Max(Math.Max(c.Y - y, 0), y - (c.Y + c.Height));
            var score = dx * 4 + dy;
            if (best is null || score < best.Value.Score) best = (c.Stop, c.Width > 0 ? Math.Clamp((x - c.X) / c.Width, 0, 1) : 0, score);
        }
        return best is { } b ? (b.Stop, b.Fraction) : null;
    }

    private readonly List<(Control Hit, int Stop)> _cells = []; // the bar's cells as last built, for the pointer
    private Border? _fill; // the part of the stop on show's cell its motion has got through
    private IDisposable? _filling;
    private bool _dragging;
    /// <summary>The reader chose to open the flow a step continues in.</summary>
    public event Action<string>? OpenFlow;
    /// <summary>The reader chose to go back to the flow this one was opened from.</summary>
    public event Action? BackToFlow;

    /// <summary>A lane was picked in the lane list: go to this stop, the lane's first.</summary>
    public event Action<int>? GoTo;

    /// <summary>The reader chose Compare (the button is there only on the reader's own card).</summary>
    public event Action? CompareClicked;

    // Whether the legend is open. It stays as the reader left it for as long as the app runs, and every card shares it, so the two cards of a comparison never disagree.
    private static bool s_legend;
    // Whether the step is hidden, leaving the chips and the controls. Kept the same way as the legend.
    private static bool s_folded;

    /// <summary>A strip narrower than this puts the bar on a row of its own above the buttons, and Back, Next and Stop show only their icons. The browser's strip has the same (style.css).</summary>
    internal const double Narrow = 560;
    private readonly bool _inPane;
    private PlayerView? _shown;
    // The lane list of the stop on show, while it is open: it sits above the card's content, as the Compare flyout does.
    private IReadOnlyList<LaneRow>? _lanes;
    private string? _compareOff;

    /// <summary>
    /// <paramref name="inPane"/>: the card of one pane of a comparison. It never leaves its flow, so its Stop and Open flow are greyed out with the reason in their tooltips, it has no Compare button,
    /// and it sits closer to its pane's edge.
    /// </summary>
    public PlayerCard(bool inPane = false)
    {
        AreaStyles.Add(this, "Player");
        _inPane = inPane;
        Classes.Add("strip");
        HorizontalAlignment = HorizontalAlignment.Stretch;
        VerticalAlignment = VerticalAlignment.Bottom;
        IsVisible = false;
    }

    /// <summary>Why Compare is greyed out (it is the tooltip), or null when it is not. The card shows the button only on the reader's own card.</summary>
    public string? CompareOff
    {
        get => _compareOff;
        set
        {
            _compareOff = value;
            if (CompareButton is { } button)
            {
                button.IsEnabled = value is null;
                ToolTip.SetTip(button, value ?? "Compare with another flow (C)");
            }
        }
    }

    /// <summary>The Compare button now on the card, or null when there is none (no flow shows, or this is a pane's card).</summary>
    public Button? CompareButton { get; private set; }

    /// <summary>The flyout of the Compare button, shown above the card's content for as long as it is set. The card is rebuilt at every step, so it keeps hold of this and puts it back.</summary>
    public Control? Picker
    {
        get => _picker;
        set
        {
            _picker = value;
            if (_shown is { } again && IsVisible) Show(again);
        }
    }

    private Control? _picker;

    /// <summary>How soon a second click of Back goes to the step before, in ms. The browser's Back (ui/src/Player.tsx) waits the same.</summary>
    internal const long BackAgain = 2000;

    private long _lastBack = long.MinValue / 2;

    /// <summary>Back plays the step again, and a second click soon after goes to the step before; on a step that doesn't move it goes there at once.</summary>
    private void BackClicked(PlayerView v)
    {
        var now = Environment.TickCount64;
        var again = now - _lastBack < BackAgain;
        _lastBack = now;
        if (v.Moving && (!again || v.Stop == 0)) Replay?.Invoke();
        else Back?.Invoke();
    }

    /// <summary>What Back does on this stop: a step that moves plays again first.</summary>
    internal static string? BackTip(int stop, bool moving) =>
        !moving ? (stop == 0 ? "Nothing moves on this step" : null) : stop == 0 ? "Replay the step" : "Replay the step, twice for the one before";

    private Button Tool(string icon, string? text, Action click, bool enabled = true, string? name = null)
    {
        var button = new Button { IsEnabled = enabled };
        button.Classes.Add("tool");
        Chrome.Fill(button, icon, text, name);
        button.Click += (_, _) => click();
        return button;
    }

    /// <summary>The most lanes a branch's box draws a dot for; past that its words say how many. The browser's bar has the same (MOST_DOTS).</summary>
    private const int MostDots = 8;

    /// <summary>What a branch's box says: the lane on show of how many, how many lanes outside it, or "Only if" for a branch of one lane.</summary>
    internal static string BranchWords(IReadOnlyList<LaneRow> rows)
    {
        var on = rows.ToList().FindIndex(r => r.State == "on");
        return rows.Count <= 1 ? "Only if" : on >= 0 ? $"{on + 1} of {rows.Count}" : $"{rows.Count} lanes";
    }

    /// <summary>A dot for each lane, filled once it has played and half for the lane on show. For the eye only: the words beside it say the same.</summary>
    private static Control LaneDots(IReadOnlyList<LaneRow> rows)
    {
        var dots = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
        foreach (var r in rows)
        {
            var dot = new Border { Width = 5, Height = 5, CornerRadius = new CornerRadius(2.5), BorderThickness = new Thickness(1) };
            dot.Classes.Add("lanedot");
            dot.Classes.Add(r.State);
            if (r.State == "on") dot.Child = new Border { Width = 1.5, HorizontalAlignment = HorizontalAlignment.Left, Classes = { "half" } };
            dots.Children.Add(dot);
        }
        return dots;
    }

    /// <summary>
    /// How far a flow has got: a cell for each stop, filled up to the stop shown. A repeat or parallel group is boxed, with the line that says what it is at the
    /// foot of the box, and a box with an <c>until</c> is dashed (it may stop before its last time). A branch is a box too, however many lanes it has: the cells of
    /// the lane on show (the first lane outside the branch), which of how many it is, and a dot for each lane (see <see cref="Captions.LaneRows"/>); an "only if" is
    /// dashed. A cell says its lane and a group says what it means when you point at it.
    /// </summary>
    private Control Bar(Progress progress, int now, IReadOnlyList<Change?>? changes)
    {
        _cells.Clear();
        _fill = null;
        var here = progress.Cells.FirstOrDefault(c => c.Stop == now);
        // The cells by where they go, read once: looking each column up in every cell would cost the square of the steps, at every step of a long flow.
        var index = new Dictionary<Cell, int>(ReferenceEqualityComparer.Instance);
        var groupAt = new Dictionary<int, int>();
        var plainAt = new Dictionary<int, Cell>();
        var inGroup = new Dictionary<int, List<Cell>>();
        for (var n = 0; n < progress.Cells.Count; n++)
        {
            var c = progress.Cells[n];
            index.TryAdd(c, n);
            if (c.Group < 0) plainAt.TryAdd(c.Col, c);
            else
            {
                if (c.Row == 0) groupAt.TryAdd(c.Col, c.Group);
                if (!inGroup.TryGetValue(c.Group, out var list)) inGroup[c.Group] = list = [];
                list.Add(c);
            }
        }
        // What differs at a cell's stop: `changes` runs along the cells.
        Change? ChangeAt(Cell cell) => changes is not null && index.TryGetValue(cell, out var n) && n < changes.Count ? changes[n] : null;
        Control Cell(Cell cell)
        {
            var segment = new Border();
            segment.Classes.Add("seg");
            if (cell.Stop < now) segment.Classes.Add("done");
            if (cell.Stop == now)
            {
                // The stop on show fills from the left as far as its motion has got (see FollowFill).
                _fill = new Border { RenderTransformOrigin = new RelativePoint(0, 0.5, RelativeUnit.Relative), RenderTransform = new ScaleTransform(1, 1) };
                _fill.Classes.Add("fill");
                segment.Child = _fill;
            }
            var change = ChangeAt(cell);
            if (change is { } kind) segment.Classes.Add("chg-" + BoxControl.Word(kind));
            // A strip four pixels high is hard to point at, so each sits in a taller one that takes the pointer.
            var hit = new Border { Background = Brushes.Transparent, Padding = new Thickness(0, 2), Child = segment };
            _cells.Add((hit, cell.Stop));
            var title = string.Join(", ", new[] { cell.Title, change is { } named ? CompareUi.Name(named) : "" }.Where(t => t != ""));
            if (title != "") ToolTip.SetTip(hit, title);
            return hit;
        }
        var parts = new List<(int At, int Group)>();
        for (var col = 0; col < progress.Cols;)
        {
            var group = groupAt.TryGetValue(col, out var g) ? g : -1;
            parts.Add((col, group));
            col = group < 0 ? col + 1 : progress.Brackets[group].To + 1;
        }
        Grid Cells(Bracket b, IEnumerable<Cell> mine)
        {
            var cells = new Grid { ColumnSpacing = 3 };
            for (var c = 0; c <= b.To - b.From; c++) cells.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Star));
            foreach (var cell in mine)
            {
                var hit = Cell(cell);
                Grid.SetColumn(hit, cell.Col - b.From);
                cells.Children.Add(hit);
            }
            return cells;
        }
        var strip = new Grid { ColumnSpacing = 3, Margin = new Thickness(0, 4) };
        for (var i = 0; i < parts.Count; i++)
        {
            var (at, group) = parts[i];
            Control part;
            if (group < 0)
            {
                part = Cell(plainAt[at]);
                // At the top of its column, not centred in it: a box beside it is taller, and its line would otherwise sit lower or higher than this one.
                (part.VerticalAlignment, part.Margin) = (VerticalAlignment.Top, new Thickness(0));
            }
            else
            {
                var b = progress.Brackets[group];
                var branch = b.Kind == "branch";
                // A branch draws the cells of one lane: the lane on show, or the first outside the branch.
                var lanes = branch ? Captions.LaneRows(progress, group, now) : [];
                var row = branch && here is not null && here.Group == group ? here.Row : 0;
                var cells = Cells(b, branch ? inGroup[group].Where(c => c.Row == row) : inGroup[group]);
                var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(3, 0, 3, 2) };
                label.Children.Add(Icons.Make(Icons.ForKind(b.Kind), "chipicon", 11));
                label.Children.Add(new TextBlock { Text = branch ? BranchWords(lanes) : b.Text, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "muted" } });
                if (lanes.Count > 1 && lanes.Count <= MostDots) label.Children.Add(LaneDots(lanes));
                var box = new Rectangle();
                box.Classes.Add("box");
                if (b.Maybe || (branch && lanes.Count <= 1)) box.Classes.Add("maybe");
                // A box's strip is 7 down it and a plain one 4, so the box rises by the difference.
                part = new Grid { Margin = new Thickness(5, -3, 5, 0), VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, Children = { box, new StackPanel { Margin = new Thickness(5, 3, 5, 0), Children = { cells, label } } } };
                ToolTip.SetTip(part, b.Title);
            }
            strip.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(group < 0 ? 1 : progress.Brackets[group].To - progress.Brackets[group].From + 1, GridUnitType.Star)));
            Grid.SetColumn(part, i);
            strip.Children.Add(part);
        }
        return strip;
    }

    /// <summary>"1 step", "2 steps".</summary>
    private static string StepsWord(int n) => n == 1 ? "1 step" : $"{n} steps";

    /// <summary>The chip of a stop in a branch: the lane on show (cut with an ellipsis when long), which of how many, and a caret. It opens and closes the lane list.</summary>
    private Button LaneChip(IReadOnlyList<LaneRow> rows)
    {
        var on = Math.Max(0, rows.ToList().FindIndex(r => r.State == "on"));
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5 };
        content.Children.Add(Icons.Make(Icons.ForKind("branch"), "chipicon", 12));
        content.Children.Add(new TextBlock { Text = rows.Count > 0 ? rows[on].Name : "", MaxWidth = 240, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "lanename" } });
        content.Children.Add(new TextBlock { Text = $"{on + 1} of {rows.Count}", Classes = { "muted" } });
        content.Children.Add(Icons.Make(Icons.ChevronUp, "chipicon", 12));
        var chip = new Button { Content = content };
        chip.Classes.Add("lanechip");
        if (_lanes is not null) chip.Classes.Add("on");
        AutomationProperties.SetName(chip, "Lanes");
        ToolTip.SetTip(chip, "Lanes");
        chip.Click += (_, _) =>
        {
            _lanes = _lanes is null ? rows : null;
            if (_shown is { } again) Show(again);
        };
        return chip;
    }

    /// <summary>The list of every lane of the branch: a dot (filled once played, half for the lane on show), the name and how many steps. A row goes to the lane's first step.</summary>
    private Control LaneList(IReadOnlyList<LaneRow> rows)
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var r in rows)
        {
            var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
            dot.Classes.Add("lanedot");
            dot.Classes.Add(r.State);
            if (r.State == "on") dot.Child = new Border { Width = 2.5, HorizontalAlignment = HorizontalAlignment.Left, Classes = { "half" } };
            var steps = new TextBlock { Text = StepsWord(r.Steps), Classes = { "muted" }, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            DockPanel.SetDock(steps, Dock.Right);
            var name = new TextBlock { Text = r.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0) };
            var row = new Button { Content = new DockPanel { Children = { dot, steps, name } }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            row.Classes.Add("lanerow");
            if (r.State == "on") row.Classes.Add("on");
            AutomationProperties.SetName(row, r.Name);
            AutomationProperties.SetItemStatus(row, r.State == "on" ? "On" : r.State == "done" ? "Played" : "");
            var first = r.First;
            row.Click += (_, _) =>
            {
                _lanes = null;
                if (first >= 0) GoTo?.Invoke(first);
                else if (_shown is { } again) Show(again);
            };
            list.Children.Add(row);
        }
        var box = new Border { Child = new ScrollViewer { Content = list, MaxHeight = 8 * 32 + 8, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled }, Padding = new Thickness(4), CornerRadius = new CornerRadius(10), MaxWidth = 340, HorizontalAlignment = HorizontalAlignment.Left };
        box.Classes.Add("lanelist");
        return box;
    }

    /// <summary>Esc closes the lane list while it is open, ahead of the reader's own keys (which would stop the flow).</summary>
    private void EscapeLanes(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _lanes is null) return;
        e.Handled = true;
        _lanes = null;
        if (_shown is { } again) Show(again);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        TopLevel.GetTopLevel(this)?.AddHandler(KeyDownEvent, EscapeLanes, Avalonia.Interactivity.RoutingStrategies.Tunnel);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        TopLevel.GetTopLevel(this)?.RemoveHandler(KeyDownEvent, EscapeLanes);
        base.OnDetachedFromVisualTree(e);
    }

    /// <summary>What the chips, the bar and the labels on lines mean, in the words core gives it (see <see cref="Captions.Legend"/>).</summary>
    private static Control LegendBlock()
    {
        var rows = new StackPanel { Spacing = 6 };
        foreach (var row in Captions.Legend)
        {
            var title = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            if (row.Kind is not null) title.Children.Add(Icons.Make(Icons.ForKind(row.Kind), "chipicon", 13));
            title.Children.Add(new TextBlock { Text = row.Title, FontWeight = FontWeight.SemiBold, FontSize = 12.5 });
            var text = new SelectableTextBlock { Text = row.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(19, 0, 0, 0), Classes = { "muted" } };
            rows.Children.Add(new StackPanel { Children = { title, text } });
        }
        var box = new Border
        {
            Child = new ScrollViewer { Content = rows, MaxHeight = 190, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled },
            Padding = new Thickness(10, 8),
            CornerRadius = new CornerRadius(8),
        };
        box.Classes.Add("legend");
        return box;
    }

    /// <summary>A control that is greyed out says why when the pointer rests on it, since it does not take the pointer itself.</summary>
    private static void GreyedWith(Control control, string reason)
    {
        ToolTip.SetTip(control, reason);
        ToolTip.SetShowOnDisabled(control, true);
    }

    private Control Block(PlayerStep step, bool lane)
    {
        var block = new StackPanel { Spacing = lane ? 4 : 8 }; // a card for one step spaces its lines as it always did
        if (step.Lane != "")
        {
            var name = new TextBlock { Text = step.Lane };
            name.Classes.Add("lane");
            block.Children.Add(name);
        }
        block.Children.Add(new SelectableTextBlock { Text = step.Ends, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        block.Children.Add(new SelectableTextBlock { Text = step.Text, TextWrapping = TextWrapping.Wrap });
        if (step.Outcome is { } outcome)
        {
            // How the request ended: a fact the picture can't give, so it is text, with a mark beside it.
            var dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), VerticalAlignment = VerticalAlignment.Center };
            dot.Classes.Add(step.IsChannel ? "channeldot" : "outcomedot");
            var words = new SelectableTextBlock { Text = outcome, TextWrapping = TextWrapping.Wrap };
            words.Classes.Add(step.IsChannel ? "channelline" : "outcome");
            block.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { dot, words } });
        }
        // What the step sends and what comes back, folded away.
        if (step.Sends is { } sends) block.Children.Add(PayloadView.Row(sends, false, false, key => AppTheme.Brush(this, key)));
        if (step.Reply is { } reply) block.Children.Add(PayloadView.Row(reply, true, false, key => AppTheme.Brush(this, key)));
        if (!string.IsNullOrEmpty(step.Description))
        {
            var more = new MarkdownView(step.Description) { IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
            var header = new Button { Content = "▸ More" };
            header.Classes.Add("disclosure");
            header.Click += (_, _) =>
            {
                more.IsVisible = !more.IsVisible;
                header.Content = more.IsVisible ? "▾ More" : "▸ More";
            };
            block.Children.Add(new StackPanel { Children = { header, more } });
        }
        if (SourceList.Of(step.Code, "Step source", bare: true) is { } source) block.Children.Add(source);
        if (step.Link is { } link)
        {
            var open = Tool(Icons.Route, $"Open flow: {link.Name}", () => OpenFlow?.Invoke(link.Id), link.Playable && !_inPane);
            open.HorizontalAlignment = HorizontalAlignment.Left;
            if (_inPane) GreyedWith(open, "Not while comparing");
            block.Children.Add(open);
        }
        if (!lane) return block;
        var framed = new Border { Child = block, Padding = new Thickness(10, 0, 0, 0), BorderThickness = new Thickness(3, 0, 0, 0) };
        framed.Classes.Add("laneblock");
        return framed;
    }

    /// <summary>
    /// The button on the card that has the keyboard, by its name (Play and Pause are one button that changes), and whether Tab or an arrow brought it there; null when
    /// the keyboard is elsewhere.
    /// </summary>
    private (string? Name, bool Tabbed)? KeyboardOnButton()
    {
        if (!IsVisible || TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is not Button button || !this.IsVisualAncestorOf(button)) return null;
        var name = AutomationProperties.GetName(button);
        return (name is "Pause" ? "Play" : name, button.Classes.Contains(":focus-visible"));
    }

    /// <summary>
    /// The card was built again, so the button that had the keyboard is gone: the same one on the new card gets it, or the first that can be used. It gets it the way the
    /// old one had it: a button Tab came to keeps its focus ring and Space, and one that was clicked stays silent, as code focus is.
    /// </summary>
    private void RestoreKeyboard((string? Name, bool Tabbed) had)
    {
        var buttons = this.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyEnabled && b.IsEffectivelyVisible).ToList();
        var same = buttons.FirstOrDefault(b => AutomationProperties.GetName(b) is var n && (n == had.Name || (had.Name == "Play" && n == "Pause")));
        (same ?? buttons.FirstOrDefault())?.Focus(had.Tabbed ? NavigationMethod.Tab : NavigationMethod.Unspecified);
    }

    /// <summary>
    /// The card of every stop of the flow on show, for <see cref="Show"/> to keep the size of the tallest. <c>Key</c> is the same object for as long as those cards
    /// look the same (the flow, its stops and the model), so they are measured again only when it changes, or the card's width or the legend does.
    /// </summary>
    internal sealed record Every(object Key, Func<IReadOnlyList<PlayerView>> Views);

    /// <summary>The stops a card measures to keep the size of its tallest; a longer flow keeps the card as each stop draws it. The browser's card has the same.</summary>
    private const int ReserveMost = 300;

    /// <summary>
    /// The most room a card keeps for the part between its chips and its buttons: an ordinary stop is 100 to 180 tall, and the rest of a flow should not pay for one
    /// parallel stop with many lanes or a long description. A taller stop makes the card taller for that stop only. The browser's card has the same (RESERVE_BODY_MOST).
    /// </summary>
    private const double ReserveColumnMost = 180;

    private (object? Key, double Width, bool Legend) _reserveFor;
    private (double Top, double Column)? _reserve;
    private Every? _every; // the flow's cards, kept for the card's own rebuilds (the legend, the Compare flyout, a new width)

    /// <summary>
    /// The card at <paramref name="v"/>. With <paramref name="every"/> it is as tall as at its tallest stop, so its edge and its buttons stay put as the flow plays: the
    /// part above the buttons of every stop is built once out of sight and measured, and the tallest is kept. Left out, the cards of the last call are used.
    /// </summary>
    public void Show(PlayerView v, Every? every = null)
    {
        var keyboard = KeyboardOnButton();
        _shown = v;
        if (every is not null) _every = every;
        Reserve(_every);
        var (top, column) = Parts(v);
        if (_reserve is { } room)
        {
            top.MinHeight = room.Top;
            column.MinHeight = room.Column - top.Margin.Bottom;
        }
        Buttons(v, top, column, keyboard);
    }

    /// <summary>A card that gets wider or narrower (the window did) measures its stops again at the new width.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.WidthChanged && (e.PreviousSize.Width < Narrow) != (e.NewSize.Width < Narrow) && _shown is { } shown && (_every is null || _reserveFor.Key is null))
            Dispatcher.UIThread.Post(() =>
            {
                if (_shown == shown && IsVisible) Show(shown);
            });
        if (e.WidthChanged && _every is not null && _reserveFor.Key is not null && Math.Round(ContentWidth()) != _reserveFor.Width && _shown is { } v)
            Dispatcher.UIThread.Post(() =>
            {
                if (_shown == v && IsVisible) Show(v);
            });
    }

    /// <summary>The width the card's content gets: the card's own, once it has one, less its padding and border.</summary>
    private double ContentWidth() =>
        (Bounds.Width > 0 ? Bounds.Width : 520) - Padding.Left - Padding.Right - BorderThickness.Left - BorderThickness.Right;

    private void Reserve(Every? every)
    {
        if (every is null)
        {
            _reserve = null;
            _reserveFor = default;
            return;
        }
        var width = Math.Round(ContentWidth());
        var key = (every.Key, width, s_legend);
        if (_reserve is not null && _reserveFor.Equals(key)) return;
        _reserveFor = key;
        var views = every.Views();
        if (views.Count > ReserveMost)
        {
            _reserve = null;
            return;
        }
        // Each stop's parts are put on the card for a moment, so they take its styles, and measured at its width; the card on show is built after them.
        double tallestTop = 0, tallestColumn = 0;
        foreach (var view in views)
        {
            var (top, column) = Parts(view);
            var probe = new StackPanel { Children = { top, column } };
            Child = probe;
            probe.Measure(new Size(width, double.PositiveInfinity));
            tallestTop = Math.Max(tallestTop, top.DesiredSize.Height - top.Margin.Top - top.Margin.Bottom);
            tallestColumn = Math.Max(tallestColumn, Math.Min(column.DesiredSize.Height, ReserveColumnMost) + top.Margin.Bottom); // the gap over the column is the chips' margin, or the bar's own room
        }
        Child = null;
        _reserve = (tallestTop, tallestColumn);
    }

    private double? _playWidth;

    /// <summary>The width of the Play button saying Pause or Play, whichever is wider: both are put on the card for a moment and measured, once.</summary>
    private double PlayWidth()
    {
        if (_playWidth is { } known) return known;
        var pause = Tool(Icons.Pause, "Pause", () => { });
        var play = Tool(Icons.Play, "Play", () => { });
        var probe = new StackPanel { Orientation = Orientation.Horizontal, Children = { pause, play } };
        Child = probe;
        probe.Measure(Size.Infinity);
        Child = null;
        var widest = Math.Ceiling(Math.Max(pause.DesiredSize.Width, play.DesiredSize.Width));
        if (widest > 0) _playWidth = widest; // measured before the card has its styles, it is left to be measured again
        return widest;
    }

    /// <summary>What the strip shows of one stop above its controls: the trail back and the chips (<c>Top</c>), then the legend, the group's words, the keys and each step.</summary>
    private (StackPanel Top, StackPanel Column) Parts(PlayerView v)
    {
        var grouped = v.Progress.Brackets.Count > 0; // the legend explains groups, so a flow with none has no button
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        var column = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) }; // the state key's marks reach a little above their line, and the part scrolls, so it would cut them
        if (v.Trail is { } trail)
        {
            var back = Tool(Icons.ArrowLeft, $"Back to “{trail.Name}”, step {trail.Step}", () => BackToFlow?.Invoke());
            back.Classes.Add("trail");
            back.HorizontalAlignment = HorizontalAlignment.Stretch;
            back.HorizontalContentAlignment = HorizontalAlignment.Left;
            top.Children.Add(back);
        }
        var chips = new List<Control> { Chrome.Chip(v.FlowName, Icons.Play), Chrome.Chip($"Step {v.Stop + 1} of {v.Count}", null, "accent") };
        // A stop in a branch has the lane chip in place of the group's words: its lane, of how many, and the list of every lane.
        var branch = v.Kind == "branch" ? v.Progress.Cells.FirstOrDefault(c => c.Stop == v.Stop)?.Group ?? -1 : -1;
        if (branch >= 0) chips.Add(LaneChip(Captions.LaneRows(v.Progress, branch, v.Stop)));
        else if (v.Caption.Chip != "") chips.Add(Chrome.Chip(v.Caption.Chip, Icons.ForKind(v.Kind)));
        var head = new DockPanel { LastChildFill = true };
        var fold = Tool(s_folded ? Icons.ChevronUp : Icons.ChevronDown, null, () =>
        {
            s_folded = !s_folded;
            if (_shown is { } again) Show(again);
        }, name: s_folded ? "Show the step" : "Hide the step");
        fold.Classes.Add("legendbutton");
        ToolTip.SetTip(fold, s_folded ? "Show the step" : "Hide the step");
        DockPanel.SetDock(fold, Dock.Right);
        head.Children.Add(fold);
        if (grouped)
        {
            var help = Tool(Icons.Help, null, () =>
            {
                s_legend = !s_legend;
                if (_shown is { } again) Show(again);
            }, name: "Key");
            help.Classes.Add("legendbutton");
            if (s_legend) help.Classes.Add("on");
            ToolTip.SetTip(help, "Key");
            DockPanel.SetDock(help, Dock.Right);
            head.Children.Add(help);
        }
        CompareButton = null;
        if (!_inPane)
        {
            var compare = Tool(Icons.Columns, "Compare", () => CompareClicked?.Invoke(), _compareOff is null, name: "Compare");
            ToolTip.SetTip(compare, _compareOff ?? "Compare with another flow (C)");
            ToolTip.SetShowOnDisabled(compare, true);
            if (_picker is not null) compare.Classes.Add("pressed");
            DockPanel.SetDock(compare, Dock.Right);
            head.Children.Add(compare);
            CompareButton = compare;
        }
        head.Children.Add(Chrome.Chips([.. chips]));
        top.Children.Add(head);
        if (grouped && s_legend) column.Children.Add(LegendBlock());
        if (v.Caption.Text != "") column.Children.Add(new SelectableTextBlock { Text = v.Caption.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
        // The key: one mark for each state that is on the canvas now, drawn as it looks there.
        if (v.States is { Count: > 0 } && StateKey.Of(v.States) is { } key) column.Children.Add(key);
        if (v.ChannelKinds is { Count: > 0 } kinds) column.Children.Add(ChannelKey.Of(kinds));
        foreach (var step in v.Steps) column.Children.Add(Block(step, v.Steps.Count > 1));
        if (SourceList.Of(v.Code, "Flow source") is { } flowSource) column.Children.Add(flowSource);
        return (top, column);
    }

    /// <summary>The bar, which takes a click or a drag: its cells are four pixels high, so the part that takes the pointer reaches 8 more each way.</summary>
    private Control BarControl(PlayerView v)
    {
        var bar = new Border { Background = Brushes.Transparent, Child = Bar(v.Progress, v.Stop, v.Changes), Cursor = new Cursor(StandardCursorType.Hand), Padding = new Thickness(0, 8), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(bar, "Step");
        AutomationProperties.SetHelpText(bar, $"Step {v.Stop + 1} of {v.Count}");
        bar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            e.Pointer.Capture(this); // the card is rebuilt as the drag goes through the stops: the card, not the bar, keeps the pointer
            _dragging = true;
            // The cell under the pointer is read before the player holds: holding can rebuild the card (Pause becomes Play), and the new cells have no place yet.
            var at = e.GetPosition(this);
            var hit = CellAt(CellBoxes(), at.X, at.Y);
            ScrubStart?.Invoke();
            if (hit is { } cell) ScrubTo?.Invoke(cell.Stop, cell.Fraction);
            e.Handled = true;
        };
        return bar;
    }

    /// <summary>The line of controls under the step (Back, Play, Next, the bar, Autoplay, the speed, Stop), and the strip put together.</summary>
    private void Buttons(PlayerView v, StackPanel top, StackPanel column, (string? Name, bool Tabbed)? keyboard)
    {
        var narrow = Bounds.Width > 0 && Bounds.Width < Narrow;
        var stop = Tool(Icons.Close, narrow ? null : "Stop", () => Stop?.Invoke(), !_inPane, name: "Stop");
        if (_inPane) GreyedWith(stop, "Close the comparison to stop");
        stop.Margin = new Thickness(8, 0, 0, 0);
        var back = Tool(Icons.StepBack, narrow ? null : "Back", () => BackClicked(v), v.Stop > 0 || v.Moving, name: "Back");
        if (BackTip(v.Stop, v.Moving) is { } tip)
        {
            if (back.IsEnabled) ToolTip.SetTip(back, tip);
            else GreyedWith(back, tip);
        }
        var play = v.ShowsPause ? Tool(Icons.Pause, "Pause", () => Play?.Invoke()) : Tool(Icons.Play, "Play", () => Play?.Invoke());
        play.MinWidth = PlayWidth(); // as wide as its longer word, so the buttons after it stay put when it changes
        ToolTip.SetTip(play, v.ShowsPause ? "Pause (Space)" : "Play (Space)");
        var auto = Tool(Icons.Autoplay, null, () => Autoplay?.Invoke(), name: "Autoplay");
        auto.Classes.Add("auto");
        ToolTip.SetTip(auto, "Autoplay (A)");
        if (v.Auto)
        {
            auto.Classes.Add("on");
            AutomationProperties.SetItemStatus(auto, "On"); // the tint is not the only copy of it
        }
        var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { back, play, Tool(Icons.StepForward, narrow ? null : "Next", () => Next?.Invoke(), v.Stop < v.Count - 1, name: "Next") } };
        var speeds = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, Margin = new Thickness(8, 0, 0, 0) };
        speeds.Classes.Add("speed");
        ToolTip.SetTip(speeds, "Speed (S)");
        AutomationProperties.SetName(speeds, "Speed");
        foreach (var speed in PlayerClock.Speeds)
        {
            var words = speed.ToString("0.#", CultureInfo.InvariantCulture) + "×";
            var button = new Button { Content = new TextBlock { Text = words, VerticalAlignment = VerticalAlignment.Center, Classes = { "btntext" } } };
            button.Classes.Add("tool");
            button.Classes.Add("speed");
            AutomationProperties.SetName(button, words);
            button.Click += (_, _) => Speed?.Invoke(speed);
            if (Clock?.Rate == speed)
            {
                button.Classes.Add("on");
                AutomationProperties.SetItemStatus(button, "Chosen"); // the tint is not the only copy of which speed it is
            }
            speeds.Children.Add(button);
        }
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center, Children = { auto, speeds, stop } };
        // Wide: one line with the bar taking the room between the buttons. Narrow: the bar on a row of its own, the buttons under it.
        var bar = BarControl(v);
        var buttons = new Grid { Margin = new Thickness(0, 8, 0, 0), ColumnSpacing = 12 };
        if (narrow)
        {
            buttons.RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto)];
            buttons.ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)];
            Grid.SetColumnSpan(bar, 3);
            Grid.SetRow(left, 1);
            Grid.SetRow(right, 1);
            Grid.SetColumn(right, 2);
        }
        else
        {
            buttons.ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)];
            Grid.SetColumn(bar, 1);
            Grid.SetColumn(right, 2);
        }
        buttons.Children.Add(left);
        buttons.Children.Add(bar);
        buttons.Children.Add(right);
        // The flyout from the Compare button sits above the card's content. The last rebuild still holds it, so it is let go of before it is given a new place.
        Detach(_picker);
        // The card never grows past the canvas (or its pane, which sets MaxHeight): its name and its buttons stay, and what is between them scrolls.
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var middle = new ScrollViewer { Content = column, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        Control body = s_folded ? new DockPanel { Children = { top, buttons } } : new DockPanel { Children = { top, buttons, middle } };
        if (s_folded) top.Margin = new Thickness(0);
        // The lane list of a stop in a branch belongs to that stop: a step elsewhere closes it.
        if (_lanes is not null && v.Kind != "branch") _lanes = null;
        Control? above = _picker ?? (_lanes is { } lanes ? LaneList(lanes) : null);
        Child = above is null ? body : new StackPanel { Spacing = 10, Children = { above, body } };
        IsVisible = true;
        FollowFill();
        if (keyboard is { } had) Dispatcher.UIThread.Post(() => RestoreKeyboard(had));
    }

    /// <summary>Keeps the cell of the stop on show filled as far as the clock has got through its motion, on the clock's frames.</summary>
    private void FollowFill()
    {
        _filling?.Dispose();
        _filling = null;
        if (Clock is not { } clock || _fill is not { } fill) return;
        _filling = Anim.Follow(this, clock, () =>
        {
            var length = clock.Length;
            fill.RenderTransform = new ScaleTransform(length > 0 ? Math.Min(1, clock.Elapsed / length) : 1, 1);
            return length > 0 && clock.Elapsed < length;
        });
    }

    /// <summary>The cells of the bar where they are on the card now; ones not laid out yet (the card was just rebuilt) are left out.</summary>
    private List<CellBox> CellBoxes()
    {
        var boxes = new List<CellBox>();
        foreach (var (hit, stop) in _cells)
            if (hit.Bounds.Width > 0 && hit.TranslatePoint(default, this) is { } at) boxes.Add(new CellBox(at.X, at.Y, hit.Bounds.Width, hit.Bounds.Height, stop));
        return boxes;
    }

    private void DragTo(Point p)
    {
        if (CellAt(CellBoxes(), p.X, p.Y) is { } hit) ScrubTo?.Invoke(hit.Stop, hit.Fraction);
    }

    private void EndDrag()
    {
        if (!_dragging) return;
        _dragging = false;
        ScrubEnd?.Invoke();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_dragging) DragTo(e.GetPosition(this));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndDrag();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndDrag();
    }

    /// <summary>Lets go of a control the last build of the card put in a panel of its own, so the next build can give it a place.</summary>
    private static void Detach(Control? control)
    {
        if (control is not null && control.Parent is Panel panel) panel.Children.Remove(control);
    }

    public void Clear()
    {
        _every = null;
        _filling?.Dispose();
        _filling = null;
        Detach(_picker);
        IsVisible = false;
        Child = null;
        CompareButton = null;
    }
}
