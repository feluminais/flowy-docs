using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Flowy.Core;
using Xunit;

namespace Flowy.App.Tests;

/// <summary>
/// A redraw changes nothing the reader can see. The reader is drawn again whenever a file changes on disk or work ends late, at a moment nobody chose, so what a
/// person has done to the screen must not live only in controls a redraw makes again: the keyboard where Tab put it, how far a list is scrolled, the text being
/// typed, the button held down. Each test here runs over every scene (<see cref="Scenes"/>): every tab of the rails, taken from <see cref="PanelTab"/> so a new one is covered the day
/// it is added, and the other things that can be open. A new panel or overlay gets a scene.
/// </summary>
public class RedrawTests
{
    private static string Shop => Path.Combine(Repo.Root, "desktop", "fixtures", "cases", "failures", "flowy");

    private static readonly Dictionary<string, Action<Window, ReaderView>> s_others = new()
    {
        ["nothing open"] = (_, _) => { },
        ["the details of a shape"] = (_, reader) => reader.OpenObject("api"),
        ["a flow started"] = (_, reader) =>
        {
            reader.GoTo("shop"); // the level the flow plays on
            reader.Play("checkout");
        },
        ["a flow playing"] = (window, reader) =>
        {
            reader.GoTo("shop");
            reader.Play("checkout");
            EditModeTests.Settle(window);
            reader.Play("checkout", 1);
        },
        ["a shape being edited"] = (_, reader) =>
        {
            reader.SetEditing(true);
            reader.OpenObject("db");
        },
        ["the details of a line"] = (_, reader) =>
        {
            reader.GoTo("shop"); // the level both ends of the line are drawn on
            reader.OpenLine("web", "api");
        },
        ["a line being edited"] = (_, reader) =>
        {
            reader.GoTo("shop");
            reader.SetEditing(true);
            reader.OpenLine("web", "api");
        },
        ["two flows compared"] = (_, reader) => reader.OpenCompareById("checkout", "checkout-late"),
        ["a flow playing, then compared with another"] = (window, reader) =>
        {
            reader.GoTo("shop");
            reader.Play("checkout", 1);
            EditModeTests.Settle(window);
            reader.OpenCompareById("checkout", "checkout-late");
        },
        ["the search"] = (_, reader) => reader.OpenSearch("or"),
        ["the shortcut list"] = (window, _) => window.KeyPress(Key.OemQuestion, RawInputModifiers.Shift, PhysicalKey.Slash, "?"),
        ["the pair communication overlay"] = (_, reader) =>
        {
            reader.GoTo("shop");
            reader.OpenLine("web", "api");
            reader.ShowPairOverlay("shop", "web", "api");
        },
    };

    /// <summary>Every tab of the rails, and everything else that can be open.</summary>
    public static TheoryData<string> Scenes => [.. Enum.GetNames<PanelTab>().Select(tab => $"tab {tab}"), .. s_others.Keys];

    private static (TempFolder Temp, Window Window, ReaderView Reader) Open(string scene, double height = 800)
    {
        var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "flowy");
        foreach (var file in Directory.EnumerateFiles(Shop, "*", SearchOption.AllDirectories))
        {
            var to = Path.Combine(dir, Path.GetRelativePath(Shop, file));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(file, to);
        }
        // A payload with a line of code longer than Details is wide, on the line from the web app to the API: code that scrolls along.
        var model = Path.Combine(dir, "model.yaml");
        var line = "{ from: web, to: api, label: REST }";
        var text = File.ReadAllText(model);
        Assert.Contains(line, text);
        var example = "{ " + string.Join(", ", Enumerable.Range(0, 12).Select(i => $"\"field{i}\": {i}")) + " }";
        File.WriteAllText(model, text.Replace(line, "{ from: web, to: api, label: REST, payloads: [basket] }") + $"payloads:\n  basket:\n    name: Basket\n    example:\n      language: json\n      text: '{example}'\n");
        File.WriteAllText(Path.Combine(dir, "flows", "checkout-late.yaml"), File.ReadAllText(Path.Combine(dir, "flows", "checkout.yaml")).Replace("Customer checks out", "Customer checks out late"));
        var reader = new ReaderView();
        var window = new Window { Width = 1280, Height = height, Content = reader };
        window.Show();
        reader.Load(FolderLoader.Load(dir), dir);
        EditModeTests.Settle(window);
        if (scene.StartsWith("tab ")) reader.ClickRail(Enum.Parse<PanelTab>(scene[4..]));
        else s_others[scene](window, reader);
        EditModeTests.Settle(window);
        // The YAML tab reads its files off the UI thread and draws itself when they are in: that is the scene, not a redraw.
        for (var i = 0; i < 500 && reader.Navigator.Yaml.Reading; i++)
        {
            Thread.Sleep(10);
            EditModeTests.Settle(window);
        }
        return (temp, window, reader);
    }

    private static void Redraw(Window window, ReaderView reader)
    {
        reader.DrawAgain();
        EditModeTests.Settle(window);
    }

    private static string TextOf(Control control) => control switch
    {
        TextBlock block => block.Text ?? string.Concat(block.Inlines?.OfType<Run>().Select(r => r.Text) ?? []),
        TextBox box => box.Text ?? "",
        _ => "",
    };

    /// <summary>One control as the reader meets it: what it is, its name and words, and where it is in the window.</summary>
    private static string Describe(Control control, Window window)
    {
        var at = control.TranslatePoint(default, window) ?? default;
        return $"{control.GetType().Name} \"{AutomationProperties.GetName(control)}\" \"{TextOf(control)}\" at {Math.Round(at.X)},{Math.Round(at.Y)} {Math.Round(control.Bounds.Width)}x{Math.Round(control.Bounds.Height)}";
    }

    /// <summary>Everything on show, a line per control: with its classes (pressed, selected, focused), whether it can be used, a text box's caret and a list's scroll.</summary>
    private static List<string> Seen(Window window) =>
        [.. window.GetVisualDescendants().OfType<Control>().Where(c => c.IsEffectivelyVisible).Select(c =>
            $"{Describe(c, window)} [{string.Join(' ', c.Classes)}]{(c.IsEffectivelyEnabled ? "" : " off")}" +
            (c is TextBox box ? $" caret {box.CaretIndex} {box.SelectionStart}-{box.SelectionEnd}" : "") +
            (c is ScrollViewer scroll ? $" scrolled {Math.Round(scroll.Offset.X)},{Math.Round(scroll.Offset.Y)}" : ""))];

    /// <summary>The controls the keyboard can be on.</summary>
    private static List<Control> Stops(Window window) =>
        [.. window.GetVisualDescendants().OfType<Control>().Where(c =>
            c is Button or TextBox or ListBoxItem or Slider or ComboBox && c.Focusable && c.IsEffectivelyVisible && c.IsEffectivelyEnabled)];

    /// <summary>A list, a panel or a box of code with more than it can show, down or along.</summary>
    private static bool Scrolls(ScrollViewer s) => s.IsEffectivelyVisible && (s.Extent.Height > s.Viewport.Height + 8 || s.Extent.Width > s.Viewport.Width + 8);

    private static string Differences(List<string> before, List<string> after)
    {
        var at = 0;
        while (at < before.Count && at < after.Count && before[at] == after[at]) at++;
        if (at == before.Count && at == after.Count) return "";
        static string Some(List<string> lines, int from) => string.Join("\n    ", lines.Skip(from).Take(4));
        return $"{before.Count} controls before, {after.Count} after; the first that differs is number {at}:\n  before:\n    {Some(before, at)}\n  after:\n    {Some(after, at)}";
    }

    [AvaloniaTheory]
    [MemberData(nameof(Scenes))]
    public void A_redraw_changes_nothing_on_show(string scene)
    {
        var (temp, window, reader) = Open(scene);
        using var _ = temp;
        var before = Seen(window);
        Redraw(window, reader);
        var differences = Differences(before, Seen(window));
        Assert.True(differences == "", $"{scene}: {differences}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Scenes))]
    public void A_redraw_leaves_the_keyboard_on_the_control_Tab_put_it_on(string scene)
    {
        var (temp, window, reader) = Open(scene);
        using var _ = temp;
        var lost = new List<string>();
        var count = Stops(window).Count;
        for (var i = 0; i < count; i++)
        {
            var stops = Stops(window);
            if (i >= stops.Count) break;
            var stop = stops[i];
            if (!stop.Focus(NavigationMethod.Tab)) continue;
            Dispatcher.UIThread.RunJobs();
            if (!stop.IsFocused || !stop.IsAttachedToVisualTree()) continue; // taking the keyboard changed the screen: another scene's business
            var was = Describe(stop, window);
            reader.DrawAgain();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var now = window.FocusManager?.GetFocusedElement() as Control;
            if (now is null || Describe(now, window) != was) lost.Add($"{was}\n    -> {(now is null ? "nothing" : Describe(now, window))}");
            else if (!now.Classes.Contains(":focus-visible")) lost.Add($"{was}\n    -> the same control, without its focus ring");
        }
        Assert.True(lost.Count == 0, $"{scene}: the keyboard moved or lost its ring on {lost.Count} of {count} controls:\n  {string.Join("\n  ", lost)}");
    }

    /// <summary>
    /// A button acts when it is let go, so one that a redraw makes again meanwhile loses its click. Each button a redraw would make again is held down through one and let go
    /// outside the window, which clicks nothing and keeps the scene; the last is let go where it was pressed.
    /// </summary>
    [AvaloniaTheory]
    [MemberData(nameof(Scenes))]
    public void A_redraw_leaves_a_button_that_is_held_down_to_take_its_click(string scene)
    {
        var (temp, window, reader) = Open(scene);
        using var _ = temp;
        Button? Under(Point at) => (window.InputHitTest(at) as Visual)?.FindAncestorOfType<Button>(includeSelf: true);
        var buttons = window.GetVisualDescendants().OfType<Button>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled)
            .Select(b => (Button: b, At: b.TranslatePoint(new Point(b.Bounds.Width / 2, b.Bounds.Height / 2), window)!.Value))
            .Where(b => ReferenceEquals(Under(b.At), b.Button)).ToList();
        Redraw(window, reader);
        var remade = buttons.Where(b => !b.Button.IsAttachedToVisualTree()).Select(b => b.At).ToList();
        var lost = new List<string>();
        for (var i = 0; i < remade.Count; i++)
        {
            var clicks = 0;
            var last = i == remade.Count - 1;
            window.MouseDown(remade[i], MouseButton.Left);
            if (Under(remade[i]) is not { } held) { lost.Add($"no button at {remade[i]}"); continue; }
            var was = Describe(held, window);
            held.Click += (_, _) => clicks++;
            reader.DrawAgain();
            Dispatcher.UIThread.RunJobs();
            if (!held.IsPressed) lost.Add($"{was}: no longer held");
            window.MouseUp(last ? remade[i] : new Point(-50, -50), MouseButton.Left);
            if (clicks != (last ? 1 : 0)) lost.Add($"{was}: clicked {clicks} times");
            EditModeTests.Settle(window);
            if (!last && held.IsAttachedToVisualTree()) lost.Add($"{was}: the redraw that waited never came");
        }
        Assert.True(lost.Count == 0, $"{scene}: of the {remade.Count} buttons a redraw makes again, these did not act as held:\n  {string.Join("\n  ", lost)}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Scenes))]
    public void A_redraw_leaves_a_list_scrolled_where_it_was(string scene)
    {
        var (temp, window, reader) = Open(scene, height: 420); // a short window, so the panels have more than they can show
        using var _ = temp;
        static List<ScrollViewer> All(Window window) => [.. window.GetVisualDescendants().OfType<ScrollViewer>().Where(Scrolls)];
        static Vector Rounded(Vector v) => new(Math.Round(v.X), Math.Round(v.Y));
        var moved = new List<string>();
        var count = All(window).Count;
        for (var i = 0; i < count; i++)
        {
            var scrolls = All(window);
            if (i >= scrolls.Count) break;
            var scroll = scrolls[i];
            var room = scroll.Extent - scroll.Viewport;
            scroll.Offset = new Vector(Math.Clamp(room.Width, 0, 37), Math.Clamp(room.Height, 0, 37));
            EditModeTests.Settle(window);
            if (!scroll.IsAttachedToVisualTree()) continue;
            var (was, offset) = (Describe(scroll, window), Rounded(scroll.Offset));
            if (offset == default) continue;
            Redraw(window, reader);
            var now = All(window).FirstOrDefault(s => Describe(s, window) == was);
            if (now is null) moved.Add($"{was}: gone");
            else if (Rounded(now.Offset) != offset) moved.Add($"{was}: scrolled {offset} before, {Rounded(now.Offset)} after");
        }
        Assert.True(moved.Count == 0, $"{scene}: {moved.Count} of {count} lists moved:\n  {string.Join("\n  ", moved)}");
    }

    [AvaloniaTheory]
    [MemberData(nameof(Scenes))]
    public void A_redraw_leaves_the_text_being_typed_and_its_caret(string scene)
    {
        var (temp, window, reader) = Open(scene);
        using var _ = temp;
        static List<TextBox> Boxes(Window window) =>
            [.. window.GetVisualDescendants().OfType<TextBox>().Where(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && !b.IsReadOnly)];
        var lost = new List<string>();
        var count = Boxes(window).Count;
        for (var i = 0; i < count; i++)
        {
            var boxes = Boxes(window);
            if (i >= boxes.Count) break;
            var box = boxes[i];
            if (!box.Focus(NavigationMethod.Tab)) continue;
            var saved = box.Text;
            var name = $"{AutomationProperties.GetName(box)} (\"{saved}\")";
            box.Text = saved + "zz";
            box.CaretIndex = 1;
            Dispatcher.UIThread.RunJobs();
            if (!box.IsAttachedToVisualTree()) continue; // typing changed the screen (a filter): another scene's business
            reader.DrawAgain();
            window.UpdateLayout();
            Dispatcher.UIThread.RunJobs();
            var now = window.FocusManager?.GetFocusedElement() as TextBox;
            if (now is null) lost.Add($"{name}: the keyboard left the field");
            else if (now.Text != saved + "zz") lost.Add($"{name}: \"{saved}zz\" became \"{now.Text}\"");
            else if (now.CaretIndex != 1) lost.Add($"{name}: the caret went from 1 to {now.CaretIndex}");
            if (now is not null) now.Text = saved; // put back, so leaving the field saves nothing
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(lost.Count == 0, $"{scene}: {lost.Count} of {count} fields lost what was typed:\n  {string.Join("\n  ", lost)}");
    }

    /// <summary>The tests above pass on a scene with nothing to try. Between them the scenes must have every kind of thing a redraw can lose.</summary>
    [AvaloniaFact]
    public void The_scenes_have_controls_to_tab_to_lists_that_scroll_and_fields_to_type_in()
    {
        var (stops, scrolls, fields) = (0, 0, 0);
        foreach (var scene in Scenes.Select(row => row.Data))
        {
            var (temp, window, _) = Open(scene, height: 420);
            using var _ = temp;
            stops += Stops(window).Count;
            scrolls += window.GetVisualDescendants().OfType<ScrollViewer>().Count(Scrolls);
            fields += window.GetVisualDescendants().OfType<TextBox>().Count(b => b.IsEffectivelyVisible && b.IsEffectivelyEnabled && !b.IsReadOnly);
        }
        Assert.True(stops >= 100 && scrolls >= 5 && fields >= 5, $"{stops} controls to tab to, {scrolls} lists that scroll, {fields} fields");
    }

    /// <summary>
    /// With motion on a comparison is drawn once as it opens, and each card is drawn when its step has begun: its button says what its player is doing.
    /// Drawn before, it said Play on a player that runs, and the next redraw made it Pause.
    /// </summary>
    [AvaloniaFact]
    public void The_cards_of_a_comparison_say_what_their_players_do_as_soon_as_it_opens()
    {
        Environment.SetEnvironmentVariable("FLOWY_REDUCE_MOTION", "0");
        try
        {
            var (temp, _, reader) = Open("two flows compared");
            using var _ = temp;
            Assert.Equal(2, reader.CompareShown!.Panes.Count);
            foreach (var pane in reader.CompareShown.Panes)
            {
                var says = pane.Card.GetVisualDescendants().OfType<Button>().Select(b => AutomationProperties.GetName(b)).Single(name => name is "Play" or "Pause");
                Assert.Equal(pane.Playback.ShowsPause ? "Pause" : "Play", says);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLOWY_REDUCE_MOTION", "1");
        }
    }

    /// <summary>A scene that opened nothing passes every test above. Each has to put something on show that the reader with nothing open does not have.</summary>
    [AvaloniaFact]
    public void Every_scene_shows_something_of_its_own()
    {
        List<string> Shown(string scene)
        {
            var (temp, window, _) = Open(scene);
            using var _ = temp;
            return Seen(window);
        }
        var nothing = Shown("nothing open");
        var hollow = Scenes.Select(row => row.Data).Where(scene => scene != "nothing open" && Differences(nothing, Shown(scene)) == "").ToList();
        Assert.True(hollow.Count == 0, $"these scenes show what the reader shows with nothing open: {string.Join(", ", hollow)}");
    }

    [AvaloniaFact]
    public void Every_tab_of_the_rails_is_a_scene()
    {
        foreach (var tab in Enum.GetNames<PanelTab>()) Assert.Contains($"tab {tab}", Scenes.Select(row => row.Data));
    }
}
