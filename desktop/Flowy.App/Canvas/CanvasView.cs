using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Flowy.Core;
using CorePt = Flowy.Core.Pt;

namespace Flowy.App.Canvas;

/// <summary>
/// The diagram of one view: boxes as controls on a stage that moves with the camera, the frame and lines drawn behind them in the same
/// camera. Wheel zooms about the pointer, dragging empty space pans, and the camera can fit the whole view or reveal one box.
/// </summary>
internal sealed class CanvasView : Border
{
    private const double DragSlop = 3;

    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);

    private readonly LaneStore _lanes = new(); // the one place a line's path is made: the layers below all ask it
    private readonly BackLayer _back;
    private readonly MotionLayer _motion;
    private readonly CardsLayer _cards = new(); // a recursion's pile of cards, under the boxes
    private readonly ChannelLayer _channels;
    private IReadOnlyList<OpenChannel> _open = []; // the channels the stop on show has left open, with the shapes they are on
    private readonly MarksLayer _marks = new();
    private readonly TrafficLayer _traffic = new();
    private Traffic? _load; // the load being shown, if the Performance panel is open
    private FailureOverlay? _failures; // the marks being shown, if the Failures tab is open
    private SideMarks? _changes; // a comparison's change marks for the flow drawn here, while Show changes is on
    private IReadOnlySet<string> _going = new HashSet<string>(); // the boxes the Used by panel says are about to be deleted
    private IReadOnlySet<string> _flagged = new HashSet<string>(); // the boxes its focused row names
    private IReadOnlyDictionary<string, StateMark> _states = new Dictionary<string, StateMark>(); // the states at the stop on show, by shape
    private IDisposable? _step;
    private readonly Avalonia.Controls.Canvas _stage = new();
    private readonly Grid _world = new() { RenderTransformOrigin = RelativePoint.TopLeft }; // the stage and the layers, which the camera moves together
    private Dictionary<string, BoxControl> _boxes = [];
    private string _boxesKey = "";
    // The boxes of the views left lately stay on the stage, hidden: putting a control on the stage is slow (its styles are matched then) and showing one is not, so a view
    // gone back to costs no new controls. The oldest go first, and no more than a few hundred boxes are kept.
    private readonly List<(string Key, Dictionary<string, BoxControl> Boxes)> _kept = [];
    private const int KeptViews = 8;
    private const int KeptBoxes = 300;
    private Scene? _scene;
    private Viewport _viewport = new(0, 0, 1);
    private IDisposable? _animation;
    private Padding _fitPadding = Camera.FitPadding(0, false);
    private bool _fitPlayer; // the last Fit left room for a player card
    private bool _fitOnResize = true;
    private bool _fitOnce; // the last Fit asked not to be repeated when the canvas is resized
    private Point? _pressedAt;
    private Viewport _pressedViewport;
    private bool _dragged;
    private string? _hoveredEdge;

    // Edit mode: a box dragged to a new place, or a line drawn from the handle under one box to another.
    private enum Gesture { None, Drag, Connect }

    private const double HandleZoneHeight = 18;
    private const double HandleZoneHalfWidth = 24;
    private Scene? _baseScene; // the scene as made, before any box was dragged
    private readonly Dictionary<string, CorePt> _moved = [];
    private Gesture _gesture;
    private string? _gestureBox;
    private Point _gestureStart;
    private Dictionary<string, CorePt> _gestureStarts = []; // every box the drag carries (one, or all the boxes picked), where each was
    private bool _gestureActive;
    private Line? _rubber;
    private IPointer? _pointer;
    private bool _editable;

    // Shift and drag on empty space draws a box round boxes to pick them, instead of panning.
    private bool _marqueeMode;
    private bool _marqueeActive;
    private List<string> _marqueeIds = [];
    private IPointer? _panPointer;
    private readonly Border _marquee = new()
    {
        Background = new SolidColorBrush(Color.FromArgb(36, 30, 144, 255)), BorderBrush = Brushes.DodgerBlue, BorderThickness = new Thickness(1),
        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top, IsHitTestVisible = false, IsVisible = false,
    };

    public event Action<string>? BoxClicked;
    /// <summary>A box was clicked with Ctrl, Cmd or Shift held in edit mode: it joins the boxes picked, or leaves them.</summary>
    public event Action<string>? BoxToggled;
    /// <summary>A box was drawn round boxes with Shift held and the pointer was let go: these are the boxes it took in (none: it took in nothing).</summary>
    public event Action<IReadOnlyList<string>>? BoxesPicked;
    /// <summary>A box was dragged and dropped: where every box of the view now is (top-left corners). The reader saves them.</summary>
    public event Action<IReadOnlyList<(string Id, double X, double Y)>>? BoxesMoved;
    /// <summary>A line was drawn from one box's handle to another box.</summary>
    public event Action<string, string>? ConnectRequested;
    public event Action<string>? BoxDoubleClicked;
    public event Action<string>? EdgeClicked;
    public event Action<string?>? EdgeHovered;
    public event Action? PaneClicked;

    /// <summary>A click on the outline round the level you are inside (or its name): a click on that system itself.</summary>
    public event Action? FrameClicked;

    /// <summary>The flow player's time on this canvas (see <see cref="PlayerClock"/>): a step's motion, its channels and the shapes' states are drawn from it.</summary>
    public PlayerClock Clock { get; }

    /// <summary>How far the lines of each pair are parted around the lit one while a flow plays, from the same clock (see <see cref="PartStore"/>).</summary>
    internal PartStore Parts { get; }

    public CanvasView()
    {
        _back = new BackLayer(_lanes);
        _motion = new MotionLayer(_lanes);
        _channels = new ChannelLayer(_lanes);
        Clock = new PlayerClock(timer: (ms, then) => Anim.Wait(this, ms, then));
        Clock.SetRate(PlayerClock.Kept);
        _channels.Clock = Clock;
        Parts = new PartStore(Clock, next => Anim.Frames(this, _ => { next(); return false; }));
        _back.Parts = Parts;
        _channels.Parts = Parts;
        Parts.Changed += () =>
        {
            _back.PartsChanged();
            _channels.Reroute();
        };
        AreaStyles.Add(this, "Canvas");
        ClipToBounds = true;
        Background = Brushes.Transparent;
        _world.Children.AddRange([_back, _cards, _stage, _traffic, _channels, _motion, _marks]);
        Child = new Grid { Children = { _world, _marquee, _kindKey, _dotHost } };
        Clock.Changed += () => CloseDotCard();
        SizeChanged += (_, _) => ArrangeKindKey();
    }

    // The key of the kinds the lines on show are drawn as, over the foot of the canvas (a compared pane has it at the top). Nothing when no line has a kind.
    private readonly Border _kindKey = new() { IsHitTestVisible = false, IsVisible = false, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Bottom, Classes = { "kindkey" } };
    private string _kindKeyFor = "";
    private double _kindKeyLeft = 60;
    private bool _kindKeyAtTop;
    private double _kindKeyLift;

    /// <summary>How far in from the left edge the key stands at the foot: clear of the zoom buttons, and of the navigator when it lies over the canvas.</summary>
    public double KindKeyLeft
    {
        get => _kindKeyLeft;
        set
        {
            _kindKeyLeft = value;
            ArrangeKindKey();
        }
    }

    /// <summary>Whether the key stands at the top left instead of the foot: a compared pane has its player card at the foot and its zoom buttons at the top right.</summary>
    public bool KindKeyAtTop
    {
        get => _kindKeyAtTop;
        set
        {
            _kindKeyAtTop = value;
            ArrangeKindKey();
        }
    }

    /// <summary>How high the player's strip at the foot is (0 when none shows): the key at the foot stands above it.</summary>
    public double KindKeyLift
    {
        get => _kindKeyLift;
        set
        {
            if (_kindKeyLift == value) return;
            _kindKeyLift = value;
            ArrangeKindKey();
        }
    }

    /// <summary>The key itself, for tests.</summary>
    internal Border KindKeyHost => _kindKey;

    /// <summary>The words in the key now, in order, for tests.</summary>
    internal IReadOnlyList<string> KindKeyWords { get; private set; } = [];

    /// <summary>A kind in the canvas key was clicked to isolate (or clear) its lines.</summary>
    public event Action<string?>? KindPicked;

    /// <summary>Whether communication patterns (kind colour and marks) are shown on all lines.</summary>
    public bool Patterns
    {
        get => _back.Patterns;
        set
        {
            if (_back.Patterns == value) return;
            _back.Patterns = value;
            if (_scene is not null) ShowKindKey(_scene);
        }
    }

    /// <summary>When set, only lines of this kind stay full strength and the rest dim.</summary>
    public string? FilterKind
    {
        get => _back.FilterKind;
        set
        {
            if (_back.FilterKind == value) return;
            _back.FilterKind = value;
            if (_scene is not null) ShowKindKey(_scene);
        }
    }

    private void ArrangeKindKey()
    {
        var width = Bounds.Width;
        _kindKey.VerticalAlignment = _kindKeyAtTop ? Avalonia.Layout.VerticalAlignment.Top : Avalonia.Layout.VerticalAlignment.Bottom;
        _kindKey.Margin = _kindKeyAtTop ? new Thickness(8, 8, 0, 0) : new Thickness(_kindKeyLeft, 0, 0, 16 + _kindKeyLift);
        if (width <= 0) return;
        _kindKey.MaxWidth = KindKeyMaxWidth(width, _kindKeyLeft, _kindKeyAtTop);
    }

    /// <summary>How wide the key may be on a canvas <paramref name="width"/> wide, standing <paramref name="left"/> in (past the navigator when it is open).</summary>
    internal static double KindKeyMaxWidth(double width, double left, bool atTop) =>
        atTop ? Math.Max(120, width - 8 - 60)
        : Math.Min(640, Math.Max(120, width - left - 16));

    /// <summary>Shows the key for the lines of <paramref name="scene"/>: one swatch and name for each kind drawn now. Built again only when that changes.</summary>
    private void ShowKindKey(Scene scene)
    {
        var visible = _back.Patterns ? scene.Edges : scene.Edges.Select(e => e.Flags.HasFlag(EdgeFlags.Active) ? e : e with { Look = null }).ToList();
        var (kinds, plain, stacked, inUse) = KindKey.OnScreen(visible);
        var picked = _back.FilterKind;
        var signature = $"{string.Join(',', kinds)}{(stacked ? "+stacked" : "")}{(inUse ? "+inuse" : "")}|pick:{picked}";
        if (signature == _kindKeyFor) return;
        _kindKeyFor = signature;
        var key = KindKeyView.Of(kinds, plain, stacked, inUse, picked, KindPicked is null ? null : id => KindPicked.Invoke(id));
        _kindKey.Child = key;
        _kindKey.IsVisible = key is not null;
        KindKeyWords = KindKeyView.Words(kinds, plain, stacked, inUse);
        ArrangeKindKey();
    }

    public Scene? Scene => _scene;

    /// <summary>Edit mode: boxes can be dragged and each has a handle to draw a connection from.</summary>
    public bool Editable
    {
        get => _editable;
        set
        {
            _editable = value;
            foreach (var box in _boxes.Values) box.SetEditable(value);
        }
    }

    /// <summary>The places boxes were dragged to are kept until the reader has saved them, so a box doesn't jump back while the files are written.</summary>
    public void ClearMoved()
    {
        if (_moved.Count == 0) return;
        _moved.Clear();
        if (_baseScene is not null) SetScene(_baseScene, LineStyle, _selected);
    }

    private List<string> _selected = [];

    public Viewport Viewport => _viewport;

    public string LineStyle { get; private set; } = "straight";

    public Flowy.Core.Rect? RectOf(string id) => _scene?.Boxes.FirstOrDefault(b => b.Id == id) is { } b ? b.Rect : null;

    /// <summary>The box control with this id, for keyboard focus and tests.</summary>
    public Control? BoxControlFor(string id) => _boxes.GetValueOrDefault(id);

    /// <summary>Whether a step's animation is running.</summary>
    public bool StepMoving { get; private set; }

    private (string Id, int Depth)? _resting;

    /// <summary>
    /// The recursion whose counter is on screen at rest: set when a recursion step starts (even when motion is reduced, which draws nothing else),
    /// kept when its motion ends, and cleared by <see cref="StopStep"/> when the step changes or the flow stops.
    /// </summary>
    internal (string Id, int Depth)? Resting => _resting;

    /// <summary>
    /// Makes the resting counter match the step now showing. A reload can change the step's tag or depth without changing which step it is, and the
    /// motion is not started again for the same step, so the reader calls this every time it refreshes.
    /// </summary>
    internal void SetResting((string Id, int Depth)? now)
    {
        if (Nullable.Equals(_resting, now)) return;
        _resting = now;
        _motion.SetRest(now is { } r ? RectOf(r.Id) : null, now?.Depth ?? 0);
    }

    /// <summary>Where the resting counter's box is in the scene on screen now, so a reload that moves the box moves the counter with it.</summary>
    internal Flowy.Core.Rect? RestingRect => _resting is { } r ? RectOf(r.Id) : null;

    /// <summary>Every beat of the steps now playing, for the tests.</summary>
    internal IReadOnlyList<Beat> PlayingBeats => _motion.AllBeats;

    /// <summary>The beats of the playing steps that are drawn at the moment shown, for the tests.</summary>
    internal IReadOnlyList<Beat> DrawnBeats => _motion.DrawnBeats;

    /// <summary>Draws the playing steps as they are <paramref name="t"/> ms in, for the tests: a step plays on frames, which a test can't hold still.</summary>
    internal void ShowMotionAt(double t) => _motion.Show(t);

    /// <summary>
    /// Plays a step's animation over the canvas: a pipe along the line from one box to the other, something running through it, and the
    /// boxes reacting. <paramref name="done"/> is called once when it has finished, and not if <see cref="StopStep"/> or another call cuts
    /// it off. Returns false, and draws nothing, when motion is reduced or an end isn't on screen.
    /// </summary>
    public bool PlayStep(StepAnimation animation, string from, string to, bool afterLanding, Action? done) =>
        PlaySteps([new StepRun(animation, from, to, afterLanding)], done);

    /// <summary>
    /// Who takes an intercepted request, as this view can draw it: the id of the box that stands for the shape on the canvas, or a name for a party that is not on it
    /// (drawn as a dashed marker).
    /// </summary>
    public sealed record TakenBy(string? Node = null, string? Name = null);

    /// <summary>
    /// One step of a stop to play: its animation, its two boxes, whether the stop before it ended at its source, and who takes it if it is intercepted. Where a project draws a line for each
    /// connection, <c>Strand</c> and <c>Slot</c> are the line it rides, and <c>Lit</c> how lit each line of that pair is once the pair has parted around the lit ones (see <see cref="FlowStage.PartsAt"/>):
    /// what runs along the line is laid out on it as it stands then.
    /// </summary>
    public sealed record StepRun(StepAnimation Animation, string From, string To, bool AfterLanding, TakenBy? By = null, Payloads.Shown? Sends = null, Payloads.Shown? Reply = null, string? Strand = null, LaneSlot? Slot = null,
        IReadOnlyList<double>? Lit = null);

    /// <summary>
    /// The stop of <paramref name="flow"/> at <paramref name="stop"/> (null for none) is on show: the lines of the pairs it rides open away from the lit lines, as <paramref name="plans"/> (from
    /// <see cref="FlowStage.PartsAt"/>) say, by the player's clock. Called once the clock has begun the stop, before its motion plays.
    /// </summary>
    internal void PartStop(string? flow, int stop, IReadOnlyDictionary<string, PartPlan> plans) => Parts.Set(flow, stop, plans, MotionSettings.Reduced);

    // The payload card on a paused dot (see DotCard): the steps playing, whose dots the pointer can find, the card, and the moment before it goes once the pointer has left.
    private const double DotSlack = 6;
    private const int DotGrace = 200;
    private readonly Avalonia.Controls.Canvas _dotHost = new();
    private IReadOnlyList<StepRun> _playingRuns = [];
    private DotCard? _dotCard;
    private (int Run, string? Tone, int Dot)? _dotOpen; // which dot the card is beside: a burst's dots are all of one run
    private IDisposable? _dotLeaving;

    /// <summary>What the payload card keeps clear of, in this canvas's own coordinates: the player card and the side panel.</summary>
    public Func<IReadOnlyList<Avalonia.Rect>>? Avoid { get; set; }

    /// <summary>The payload card on show, if any.</summary>
    internal DotCard? DotCardNow => _dotCard;

    /// <summary>Where the dots are on screen while the player is paused, every dot of the steps playing; none while it plays.</summary>
    internal IReadOnlyList<Avalonia.Rect> DotsOnScreen => Clock.Paused ? [.. _motion.Dots.Select(d => DotBox(d.X, d.Y, d.HalfWidth, d.HalfHeight))] : [];

    private Avalonia.Rect DotBox(double x, double y, double halfWidth, double halfHeight)
    {
        var middle = _viewport.ToScreen(new CorePt(x, y));
        return new Avalonia.Rect(middle.X - halfWidth * _viewport.Zoom, middle.Y - halfHeight * _viewport.Zoom, 2 * halfWidth * _viewport.Zoom, 2 * halfHeight * _viewport.Zoom);
    }

    /// <summary>
    /// What the pointer at <paramref name="at"/> does to the payload card: on the card it stays; on a dot that carries a payload, while paused, that dot's card shows
    /// beside it; anywhere else the card goes after a moment. Returns whether the pointer is on the card.
    /// </summary>
    internal bool HoverDotAt(Point at)
    {
        if (_dotCard is { } open && new Avalonia.Rect(Avalonia.Controls.Canvas.GetLeft(open), Avalonia.Controls.Canvas.GetTop(open), open.Bounds.Width, open.Bounds.Height).Contains(at))
        {
            StayDot();
            return true;
        }
        if (Clock.Paused)
        {
            var dots = _motion.Dots;
            for (var i = 0; i < dots.Count; i++)
            {
                var d = dots[i];
                var box = DotBox(d.X, d.Y, d.HalfWidth, d.HalfHeight);
                if (!box.Inflate(DotSlack).Contains(at) || d.Run >= _playingRuns.Count) continue;
                var back = d.Tone == "reply";
                if ((back ? _playingRuns[d.Run].Reply : _playingRuns[d.Run].Sends) is not { } shown) continue;
                ShowDot(box, shown, back, (d.Run, d.Tone, i));
                return false;
            }
        }
        LeaveDot();
        return false;
    }

    private void ShowDot(Avalonia.Rect dot, Payloads.Shown shown, bool back, (int Run, string? Tone, int Dot) which)
    {
        StayDot();
        if (_dotCard is not null && _dotOpen == which) return;
        CloseDotCard();
        var card = new DotCard(shown, back, key => AppTheme.Brush(this, key));
        _dotHost.Children.Add(card);
        card.Measure(new Size(MotionMath.Card.Width, MotionMath.Card.Height));
        static Flowy.Core.Rect Core(Avalonia.Rect r) => new(r.X, r.Y, r.Width, r.Height);
        var spot = MotionMath.CardSpot(Core(dot), (card.DesiredSize.Width, card.DesiredSize.Height), new Flowy.Core.Rect(0, 0, Bounds.Width, Bounds.Height), [.. (Avoid?.Invoke() ?? []).Select(Core)]);
        Avalonia.Controls.Canvas.SetLeft(card, spot.X);
        Avalonia.Controls.Canvas.SetTop(card, spot.Y);
        (_dotCard, _dotOpen) = (card, which);
    }

    private void StayDot()
    {
        _dotLeaving?.Dispose();
        _dotLeaving = null;
    }

    private void LeaveDot()
    {
        if (_dotCard is null || _dotLeaving is not null) return;
        _dotLeaving = Anim.Wait(this, DotGrace, () => CloseDotCard());
    }

    /// <summary>Takes the payload card away; false when there was none. Play, a jump, a new step, a pan or a zoom and Esc all do.</summary>
    public bool CloseDotCard()
    {
        StayDot();
        if (_dotCard is null) return false;
        _dotHost.Children.Remove(_dotCard);
        (_dotCard, _dotOpen) = (null, null);
        return true;
    }

    /// <summary>
    /// Plays the steps of a stop together on one clock, each as a pipe between its boxes with something running through it and the boxes
    /// reacting. A box several steps squash takes the largest squash. <paramref name="done"/> is called once when the longest has finished,
    /// and not if <see cref="StopStep"/> or another call cuts it off. Returns false, and moves nothing, when motion is reduced or no step has
    /// both its ends on screen; a step with an end off screen is left out. When motion is reduced the marks an outcome leaves (a cross, a bar,
    /// a clock, a marker, the reason) are still drawn, and when a step has finished they stay until it is left.
    /// </summary>
    public bool PlaySteps(IReadOnlyList<StepRun> runs, Action? done)
    {
        StopStep();
        // A recursion's counter shows from the start and stays when its motion ends, even when motion is reduced and nothing else is drawn.
        if (runs.FirstOrDefault(r => r.Animation.Kind == "recurse" && RectOf(r.From) is not null) is { } recursion)
        {
            _resting = (recursion.From, recursion.Animation.Depth ?? Animations.DepthDefault);
            _motion.SetRest(RectOf(recursion.From), _resting.Value.Depth);
        }
        var outline = (string id) => _scene!.Boxes.First(x => x.Id == id) is { } box ? Look.DefOf(box.Object).Edge : null; // the pipe meets each shape on its outline, as the line does
        var shape = (string id) => _scene!.Boxes.First(x => x.Id == id) is { } box ? Look.DefOf(box.Object).Path : null; // and a ring or a flash follows it
        var playing = runs.Where(r => RectOf(r.From) is not null && RectOf(r.To) is not null).ToList();
        _playingRuns = playing; // in the order the motion layer runs them, so a dot finds its step
        if (playing.Count == 0) return false;
        MotionLayer.Taker? Taker(TakenBy? by) =>
            by is null ? null
            : by.Node is { } id && _scene!.Boxes.FirstOrDefault(x => x.Id == id) is { } box ? new MotionLayer.Taker(box.Rect, Look.DefOf(box.Object).Path)
            : by.Name is { } name ? new MotionLayer.Taker(Name: name) : null;
        _back.LiftLabels(playing.Where(r => Animations.LeavesMarks(r.Animation)).Select(r => (r.From, r.To)));
        var specs = playing.Select(r => new MotionLayer.RunSpec(r.Animation, r.AfterLanding, LineStyle, r.From, r.To, RectOf(r.From)!.Value, RectOf(r.To)!.Value, outline(r.From), outline(r.To), shape(r.From), shape(r.To), Taker(r.By), r.Strand, r.Slot, r.Lit)).ToList();
        if (MotionSettings.Reduced)
        {
            _motion.StartStill(specs);
            return false;
        }
        var started = _motion.Start(specs);
        var total = started.Max(s => s.Total);
        var piled = playing.FindIndex(r => r.Animation.Kind == "recurse"); // the recursion whose cards pile up under its box
        var cardShape = piled < 0 ? null : shape(playing[piled].From);
        StepMoving = true;
        void Draw(double now)
        {
            _motion.Show(now);
            if (piled >= 0 && cardShape is not null) _cards.Show(RectOf(playing[piled].From)!.Value, cardShape, MotionMath.CardsAt(started[piled].Beats, now));
            var asked = new Dictionary<string, List<double>>();
            for (var i = 0; i < playing.Count; i++)
            {
                var (squashFrom, squashTo) = MotionMath.Squash(started[i].Beats, now);
                foreach (var (id, amount) in new[] { (playing[i].From, squashFrom), (playing[i].To, squashTo) })
                {
                    if (!asked.TryGetValue(id, out var list)) asked[id] = list = [];
                    list.Add(amount);
                }
            }
            foreach (var (id, amounts) in asked) Squash(id, MotionMath.Largest(amounts));
            _back.LitFade = started.Min(s => MotionMath.LitOpacity(s.Beats, now));
            _back.LitFadeSeveral = started.Min(s => MotionMath.LitOpacity(s.Beats, now, Lanes.LitFloorLanes));
        }
        // The motion is drawn from the player's clock, so it pauses, scrubs and runs at its speed. Once it is over it rests (a line that timed out stays dim until the step
        // is left), and a seek back into it draws it again; `done` is called the first time it ends.
        var declared = Clock.Declare(total);
        var finished = false;
        var follow = Anim.Follow(this, Clock, () =>
        {
            var at = Clock.Elapsed;
            if (at < total)
            {
                StepMoving = true;
                Draw(at);
                return true;
            }
            Draw(total);
            Rest();
            StepMoving = false;
            if (!finished)
            {
                finished = true;
                done?.Invoke();
            }
            return false;
        });
        _step = Both(follow, declared);
        return true;
    }

    /// <summary>One handle that lets go of two: the motion's frames and its length on the clock.</summary>
    private static IDisposable Both(IDisposable a, IDisposable b) => new Pair(a, b);

    private sealed class Pair(IDisposable a, IDisposable b) : IDisposable
    {
        public void Dispose()
        {
            a.Dispose();
            b.Dispose();
        }
    }

    /// <summary>A step's motion is over: what stays (the cross, the bar, the marker) stays, a recursion's cards go and the boxes stand straight.</summary>
    private void Rest()
    {
        _motion.Settle();
        _cards.Clear();
        foreach (var box in _boxes.Values) box.SetSquash(0);
    }

    /// <summary>What a group says about a lit step, to draw on its line (above the box's corner for a step on one box).</summary>
    public sealed record Mark(string From, string To, string Text, string Kind);

    /// <summary>Shows these marks over the canvas, or none.</summary>
    public void SetMarks(IReadOnlyList<Mark> marks)
    {
        var outline = (string id) => _scene is { } s && s.Boxes.FirstOrDefault(x => x.Id == id) is { } box ? Look.DefOf(box.Object).Edge : null;
        var at = new List<MarkSpec>();
        foreach (var m in marks)
        {
            if (RectOf(m.From) is not { } a || RectOf(m.To) is not { } b) continue;
            var spot = m.From == m.To ? new CorePt(a.X + a.Width - 24, a.Y) : _lanes.PathFor(null, LineStyle, new LaneEnd(m.From, a, outline(m.From)), new LaneEnd(m.To, b, outline(m.To))).Path.Label;
            at.Add(new MarkSpec(m.Text, m.Kind, spot.X, spot.Y));
        }
        _marks.Set(at);
    }

    /// <summary>Stops the step's animation where it is and puts the boxes back, and takes a recursion's counter away.</summary>
    public void StopStep()
    {
        CloseDotCard();
        _playingRuns = [];
        EndStep(keepFade: false);
        _resting = null;
        _motion.SetRest(null, 0);
    }

    /// <summary>How strong the lines a step has lit are drawn: 1, or less once a step that timed out has dimmed them.</summary>
    public double LitFade => _back.LitFade;

    private void EndStep(bool keepFade)
    {
        _step?.Dispose();
        _step = null;
        StepMoving = false;
        // A step that has finished leaves its marks (the cross, the bar, the marker) until it is left; leaving it, or another step, clears them.
        if (keepFade) Rest(); // a finished recursion keeps its counter (the step is still showing), not its cards
        else
        {
            _motion.Clear();
            _cards.Clear();
            foreach (var box in _boxes.Values) box.SetSquash(0);
        }
        if (!keepFade)
        {
            _back.LitFade = 1;
            _back.LitFadeSeveral = 1;
            _back.LiftLabels([]);
        }
    }

    private void Squash(string id, double amount)
    {
        if (_boxes.TryGetValue(id, out var box)) box.SetSquash(amount);
    }

    /// <summary>
    /// Shows a scene. The boxes already on the stage are updated in place, so a click or a flow step doesn't rebuild what didn't change;
    /// a different set of boxes replaces them.
    /// </summary>
    public void SetScene(Scene scene, string lineStyle, IEnumerable<string> selected)
    {
        LineStyle = lineStyle;
        _selected = selected.ToList();
        _baseScene = scene;
        scene = WithMoved(scene);
        var key = KeyOf(scene);
        var sameBoxes = _scene is not null && key == _boxesKey;
        _scene = scene;
        if (!sameBoxes) SwapBoxes(key, scene);
        else
        {
            foreach (var box in scene.Boxes) _boxes[box.Id].Update(box);
        }
        foreach (var (id, control) in _boxes) control.SetSelected(_selected.Contains(id));
        _back.SetScene(scene, lineStyle);
        ShowKindKey(scene);
        if (_load is not null) ApplyLoad();
        if (_failures is not null) ApplyFailures();
        ApplyChanges();
        ApplyUsed();
        ApplyStates();
        ApplyChannels();
        if (_resting is { } rest) _motion.SetRest(RectOf(rest.Id), rest.Depth); // a reload may have moved the box
    }

    /// <summary>Puts away the boxes on show and brings up the ones for <paramref name="key"/>: the set kept from an earlier visit, or new controls for the scene.</summary>
    private void SwapBoxes(string key, Scene scene)
    {
        if (_boxes.Count > 0)
        {
            // A box that has the keyboard is about to be hidden: the reader gets it, so the keys still work on the level that opens.
            var held = KeyboardFocus.Held(this) is Visual focused && _boxes.Values.Any(box => ReferenceEquals(box, focused) || box.IsVisualAncestorOf(focused));
            foreach (var box in _boxes.Values) Park(box);
            if (held && this.FindAncestorOfType<ReaderView>() is { } reader) KeyboardFocus.HandBack(reader);
            _kept.RemoveAll(k => k.Key == _boxesKey);
            _kept.Insert(0, (_boxesKey, _boxes));
        }
        var at = _kept.FindIndex(k => k.Key == key);
        if (at >= 0)
        {
            _boxes = _kept[at].Boxes;
            _kept.RemoveAt(at);
            foreach (var box in scene.Boxes)
            {
                // A set made ahead (see Prewarm) may not be finished.
                if (!_boxes.TryGetValue(box.Id, out var control)) _boxes[box.Id] = control = AddBox(box);
                else
                {
                    control.Update(box);
                    control.SetEditable(_editable);
                }
                control.IsVisible = true;
            }
        }
        else
        {
            _boxes = [];
            foreach (var box in scene.Boxes) _boxes[box.Id] = AddBox(box);
        }
        _boxesKey = key;
        while (_kept.Count > KeptViews || _kept.Sum(k => k.Boxes.Count) > KeptBoxes)
        {
            foreach (var old in _kept[^1].Boxes.Values) _stage.Children.Remove(old);
            _kept.RemoveAt(_kept.Count - 1);
        }
    }

    private static string KeyOf(Scene scene) => string.Join('\u0001', scene.Boxes.Select(b => b.Id));

    /// <summary>A new control for a box, on the stage.</summary>
    private BoxControl AddBox(SceneBox box)
    {
        var control = new BoxControl(box) { Time = Clock };
        control.AddHandler(PointerPressedEvent, (_, e) => _pressClicks = e.ClickCount, Avalonia.Interactivity.RoutingStrategies.Tunnel, handledEventsToo: true);
        control.PointerReleased += (_, e) => OnBoxReleased(box.Id, e);
        control.DoubleTapped += (_, e) =>
        {
            if (_editable && AddsToPick(e.KeyModifiers)) return; // two Ctrl+clicks pick and unpick, they don't open the box
            BoxDoubleClicked?.Invoke(box.Id);
            e.Handled = true;
        };
        control.SetEditable(_editable);
        _stage.Children.Add(control);
        return control;
    }

    private readonly Queue<(string Key, Scene Scene)> _warming = new();
    private bool _warmPosted;

    /// <summary>
    /// Makes the boxes of views the reader may open next while it is idle, a box at a time so no frame waits long, and keeps them hidden for <see cref="SwapBoxes"/> to find:
    /// the first visit to a view then costs no new controls either. What is asked for last replaces what was asked for before; views already kept are not made again, and
    /// nothing is made that would push out a view that was visited.
    /// </summary>
    public void Prewarm(IEnumerable<Scene> scenes)
    {
        if (!Prewarming.On) return;
        _warming.Clear();
        foreach (var scene in scenes)
        {
            var key = KeyOf(scene);
            if (key != _boxesKey && scene.Boxes.Count > 0) _warming.Enqueue((key, scene));
        }
        PostWarmStep();
    }

    private void PostWarmStep()
    {
        if (_warmPosted || _warming.Count == 0) return;
        _warmPosted = true;
        Dispatcher.UIThread.Post(WarmStep, DispatcherPriority.Background);
    }

    private void WarmStep()
    {
        _warmPosted = false;
        while (_warming.Count > 0)
        {
            var (key, scene) = _warming.Peek();
            var at = _kept.FindIndex(k => k.Key == key);
            if (key == _boxesKey || (at >= 0 && scene.Boxes.All(b => _kept[at].Boxes.ContainsKey(b.Id))))
            {
                _warming.Dequeue();
                continue;
            }
            if (at < 0)
            {
                if (_kept.Count >= KeptViews || _kept.Sum(k => k.Boxes.Count) + scene.Boxes.Count > KeptBoxes)
                {
                    _warming.Clear(); // no room that would not cost a view that was visited
                    return;
                }
                _kept.Add((key, []));
                at = _kept.Count - 1;
            }
            var next = scene.Boxes.First(b => !_kept[at].Boxes.ContainsKey(b.Id));
            var control = AddBox(next);
            control.IsVisible = false;
            _kept[at].Boxes[next.Id] = control;
            break;
        }
        PostWarmStep();
    }

    /// <summary>Hides a box and takes off everything the canvas put on it, so it is as new when it comes back and runs no animation meanwhile.</summary>
    private static void Park(BoxControl box)
    {
        box.IsVisible = false;
        box.SetState(null, true);
        box.SetPerf(null);
        box.SetFailure(null, FailLight.None);
        box.SetChange(null);
        box.SetUsed(UsedMark.None);
        box.SetSquash(0);
        box.SetSelected(false);
        box.Presence = 1;
    }

    /// <summary>
    /// Marks what a comparison says changed in the flow drawn here: a ring and a badge on each shape, a halo behind each line (see <see cref="BoxControl.SetChange"/>). Null takes every mark away.
    /// The marks are kept by id, so a scene drawn next is marked too.
    /// </summary>
    public void ShowChanges(SideMarks? marks)
    {
        _changes = marks;
        ApplyChanges();
    }

    private void ApplyChanges()
    {
        foreach (var (id, box) in _boxes) box.SetChange(_changes is not null && _changes.Shapes.TryGetValue(id, out var kind) ? kind : null);
        _back.SetChanges(_changes?.Lines);
    }

    /// <summary>The shapes drawn as selected now (for tests).</summary>
    internal IReadOnlyList<string> SelectedNow => _selected;

    /// <summary>The kind a shape is marked as now, or null (for tests).</summary>
    internal Change? ChangeOnBox(string id) => _boxes.TryGetValue(id, out var box) ? box.ChangeShown : null;

    /// <summary>The kind a line is marked as now, or null (for tests).</summary>
    internal Change? ChangeOnLine(string from, string to) => _back.ChangeOf(from, to);

    /// <summary>Where the labels showing now are, for tests.</summary>
    internal IReadOnlyList<Flowy.Core.Rect> LabelRects => _back.LabelRects;

    /// <summary>The geometry of a line, for tests.</summary>
    internal Geometry? LineGeometry(string from, string to) => _back.GeometryOf(SceneBuilder.LineId(from, to));

    /// <summary>The traffic layer, for tests: how many particles run and whether it runs at all.</summary>
    internal (int Particles, bool Running) TrafficNow => (_traffic.ParticleCount, _traffic.Running);

    /// <summary>
    /// Shows where shapes stand at the stop on show (see <see cref="States.Marks"/>): each shape named here dims and carries its state, and the rest are as
    /// they were. Null or nothing takes every state away. A shape's own state beats the strain colour of a load. With <c>snap</c> (a slider is being dragged)
    /// the shapes change at once instead of easing.
    /// </summary>
    public void ShowStates(IReadOnlyDictionary<string, StateMark>? states, bool snap = false)
    {
        _states = states ?? new Dictionary<string, StateMark>();
        ApplyStates(snap);
    }

    /// <summary>Puts each shape in the state it is told, at once when <paramref name="snap"/> (see <see cref="BoxControl.SetState"/>).</summary>
    private void ApplyStates(bool snap = false)
    {
        foreach (var (id, box) in _boxes) box.SetState(_states.TryGetValue(id, out var mark) ? mark : null, snap);
    }

    /// <summary>
    /// A channel the stop on show has left open, with the two boxes its ends are on in this view and, when it opens or closes at this stop, the step whose motion has to land
    /// before the mark comes or goes (its animation and its two boxes). Where each connection is a line of its own, <c>StrandId</c>, <c>Slot</c> and <c>Pair</c> are the line of the
    /// step that opened it: its dots and its tether run along that line, not the pair's middle.
    /// </summary>
    public sealed record OpenChannel(Channel Channel, string FromBox, string ToBox, StepAnimation? Motion = null, string? MotionFrom = null, string? MotionTo = null,
        string? StrandId = null, LaneSlot? Slot = null, string? Pair = null);

    /// <summary>
    /// Shows the channels that are open at the stop on show (see <see cref="Channels.At"/>): a stream as dots along its line, a listener as a bell with a dotted line, a job as a turning
    /// arc. Null or none takes them away. A mark already there keeps its clock, so a redraw does not bring it in again; <see cref="RestartChannels"/> does.
    /// </summary>
    public void ShowChannels(IReadOnlyList<OpenChannel>? open)
    {
        _open = open ?? [];
        ApplyChannels();
    }

    /// <summary>The step on show is played again: the marks that come or go at it start over.</summary>
    public void RestartChannels() => _channels.Restart();

    private void ApplyChannels()
    {
        if (_scene is null || _open.Count == 0)
        {
            _channels.Set(null, LineStyle);
            return;
        }
        var outline = (string id) => _scene.Boxes.FirstOrDefault(x => x.Id == id) is { } box ? Look.DefOf(box.Object).Edge : null;
        var specs = new List<ChannelLayer.Spec>();
        foreach (var o in _open)
        {
            if (RectOf(o.FromBox) is not { } from || RectOf(o.ToBox) is not { } to) continue;
            // How long the step's own motion takes on its own line, which is how long the mark waits.
            var after = 0.0;
            if ((o.Channel.Opening || o.Channel.Closing) && o.Motion is { } motion)
            {
                var (a, b) = RectOf(o.MotionFrom ?? o.FromBox) is { } mf && RectOf(o.MotionTo ?? o.ToBox) is { } mt ? (mf, mt) : (from, to);
                var (fromId, toId) = (o.MotionFrom ?? o.FromBox, o.MotionTo ?? o.ToBox);
                var line = _lanes.PathFor(null, LineStyle, new LaneEnd(fromId, a, outline(fromId)), new LaneEnd(toId, b, outline(toId))).Geometry;
                after = Animations.BeatsFor(motion, line.ContourLength, false).Total;
            }
            specs.Add(new ChannelLayer.Spec(ChannelLayer.KeyOf(o.Channel), o.Channel, o.FromBox, o.ToBox, from, to, outline(o.FromBox), outline(o.ToBox), o.Channel.End == "to" ? o.ToBox : o.FromBox, after,
                o.StrandId, o.Slot, o.Pair));
        }
        _channels.Set(specs, LineStyle);
    }

    /// <summary>The path data of a line as it is drawn now (null when there is none with this id), for the tests.</summary>
    internal string? LinePath(string edgeId) => _back.PathOf(edgeId);

    /// <summary>The path data of the line each open channel runs along, for the tests.</summary>
    internal IReadOnlyList<string?> ChannelLinePaths => _channels.LinePaths;

    /// <summary>The channels drawn now, for the tests and the key under the player.</summary>
    internal IReadOnlyList<ChannelLayer.Shown> ChannelsShown => _channels.Marks;

    /// <summary>The kinds of channel on the canvas now, in the order of <see cref="Animations.ChannelKinds"/>: what the key under the player lists.</summary>
    internal IReadOnlyList<string> ChannelKindsShown => Channels.KindsOf(_channels.Marks.Select(m => new Channel(0, m.Kind, m.Name, "", "", "", m.Opening, m.Closing)));

    /// <summary>The channel layer, for the tests.</summary>
    internal ChannelLayer ChannelLayerNow => _channels;

    /// <summary>The shapes on the canvas that are in a state now, by id: what the key under the player lists, and what a test reads.</summary>
    internal IReadOnlyDictionary<string, StateMark> StatesShown => _boxes.Where(b => b.Value.State is not null).ToDictionary(b => b.Key, b => b.Value.State!);

    /// <summary>The load that is showing, or null.</summary>
    internal Traffic? Load => _load;

    /// <summary>How thick the line from one box to another is drawn under the load (null: as usual), for tests.</summary>
    internal double? LineWidth(string from, string to) => _back.WidthOf(SceneBuilder.LineId(from, to));

    /// <summary>
    /// Shows a load: strain outlines and queue numbers on the shapes, thicker lines where there is more traffic and, unless motion is reduced, particles running
    /// along them. Null takes it all away.
    /// </summary>
    public void ShowLoad(Traffic? load)
    {
        _load = load;
        ApplyLoad();
    }

    private void ApplyLoad()
    {
        foreach (var (id, box) in _boxes) box.SetPerf(_load is not null && _load.Boxes.TryGetValue(id, out var perf) ? perf : null);
        _back.SetWidths(_load?.Lines.GroupBy(l => SceneBuilder.LineId(l.From, l.To)).ToDictionary(g => g.Key, g => g.First().Width)); // sources that share a line are as thick as the whole line, each
        if (_load is null || MotionSettings.Reduced) _traffic.Clear();
        else _traffic.Set(_load.Lines, PathOf, _scene?.Boxes.Select(b => new TrafficLayer.ShapeCover(b.Id, b.Rect, Look.DefOf(b.Object).Edge)).ToList() ?? [], _back.LabelRects);
    }

    /// <summary>The marks that are showing, or null (for tests).</summary>
    internal FailureOverlay? FailuresShown => _failures;

    /// <summary>The badge and the light a shape wears now, for tests.</summary>
    internal RiskBand? OutlineBandOf(string id) => _boxes.TryGetValue(id, out var box) ? box.OutlineBand : null;

    internal (FailureMark? Mark, FailLight Light) FailureOnBox(string id) => _boxes.TryGetValue(id, out var box) ? box.FailureShown : (null, FailLight.None);

    /// <summary>The badge and the light a line wears now, for tests.</summary>
    internal (FailureMark? Mark, FailLight Light) FailureOnLine(string from, string to) => (_back.FailureOn(from, to), _back.FailLightOf(from, to));

    /// <summary>
    /// Shows the Failures tab's marks: a badge on each shape and line that carries failure modes and, for a picked mode, what it fails and what it hurts
    /// outlined and everything else faded. Null takes them all away.
    /// </summary>
    public void ShowFailures(FailureOverlay? overlay)
    {
        _failures = overlay;
        ApplyFailures();
    }

    /// <summary>Shows what the Used by panel is about: the boxes about to be deleted outlined in red and dashed, and the ones its focused row names outlined in the accent colour. Empty sets take them away.</summary>
    public void ShowUsed(IReadOnlySet<string> going, IReadOnlySet<string> flagged)
    {
        _going = going;
        _flagged = flagged;
        ApplyUsed();
    }

    private void ApplyUsed()
    {
        foreach (var (id, box) in _boxes) box.SetUsed(_going.Contains(id) ? UsedMark.Going : _flagged.Contains(id) ? UsedMark.Flagged : UsedMark.None);
    }

    private void ApplyFailures()
    {
        foreach (var (id, box) in _boxes)
            box.SetFailure(_failures is not null && _failures.Boxes.TryGetValue(id, out var mark) ? mark : null, _failures?.LightOfBox(id) ?? FailLight.None, _failures?.LitBand ?? RiskBand.High);
        _back.SetFailures(_failures);
    }

    /// <summary>A traffic line's path, flattened, in the style the lines are drawn in: the same one the line itself takes, so the particles run on it.</summary>
    internal TrafficLayer.Way? PathOf(LineTraffic line)
    {
        if (_scene is null || RectOf(line.From) is not { } a || RectOf(line.To) is not { } b) return null;
        double[]? Outline(string id) => Look.DefOf(_scene.Boxes.First(x => x.Id == id).Object).Edge;
        var path = PathPoints.Flatten(_lanes.PathFor(null, LineStyle, new LaneEnd(line.From, a, Outline(line.From)), new LaneEnd(line.To, b, Outline(line.To))).Path.Data);
        // A line that ends at a shape that opens runs on into it, and one that starts at one comes out of it. Its traffic is drawn only outside the shapes at both its ends (see Particles.CutBy).
        var (fromBox, toBox) = (_scene.Boxes.First(x => x.Id == line.From), _scene.Boxes.First(x => x.Id == line.To));
        TrafficLayer.ShapeCover Cover(SceneBox box) => new(box.Id, box.Rect, Look.DefOf(box.Object).Edge);
        var (before, after) = (fromBox.Inside > 0 ? TrafficLayer.Reach : 0, toBox.Inside > 0 ? TrafficLayer.Reach : 0);
        return new TrafficLayer.Way(PathPoints.Extend(path, before, after), PathPoints.Extend(path, before, 0), Cover(fromBox), Cover(toBox));
    }

    /// <summary>The scene with the boxes that are being (or were just) dragged where they are now, and the frame around the members following them.</summary>
    private Scene WithMoved(Scene scene)
    {
        if (_moved.Count == 0) return scene;
        var boxes = scene.Boxes.Select(b => _moved.TryGetValue(b.Id, out var at) ? b with { Rect = b.Rect with { X = at.X, Y = at.Y } } : b).ToList();
        Flowy.Core.Rect? frame = scene.Frame is null ? null : BoxGeometry.FrameAround(boxes.Where(b => scene.Members.Contains(b.Id)).Select(b => b.Rect));
        return scene with { Boxes = boxes, Frame = frame };
    }

    private CorePt ToScene(Point screen) => new((screen.X - _viewport.X) / _viewport.Zoom, (screen.Y - _viewport.Y) / _viewport.Zoom);

    private BoxControl? BoxUnder(PointerEventArgs e) =>
        e.Source is Visual v ? (v as BoxControl ?? v.FindAncestorOfType<BoxControl>()) : null;

    private void ShowMoved()
    {
        if (_baseScene is null) return;
        _scene = WithMoved(_baseScene);
        foreach (var box in _scene.Boxes) _boxes[box.Id].Update(box);
        _back.SetScene(_scene, LineStyle);
        if (_load is not null) ApplyLoad();
        if (_failures is not null) ApplyFailures();
        ApplyUsed();
    }

    private void EndGesture(PointerEventArgs e)
    {
        if (_rubber is not null) _stage.Children.Remove(_rubber);
        _rubber = null;
        _gesture = Gesture.None;
        _gestureBox = null;
        _gestureActive = false;
        _pointer = null;
        e.Pointer.Capture(null);
    }

    /// <summary>Esc while a box is being dragged, or a line drawn from a handle: forget it, and put the box back. True if there was one.</summary>
    public bool CancelGesture()
    {
        if (_marqueeActive)
        {
            _pressedAt = null;
            _panPointer?.Capture(null);
            EndMarquee();
            return true;
        }
        if (_gesture == Gesture.None || !_gestureActive) return false;
        var wasDrag = _gesture == Gesture.Drag;
        if (_rubber is not null) _stage.Children.Remove(_rubber);
        _rubber = null;
        _gesture = Gesture.None;
        _gestureBox = null;
        _gestureActive = false;
        _pointer?.Capture(null);
        _pointer = null;
        if (wasDrag) ClearMoved();
        return true;
    }

    /// <summary>Whether a click with these keys held adds to the boxes picked instead of replacing them.</summary>
    private static bool AddsToPick(KeyModifiers keys) => (keys & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Shift)) != 0;

    private int _pressClicks = 1; // the click count of the last press on a box

    /// <summary>
    /// The click on a box being handled is the second half of a double-click (an even click count, as Avalonia raises DoubleTapped on), which has already gone to
    /// <see cref="BoxDoubleClicked"/>. A flow being recorded takes it as a second click; a canvas that zooms on a double-click leaves it alone.
    /// </summary>
    internal bool ClickEndsDoubleClick => _pressClicks % 2 == 0;

    private void OnBoxReleased(string id, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left || _dragged) return;
        if (_editable && AddsToPick(e.KeyModifiers)) BoxToggled?.Invoke(id);
        else BoxClicked?.Invoke(id);
        e.Handled = true;
    }

    /// <summary>Draws the box being pulled out over empty space, and lights the boxes (this view's own) that are wholly inside it.</summary>
    private void DrawMarquee(Point from, Point to)
    {
        var (x, y) = (Math.Min(from.X, to.X), Math.Min(from.Y, to.Y));
        var (width, height) = (Math.Abs(to.X - from.X), Math.Abs(to.Y - from.Y));
        _marquee.Margin = new Thickness(x, y, 0, 0);
        _marquee.Width = width;
        _marquee.Height = height;
        _marquee.IsVisible = true;
        _marqueeActive = true;
        var (topLeft, bottomRight) = (ToScene(new Point(x, y)), ToScene(new Point(x + width, y + height)));
        _marqueeIds = _scene is null ? [] : _scene.Boxes
            .Where(b => _scene.Members.Contains(b.Id) && b.Rect.X >= topLeft.X && b.Rect.Y >= topLeft.Y && b.Rect.Right <= bottomRight.X && b.Rect.Bottom <= bottomRight.Y)
            .Select(b => b.Id).ToList();
        foreach (var (id, control) in _boxes) control.SetSelected(_marqueeIds.Contains(id));
    }

    /// <summary>Takes the marquee away; the boxes show as picked again as they were before it, unless the reader is about to say otherwise.</summary>
    private void EndMarquee()
    {
        _marquee.IsVisible = false;
        _marqueeActive = false;
        _marqueeMode = false;
        _marqueeIds = [];
        foreach (var (id, control) in _boxes) control.SetSelected(_selected.Contains(id));
    }

    private void SetViewport(Viewport viewport)
    {
        if (viewport != _viewport) CloseDotCard(); // a pan or a zoom: the card would point at where the dot was
        _viewport = viewport;
        _world.RenderTransform = new MatrixTransform(Matrix.CreateScale(viewport.Zoom, viewport.Zoom) * Matrix.CreateTranslation(viewport.X, viewport.Y));
        _back.Viewport = viewport;
        _traffic.Viewport = viewport;
    }

    /// <summary>Moves the camera to <paramref name="target"/>, over <paramref name="milliseconds"/> (0: at once).</summary>
    public void MoveTo(Viewport target, double milliseconds = 0)
    {
        _animation?.Dispose();
        if (milliseconds <= 0 || MotionSettings.Reduced)
        {
            SetViewport(target);
            return;
        }
        var from = _viewport;
        _animation = Anim.Run(this, milliseconds, Anim.EaseInOut, t => SetViewport(new Viewport(
            from.X + (target.X - from.X) * t, from.Y + (target.Y - from.Y) * t, from.Zoom + (target.Zoom - from.Zoom) * t)));
    }

    /// <summary>The bounding box of everything drawn: the boxes, and the frame around them.</summary>
    private Flowy.Core.Rect? Content() => ContentOf(_scene);

    private static Flowy.Core.Rect? ContentOf(Scene? scene)
    {
        if (scene is null || scene.Boxes.Count == 0) return null;
        var rects = scene.Boxes.Select(b => b.Rect).ToList();
        if (scene.Frame is { } frame) rects.Add(frame);
        var x = rects.Min(r => r.X);
        var y = rects.Min(r => r.Y);
        return new Flowy.Core.Rect(x, y, rects.Max(r => r.Right) - x, rects.Max(r => r.Bottom) - y);
    }

    // ---- swapping the canvas between two diagrams (see SwapStage) ----------------------------------------------------

    /// <summary>The viewport a fit would give <paramref name="scene"/> (as the canvas is sized and padded now), or null when it has nothing or the canvas no size yet: where a swap takes the camera.</summary>
    public Viewport? FitOf(Scene scene) =>
        ContentOf(scene) is { } bounds && base.Bounds.Width > 0 && base.Bounds.Height > 0 ? Camera.Fit(bounds, base.Bounds.Width, base.Bounds.Height, FitRoom()) : null;

    /// <summary>Puts a box at a place without touching the scene: a swap glides the boxes, frame by frame. A fit, a click or the lines see the scene as it was set.</summary>
    public void PlaceBox(string id, double x, double y)
    {
        if (!_boxes.TryGetValue(id, out var box)) return;
        Avalonia.Controls.Canvas.SetLeft(box, x);
        Avalonia.Controls.Canvas.SetTop(box, y);
        box.Displaced();
    }

    /// <summary>How much of a box shows, 0 to 1 (a swap fades boxes in and out). It is a mask, so a box that is already faint for being dimmed or outside stays so.</summary>
    public void SetBoxPresence(string id, double presence)
    {
        if (_boxes.TryGetValue(id, out var box)) box.Presence = presence;
    }

    /// <summary>How much of the lines, their labels and the frame show, 0 to 1.</summary>
    public double LinesOpacity
    {
        get => _back.Opacity;
        set => _back.Opacity = value;
    }

    /// <summary>How much of the traffic (the particles running along the lines) shows, 0 to 1: a swap between two runs fades one run's out and the other's in.</summary>
    public double TrafficOpacity
    {
        get => _traffic.Opacity;
        set => _traffic.Opacity = value;
    }

    /// <summary>How many controls the stage holds, the hidden boxes of other views among them (for the tests).</summary>
    internal int ControlsOnStage => _stage.Children.Count;

    /// <summary>The boxes' presence and the lines' opacity, for the tests.</summary>
    internal IReadOnlyDictionary<string, double> BoxPresence => _boxes.ToDictionary(b => b.Key, b => b.Value.Presence);

    /// <summary>Puts everything a swap faded back: every box fully there, and the lines. Nothing else about the scene changes.</summary>
    public void ClearSwap()
    {
        foreach (var box in _boxes.Values) box.Presence = 1;
        _back.Opacity = 1;
    }

    /// <summary>How much room a fit leaves at the bottom for a player card, when it is not the usual 200 pixels: a pane of a comparison is short, and a card that size would leave no room for the diagram.</summary>
    public Func<double>? PlayerRoom { get; set; }

    private Padding FitRoom() => _fitPlayer && PlayerRoom is { } room ? _fitPadding with { Bottom = room() } : _fitPadding;

    /// <summary>Fits again to the room as it is now (the player's card grew or shrank), but only a view that is still the fitted one: one the reader has zoomed or panned is theirs.</summary>
    public void Refit()
    {
        if (_fitOnResize && Content() is { } bounds && base.Bounds.Width > 0 && base.Bounds.Height > 0) SetViewport(Camera.Fit(bounds, base.Bounds.Width, base.Bounds.Height, FitRoom()));
    }

    /// <summary>The whole view, centred, with room for the details panel (`panel` wide, 0 when closed), the navigator (`nav` wide) and the flow player when they're there. Fits again when the window is resized.</summary>
    public void Fit(double panel, bool player, double nav = 0, double milliseconds = 0, bool refit = true)
    {
        _fitPadding = Camera.FitPadding(panel, player, nav);
        _fitPlayer = player;
        _fitOnResize = true;
        _fitOnce = !refit;
        if (Content() is { } bounds && base.Bounds.Width > 0 && base.Bounds.Height > 0)
        {
            MoveTo(Camera.Fit(bounds, base.Bounds.Width, base.Bounds.Height, FitRoom()), milliseconds);
            if (_fitOnce) _fitOnResize = false;
        }
    }

    /// <summary>
    /// Fits again to the room the panels leave, but only while the view is still where the last fit put it: a view the reader has zoomed or panned is theirs. For when a panel opens,
    /// closes or is dragged to another width. False when the view was left alone.
    /// </summary>
    public bool RefitIfFitted(double panel, bool player, double nav, double milliseconds = 0)
    {
        if (!_fitOnResize || _fitOnce) return false;
        Fit(panel, player, nav, milliseconds);
        return true;
    }

    /// <summary>Pans just far enough that this box isn't hidden under the details panel (`panel` wide: it opens for the box) or the navigator (`nav` wide, 0 when closed).</summary>
    public void Reveal(string id, double panel = Camera.Panel, double nav = 0, double milliseconds = 200)
    {
        if (RectOf(id) is not { } r) return;
        if (Camera.PanIntoView(r, _viewport, base.Bounds.Width, base.Bounds.Height, panel, 24, Math.Min(nav, base.Bounds.Width)) is { } to) MoveTo(to, milliseconds);
    }

    /// <summary>Like <see cref="Reveal"/> for several boxes at once: the box that holds them all, so a line's two ends come into sight together where they fit (else the left edge does).</summary>
    public void RevealAll(IEnumerable<string> ids, double panel = Camera.Panel, double nav = 0, double milliseconds = 200)
    {
        var rects = ids.Select(RectOf).OfType<Flowy.Core.Rect>().ToList();
        if (rects.Count == 0) return;
        var (x, y) = (rects.Min(r => r.X), rects.Min(r => r.Y));
        var all = new Flowy.Core.Rect(x, y, rects.Max(r => r.Right) - x, rects.Max(r => r.Bottom) - y);
        if (Camera.PanIntoView(all, _viewport, base.Bounds.Width, base.Bounds.Height, panel, 24, Math.Min(nav, base.Bounds.Width)) is { } to) MoveTo(to, milliseconds);
    }

    /// <summary>Pans just far enough that the labels of the lines of a pair side by side, which run out to each side of the pair past its shapes, are clear of the details panel and the navigator, as the browser's Camera does.</summary>
    public void RevealLabels(double panel = Camera.Panel, double nav = 0, double milliseconds = 200)
    {
        var rects = _back.LaneLabelRects;
        if (rects.Count == 0) return;
        var (x, y) = (rects.Min(r => r.X), rects.Min(r => r.Y));
        var all = new Flowy.Core.Rect(x, y, rects.Max(r => r.Right) - x, rects.Max(r => r.Bottom) - y);
        if (Camera.PanIntoView(all, _viewport, base.Bounds.Width, base.Bounds.Height, panel, 24, Math.Min(nav, base.Bounds.Width)) is { } to) MoveTo(to, milliseconds);
    }

    public void ZoomBy(double factor)
    {
        _fitOnResize = false;
        var centre = new CorePt(base.Bounds.Width / 2, base.Bounds.Height / 2);
        MoveTo(Camera.ZoomAt(_viewport, centre, factor), 120);
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        if (_fitOnResize && Content() is { } bounds && e.NewSize.Width > 0 && e.NewSize.Height > 0)
        {
            SetViewport(Camera.Fit(bounds, e.NewSize.Width, e.NewSize.Height, FitRoom()));
            if (_fitOnce) _fitOnResize = false; // a pane of a comparison fits when it first has a size, then keeps the zoom the reader gave it
        }
    }

    private static bool OverBox(PointerEventArgs e) => e.Source is Visual v && (v is BoxControl || v.FindAncestorOfType<BoxControl>() is not null);

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        _animation?.Dispose();
        _fitOnResize = false;
        var p = e.GetPosition(this);
        SetViewport(Camera.ZoomAt(_viewport, new CorePt(p.X, p.Y), Math.Pow(1.1, e.Delta.Y)));
        e.Handled = true;
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_dotCard is { } card && e.Source is Visual v && (ReferenceEquals(v, card) || card.IsVisualAncestorOf(v))) return; // a press on the card is the card's (copy, scroll)
        _dragged = false;
        if (_editable && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed && BoxUnder(e) is { } box && RectOf(box.Id) is { } rect)
        {
            // Not captured yet: a plain click on the box is still a click. Past a few pixels it becomes a drag, or a line from the handle.
            var inside = e.GetPosition(box);
            var onHandle = inside.Y >= box.Bounds.Height - HandleZoneHeight && Math.Abs(inside.X - box.Bounds.Width / 2) <= HandleZoneHalfWidth;
            _gesture = onHandle ? Gesture.Connect : Gesture.Drag;
            _gestureBox = box.Id;
            _gestureStart = e.GetPosition(this);
            // Dragging one of several boxes picked takes them all along; any other box goes alone.
            var group = _selected.Count > 1 && _selected.Contains(box.Id) ? _selected : [box.Id];
            _gestureStarts = group.Distinct().Where(id => RectOf(id) is not null).ToDictionary(id => id, id => new CorePt(RectOf(id)!.Value.X, RectOf(id)!.Value.Y));
            _gestureActive = false;
            return;
        }
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || OverBox(e)) return;
        _animation?.Dispose();
        _pressedAt = e.GetPosition(this);
        _pressedViewport = _viewport;
        _marqueeMode = _editable && (e.KeyModifiers & KeyModifiers.Shift) != 0;
        _panPointer = e.Pointer;
        e.Pointer.Capture(this);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var p = e.GetPosition(this);
        if (_gesture != Gesture.None && _gestureBox is { } gestureBox)
        {
            if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            {
                EndGesture(e);
                return;
            }
            if (!_gestureActive)
            {
                if (Math.Abs(p.X - _gestureStart.X) + Math.Abs(p.Y - _gestureStart.Y) < DragSlop) return;
                _gestureActive = true;
                _pointer = e.Pointer;
                e.Pointer.Capture(this);
                if (_gesture == Gesture.Connect)
                {
                    _rubber = new Line { Stroke = Brushes.DodgerBlue, StrokeThickness = 2 / _viewport.Zoom, StrokeDashArray = [4, 3], IsHitTestVisible = false };
                    _stage.Children.Add(_rubber);
                }
            }
            if (_gesture == Gesture.Drag)
            {
                foreach (var (id, origin) in _gestureStarts)
                    _moved[id] = new CorePt(origin.X + (p.X - _gestureStart.X) / _viewport.Zoom, origin.Y + (p.Y - _gestureStart.Y) / _viewport.Zoom);
                ShowMoved();
            }
            else if (_rubber is not null && RectOf(gestureBox) is { } from)
            {
                var to = ToScene(p);
                _rubber.StartPoint = new Point(from.X + from.Width / 2, from.Bottom);
                _rubber.EndPoint = new Point(to.X, to.Y);
            }
            return;
        }
        if (_pressedAt is { } start)
        {
            var (dx, dy) = (p.X - start.X, p.Y - start.Y);
            if (!_dragged && Math.Abs(dx) + Math.Abs(dy) < DragSlop) return;
            _dragged = true;
            if (_marqueeMode)
            {
                DrawMarquee(start, p);
                return;
            }
            _fitOnResize = false;
            SetViewport(_pressedViewport with { X = _pressedViewport.X + dx, Y = _pressedViewport.Y + dy });
            return;
        }
        if (HoverDotAt(p)) return; // on the payload card: its own scroll and copy, not the canvas's
        var overBox = OverBox(e);
        var edge = overBox ? null : _back.EdgeAt(p);
        Cursor = !overBox && edge is null && _back.OnFrame(p) ? HandCursor : null;
        if (edge == _hoveredEdge) return;
        _hoveredEdge = edge;
        EdgeHovered?.Invoke(edge);
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        LeaveDot();
        if (_hoveredEdge is null) return;
        _hoveredEdge = null;
        EdgeHovered?.Invoke(null);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_gesture != Gesture.None)
        {
            var wasActive = _gestureActive;
            var kind = _gesture;
            var from = _gestureBox;
            EndGesture(e);
            if (!wasActive || from is null) return;
            if (kind == Gesture.Drag)
            {
                if (_scene is { } now) BoxesMoved?.Invoke(now.Boxes.Select(b => (b.Id, b.Rect.X, b.Rect.Y)).ToList());
            }
            else
            {
                var at = ToScene(e.GetPosition(this));
                var to = _scene?.Boxes.FirstOrDefault(b => b.Id != from && at.X >= b.Rect.X && at.X <= b.Rect.Right && at.Y >= b.Rect.Y && at.Y <= b.Rect.Bottom);
                if (to is not null) ConnectRequested?.Invoke(from, to.Id);
            }
            e.Handled = true;
            return;
        }
        if (_pressedAt is null) return;
        _pressedAt = null;
        e.Pointer.Capture(null);
        if (_marqueeActive)
        {
            var picked = _marqueeIds;
            EndMarquee();
            BoxesPicked?.Invoke(picked);
            e.Handled = true;
            return;
        }
        _marqueeMode = false;
        if (_dragged) return;
        var pressed = e.GetPosition(this);
        if (_back.EdgeAt(pressed) is { } edge) EdgeClicked?.Invoke(edge);
        else if (_back.OnFrame(pressed)) FrameClicked?.Invoke();
        else PaneClicked?.Invoke();
    }
}
