using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Flowy.Core;
using Xunit;
using static Flowy.App.Tests.EditModeTests;

namespace Flowy.App.Tests;

/// <summary>
/// A branch with many lanes on the player: one box on the bar however many lanes it has, a chip that names the lane on show, and a list of every lane that goes to a lane's
/// first step. ui/src/Player.tsx and ui/src/LaneList.tsx do the same (browser-tests/player-lanes.spec.ts).
/// </summary>
public class PlayerLaneTests
{
    private const string Source = """
        objects:
          shop: { type: system, name: Shop }
          app: { type: app, in: shop, name: App }
          api: { type: app, in: shop, name: API }
        connections:
          - { from: app, to: api, label: REST }
        """;

    private static readonly string[] SixLanes = ["The card is accepted", "The card is declined", "The bank asks for a code", "The code times out", "The card has expired", "The bank is down"];

    /// <summary>A step before, a branch of six lanes (the first has two steps, the rest one), and a step after: nine stops.</summary>
    private static string Six() =>
        "name: Six ways\nview: shop\ngroups:\n  outcome: { kind: branch }\nsteps:\n  - { from: app, text: Takes the payment }\n"
        + string.Concat(SixLanes.Select((lane, i) => i == 0
            ? $"  - {{ from: app, to: api, text: Hands the order on, group: outcome, lane: {lane} }}\n  - {{ from: api, to: app, text: Confirms it, group: outcome }}\n"
            : $"  - {{ from: app, to: api, text: Step of {lane}, group: outcome, lane: {lane} }}\n"))
        + "  - { from: app, text: Carries on }\n";

    /// <summary>A step before and a branch of twenty lanes with long names.</summary>
    private static string Twenty() =>
        "name: Twenty ways\nview: shop\ngroups:\n  outcome: { kind: branch }\nsteps:\n  - { from: app, text: Takes the payment }\n"
        + string.Concat(Enumerable.Range(1, 20).Select(i => $"  - {{ from: app, to: api, text: Step {i}, group: outcome, lane: Lane {i} has a long name that goes on and on past any card width }}\n"));

    private static (TempFolder Temp, Window Window, ReaderView Reader) Open()
    {
        var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "flowy");
        Directory.CreateDirectory(Path.Combine(dir, "flows"));
        File.WriteAllText(Path.Combine(dir, "model.yaml"), Source);
        File.WriteAllText(Path.Combine(dir, "flows", "six.yaml"), Six());
        File.WriteAllText(Path.Combine(dir, "flows", "twenty.yaml"), Twenty());
        var reader = new ReaderView();
        var window = new Window { Width = 1200, Height = 800, Content = reader };
        window.Show();
        reader.Load(FolderLoader.Load(dir), dir);
        reader.GoTo("shop");
        return (temp, window, reader);
    }

    private static IEnumerable<string> Words(Control root) =>
        root.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? string.Concat(t.Inlines?.OfType<Run>().Select(r => r.Text) ?? [])).Where(t => t != "");

    private static Button? Named(Control root, string name) =>
        root.GetVisualDescendants().OfType<Button>().FirstOrDefault(b => AutomationProperties.GetName(b) == name);

    private static List<Control> Classed(Control root, string name) =>
        [.. root.GetVisualDescendants().OfType<Control>().Where(c => c.Classes.Contains(name) && c.IsEffectivelyVisible)];

    private static Control Bar(Control root) => root.GetVisualDescendants().OfType<Control>().First(c => AutomationProperties.GetName(c) == "Step");

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void A_branch_of_six_lanes_is_one_box_with_one_row_of_cells()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("six", 3); // the step of the second path
        Settle(window);
        Assert.Contains("Path 2 of 6", Words(Bar(reader.Card)));
        Assert.Empty(Classed(reader.Card, "barlane"));
        Assert.Equal(3, Classed(Bar(reader.Card), "seg").Count); // the step before, the second path's one step, the step after
        Assert.Empty(Classed(Bar(reader.Card), "lanedot"));
    }

    [AvaloniaFact]
    public void Outside_the_branch_its_box_says_how_many_lanes()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("six", 0);
        Settle(window);
        Assert.Contains("6 paths", Words(Bar(reader.Card)));
    }

    [AvaloniaFact]
    public void A_branch_of_twenty_lanes_keeps_the_bar_one_height()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("six", 1);
        Settle(window);
        var six = Bar(reader.Card).Bounds.Height;
        reader.Play("twenty", 1);
        Settle(window);
        Assert.Contains("Path 1 of 20", Words(Bar(reader.Card)));
        Assert.Empty(Classed(Bar(reader.Card), "lanedot"));
        Assert.InRange(Bar(reader.Card).Bounds.Height, six - 1, six + 1);
    }

    private static List<Button> FlyoutRows(PlayerCard card) =>
        card.OpenBranchFlyout?.Content is ScrollViewer { Content: Panel list }
            ? [.. list.Children.OfType<Button>().Where(b => b.Classes.Contains("lanerow"))]
            : [];

    [AvaloniaFact]
    public void The_branch_button_opens_a_context_window_without_growing_the_player_and_a_row_goes_to_its_first_step()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("six", 3);
        Settle(window);
        Assert.Contains("The card is declined", Words(reader.Card));
        var heightBefore = reader.Card.Bounds.Height;
        var pick = Named(reader.Card, "Flow paths")!;
        Assert.Contains("Path 2 of 6", Words(pick));
        Assert.True(pick.Bounds.Height >= 22, $"Branch button should be comfortably clickable, got {pick.Bounds.Height}px");
        Click(pick);
        Settle(window);
        Assert.Equal(heightBefore, reader.Card.Bounds.Height, 1);
        Assert.Empty(Classed(reader.Card, "lanerow")); // lives in the floating context window, not inside the player strip
        var rows = FlyoutRows(reader.Card);
        Assert.Equal(6, rows.Count);
        Assert.Contains("2 steps", Words(rows[0]));
        Assert.Contains("1 step", Words(rows[1]));
        Assert.Equal("On", AutomationProperties.GetItemStatus(rows[1]));
        Click(rows[3]);
        Settle(window);
        Assert.Contains("Step 6 of 9", Words(reader.Card));
        Assert.Null(reader.Card.OpenBranchFlyout);
        Assert.Contains("Path 4 of 6", Words(Named(reader.Card, "Flow paths")!));
    }

    [AvaloniaFact]
    public void Escape_closes_the_lane_list_and_not_the_flow()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("six", 3);
        Settle(window);
        Click(Named(reader.Card, "Flow paths")!);
        Settle(window);
        Assert.NotNull(reader.Card.OpenBranchFlyout);
        window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
        Settle(window);
        Assert.Null(reader.Card.OpenBranchFlyout);
        Assert.True(reader.Card.IsVisible);
        Assert.Contains("Step 4 of 9", Words(reader.Card));
    }
}
