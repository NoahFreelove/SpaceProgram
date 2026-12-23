using System;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.World;

namespace Game.Client.Flight;

// A pass that is meant for something: to be thrown out towards another star, or to be caught by a big world on the way in. The map shows on which side of it
// to go by, how high, and what comes of it.
internal sealed partial class MapView
{
    /// <summary>Lets the craft go for good. Set while the story has a place to send it.</summary>
    internal Action? LetGo { get; set; }

    private static CelestialBody? Passed(FlightSession session, TripPlan plan) => plan.Swing?.By is { } by ? session.System.Bodies.FirstOrDefault(b => b.Name == by) : null;
    /// <summary>Whether something goes by on the side a world is coming from. There it is pulled along; on the other side it is held back.</summary>
    private static bool Behind(CelestialBody world, in Turning pass, double time) => Vec3d.Dot(world.ParentRelativeState(time).Velocity, pass.Lowest) < 0;
    private static string Side(CelestialBody world, in Turning pass, double time) => Behind(world, pass, time) ? "behind" : "in front of";

    // ---- in words -------------------------------------------------------

    private static (string Heading, string Text)? SwingWords(FlightSession session, TripPlan plan, Calendar calendar, double now)
    {
        if (plan.Swing is not { } swing) return null; var by = Passed(session, plan); string to = swing.Star?.Name ?? plan.To, up = Format.Distance(plan.WantedAltitude); double when = Math.Max(now, plan.NextSeconds ?? now);
        string side = by is null ? "past" : (swing.Wanted ?? swing.Now) is { } pass ? Side(by, pass, when) : "past", leads = Outcome(swing), there = swing.Star is null ? "it slows you down enough to stay" : $"it throws you towards {to}";
        string stands = by is null ? "" : swing.Now is not { } seen ? $"you will miss {by.Name}" : seen.Lowest.Length < by.Radius ? $"you will hit {by.Name}" : $"you will pass {Side(by, seen, when)} {by.Name}, {Format.Distance(seen.Lowest.Length - by.Radius)} up, and {leads}";
        bool beside = by is not null && by == session.Vessel.Parent, past = beside && !(session.Telemetry.Orbit is { TimeToPeriapsis: > 0 });
        return plan.Step switch
        {
            TripStep.Launch => ("First, get into orbit", $"That takes about {Format.DeltaV(plan.AscentDeltaV)} from {plan.From}. The dates below are for afterwards."),
            TripStep.Leave when plan.Options.Any(o => o.Past is not null) => ("Two ways out", $"{by?.Name ?? "Something heavy"} can throw you, if you pass it in the right place. Or go straight, on your own engine: that is quicker and takes much more."),
            TripStep.Leave => ("One long burn", $"Once a year the way out of here points at {to}."),
            TripStep.Arrived => ("Nothing in the way any more", $"{to} lies straight ahead, and you leave the Sun at {Kilometres(swing.Leads?.Excess ?? 0)}. Nobody here will see it arrive."),
            TripStep.Coast when past => swing.Done ? ("There it goes", $"{Upper(leads)}. The rest is waiting.") : ("There it goes", $"{Upper(leads)}. What it takes to put that right shows once {by!.Name} has let go."),
            TripStep.Coast when beside => swing.Done ? ("Here it comes", $"Closest in {calendar.Duration(when - now)}, {up} up. Leave the engine off. {by!.Name} does the work.")
                : ("Too late to steer", $"In {calendar.Duration(when - now)} {stands}. What it takes to put that right shows afterwards."),
            TripStep.Coast when by is null || plan.Route.Count == 0 && swing.Now is null => ("On the way out", $"{plan.From} still has hold of you. Everything else is settled once you are clear of it."),
            TripStep.Coast when swing.Now is null => ("On the way out", $"{plan.From} still has hold of you. Where you pass {by.Name} is settled once you are clear of it."),
            TripStep.Coast when swing.Done => ("On course", $"Leave it alone. You will pass {side} {by.Name}, {up} up, and {there}."),
            TripStep.Coast => ("On course", $"As things stand {stands}. A small push later on puts that right. Now it would be guesswork."),
            TripStep.Correct when by is null => ("Push the rest yourself", $"As things stand {leads}. This burn puts that right." + (plan.Burn is { } burn && burn.DeltaV > session.DeltaVForBurn ? " It is more than you have. This one is lost, but another can be sent." : "")),
            TripStep.Correct => (swing.Star is null ? $"Let {by.Name} catch you" : $"Let {by.Name} throw you", $"As things stand {stands}. Pass {side} it, {up} up, and {there}."),
            _ => null,
        };
        static string Upper(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    }
    /// <summary>What a burn that is set leads to.</summary>
    private static string SwingLeads(FlightSession session, TripPlan plan, SwingView swing, TripOption? option, double now) => plan.Step switch
    {
        TripStep.Leave when option is { Past: null } => " It is a long one. Start on time.",
        TripStep.Leave => $" Where exactly you pass {swing.By} is settled on the way, with a small push.",
        _ => Passed(session, plan) is { } by && swing.Wanted is { } pass ? $" After it you pass {Side(by, pass, Math.Max(now, plan.NextSeconds ?? now))} {by.Name}, {Format.Distance(pass.Lowest.Length - by.Radius)} up." : "",
    };
    private static string Kilometres(double speed) => (speed / 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km/s";
    /// <summary>What a pass leads to, as part of a sentence.</summary>
    private static string Outcome(SwingView swing)
    {
        if (swing.Leads is not { } way) return "nobody can tell yet where that leads";
        if (swing.Star is not { } star) return way.Excess > 0 ? "you fly out again" : "you stay";
        return way.Excess <= 0 ? "you stay with the Sun" : way.Off > star.Within ? $"you leave {way.Off * 180 / Math.PI:0.#}° beside {star.Name}" : way.Excess < star.Least ? $"you leave for {star.Name} too slowly" : way.Excess > star.Most ? $"you leave for {star.Name} too fast to be stopped there"
            : $"you leave for {star.Name} at {Kilometres(way.Excess)}";
    }

    // ---- on the map -----------------------------------------------------

    /// <summary>Close to the world that is passed, where one can see on which side.</summary>
    private void ShowPass(FlightSession session, SwingView swing)
    {
        if (session.System.Bodies.FirstOrDefault(b => b.Name == swing.By) is not { } by) return;
        FocusOn(session, by.Name); _goal = Math.Clamp(((swing.Wanted ?? swing.Now)?.Lowest.Length ?? by.Radius) * 9, by.Radius * 3.2, by.SoiRadius);
    }

    private void DrawSwing(Canvas canvas, MapProjection view, FlightSession session, double now)
    {
        if (_desk.Plan is not { Swing: { } swing } plan || _desk.Destination != plan.To) return;
        if (Locate(session, Focus ?? session.Vessel.Parent.Name, now) is not { } middle) return; double scale = Camera.Distance;
        if (swing.Star is { } star)
        {
            // Like the needle of a compass: however far out one looks, the star is that way.
            Vec3d way = star.Way.Normalized(); if (Arrow(canvas, view, middle + way * (scale * .16), middle + way * (scale * .46), Theme.Guide with { W = .55f }, 1.4f, 7) is { } tip) { Star(canvas, tip, Theme.Guide); Tag(canvas, tip, star.Name, Theme.Guide, false, true); }
        }
        if (Passed(session, plan) is not { } by || (swing.Wanted ?? swing.Now) is not { } wanted) { Leaving(canvas, view, session, swing, now); return; }
        double when = Math.Max(now, plan.NextSeconds ?? now); Vec3d anchor = Anchor(session, by, when, now); var c = view.ToCamera(anchor); float size = c.Z > 0 ? view.Extent(wanted.Lowest.Length, c.Z) : 0;
        if (size < 9 || !float.IsFinite(size)) { Leaving(canvas, view, session, swing, now); return; }
        Vec3d along = by.ParentRelativeState(when).Velocity.Normalized(); double reach = wanted.Lowest.Length;
        // Which way it goes itself decides which side is the right one.
        if (Arrow(canvas, view, anchor + along * (reach * .35), anchor + along * (reach * 1.5), Theme.Dim, 2, 6) is { } ahead) Tag(canvas, ahead, $"{by.Name} goes this way", Theme.Dim, false);
        var color = swing.Done ? Theme.Good : Theme.Accent;
        if (swing.Wanted is { } aim && Path(by, aim) is { } path)
        {
            double open = path.AnomalyAtRadius(Math.Min(by.SoiRadius, reach * 7)) ?? 1; if (!swing.Done) { OrbitLines.Trace(path, anchor, -open, open, view, _scratch); Stroke(canvas, _scratch, 1.8f, _ => Theme.Accent with { W = .9f }, 7); }
            if (view.TryProject(anchor + aim.Lowest, out var spot))
            {
                canvas.Ring(spot, 13, Theme.Color(color), 2.2f); if (!swing.Done) canvas.Ring(spot, 17, Theme.Color(color, .35f), 1.2f);
                if (view.TryProject(anchor + aim.Lowest * (by.Radius / reach), out var ground) && (ground - spot).Length() > 30) canvas.Dashes([ground, spot], [Theme.Color(color, .5f), Theme.Color(color, .5f)], 1.2f, 4, 3);
                Tag(canvas, spot + Vector2.Normalize(spot - view.ToScreen(c)) * 14, $"{(swing.Done ? "" : "Pass here: ")}{Side(by, aim, when)} it, {Format.Distance(reach - by.Radius)} up", color, false, true);
            }
        }
        // Where it goes from there, as the present path has it.
        if (swing.Leads is { } leads && swing.Now is { } at && Path(by, at) is { } real)
        {
            double open = real.AnomalyAtRadius(Math.Min(by.SoiRadius, at.Lowest.Length * 5)) ?? 1; Vec3d from = anchor + real.At(open), dir = swing.Star is null ? at.Leaves.Normalized() : leads.Excess > 0 ? leads.Out : at.Leaves.Normalized(); var ink = swing.Done ? Theme.Good : Theme.Warning;
            if (Arrow(canvas, view, from, from + dir * (reach * 2), ink, 2.4f, 9) is { } end) Tag(canvas, end, swing.Star is null ? swing.Done ? "then you stay" : "then you fly out again" : swing.Done ? $"to {swing.Star.Name}, {Kilometres(leads.Excess)}" : leads.Excess <= 0 ? "stays with the Sun" : $"{leads.Off * 180 / Math.PI:0.#}° beside it", ink, false, true);
        }
    }

    /// <summary>What becomes of the craft once it has let go of everything, written at the end of its line round the sun.</summary>
    private void Leaving(Canvas canvas, in MapProjection view, FlightSession session, SwingView swing, double now)
    {
        if (swing.Star is not { } star || swing.Leads is not { Excess: > 0 } leads || _plan?.Legs.LastOrDefault() is not { } leg || !leg.Body.IsCentre || !leg.Leg.Elements.IsHyperbolic) return;
        var path = new ConicPath(leg.Leg.Elements); if (path.AnomalyAtRadius(Math.Max(leg.Leg.Elements.PeriapsisRadius * 1.2, Camera.Distance * .4)) is not { } far) return; Vec3d anchor = Anchor(session, leg.Body, session.Clock.ToSeconds(new(leg.StartTick)), now);
        if (path.AnomalyAt(session.Clock.ToSeconds(new(leg.StartTick))) > far || !view.TryProject(anchor + path.At(far), out var at) || !view.OnScreen(at, 20)) return; bool good = leads.Suits(star);
        Tag(canvas, at, good ? $"to {star.Name}, {Kilometres(leads.Excess)}" : $"{leads.Off * 180 / Math.PI:0.#}° beside {star.Name}", good ? Theme.Good : Theme.Warning, false, true);
    }

    /// <summary>The path of a pass, from its lowest point both ways.</summary>
    private static ConicPath? Path(CelestialBody by, in Turning pass)
    {
        Vec3d up = pass.Lowest.Normalized(), on = pass.Leaves - up * Vec3d.Dot(pass.Leaves, up); if (on.Length < 1e-9) return null;
        var orbit = OrbitalMechanics.FromStateVectors(pass.Lowest, on.Normalized() * pass.Speed, by.GravitationalParameter, 0); return orbit.IsHyperbolic ? new(orbit) : null;
    }

    /// <summary>An arrow in space. Returns its tip on the screen, or null when it cannot be seen.</summary>
    private static Vector2? Arrow(Canvas canvas, in MapProjection view, in Vec3d from, in Vec3d to, Vector4 color, float weight, float head)
    {
        if (!view.TryProject(from, out var a) || !view.TryProject(to, out var b)) return null; var d = b - a; float length = d.Length(); if (length < 12 || length > 4000) return null;
        d /= length; var side = new Vector2(-d.Y, d.X); canvas.Line(a, b - d * head, Theme.Color(color), weight); canvas.Triangle(b, b - d * head * 1.6f + side * head * .75f, b - d * head * 1.6f - side * head * .75f, Theme.Color(color)); return b;
    }
    private static void Star(Canvas canvas, Vector2 at, Vector4 color)
    {
        Span<Vector2> points = stackalloc Vector2[8]; for (int i = 0; i < 8; i++) { var (s, c) = MathF.SinCos(i * MathF.PI / 4); points[i] = at + new Vector2(s, c) * (i % 2 == 0 ? 11 : 3.2f); }
        canvas.Disc(at, 14, Theme.Color(new Vector4(.012f, .018f, .03f, .7f))); canvas.FillShape(points, Theme.Color(color with { W = 1 }));
    }
}
