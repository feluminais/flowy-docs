using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.VisualTree;
using Flowy.App.Canvas;
using Flowy.Core;

namespace Flowy.App;

/// <summary>A field over the canvas that finds a box anywhere in the model by name. ↑ and ↓ move, Enter picks, Esc empties the field, then closes it; a press outside closes it too.</summary>
internal sealed class SearchBox : Border
{
    private readonly Model _model;
    private readonly Action<string> _pick;
    private readonly Action _close;
    private readonly TextBox _input = new() { PlaceholderText = "Find a shape by name", Classes = { "bare" } };
    private readonly StackPanel _results = new() { Margin = new Thickness(0, 6, 0, 0) };
    private List<string> _found = [];
    private int _at;

    public SearchBox(Model model, Action<string> pick, Action close, string query = "")
    {
        (_model, _pick, _close) = (model, pick, close);
        Classes.Add("card");
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        Width = 420;
        MaxWidth = 10000;
        Margin = new Thickness(16, 12);
        Padding = new Thickness(8);
        var glass = Icons.Make(Icons.Search, "rowicon", 18);
        glass.VerticalAlignment = VerticalAlignment.Center;
        glass.Margin = new Thickness(6, 0, 4, 0);
        var field = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star)], Children = { glass, _input } };
        Grid.SetColumn(_input, 1);
        Child = new StackPanel { Children = { field, _results } };
        Avalonia.Automation.AutomationProperties.SetName(_input, "Find a shape by name");
        _input.TextChanged += (_, _) =>
        {
            _at = 0;
            Rebuild();
        };
        _input.KeyDown += OnKey;
        // A press outside closes it (ReaderView); a press on the card itself, between the rows, keeps the keyboard in the field.
        PointerPressed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => _input.Focus());
        _input.Text = query;
        // Once it is on screen: a control can't take the focus before it has been laid out.
        AttachedToVisualTree += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => _input.Focus(), Avalonia.Threading.DispatcherPriority.Loaded);
    }

    /// <summary>Ctrl+F while it is open: the keyboard goes back to the field and the query is selected, to be typed over. The box is not made again.</summary>
    /// <summary>What is typed in the field. For a test.</summary>
    internal string Query => _input.Text ?? "";

    internal void FocusField()
    {
        _input.Focus();
        _input.SelectAll();
    }

    private void Rebuild()
    {
        var query = _input.Text ?? "";
        _found = Navigation.FindObjects(_model, query);
        _at = Math.Max(0, Math.Min(_at, _found.Count - 1));
        _results.Children.Clear();
        if (query.Trim() == "") return;
        if (_found.Count == 0)
        {
            _results.Children.Add(new TextBlock { Text = "Nothing called that.", Classes = { "muted" }, Margin = new Thickness(4, 2) });
            return;
        }
        for (var i = 0; i < _found.Count; i++)
        {
            var id = _found[i];
            var parent = Views.ParentOf(_model, id);
            var o = _model.Objects[id];
            var where = $"{o.Type}{(parent == Names.Root ? "" : $" in {Views.NameOf(_model, parent)}")}";
            // A long name or place is cut with an ellipsis at the card's edge (the whole of it is in the tooltip) and does not push the row wider.
            var name = new TextBlock { Text = Views.NameOf(_model, id), FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            var place = new TextBlock { Text = where, Classes = { "muted" }, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 170, VerticalAlignment = VerticalAlignment.Center };
            var tile = Chrome.ObjectTile(_model, o, 26);
            var row = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto), new ColumnDefinition(GridLength.Star), new ColumnDefinition(GridLength.Auto)], ColumnSpacing = 10, Children = { tile, name, place } };
            Grid.SetColumn(name, 1);
            Grid.SetColumn(place, 2);
            // Not focusable, so a click doesn't take the focus from the field (which would close the box before the click lands).
            var button = new Button { Content = row, Focusable = false, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            ToolTip.SetTip(button, $"{name.Text}, {where}");
            button.Classes.Add("result");
            if (i == _at) button.Classes.Add("at");
            button.Click += (_, _) => _pick(id);
            _results.Children.Add(button);
        }
    }

    private void OnKey(object? sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down:
                _at = Math.Min(_at + 1, _found.Count - 1);
                Rebuild();
                break;
            case Key.Up:
                _at = Math.Max(_at - 1, 0);
                Rebuild();
                break;
            case Key.Enter when _found.Count > 0:
                _pick(_found[_at]);
                break;
            case Key.Escape when !string.IsNullOrEmpty(_input.Text):
                _input.Text = ""; // the first Esc empties the field, the next closes the box
                break;
            case Key.Escape:
                _close();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    /// <summary>Whether a press landed on the box.</summary>
    internal bool Holds(object? source) => source is Visual v && (ReferenceEquals(v, this) || v.GetVisualAncestors().Contains(this));
}

/// <summary>What ? opens: the keyboard shortcuts, read from the same <see cref="KeyMap"/> entries the reader answers keys with.</summary>
internal sealed class ShortcutsCard : Border
{
    public ShortcutsCard(Action close, KeyState state)
    {
        Classes.Add("card");
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Top;
        MaxWidth = 480;
        Margin = new Thickness(16, 12);
        var column = new StackPanel { Spacing = 4 };
        Grid.SetIsSharedSizeScope(column, true); // the keys of every group share a column as wide as the widest of them
        column.Children.Add(new TextBlock { Text = "Keyboard shortcuts", FontSize = 17, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0, 0, 32, 0) });
        foreach (var group in Enum.GetValues<HelpGroup>())
            if (KeyMap.Shows(group, state)) AddGroup(column, IconOf(group), KeyMap.Title(group), KeyMap.Rows(group));
        var closeButton = new Button { Content = Icons.Make(Icons.Close, "closeicon", 16), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
        closeButton.Classes.Add("close");
        closeButton.Click += (_, _) => close();
        Avalonia.Automation.AutomationProperties.SetName(closeButton, "Close");
        Child = new Grid { Children = { column, closeButton } };
        Avalonia.Automation.AutomationProperties.SetName(this, "Keyboard shortcuts");
    }

    private static string IconOf(HelpGroup group) => group switch
    {
        HelpGroup.Reading => Icons.Search,
        HelpGroup.Flows => Icons.Play,
        HelpGroup.Performance => Icons.Activity,
        HelpGroup.Failures => Icons.Bolt,
        HelpGroup.Editing => Icons.Pencil,
        _ => Icons.Trash,
    };

    private static void AddGroup(StackPanel into, string icon, string title, IReadOnlyList<(string Key, string What)> keys)
    {
        var heading = Chrome.Section(icon, title);
        heading.Margin = new Thickness(2, 12, 0, 4);
        into.Children.Add(heading);
        var grid = new Grid { ColumnDefinitions = [new ColumnDefinition(GridLength.Auto) { SharedSizeGroup = "keys" }, new ColumnDefinition(GridLength.Star)], RowSpacing = 6, ColumnSpacing = 14 };
        for (var i = 0; i < keys.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var key = KeyCaps.Of(keys[i].Key); // two spaces between keys that do the same thing: each is its own cap
            var what = new SelectableTextBlock { Text = keys[i].What, TextWrapping = TextWrapping.Wrap };
            Grid.SetRow(key, i);
            Grid.SetRow(what, i);
            Grid.SetColumn(what, 1);
            grid.Children.Add(key);
            grid.Children.Add(what);
        }
        into.Children.Add(grid);
    }
}

/// <summary>A message in the corner of the canvas that the reader can dismiss.</summary>
internal sealed class Notice : Border
{
    public string Text { get; }

    /// <summary>The words on the button beside the text (Undo, after a delete), or null when there is none. For tests.</summary>
    public string? ActionText { get; }

    /// <summary>For tests: presses the button beside the text.</summary>
    internal void PressAction() => _action?.Invoke();

    private readonly Action? _action;

    public Notice(string text, Action dismiss, string? actionText = null, Action? action = null)
    {
        Text = text;
        ActionText = actionText;
        _action = action;
        Classes.Add("notice");
        HorizontalAlignment = HorizontalAlignment.Left;
        VerticalAlignment = VerticalAlignment.Top;
        Margin = new Thickness(16, 12);
        MaxWidth = 520;
        var close = new Button { Content = Icons.Make(Icons.Close, "closeicon", 16), VerticalAlignment = VerticalAlignment.Center };
        close.Classes.Add("close");
        close.Click += (_, _) => dismiss();
        Avalonia.Automation.AutomationProperties.SetName(close, "Dismiss");
        var row = new DockPanel { Children = { new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }, close } };
        DockPanel.SetDock(close, Dock.Right);
        if (actionText is not null && action is not null)
        {
            var act = new Button { Content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, Children = { Icons.Make(Icons.Undo, "btnicon", 16), new TextBlock { Text = actionText, FontWeight = FontWeight.SemiBold } } }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            act.Classes.Add("tool");
            act.Click += (_, _) => action();
            Avalonia.Automation.AutomationProperties.SetName(act, actionText);
            row.Children.Insert(1, act);
            DockPanel.SetDock(act, Dock.Right);
        }
        Child = row;
    }
}
