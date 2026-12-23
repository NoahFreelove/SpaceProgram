using System;
using System.Collections.Generic;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Visuals;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.World;
using Game.Rendering;

namespace Game.Client.Capture;

/// <summary>Two worlds that meet, on a hand-made stage, at any second one likes.</summary>
internal static partial class CaptureScenes
{
    [CaptureGroup]
    private static IEnumerable<CaptureScene> MeetingLabScenes()
    {
        static double Number(string name, double usual) => double.TryParse(Environment.GetEnvironmentVariable(name), out double v) ? v : usual;
        CaptureScene Scene(string name, Func<WorldStage, WorldStage> build) => new("lab-meet-" + name, s => build(new WorldStage(s)), (screen, frame) => WorldStage.Report(screen, frame), WorldFrames);
        // Luna into Terra as the shipped set has it: 3 km/s, two thirds of the way to a graze.
        WorldCollision Meeting(Vec3d normal, Vec3d onward) { double b = .65, v = 3000; Vec3d w = onward * (v * b) - normal * (v * Math.Sqrt(1 - b * b)); return new(1000, CollisionKind.Accretion, "terra", "luna", "sun", [normal.X, normal.Y, normal.Z], [], [normal.X, normal.Y, normal.Z], [w.X, w.Y, w.Z], b, 0, 0, 1, 0, 600000, 200000, 603559, 0, true, false); }
        WorldStage Stage(WorldStage s, double age, Vec3d normal, Vec3d onward)
        {
            var film = new MeetingFilm(Meeting(normal, onward), 3.5316e12); s.Time = 4000;
            s.Add("terra", Vec3d.Zero, 600000, terrain: TerraGround); if (age < film.Sinking) s.Add("luna", film.Smaller(age).Middle, 200000, height: Cratered(5, 5200, 420, .11), amplitude: 5200);
            s.Extra = r =>
            {
                r.DrawMolten(film.Larger(age, QuatD.Identity)); r.DrawCurtain(film.Curtain(age), film.Sheets); if (age >= film.Sinking) return;
                r.DrawMolten(film.Lesser(age, -normal)); r.DrawTidalStress(new("luna", film.Over(age), 0, (float)-film.Smaller(age).Squash));
            };
            return s;
        }
        double t = Number("MEET_AGE", 30), far = Number("MEET_FAR", 2.6e6), phase = Number("MEET_PHASE", 60), look = Number("MEET_LOOK", 0) * Math.PI / 180, high = Number("MEET_HIGH", 15) * Math.PI / 180;
        yield return Scene("side", s => Stage(s, t, Vec3d.UnitX, Vec3d.UnitY).Aim(new(Number("MEET_AT", 2e5), 0, 0), new Vec3d(Math.Sin(look) * Math.Cos(high), Math.Sin(high), Math.Cos(look) * Math.Cos(high)) * far, phase, 20));
        yield return Scene("ground", s => { var up = Geography.Direction(4, 33); var frame = FlightCameraFrame.Upright(up, Vec3d.UnitY); double h = Number("MEET_HEADING", 90) * Math.PI / 180, arc = Number("MEET_ARC", 58) * Math.PI / 180; Vec3d ahead = frame.Rotate(new Vec3d(Math.Sin(h), 0, -Math.Cos(h))), site = up * Math.Cos(arc) + ahead * Math.Sin(arc);
            return Stage(s, t, site, Vec3d.Cross(site, ahead).Normalized()).Stand(4, 33, Number("MEET_UP", 60), h * 180 / Math.PI, Number("MEET_PITCH", 12), Number("MEET_SUN", 20), 250); });
    }
}
