using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Flowy.App.Canvas;
using Flowy.Core;

namespace Flowy.App;

/// <summary>
/// What a reader opens code paths with: the folder that holds flowy/ on disk, the repository's page for it (GitHub or GitLab), the editor picked
/// under File › Open Code In, and how a link is started. <see cref="Changed"/> tells the paths on show to draw their buttons again.
/// </summary>
internal sealed class SourceOpener(Func<string?> root, Func<string?> codeBase, Func<EditorApp?> editor, Func<LinkAction, Task> run)
{
    public string? Root => root();

    public string? CodeBase => codeBase();

    public EditorApp? Editor => editor();

    public event Action? Changed;

    public void Refresh() => Changed?.Invoke();

    public Task Run(LinkAction action) => run(action);

    /// <summary>The repository's page for a path, at its line (#L42 on both hosts), or null when the repo is on neither or the address isn't safe to open.</summary>
    public string? PageOf(CodeRef at) =>
        CodeBase is { } baseUrl && baseUrl + CodeLinks.EncodePath(at.Path) + (at.Line is { } n ? $"#L{n}" : "") is var page && WebAddress.IsSafe(page) ? page : null;

    /// <summary>The host's name, as its button says it: GitLab for gitlab.com, else GitHub.</summary>
    public string? RemoteName => CodeBase is null ? null : CodeBase.StartsWith("https://gitlab.com/", StringComparison.Ordinal) ? "GitLab" : "GitHub";

    /// <summary>
    /// What the editor button does with a path: open the file in the editor, the project with it, at its line; show a folder in the file explorer; or,
    /// with no editor on this computer, show the file in its folder. Null for a path that is not inside the repo on disk (the checks report one that is missing).
    /// </summary>
    public LinkAction? EditAction(CodeRef at)
    {
        if (Root is not { } repo || LinkOpening.Locate(repo, at.Path) is not { } real) return null;
        if (Directory.Exists(real)) return new LinkAction(LinkKind.Folder, real);
        if (Editor is not { } app) return new LinkAction(LinkKind.ShowInFolder, real);
        return new LinkAction(LinkKind.Editor, real, app.Program) { Arguments = Editors.Arguments(app, Path.GetFullPath(repo), real, at.Line) };
    }
}

/// <summary>
/// The paths a <c>code</c> list holds, each as text with a button for each place it opens: the editor picked under File › Open Code In (the project with
/// the file focused, at its line), and GitHub or GitLab. A folder, or a file on a computer with no editor, has Show in folder instead. The reader it sits
/// in hands it its <see cref="SourceOpener"/> through <see cref="OpenerProperty"/>, so a panel builds one without knowing where it will be shown.
/// The browser draws the same (ui/src/Source.tsx).
/// </summary>
internal sealed class SourceList : StackPanel
{
    /// <summary>The words on the list, its buttons and its edit field, as the browser has them.</summary>
    internal static class Words
    {
        public const string Title = "Source";
        public const string ShowInFolder = "Show in folder";
        public const string Field = "Files and folders (one per line)";
        public const string Example = "src/api/orders.ts:42";
    }

    public static readonly AttachedProperty<SourceOpener?> OpenerProperty = AvaloniaProperty.RegisterAttached<SourceList, Control, SourceOpener?>("Opener", inherits: true);

    public static void SetOpener(Control control, SourceOpener? opener) => control.SetValue(OpenerProperty, opener);

    /// <summary>A <c>code</c> list as its edit field shows it: one entry a line, the text ones only (the checks report the rest).</summary>
    public static string FieldText(object? code) => code is List<object?> list ? string.Join('\n', list.OfType<string>()) : "";

    /// <summary>The edit field of a <c>code</c> list: one path a line, <c>path:line</c> for a line of a file. A blank line is no path, and an empty field takes the list off.</summary>
    public static FieldBox Field(object? code, Func<IReadOnlyList<string>, Task<bool>> save) =>
        new(Words.Field, FieldText(code), true, v => save([.. v.Split('\n').Select(l => l.Trim()).Where(l => l != "")]), Words.Example);

    private readonly List<CodeRef> _paths;
    private readonly bool _compact;
    private readonly StackPanel _rows = new() { Spacing = 0 };
    private SourceOpener? _opener;

    private SourceList(List<CodeRef> paths, string title, bool bare, bool collapsible, bool expanded, Action<bool>? onToggle, bool compact)
    {
        _paths = paths;
        _compact = compact;
        Spacing = collapsible ? 4 : compact ? 2 : 6;
        if (collapsible)
        {
            var chevron = Icons.Make(expanded ? Icons.ChevronDown : Icons.ChevronRight, "sectionicon", 13);
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            row.Children.Add(chevron);
            row.Children.Add(Icons.Make(Icons.Folder, "sectionicon", 14));
            row.Children.Add(new TextBlock { Text = title.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeight.SemiBold, LetterSpacing = 1, VerticalAlignment = VerticalAlignment.Center, Classes = { "muted" } });
            row.Children.Add(new Border { Classes = { "count" }, Child = new TextBlock { Text = paths.Count.ToString(), FontSize = 11, VerticalAlignment = VerticalAlignment.Center } });
            var hairline = new Border { Classes = { "hairline" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0) };
            var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], Children = { row, hairline } };
            Grid.SetColumn(hairline, 1);
            var toggle = new Button
            {
                Content = grid,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(0, 4),
            };
            toggle.Classes.Add("sourcehead");
            AutomationProperties.SetName(toggle, title);
            AutomationProperties.SetItemStatus(toggle, expanded ? "Expanded" : "Collapsed");
            toggle.Click += (_, _) => onToggle?.Invoke(!expanded);
            Children.Add(toggle);
            if (expanded)
            {
                if (compact)
                {
                    Children.Add(_rows);
                }
                else
                {
                    var scroll = new ScrollViewer
                    {
                        Content = _rows,
                        MinHeight = 72,
                        MaxHeight = 140,
                        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled,
                    };
                    Children.Add(scroll);
                }
            }
        }
        else
        {
            if (!bare) Children.Add(Chrome.Section(Icons.Folder, title, paths.Count));
            Children.Add(_rows);
        }
        AutomationProperties.SetName(this, title);
        Build();
    }

    /// <summary>The list for a <c>code</c> list as the file held it, or null when it holds no path. <paramref name="bare"/> leaves the heading out (under a step, which already says what it is).</summary>
    public static Control? Of(object? code, string title = Words.Title, bool bare = false, bool compact = false) =>
        CodeRefs.Of(code) is { Count: > 0 } paths ? new SourceList(paths, title, bare, false, true, null, compact) : null;

    /// <summary>A collapsible source list (for Flow source in the player): with compact rows in the player's right column or a scrollable list when standalone.</summary>
    public static Control? Collapsible(object? code, string title, bool expanded, Action<bool> onToggle, bool compact = false) =>
        CodeRefs.Of(code) is { Count: > 0 } paths ? new SourceList(paths, title, false, true, expanded, onToggle, compact) : null;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _opener = GetValue(OpenerProperty);
        if (_opener is not null) _opener.Changed += Build;
        Build();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        if (_opener is not null) _opener.Changed -= Build;
        _opener = null;
        base.OnDetachedFromVisualTree(e);
    }

    private void Build()
    {
        _rows.Children.Clear();
        foreach (var at in _paths) _rows.Children.Add(Row(at, _opener, _compact));
    }

    /// <summary>The file or folder's own name (with line number if any), for compact rows that show the full path on hover.</summary>
    internal static string ShortName(CodeRef at)
    {
        var folder = at.Path.EndsWith('/');
        var trimmed = folder ? at.Path[..^1] : at.Path;
        var slash = trimmed.LastIndexOf('/');
        var name = slash >= 0 ? trimmed[(slash + 1)..] : trimmed;
        var label = folder ? name + "/" : name;
        return at.Line is { } n ? $"{label}:{n}" : label;
    }

    /// <summary>One path: an icon, the path as text to read and select, then its buttons. In compact mode, shows the file name with full path on hover and icon-only buttons.</summary>
    internal static Control Row(CodeRef at, SourceOpener? opener, bool compact = false)
    {
        var icon = Icons.Make(at.Path.EndsWith('/') ? Icons.Folder : Icons.File, "rowicon", compact ? 14 : 16);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var full = at.ToString();
        var text = new SelectableTextBlock
        {
            Text = compact ? ShortName(at) : full,
            FontFamily = Fonts.Mono,
            FontSize = compact ? 12 : 13,
            TextWrapping = compact ? TextWrapping.NoWrap : TextWrapping.Wrap,
            TextTrimming = compact ? TextTrimming.CharacterEllipsis : TextTrimming.None,
            VerticalAlignment = VerticalAlignment.Center,
        };
        if (compact) ToolTip.SetTip(text, full);
        var buttons = Buttons(at, opener, compact);
        var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = compact ? 6 : 10, Children = { icon, text, buttons } };
        Grid.SetColumn(text, 1);
        Grid.SetColumn(buttons, 2);
        var row = new Border { Child = grid };
        row.Classes.Add("row");
        if (compact) row.Classes.Add("compact");
        return row;
    }

    /// <summary>The buttons that open one path: the editor (or Show in folder), then GitHub or GitLab. None until the reader's opener is known.</summary>
    internal static StackPanel Buttons(CodeRef at, SourceOpener? opener, bool compact = false)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = compact ? 2 : 4, VerticalAlignment = VerticalAlignment.Center };
        if (opener is null) return buttons;
        if (opener.EditAction(at) is { } edit)
        {
            var name = edit.Kind == LinkKind.Editor ? opener.Editor!.Name : Words.ShowInFolder;
            var tip = edit.Kind == LinkKind.Editor ? $"Open in {name}" : Words.ShowInFolder;
            buttons.Children.Add(Button(edit.Kind == LinkKind.Editor ? Icons.FileCode : Icons.Folder, name, tip, () => opener.Run(edit), compact));
        }
        if (RemoteButton(at, opener, compact) is { } remote) buttons.Children.Add(remote);
        return buttons;
    }

    /// <summary>The GitHub or GitLab button for a path, or null when the repo is on neither.</summary>
    internal static Button? RemoteButton(CodeRef at, SourceOpener? opener, bool compact = false) =>
        opener?.PageOf(at) is { } page && opener.RemoteName is { } host
            ? Button(host == "GitLab" ? Icons.GitLab : Icons.GitHub, host, host, () => opener.Run(new LinkAction(LinkKind.Web, page)), compact)
            : null;

    private static Button Button(string icon, string text, string? tip, Func<Task> click, bool compact = false)
    {
        var button = new Button();
        button.Classes.Add("tool");
        button.Classes.Add("open");
        if (compact) button.Classes.Add("compact");
        Chrome.Fill(button, icon, compact ? null : text, text);
        if (tip is not null) ToolTip.SetTip(button, tip);
        button.Click += async (_, _) => await click();
        return button;
    }
}
