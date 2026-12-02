using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Flowy.App;

/// <summary>
/// Where the keyboard is, and giving it back when what held it goes (a panel closes, a list is drawn again, a box is put away). Code focus is silent: it
/// draws no ring and opens no tooltip, so only a reader who had come in with Tab or the arrows is put back where they were.
/// </summary>
internal static class KeyboardFocus
{
    /// <summary>The element that has the keyboard, or null.</summary>
    internal static IInputElement? Held(Visual at) => TopLevel.GetTopLevel(at)?.FocusManager?.GetFocusedElement();

    /// <summary>Whether the keyboard is on <paramref name="inside"/> or on something in it.</summary>
    internal static bool Within(Visual inside) => Held(inside) is Visual held && (ReferenceEquals(held, inside) || inside.IsVisualAncestorOf(held));

    /// <summary>
    /// Once what held the keyboard has gone, gives it to <paramref name="target"/>, unless the reader (or other code) put it somewhere else meanwhile. Posted, so the
    /// control that closed is out of the tree first.
    /// </summary>
    internal static void HandBack(Control target) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (Held(target) is null or Visual { IsEffectivelyVisible: false }) target.Focus();
        });

    /// <summary>
    /// Before <paramref name="root"/> is drawn again: notes the control in it that has the keyboard. Call what comes back after the redraw. If the redraw made that
    /// control again (the old one has left the tree and nothing else took the keyboard), the new one gets it the way the old one had it: with its ring when Tab or an
    /// arrow had brought the reader there, silently otherwise, and a text box with its caret. A redraw comes at a moment nobody chose (a file changed, work ended
    /// late), and without this the keys of a reader in the middle of a panel went to nobody. Null when the keyboard is on <paramref name="root"/> itself or outside it.
    /// </summary>
    internal static Action? Keep(Visual root)
    {
        if (Held(root) is not Control held || !root.IsVisualAncestorOf(held)) return null;
        var like = Like(held, root);
        var nth = Alike(root, like).TakeWhile(c => !ReferenceEquals(c, held)).Count();
        var tabbed = held.Classes.Contains(":focus-visible");
        var caret = held is TextBox box ? (box.CaretIndex, box.SelectionStart, box.SelectionEnd) : ((int, int, int)?)null;
        return () => Dispatcher.UIThread.Post(() =>
        {
            if (held.IsAttachedToVisualTree()) return; // not made again: wherever the keyboard is now, the redraw did not take it
            if (Held(root) is Visual { IsEffectivelyVisible: true } taken && !ReferenceEquals(taken, TopLevel.GetTopLevel(root))) return; // put somewhere on purpose
            if (Alike(root, like).ElementAtOrDefault(nth) is not { Focusable: true, IsEffectivelyVisible: true, IsEffectivelyEnabled: true } again) return;
            again.Focus(tabbed ? NavigationMethod.Tab : NavigationMethod.Unspecified);
            if (again is TextBox typed && caret is var (at, from, to) && at <= (typed.Text?.Length ?? 0))
            {
                typed.CaretIndex = at;
                typed.SelectionStart = from;
                typed.SelectionEnd = to;
            }
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// What makes a control the same one after a redraw: its type, its name, its words, and the panels of the app it is in (so a Close button of one panel is never
    /// taken for the Close button of another).
    /// </summary>
    private static string Like(Control control, Visual root)
    {
        var words = control is ContentControl { Content: string text } ? text : control is TextBlock block ? block.Text ?? string.Concat(block.Inlines?.OfType<Run>().Select(r => r.Text) ?? []) : "";
        var inside = string.Join('>', control.GetVisualAncestors().TakeWhile(a => !ReferenceEquals(a, root)).Where(a => a.GetType().Namespace?.StartsWith("Flowy.") == true).Select(a => a.GetType().Name));
        return $"{control.GetType().FullName}{AutomationProperties.GetName(control)}{words}{inside}";
    }

    private static IEnumerable<Control> Alike(Visual root, string like)
    {
        var type = like[..like.IndexOf('')];
        return root.GetVisualDescendants().OfType<Control>().Where(c => c.GetType().FullName == type && Like(c, root) == like);
    }
}
