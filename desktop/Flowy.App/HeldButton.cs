using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Flowy.App;

/// <summary>
/// The button a person is holding down. A button acts when it is let go, so one that a redraw makes again in between loses its click. What comes at a moment nobody
/// chose (git answered, a file changed, a step's motion ended, Autoplay goes on) waits here until the button is up.
/// </summary>
internal static class HeldButton
{
    private static readonly List<Action> s_waiting = [];
    private static Button? s_held;

    static HeldButton()
    {
        Button.IsPressedProperty.Changed.AddClassHandler<Button>((button, _) =>
        {
            if (button.IsPressed) s_held = button;
            else LetGo(button);
        });
        Button.ClickEvent.AddClassHandler<Button>((button, _) => LetGo(button)); // Space clicks while the button is still pressed, and what the click itself draws must not wait
    }

    /// <summary>Calls <paramref name="then"/> now or, while a button in <paramref name="root"/> is held down, once it is up and its click has done its work.</summary>
    public static void After(Visual root, Action then)
    {
        if (s_held is not { } held || !root.IsVisualAncestorOf(held)) then();
        else if (!s_waiting.Contains(then)) s_waiting.Add(then);
    }

    private static void LetGo(Button button)
    {
        if (!ReferenceEquals(s_held, button)) return;
        s_held = null;
        var waiting = s_waiting.ToList();
        s_waiting.Clear();
        foreach (var then in waiting) Dispatcher.UIThread.Post(then);
    }
}
