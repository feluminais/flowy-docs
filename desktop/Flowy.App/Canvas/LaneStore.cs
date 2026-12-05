using Avalonia.Media;
using Flowy.Core;
using CorePt = Flowy.Core.Pt;
using CoreRect = Flowy.Core.Rect;

namespace Flowy.App.Canvas;

/// <summary>A shape at one end of a lane: its id, where it is, and the outline the lane meets.</summary>
internal sealed record LaneEnd(string Id, CoreRect Rect, double[]? Edge);

/// <summary>How a pose is told from another in the store's keys. Poses come from a clock and change every frame, so the numbers are cut to 32 steps: a pose that is nearly another one shares its path, and a scrub does not fill the store with one lane for each frame.</summary>
internal static class LanePoseKeys
{
    internal static string Bucket(this LanePose pose) => pose.IsRest ? "" : $"{Math.Round(pose.S * 32)}:{string.Join(',', pose.Lam.Select(l => Math.Round(l * 32)))}";
}

/// <summary>
/// A lane: the path from the first shape to the second as the core makes it (its data, its label's place, where it ends), and that path parsed once. A lane that is one of several of its
/// pair also has the points it is made of, for the pointer to be asked which lane it is on.
/// </summary>
internal sealed record Lane(LinePath Path, StreamGeometry Geometry, IReadOnlyList<CorePt>? Points = null);

/// <summary>
/// The lane store: the one place in the desktop app that makes the path of a line between two shapes. The line itself, its label, the pipe a step runs
/// along, the stream of an open channel, the marks of a group and the dots of a load all ask it, so they cannot disagree about where a line is. It is the
/// twin of <c>lanes</c> in <c>ui/src/lanes.ts</c>.
///
/// A lane is asked for by its strand id (the id of the line the reader draws: an edge's id, or the pair's own id where the caller has no other), the style
/// of lines, the shapes at its two ends, a pose and, for a line that is one of several of its pair, its slot. The answer stays the same object while the shapes stay where they are,
/// so a layer that asks on every draw gets the same lane back and has nothing new to work out, and the path is parsed into a geometry once, not on every frame.
///
/// A line that is one of several of a pair (it has a slot of two lanes or more, or is a line of an open trunk, see <see cref="Strand"/>) is a lane beside the others, in the project's line style (straight, curved or
/// right-angled; a pair whose shapes do not face each other with room between them has straight lanes in every style); a line that is alone between its two shapes is drawn as it always was. A pose says how far the lanes of its pair are spread, and which are lit; a lone line has nothing to spread, so every pose gives its rest path.
///
/// One store belongs to one canvas and is used from the UI thread only.
/// </summary>
internal sealed class LaneStore
{
    /// <summary>How a slot is told from another in the store's keys: its place among the lanes, where the trunks are and how many lines each lane holds (a trunk that is open fans out into several).</summary>
    private static string SlotKey(LaneSlot slot) =>
        $"{slot.Lane}/{slot.Lanes}/{slot.Back}{(slot.Stack is null ? "" : $"/s{string.Join('.', slot.Stack)}")}{(slot.Fan is null ? "" : $"/f{string.Join('.', slot.Fan)}/{slot.Within ?? 0}")}";

    /// <summary>What a lane was worked out from: it stays good for as long as all of this is the same.</summary>
    private sealed record Held(CoreRect A, CoreRect B, double[]? EdgeA, double[]? EdgeB, Lane Lane);

    /// <summary>More lanes than this in one store and it starts again, so a canvas that is made again with new ids many times over does not keep every line it ever drew.</summary>
    internal const int Most = 20000;

    private Dictionary<string, Held> _slots = [];
    private string _orthoKey = "";
    private Dictionary<string, CoreRect> _orthoBoxes = [];
    private Dictionary<string, (string From, string To, OrthoPath Route)> _orthoById = [];
    private Dictionary<string, (string From, string To, OrthoPath Route)> _orthoByPair = [];

    /// <summary>How many lanes the store holds, for the tests.</summary>
    internal int Count => _slots.Count;

    /// <summary>
    /// Pre-route all right-angled lone lines of a view together so ports spread cleanly, boxes are avoided and parallel segments stay separated.
    /// Returns true when the scene changed and routes were recomputed.
    /// </summary>
    public bool SetOrthoScene(IReadOnlyList<OrthoBox> boxes, IReadOnlyList<OrthoEdge> edges)
    {
        var sig = $"{string.Join('|', boxes.Select(b => $"{b.Id}:{b.Rect.X},{b.Rect.Y},{b.Rect.Width},{b.Rect.Height}"))}#{string.Join('|', edges.Select(e => $"{e.Id}:{e.From}>{e.To}"))}";
        if (sig == _orthoKey) return false;
        _orthoKey = sig;
        _orthoBoxes = boxes.ToDictionary(b => b.Id, b => b.Rect, StringComparer.Ordinal);
        var routed = OrthoRoute.RouteOrthogonal(boxes, edges);
        _orthoById = new Dictionary<string, (string, string, OrthoPath)>(StringComparer.Ordinal);
        _orthoByPair = new Dictionary<string, (string, string, OrthoPath)>(StringComparer.Ordinal);
        foreach (var e in edges)
        {
            if (!routed.TryGetValue(e.Id, out var route)) continue;
            var entry = (e.From, e.To, route);
            _orthoById[e.Id] = entry;
            _orthoByPair.TryAdd($"{e.From}\u0001{e.To}", entry);
            _orthoByPair.TryAdd(SceneBuilder.LineId(e.From, e.To), entry);
        }
        foreach (var k in _slots.Keys.Where(k => k.Contains("\u0001angled\u0001", StringComparison.Ordinal)).ToList())
            _slots.Remove(k);
        return true;
    }

    private OrthoPath? OrthoFor(string? strand, LaneEnd from, LaneEnd to)
    {
        if (!_orthoBoxes.TryGetValue(from.Id, out var ba) || !_orthoBoxes.TryGetValue(to.Id, out var bb) || ba != from.Rect || bb != to.Rect)
            return null;
        (string From, string To, OrthoPath Route) entry;
        if (strand is not null && _orthoById.TryGetValue(strand, out var byId)) entry = byId;
        else if (_orthoByPair.TryGetValue($"{from.Id}\u0001{to.Id}", out var byDir)) entry = byDir;
        else if (_orthoByPair.TryGetValue(SceneBuilder.LineId(from.Id, to.Id), out var byPair)) entry = byPair;
        else return null;
        if (entry.From == from.Id && entry.To == to.Id) return entry.Route;
        if (entry.From == to.Id && entry.To == from.Id) return OrthoRoute.BuildOrthoPath(entry.Route.Points.Reverse().ToList());
        return null;
    }

    /// <summary>
    /// The lane for <paramref name="strand"/> (null where the caller has no strand id: the pair's own id, which is also the id of the line the reader draws for the pair) in
    /// <paramref name="style"/> ("straight", "curved" or "angled"), in <paramref name="pose"/>; with a <paramref name="slot"/> of two lanes or more it is the lane it is among them, in <paramref name="style"/>. A line that runs the other way between the same two shapes is another lane: its path starts at the other shape.
    /// </summary>
    public Lane PathFor(string? strand, string style, LaneEnd from, LaneEnd to, LanePose? pose = null, LaneSlot? slot = null)
    {
        var several = Lanes.IsLaned(slot);
        var key = $"{strand ?? SceneBuilder.LineId(from.Id, to.Id)}\u0001{from.Id}\u0001{to.Id}\u0001{style}\u0001{(pose ?? LanePose.Rest).Bucket()}\u0001{(several ? SlotKey(slot!.Value) : "")}";
        if (_slots.TryGetValue(key, out var found) && found.A == from.Rect && found.B == to.Rect && ReferenceEquals(found.EdgeA, from.Edge) && ReferenceEquals(found.EdgeB, to.Edge)) return found.Lane;
        if (_slots.Count >= Most) _slots = [];
        Lane lane;
        if (several)
        {
            var made = Lanes.LaneGeometry(new LaneBox(from.Id, from.Rect, from.Edge), new LaneBox(to.Id, to.Rect, to.Edge), slot!.Value, pose ?? LanePose.Rest, style);
            var path = made.AsLinePath();
            lane = new Lane(path, StreamGeometry.Parse(path.Data), made.Points);
        }
        else if (style == "angled" && OrthoFor(strand, from, to) is { } ortho)
        {
            var path = ortho.AsLinePath();
            lane = new Lane(path, StreamGeometry.Parse(path.Data), ortho.Points);
        }
        else
        {
            var path = LinePaths.Build(style, from.Rect, to.Rect, from.Edge, to.Edge);
            lane = new Lane(path, StreamGeometry.Parse(path.Data));
        }
        _slots[key] = new Held(from.Rect, to.Rect, from.Edge, to.Edge, lane);
        return lane;
    }
}
