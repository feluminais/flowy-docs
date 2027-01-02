using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Flowy.App.Canvas;
using Flowy.Core;

namespace Flowy.App;

/// <summary>
/// A model folder on screen: the top bar, the canvas, and what sits over it (the side panel, the flow player, search, the shortcut list).
/// It holds what the reader has chosen: the view they are in, the box or line open in the panel, the flow playing and its step, the line
/// the pointer is on.
/// </summary>
internal sealed partial class ReaderView : Grid, IDisposable
{
    internal const int DoubleClickMilliseconds = 250;

    /// <summary>What is picked, and shows in Details. <c>Boxes</c> is several boxes picked in edit mode, to move or delete together; <c>Flow</c> is a flow being recorded or edited.</summary>
    internal abstract record Side
    {
        public sealed record Box(string Id) : Side;

        public sealed record Boxes(IReadOnlyList<string> Ids) : Side;

        /// <summary>
        /// A line of a view. <c>View</c> is the view of the pane of a comparison it was clicked in (two flows can sit on different views); null: the view the reader is in. <c>Strand</c> is the id of the
        /// line of the pair that was picked, where a project draws a line for each connection (see <see cref="Strand"/>): the pair's panel opens on that connection. Null: the pair's one line.
        /// </summary>
        public sealed record Line(string From, string To, string? View = null, string? Strand = null) : Side
        {
            /// <summary>The id of the line on the canvas this picks: the line of the pair that was picked, else the pair's one line.</summary>
            public string Id => Strand ?? Views.LineKey(From, To);
        }

        public sealed record Add : Side;

        public sealed record Flow(Recording Rec) : Side;

        /// <summary>What is waiting on the shapes or lines about to be deleted (the Used by panel). <c>Back</c> is what was picked before, which Cancel returns to.</summary>
        public sealed record UsedBy(IReadOnlyList<Target> Targets, Side? Back) : Side;
    }

    private readonly IReader _host;
    private readonly CanvasView _canvas = new();
    private readonly Border _motionHost;
    private readonly Border _compareHost = new() { ClipToBounds = true, IsVisible = false }; // the comparison, in the place of the canvas while it is open
    private readonly StackPanel _empty;
    private readonly TextBlock _emptyTitle = new() { Text = "No shapes yet", FontSize = 18, FontWeight = FontWeight.SemiBold, HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextBlock _emptyBody = new() { TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, Classes = { "muted" } };
    private readonly SidePanel _panel = new();
    private PerfPanel _perfPanel => _nav.Perf;
    private readonly PlayerCard _player = new();
    private readonly PickedBar _pickedBar = new();
    private readonly Grid _overlay = new();
    private readonly Border _banner = new();
    private readonly TextBlock _bannerText = new() { TextWrapping = TextWrapping.Wrap };
    private readonly NavigatorPanel _nav = new();
    private readonly NavRail _rail = new(true); // the navigator's, on the left
    private readonly NavRail _detailsRail = new(false); // Details', on the right
    private readonly Sash _navSash = new(true, "Resize the navigator");
    private readonly Sash _detailsSash = new(false, "Resize the details panel");
    private Control? _zoomButtons;
    private IReadOnlyList<ModelEntry> _models = [];
    private Task _modelsLoaded = Task.CompletedTask;
    private IReadOnlyList<SketchInfo> _sketches = [];
    private Task _sketchesLoaded = Task.CompletedTask;
    private string? _sketchOf; // the model folder this one is a sketch of, or null when it is a model
    private Task _codeBaseLoaded = Task.CompletedTask;
    private string? _dir;

    private Folder? _folder;
    private string? _codeBase;
    private string? _repoRoot;
    private string _view = Names.Root;
    private readonly List<string> _levels = []; // the levels the reader has left, for Esc to go back through
    private (string Id, bool Back)? _arriving; // the level a way back (Back) or a jump up is heading for
    private readonly Dictionary<(string From, string To), Pt> _slides = []; // how far from the middle each move started, for Esc to play it back
    private Side? _side; // what is picked: it shows in Details
    private readonly TopBar _bar = new();
    private readonly Panels _panels;
    private readonly LevelMotion _levelMotion;
    private bool _navigatorLate; // the side panel waits for the move to land
    private (Model Model, bool Editing, OutlineTotals Totals)? _totals;

    private readonly System.Runtime.CompilerServices.ConditionalWeakTable<Flow, IReadOnlyList<Stop>> _stops = new(); // a flow's stops, made once for as long as that flow is the one in the model
    private string? _hover;
    private string? _ownLines; // this reader's own pick of line style
    private string _fitKey = "";
    private (double Nav, double Details) _fitRoom; // how much of the canvas the navigator and Details covered when the view was last fitted
    private SearchBox? _search;
    private ShortcutsCard? _shortcuts;
    private PairOverlay? _pairOverlay;
    private bool _patterns;
    private string? _filterKind;
    private Notice? _notice;
    private IDisposable? _opening; // a click on a box that opens, waiting out the double-click window
    private string? _openingBox; // that box: a Ctrl+click in the meantime still counts it as picked

    public event Action<string?>? LinesPicked;

    /// <summary>The reader picked another model of the repo, by its folder. The window opens it in a tab of its own.</summary>
    public event Action<string>? ModelPicked;

    /// <summary>The app the person chose to open linked files with, or null for the system's default. Read at every click.</summary>
    internal Func<string?> CustomApp { get; set; } = () => null;

    /// <summary>The editor code paths open in (File › Open Code In), or null when the computer has none. Read when the paths are drawn.</summary>
    internal Func<EditorApp?> CodeEditor { get; set; } = () => null;

    /// <summary>What every code path in this reader opens with; the paths find it through <see cref="SourceList.OpenerProperty"/>.</summary>
    internal SourceOpener Sources { get; }

    /// <summary>What carries out a link's action; null means <see cref="LinkLauncher"/>. A test sets it to see what would be opened. Returns what went wrong, or null.</summary>
    internal Func<LinkAction, Task<string?>>? LinkRunner { get; set; }

    public ReaderView()
    {
        Sources = new SourceOpener(() => _repoRoot, () => _codeBase, () => CodeEditor(), RunLink);
        SourceList.SetOpener(this, Sources);
        _host = new Host(this);
        _edit = new EditMode(_host);
        _gestures = new EditGestures(_host, _edit, _canvas, _pickedBar);
        _levelMotion = new LevelMotion(this, _canvas, _host);
        _levelMotion.Landed += () =>
        {
            if (!_navigatorLate || _folder is not { } folder) return;
            _navigatorLate = false;
            RefreshNavigator(folder.Model, CurrentView(), PlayingFlow());
        };
        RowDefinitions = [new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Auto), new RowDefinition(GridLength.Star)];

        _banner.Classes.Add("banner");
        _banner.Child = _bannerText;
        _banner.IsVisible = false;
        SetRow(_banner, 0);
        Children.Add(_banner);

        _bar.ModelPicked += dir => ModelPicked?.Invoke(dir);
        _bar.OwnerClicked += () =>
        {
            if (_sketchOf is { } model) ModelPicked?.Invoke(model);
        };
        _nav.Explorer.Sketches.Opened += dir => ModelPicked?.Invoke(dir);
        _bar.LinesChosen += ChooseLines;
        _bar.PatternsClicked += TogglePatterns;
        _bar.SearchClicked += ToggleSearch;
        _bar.HelpClicked += ToggleShortcuts;
        _bar.EditClicked += () => SetEditing(!Editing);
        _bar.AddClicked += _gestures.OpenAdd;
        _bar.NewFlowClicked += _gestures.NewFlow;
        _bar.UndoClicked += () => _ = UndoAsync();
        _bar.RedoClicked += () => _ = RedoAsync();
        _bar.TidyClicked += () => _ = TidyAsync();
        _bar.CrumbClicked += JumpTo;
        _bar.ProblemClicked += Jump;
        SetRow(_bar, 1);
        Children.Add(_bar);

        _motionHost = new Border { ClipToBounds = true, Child = _canvas };
        _empty = new StackPanel
        {
            Spacing = 6, IsVisible = false, IsHitTestVisible = false, MaxWidth = 440,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { _emptyTitle, _emptyBody },
        };
        _zoomButtons = ZoomButtons();
        var stage = new Grid { Children = { _motionHost, _compareHost, _empty, _zoomButtons, _panel, _nav, _navSash, _detailsSash, _player, _pickedBar, _overlay } };
        var beside = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], Children = { _rail, stage, _detailsRail } };
        SetColumn(stage, 1);
        SetColumn(_detailsRail, 2);
        SetRow(beside, 2);
        Children.Add(beside);

        _canvas.BoxClicked += BoxClicked;
        _canvas.KindPicked += PickKind;
        _canvas.BoxDoubleClicked += id =>
        {
            if (CanOpen(id)) ZoomInto(id);
        };
        _canvas.EdgeClicked += id =>
        {
            if (_folder is null) return;
            Interacted();
            var edge = Scene()?.Edges.FirstOrDefault(e => e.Id == id);
            if (edge is null) return;
            if (Recording is { } rec)
            {
                // While a flow is recorded a click on a line is part of the recording: it picks the step's ends and the line, and the panel stays the recorder.
                var strand = edge.Pair is null ? null : Views.Compute(_folder.Model, CurrentView()).Strands?.FirstOrDefault(s => s.Id == edge.Id);
                _gestures.PickLine(rec, edge, strand?.Label ?? "");
                return;
            }
            if (_side is Side.Line line && line.Id == edge.Id)
            {
                CloseDetails(); // its panel is already open: a second click closes it
                return;
            }
            _side = new Side.Line(edge.From, edge.To, Strand: edge.Pair is null ? null : edge.PickedId); // a trunk picks the first of its lines, which opens its pair
            Refresh();
        };
        _canvas.EdgeHovered += id => SetHover(id);
        _canvas.PaneClicked += PaneClicked;
        _canvas.FrameClicked += () =>
        {
            // While a flow is recorded, the outline is just empty canvas: the panel has its own work.
            if (Recording is not null) PaneClicked();
            else ShowLevel();
        };
        _perf = new PerfSession(new PerfHooks(() => _folder?.Runs, snap => ApplyLoad(snap), () => _perfPanel.SnapSlider(),
            (places, active) => _perfPanel.SetPlaces(places, active, false), frame => TopLevel.GetTopLevel(this)?.RequestAnimationFrame(_ => frame()), () => Still));
        _playback = new Playback(new PlaybackHooks(() => Comparing ? null : PlayWhere(), () => _canvas.StepMoving, Refresh, (ms, then) => _canvas.Clock.After(ms, () => HeldButton.After(this, then)), _canvas.Clock));
        _playback.AutoToggled += on => AutoplayPicked?.Invoke(on);
        _playback.SpeedChanged += speed => SpeedPicked?.Invoke(speed);
        WirePerformance();
        _panels = new Panels(_nav, _rail, _detailsRail, _navSash, _detailsSash, _panel, _canvas, _perf, _host);
        _panels.Changed += state => NavigatorChanged?.Invoke(state);
        _panels.Resized += ApplyWidths;
        _compareMode = new CompareMode(_compareHost, _overlay, _player, _nav, _perf, _host);
        _compareMode.ChangesPicked += on => ChangesPicked?.Invoke(on);
        _failures = new FailuresTab(_nav.Failures, _canvas, _host);
        _nav.Flows.Opened += flow => OpenFlow(flow.Id);
        _nav.Explorer.Picked += PickRow;
        _nav.Explorer.Opened += OpenRow;
        _player.Back += () => StepTo(StopIndex() - 1);
        _player.Next += () => StepTo(StopIndex() + 1);
        _player.GoTo += StepTo;
        _player.Stop += Stop;
        _player.Play += _playback.TogglePlay;
        _player.Autoplay += _playback.ToggleAuto;
        _player.Clock = _canvas.Clock;
        // A fit leaves room at the foot for the player's strip and a little air (at least 80, never more than 60% of the canvas), and fits again when the strip grows or
        // shrinks. The zoom buttons and the key of the lines sit above it.
        _canvas.PlayerRoom = () => Math.Clamp(_player.Bounds.Height + 24, 80, Math.Max(80, _canvas.Bounds.Height * 0.6));
        _player.SizeChanged += (_, e) =>
        {
            if (e.HeightChanged) _canvas.Refit();
            LiftOverPlayer();
        };
        _player.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsVisibleProperty) LiftOverPlayer();
        };
        // The payload card on a paused dot keeps clear of the player card and the panels that lie over the canvas.
        _canvas.Avoid = () => [.. new Control[] { _player, _panel, _nav }
            .Where(c => c.IsEffectivelyVisible && c.Bounds.Width > 0 && c.Bounds.Height > 0)
            .Select(c => c.TranslatePoint(new Point(0, 0), _canvas) is { } at ? new Avalonia.Rect(at, c.Bounds.Size) : default)
            .Where(r => r.Width > 0)];
        _player.Speed += _playback.SetSpeed;
        _player.FoldChanged += folded => PlayerFoldedPicked?.Invoke(folded);
        _player.HeightChanged += height => PlayerHeightPicked?.Invoke(height);
        _player.ScrubTo += _playback.ScrubTo;
        _player.Replay += _playback.Replay;
        _player.OpenFlow += OpenLinked;
        _player.BackToFlow += GoBack;

        Focusable = true;
        IsTabStop = false; // a click on the diagram, or code, gives it the keyboard; Tab goes to the controls inside it
        // Every press, handled or not (the canvas handles its own): it says which half the reader is working in.
        AddHandler(PointerPressedEvent, OnPointerDown, RoutingStrategies.Tunnel, handledEventsToo: true);
        // On the whole window, so keys work wherever the focus happens to be: a click on a button must not switch the shortcuts off.
        AttachedToVisualTree += (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not { } top) return;
            top.AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Bubble);
            top.AddHandler(KeyDownEvent, OnSpaceDown, RoutingStrategies.Tunnel);
            top.AddHandler(KeyDownEvent, OnArrowDown, RoutingStrategies.Tunnel);
            top.AddHandler(KeyUpEvent, OnSpaceUp, RoutingStrategies.Tunnel);
        };
        DetachedFromVisualTree += (_, e) =>
        {
            if (e.RootVisual is not Interactive top) return;
            top.RemoveHandler(KeyDownEvent, OnKeyDown);
            top.RemoveHandler(KeyDownEvent, OnSpaceDown);
            top.RemoveHandler(KeyDownEvent, OnArrowDown);
            top.RemoveHandler(KeyUpEvent, OnSpaceUp);
        };
        ActualThemeVariantChanged += (_, _) => Refresh();
    }

    public Folder? Folder => _folder;

    // What a test can look at.
    internal string? SelectedBoxId => SelectedBox;
    internal bool HasPanel => ShownTab is not null || RightOpen;
    internal bool IsMoving => _levelMotion.Moving;
    internal bool ShowsEmptyNote => _empty.IsVisible;
    internal string? BannerText => _banner.IsVisible ? _bannerText.Text : null;

    /// <summary>The button that lists the problems, for tests.</summary>
    internal Button ProblemsButtonNow => _bar.ProblemsButton;
    internal string? PlayingFlowId => PlayingFlow()?.Id;
    internal int PlayingStep => StopIndex();
    internal PlayerCard Card => _player;
    internal bool ShortcutsOpen => _shortcuts is not null;
    internal bool SearchOpen => _search is not null;

    internal SearchBox? SearchNow => _search;

    /// <summary>Sets this reader's own line style: "straight", "curved" or "angled" (anything else goes back to the project's).</summary>
    public void PickLines(string? style)
    {
        _ownLines = style is "straight" or "curved" or "angled" ? style : null;
        Refresh();
    }

    public string View => _view;

    public CanvasView Canvas => _canvas;

    public string LineStyle => Editing ? _folder?.Model.LineStyle ?? "straight" : _ownLines ?? _folder?.Model.LineStyle ?? "straight";

    private Control ZoomButtons()
    {
        Button Make(string icon, string name, Action click)
        {
            var b = new Button { Content = Icons.Make(icon, "zoomicon", 16) };
            b.Classes.Add("zoom");
            b.Click += (_, _) => click();
            Avalonia.Automation.AutomationProperties.SetName(b, name);
            ToolTip.SetTip(b, name);
            return b;
        }
        var group = new Border
        {
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(16),
            Child = new StackPanel
            {
                Children =
                {
                    Make(Icons.Plus, "Zoom in", () => _canvas.ZoomBy(1.25)),
                    Make(Icons.Minus, "Zoom out", () => _canvas.ZoomBy(0.8)),
                    Make(Icons.Fit, "Fit the view", FitNow),
                },
            },
        };
        group.Classes.Add("zoomgroup");
        return group;
    }

    // ---- what is loaded ----------------------------------------------------------------------------------------

    /// <summary>Lets go of the folder's watcher. The window calls this when it closes; without it the watcher outlives the window.</summary>
    public void Dispose()
    {
        _edit.Dispose();
    }

    public void Load(Folder folder, string dir)
    {
        var sameFolder = _dir is not null && ModelFolders.Key(_dir) == ModelFolders.Key(dir); // read again (the watch was lost), not another folder
        _folder = folder;
        _dir = dir;
        _models = [];
        ShowCurrentModel();
        _modelsLoaded = LoadModels(dir);
        _sketchOf = Sketches.ModelOf(dir);
        _bar.ShowSketch(_sketchOf is null ? null : Sketches.NameOfModel(_sketchOf) is { Length: > 0 } owner ? owner : "Model");
        _sketches = [];
        _sketchesLoaded = LoadSketches(dir);
        WarmCode(folder);
        _edit.Open(dir, Reload, SetBanner);
        _view = Names.Root;
        _side = null;
        _panels.Reset();
        _perf.StopRamp();
        _failures.Reset();
        _playback.Head = null;
        _hover = null;
        _compareMode.Reset(sameFolder); // another folder has other flows
        _codeBase = null;
        _repoRoot = FolderLoader.RepoRoot(dir);
        SetBanner(null);
        Refresh();
        _codeBaseLoaded = LoadCodeBase(dir);
        Dispatcher.UIThread.Post(() => Focus());
    }

    /// <summary>Carries out a link's action, and says in a notice if it couldn't. An app that was chosen and has since gone is said so, since the link then opens the default way.</summary>
    private async Task RunLink(LinkAction action)
    {
        if (CustomApp() is { } app && !File.Exists(app))
            ShowNotice("The app chosen for opening links is gone, so links open the default way. Choose another under File > Open Files With.", 6);
        var run = LinkRunner ?? (a => TopLevel.GetTopLevel(this) is { } top ? LinkLauncher.RunAsync(top, a) : Task.FromResult<string?>(null));
        if (await run(action) is { } problem) ShowNotice(problem);
    }

    /// <summary>The text last copied (the Failures panel's table, the Performance panel's starter run), for a test that has no clipboard.</summary>
    internal string? CopiedText { get; private set; }

    /// <summary>Puts text on the clipboard. When the clipboard isn't there it says so in a notice and returns false, so a caller shows its own notice only on true.</summary>
    internal async Task<bool> CopyAsync(string text)
    {
        CopiedText = text;
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            try
            {
                await clipboard.SetTextAsync(text);
                return true;
            }
            catch (Exception)
            {
                // the clipboard wasn't available: said below
            }
        }
        ShowNotice(CopyFailed, 6);
        return false;
    }

    /// <summary>What a copy that didn't reach the clipboard says.</summary>
    internal const string CopyFailed = "Couldn't copy: the clipboard isn't available. Try again.";

    /// <summary>Looks for the repo's other models away from the UI thread, since a big repo takes a moment to walk. The picker shows only when there are several.</summary>
    private async Task LoadModels(string dir)
    {
        var ticket = ++_modelsAsked;
        try
        {
            var models = await Task.Run(() => RepoModels.InRepoOf(dir));
            if (_dir != dir || ticket != _modelsAsked) return; // another folder was loaded while this one was being read
            _models = models;
            ShowCurrentModel();
        }
        catch (Exception e)
        {
            if (_dir == dir && ticket == _modelsAsked) ShowNotice($"Couldn't look for other models: {e.Message}", 6);
        }
    }

    // How many lookups of each kind were started: only the latest one that finishes is shown, so a slow one can't put back what a newer one replaced.
    private int _modelsAsked, _sketchesAsked, _codeBaseAsked;

    private void ShowCurrentModel() => _bar.ShowModels(_models, _dir);

    /// <summary>Looks for the model's sketches away from the UI thread (each is a file to read). A sketch holds none.</summary>
    private async Task LoadSketches(string dir)
    {
        if (_sketchOf is not null) return;
        var ticket = ++_sketchesAsked;
        try
        {
            var sketches = await Task.Run(() => Sketches.List(dir));
            if (_dir != dir || ticket != _sketchesAsked || sketches.SequenceEqual(_sketches)) return; // another folder was loaded, or a newer read began, while this one was being read; or nothing changed
            _sketches = sketches;
            ShowSketches();
        }
        catch (Exception e)
        {
            if (_dir == dir && ticket == _sketchesAsked) ShowNotice($"Couldn't list the sketches: {e.Message}", 6);
        }
    }

    private void ShowSketches() => _nav.Explorer.Sketches.Update(_dir, _sketches, _edit.SaveOff, _sketchOf is not null);

    internal SketchesView SketchesGroup => _nav.Explorer.Sketches;

    /// <summary>The name of the model this is a sketch of, as the bar shows it, or null when this is a model.</summary>
    internal string? SketchOwner => _bar.SketchOf;

    internal Button OwnerButtonForTest => _bar.OwnerButton;

    internal void PressOwner() => _bar.OwnerButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    internal ComboBox ModelPicker => _bar.ModelPicker;

    internal IReadOnlyList<ModelEntry> Models => _models;

    /// <summary>Done once what the folder last loaded looks up in the background is in and shown: the repo's other models and the code link.</summary>
    internal Task Settled => Task.WhenAll(_modelsLoaded, _codeBaseLoaded, _sketchesLoaded);

    private async Task LoadCodeBase(string dir)
    {
        var ticket = ++_codeBaseAsked;
        try
        {
            // Asking git starts a process, and the start itself waits for the system: off the UI thread.
            var codeBase = await Task.Run(() => CodeLinks.BaseFor(FolderLoader.RepoRoot(dir)));
            if (_folder is null || _dir != dir || ticket != _codeBaseAsked) return;
            _codeBase = codeBase;
            HeldButton.After(this, () =>
            {
                Refresh();
                Sources.Refresh();
            });
        }
        catch (Exception e)
        {
            if (_dir == dir && ticket == _codeBaseAsked) ShowNotice($"Couldn't work out where the code links go: {e.Message}", 6);
        }
    }

    /// <summary>A model that holds code gets the colouring engine started in the background, so the first panel that shows code does not wait for it.</summary>
    private static void WarmCode(Folder folder)
    {
        if (folder.Model.Objects.Any(o => o.Value.Snippets is List<object?> { Count: > 0 })) CodeInk.Prefetch(folder.Model.Objects.Select(o => o.Value).Where(o => o.Snippets is List<object?> { Count: > 0 }));
    }

    /// <summary>A changed folder arrives: show it, keeping where the reader is as far as it still exists.</summary>
    public void Reload(Folder folder)
    {
        // A sketch added or taken away changes no file of the model, so the check below would pass it by: the list of sketches is read on its own.
        if (_dir is { } dir) _sketchesLoaded = LoadSketches(dir);
        // The folder read again is what is on show (the watch says so after the app's own save, which has been shown already): nothing to draw again.
        if (_folder is { } shown && !_banner.IsVisible && FolderSame.Is(shown, folder)) return;
        _folder = folder;
        WarmCode(folder);
        if (_side is Side.Box box && folder.Model.GetObject(box.Id) is null) _side = null;
        if (_side is Side.Boxes boxes) _side = EditGestures.SideOf(boxes.Ids.Where(p => folder.Model.GetObject(p) is not null).ToList()); // boxes that went are no longer picked
        if (!PerfOpen || LoadTest is null) _perf.StopRamp(); // a ramp whose run is gone has nothing to run on, and its loop has already ended
        SetBanner(null);
        Refresh();
    }

    public void SetBanner(string? text)
    {
        _banner.IsVisible = text is not null;
        _bannerText.Text = text;
        UpdateEmpty();
    }

    /// <summary>Says what is happening in a card over the canvas. With <paramref name="seconds"/> it goes by itself.</summary>
    public void ShowNotice(string text, double seconds = 0, Action? undo = null)
    {
        DismissNotice();
        var notice = new Notice(text, DismissNotice, undo is null ? null : "Undo", undo) { Margin = NoticeMargin };
        _notice = notice;
        _overlay.Children.Add(notice);
        if (seconds > 0)
            Later.After(seconds * 1000, () =>
            {
                if (_notice == notice) DismissNotice();
            });
    }

    /// <summary>A model with nothing in it shows a few words about what to do, not a blank canvas. A file that can't be read has its banner already.</summary>
    private void UpdateEmpty()
    {
        _empty.IsVisible = _folder is not null && !_banner.IsVisible && !Comparing && (_view == Names.Root || Editing) && _canvas.Scene is { Boxes.Count: 0 };
        _emptyTitle.Text = "No shapes yet";
        _emptyBody.Text = Editing
            ? "Press Add to put the first one here."
            : "Ask an AI to map this repo into Flowy, draw it yourself with Edit, or add YAML to the flowy/ folder.";
    }

    /// <summary>The view on screen, or the flow playing, as Mermaid text in a code fence: what the browser's Mermaid button copies.</summary>
    public string? MermaidText() =>
        _folder is not { } folder ? null : "```mermaid\n" + (PlayingFlow() is { } f ? Mermaid.Flow(folder.Model, f.Id) : Mermaid.View(folder.Model, CurrentView())) + "```\n";

    /// <summary>The diagram as it is on screen, without the bar and the panel, as a PNG at <paramref name="scale"/> times the screen's size. False when there is nothing on screen to draw, and then no file is written.</summary>
    public bool SavePicture(string path, double scale = 2)
    {
        var host = Comparing ? _compareHost : _motionHost;
        var size = host.Bounds.Size;
        if (size.Width < 1 || size.Height < 1) return false;
        var was = host.Background;
        host.Background = this.TryFindResource("BgBrush", ActualThemeVariant, out var bg) && bg is IBrush brush ? brush : Brushes.White;
        try
        {
            using var bitmap = new RenderTargetBitmap(new PixelSize((int)Math.Ceiling(size.Width * scale), (int)Math.Ceiling(size.Height * scale)), new Vector(96 * scale, 96 * scale));
            bitmap.Render(host);
            bitmap.Save(path, PngBitmapEncoderOptions.Default);
            return true;
        }
        finally
        {
            host.Background = was;
        }
    }

    /// <summary>What to tell the reader after Save Picture: "Saved" only when the file was written. No <paramref name="path"/> means the place picked is not a folder on this computer.</summary>
    internal static string PictureNotice(string? path, bool saved) =>
        path is null ? "Couldn't save the picture: pick a folder on this computer"
        : saved ? $"Saved {Path.GetFileName(path)}."
        : "Couldn't save the picture: nothing on screen to draw";

    /// <summary>The name a picture of what's on screen suggests: the model, then the level.</summary>
    public string PictureName(string model)
    {
        var level = _folder is null ? "" : Views.NameOf(_folder.Model, CurrentView());
        var name = level == "Overview" ? model : $"{model} - {level}";
        return string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
    }

    private void DismissNotice()
    {
        if (_notice is null) return;
        var held = KeyboardFocus.Within(_notice); // Dismiss or Undo had the keyboard
        _overlay.Children.Remove(_notice);
        _notice = null;
        if (held) KeyboardFocus.HandBack(this);
    }

    // ---- derived state -----------------------------------------------------------------------------------------

    /// <summary>A box with children opens.</summary>
    private bool CanOpen(string id) => _folder is { } f && (Views.HasChildren(f.Model, id) || (Editing && Checks.TypesIn(f.Model, id).Count > 0));

    /// <summary>The view shown: after a reload the view's object may be gone or empty, and the nearest one that still exists stands in.</summary>
    private string CurrentView() => _folder is null ? Names.Root : Views.Chain(_folder.Model, _view).FirstOrDefault(v => v == Names.Root || CanOpen(v)) ?? Names.Root;

    private string? SelectedBox => _side is Side.Box s ? s.Id : null;

    /// <summary>The boxes drawn as selected: the open box, or the two picked for the step being recorded.</summary>
    private IEnumerable<string> SelectedBoxes => Recording is { } r ? new[] { r.From, r.To }.OfType<string>() : _side is Side.Boxes many ? many.Ids : SelectedBox is { } b ? [b] : [];

    private Scene? Scene() => _canvas.Scene;

    private List<(string Id, Flow Flow)> FlowsHere()
    {
        if (_folder is null) return [];
        var view = CurrentView();
        return _folder.Model.Flows.Where(kv => kv.Value.View == view && (kv.Value.Steps.Count > 0 || Editing)).Select(kv => (kv.Key, kv.Value)).ToList();
    }

    private (string Id, Flow Flow)? PlayingFlow() => Editing || PerfOpen || FailuresOpen || _compareMode.State is not null ? null : _playback.Head is { } p && FlowsHere().FirstOrDefault(f => f.Id == p.Flow) is { Flow: not null } found ? found : null;

    /// <summary>What the player steps through: the stops of a flow. A flow with no groups has one for each step.</summary>
    private IReadOnlyList<Stop> StopsOf(Flow flow) => _stops.GetValue(flow, f => Structure.Stops(f));

    private int StopIndex() => PlayingFlow() is { } f && _playback.Head is { } p ? Math.Max(0, Math.Min(p.Step, StopsOf(f.Flow).Count - 1)) : 0;

    // ---- drawing -----------------------------------------------------------------------------------------------

    /// <summary>Draws the reader again as it is, as a change on disk or work that ends late does. For the tests: a redraw must change nothing the reader can see.</summary>
    internal void DrawAgain() => Refresh();

    /// <summary>
    /// Draws everything as it is now, or once the button held down is up (<see cref="HeldButton"/>). The keyboard stays on the control that had it, also when the redraw makes
    /// that control again (<see cref="KeyboardFocus.Keep"/>).
    /// </summary>
    private void Refresh() => HeldButton.After(this, DrawKeepingKeyboard);

    private void DrawKeepingKeyboard()
    {
        var keyboard = KeyboardFocus.Keep(this);
        Draw();
        keyboard?.Invoke();
    }

    private void Draw()
    {
        if (_folder is not { } folder) return;
        var model = folder.Model;
        _compareMode.CloseIfBroken(folder);
        var view = CurrentView();
        var flow = PlayingFlow();
        var index = StopIndex();
        _panels.FollowCanvas(model, view);

        var shown = Comparing ? null : DrawScene(folder, view, flow, index); // the comparison has canvases of its own
        UpdateEmpty();

        // Fit when the view changes or a flow starts or stops, not on every step.
        var key = $"{view} {flow?.Id}";
        if (key != _fitKey)
        {
            _fitKey = key;
            _fitRoom = (_panels.NavInset, _panels.DetailsInset);
            _canvas.Fit(_panels.DetailsInset, flow is not null, _panels.NavInset); // into the room beside the open panels, so no shape starts under one
        }
        else RefitBesidePanels();

        RefreshBar(model, view);
        RefreshEdit();
        RefreshPanel(model, view);
        if (PerfOpen) ShowPerfPanel(model, view); // before ApplyLoad, which moves the panel to the load
        ApplyLoad();
        _failures.Apply();
        UpdateMotion(model, view, flow, index, shown); // the step begins before its card is drawn: the card's button says what the player does on this step, not on the one before
        RefreshPlayer(model, view, flow, index, shown);
        RefreshCompare(folder);
        if (_levelMotion.Landing || _levelMotion.Moving) _navigatorLate = true; // the side panel follows when the move lands: building it on the way would stop the zoom halfway
        else
        {
            _navigatorLate = false;
            RefreshNavigator(model, view, flow);
        }
        if (view != _warmedView || !ReferenceEquals(folder, _warmedFolder)) PrewarmNeighbours(folder, view);
    }

    private string? _warmedView;
    private Folder? _warmedFolder;

    /// <summary>Has the canvas make, in idle time, the boxes of the views one move away (the ones inside this view, and the one around it), so the first visit to one is as quick as the next.</summary>
    private void PrewarmNeighbours(Folder folder, string view)
    {
        (_warmedView, _warmedFolder) = (view, folder);
        if (Comparing) return;
        var model = folder.Model;
        var near = Views.Compute(model, view).Members.Where(CanOpen).Take(MaxWarmViews).ToList();
        if (view != Names.Root) near.Add(Views.ParentOf(model, view));
        if (near.Count > 0) _ = WarmViews(folder, view, near, LineStyle);
    }

    private const int MaxWarmViews = 8;

    private async Task WarmViews(Folder folder, string view, List<string> near, string lineStyle)
    {
        var scenes = await Task.Run(() => near.Select(v => SceneBuilder.Build(folder.Model, v, null, folder.Problems, null, new SceneDrawing(lineStyle))).ToList());
        if (ReferenceEquals(folder, _warmedFolder) && view == _warmedView && !Comparing) _canvas.Prewarm(scenes);
    }

    /// <summary>The canvas alone: what pointing at a line changes. The panel keeps its scroll, its open rows and its selection.</summary>
    private Playing? DrawScene(Folder folder, string view, (string Id, Flow Flow)? flow, int index)
    {
        var model = folder.Model;
        Playing? shown = null;
        if (flow is { } f) shown = FlowStage.PlayingAt(model, view, f.Flow, StopsOf(f.Flow), index, LineStyle);
        else if (Recording is { } rec) shown = EditGestures.RecordingShown(model, view, rec, LineStyle);
        var line = _side is Side.Line l ? l.Id : null;
        var scene = SceneBuilder.Build(model, view, shown, folder.Problems, new Focus(SelectedBox, line, _hover), new SceneDrawing(LineStyle, line)); // the line picked opens the trunks of its pair
        var separate = model.Pairs == "separate";
        _canvas.Patterns = separate || _patterns;
        _canvas.FilterKind = _filterKind;
        _canvas.SetScene(scene, LineStyle, SelectedBoxes);
        // Where shapes stand at this stop, folded from the flow's start and the steps up to it: nothing is stored, so stepping back needs no undo.
        // While the Performance panel is open a run over time sets the states instead (a flow waits behind the panel).
        _canvas.ShowStates(flow is { } playing ? States.Marks(model, States.At(playing.Flow, StopsOf(playing.Flow), index)) : RunMarks(model));
        // What the flow has left open by this stop is worked out the same way, so stepping back needs no undo.
        _canvas.ShowChannels(flow is { } open ? FlowStage.OpenAt(model, view, open.Flow, StopsOf(open.Flow), index, LineStyle) : null);
        return shown;
    }

    private void RefreshBar(Model model, string view)
    {
        _bar.ShowCrumbs(model, view);
        _bar.ShowLines(Editing ? model.LineStyle : _ownLines ?? model.LineStyle, Editing ? "For everyone (saved in model.yaml)" : "This screen only");
        _bar.ShowPatterns(model.Pairs != "separate", _patterns);
        _bar.ShowProblems(_folder!.Problems);
    }

    /// <summary>Toggles pattern colours and marks across a general doc view.</summary>
    private void TogglePatterns()
    {
        _patterns = !_patterns;
        if (!_patterns) _filterKind = null;
        Refresh();
    }

    private void PickKind(string? kind)
    {
        _filterKind = kind;
        _canvas.FilterKind = _filterKind;
    }

    /// <summary>A line style picked in the bar. Editing, it sets the project's style, which everyone sees (lines: in model.yaml); reading, it changes only this screen.</summary>
    private void ChooseLines(string style)
    {
        if (Editing)
        {
            _ = RunAsync(d => EditOps.SetLines(d, style));
            return;
        }
        _ownLines = style == (_folder?.Model.LineStyle ?? "straight") ? null : style; // the project's own style isn't kept as a pick: the screen follows the project again
        LinesPicked?.Invoke(_ownLines);
        Refresh();
    }

    private UsedByPanel? _usedByPanel;
    private Side.UsedBy? _usedBySide;

    private void RefreshPanel(Model model, string view)
    {
        if (_side is not Side.UsedBy && _usedByPanel is not null)
        {
            _usedByPanel = null;
            _usedBySide = null;
            _canvas.ShowUsed(new HashSet<string>(), new HashSet<string>());
        }
        switch (_side)
        {
            case Side.UsedBy used when Editing:
                if (_usedByPanel is null || !ReferenceEquals(_usedBySide, used))
                {
                    _usedBySide = used;
                    var fresh = new UsedByPanel(_panel, model, used.Targets, RunAsync);
                    fresh.Marked += (going, flagged) => _canvas.ShowUsed(going, flagged);
                    fresh.Done += text =>
                    {
                        CloseDetails();
                        ShowNotice(text, 0, () => _ = UndoAsync());
                    };
                    fresh.Cancelled += () =>
                    {
                        _side = used.Back;
                        Refresh();
                        Focus();
                    };
                    _usedByPanel = fresh;
                    _panel.ShowUsedBy(fresh, model);
                    fresh.Update(model); // now that the canvas is listening, it says which shapes are going
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => fresh.Focus());
                }
                else _panel.ShowUsedBy(_usedByPanel, model);
                break;
            case Side.Box { Id: var id } when Editing:
                _panel.ShowObjectEditor(model, id, _folder!.Problems, RunAsync, OpenObject, SetHover, AskDelete);
                break;
            case Side.Box { Id: var id }:
                _panel.ShowObject(model, id, _folder!.Problems, _codeBase, new LinkContext(_repoRoot!, () => CustomApp(), RunLink), OpenObject, SetHover, StateHere(id));
                break;
            case Side.Line { From: var from, To: var to, Strand: var strand } when Editing:
                _panel.ShowLineEditor(model, view, from, to, _folder!.Problems, RunAsync, CloseDetails, AskDelete, strand, SetHover, text => ShowNotice(text, 0, () => _ = UndoAsync()));
                break;
            case Side.Line { From: var from, To: var to, View: var lineView, Strand: var strand }:
                var targetView = lineView ?? view;
                _panel.ShowLine(model, targetView, from, to, _folder!.Problems, strand, SetHover, () => ShowPairOverlay(targetView, from, to));
                break;
            case Side.Add when Editing:
                _panel.ShowAdd(model, view, RunAsync, OpenObject);
                break;
            case Side.Flow { Rec: var rec } when Editing:
                _panel.ShowRecorder(model, view, rec, RunAsync,
                    r => _gestures.SetRecording(r), name => Navigation.NewId(name, model.Flows.Keys, "flow"), CloseDetails, OpenFlow, text => ShowNotice(text, 0, () => _ = UndoAsync()));
                break;
            default:
                ShowViewDetails(model, view);
                break;
        }
    }

    /// <summary>The state a shape is in at the stop on show, for Details: null when it is Running or no flow plays.</summary>
    private StateMark? StateHere(string id) => _canvas.StatesShown.GetValueOrDefault(id);

    /// <summary>Details with nothing picked, while its rail button is pressed: the level you are inside, or the project's Overview at the top.</summary>
    private void ShowViewDetails(Model model, string view)
    {
        if (_panels.Right != RightPanel.Details) _panel.Clear();
        else if (view == Names.Root && Editing) _panel.ShowProjectEditor(model, Totals(), RunAsync);
        else if (view == Names.Root) _panel.ShowOverview(model, Totals());
        else if (Editing) _panel.ShowObjectEditor(model, view, _folder!.Problems, RunAsync, OpenObject, SetHover, AskDelete);
        else _panel.ShowObject(model, view, _folder!.Problems, _codeBase, new LinkContext(_repoRoot!, () => CustomApp(), RunLink), OpenObject, SetHover);
    }

    private void RefreshPlayer(Model model, string view, (string Id, Flow Flow)? flow, int index, Playing? shown)
    {
        if (flow is not { } f)
        {
            if (!_compareMode.PickerFor.OnRow) _compareMode.DropPicker(); // its flyout hangs on the card of the flow playing; one from a row of the navigator does not
            _player.Clear();
            _canvas.SetMarks([]);
            return;
        }
        _player.CompareOff = CompareChoices.Off(model, Editing);
        (string Name, int Step)? trail = _playback.Head is { Trail.Count: > 0 } here ? TrailBar(model, here.Trail[^1]) : null;
        var (card, marks) = FlowStage.CardAt(model, f.Flow, f.Id, StopsOf(f.Flow), index, shown, _playback.ShowsPause, trail, _canvas.StatesShown.Values.ToList(), null, _canvas.ChannelKindsShown, auto: _playback.Auto);
        _player.Show(card, FlowStage.EveryCard(model, view, f.Flow, f.Id, StopsOf(f.Flow), shown, trail));
        _canvas.SetMarks(marks);
    }

    /// <summary>The Back bar's words: the flow the reader came from and the stop they left, one that still exists after a reload.</summary>
    private (string Name, int Step) TrailBar(Model model, FlowPlace left)
    {
        var known = model.Flows.TryGetValue(left.Flow, out var parent);
        var last = known ? StopsOf(parent!).Count - 1 : left.Step;
        return (known && !string.IsNullOrEmpty(parent!.Name) ? parent.Name : left.Flow, Math.Min(left.Step, last) + 1);
    }

    /// <summary>Lights a line as if the pointer were on it.</summary>
    public void SetHover(string? id)
    {
        if (_hover == id) return;
        _hover = id;
        if (_folder is { } folder) DrawScene(folder, CurrentView(), PlayingFlow(), StopIndex());
    }

    // ---- moving about ------------------------------------------------------------------------------------------

    /// <summary>Shows a view straight away: no zoom.</summary>
    public void GoTo(string view)
    {
        if (_folder is null) return;
        if (_compareMode.State is { Kind: "flow" } && UnlessDraft(() => GoTo(view))) return; // going to a level ends a comparison of flows: a note that isn't saved asks first
        Interacted();
        RememberLevel(view);
        _navigatorLate = false; // the Refresh below brings the side panel up to date
        _levelMotion.Stop();
        _view = view;
        _playback.Head = null;
        _hover = null;
        _filterKind = null;
        ClosePairOverlay(false);
        if (_compareMode.State is { Kind: "flow" }) CloseCompare(false); // two flows are compared on their own views, so going to a level ends it; two runs are compared on the level, and both follow it
        if (_side is not (null or Side.Box)) _side = null; // lines belong to one view
        Refresh();
    }

    /// <summary>
    /// Where the reader was is where Esc takes them back to. A way back has already taken its level off the list, and a jump up (Z, the breadcrumb) forgets the list.
    /// </summary>
    private void RememberLevel(string to)
    {
        var arrived = _arriving is { } a && a.Id == to ? a.Back : (bool?)null;
        _arriving = null;
        if (arrived is null) Levels.Remember(_levels, CurrentView(), to);
        else if (arrived is false) _levels.Clear();
    }

    /// <summary>Zooms out to a level on purpose: Esc has nothing to go back to from there.</summary>
    private void JumpTo(string id)
    {
        _arriving = (id, false);
        ZoomOut(id);
    }

    /// <summary>Opens a box the way a double-click does.</summary>
    public void OpenBox(string id)
    {
        if (CanOpen(id)) ZoomInto(id);
    }

    /// <summary>Opens a box from where it sits on screen: zoom in when it's inside this view, slide across when it sits beside it.</summary>
    private void ZoomInto(string id)
    {
        Interacted();
        _side = null;
        ZoomFrom(id, Navigation.MoveBetween(_folder!.Model, CurrentView(), id), id);
    }

    /// <summary>Zooms to view <paramref name="to"/> from where box <paramref name="id"/> sits on screen, or about the middle when it isn't drawn.</summary>
    private void ZoomFrom(string to, Move move, string id) => ZoomAt(to, move, _canvas.RectOf(id) is { } r ? _canvas.Viewport.ToScreen(r.Center) : Middle());

    /// <summary>Zooms to view <paramref name="to"/> about <paramref name="origin"/> on the canvas, and remembers where it started.</summary>
    private void ZoomAt(string to, Move move, Pt origin)
    {
        var middle = Middle();
        if (_slides.Count > 100) _slides.Clear();
        _slides[(CurrentView(), to)] = new Pt(origin.X - middle.X, origin.Y - middle.Y);
        _levelMotion.Zoom(to, move, origin, _compareMode.State is not null);
    }

    private Pt Middle() => new(_canvas.Bounds.Width / 2, _canvas.Bounds.Height / 2);

    /// <summary>Zooms out to a view, about the middle of the canvas: the box's place in the outer view isn't known until it's drawn.</summary>
    private void ZoomOut(string id) => ZoomAt(id, Navigation.MoveBetween(_folder!.Model, CurrentView(), id), Middle());

    public void FitNow()
    {
        if (Comparing) _compareMode.View?.FitFocused(); // F fits the pane that has the focus, or the canvas of Swap
        else _canvas.Fit(_panels.DetailsInset, PlayingFlow() is not null, _panels.NavInset, 220);
    }

    // ---- selecting ---------------------------------------------------------------------------------------------

    /// <summary>The reader did something: a pending click on a box that waits out the double-click is dropped, and the drag just made can no longer be taken back with Esc.</summary>
    private void Interacted()
    {
        StopOpening();
        DidSomethingElse();
    }

    /// <summary>Drops the click on a box that was waiting out the double-click window.</summary>
    private void StopOpening()
    {
        _opening?.Dispose();
        _opening = null;
        _openingBox = null;
    }

    private void PaneClicked()
    {
        Interacted();
        if (Recording is { } rec)
        {
            _side = new Side.Flow(rec with { From = null, To = null, Via = null });
            Refresh();
            return;
        }
        _side = null;
        Refresh();
        Focus();
    }

    /// <summary>Opens Details on the level you are inside, as its button on the rail does: what a click on the outline round that level does.</summary>
    private void ShowLevel()
    {
        Interacted();
        if (_panels.Right == RightPanel.Details && _side is null)
        {
            CloseDetails(); // its Details are already showing: a second click closes them
            return;
        }
        _side = null;
        _panels.Right = RightPanel.Details;
        Refresh();
        Focus();
    }

    private void BoxClicked(string id)
    {
        Interacted();
        if (Recording is { } rec)
        {
            _gestures.PickBox(rec, id);
            return;
        }
        if (_side is Side.Box { Id: var open } && open == id)
        {
            CloseDetails(); // its panel is already open: a second click closes it
            return;
        }
        // Zooming into a box is a double-click, and its first click must not open the panel. With a panel already open there's
        // nothing to open, only its box to change, so that goes at once: no wait between one box and the next.
        if (!CanOpen(id) || _side is not null)
        {
            OpenObject(id);
            return;
        }
        _openingBox = id;
        _opening = Later.After(DoubleClickMilliseconds, () =>
        {
            StopOpening();
            OpenObject(id);
        });
    }

    /// <summary>Shows a box's panel, and moves the view just far enough that the box isn't under it.</summary>
    public void OpenObject(string id)
    {
        if (_folder?.Model.GetObject(id) is null) return;
        DidSomethingElse();
        _side = new Side.Box(id);
        if (_compareMode.View is { } compareView) compareView.Last = null; // shown from a list, not a pane: no pane outlines it
        Refresh();
        _canvas.Reveal(id, _panels.DetailsWidth, _panels.NavInset);
    }

    /// <summary>Picks a shape, and while the Failures panel is open a failure mode of the analysis on show if the id is one (for a picture: --select).</summary>
    public void Select(string id)
    {
        if (FailuresOpen && _failures.Analysis is { } analysis && analysis.Modes.Contains(id)) _failures.SelectMode(id);
        else OpenObject(id);
    }

    /// <summary>
    /// Shows the panel of a line of the current view. <paramref name="focusLabel"/> is a connection (its place in the model) whose label field takes the cursor as the panel opens: the one a drag
    /// just made, where each connection has a line of its own and a second one without a label would be a duplicate.
    /// </summary>
    public void OpenLine(string from, string to, int? focusLabel = null)
    {
        DidSomethingElse();
        _side = new Side.Line(from, to);
        Refresh();
        _canvas.RevealLabels(_panels.DetailsWidth, _panels.NavInset);
        if (focusLabel is { } connection && Editing) Avalonia.Threading.Dispatcher.UIThread.Post(() => _panel.CurrentLineEditor?.FocusLabel(connection), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    // ---- flows -------------------------------------------------------------------------------------------------

    public void Play(string flow, int step = 0)
    {
        if (Editing) return;
        // A step number is the file's; the player stops where that step is.
        var at = _folder?.Model.Flows.TryGetValue(flow, out var found) == true ? Structure.StopIndexOf(StopsOf(found), step) : step;
        _playback.Head = new Playhead(flow, at, []);
        Refresh();
    }

    private void StepTo(int index)
    {
        if (PlayingFlow() is not { } f || _playback.Head is not { } p) return;
        _playback.Head = p with { Step = Math.Max(0, Math.Min(index, StopsOf(f.Flow).Count - 1)) };
        Refresh();
    }

    private void Stop()
    {
        var held = KeyboardFocus.Within(_player);
        _playback.Head = null;
        Refresh();
        if (held) KeyboardFocus.HandBack(this); // Stop was the button that had the keyboard, and the card is gone
    }

    /// <summary>A step's story continues in another flow: opens it (on its own view), leaving the place to come back to.</summary>
    private void OpenLinked(string id)
    {
        if (_folder is not { } folder || PlayingFlow() is not { } here || _playback.Head is not { } p) return;
        if (!folder.Model.Flows.TryGetValue(id, out var target) || target.Steps.Count == 0 || !Views.IsView(folder.Model, target.View)) return; // a flow whose view can't open can't play
        var trail = Trails.Open(p.Trail, new FlowPlace(here.Id, StopIndex()));
        if (target.View != CurrentView()) GoTo(target.View!); // GoTo clears what plays
        _playback.Head = new Playhead(id, 0, trail);
        Refresh();
    }

    /// <summary>Back to the flow this one was opened from, at the stop the reader left.</summary>
    private void GoBack()
    {
        if (_folder is not { } folder || _playback.Head is not { } p || Trails.Close(p.Trail) is not { } closed) return;
        if (!folder.Model.Flows.TryGetValue(closed.Back.Flow, out var parent) || !Views.IsView(folder.Model, parent.View))
        {
            Stop(); // the flow it came from is gone, or can't play any more
            return;
        }
        if (parent.View != CurrentView()) GoTo(parent.View!);
        _playback.Head = new Playhead(closed.Back.Flow, closed.Back.Step, closed.Trail);
        Refresh();
    }

    // ---- search, shortcuts, problems ---------------------------------------------------------------------------

    public void OpenSearch(string query = "")
    {
        if (_folder is null) return;
        if (_search is not null && query == "")
        {
            _search.FocusField(); // already open: the query stays and is selected
            return;
        }
        CloseSearch(false);
        _search = new SearchBox(_folder.Model, id =>
        {
            CloseSearch(true);
            if (!ComparingFlows) GoTo(Views.ParentOf(_folder.Model, id)); // the view the box sits in; a comparison of flows stays open, and the Details show the shape
            OpenObject(id);
        }, () => CloseSearch(true), query);
        _overlay.Children.Add(_search);
    }

    private void CloseSearch(bool refocus)
    {
        if (_search is null) return;
        var search = _search;
        _search = null;
        _overlay.Children.Remove(search);
        if (refocus) Focus();
    }

    private void ToggleSearch()
    {
        if (_search is null) OpenSearch();
        else CloseSearch(true);
    }

    public void ShowShortcuts(bool show = true)
    {
        if (show == (_shortcuts is not null)) return;
        if (!show)
        {
            var held = KeyboardFocus.Within(_shortcuts!);
            _overlay.Children.Remove(_shortcuts!);
            _shortcuts = null;
            if (held) KeyboardFocus.HandBack(this);
            return;
        }
        _shortcuts = new ShortcutsCard(() => ShowShortcuts(false), KeyStateNow(false));
        _overlay.Children.Add(_shortcuts);
    }

    private void ToggleShortcuts() => ShowShortcuts(_shortcuts is null);

    /// <summary>Opens the focused pair communication overlay for two shapes in <paramref name="view"/>.</summary>
    internal void ShowPairOverlay(string view, string from, string to)
    {
        ClosePairOverlay(false);
        if (_folder is not { } folder) return;
        _pairOverlay = new PairOverlay(folder.Model, view, from, to, () => ClosePairOverlay(true));
        _overlay.Children.Add(_pairOverlay);
    }

    /// <summary>Closes the focused pair communication overlay if open.</summary>
    internal void ClosePairOverlay(bool refocus = false)
    {
        if (_pairOverlay is not { } overlay) return;
        var held = KeyboardFocus.Within(overlay);
        _overlay.Children.Remove(overlay);
        _pairOverlay = null;
        if (refocus && held) KeyboardFocus.HandBack(this);
    }

    private void Jump(Problem problem)
    {
        if (_folder is not { } folder) return;
        var spot = Navigation.Locate(folder.Model, problem);
        GoTo(spot.View);
        if (spot.Object is { } obj) OpenObject(obj);
        else if (spot.Line is { } line)
        {
            _side = new Side.Line(line.From, line.To);
            Refresh();
        }
        else if (spot.Failure is { } failure)
        {
            if (!CanFailures)
            {
                ShowNotice("Failures are not shown while editing.");
                return;
            }
            _failures.Choose(failure.Analysis, failure.Mode);
            _failures.Open();
        }
        else if (spot.Flow is { } flow)
        {
            // The player only lists flows with steps in a view that opens; Locate falls back to the top for a bad view.
            if (folder.Model.Flows[flow] is { Steps.Count: > 0 } f && f.View == spot.View) Play(flow, spot.Step ?? 0);
            else ShowNotice($"This flow can't play yet. Fix {problem.File} first.");
        }
    }
}
