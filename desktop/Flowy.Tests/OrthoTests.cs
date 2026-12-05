using System.Text.Json.Nodes;
using Flowy.Core;
using Xunit;

namespace Flowy.Tests;

public class OrthoTests
{
    private static JsonObject Fixture() => JsonNode.Parse(File.ReadAllText(Path.Combine(Repo.Root, "desktop", "fixtures", "expected", "ortho.json")))!.AsObject();

    [Fact]
    public void Constants_match_typescript()
    {
        var c = Fixture()["constants"]!.AsObject();
        Assert.Equal(OrthoRoute.PortPitch, c["PORT_PITCH"]!.GetValue<double>());
        Assert.Equal(OrthoRoute.PortMargin, c["PORT_MARGIN"]!.GetValue<double>());
        Assert.Equal(OrthoRoute.BoxPad, c["BOX_PAD"]!.GetValue<double>());
        Assert.Equal(OrthoRoute.Stub, c["STUB"]!.GetValue<double>());
        Assert.Equal(OrthoRoute.TrackGap, c["TRACK_GAP"]!.GetValue<double>());
        Assert.Equal(OrthoRoute.BoxClearance, c["BOX_CLEARANCE"]!.GetValue<double>());
        Assert.Equal(OrthoRoute.CornerRadius, c["CORNER_RADIUS"]!.GetValue<double>());
    }

    [Fact]
    public void BuildOrthoPath_matches_typescript()
    {
        foreach (var node in Fixture()["polylines"]!.AsArray())
        {
            var entry = node!.AsObject();
            var input = entry["input"]!.AsArray().Select(p => new Pt(p!["x"]!.GetValue<double>(), p!["y"]!.GetValue<double>())).ToList();
            var expected = entry["result"]!.AsObject();
            var actual = OrthoRoute.BuildOrthoPath(input);
            Assert.Equal(expected["path"]!.GetValue<string>(), actual.Path);
            Assert.Equal(expected["x"]!.GetValue<double>(), actual.X);
            Assert.Equal(expected["y"]!.GetValue<double>(), actual.Y);
            var expectedPts = expected["points"]!.AsArray().Select(p => new Pt(p!["x"]!.GetValue<double>(), p!["y"]!.GetValue<double>())).ToList();
            Assert.Equal(expectedPts, actual.Points);
        }
    }

    [Fact]
    public void Routed_scenes_match_typescript_bit_for_bit()
    {
        foreach (var node in Fixture()["scenes"]!.AsArray())
        {
            var scene = node!.AsObject();
            var name = scene["name"]!.GetValue<string>();
            var boxes = scene["boxes"]!.AsArray().Select(b =>
            {
                var o = b!.AsObject();
                var shape = o["shape"]?.GetValue<string>();
                var edge = shape is not null ? LookData.Shapes[shape].Edge : null;
                return new OrthoBox(
                    o["id"]!.GetValue<string>(),
                    new Rect(o["x"]!.GetValue<double>(), o["y"]!.GetValue<double>(), o["width"]!.GetValue<double>(), o["height"]!.GetValue<double>()),
                    edge);
            }).ToList();
            var edges = scene["edges"]!.AsArray().Select(e =>
            {
                var o = e!.AsObject();
                return new OrthoEdge(o["id"]!.GetValue<string>(), o["from"]!.GetValue<string>(), o["to"]!.GetValue<string>());
            }).ToList();

            var routed = OrthoRoute.RouteOrthogonal(boxes, edges);
            foreach (var rNode in scene["routes"]!.AsArray())
            {
                var r = rNode!.AsObject();
                var id = r["id"]!.GetValue<string>();
                Assert.True(routed.TryGetValue(id, out var actual), $"scene {name}: missing edge {id}");
                Assert.Equal(r["path"]!.GetValue<string>(), actual!.Path);
                Assert.Equal(r["x"]!.GetValue<double>(), actual.X);
                Assert.Equal(r["y"]!.GetValue<double>(), actual.Y);
                var expectedPts = r["points"]!.AsArray().Select(p => new Pt(p!["x"]!.GetValue<double>(), p!["y"]!.GetValue<double>())).ToList();
                Assert.Equal(expectedPts, actual.Points);
                // Must also convert cleanly into a LinePath with valid arrowheads.
                var lp = actual.AsLinePath();
                Assert.Equal(actual.Path, lp.Data);
            }
        }
    }
}
