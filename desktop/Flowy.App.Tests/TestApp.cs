using System.Reflection;
using System.Runtime.CompilerServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Flowy.App;
using Xunit.v3;

[assembly: AvaloniaTestApplication(typeof(Flowy.App.Tests.TestApp))]
[assembly: Flowy.App.Tests.FreshClock]

namespace Flowy.App.Tests;

/// <summary>The real application's styles and resources, on Avalonia's headless platform: no window on screen, but real layout, input and rendering logic.</summary>
public static class TestApp
{
    /// <summary>The views one move away are made ahead when a test asks (ViewSwapTests), not for every reader: each would leave idle work for the tests after it.</summary>
    [ModuleInitializer]
    public static void NoPrewarm() => Flowy.App.Canvas.Prewarming.On = false;

    [ModuleInitializer]
    public static void NoMotion()
    {
        Environment.SetEnvironmentVariable("FLOWY_REDUCE_MOTION", "1"); // a move between views is then instant, so a test needn't wait for it
        Flowy.App.Canvas.Anim.WaitsOnFrames = true; // and a pause between steps is made of frames, which a test can pump
    }

    /// <summary>
    /// The app's waits (the double-click window, a notice that goes by itself) run on a clock the tests move by hand: none ends because the machine was slow to get
    /// to the next line. A test that needs one to end says how long passes (<see cref="Pass"/>).
    /// </summary>
    [ModuleInitializer]
    public static void ManualClock()
    {
        Later.Manual = new ManualClock();
        Control.LoadedEvent.AddClassHandler<ReaderView>((reader, _) =>
        {
            lock (s_readers) s_readers.Add(new WeakReference<ReaderView>(reader));
        });
    }

    private static readonly List<WeakReference<ReaderView>> s_readers = [];

    /// <summary>
    /// FLOWY_TEST_SLOW=1 runs the tests as the slowest machine would: at every <c>Settle</c> each wait under way ends and each reader is drawn again, which is what
    /// lands between two lines of a test when the machine is busy. The usual run is the other end, where nothing lands that the test did not ask for. A test that
    /// passes in one and fails in the other has found state that a late timer or a redraw throws away.
    /// </summary>
    internal static bool Slow { get; } = Environment.GetEnvironmentVariable("FLOWY_TEST_SLOW") == "1";

    /// <summary>Time passes: the waits due within <paramref name="milliseconds"/> end, and what they posted runs.</summary>
    internal static void Pass(double milliseconds)
    {
        Later.Manual!.Advance(milliseconds);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The end of every <c>Settle</c>: nothing in the usual run, and in the slow one (<see cref="Slow"/>) what a slow machine lets land here.</summary>
    internal static void Late()
    {
        if (!Slow) return;
        Later.Manual!.RunAll();
        Dispatcher.UIThread.RunJobs();
        List<ReaderView> readers = [];
        lock (s_readers)
            foreach (var weak in s_readers)
                if (weak.TryGetTarget(out var reader)) readers.Add(reader);
        foreach (var reader in readers)
            if (TopLevel.GetTopLevel(reader) is not null) reader.DrawAgain();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>How many tests have started on a fresh clock.</summary>
    internal static int Freshened { get; private set; }

    /// <summary>A test starts with no wait and no reader left over from the one before it.</summary>
    internal static void Fresh()
    {
        Freshened++;
        Later.Manual?.Clear();
        lock (s_readers) s_readers.Clear();
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = true });

    /// <summary>The flow card after a layout pass: most of the card sits in a scroll box, which makes its content only when it is measured.</summary>
    internal static PlayerCard Laid(this PlayerCard card)
    {
        card.UpdateLayout();
        return card;
    }
}

/// <summary>Every test starts on a fresh clock (<see cref="TestApp.Fresh"/>).</summary>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class FreshClockAttribute : BeforeAfterTestAttribute
{
    public override void Before(MethodInfo methodUnderTest, IXunitTest test) => TestApp.Fresh();

    /// <summary>A test that turned motion on, or put the animations on a clock of its own, and failed before it put them back leaves neither to the next test.</summary>
    public override void After(MethodInfo methodUnderTest, IXunitTest test)
    {
        Environment.SetEnvironmentVariable("FLOWY_REDUCE_MOTION", "1");
        Flowy.App.Canvas.Anim.TestClock = null;
    }
}
