using System;
using System.Numerics;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Visuals;

internal static partial class PartModels
{
    /// <summary>A ring that holds hands with its like. In the stack both ends are doors; on a side the collar widens out of the hull.</summary>
    private static void DockingPort(Kit kit, PartShape s)
    {
        double d = s.Diameter, h = s.Height, r = d / 2; int seg = Segments(d);
        if (s.Depth > 0)
        {
            // The part's own +X is the way out; its middle is half way up.
            var outward = MeshKit.Aim(V(s.Depth, h / 2, 0), Vector3.UnitX, Vector3.UnitY); double root = -s.Depth - r * .55;
            At(kit[Finishes.White], outward, k => k.Lathe([(root, r * .70), (-.62 * s.Depth, r * .76), (-.34 * s.Depth, r * .92), (-.12 * s.Depth, r * .95)],
                seg));
            for (int i = 0; i < 4; i++)
            {
                double a = Math.PI / 4 + i * Math.PI / 2;
                At(kit[Finishes.Steel], outward, k => k.Rod(Polar(r * .74, -.95 * s.Depth, a), Polar(r * .95, -.22 * s.Depth, a), .022 * d, 10));
            }
            DockingFace(kit, outward, r, .12 * s.Depth, seg); return;
        }
        double lip = Math.Min(.2 * h, .07);
        kit[Finishes.White].Lathe([(lip, r * .93), (h - lip, r * .93)], seg);
        int braces = Math.Clamp((int)(Math.PI * d / .33), 8, 28);
        for (int i = 0; i < braces; i++)
        {
            double a = Math.PI * 2 * (i + .5) / braces; bool motor = i % 2 == 0;
            kit[motor ? Finishes.DarkSteel : Finishes.White].Patch(_ => r * .93, lip * 1.05, h - lip * 1.05, a - (motor ? .034 : .05) / r,
                a + (motor ? .034 : .05) / r, r * .05, 3);
        }
        DockingFace(kit, Matrix4x4.CreateTranslation(0, (float)h, 0), r, lip, seg);
        DockingFace(kit, Matrix4x4.CreateRotationX(MathF.PI), r, lip, seg);
    }

    /// <summary>The mating face, looking out along +Y from the plane y = 0. Everything stays behind that plane.</summary>
    private static void DockingFace(Kit kit, Matrix4x4 frame, double r, double lip, int seg)
    {
        double deep = Math.Min(.42 * r, .16);
        At(kit[Finishes.Steel], frame, k => k.Lathe([(-lip, r * .93), (-lip, r * .985), (-lip * .8, r), (-lip * .18, r), (0, r * .985), (0, r * .80),
            (-lip * .5, r * .78)], seg));
        At(kit[Finishes.Black], frame, k => k.Lathe([(-lip * .5, r * .78), (-lip * .5, r * .66), (-deep, r * .60), (-deep, r * .45)], seg));
        At(kit[Finishes.White], frame, k => k.Lathe([(-deep, r * .47), (-deep * .86, r * .45), (-deep * .74, r * .26), (-deep * .70, 0)], seg));
        At(kit[Finishes.DarkSteel], frame, k => k.Bolts(Math.Clamp((int)(Math.PI * 2 * r / .16), 12, 60), 0, r * .89, Math.Min(.013, r * .02), axial: true));
        // Three petals catch their opposite numbers and turn the last few degrees out of the approach.
        for (int i = 0; i < 3; i++)
        {
            double a = Front + i * Math.PI * 2 / 3;
            At(kit[Finishes.Titanium], frame, k => k.Patch(_ => r * .64, -deep * .92, -.004, a - .42, a + .42, .03 * r, 6, 1, .5));
            double b = a + Math.PI / 3;
            At(kit[Finishes.Lamp, SectionGlow.Lamp], frame, k => k.Patch(_ => r * .775, -deep * .34, -.008, b - .11, b + .11, .02 * r, 4));
            At(kit[Finishes.Orange], frame, k => k.Patch(_ => r * .69, -deep * .30, -.006, a - .16, a + .16, .012 * r, 3));
        }
        // Marks at the quarters for lining up by eye; the red one is up.
        for (int i = 0; i < 4; i++)
        {
            double a = i * Math.PI / 2;
            At(kit[i == 0 ? Finishes.Red : Finishes.Yellow], frame, k => k.Patch(_ => r, -lip * .78, -lip * .22, a - .05, a + .05, .008 * r, 2));
        }
        At(kit[Finishes.Yellow], frame, k => k.Rod(V(-.12 * r, -deep * .66, 0), V(.12 * r, -deep * .66, 0), .022 * r, 8));
    }
}
