using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Game.Client.Visuals;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Screens.Hangar;

/// <summary>Draws what is on the bench: the craft, what is in the hand, and what the pointer is on.</summary>
internal sealed class HangarView(GameServices services) : IDisposable
{
    private static readonly Vector3 Fits = new(.006f, .15f, .055f), Refused = new(.24f, .014f, .008f), Lit = new(.17f, .095f, .02f), Fresh =
        new(.40f, .30f, .14f);
    // Built with the first picture, so that the hangar can also be worked where there is nothing to draw on.
    private HangarScene? _scene;
    private readonly CraftVisuals _craft = new(services) { PaintsInBackground = !services.IsCapture };
    private double _time;

    /// <summary>Part under the pointer, whether in the hall or in a list.</summary>
    internal string? Highlight { get; set; }
    /// <summary>Leave out what is attached to it.</summary>
    internal bool HighlightAlone { get; set; }

    internal void Draw(HangarBench bench, double seconds)
    {
        _time += seconds; var renderer = services.Renderer; (_scene ??= new(services)).Begin(bench.Lens, _time, bench.RadiusOfCraft, Math.Max(3, bench.TopOfCraft), _craft);
        var lit = Highlight is null || HighlightAlone ? null : bench.Editor.Design.Branch(Highlight).Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        foreach (var part in bench.Placed)
        {
            Vec3d offset = bench.Settling(part, out float glow); Vector3 tint = Fresh * glow;
            if (part.Node == Highlight || lit?.Contains(part.Node) == true) tint += Lit * (part.Node == Highlight ? 1 : .45f);
            Draw(part with { Position = part.Position + offset }, tint, 0, Variant(bench.Placed, part));
        }
        // Red or green while it has a place, its own colours while it is only being carried.
        float pulse = .8f + .2f * MathF.Sin((float)_time * 6);
        Vector3 mark = bench.Snap.Where is null ? Vector3.Zero : bench.Snap.Fits ? Fits * pulse : Refused * pulse;
        foreach (var part in bench.HeldParts) Draw(part, mark, bench.Snap.Where is null ? 0 : .55f, Variant(bench.HeldParts, part));
        renderer.EndFrame();
    }

    /// <param name="wash">How much of a part's own colour gives way to the tint.</param>
    private void Draw(in PlacedPart part, Vector3 tint, float wash, int variant)
    {
        if (tint == Vector3.Zero) _craft.Restyle = null;
        else
        {
            var over = new Vector4(tint * 2.6f, 1);
            _craft.Restyle = m => m with { BaseColor = Vector4.Lerp(m.BaseColor, over with { W = m.BaseColor.W }, wash), Emissive = m.Emissive + tint };
        }
        _craft.DrawPart(part.Part, new WorldTransform(part.Position, part.Orientation, 1), new PartPresentation(0, Cabin: .55f, Variant: variant));
        _craft.Restyle = null;
    }

    /// <summary>The liveries of stacked tanks alternate, counted from the top as in flight.</summary>
    private static int Variant(IReadOnlyList<PlacedPart> parts, PlacedPart part)
    {
        int above = 0;
        foreach (var p in parts)
            if (ReferenceEquals(p.Part, part.Part) && p.Position.Y > part.Position.Y + .01 && Math.Abs(p.Position.X - part.Position.X)
                + Math.Abs(p.Position.Z - part.Position.Z) < .01)
                above++;
        return above % 3;
    }

    public void Dispose() { _scene?.Dispose(); _craft.Dispose(); }
}
