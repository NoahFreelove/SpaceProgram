using System;
using System.Numerics;
using Game.Core.Vehicles;
using Game.Craft;

namespace Game.Client.Ui;

/// <summary>Line icons for kinds of parts and for what a stage does to them.</summary>
internal static class PartIcons
{
    internal static PartKind KindOf(StageAct act) => act switch
    {
        StageAct.Separate => PartKind.Decoupler, StageAct.ReleaseSide => PartKind.RadialDecoupler, StageAct.JettisonFairing => PartKind.Fairing,
        StageAct.OpenParachute => PartKind.Parachute, _ => PartKind.Engine,
    };

    /// <param name="r">Half of the icon's overall size.</param>
    internal static void Draw(Canvas canvas, PartKind kind, Vector2 center, float r, uint color, float weight = 1.4f)
    {
        Vector2 At(float x, float y) => center + new Vector2(x, y) * r;
        void Line(float x0, float y0, float x1, float y1) => canvas.Line(At(x0, y0), At(x1, y1), color, weight);
        void Box(float x0, float y0, float x1, float y1, float round = 0) => canvas.Outline(At(x0, y0), At(x1, y1), color, round * r, weight);
        void Shape(params ReadOnlySpan<Vector2> points) => Trace(points, true);
        void Open(params ReadOnlySpan<Vector2> points) => Trace(points, false);
        void Trace(ReadOnlySpan<Vector2> points, bool closed)
        {
            Span<Vector2> at = stackalloc Vector2[points.Length];
            for (int i = 0; i < points.Length; i++) at[i] = center + points[i] * r; canvas.Path(at, color, weight, closed);
        }
        switch (kind)
        {
            case PartKind.Command: Shape(new(-.3f, -.85f), new(.3f, -.85f), new(.8f, .75f), new(-.8f, .75f));
            canvas.Ring(At(0, .05f), r * .24f, color, weight); break;
            case PartKind.Tank: Box(-.55f, -.9f, .55f, .9f, .25f); Line(-.55f, .1f, .55f, .1f); break;
            case PartKind.Engine:
                Box(-.3f, -.9f, .3f, -.45f);
                Shape(new(-.22f, -.45f), new(.22f, -.45f), new(.45f, .1f), new(.72f, .85f), new(-.72f, .85f), new(-.45f, .1f));
                break;
            case PartKind.SolidBooster: Shape(new(0, -.95f), new(.38f, -.5f), new(.38f, .55f), new(-.38f, .55f), new(-.38f, -.5f));
            Line(-.2f, .6f, -.38f, .95f); Line(.2f, .6f, .38f, .95f); break;
            case PartKind.Decoupler:
                Line(-.8f, -.16f, .8f, -.16f); Line(-.8f, .16f, .8f, .16f);
                Open(new(-.32f, -.55f), new(0, -.9f), new(.32f, -.55f));
                Open(new(-.32f, .55f), new(0, .9f), new(.32f, .55f)); break;
            case PartKind.RadialDecoupler:
                Line(-.16f, -.8f, -.16f, .8f); Line(.16f, -.8f, .16f, .8f);
                Open(new(-.55f, -.32f), new(-.9f, 0), new(-.55f, .32f));
                Open(new(.55f, -.32f), new(.9f, 0), new(.55f, .32f)); break;
            case PartKind.Parachute:
                canvas.Arc(At(0, -.05f), r * .85f, MathF.PI, 2 * MathF.PI, color, weight); Line(-.85f, -.05f, .85f, -.05f);
                Line(-.85f, -.05f, 0, .9f); Line(.85f, -.05f, 0, .9f); Line(0, -.05f, 0, .9f); break;
            case PartKind.Fairing:
                Open(new(-.25f, -.85f), new(-.72f, -.2f), new(-.78f, .85f), new(-.3f, .85f));
                Open(new(.25f, -.85f), new(.72f, -.2f), new(.78f, .85f), new(.3f, .85f)); break;
            case PartKind.NoseCone: Shape(new(0, -.9f), new(.45f, 0), new(.6f, .8f), new(-.6f, .8f), new(-.45f, 0)); break;
            case PartKind.Fins: Line(-.55f, -.9f, -.55f, .9f); Shape(new(-.55f, -.5f), new(.7f, .35f), new(.7f, .85f), new(-.55f, .6f)); break;
            case PartKind.HeatShield: canvas.Arc(At(0, -.75f), r * 1.35f, .22f * MathF.PI, .78f * MathF.PI, color, weight * 1.8f);
            Line(-.85f, .1f, .85f, .1f); break;
            case PartKind.Rcs: Icons.Draw(canvas, Icon.Rcs, center, r, color, weight); break;
            case PartKind.ReactionWheel: canvas.Ring(center, r * .8f, color, weight);
            canvas.Ring(center, r * .22f, color, weight); Line(-.8f, 0, -.22f, 0); Line(.22f, 0, .8f, 0);
            Line(0, -.8f, 0, -.22f); Line(0, .22f, 0, .8f); break;
            case PartKind.Battery: Box(-.55f, -.7f, .55f, .9f, .12f); Line(-.2f, -.9f, .2f, -.9f);
            Open(new(.12f, -.4f), new(-.22f, .15f), new(.22f, .15f), new(-.12f, .65f)); break;
            case PartKind.SolarPanel: Box(-.9f, -.55f, .9f, .55f); Line(-.9f, 0, .9f, 0); Line(-.3f, -.55f, -.3f, .55f); Line(.3f, -.55f, .3f, .55f); break;
            case PartKind.Light: Icons.Draw(canvas, Icon.Light, center, r, color, weight); break;
            case PartKind.Antenna: canvas.Arc(At(.35f, -.35f), r * .85f, .5f * MathF.PI, MathF.PI, color, weight);
            Line(-.25f, .25f, .45f, -.45f); canvas.Disc(At(.5f, -.5f), weight * 1.2f, color); Line(-.25f, .25f, -.55f, .9f);
            Line(-.8f, .9f, .1f, .9f); break;
            case PartKind.Science: Open(new(-.25f, -.85f), new(-.25f, -.2f), new(-.7f, .8f), new(.7f, .8f), new(.25f, -.2f), new(.25f, -.85f));
            Line(-.4f, -.85f, .4f, -.85f); Line(-.48f, .3f, .48f, .3f); break;
            case PartKind.LandingGear: Icons.Draw(canvas, Icon.Gear, center, r, color, weight); break;
            case PartKind.LandingLeg: Line(-.5f, -.9f, -.5f, .1f); Line(-.5f, -.6f, .55f, .75f); Line(-.5f, .1f, .1f, .15f); Line(.2f, .85f, .9f, .85f); break;
            case PartKind.Adapter: Shape(new(-.4f, -.7f), new(.4f, -.7f), new(.85f, .7f), new(-.85f, .7f)); break;
            case PartKind.DockingPort:
                Line(-.8f, -.95f, -.8f, -.28f); Line(.8f, -.95f, .8f, -.28f); Line(-.8f, -.28f, .8f, -.28f); Line(-.8f, .28f, .8f, .28f);
                Line(-.8f, .28f, -.8f, .95f); Line(.8f, .28f, .8f, .95f); Line(-.35f, -.28f, -.35f, .28f); Line(.35f, -.28f, .35f, .28f); break;
            default: Box(-.7f, -.7f, .7f, .7f); Line(-.7f, -.7f, .7f, .7f); Line(-.7f, .7f, .7f, -.7f); break;
        }
    }
}
