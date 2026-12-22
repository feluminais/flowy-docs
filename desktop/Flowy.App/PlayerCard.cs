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
    /// <summary>The flow's id, used to reset per-flow UI state (custom height, Flow source expansion) when opening another flow.</summary>
    public string? FlowId { get; init; }

    /// <summary>The flow's <c>code</c> as the file held it, drawn at the foot of the card under Flow source.</summary>
    public object? Code { get; init; }

    /// <summary>Instant hover hint for each stop in the progress bar, indexed by stop number.</summary>
    public IReadOnlyList<string>? StepHints { get; init; }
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
    /// <summary>The bar of a paused player is dragged to a stop and a fraction of the way through it (see <see cref="Playback.ScrubTo"/>).</summary>
    public event Action<int, double>? ScrubTo;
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

    /// <summary>The reader folded or unfolded the step body.</summary>
    public event Action<bool>? FoldChanged;

    /// <summary>The reader dragged the card to a height, or put it back to its usual one (null).</summary>
    public event Action<double?>? HeightChanged;

    /// <summary>Starts at the height the card was dragged to last time, or at its usual one (null). It is kept inside what the window has room for when it is drawn.</summary>
    internal void RestoreHeight(double? height) => _userHeight = height;

    /// <summary>Restores the remembered folded state of the player strip.</summary>
    internal static void RestoreFolded(bool folded) => s_folded = folded;

    // Whether the legend is open. It stays as the reader left it for as long as the app runs, and every card shares it, so the two cards of a comparison never disagree.
    private static bool s_legend;
    // Whether the step is hidden, leaving the chips and the controls. Kept the same way as the legend.
    private static bool s_folded;

    /// <summary>A strip narrower than this puts the bar on a row of its own above the buttons, and Back, Next and Stop show only their icons. The browser's strip has the same (style.css).</summary>
    internal const double Narrow = 560;
    /// <summary>Default height of the player card when a flow opens: tall enough for ordinary steps without jumping.</summary>
    internal const double DefaultHeight = 230;
    /// <summary>Minimum height of the scrollable flow explanation area so it stays usable when resized down.</summary>
    internal const double MinBodyHeight = 56;

    private readonly bool _inPane;
    private PlayerView? _shown;
    // The branch Flyout currently open above its progress-bar button (null when closed), and which branch group it belongs to so a redraw on the same step keeps it open.
    private Flyout? _branchFlyout;
    private int? _branchGroup;
    private bool _rebuilding;

    /// <summary>The open flow-paths context window, if any (for tests).</summary>
    internal Flyout? OpenBranchFlyout => _branchFlyout is { IsOpen: true } f ? f : null;
    private string? _compareOff;
    private string? _flowKey;
    private double? _userHeight;
    private bool _flowSourceOpen = true;
    private Border? _bodyHost;
    private bool _resizing;
    private double _resizeStartY;
    private double _resizeStartHeight;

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

    /// <summary>What a branch's box says: which flow path is on show, how many flow paths outside it, or "Only if" for a branch of one path.</summary>
    internal static string BranchWords(IReadOnlyList<LaneRow> rows)
    {
        var on = rows.ToList().FindIndex(r => r.State == "on");
        return rows.Count <= 1 ? "Only if" : on >= 0 ? $"Path {on + 1} of {rows.Count}" : $"{rows.Count} paths";
    }

    /// <summary>Minimum height the player can be resized to, guaranteeing header, controls, and scrollable body.</summary>
    internal double MinPlayerHeight()
    {
        var narrow = Bounds.Width > 0 && Bounds.Width < Narrow;
        var chrome = narrow ? 124.0 : 96.0;
        return chrome + MinBodyHeight;
    }

    private double MaxPlayerHeight()
    {
        var min = MinPlayerHeight();
        if (!double.IsNaN(MaxHeight) && !double.IsInfinity(MaxHeight)) return Math.Max(min, MaxHeight);
        if (Parent is Control parent && parent.Bounds.Height > 0) return Math.Max(min, parent.Bounds.Height * 0.75);
        return Math.Max(min, 520);
    }

    /// <summary>Sets a user-chosen height for the current flow, clamped to the valid range.</summary>
    internal void ResizeTo(double height)
    {
        var min = MinPlayerHeight();
        var max = MaxPlayerHeight();
        _userHeight = Math.Clamp(height, min, max);
        ApplyBodyHeight();
    }

    internal void ResetHeight()
    {
        _userHeight = null;
        ApplyBodyHeight();
    }

    private void ApplyBodyHeight()
    {
        if (_bodyHost is null) return;
        if (s_folded)
        {
            _bodyHost.Height = double.NaN;
            _bodyHost.MinHeight = 0;
            return;
        }
        var min = MinPlayerHeight();
        var max = MaxPlayerHeight();
        if (_userHeight is { } custom)
        {
            var clamped = Math.Clamp(Math.Max(custom, min), min, max);
            _bodyHost.MinHeight = min;
            _bodyHost.Height = clamped;
        }
        else
        {
            var target = Math.Clamp(Math.Max(DefaultHeight, min), min, max);
            _bodyHost.Height = double.NaN;
            _bodyHost.MinHeight = target;
        }
    }

    /// <summary>
    /// How far a flow has got: a cell for each stop, filled up to the stop shown. A repeat or parallel group is boxed, with the line that says what it is at the
    /// foot of the box, and a box with an <c>until</c> is dashed (it may stop before its last time). A branch is a box too, however many lanes it has: the cells of
    /// the lane on show (the first lane outside the branch), which of how many it is, and a dot for each lane (see <see cref="Captions.LaneRows"/>); an "only if" is
    /// dashed. A cell says its lane and a group says what it means when you point at it.
    /// </summary>
    private Control Bar(Progress progress, int now, IReadOnlyList<Change?>? changes, IReadOnlyList<string>? stepHints, int? reopenBranch, out (Button Pick, Flyout Flyout)? reopenTarget)
    {
        reopenTarget = null;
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
            var hit = new Border { Background = Brushes.Transparent, Padding = new Thickness(0, 5), Child = segment };
            hit.Classes.Add("cellhit");
            _cells.Add((hit, cell.Stop));
            var hint = stepHints is not null && cell.Stop >= 0 && cell.Stop < stepHints.Count ? stepHints[cell.Stop] : "";
            var meta = string.Join(", ", new[] { cell.Title, change is { } named ? CompareUi.Name(named) : "" }.Where(t => t != ""));
            var title = hint != "" && meta != "" ? $"{hint}\n{meta}" : hint != "" ? hint : meta;
            if (title != "")
            {
                ToolTip.SetTip(hit, title);
                ToolTip.SetShowDelay(hit, 0);
                ToolTip.SetBetweenShowDelay(hit, 0);
            }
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
                // A branch draws the cells of one flow path: the path on show, or the first outside the branch.
                var lanes = branch ? Captions.LaneRows(progress, group, now) : [];
                var row = branch && here is not null && here.Group == group ? here.Row : 0;
                var cells = Cells(b, branch ? inGroup[group].Where(c => c.Row == row) : inGroup[group]);
                Control footer;
                if (branch && lanes.Count > 1)
                {
                    var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
                    label.Children.Add(Icons.Make(Icons.ForKind("branch"), "chipicon", 13));
                    label.Children.Add(new TextBlock { Text = BranchWords(lanes), FontSize = 12, FontWeight = FontWeight.Medium, TextTrimming = TextTrimming.CharacterEllipsis });
                    label.Children.Add(Icons.Make(Icons.ChevronUp, "chipicon", 12));
                    var pick = new Button { Content = label, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(2, 2, 2, 4) };
                    pick.Classes.Add("branchpick");
                    AutomationProperties.SetName(pick, "Flow paths");
                    ToolTip.SetTip(pick, "Choose flow path");
                    var groupIdx = group;
                    var flyout = new Flyout { Placement = PlacementMode.Top, ShowMode = FlyoutShowMode.Standard };
                    flyout.FlyoutPresenterClasses.Add("lanelist");
                    flyout.Content = LaneList(lanes, flyout);
                    flyout.Opened += (_, _) =>
                    {
                        pick.Classes.Add("on");
                        _branchFlyout = flyout;
                        _branchGroup = groupIdx;
                    };
                    flyout.Closed += (_, _) =>
                    {
                        pick.Classes.Remove("on");
                        if (_branchFlyout == flyout) _branchFlyout = null;
                        if (!_rebuilding && _branchGroup == groupIdx) _branchGroup = null;
                    };
                    Avalonia.Controls.Primitives.FlyoutBase.SetAttachedFlyout(pick, flyout);
                    pick.Click += (_, _) =>
                    {
                        if (flyout.IsOpen) flyout.Hide();
                        else flyout.ShowAt(pick);
                    };
                    if (reopenBranch == groupIdx) reopenTarget = (pick, flyout);
                    footer = pick;
                }
                else
                {
                    var label = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(3, 0, 3, 2) };
                    label.Children.Add(Icons.Make(Icons.ForKind(b.Kind), "chipicon", 11));
                    label.Children.Add(new TextBlock { Text = branch ? BranchWords(lanes) : b.Text, FontSize = 10.5, TextTrimming = TextTrimming.CharacterEllipsis, Classes = { "muted" } });
                    footer = label;
                }
                var box = new Rectangle();
                box.Classes.Add("box");
                if (b.Maybe || (branch && lanes.Count <= 1)) box.Classes.Add("maybe");
                // A box's strip is 7 down it and a plain one 4, so the box rises by the difference.
                part = new Grid { Margin = new Thickness(5, -3, 5, 0), VerticalAlignment = VerticalAlignment.Top, Background = Brushes.Transparent, Children = { box, new StackPanel { Margin = new Thickness(5, 3, 5, 0), Children = { cells, footer } } } };
                if (!(branch && lanes.Count > 1) && b.Title != "") ToolTip.SetTip(part, b.Title);
            }
            strip.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(group < 0 ? 1 : progress.Brackets[group].To - progress.Brackets[group].From + 1, GridUnitType.Star)));
            Grid.SetColumn(part, i);
            strip.Children.Add(part);
        }
        return strip;
    }

    /// <summary>"1 step", "2 steps".</summary>
    private static string StepsWord(int n) => n == 1 ? "1 step" : $"{n} steps";

    /// <summary>The context-window list of every flow path of the branch: a clean indicator dot for the active path, the name and how many steps. A row goes to the path's first step.</summary>
    private Control LaneList(IReadOnlyList<LaneRow> rows, Flyout flyout)
    {
        var list = new StackPanel { Spacing = 2 };
        foreach (var r in rows)
        {
            var dot = new Border { Width = 7, Height = 7, CornerRadius = new CornerRadius(3.5), BorderThickness = new Thickness(1), VerticalAlignment = VerticalAlignment.Center };
            dot.Classes.Add("lanedot");
            if (r.State == "on") dot.Classes.Add("on");
            var steps = new TextBlock { Text = StepsWord(r.Steps), Classes = { "muted" }, Margin = new Thickness(12, 0, 0, 0) };
            DockPanel.SetDock(dot, Dock.Left);
            DockPanel.SetDock(steps, Dock.Right);
            var name = new TextBlock { Text = r.Name, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(8, 0, 0, 0) };
            var row = new Button { Content = new DockPanel { Children = { dot, steps, name } }, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            row.Classes.Add("lanerow");
            if (r.State == "on") row.Classes.Add("on");
            AutomationProperties.SetName(row, r.Name);
            AutomationProperties.SetItemStatus(row, r.State == "on" ? "On" : "");
            var first = r.First;
            row.Click += (_, _) =>
            {
                flyout.Hide();
                if (first >= 0) GoTo?.Invoke(first);
            };
            list.Children.Add(row);
        }
        var scroll = new ScrollViewer { Content = list, MaxHeight = 8 * 32 + 8, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };
        AutomationProperties.SetName(scroll, "Flow paths");
        return scroll;
    }

    /// <summary>Esc closes the flow paths context window while it is open, ahead of the reader's own keys (which would stop the flow).</summary>
    private void EscapeLanes(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || _branchFlyout is not { IsOpen: true } flyout) return;
        e.Handled = true;
        flyout.Hide();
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

    private Control StoryBlock(PlayerStep step, bool lane)
    {
        var block = new StackPanel { Spacing = lane ? 4 : 6 };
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

    private Control? DetailsBlock(IReadOnlyList<PlayerStep> steps)
    {
        var items = new StackPanel { Spacing = 4 };
        var multi = steps.Count > 1;
        foreach (var step in steps)
        {
            var stepItems = new StackPanel { Spacing = 4 };
            // What the step sends and what comes back, folded away.
            if (step.Sends is { } sends) stepItems.Children.Add(PayloadView.Row(sends, false, false, key => AppTheme.Brush(this, key)));
            if (step.Reply is { } reply) stepItems.Children.Add(PayloadView.Row(reply, true, false, key => AppTheme.Brush(this, key)));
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
                stepItems.Children.Add(new StackPanel { Children = { header, more } });
            }
            if (SourceList.Of(step.Code, "Step source", bare: true, compact: true) is { } source) stepItems.Children.Add(source);
            if (stepItems.Children.Count == 0) continue;
            if (multi && step.Lane != "")
            {
                var name = new TextBlock { Text = step.Lane };
                name.Classes.Add("lane");
                items.Children.Add(name);
            }
            items.Children.Add(stepItems);
        }
        if (items.Children.Count == 0) return null;
        var head = new TextBlock { Text = "DETAILS" };
        head.Classes.Add("player-ref-head");
        return new StackPanel { Spacing = 4, Children = { head, items } };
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
    /// Kept for callers that pass every stop's view; sizing now uses <see cref="DefaultHeight"/> and user drag-resizing.
    /// </summary>
    internal sealed record Every(object Key, Func<IReadOnlyList<PlayerView>> Views);

    private Every? _every;

    /// <summary>
    /// The card at <paramref name="v"/>. With <paramref name="every"/> it is as tall as at its tallest stop, so its edge and its buttons stay put as the flow plays: the
    /// part above the buttons of every stop is built once out of sight and measured, and the tallest is kept. Left out, the cards of the last call are used.
    /// </summary>
    public void Show(PlayerView v, Every? every = null)
    {
        var keyboard = KeyboardOnButton();
        var key = v.FlowId ?? v.FlowName;
        var reopenBranch = _flowKey == key && _shown?.Stop == v.Stop ? _branchGroup : null;
        _rebuilding = true;
        _branchFlyout?.Hide();
        _branchFlyout = null;
        _rebuilding = false;
        if (reopenBranch is null) _branchGroup = null;
        if (_flowKey != key)
        {
            _flowKey = key;
            _flowSourceOpen = true;
        }
        _shown = v;
        if (every is not null) _every = every;
        var (top, legend, story, reference) = Parts(v);
        Buttons(v, top, legend, story, reference, keyboard);
    }

    /// <summary>A card that gets wider or narrower (the window did) updates its narrow layout and clamped height.</summary>
    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (e.WidthChanged && (e.PreviousSize.Width < Narrow) != (e.NewSize.Width < Narrow) && _shown is { } shown)
            Dispatcher.UIThread.Post(() =>
            {
                if (_shown == shown && IsVisible) Show(shown);
            });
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

    /// <summary>What the strip shows of one stop above its controls: the trail back and the chips (<c>Top</c>), optional legend, the story column (group words, keys, steps), and the reference column (step details and Flow source).</summary>
    private (StackPanel Top, Control? Legend, StackPanel Story, StackPanel? Reference) Parts(PlayerView v)
    {
        var grouped = v.Progress.Brackets.Count > 0; // the legend explains groups, so a flow with none has no button
        var top = new StackPanel { Spacing = 8, Margin = new Thickness(0, 0, 0, 8) };
        var story = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0) }; // the state key's marks reach a little above their line, and the part scrolls, so it would cut them
        if (v.Trail is { } trail)
        {
            var back = Tool(Icons.ArrowLeft, $"Back to “{trail.Name}”, step {trail.Step}", () => BackToFlow?.Invoke());
            back.Classes.Add("trail");
            back.HorizontalAlignment = HorizontalAlignment.Stretch;
            back.HorizontalContentAlignment = HorizontalAlignment.Left;
            top.Children.Add(back);
        }
        var chips = new List<Control> { Chrome.Chip(v.FlowName, Icons.Play), Chrome.Chip($"Step {v.Stop + 1} of {v.Count}", null, "accent") };
        // A stop in a branch shows the active path's name as a plain chip; the path chooser lives on the progress bar.
        var branch = v.Kind == "branch" ? v.Progress.Cells.FirstOrDefault(c => c.Stop == v.Stop)?.Group ?? -1 : -1;
        if (branch >= 0)
        {
            var rows = Captions.LaneRows(v.Progress, branch, v.Stop);
            var active = rows.FirstOrDefault(r => r.State == "on")?.Name ?? "";
            var chipText = active != "" ? active : v.Caption.Chip;
            if (chipText != "") chips.Add(Chrome.Chip(chipText, Icons.ForKind("branch")));
        }
        else if (v.Caption.Chip != "") chips.Add(Chrome.Chip(v.Caption.Chip, Icons.ForKind(v.Kind)));
        var head = new DockPanel { LastChildFill = true };
        var fold = Tool(s_folded ? Icons.ChevronUp : Icons.ChevronDown, null, () =>
        {
            s_folded = !s_folded;
            FoldChanged?.Invoke(s_folded);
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
        var legend = grouped && s_legend ? LegendBlock() : null;
        if (v.Caption.Text != "") story.Children.Add(new SelectableTextBlock { Text = v.Caption.Text, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
        // The key: one mark for each state that is on the canvas now, drawn as it looks there.
        if (v.States is { Count: > 0 } && StateKey.Of(v.States) is { } key) story.Children.Add(key);
        if (v.ChannelKinds is { Count: > 0 } kinds) story.Children.Add(ChannelKey.Of(kinds));
        foreach (var step in v.Steps) story.Children.Add(StoryBlock(step, v.Steps.Count > 1));
        var details = DetailsBlock(v.Steps);
        var flowSource = SourceList.Collapsible(v.Code, "Flow source", _flowSourceOpen, open =>
        {
            _flowSourceOpen = open;
            if (_shown is { } again) Show(again);
        }, compact: true);
        StackPanel? reference = null;
        if (details is not null || flowSource is not null)
        {
            reference = new StackPanel { Spacing = 10, Margin = new Thickness(0, 4, 0, 0) };
            if (details is not null) reference.Children.Add(details);
            if (flowSource is not null) reference.Children.Add(flowSource);
        }
        return (top, legend, story, reference);
    }

    /// <summary>The bar, which takes a click or a drag: during play a press starts the step from its beginning; while paused it seeks precisely.</summary>
    private Control BarControl(PlayerView v, int? reopenBranch, out (Button Pick, Flyout Flyout)? reopenTarget)
    {
        var bar = new Border { Background = Brushes.Transparent, Child = Bar(v.Progress, v.Stop, v.Changes, v.StepHints, reopenBranch, out reopenTarget), Cursor = new Cursor(StandardCursorType.Hand), Padding = new Thickness(0, 5), VerticalAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(bar, "Step");
        AutomationProperties.SetHelpText(bar, $"Step {v.Stop + 1} of {v.Count}");
        bar.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
            var at = e.GetPosition(this);
            var hit = CellAt(CellBoxes(), at.X, at.Y);
            if (Clock?.Paused == true)
            {
                e.Pointer.Capture(this); // the card is rebuilt as the drag goes through the stops: the card, not the bar, keeps the pointer
                _dragging = true;
                if (hit is { } cell) ScrubTo?.Invoke(cell.Stop, cell.Fraction);
            }
            else if (hit is { } cell)
            {
                if (cell.Stop == v.Stop) Replay?.Invoke();
                else GoTo?.Invoke(cell.Stop);
            }
            e.Handled = true;
        };
        return bar;
    }

    private Border ResizeSash()
    {
        var line = new Border
        {
            Height = 2,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center,
            IsHitTestVisible = false,
        };
        line.Classes.Add("playersash-line");
        var sash = new Border
        {
            Height = 10,
            Margin = new Thickness(0, -5, 0, 0),
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.SizeNorthSouth),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Top,
            ZIndex = 10,
            Child = line,
        };
        sash.Classes.Add("playersash");
        AutomationProperties.SetName(sash, "Resize flow player");
        ToolTip.SetTip(sash, "Drag to resize, double-click to reset");
        sash.PointerPressed += (_, e) =>
        {
            if (!e.GetCurrentPoint(sash).Properties.IsLeftButtonPressed || _bodyHost is null) return;
            if (e.ClickCount == 2)
            {
                ResetHeight();
                HeightChanged?.Invoke(null);
                e.Handled = true;
                return;
            }
            var root = TopLevel.GetTopLevel(this) as Visual ?? this;
            _resizing = true;
            _resizeStartY = e.GetPosition(root).Y;
            _resizeStartHeight = _bodyHost.Bounds.Height > 0 ? _bodyHost.Bounds.Height : DefaultHeight;
            sash.Classes.Add("drag");
            e.Pointer.Capture(sash);
            e.Handled = true;
        };
        sash.PointerMoved += (_, e) =>
        {
            if (!_resizing || _bodyHost is null) return;
            var root = TopLevel.GetTopLevel(this) as Visual ?? this;
            var delta = e.GetPosition(root).Y - _resizeStartY;
            ResizeTo(_resizeStartHeight - delta);
            e.Handled = true;
        };
        void EndResize(PointerEventArgs? e)
        {
            if (!_resizing) return;
            _resizing = false;
            sash.Classes.Remove("drag");
            e?.Pointer.Capture(null);
            HeightChanged?.Invoke(_userHeight);
        }
        sash.PointerReleased += (_, e) => EndResize(e);
        sash.PointerCaptureLost += (_, _) => EndResize(null);
        return sash;
    }

    /// <summary>The line of controls under the step (Back, Play, Next, the bar, Autoplay, the speed, Stop), and the strip put together.</summary>
    private void Buttons(PlayerView v, StackPanel top, Control? legend, StackPanel story, StackPanel? reference, (string? Name, bool Tabbed)? keyboard)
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
        var bar = BarControl(v, _branchGroup, out var reopenTarget);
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
        // The card never grows past the canvas (or its pane, which sets MaxHeight): its name, flow source and buttons stay, and what is between them scrolls.
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(buttons, Dock.Bottom);
        var dock = new DockPanel();
        dock.Children.Add(top);
        dock.Children.Add(buttons);
        if (s_folded)
        {
            top.Margin = new Thickness(0);
        }
        else
        {
            Control bodyContent;
            if (reference is not null)
            {
                var refBox = new Border { Child = reference };
                refBox.Classes.Add("player-ref");
                if (narrow)
                {
                    refBox.Classes.Add("stacked");
                    bodyContent = new StackPanel { Spacing = 0, Children = { story, refBox } };
                }
                else
                {
                    var cols = new Grid
                    {
                        ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Star)],
                        ColumnSpacing = 16,
                    };
                    cols.Classes.Add("player-columns");
                    Grid.SetColumn(story, 0);
                    Grid.SetColumn(refBox, 1);
                    cols.Children.Add(story);
                    cols.Children.Add(refBox);
                    bodyContent = cols;
                }
            }
            else
            {
                bodyContent = story;
            }
            if (legend is not null)
            {
                bodyContent = new StackPanel { Spacing = 8, Children = { legend, bodyContent } };
            }
            var middle = new ScrollViewer
            {
                Content = bodyContent,
                MinHeight = MinBodyHeight,
                HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
            };
            dock.Children.Add(middle);
        }
        var padded = new Border { Padding = new Thickness(16, 8, 16, 12), Child = dock };
        var frame = new Grid();
        frame.Children.Add(padded);
        if (!s_folded) frame.Children.Add(ResizeSash());
        _bodyHost = new Border { Child = frame };
        ApplyBodyHeight();
        Child = _picker is null ? _bodyHost : new StackPanel { Spacing = 6, Children = { _picker, _bodyHost } };
        IsVisible = true;
        if (reopenTarget is { } reopen) reopen.Flyout.ShowAt(reopen.Pick);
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

    private void EndDrag() => _dragging = false;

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
        _flowKey = null;
        _flowSourceOpen = true;
        _branchGroup = null;
        _branchFlyout?.Hide();
        _branchFlyout = null;
        _bodyHost = null;
        _filling?.Dispose();
        _filling = null;
        Detach(_picker);
        IsVisible = false;
        Child = null;
        CompareButton = null;
    }
}
