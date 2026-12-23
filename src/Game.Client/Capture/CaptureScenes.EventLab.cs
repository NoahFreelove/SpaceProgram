using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Core;
using Game.Client.Visuals;
using Game.Rendering;

namespace Game.Client.Capture;

/// <summary>Event effects on a hand-made stage, without the hours of simulation that lead up to the real ones.</summary>
internal static partial class CaptureScenes
{
    private const double VisitorMu = 2e12;

    [CaptureGroup]
    private static IEnumerable<CaptureScene> EventLabScenes()
    {
        var costs = new PassCosts();
        CaptureScene Scene(string name, Func<WorldStage, WorldStage> build) => new("lab-" + name, s => build(new WorldStage(s)), (screen, frame) =>
        {
            costs.Note(((WorldStage)screen).Services.Renderer); WorldStage.Report(screen, frame); if (frame == WorldFrames - 1) Console.WriteLine(costs);
        }, WorldFrames);
        WorldStage Hole(WorldStage s, Vec3d at, float gas = .12f, float warmth = 0)
        {
            var before = s.Extra;
            s.Extra = r => { before?.Invoke(r);
                r.DrawDarkMass(new(at, Lensing.HorizonRadius(VisitorMu), new Vec3d(.35, .9, .25).Normalized(), gas, warmth, s.Time / 400)); };
            return s;
        }
        var centre = new Vec3d(.340, -.782, -.518);   // of the Milky Way
        yield return Scene("hole-sky", s => Hole(s.Aim(new(1e5, 2e4, 0), centre * -1.5e6, 120, 20), Vec3d.Zero));
        yield return Scene("hole-near", s => Hole(s.Aim(Vec3d.Zero, new(0, 1.5e5, 1.6e6), 120, 20), Vec3d.Zero));
        yield return Scene("hole-close", s => Hole(s.Aim(new(1e5, 5e4, 0), new(0, 6e4, 5.4e5), 120, 20), Vec3d.Zero));
        yield return Scene("hole-far", s => Hole(s.Aim(Vec3d.Zero, new Vec3d(.45, -.75, -.518).Normalized() * -3e8, 120, 20), Vec3d.Zero));
        yield return Scene("hole-luna", s
            => Hole(s.Add("luna", new(5e5, 1e5, -1.6e6), 200000, height: Cratered(5, 5200, 420, .11), amplitude: 5200).Aim(Vec3d.Zero,
            new(0, 1e5, 2.4e6), 60, 20), Vec3d.Zero));
        yield return Scene("hole-terra",
            s => Hole(s.Add("terra", new(9e5, -2e5, -7e6), 600000, terrain: TerraGround).Aim(Vec3d.Zero, new(0, 3e5, 3.4e6), 70, 20), Vec3d.Zero));
        yield return Scene("hole-sun", s => { var t = s.Add("sun", new(0, 0, -1.36e10), 2.6e8).Aim(Vec3d.Zero, new(0, 0, 9.4e6), 180);
            t.Sun = new(0, 0, -1.36e10); return Hole(t, new(7e4, 4e4, 0)); });
        yield return Scene("hole-night", s => { var t = s.Add("terra", Vec3d.Zero, 600000, terrain: TerraGround).Stand(18, 60, 9000, 40, 24, -32, 40);
            return Hole(t, t.Eye + t.Look.Rotate(new Vec3d(-.05, .02, -1).Normalized()) * 9.4e6); });

        // Nine hundred pieces of a moon that broke up at angle zero, as many days later as asked.
        WorldStage Ring(WorldStage s, double days, string planet = "terra")
        {
            var random = new SplitMix64(5); var at = new (double Angle, double Radius)[900];
            for (int i = 0; i < at.Length; i++) at[i] = (random.NextInRange(-Math.PI, Math.PI), random.NextInRange(5.9e6, 8.7e6));
            double age = days * 21600; var clouds = new RubbleCloud[at.Length]; double widest = 0;
            for (int i = 0; i < at.Length; i++)
            {
                double motion = Math.Sqrt(3.5316e12 / Math.Pow(at[i].Radius, 3)), spread = EventPhysics.ShearedSpread(.012, .016, motion, age),
                    lead = EventPhysics.Lead(at[i].Angle, 0, true);
                widest = Math.Max(widest, spread);
                var (angle, radius) = EventPhysics.Stream(at[i].Angle + motion * age, lead, at[i].Radius, 1.2e7, age, 9000);
                clouds[i] = new((float)(angle % (2 * Math.PI)), (float)radius, (float)spread, 60000, .3f + 1.4f * (float)random.NextUnitDouble());
            }
            Vec3d normal = new Vec3d(.05, 1, .02).Normalized(), side = Vec3d.Cross(normal, Vec3d.UnitZ).Normalized(); var before = s.Extra;
            s.Extra = r => { before?.Invoke(r);
                r.DrawRubble(new(1, planet, normal, side, 5.4e6, 1.25e7, 147000, .08f, (float)EventPhysics.Settled(widest), new(.34f, .32f, .30f)),
                clouds, clouds, 1); };
            return s;
        }
        WorldStage Terra(WorldStage s) => s.Add("terra", Vec3d.Zero, 600000, terrain: TerraGround);
        WorldStage Clear(WorldStage s) { Terra(s); s.Planets[0] = s.Planets[0] with { Appearance = s.Planets[0].Appearance with { Clouds = null } }; return s; }
        int step = 0;
        foreach (double days in new[] { .15, .6, 2, 5, 20, 120 }) {
            double age = days; yield return Scene($"ring-{++step}", s => Ring(Terra(s).Aim(Vec3d.Zero, new(9e6, 7e6, 1.9e7), 60, 20), age)); }
        // A strike seen from thirty kilometres, at dusk or by day, or on Luna from orbit.
        WorldStage Strike(WorldStage s, double seconds, double away, double craterRadius, double heading)
        {
            var body = s.Planets[0]; bool air = body.Appearance.Atmosphere is not null; double gravity = air ? 9.81 : 1.63;
            Vec3d eyeUp = (s.Eye - body.Position).Normalized(), ahead = s.Look.Rotate(-Vec3d.UnitZ);
            ahead = (ahead - eyeUp * Vec3d.Dot(ahead, eyeUp)).Normalized();
            Vec3d up = (eyeUp + ahead * Math.Tan(away / body.Radius)).Normalized(), at = body.Position
                + up * (body.Radius + Math.Max(0, body.HeightAt?.Invoke(body.Orientation.Conjugate().Rotate(up)) ?? 0)),
                along = Vec3d.Cross(up, ahead).Normalized();
            var before = s.Extra;
            s.Extra = r => { before?.Invoke(r); r.DrawScar(WorldEventVisuals.ScarAt(at, up, along, craterRadius, gravity, air, seconds, .37f));
                r.DrawBurst(WorldEventVisuals.BurstAt(at, up, along, craterRadius, gravity, air ? 1.2 : 0, seconds, new(.30f, .26f, .22f), .37f)); };
            return s;
        }
        step = 0;
        foreach (double age in new[] { .4, 2, 6, 15, 40, 120, 400, 1000 }) {
            double t = age; yield return Scene($"strike-{++step}", s => Strike(Terra(s).Stand(4, 33, 300, 90, 11, 24, 210), t, 30000, 800, 0)); }
        step = 0;
        foreach (double age in new[] { .4, 6, 20, 90 }) {
            double t = age; yield return Scene($"strike-dusk-{++step}", s => Strike(Terra(s).Stand(4, 33, 300, 90, 11, -9, 262), t, 30000, 800, 0)); }
        step = 0;
        foreach (double age in new[] { 1.0, 20, 70, 160 }) {
            double t = age; yield return Scene($"strike-luna-{++step}",
            s => Strike(s.Add("luna", Vec3d.Zero, 200000, height: Cratered(5, 5200, 420, .11), amplitude: 5200).Stand(10, 40, 60000, 60, -30, 24, 160),
            t, 90000, 4000, 0)); }
        yield return Scene("strike-orbit", s => Strike(Terra(s).Stand(4, 31, 160000, 60, -34, 38, 200), 90, 190000, 1800, 0));
        yield return Scene("scar", s => Strike(Clear(s).Stand(4, 33, 6000, 90, -28, 34, 200), 40000, 12000, 800, 0));
        yield return Scene("scar-hot", s => Strike(Clear(s).Stand(4, 33, 4000, 90, -28, -4, 200), 2400, 8000, 800, 0));
        step = 0;
        foreach (float damage in new[] { .25f, .5f, .75f, 1 }) {
            float hurt = damage; yield return Scene($"stress-{++step}", s => {
            var t = s.Add("luna", Vec3d.Zero, 200000, height: Cratered(5, 5200, 420, .11), amplitude: 5200).Aim(Vec3d.Zero, new(1.2e5, 1.0e5, 6.2e5),
            70, 10); t.Extra = r => r.DrawTidalStress(new("luna", new Vec3d(1, .25, .3).Normalized(), hurt, .16f * hurt)); return t; }); }
        // A handful of lumps up close, from cold to freshly torn.
        yield return Scene("rocks", s => { var t = Terra(s).Aim(new(1.2e7, 0, 0), new(1.2e7, 9e3, 9e4), 58, 25); t.Extra = r => {
            for (int i = 0; i < 60; i++) { double a = i * 2.39996, d = 9000 * Math.Sqrt(i);
            r.DrawRock(new(new(1.2e7 + d * Math.Cos(a), 9000 * Math.Sin(i * 1.7), d * Math.Sin(a) - 20000),
            QuatD.FromAxisAngle(new Vec3d(Math.Sin(i), 1, Math.Cos(i * 3)).Normalized(), i), 1500 + 6000 * Math.Pow((i * .618) % 1, 3),
            i * .6180339f % 1, i % 5 * 480)); } }; return t; });
        yield return Scene("ring-noon", s => Ring(Clear(s).Stand(1, 31, 40, 95, 32, 48, 200), 120));
        yield return Scene("ring-north", s => Ring(Clear(s).Stand(28.6, 31, 40, 180, 32, 40, 120), 120));
        yield return Scene("ring-dusk", s => Ring(Clear(s).Stand(28.6, 31, 40, 190, 32, -9, 262), 120));
        yield return Scene("ring-midnight", s => Ring(Clear(s).Stand(5, 60, 40, 90, 32, -40, 300), 120));
        yield return Scene("ring-inside", s => { var t = Ring(Terra(s).Aim(Vec3d.Zero, new(3e5, 1.4e5, 7.6e6), 75, 20), 120); return t; });
    }
}
