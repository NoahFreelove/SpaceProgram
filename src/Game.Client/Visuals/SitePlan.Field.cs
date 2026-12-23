using System;
using System.Numerics;

namespace Game.Client.Visuals;

// The small pad that comes in crates: a deck on jacks, four lamps, and what it needs to run for a day. No tower and no trench.
internal sealed partial class SitePlan
{
    /// <summary>From the middle of the deck to its corners, and how far it stands above the ground that was cleared for it, metres.</summary>
    internal const double DeckReach = 11.6, DeckHeight = .55;

    internal void ComposeFieldPad() { Large = Core; Deck(); FieldLamps(); FieldPower(); FieldTanks(); }

    private static Vector3 Around(double r, double y, double a) => V(r * Math.Cos(a), y, r * Math.Sin(a));

    private void Deck()
    {
        const double y = .045, square = 6.1, eighth = Math.PI / 4; double flat = DeckReach * Math.Cos(eighth / 2);
        var steel = Large[SiteFinishes.Steel]; var orange = Large[SiteFinishes.Orange]; var seam = Large[SiteFinishes.Dark];
        // Eight plates round the square launch table. Their edges are where they were bolted together.
        double Outer(double a) { double off = Math.Abs(Math.IEEERemainder(a, eighth)); return flat / Math.Cos(off); }
        double Inner(double a) => square / Math.Max(Math.Abs(Math.Cos(a)), Math.Abs(Math.Sin(a)));
        const int steps = 64;
        for (int i = 0; i < steps; i++)
        {
            double a = (i - 4) * Math.PI * 2 / steps, b = (i - 3) * Math.PI * 2 / steps; var plate = Large[i / 8 % 2 == 0 ? SiteFinishes.Wall : SiteFinishes.Roof]; double rim = .62;
            plate.Quad(Around(Outer(b) - rim, y, b), Around(Outer(a) - rim, y, a), Around(Inner(a), y, a), Around(Inner(b), y, b)); (i / 2 % 2 == 0 ? orange : plate).Quad(Around(Outer(b), y, b), Around(Outer(a), y, a), Around(Outer(a) - rim, y, a), Around(Outer(b) - rim, y, b));
            steel.Quad(Around(Outer(b), y - .34, b), Around(Outer(a), y - .34, a), Around(Outer(a), y, a), Around(Outer(b), y, b));
        }
        for (int i = 0; i < 8; i++)
        {
            double a = (i + .5) * eighth; Vector3 inside = Around(Inner(a), y + .012, a), outside = Around(DeckReach - .06, y + .012, a), side = Around(.05, 0, a + Math.PI / 2); seam.Quad(outside - side, outside + side, inside + side, inside - side);
            // A jack under every corner.
            Vector3 foot = Around(DeckReach + .55, -DeckHeight - .1, a); steel.Beam(Around(DeckReach - .5, -.2, a), Around(DeckReach + .55, -.2, a), .22, .18); steel.Rod(foot, foot + V(0, DeckHeight + .3, 0), .085, 10); orange.Rod(foot + V(0, .26, 0), foot + V(0, .5, 0), .13, 10); steel.Rod(foot - V(0, .5, 0), foot + V(0, .16, 0), .42, 14);
        }
        foreach (double r in new[] { 7.6, 9.4 }) for (int i = 0; i < 4; i++) { double a = i * Math.PI / 2; steel.Beam(Around(r, -.32, a - .5), Around(r, -.32, a + .5), .2, .3); }
        // Steps on the side of the crates.
        for (int i = 0; i < 3; i++) steel.Box(-flat - .35 - i * .32, -flat - .02 - i * .32, y - .16 - i * .19, y - .11 - i * .19, -.8, .8);
    }

    private void FieldLamps()
    {
        var steel = Large[SiteFinishes.Steel]; var glow = Large[SiteFinishes.Lamp, SectionGlow.Lamp]; var box = Large[SiteFinishes.YellowPaint];
        for (int i = 0; i < 4; i++)
        {
            double a = Math.PI / 4 + i * Math.PI / 2 + .39; Vector3 foot = Around(DeckReach - .5, 0, a), top = foot + V(0, 4.6, 0), inwards = Around(-1, 0, a), across = Around(1, 0, a + Math.PI / 2); steel.Rod(foot, top, .07, 8, .05); steel.Rod(foot + V(0, 1.5, 0), foot - inwards * .42f + across * .5f, .03, 5); steel.Rod(foot + V(0, 1.5, 0), foot - inwards * .42f - across * .5f, .03, 5);
            foreach (int s in new[] { -1, 1 })
            {
                Vector3 head = top + across * (.34f * s), face = Vector3.Normalize(inwards + V(0, -.45, 0)), up = Vector3.Cross(across, face); box.Beam(head - face * .14f, head + face * .06f, .5, .36, up); glow.Beam(head + face * .06f, head + face * .09f, .42, .28, up);
            }
            steel.Beam(top - across * .6f, top + across * .6f, .07, .07); Lamps.Add(top + inwards * .3f);
        }
    }

    /// <summary>A crate that makes power, its solar wing, and the cable to the pad.</summary>
    private void FieldPower()
    {
        const double x = -16.2, z = -3.4; double y = Math.Max(Ground(x - 1.3, z), Ground(x + 1.3, z)) + .22; var white = Large[SiteFinishes.WhiteTank]; var steel = Large[SiteFinishes.Steel]; var dark = Large[SiteFinishes.Dark];
        white.Box(x - 1.2, x + 1.2, y, y + 1.9, z - 1.7, z + 1.7); Large[SiteFinishes.Orange].Box(x - 1.215, x + 1.215, y + 1.35, y + 1.6, z - 1.715, z + 1.715); dark.Box(x + 1.2, x + 1.23, y + .2, y + 1.2, z - 1.3, z - .2);
        foreach (int s in new[] { -1, 1 }) { steel.Box(x - 1.35, x + 1.35, y - 1.2, y, z + s * 1.25 - .12, z + s * 1.25 + .12); steel.Box(x - 1.23, x + 1.23, y, y + 1.93, z + s * 1.7 - .05, z + s * 1.7 + .05); }
        // The wing stands off to one side and leans towards the equator's noon.
        double wx = x - .4, wz = z - 5.2, wy = Ground(wx, wz); Vector3 mid = V(wx, wy + 1.7, wz), along = V(1, 0, 0), lean = Vector3.Normalize(V(0, .75, .66)), front = Vector3.Cross(along, lean); if (front.Y < 0) front = -front;
        Large[SiteFinishes.Navy].Beam(mid - along * 2.6f, mid + along * 2.6f, 2.3, .05, front); for (int i = 0; i <= 4; i++) white.Beam(mid + along * (-2.6f + i * 1.3f) - lean * 1.17f + front * .03f, mid + along * (-2.6f + i * 1.3f) + lean * 1.17f + front * .03f, .05, .03, front);
        foreach (int s in new[] { -1, 1 }) steel.Rod(V(wx + s * 1.8, wy - .8, wz), mid + along * (1.8f * s), .06, 8);
        steel.Rod(V(x - .8, y + 1.9, z + 1.2), V(x - .8, y + 5.6, z + 1.2), .03, 6, .012); Beacons.Add(V(x - .8, y + 5.7, z + 1.2)); dark.Pipe([V(x + 1.1, y + .5, z + .6), V(x + 1.9, Ground(x + 1.9, z + .8) + .05, z + .8), V(-13.2, Ground(-13.2, -2) - .2, -2), V(-DeckReach + 1.2, -.3, -1.6)], .06, 7);
        dark.Pipe([V(wx + 1.4, wy + .9, wz), V(wx + 1.2, wy + .05, wz + 1.6), V(x + .4, y + .3, z - 1.6)], .035, 6);
    }

    /// <summary>What was left over after the tanks were filled.</summary>
    private void FieldTanks()
    {
        var steel = Large[SiteFinishes.Steel]; var white = Large[SiteFinishes.WhiteTank];
        for (int i = 0; i < 2; i++)
        {
            double x = -15.4 + i * .5, z = 3.2 + i * 2.6, y = Ground(x, z) + 1.25; white.Sphere(V(x, y, z), .95, 28); Large[i == 0 ? SiteFinishes.Orange : SiteFinishes.Navy].Rod(V(x, y - .09, z), V(x, y + .09, z), .965, 32);
            for (int k = 0; k < 4; k++) { double a = Math.PI / 4 + k * Math.PI / 2; steel.Rod(V(x + .85 * Math.Cos(a), y - 2, z + .85 * Math.Sin(a)), V(x + .75 * Math.Cos(a), y - .1, z + .75 * Math.Sin(a)), .05, 6); }
            white.Pipe([V(x + .9, y - .3, z), V(x + 1.6, y - 1.1, z - .3), V(-DeckReach - .8, -.35, 1.6 + i * .4), V(-DeckReach + 1.2, -.3, 1.4 + i * .4)], .07, 8);
        }
    }
}
