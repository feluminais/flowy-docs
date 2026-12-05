using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Flowy.App.Canvas;
using Flowy.Core;

namespace Flowy.App;

/// <summary>
/// The Details panel at the right of the canvas: a box's description, code and connections, or the connections one line stands for. It shows one
/// thing at a time. Pointing at a connection lights its line on the canvas; the other box's name opens its panel. In edit mode the same
/// panel holds the forms (see <c>EditPanels.cs</c>), which stay put while the model reloads around them, so a field being typed in keeps its focus.
/// </summary>
internal sealed class SidePanel : Border
{
    private readonly StackPanel _holder = new() { Margin = new Thickness(22, 22, 22, 28) };
    private readonly ScrollViewer _scroll = new() { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private string? _shown; // what the holder has in it, by name, so a redraw of the same thing keeps its scroll
    private readonly Dictionary<(string Id, string Entry), bool> _openEntries = []; // which entries of a store's Data the reader opened or closed, kept when the panel is drawn again
    private ObjectEditor? _objectEditor;
    private LineEditor? _lineEditor;
    private ProjectEditor? _projectEditor;
    private AddForm? _addForm;
    private Recorder? _recorder;
    private UsedByPanel? _usedBy;
    private (Model Model, string Id, IReadOnlyList<Problem> Problems, string? CodeBase, string Root, string? App, StateMark? State, Avalonia.Styling.ThemeVariant Theme)? _objectFor; // what the box on show was drawn from
    private (Model Model, string View, IReadOnlyList<Problem> Problems, Avalonia.Styling.ThemeVariant Theme)? _lineFor; // what the line on show was drawn from

    // What a test can look at.

    internal ObjectEditor? CurrentObjectEditor => _objectEditor;

    internal LineEditor? CurrentLineEditor => _lineEditor;

    internal ProjectEditor? CurrentProjectEditor => _projectEditor;

    internal AddForm? CurrentAddForm => _addForm;

    internal Recorder? CurrentRecorder => _recorder;

    internal UsedByPanel? CurrentUsedBy => _usedBy;

    public event Action? Closed;

    public SidePanel()
    {
        AreaStyles.Add(this, "SidePanel");
        Classes.Add("panel");
        Width = Camera.Panel;
        HorizontalAlignment = HorizontalAlignment.Right;
        IsVisible = false;
        Focusable = false;
        _scroll.Content = _holder;
        var close = new Button { Content = Icons.Make(Icons.Close, "closeicon", 16), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 14, 14, 0) };
        close.Classes.Add("close");
        close.Click += (_, _) => Closed?.Invoke();
        Avalonia.Automation.AutomationProperties.SetName(close, "Close");
        Child = new Grid { Children = { _scroll, close } };
    }

    internal IBrush Resource(string key) => AppTheme.Brush(this, key);

    public void Clear()
    {
        IsVisible = false;
        _holder.Children.Clear();
        _shown = null;
        _objectEditor = null;
        _lineEditor = null;
        _projectEditor = null;
        _addForm = null;
        _recorder = null;
        _usedBy = null;
    }

    /// <summary>Puts <paramref name="content"/> in the panel. Showing the same thing again (by <paramref name="key"/>) keeps where the reader had scrolled to.</summary>
    private void Show(Control content, string key)
    {
        var same = key == _shown;
        _holder.Children.Clear();
        _holder.Children.Add(content);
        _objectEditor = null;
        _lineEditor = null;
        _projectEditor = null;
        _addForm = null;
        _recorder = null;
        _usedBy = null;
        _shown = key;
        IsVisible = true;
        if (!same) _scroll.Offset = default;
    }

    /// <summary>How much there is, as the line under the Overview's heading.</summary>
    internal static string Summary(OutlineTotals totals)
    {
        static string Count(int n, string word) => $"{n} {word}{(n == 1 ? "" : "s")}";
        return $"{Count(totals.Shapes, "shape")} · {Count(totals.Flows, "flow")}{(totals.Problems > 0 ? $" · {Count(totals.Problems, "problem")}" : "")}";
    }

    /// <summary>
    /// What Details shows at the top level when nothing is picked: the system's name and what it is (the <c>name:</c> and <c>about:</c> of model.yaml),
    /// how much there is, and where to go next.
    /// </summary>
    public void ShowOverview(Model model, OutlineTotals totals)
    {
        var column = new StackPanel { Spacing = 14 };
        column.Children.Add(Heading(model.ProjectName == "" ? "Overview" : model.ProjectName));
        column.Children.Add(Muted(Summary(totals)));
        if (model.ProjectAbout != "") column.Children.Add(new MarkdownView(model.ProjectAbout, 14.5));
        if (model.ProjectAbout == "") column.Children.Add(Muted("Click a shape."));
        Show(column, "overview");
    }

    /// <summary>The form for the system's name and what it is, in the Overview in edit mode. Showing it again updates its fields in place, except one being typed in.</summary>
    public void ShowProjectEditor(Model model, OutlineTotals totals, EditRun run)
    {
        if (_projectEditor is { } editor && _shown == "edit-overview")
        {
            editor.Update(model, totals);
            return;
        }
        var fresh = new ProjectEditor(this, run);
        fresh.Update(model, totals);
        Show(fresh, "edit-overview");
        _projectEditor = fresh;
    }

    internal Control Heading(string text) => new SelectableTextBlock { Text = text, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 32, 0) };

    /// <summary>A heading with a round icon before it, for a panel that is about no box in particular (add, a new flow).</summary>
    internal Control IconHeading(string icon, string text)
    {
        var badge = new Border { Child = Icons.Make(icon, "dirnicon", 14), VerticalAlignment = VerticalAlignment.Center };
        badge.Classes.Add("badge");
        badge.Child!.HorizontalAlignment = HorizontalAlignment.Center;
        badge.Child.VerticalAlignment = VerticalAlignment.Center;
        var title = Heading(text);
        title.VerticalAlignment = VerticalAlignment.Center;
        var row = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 10, Children = { badge, title } };
        Grid.SetColumn(title, 1);
        return row;
    }

    internal Control Muted(string text, double size = 14) => new SelectableTextBlock { Text = text, FontSize = size, Foreground = Resource("MutedBrush"), TextWrapping = TextWrapping.Wrap };

    private static string KindOf(string? type) => Names.ObjectTypes.Contains(type ?? "") ? type! : "system";

    /// <summary>The colour of an object type (or of an outside service), for the rule under a title.</summary>
    private IBrush KindBrush(string kind) => Resource($"{char.ToUpperInvariant(kind[0])}{kind[1..]}Brush");

    /// <summary>What is wrong with a box or a line, in the warning colours with an alert icon; nothing at all when all is well.</summary>
    internal Control Problems(IEnumerable<string> messages)
    {
        var list = messages.ToList();
        if (list.Count == 0) return new Panel();
        var items = new StackPanel { Spacing = 3 };
        foreach (var m in list) items.Children.Add(new SelectableTextBlock { Text = m, Foreground = Resource("WarnFgBrush"), TextWrapping = TextWrapping.Wrap });
        var icon = Icons.Make(Icons.Alert, "warnicon", 16);
        icon.VerticalAlignment = VerticalAlignment.Top;
        icon.Margin = new Thickness(0, 1, 0, 0);
        var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 10, Children = { icon, items } };
        Grid.SetColumn(items, 1);
        var callout = new Border { Child = grid };
        callout.Classes.Add("callout");
        return callout;
    }

    internal Button Link(string text, Action click, bool mono = false)
    {
        var button = new Button { Content = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, FontFamily = mono ? Fonts.Mono : FontFamily.Default, FontSize = mono ? 13 : 14 } };
        button.Classes.Add("link");
        button.Click += (_, _) => click();
        return button;
    }

    internal static string Describe(Model model, Connection c) => $"{Views.NameOf(model, c.From ?? "")} → {Views.NameOf(model, c.To ?? "")}";

    /// <summary>The title of a box's panel: its tile and name, its type, tech, whether it is outside and what is wrong with it as small words under the name, and a rule in the type's colour.</summary>
    internal Control Header(Model model, string id, FlowyObject o, int problems)
    {
        var external = Model.IsExternal(o);
        var chips = new List<Control> { Chrome.Chip(string.IsNullOrEmpty(o.Type) ? "shape" : o.Type, Icons.ForType(o.Type), KindOf(o.Type)) };
        if (!string.IsNullOrEmpty(o.Tech)) chips.Add(Chrome.Chip(o.Tech, Icons.Code));
        if (external) chips.Add(Chrome.Chip("external", Icons.Cloud, "external"));
        if (problems > 0) chips.Add(Chrome.Chip(problems == 1 ? "1 problem" : $"{problems} problems", Icons.Alert, "warn"));
        var name = new SelectableTextBlock { Text = string.IsNullOrEmpty(o.Name) ? id : o.Name, FontSize = 22, FontWeight = FontWeight.SemiBold, LetterSpacing = -0.2, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 26, 0) };
        var text = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { name, Chrome.Chips(chips.ToArray()) } };
        var tile = Chrome.ObjectTile(model, o, 48);
        tile.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 14, Children = { tile, text } };
        Grid.SetColumn(text, 1);
        // The rule under the header is in the shape's own colour when it names one, else its type's.
        var rule = Look.IsColor(o.Color) && Look.ColorPair(o.Color) is { } pair ? ThemeBrushes.For(pair.Light, pair.Dark) : KindBrush(external ? "external" : KindOf(o.Type));
        return new StackPanel { Spacing = 18, Children = { grid, Chrome.Rule(rule) } };
    }

    /// <summary>The state of the shape at the stop on show: the word State, its glyph and its name. The glyph's colour is the state's own.</summary>
    private Control StateLine(StateMark state)
    {
        var label = new TextBlock { Text = "State", VerticalAlignment = VerticalAlignment.Center };
        label.Classes.Add("muted");
        var name = new TextBlock { Text = StateKey.Word(state), VerticalAlignment = VerticalAlignment.Center };
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { label, new StateGlyph(state), name } };
    }

    /// <summary>A box: its header, any problems, its description, the files it lives in, and every line out and in.</summary>
    public void ShowObject(Model model, string id, IReadOnlyList<Problem> problems, string? codeBase, LinkContext links, Action<string> pick, Action<string?> hover, StateMark? state = null)
    {
        if (model.GetObject(id) is not { } o)
        {
            Clear();
            return;
        }
        // Every step of a flow refreshes the reader, and the panel is the same box on the same model: drawing its Markdown, tables and code again for nothing
        // would also take a selection in the text away. It is drawn again when anything it is drawn from changes (the colours are the theme's).
        var app = links.CustomApp();
        var key = $"object:{id}";
        if (_shown == key && _objectFor is { } was && ReferenceEquals(was.Model, model) && ReferenceEquals(was.Problems, problems) && was.CodeBase == codeBase && was.Root == links.RepoRoot && was.App == app && Equals(was.State, state) && was.Theme == ActualThemeVariant) return;
        var mine = Navigation.ProblemsOf(model, problems, id);
        var column = new StackPanel { Spacing = 14 };
        column.Children.Add(Header(model, id, o, mine.Count));
        if (state is not null) column.Children.Add(StateLine(state));
        if (mine.Count > 0) column.Children.Add(Problems(mine.Select(p => p.Message)));
        column.Children.Add(Chrome.CollapsibleSection(Icons.Text, "Description",
            string.IsNullOrEmpty(o.Description) ? Muted("No description yet.") : new MarkdownView(o.Description, 14.5)));
        if (DataView.Build(id, o, Resource, _openEntries) is { } data) column.Children.Add(data);
        if (CodeView.Build(o, Resource) is { } snippets) column.Children.Add(snippets);

        var boxLinks = Links.Of(o);
        if (boxLinks.Count > 0) column.Children.Add(Chrome.CollapsibleSection(Icons.Link, "Links", LinkList(boxLinks, links), boxLinks.Count));

        column.Children.Add(LinesOf(model, id, pick, hover));
        if (SourceList.Of(o.Code, bare: true) is { } source)
            column.Children.Add(Chrome.CollapsibleSection(Icons.Folder, SourceList.Words.Title, source, CodeRefs.Of(o.Code).Count, expanded: false));
        Show(column, key);
        _objectFor = (model, id, problems, codeBase, links.RepoRoot, app, state, ActualThemeVariant);
    }

    /// <summary>
    /// A row each. A web address opens in the browser; a path in the repo opens on this computer as <see cref="LinkOpening"/> decides, judged again
    /// at the click; one that points at nothing it may open is plain text (a missing path is already a problem in the list). A file also has a small
    /// button that shows it in its folder and runs nothing.
    /// </summary>
    private Control LinkList(IReadOnlyList<BoxLink> links, LinkContext context)
    {
        var list = new StackPanel { Spacing = 0 };
        foreach (var link in links)
        {
            var web = Checks.IsWebAddress(link.Url);
            var now = LinkOpening.Decide(link.Url, context.RepoRoot, context.CustomApp());
            var text = string.IsNullOrEmpty(link.Title) ? link.Url : link.Title;
            // A web address is a link; a path in the repo is its title as text, with buttons that open it, as a path under Source has.
            Control label = now.Kind == LinkKind.Refused
                ? new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Foreground = Resource("MutedBrush") }
                : web ? Link(text, () => _ = context.Run(LinkOpening.Decide(link.Url, context.RepoRoot, context.CustomApp())))
                : new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
            var body = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Children = { label } };
            if (!web && !string.IsNullOrEmpty(link.Title))
                body.Children.Add(new SelectableTextBlock { Text = link.Url, FontFamily = Fonts.Mono, FontSize = 12, Foreground = Resource("MutedBrush"), TextWrapping = TextWrapping.Wrap });
            var icon = Icons.Make(web ? Icons.Link : link.Url.EndsWith('/') ? Icons.Folder : Icons.File, "rowicon", 16);
            icon.VerticalAlignment = VerticalAlignment.Center;
            var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 10, Children = { icon, body } };
            Grid.SetColumn(body, 1);
            if (!web && now.Kind != LinkKind.Refused)
            {
                var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                var open = new Button();
                open.Classes.Add("tool");
                open.Classes.Add("open");
                Chrome.Fill(open, Icons.FileCode, "Open");
                open.Click += (_, _) => _ = context.Run(LinkOpening.Decide(link.Url, context.RepoRoot, context.CustomApp()));
                buttons.Children.Add(open);
                if (now.Kind is LinkKind.DefaultApp or LinkKind.CustomApp)
                {
                    var show = new Button { Content = Icons.Make(Icons.Folder, "rowicon", 14), VerticalAlignment = VerticalAlignment.Center };
                    show.Classes.Add("tool");
                    Avalonia.Automation.AutomationProperties.SetName(show, SourceList.Words.ShowInFolder);
                    ToolTip.SetTip(show, SourceList.Words.ShowInFolder);
                    show.Click += (_, _) =>
                    {
                        if (LinkOpening.Locate(context.RepoRoot, link.Url) is { } real) _ = context.Run(new LinkAction(LinkKind.ShowInFolder, real));
                    };
                    buttons.Children.Add(show);
                }
                // GitHub or GitLab, as a code path has it (the editor button is the code path's own: a document opens in its app).
                if (SourceList.RemoteButton(new CodeRef(link.Url, null), GetValue(SourceList.OpenerProperty)) is { } remote) buttons.Children.Add(remote);
                Grid.SetColumn(buttons, 2);
                grid.Children.Add(buttons);
            }
            var row = new Border { Child = grid };
            row.Classes.Add("row");
            list.Children.Add(row);
        }
        return list;
    }

    /// <summary>Every line out and in of a box, as cards: the other box's name opens its panel, and pointing at a card lights its line.</summary>
    internal Control LinesOf(Model model, string id, Action<string> pick, Action<string?> hover)
    {
        var column = new StackPanel { Spacing = 14 };
        var (outgoing, incoming) = Navigation.LinesOf(model, id);
        var carried = new HashSet<string>(); // a line that runs both ways has two rows, out and in: what only steps send goes under the first
        var drawn = StrandsOf(model, Views.ParentOf(model, id));
        if (outgoing.Count > 0) column.Children.Add(Lines(model, "Out", Icons.ArrowRight, outgoing, pick, hover, carried, drawn));
        if (incoming.Count > 0) column.Children.Add(Lines(model, "In", Icons.ArrowLeft, incoming, pick, hover, carried, drawn));
        return column;
    }

    /// <summary>
    /// The id of the line each connection is drawn as, where a project draws a line for each connection: pointing at a connection lights its own line, not the whole pair. Null where a pair is one line.
    /// Connections are told apart by reference, as two equal ones are still two lines.
    /// </summary>
    internal static Dictionary<Connection, string>? StrandsOf(Model model, string view)
    {
        if (model.Pairs != "separate" || Views.Compute(model, view).Strands is not { } strands) return null;
        var drawn = new Dictionary<Connection, string>(ReferenceEqualityComparer.Instance);
        foreach (var s in strands)
            foreach (var i in s.Connections) drawn[model.Connections[i]] = s.Id;
        return drawn;
    }

    private Control Lines(Model model, string title, string arrow, List<BoxLine> lines, Action<string> pick, Action<string?> hover, HashSet<string> carried, Dictionary<Connection, string>? drawn)
    {
        var rows = new StackPanel { Spacing = 2 };
        foreach (var line in lines) rows.Children.Add(Row(model, line, arrow, pick, hover, carried, drawn));
        return Chrome.CollapsibleSection(arrow, title, rows, lines.Count);
    }

    private Control Row(Model model, BoxLine line, string arrow, Action<string> pick, Action<string?> hover, HashSet<string> carried, Dictionary<Connection, string>? drawn)
    {
        var pair = SceneBuilder.LineId(line.From, line.To);
        var lineId = line.Connections.Count == 1 && drawn is not null && drawn.TryGetValue(line.Connections[0], out var own) ? own : pair;
        var other = model.GetObject(line.Other);
        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 8,
            Children = { Chrome.ObjectTile(model, other, 22), Link(Views.NameOf(model, line.Other), () => pick(line.Other)) },
        };
        var body = new StackPanel { Spacing = 4, Children = { head } };
        var view = Views.ParentOf(model, line.Other == line.From ? line.To : line.From);
        if (line.Connections.Count == 1)
        {
            var c = line.Connections[0];
            body.Children.Add(string.IsNullOrEmpty(c.Label) ? new TextBlock { Text = "no label", FontStyle = FontStyle.Italic, FontSize = 13, Foreground = Resource("MutedBrush") } : new SelectableTextBlock { Text = c.Label, TextWrapping = TextWrapping.Wrap });
            if (c.From != line.From || c.To != line.To) body.Children.Add(Muted(Describe(model, c), 12));
            foreach (var payload in Carried(model, view, c, line)) body.Children.Add(payload);
        }
        else body.Children.Add(Disclosure($"{line.Connections.Count} connections", model, line.Connections, c => Carried(model, view, c, line), hover, c => drawn is not null && drawn.TryGetValue(c, out var one) ? one : pair));
        // What only flow steps send along the line, once for the line, each saying where it comes from.
        if (carried.Add(Views.LineKey(line.From, line.To)) && PayloadView.Rows(model, [.. Payloads.OnLine(model, view, line.From, line.To).Where(c => !c.Own)], false, Resource) is { } sent)
            body.Children.Add(sent);
        var direction = new Border { Child = Icons.Make(arrow, "dirnicon", 14), VerticalAlignment = VerticalAlignment.Top };
        direction.Classes.Add("dirn");
        direction.Child!.HorizontalAlignment = HorizontalAlignment.Center;
        direction.Child.VerticalAlignment = VerticalAlignment.Center;
        var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], ColumnSpacing = 10, Children = { direction, body } };
        Grid.SetColumn(body, 1);
        var row = new Border { Child = grid };
        row.Classes.Add("row");
        row.Classes.Add("lines");
        row.PointerEntered += (_, _) => hover(lineId);
        row.PointerExited += (_, _) => hover(null);
        return row;
    }

    /// <summary>What a connection carries, a row each, the way each goes being the way the connection runs on this line.</summary>
    private List<Control> Carried(Model model, string view, Connection c, BoxLine line)
    {
        var back = Views.PlaceEnds(model, view, c.From, c.To) is not { } ends || ends.From != line.From;
        return [.. Payloads.OfConnection(model, c).Select(p => PayloadView.Row(p, back, false, Resource))];
    }

    /// <summary>"N connections", opening to list each with its label, the boxes inside it that it joins and what it carries.</summary>
    private Control Disclosure(string title, Model model, IReadOnlyList<Connection> connections, Func<Connection, List<Control>>? carried = null, Action<string?>? hover = null, Func<Connection, string>? lineOf = null)
    {
        var items = new StackPanel { Spacing = 8, Margin = new Thickness(0, 6, 0, 0), IsVisible = false };
        var header = new Button { Content = $"▸ {title}" };
        header.Classes.Add("disclosure");
        header.Click += (_, _) =>
        {
            // Built on the first open: a box that holds others can stand for hundreds of connections, and every row is controls to style.
            if (items.Children.Count == 0)
                foreach (var c in connections)
                {
                    var item = new StackPanel { Spacing = 0 };
                    item.Children.Add(string.IsNullOrEmpty(c.Label) ? new TextBlock { Text = "no label", FontStyle = FontStyle.Italic, FontSize = 13, Foreground = Resource("MutedBrush") } : new TextBlock { Text = c.Label, TextWrapping = TextWrapping.Wrap });
                    item.Children.Add(Muted(Describe(model, c), 12));
                    foreach (var payload in carried?.Invoke(c) ?? []) item.Children.Add(payload);
                    if (hover is not null && lineOf is not null)
                    {
                        // Pointing at one of the connections lights its own line (the pair's, where the pair is one line).
                        var line = lineOf(c);
                        item.Background = Brushes.Transparent;
                        item.PointerEntered += (_, _) => hover(line);
                        item.PointerExited += (_, _) => hover(null);
                    }
                    items.Children.Add(item);
                }
            items.IsVisible = !items.IsVisible;
            header.Content = $"{(items.IsVisible ? "▾" : "▸")} {title}";
        };
        return new StackPanel { Children = { header, items } };
    }

    /// <summary>
    /// The two ends of a line at the top of its panel: a tile and a name each, with an arrow between (one each way when <paramref name="both"/>). A line drawn with a kind's look
    /// (<paramref name="look"/>, see <see cref="LookOfLines"/>) has that drawing between them instead, as it is on the canvas.
    /// </summary>
    internal Control LineHeader(Model model, string from, string to, bool both = false, LineLook? look = null)
    {
        Control End(string id)
        {
            var o = model.GetObject(id);
            var name = new TextBlock { Text = Views.NameOf(model, id), FontWeight = FontWeight.SemiBold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
            var tile = Chrome.ObjectTile(model, o, 40);
            tile.HorizontalAlignment = HorizontalAlignment.Center;
            return new StackPanel { Spacing = 8, Children = { tile, name } };
        }
        var left = End(from);
        var right = End(to);
        Control arrow = look is null ? Icons.Make(both ? Icons.ArrowsLeftRight : Icons.ArrowRight, "rowicon", 22) : new LookSwatch(look, 56, 22, both);
        arrow.VerticalAlignment = VerticalAlignment.Top;
        arrow.Margin = new Thickness(8, 9, 8, 0);
        var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], Children = { left, arrow, right } };
        Grid.SetColumn(arrow, 1);
        Grid.SetColumn(right, 2);
        return new StackPanel { Spacing = 18, Children = { grid, Chrome.Rule(Resource("AccentBrush")) } };
    }

    /// <summary>
    /// A line in the view: its two ends, and the connections it stands for, each with its label and problems. A view draws one line between two
    /// shapes, so when connections run both ways they are listed under one heading per way.
    /// </summary>
    public void ShowLine(Model model, string view, string from, string to, IReadOnlyList<Problem> problems, string? strand = null, Action<string?>? hover = null, Action? visualize = null)
    {
        var lines = Navigation.ConnectionsOf(model, view, from, to);
        if (lines.Count == 0)
        {
            Clear();
            return;
        }
        // The same line on the same model is left as it is, like a box (see ShowObject): made again, its code would scroll back to the start
        // and a drag of the bar under it would be dropped.
        var key = $"line:{from}>{to}|{strand}";
        if (_shown == key && _lineFor is { } was && ReferenceEquals(was.Model, model) && was.View == view && ReferenceEquals(was.Problems, problems) && was.Theme == ActualThemeVariant) return;
        var ways = Ways(model, from, to, lines);
        // Where a project draws a line for each connection, each connection is a line of its own: the id of the one each card is, to light it on the canvas and to show which one was picked.
        var drawn = StrandsOf(model, view);
        var kinded = drawn is not null || lines.Any(l => Kinds.KindOf(l.Connection) is not null); // only then does each card say what its own kind is
        var column = new StackPanel { Spacing = 14 };
        column.Children.Add(LineHeader(model, ways.From, ways.To, ways.Both, LookOfLines(lines, ways.Both)));
        if (visualize is not null)
        {
            var btn = new Button { HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center };
            Chrome.Fill(btn, Icons.Route, "Visualize communication");
            btn.Click += (_, _) => visualize();
            column.Children.Add(btn);
        }
        foreach (var way in ways.Groups)
        {
            column.Children.Add(way.Heading);
            foreach (var (index, c, _) in way.Lines)
            {
                var section = new StackPanel { Spacing = 6 };
                if (kinded) section.Children.Add(KindRow(c));
                section.Children.Add(string.IsNullOrEmpty(c.Label) ? new TextBlock { Text = "No label", FontStyle = FontStyle.Italic, Foreground = Resource("MutedBrush") } : new SelectableTextBlock { Text = c.Label, FontSize = 15, TextWrapping = TextWrapping.Wrap });
                if (c.From != way.From || c.To != way.To) section.Children.Add(Muted(Describe(model, c), 12));
                if (SourceList.Of(c.Code) is { } source) section.Children.Add(source);
                var mine = problems.Where(p => p.Connection == index).Select(p => p.Message).ToList();
                if (mine.Count > 0) section.Children.Add(Problems(mine));
                var card = Chrome.Card(section);
                MarkLine(card, drawn is not null && drawn.TryGetValue(c, out var id) ? id : null, strand, hover);
                column.Children.Add(card);
            }
        }
        var carries = Payloads.OnLine(model, view, ways.From, ways.To);
        if (PayloadView.Rows(model, carries, true, Resource) is { } rows)
        {
            column.Children.Add(Chrome.Section(Icons.Code, "Payloads", carries.Count));
            column.Children.Add(rows);
        }
        Show(column, key);
        _lineFor = (model, view, problems, ActualThemeVariant);
    }

    /// <summary>
    /// A card of a connection that is a line of its own: the card of the line picked on the canvas is ringed in the accent colour, and pointing at a card lights its line.
    /// <paramref name="id"/> is the id of the card's line, null where the pair is one line.
    /// </summary>
    internal static void MarkLine(Border card, string? id, string? picked, Action<string?>? hover)
    {
        if (id is null) return;
        if (id == picked)
        {
            card.Classes.Add("current");
            Avalonia.Automation.AutomationProperties.SetItemStatus(card, "Picked");
        }
        card.Background = Brushes.Transparent;
        if (hover is null) return;
        card.PointerEntered += (_, _) => hover(id);
        card.PointerExited += (_, _) => hover(null);
    }

    /// <summary>The kind of a connection beside its drawing, muted: how a card says what its own connection is when the line's connections have kinds. A connection with none is the plain line.</summary>
    internal static Control KindRow(Connection c)
    {
        var name = new TextBlock { Text = Kinds.KindOf(c) is { } kind ? Kinds.NameOf(kind) : Kinds.PlainName, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        name.Classes.Add("muted");
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { new LookSwatch(Kinds.LookOf(c), 44, 16), name } };
        row.Classes.Add("kindrow");
        return row;
    }

    /// <summary>How the line is drawn for these connections: a shared look shows, a mixed one is the plain line (null), see <see cref="Kinds.MergedLook"/>.</summary>
    internal static LineLook? LookOfLines(IEnumerable<(int Index, Connection Connection, bool Back)> lines, bool both) =>
        Kinds.MergedLook([.. lines.Select(l => Kinds.LookOf(l.Connection))], both);

    /// <summary>One way a line's connections run: its heading, its ends, and the connections that run that way.</summary>
    internal sealed record Way(Control Heading, string From, string To, List<(int Index, Connection Connection, bool Back)> Lines);

    /// <summary>
    /// How a line's panel groups its connections: one group under "Connection" or "Connections" when they all run one way, else a group per way
    /// headed by the two names. A line whose connections all run against the way it was given reads the way they run (the same as LinePanel in
    /// ui/src/Panel.tsx).
    /// </summary>
    internal static (string From, string To, bool Both, List<Way> Groups) Ways(Model model, string from, string to, List<(int Index, Connection Connection, bool Back)> lines)
    {
        var ahead = lines.Where(l => !l.Back).ToList();
        var back = lines.Where(l => l.Back).ToList();
        if (ahead.Count > 0 && back.Count > 0)
            return (from, to, true, [
                new Way(Chrome.Section(Icons.ArrowRight, $"{Views.NameOf(model, from)} → {Views.NameOf(model, to)}", ahead.Count), from, to, ahead),
                new Way(Chrome.Section(Icons.ArrowLeft, $"{Views.NameOf(model, to)} → {Views.NameOf(model, from)}", back.Count), to, from, back),
            ]);
        var (a, b) = ahead.Count == 0 ? (to, from) : (from, to);
        return (a, b, false, [new Way(Chrome.Section(Icons.Route, lines.Count == 1 ? "Connection" : "Connections", lines.Count), a, b, lines)]);
    }

    // ---- edit mode ---------------------------------------------------------------------------------------------

    /// <summary>What is waiting on a delete (see <see cref="UsedByPanel"/>). Showing the same one again keeps its choices and gives it the folder as it is now.</summary>
    public void ShowUsedBy(UsedByPanel panel, Model model)
    {
        if (_usedBy is { } open && ReferenceEquals(open, panel) && _shown == "usedby")
        {
            open.Update(model);
            return;
        }
        Show(panel, "usedby");
        _usedBy = panel;
    }

    /// <summary>The form for a box. Showing the same box again updates its fields in place, except one being typed in.</summary>
    public void ShowObjectEditor(Model model, string id, IReadOnlyList<Problem> problems, EditRun run, Action<string> pick, Action<string?> hover, Action<IReadOnlyList<Target>, Action?> askDelete)
    {
        if (model.GetObject(id) is null)
        {
            Clear();
            return;
        }
        if (_objectEditor is { } editor && editor.Id == id && _shown == $"edit-object:{id}")
        {
            editor.Update(model, problems);
            return;
        }
        var fresh = new ObjectEditor(this, id, run, pick, hover, askDelete);
        fresh.Update(model, problems);
        Show(fresh, $"edit-object:{id}");
        _objectEditor = fresh;
    }

    /// <summary>The forms for the connections one line stands for: a label each, and delete.</summary>
    public void ShowLineEditor(Model model, string view, string from, string to, IReadOnlyList<Problem> problems, EditRun run, Action closed, Action<IReadOnlyList<Target>, Action?> askDelete, string? strand = null, Action<string?>? hover = null)
    {
        if (Navigation.ConnectionsOf(model, view, from, to).Count == 0)
        {
            Clear();
            return;
        }
        var key = $"edit-line:{from}>{to}";
        if (_lineEditor is { } editor && _shown == key)
        {
            editor.Update(model, view, problems, strand);
            return;
        }
        var fresh = new LineEditor(this, from, to, run, closed, askDelete, hover);
        fresh.Update(model, view, problems, strand);
        Show(fresh, key);
        _lineEditor = fresh;
    }

    /// <summary>A new box in the view, with only the types that fit there.</summary>
    public void ShowAdd(Model model, string view, EditRun run, Action<string> added)
    {
        var form = new AddForm(this, model, view, run, added);
        Show(form, $"add:{view}");
        _addForm = form;
    }

    /// <summary>The panel for a flow being recorded or edited. The same flow shown again updates in place.</summary>
    public void ShowRecorder(Model model, string view, Recording rec, EditRun run, Action<Recording> change, Func<string, string> makeId, Action closed, Action<string> openFlow)
    {
        var key = rec.Id == "" ? "flow:new" : $"flow:{rec.Id}";
        if (_recorder is { } existing && _shown == key)
        {
            existing.Update(model, view, rec);
            return;
        }
        var fresh = new Recorder(this, run, change, makeId, closed, openFlow);
        fresh.Update(model, view, rec);
        Show(fresh, key);
        _recorder = fresh;
    }

    private void Open(string address)
    {
        if (TopLevel.GetTopLevel(this) is { } top) _ = top.Launcher.LaunchUriAsync(new Uri(address));
    }
}

/// <summary>
/// What the Links section needs to decide and carry out a click: the folder that holds <c>flowy/</c>, the app the person chose (read at
/// the click, so a change applies at once), and what to do with the decision.
/// </summary>
internal sealed record LinkContext(string RepoRoot, Func<string?> CustomApp, Func<LinkAction, Task> Run);
