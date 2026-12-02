using Avalonia.Threading;

namespace Flowy.App;

/// <summary>
/// Work that happens after a time: the wait before a click on a box opens its panel, a notice that goes by itself, a button that turns back. Every such wait goes
/// through here, so the tests can put them on a clock they move by hand (<see cref="Manual"/>): on the wall clock, whether the wait is over when a test looks
/// depends on how fast the machine is. Animations have their own clock (<see cref="Canvas.Anim"/>).
/// </summary>
internal static class Later
{
    /// <summary>The tests' clock. While it is set no wait ends by itself: it ends when the test moves the clock past it.</summary>
    internal static ManualClock? Manual { get; set; }

    /// <summary>Calls <paramref name="done"/> on the UI thread after <paramref name="milliseconds"/>. Disposing the result cancels it.</summary>
    public static IDisposable After(double milliseconds, Action done)
    {
        if (Manual is { } manual) return manual.Add(milliseconds, done);
        DispatcherTimer? timer = null;
        timer = new DispatcherTimer(TimeSpan.FromMilliseconds(Math.Max(1, milliseconds)), DispatcherPriority.Normal, (_, _) =>
        {
            timer!.Stop();
            done();
        });
        timer.Start();
        return new Stopper(timer);
    }

    private sealed class Stopper(DispatcherTimer timer) : IDisposable
    {
        public void Dispose() => timer.Stop();
    }
}

/// <summary>A clock a test moves by hand, and the waits that are due on it.</summary>
internal sealed class ManualClock
{
    private readonly List<Wait> _waits = [];
    private double _now;
    private long _order;

    /// <summary>How many waits have not ended yet.</summary>
    internal int Pending
    {
        get
        {
            lock (_waits) return _waits.Count;
        }
    }

    internal IDisposable Add(double milliseconds, Action done)
    {
        var wait = new Wait(this, _now + Math.Max(0, milliseconds), _order++, done);
        lock (_waits) _waits.Add(wait);
        return wait;
    }

    /// <summary>Time passes: every wait due within <paramref name="milliseconds"/> ends, in the order they are due, and so do the ones those start if they are due too.</summary>
    internal void Advance(double milliseconds)
    {
        var until = _now + milliseconds;
        while (Next(until) is { } wait)
        {
            _now = Math.Max(_now, wait.Due);
            wait.Done();
        }
        _now = until;
    }

    /// <summary>
    /// As long passes as it takes for every wait to end, the ones they start too: what a slow machine does between two lines of a test. A wait that starts itself
    /// again would never be done, so it stops after <paramref name="most"/>.
    /// </summary>
    internal void RunAll(int most = 100)
    {
        for (var i = 0; i < most && Next(double.PositiveInfinity) is { } wait; i++)
        {
            _now = Math.Max(_now, wait.Due);
            wait.Done();
        }
    }

    /// <summary>Forgets every wait: a test starts with none left over from the one before it.</summary>
    internal void Clear()
    {
        lock (_waits) _waits.Clear();
    }

    private Wait? Next(double until)
    {
        lock (_waits)
        {
            Wait? next = null;
            foreach (var wait in _waits)
                if (wait.Due <= until && (next is null || wait.Due < next.Due || (wait.Due == next.Due && wait.Order < next.Order))) next = wait;
            if (next is not null) _waits.Remove(next);
            return next;
        }
    }

    private void Remove(Wait wait)
    {
        lock (_waits) _waits.Remove(wait);
    }

    private sealed class Wait(ManualClock clock, double due, long order, Action done) : IDisposable
    {
        public double Due => due;

        public long Order => order;

        public Action Done => done;

        public void Dispose() => clock.Remove(this);
    }
}
