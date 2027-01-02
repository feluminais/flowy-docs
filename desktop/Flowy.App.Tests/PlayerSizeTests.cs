using System.Diagnostics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Flowy.Core;
using Xunit;
using static Flowy.App.Tests.EditModeTests;

namespace Flowy.App.Tests;

/// <summary>
/// The player card keeps the size of its tallest stop, so its top edge and its buttons stay put as the flow plays; Back plays a step that moves again before it
/// goes back, Back and Next leave Autoplay on, and Play sits between them; and the bar takes a click a few pixels off its cells. ui/src/Player.tsx does the same (browser-tests/player.spec.ts).
/// </summary>
public class PlayerSizeTests
{
    private const string Source = """
        payloads:
          basket: { name: Basket, about: What the app sends., example: { language: json, text: '{ "id": 1 }' } }
          receipt: { name: Receipt, about: What comes back. }
        objects:
          shop: { type: system, name: Shop }
          app: { type: app, in: shop, name: App }
          api: { type: app, in: shop, name: API }
        connections:
          - { from: app, to: api, label: REST }
        """;

    private const string Flow = """
        name: Checkout
        view: shop
        steps:
          - { from: app, text: Opens }
          - from: app
            to: api
            text: Sends the basket and the address to bring it to, then waits for the total
            animation: call
            payload: basket
            reply: receipt
            description: The API checks the basket before it answers.
          - { from: api, to: app, text: Answers, animation: send }
        """;

    /// <summary>A repeat over the middle steps: they have the group's words over the bar, the first and the last have none.</summary>
    private const string Grouped = """
        name: Retry
        view: shop
        groups:
          tries: { kind: repeat, times: 3, text: Backs off 1 s, 2 s and 4 s between tries }
        steps:
          - { from: app, text: Opens }
          - { from: app, to: api, text: Asks for the total, animation: call, group: tries }
          - { from: api, text: Gives up for now, group: tries }
          - { from: app, to: api, text: Answers, animation: send }
        """;

    /// <summary>Two short stops, then one stop with six lanes: far taller than the limit the card keeps room for.</summary>
    private const string Fan = """
        name: Fan out
        view: shop
        groups:
          all: { kind: parallel }
        steps:
          - { from: app, text: Opens }
          - { from: app, to: api, text: Asks for the total, animation: call }
          - { from: api, to: app, text: Checks the stock for every line of the basket before it answers, group: all, lane: Stock }
          - { from: api, to: app, text: Checks the address against the places the kitchen delivers to, group: all, lane: Address }
          - { from: api, to: app, text: Checks the card with the bank and holds the amount, group: all, lane: Card }
          - { from: api, to: app, text: Looks for a courier close to the kitchen who is free, group: all, lane: Courier }
          - { from: api, to: app, text: Works out the price with the offers the customer has, group: all, lane: Price }
          - { from: api, to: app, text: Writes the order down so the kitchen tablet can show it, group: all, lane: Order }
        """;

    private static (TempFolder Temp, Window Window, ReaderView Reader) Open()
    {
        var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "flowy");
        Directory.CreateDirectory(Path.Combine(dir, "flows"));
        File.WriteAllText(Path.Combine(dir, "model.yaml"), Source);
        File.WriteAllText(Path.Combine(dir, "flows", "checkout.yaml"), Flow);
        File.WriteAllText(Path.Combine(dir, "flows", "retry.yaml"), Grouped);
        File.WriteAllText(Path.Combine(dir, "flows", "fan.yaml"), Fan);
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

    [AvaloniaTheory]
    [InlineData("checkout", 3)]
    [InlineData("retry", 4)]
    public void The_card_keeps_one_size_and_one_top_edge_through_the_flow(string flow, int count)
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        var seen = new HashSet<(double, double, double)>();
        for (var k = 0; k < count; k++)
        {
            reader.Play(flow, k);
            Settle(window);
            Assert.Contains($"Step {k + 1} of {count}", Words(reader.Card));
            var at = reader.Card.TranslatePoint(new Point(0, 0), window)!.Value;
            seen.Add((Math.Round(at.Y), Math.Round(reader.Card.Bounds.Height), Math.Round(reader.Card.Bounds.Width)));
        }
        Assert.Single(seen);
    }

    [AvaloniaFact]
    public void A_stop_taller_than_the_limit_makes_the_card_taller_for_that_stop_only()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        var heights = new List<double>();
        for (var k = 0; k < 3; k++)
        {
            reader.Play("fan", k);
            Settle(window);
            Assert.Contains($"Step {k + 1} of 3", Words(reader.Card));
            heights.Add(Math.Round(reader.Card.Bounds.Height));
        }
        Assert.Equal(heights[0], heights[1]); // the short stops share one size, kept at the limit and no more
        Assert.True(heights[2] > heights[0] + 60, $"the six-lane stop is {heights[2]} tall and the short ones {heights[0]}");
    }

    /// <summary>Lets frames and timers run until <paramref name="done"/>, or ten seconds pass. A headless window draws no frames of its own.</summary>
    private static void Run(Func<bool> done)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < TimeSpan.FromSeconds(10) && !done())
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
    }

    private static void Click(Control root, string name)
    {
        Named(root, name)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void Back_plays_a_step_that_moves_again_and_a_second_click_goes_to_the_step_before()
    {
        Environment.SetEnvironmentVariable("FLOWY_REDUCE_MOTION", "0");
        try
        {
            BackPlaysTheStepAgain();
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLOWY_REDUCE_MOTION", "1"); // the other tests turn motion off
        }
    }

    private static void BackPlaysTheStepAgain()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        var back = Named(reader.Card, "Back")!;
        Assert.False(back.IsEnabled); // nothing moves on the first step, and there is no step before it
        Assert.Equal("Nothing moves on this step", ToolTip.GetTip(back));
        reader.Play("checkout", 1);
        Run(() => !reader.StepMoving);
        Assert.Equal("Replay the step, twice for the one before", ToolTip.GetTip(Named(reader.Card, "Back")!));
        Click(reader.Card, "Back");
        Assert.True(reader.StepMoving);
        Assert.Contains("Step 2 of 3", Words(reader.Card));
        Click(reader.Card, "Back");
        Assert.Contains("Step 1 of 3", Words(reader.Card));
    }

    [AvaloniaFact]
    public void Back_and_Next_leave_Autoplay_on()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 1);
        Run(() => !reader.StepMoving);
        Click(reader.Card, "Autoplay");
        Assert.True(reader.Autoplaying);
        Assert.Contains("on", Named(reader.Card, "Autoplay")!.Classes);
        Click(reader.Card, "Back");
        Assert.True(reader.Autoplaying);
        Assert.Contains("Step 2 of 3", Words(reader.Card));
        Click(reader.Card, "Next");
        Assert.True(reader.Autoplaying);
    }

    [AvaloniaFact]
    public void Autoplay_starts_on_and_is_remembered_for_the_next_window()
    {
        using var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "flowy");
        Directory.CreateDirectory(Path.Combine(dir, "flows"));
        File.WriteAllText(Path.Combine(dir, "model.yaml"), Source);
        File.WriteAllText(Path.Combine(dir, "flows", "checkout.yaml"), Flow);
        var store = new UserStateStore(Path.Combine(temp.Path, "state.json"));
        var shell = new Shell(store);
        var window = shell.Show(dir);
        Assert.True(shell.State.Autoplay);
        window.Reader.GoTo("shop");
        window.Reader.Play("checkout", 1);
        Assert.NotNull(Named(window.Reader.Card, "Autoplay")); // a flow plays, so the player's card is there
        Assert.True(window.Reader.Autoplaying);
        window.Reader.Focus();
        window.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, null);
        Assert.False(window.Reader.Autoplaying);
        Assert.False(shell.State.Autoplay);
        window.Close();
        var next = new Shell(new UserStateStore(store.File)).Show(dir);
        next.Reader.GoTo("shop");
        next.Reader.Play("checkout", 1);
        Assert.False(next.Reader.Autoplaying);
        Run(() => !next.Reader.StepMoving);
        next.Reader.Focus();
        next.KeyPress(Key.A, RawInputModifiers.None, PhysicalKey.A, null);
        Assert.True(next.Reader.Autoplaying);
        next.Close();
        Assert.True(new UserStateStore(store.File).Load().Autoplay);
    }

    [AvaloniaFact]
    public void Play_sits_between_Back_and_Next()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        var row = Named(reader.Card, "Back")!.Parent as StackPanel;
        Assert.Equal(["Back", "Play", "Next"], row!.Children.Select(c => AutomationProperties.GetName(c)).Select(name => name == "Pause" ? "Play" : name));
    }

    [AvaloniaFact]
    public void Space_on_a_button_that_was_clicked_pauses_and_does_not_press_it()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        var next = Named(reader.Card, "Next")!;
        Assert.True(next.Focus(NavigationMethod.Pointer));
        window.PressSpace();
        Settle(window);
        Assert.Equal(0, reader.PlayingStep);
        Assert.NotNull(Named(reader.Card, "Play"));
    }

    [AvaloniaFact]
    public void A_button_Tab_came_to_keeps_Space()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        var next = Named(reader.Card, "Next")!;
        Assert.True(next.Focus(NavigationMethod.Tab));
        window.PressSpace();
        Settle(window);
        Assert.Equal(1, reader.PlayingStep);
    }

    [AvaloniaFact]
    public void A_button_Tab_came_to_keeps_Space_when_the_card_is_built_again()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        Assert.True(Named(reader.Card, "Next")!.Focus(NavigationMethod.Tab));
        window.Width = 1000; // the card measures its stops again at the new width and builds its buttons again
        Settle(window);
        var next = Named(reader.Card, "Next")!;
        Assert.True(next.IsFocused);
        Assert.Contains(":focus-visible", next.Classes);
        window.PressSpace();
        Settle(window);
        Assert.Equal(1, reader.PlayingStep);
    }

    [AvaloniaFact]
    public void Space_held_down_pauses_once()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        for (var i = 0; i < 3; i++) window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " "); // Windows repeats a key held down
        window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        Settle(window);
        Assert.NotNull(Named(reader.Card, "Play"));
    }

    [AvaloniaFact]
    public void Play_and_Pause_are_one_width_so_Next_stays_put()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        window.PressSpace(); // paused before its motion can end
        Settle(window);
        double NextX() => Named(reader.Card, "Next")!.TranslatePoint(new Point(0, 0), window)!.Value.X;
        var play = Named(reader.Card, "Play");
        Assert.NotNull(play);
        var (width, x) = (play.Bounds.Width, NextX());
        window.PressSpace();
        window.UpdateLayout();
        var pause = Named(reader.Card, "Pause");
        Assert.NotNull(pause); // the button changed its word
        Assert.Equal(width, pause.Bounds.Width);
        Assert.Equal(x, NextX());
    }

    [AvaloniaFact]
    public void A_click_a_few_pixels_above_a_cell_goes_to_its_step()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        var bar = reader.Card.GetVisualDescendants().OfType<Border>().First(b => AutomationProperties.GetName(b) == "Step");
        var cells = bar.GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("seg")).ToList();
        Assert.Equal(3, cells.Count);
        var cell = cells[1];
        var above = cell.TranslatePoint(new Point(cell.Bounds.Width / 2, -6), window)!.Value;
        window.MouseDown(above, MouseButton.Left);
        window.MouseUp(above, MouseButton.Left);
        Settle(window);
        Assert.Contains("Step 2 of 3", Words(reader.Card));
    }

    /// <summary>The control the card stands in: the stage over the canvas.</summary>
    private static Control Stage(ReaderView reader) => (Control)reader.Card.GetVisualParent()!;

    private static Control BarOf(Control root) => root.GetVisualDescendants().OfType<Control>().First(c => AutomationProperties.GetName(c) == "Step");

    [AvaloniaFact]
    public void The_strip_spans_the_canvas_between_the_panels()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        var stage = Stage(reader);
        var at = reader.Card.TranslatePoint(new Point(0, 0), stage)!.Value;
        Assert.InRange(at.X, -1, 1);
        Assert.InRange(reader.Card.Bounds.Width, stage.Bounds.Width - 1, stage.Bounds.Width + 1);
        Assert.InRange(at.Y + reader.Card.Bounds.Height, stage.Bounds.Height - 1, stage.Bounds.Height + 1);
        reader.Select("app");
        Settle(window);
        var panel = reader.Panel.TranslatePoint(new Point(0, 0), stage)!.Value;
        var right = reader.Card.TranslatePoint(new Point(reader.Card.Bounds.Width, 0), stage)!.Value;
        Assert.InRange(right.X, panel.X - 1, panel.X + 1);
    }

    [AvaloniaFact]
    public void Hiding_the_step_leaves_the_chips_and_the_controls_and_is_kept()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        try
        {
            reader.Play("checkout", 1);
            Settle(window);
            Click(reader.Card, "Hide the step");
            Settle(window);
            Assert.DoesNotContain("Sends the basket and the address to bring it to, then waits for the total", Words(reader.Card));
            Assert.Contains("Step 2 of 3", Words(reader.Card));
            Assert.True(BarOf(reader.Card).IsEffectivelyVisible);
            reader.Play("checkout", 2);
            Settle(window);
            Assert.DoesNotContain("Answers", Words(reader.Card));
            Click(reader.Card, "Show the step");
            Settle(window);
            Assert.Contains("Answers", Words(reader.Card));
        }
        finally
        {
            if (Named(reader.Card, "Show the step") is not null) Click(reader.Card, "Show the step"); // leave it open for the next test
        }
    }

    [AvaloniaFact]
    public void On_a_wide_strip_the_bar_sits_on_the_line_of_the_buttons()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        var bar = BarOf(reader.Card).TranslatePoint(new Point(0, BarOf(reader.Card).Bounds.Height / 2), reader.Card)!.Value;
        var next = Named(reader.Card, "Next")!;
        var mid = next.TranslatePoint(new Point(0, next.Bounds.Height / 2), reader.Card)!.Value;
        Assert.InRange(bar.Y, mid.Y - 8, mid.Y + 8);
    }

    [AvaloniaFact]
    public void A_narrow_strip_puts_the_bar_on_its_own_row()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        window.Width = 540;
        reader.Play("checkout", 0);
        Settle(window);
        Settle(window);
        Assert.True(reader.Card.Bounds.Width < 560, $"the strip is {reader.Card.Bounds.Width} wide");
        var bar = BarOf(reader.Card);
        var bottom = bar.TranslatePoint(new Point(0, bar.Bounds.Height), reader.Card)!.Value.Y;
        var next = Named(reader.Card, "Next")!;
        Assert.True(bottom <= next.TranslatePoint(new Point(0, 0), reader.Card)!.Value.Y, "the bar is over the buttons");
        Assert.DoesNotContain("Next", Words(next)); // its name stays for a screen reader
    }

    [AvaloniaFact]
    public void Flow_source_starts_expanded_in_the_right_column_with_short_file_names()
    {
        using var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "flowy");
        Directory.CreateDirectory(Path.Combine(dir, "flows"));
        File.WriteAllText(Path.Combine(dir, "model.yaml"), Source);
        File.WriteAllText(Path.Combine(dir, "flows", "with-code.yaml"), """
            name: With code
            view: shop
            code:
              - src/downloads/Downloader.kt:42
              - src/downloads/DownloadsRepository.kt
              - src/player/ProgressOutbox.kt
            steps:
              - from: app
                to: api
                text: Writes files atomically
                description: More detail on the atomic rename.
              - { from: api, to: app, text: Answers }
            """);
        var reader = new ReaderView();
        var window = new Window { Width = 1200, Height = 800, Content = reader };
        window.Show();
        reader.Load(FolderLoader.Load(dir), dir);
        reader.GoTo("shop");
        reader.Play("with-code", 0);
        Settle(window);

        var toggle = Named(reader.Card, "Flow source")!;
        Assert.Equal("Expanded", AutomationProperties.GetItemStatus(toggle));
        Assert.Contains("Downloader.kt:42", Words(reader.Card));
        Assert.DoesNotContain("src/downloads/Downloader.kt:42", Words(reader.Card));
        var fileText = reader.Card.GetVisualDescendants().OfType<SelectableTextBlock>().First(t => t.Text == "Downloader.kt:42");
        Assert.Equal("src/downloads/Downloader.kt:42", ToolTip.GetTip(fileText));

        var refCol = reader.Card.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("player-ref"));
        var refX = refCol.TranslatePoint(new Point(0, 0), reader.Card)!.Value.X;
        Assert.True(refX > reader.Card.Bounds.Width * 0.4, $"expected reference column in the right half, got x={refX} of {reader.Card.Bounds.Width}");

        Click(reader.Card, "Flow source");
        Settle(window);
        Assert.Equal("Collapsed", AutomationProperties.GetItemStatus(Named(reader.Card, "Flow source")!));
        Assert.DoesNotContain("Downloader.kt:42", Words(reader.Card));
    }

    /// <summary>
    /// A press on the Flow source chevron toggles it. Fluent's pressed button shrank to 98% about its centre, which on a wide heading
    /// pulled its first 20 px out from under the pointer, so the release missed the button and the click was lost. No button shrinks when pressed.
    /// </summary>
    [AvaloniaFact]
    public void Flow_source_toggles_from_a_click_on_its_chevron_and_a_pressed_button_keeps_its_size()
    {
        using var temp = new TempFolder();
        var dir = Path.Combine(temp.Path, "flowy");
        Directory.CreateDirectory(Path.Combine(dir, "flows"));
        File.WriteAllText(Path.Combine(dir, "model.yaml"), Source);
        File.WriteAllText(Path.Combine(dir, "flows", "with-code.yaml"), """
            name: With code
            view: shop
            code: [src/a.ts, src/b.ts, src/c.ts]
            steps:
              - { from: app, text: Opens }
            """);
        var reader = new ReaderView();
        var window = new Window { Width = 1200, Height = 800, Content = reader };
        window.Show();
        reader.Load(FolderLoader.Load(dir), dir);
        reader.GoTo("shop");
        reader.Play("with-code", 0);
        Settle(window);

        var toggle = Named(reader.Card, "Flow source")!;
        Assert.Equal("Expanded", AutomationProperties.GetItemStatus(toggle));
        var at = toggle.TranslatePoint(new Point(6, toggle.Bounds.Height / 2), window)!.Value;
        window.MouseDown(at, MouseButton.Left);
        for (var i = 0; i < 30; i++)
        {
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Dispatcher.UIThread.RunJobs();
        }
        toggle = Named(reader.Card, "Flow source")!; // git's answer about the repo may have drawn the card again just before the press
        Assert.True(toggle.IsPressed);
        var scale = toggle.RenderTransform?.Value.M11 ?? 1;
        Assert.True(scale == 1, $"the pressed heading is scaled to {scale}");
        window.MouseUp(at, MouseButton.Left);
        Settle(window);
        Assert.Equal("Collapsed", AutomationProperties.GetItemStatus(Named(reader.Card, "Flow source")!));
    }

    /// <summary>What comes by itself while a button is held down, here Autoplay's next step, waits for the click: Next goes one step on, not two, and is not lost.</summary>
    [AvaloniaTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void Autoplay_waits_while_Next_is_held_down(bool withSpace)
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        using var clock = new CompareTests.ManualClock();
        reader.Play("checkout", 0);
        Click(reader.Card, "Autoplay");
        Settle(window);
        var next = Named(reader.Card, "Next")!;
        var at = next.TranslatePoint(new Point(next.Bounds.Width / 2, next.Bounds.Height / 2), window)!.Value;
        next.Focus(NavigationMethod.Tab);
        if (withSpace) window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        else window.MouseDown(at, MouseButton.Left);
        clock.Pass(MotionMath.Dwell + MotionMath.Gap + 500);
        Assert.Equal(0, reader.PlayingStep);
        if (withSpace) window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, " ");
        else window.MouseUp(at, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, reader.PlayingStep);
    }

    [AvaloniaFact]
    public void Resizing_persists_across_flows_and_resets_on_reset()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);
        var defaultHeight = Math.Round(reader.Card.Bounds.Height);

        reader.Card.ResizeTo(340);
        Settle(window);
        Assert.InRange(reader.Card.Bounds.Height, 338, 342);

        reader.Play("checkout", 2);
        Settle(window);
        Assert.InRange(reader.Card.Bounds.Height, 338, 342);

        reader.Play("retry", 0);
        Settle(window);
        Assert.InRange(reader.Card.Bounds.Height, 338, 342);

        reader.Card.ResetHeight();
        Settle(window);
        Assert.InRange(reader.Card.Bounds.Height, defaultHeight - 2, defaultHeight + 2);
    }

    [AvaloniaFact]
    public void The_height_the_player_was_dragged_to_is_told_and_a_reader_starts_at_it()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        var told = new List<double?>();
        reader.PlayerHeightPicked += told.Add;
        reader.RestorePlayerHeight(340);
        reader.Play("checkout", 0);
        Settle(window);
        Assert.InRange(reader.Card.Bounds.Height, 338, 342);

        var sash = reader.Card.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("playersash"));
        var from = sash.TranslatePoint(new Point(40, 5), window)!.Value;
        window.MouseDown(from, MouseButton.Left);
        window.MouseMove(from.WithY(from.Y - 30));
        window.MouseUp(from.WithY(from.Y - 30), MouseButton.Left);
        Settle(window);
        Assert.InRange(Assert.Single(told)!.Value, 368, 372);
        Assert.InRange(reader.Card.Bounds.Height, 368, 372);
    }

    [AvaloniaFact]
    public void State_key_items_have_hover_explanations()
    {
        var key = StateKey.Of([new StateMark("degraded", false), new StateMark("degraded", true, "Checkout")])!;
        var cells = key.GetVisualDescendants().OfType<StackPanel>().Where(p => ToolTip.GetTip(p) is string).ToList();
        var tips = cells.Select(c => ToolTip.GetTip(c) as string).ToList();
        Assert.Contains(States.Tips["degraded"], tips);
        Assert.Contains(tips, t => t is not null && t.Contains("Checkout inside:", StringComparison.Ordinal));
    }

    [AvaloniaFact]
    public void Arrow_keys_step_the_flow_when_focus_is_on_step_text_inside_scroll_viewer()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 1);
        Settle(window);

        var text = reader.Card.GetVisualDescendants().OfType<SelectableTextBlock>().First();
        Assert.True(text.Focus(NavigationMethod.Pointer));

        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Settle(window);
        Assert.Equal(0, reader.PlayingStep);

        var text2 = reader.Card.GetVisualDescendants().OfType<SelectableTextBlock>().First();
        Assert.True(text2.Focus(NavigationMethod.Pointer));

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Settle(window);
        Assert.Equal(1, reader.PlayingStep);

        window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
        Settle(window);
        Assert.Equal(2, reader.PlayingStep);

        window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
        Settle(window);
        Assert.Equal(1, reader.PlayingStep);
    }

    [AvaloniaFact]
    public void Progress_cells_have_instant_step_hints_with_endpoints_and_text()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);

        var hits = BarOf(reader.Card).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("cellhit")).ToList();
        Assert.Equal(3, hits.Count);
        foreach (var hit in hits)
        {
            Assert.Equal(0, ToolTip.GetShowDelay(hit));
            Assert.Equal(0, ToolTip.GetBetweenShowDelay(hit));
        }
        var tip0 = ToolTip.GetTip(hits[0]) as string;
        var tip1 = ToolTip.GetTip(hits[1]) as string;
        Assert.NotNull(tip0);
        Assert.Contains("Step 1", tip0);
        Assert.Contains("Opens", tip0);
        Assert.NotNull(tip1);
        Assert.Contains("Step 2", tip1);
        Assert.Contains("App", tip1);
        Assert.Contains("API", tip1);
    }

    [AvaloniaFact]
    public void Clicking_a_step_during_play_starts_from_beginning_and_only_pause_seeks_precisely()
    {
        Environment.SetEnvironmentVariable("FLOWY_REDUCE_MOTION", "0");
        try
        {
            var (temp, window, reader) = Open();
            using var _ = temp;
            reader.Play("checkout", 0);
            Settle(window);

            // While playing, clicking 75% across step 2 starts step 2 from 0 (beginning).
            var segs = BarOf(reader.Card).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("seg")).ToList();
            var pt = segs[1].TranslatePoint(new Point(segs[1].Bounds.Width * 0.75, segs[1].Bounds.Height / 2), window)!.Value;
            window.MouseDown(pt, MouseButton.Left);
            window.MouseUp(pt, MouseButton.Left);
            Settle(window);
            Assert.Equal(1, reader.PlayingStep);
            Assert.False(reader.Card.Clock!.Paused);
            Assert.True(reader.Card.Clock.Elapsed < reader.Card.Clock.Length * 0.25, $"expected step to start from beginning, got {reader.Card.Clock.Elapsed} / {reader.Card.Clock.Length}");

            // Pause, then clicking 50% across step 2 seeks precisely to ~50%.
            window.PressSpace();
            Settle(window);
            Assert.True(reader.Card.Clock.Paused);
            segs = BarOf(reader.Card).GetVisualDescendants().OfType<Border>().Where(b => b.Classes.Contains("seg")).ToList();
            var mid = segs[1].TranslatePoint(new Point(segs[1].Bounds.Width * 0.5, segs[1].Bounds.Height / 2), window)!.Value;
            window.MouseDown(mid, MouseButton.Left);
            window.MouseUp(mid, MouseButton.Left);
            Settle(window);
            Assert.True(reader.Card.Clock.Paused);
            Assert.InRange(reader.Card.Clock.Elapsed, reader.Card.Clock.Length * 0.4, reader.Card.Clock.Length * 0.6);
        }
        finally
        {
            Environment.SetEnvironmentVariable("FLOWY_REDUCE_MOTION", "1");
        }
    }

    [AvaloniaFact]
    public void Resize_sash_hitbox_straddles_top_edge_with_thin_highlight_line()
    {
        var (temp, window, reader) = Open();
        using var _ = temp;
        reader.Play("checkout", 0);
        Settle(window);

        var sash = reader.Card.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("playersash"));
        var line = sash.GetVisualDescendants().OfType<Border>().First(b => b.Classes.Contains("playersash-line"));
        Assert.Equal(10, sash.Height);
        Assert.Equal(new Thickness(0, -5, 0, 0), sash.Margin);
        Assert.Equal(2, line.Height);

        var before = reader.Card.Bounds.Height;
        var cardTop = reader.Card.TranslatePoint(new Point(reader.Card.Bounds.Width / 2, 0), window)!.Value;
        // Start dragging 3 px above the top edge of the card.
        var above = new Point(cardTop.X, cardTop.Y - 3);
        window.MouseDown(above, MouseButton.Left);
        window.MouseMove(new Point(above.X, above.Y - 40));
        window.MouseUp(new Point(above.X, above.Y - 40), MouseButton.Left);
        Settle(window);
        Assert.True(reader.Card.Bounds.Height >= before + 30, $"expected card to grow when dragged from above top edge: {before} -> {reader.Card.Bounds.Height}");
    }
}
