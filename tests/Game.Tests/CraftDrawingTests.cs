using System;
using System.Linq;
using System.Numerics;
using Game.Client.Screens.Centre;
using Game.Core.Vehicles;
using Game.Craft;
using Xunit;

namespace Game.Tests;

/// <summary>The blueprints of the drawing office against the shapes they stand for.</summary>
public class CraftDrawingTests
{
    private static readonly (string Id, CraftLoadout Craft)[] Stock = [.. PartCatalog.StockCrafts(TestWorld.Content).Select(d => (d.Id, new PartCatalog(TestWorld.Content).Build(d)))];

    /// <summary>From the left edge of a line to its right one at one height.</summary>
    private static float Across(Vector2[] line, float y)
    {
        float low = float.MaxValue, high = float.MinValue;
        for (int i = 0; i < line.Length; i++)
        {
            Vector2 a = line[i], b = line[(i + 1) % line.Length]; if (a.Y > y == b.Y > y) continue;
            float x = a.X + (b.X - a.X) * (y - a.Y) / (b.Y - a.Y); low = Math.Min(low, x); high = Math.Max(high, x);
        }
        return Math.Max(0, high - low);
    }

    [Fact]
    public void A_tank_is_drawn_as_a_tank_and_not_as_a_scribble()
    {
        int tanks = 0;
        foreach (var (id, craft) in Stock)
            foreach (var (kind, line) in CraftDrawing.Of(craft).Lines.Where(l => l.Kind is PartKind.Tank or PartKind.SolidBooster))
            {
                float bottom = line.Min(p => p.Y), top = line.Max(p => p.Y), width = line.Max(p => p.X) - line.Min(p => p.X); tanks++;
                // Between its ends the hull has a width of its own; a line that jumps in and out has not.
                var across = Enumerable.Range(0, 60).Select(i => Across(line, bottom + (top - bottom) * (.3f + i * .4f / 60))).ToArray();
                Assert.True(across.Min() > .6f * width, $"{id}, {kind}: {across.Min():F2} m across at one height and {width:F2} m at another.");
            }
        Assert.True(tanks > 40);
    }

    [Fact]
    public void A_drawing_is_as_large_as_its_craft()
    {
        foreach (var (_, craft) in Stock)
        {
            var drawing = CraftDrawing.Of(craft); float tall = drawing.High.Y - drawing.Low.Y;
            Assert.InRange(tall, craft.Parts.Max(p => p.Pose.Position.Y) - craft.Parts.Min(p => p.Pose.Position.Y), 200);
            Assert.All(drawing.Lines, l => Assert.True(l.Line.Length <= CraftDrawing.MostPoints));
        }
    }
}
