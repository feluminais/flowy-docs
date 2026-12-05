using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Flowy.App.Canvas;
using Flowy.Core;

namespace Flowy.App;

/// <summary>
/// The key at the foot of the canvas for the kinds of connection: one swatch for each kind the lines on show are drawn as, in the order of the list, with its name beside it.
/// The swatch is the real drawing (<see cref="LookSwatch"/>: the pattern and the marks, in the kind's colour for the theme showing).
/// The twin of KindKey in ui/src/kinds.tsx. After the kinds come, where the canvas draws them, a trunk ("Stacked lines") and a lane
/// a step plays on among others of its pair ("In use"). Nothing when there is none of these.
/// </summary>
internal static class KindKeyView
{
    /// <summary>The words beside the swatches, in order.</summary>
    public static List<string> Words(IReadOnlyList<string> kinds, bool plain = false, bool stacked = false, bool inUse = false)
    {
        var words = kinds.Select(Kinds.NameOf).ToList();
        if (stacked) words.Add(Lanes.KeyStacked);
        if (inUse) words.Add(Lanes.KeyInUse);
        return words;
    }

    /// <summary>The key for these items, or null when there are none. When <paramref name="onPick"/> is given, clicking a kind isolates its lines on the canvas.</summary>
    public static Control? Of(IReadOnlyList<string> kinds, bool plain = false, bool stacked = false, bool inUse = false, string? picked = null, Action<string?>? onPick = null)
    {
        if (kinds.Count == 0 && !stacked && !inUse) return null;
        if (onPick is null)
        {
            var items = kinds.Select(id => ((Control Swatch, string Label)?)(new LookSwatch(Kinds.LookOfKind(id)), Kinds.NameOf(id))).ToList();
            if (stacked) items.Add((new TrunkSwatch(), Lanes.KeyStacked));
            if (inUse) items.Add((new LookSwatch(null, inUse: true), Lanes.KeyInUse));
            return KeyRow.Of([.. items]);
        }
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        foreach (var id in kinds)
        {
            var kindId = id;
            var label = new TextBlock { Text = Kinds.NameOf(id), FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            if (picked == id) label.FontWeight = Avalonia.Media.FontWeight.SemiBold;
            else label.Classes.Add("muted");
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { new LookSwatch(Kinds.LookOfKind(id)), label } };
            var btn = new Button { Content = content, Classes = { "kindbtn" }, Margin = new Thickness(0, 0, 14, 6) };
            if (picked == id) btn.Classes.Add("pressed");
            btn.Click += (_, _) => onPick(picked == kindId ? null : kindId);
            row.Children.Add(btn);
        }
        if (stacked) row.Children.Add(Cell(new TrunkSwatch(), Lanes.KeyStacked));
        if (inUse) row.Children.Add(Cell(new LookSwatch(null, inUse: true), Lanes.KeyInUse));
        return row;
    }

    private static Control Cell(Control swatch, string label)
    {
        var text = new TextBlock { Text = label, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        text.Classes.Add("muted");
        return new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Margin = new Thickness(0, 0, 14, 6), Children = { swatch, text } };
    }
}
