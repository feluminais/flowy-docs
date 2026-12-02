using Avalonia.Headless.XUnit;
using Xunit;

namespace Flowy.App.Tests;

/// <summary>The app's waits run on a clock the tests move by hand (<see cref="Later"/>), and every test starts on a fresh one.</summary>
public class LaterTests
{
    [AvaloniaFact]
    public void A_wait_ends_when_the_clock_passes_it_and_not_before()
    {
        var clock = new ManualClock();
        var done = new List<string>();
        clock.Add(250, () => done.Add("late"));
        clock.Add(100, () => done.Add("early"));
        clock.Advance(99);
        Assert.Empty(done);
        clock.Advance(1);
        Assert.Equal(["early"], done);
        clock.Advance(1000);
        Assert.Equal(["early", "late"], done);
        Assert.Equal(0, clock.Pending);
    }

    [AvaloniaFact]
    public void A_wait_that_is_cancelled_never_ends()
    {
        var clock = new ManualClock();
        var done = false;
        clock.Add(100, () => done = true).Dispose();
        clock.Advance(1000);
        Assert.False(done);
    }

    [AvaloniaFact]
    public void A_wait_started_by_another_ends_in_the_same_stretch_when_it_is_due_in_it()
    {
        var clock = new ManualClock();
        var done = new List<string>();
        clock.Add(100, () =>
        {
            done.Add("first");
            clock.Add(100, () => done.Add("second"));
            clock.Add(500, () => done.Add("third"));
        });
        clock.Advance(250);
        Assert.Equal(["first", "second"], done);
        clock.RunAll();
        Assert.Equal(["first", "second", "third"], done);
    }

    [AvaloniaFact]
    public void A_wait_that_starts_itself_again_does_not_run_for_ever()
    {
        var clock = new ManualClock();
        var runs = 0;
        void Again() => clock.Add(10, () =>
        {
            runs++;
            Again();
        });
        Again();
        clock.RunAll(most: 20);
        Assert.Equal(20, runs);
    }

    /// <summary>A timer of its own would run on the wall clock in the tests, where a slow machine decides whether it has fired. The files named here have a reason each.</summary>
    [Fact]
    public void No_wait_in_the_app_has_a_timer_of_its_own()
    {
        var allowed = new Dictionary<string, string>
        {
            ["Later.cs"] = "the one place",
            ["Canvas/Anim.cs"] = "animation frames, on Anim's own clock",
            ["LaunchScript.cs"] = "the --shot flags, outside the tests",
            ["ReaderView.Motion.cs"] = "--pause-at, outside the tests",
        };
        var app = Path.Combine(Repo.Root, "desktop", "Flowy.App");
        var own = Directory.EnumerateFiles(app, "*.cs", SearchOption.AllDirectories)
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(file => File.ReadLines(file).Any(line => line.Contains("new DispatcherTimer") || line.Contains("DispatcherTimer.Run")))
            .Select(file => Path.GetRelativePath(app, file).Replace(Path.DirectorySeparatorChar, '/'))
            .Where(file => !allowed.ContainsKey(file))
            .ToList();
        Assert.True(own.Count == 0, $"Use Later.After, so the tests can move the clock: {string.Join(", ", own)}");
    }

    [AvaloniaFact]
    public void The_tests_run_on_the_manual_clock_and_each_starts_with_no_wait_left_over()
    {
        Assert.NotNull(Later.Manual);
        Assert.True(TestApp.Freshened > 0, "FreshClockAttribute did not run before this test");
        Assert.Equal(0, Later.Manual.Pending);
        var done = false;
        using var wait = Later.After(250, () => done = true);
        Assert.Equal(1, Later.Manual.Pending);
        TestApp.Pass(249);
        Assert.False(done);
        TestApp.Pass(1);
        Assert.True(done);
    }
}
