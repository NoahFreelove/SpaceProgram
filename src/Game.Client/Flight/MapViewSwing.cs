using System;
using System.Collections.Generic;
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
    private static double PassTime(TripPlan plan, double now) => Math.Max(now, plan.Options.FirstOrDefault()?.ArrivalSeconds ?? plan.NextSeconds ?? now);
    private static string The(CelestialBody body, bool first = false) => Passage.The(body, first);

    /// <summary>On which side of a world its lowest point lies: before or behind it on its way, above or below, towards its sun or away from it.</summary>
    internal static string Side(CelestialBody world, in Turning pass, double time)
    {
        var state = world.ParentRelativeState(time); Vec3d low = pass.Lowest.Normalized(), on = state.Velocity.Normalized(), sun = state.Position.Normalized() * -1; const double much = .55; var sides = new List<string>();
        void Along(double share, string yes, string no) { if (Math.Abs(share) > much) sides.Add(share > 0 ? yes : no); }
        Along(Vec3d.Dot(low, on), "in front of", "behind"); Along(low.Y, "above", "below"); if (sides.Count < 2) Along(Vec3d.Dot(low, sun), "on the sunny side of", "on the dark side of"); return sides.Count == 0 ? "beside" : string.Join(" and ", sides);
    }

    // ---- in words -------------------------------------------------------

    private static (string Heading, string Text)? SwingWords(FlightSession session, TripPlan plan, Calendar calendar, double now)
    {
        if (plan.Swing is not { } swing) return null; var by = Passed(session, plan); string to = swing.Star?.Name ?? plan.To, up = Format.Distance(plan.WantedAltitude); double when = PassTime(plan, now);
        string it = by is null ? "it" : The(by), side = by is not null && (swing.Wanted ?? swing.Now) is { } pass ? Side(by, pass, when) : "past", ends = Outcome(swing), does = swing.Star is null ? "it slows you down enough to stay" : $"it bends your way towards {to}";
        string stands = by is null || swing.Now is not { } seen ? ends : seen.Lowest.Length < by.Radius ? $"you hit {it}" : $"you pass {Side(by, seen, when)} {it} at {Format.Distance(seen.Lowest.Length - by.Radius)}, {(seen.Lowest.Length < by.AtmosphereTopRadius ? "which is in its air" : swing.TooLow ? "which is too low" : $"and {ends}")}";
        bool beside = by is not null && by == session.Vessel.Parent, past = beside && !(session.Telemetry.Orbit is { TimeToPeriapsis: > 0 }), dear = plan.Burn is { } burn && burn.DeltaV > session.DeltaVForBurn; string size = Format.DeltaV(plan.Burn?.DeltaV ?? 0);
        return plan.Step switch
        {
            TripStep.Launch => ("First, get into orbit", $"That takes about {Format.DeltaV(plan.AscentDeltaV)} from {plan.From}. What is below is for afterwards."),
            TripStep.Leave when plan.Options.Any(o => o.Past is not null) => ("Two ways out", $"Go by way of {it}, which bends your way towards {to} if you pass it in the right place. Or go straight, on your own engine. That takes much more."),
            TripStep.Leave => ("One long burn", $"Once a year the way out of here points at {to}."),
            TripStep.Arrived => ("Nothing in the way any more", $"{to} lies straight ahead, and you leave the Sun at {Kilometres(swing.Leads?.Excess ?? 0)}. There is nothing left to steer."),
            TripStep.Coast when past => ("There it goes", swing.Done ? $"{Upper(ends)}. The rest is waiting." : $"{Upper(ends)}. What it takes to put that right shows once {it} has let go."),
            TripStep.Coast when beside => swing.Done ? ("Here it comes", $"Closest in {calendar.Duration(when - now)}, at {up}. Leave the engine off. {The(by!, true)} does the work.")
                : ("Too late to steer", $"Closest in {calendar.Duration(when - now)}. As things stand {stands}. What it takes to put that right shows afterwards."),
            TripStep.Coast when by is null || swing is { Now: null, Leads: null } => ("On the way out", $"{plan.From} still has hold of you. {(by is null ? "The rest" : $"Where you pass {it}")} is settled once you are clear of it."),
            TripStep.Coast when swing.Done => ("On course", $"Leave it alone. You pass {side} {it} at {up}, and {does}."),
            TripStep.Coast => ("On course", $"As things stand {stands}. A small push later on puts that right. Now it would be guesswork."),
            TripStep.Correct when dear && swing.Done => ("On course", $"You pass {side} {it} at {up}, and {does}. Nobody has to touch anything."),
            TripStep.Correct when dear => ("Not enough left to steer", $"As things stand {(by is null ? ends : stands)}. Putting that right takes {size}, and {(session.DeltaVForBurn < 1 ? "there is nothing left" : $"you have {Format.DeltaV(session.DeltaVForBurn)}")}. Another one can be sent."),
            TripStep.Correct when by is null => ("Push the rest yourself", $"As things stand {ends}. This burn puts that right."),
            TripStep.Correct when swing.Done => ("A touch more", $"This would do already. One small push makes it exact: {side} {it}, at {up}."),
            TripStep.Correct => (swing.Star is null ? $"Let {it} catch you" : $"Let {it} turn you", $"As things stand {stands}. Pass {side} {it} at {up}, and {does}."),
            _ => null,
        };
    }
    private static string Upper(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    /// <summary>What a burn that is set leads to.</summary>
    private static string SwingLeads(FlightSession session, TripPlan plan, SwingView swing, TripOption? option, double now) => plan.Step switch
    {
        TripStep.Leave when option is { Past: null } => " It is a long one. Start on time.",
        TripStep.Leave when Passed(session, plan) is { } by => $" Where exactly you pass {The(by)} is settled on the way, with a small push.",
        _ => Passed(session, plan) is { } by && swing.Wanted is { } pass ? $" After it you pass {Side(by, pass, PassTime(plan, now))} {The(by)} at {Format.Distance(pass.Lowest.Length - by.Radius)}." : "",
    };
    private static string Kilometres(double speed) => (speed / 1000).ToString("0.0", System.Globalization.CultureInfo.InvariantCulture) + " km/s";
    /// <summary>What the present path leads to, as part of a sentence.</summary>
    private static string Outcome(SwingView swing)
    {
        if (swing.Leads is not { } way) return "nobody can tell yet where that leads";
        if (swing.Star is not { } star) return way.Excess > 0 ? "you fly out again" : swing.Astray ? "you stay, but far from where you want to go" : "you stay";
        return way.Excess <= 0 ? "you stay with the Sun" : way.Off > star.Within ? $"you leave {Degrees(way.Off)} beside {star.Name}" : way.Excess < star.Least ? $"you leave for {star.Name} too slowly" : way.Excess > star.Most ? $"you leave for {star.Name} too fast to be stopped there"
            : $"you leave for {star.Name} at {Kilometres(way.Excess)}";
    }
    private static string Degrees(double angle) => (angle * 180 / Math.PI).ToString(angle < .17 ? "0.#" : "0", System.Globalization.CultureInfo.InvariantCulture) + "°";

    /// <summary>The ways to another star, where "stop" and "takes" mean nothing: when, past what, and for how much.</summary>
    private float DrawRoads(Canvas canvas, FlightSession session, TripPlan plan, TripOption? option, Calendar calendar, Vector2 at, float w, double now)
    {
        float y = at.Y; uint faint = Theme.Color(Theme.Dim); canvas.Text(Fonts.Small, new(at.X + 16, y + 7), "Leave", faint, new(0, .5f)); canvas.Text(Fonts.Small, new(at.X + 132, y + 7), "Way", faint, new(0, .5f)); canvas.Text(Fonts.Small, new(at.X + w, y + 7), "Go, m/s", faint, new(1, .5f)); y += 17;
        foreach (var o in plan.Options.Take(4))
        {
            var min = new Vector2(at.X - 8, y); bool on = o == option; string way = o.Past is null ? "straight" : Passed(session, plan) is { } by ? $"past {The(by)}" : $"past {o.Past}";
            if (Kit.Hit($"date{o.DepartureSeconds:0}", min, new(w + 16, 23), out _, out float glow, $"In {calendar.Duration(o.DepartureSeconds - now)}." + (o.Past is null ? "" : $" It passes {calendar.Day(o.ArrivalSeconds)}."))) _chosen = o.DepartureSeconds;
            if (on || glow > 0) canvas.Fill(min, min + new Vector2(w + 16, 23), Theme.Color(Theme.Raised, on ? 1 : glow * .7f), 4); uint ink = Theme.Color(on ? Theme.Text : Theme.Dim);
            canvas.Disc(new(at.X + 4, y + 11.5f), 3.5f, Theme.Color(ReachColor(plan, o, session))); canvas.Text(Fonts.Strong, new(at.X + 16, y + 11.5f), Capital(calendar.Day(o.DepartureSeconds)), ink, new(0, .5f));
            canvas.Text(Fonts.Small, new(at.X + 132, y + 11.5f), way, ink, new(0, .5f)); canvas.Text(Fonts.Small, new(at.X + w, y + 11.5f), o.LeaveDeltaV.ToString("N0"), ink, new(1, .5f)); y += 24;
        }
        return y + 6;
    }

    // ---- on the map -----------------------------------------------------

    /// <summary>The lowest point of the present path there has a ring round it that tells its height.</summary>
    private bool IsRinged(CelestialBody world) => _desk.Plan is { Swing: { Done: true, Wanted: not null } swing } plan && _desk.Destination == plan.To && swing.By == world.Name;

    /// <summary>Close to the world that is passed, where one can see on which side.</summary>
    internal void ShowPass(FlightSession session, SwingView swing)
    {
        if (session.System.Bodies.FirstOrDefault(b => b.Name == swing.By) is not { } by) return;
        Focus = by.Name; double aim = (swing.Wanted ?? swing.Now)?.Lowest.Length ?? by.Radius, own = swing.Now?.Lowest.Length ?? 0; _goal = Math.Clamp(Math.Max(aim, .6 * Math.Min(own, 5 * aim)) * 9, by.Radius * 3.2, 2.5 * by.SoiRadius); if (!_framed) { _framed = true; Camera.Distance = _goal; }
        // Seen square on, so that the bend in the path is as large as it really is.
        if ((swing.Wanted ?? swing.Now) is not { } pass || Vec3d.Cross(pass.Lowest, pass.Leaves) is var square && square.Length < 1e-9 * pass.Lowest.Length) return;
        Vec3d look = square.Normalized() * (square.Y < 0 ? -1 : 1), low = pass.Lowest.Normalized();
        // A pass on another side lies in another plane, and square on the two would look the same. Then half from behind, where one sees which side is which.
        if (swing.Now is { } real && Math.Abs(Vec3d.Dot(real.Lowest.Normalized(), look)) > .25) look = (look - (pass.Leaves - low * (2 * Vec3d.Dot(pass.Leaves, low))).Normalized() * .8).Normalized();
        Vec3d from = Game.Core.Flight.FlightCameraFrame.Upright(Vec3d.UnitY, Vec3d.UnitY).Conjugate().Rotate(look); _face = (Math.Atan2(from.X, from.Z), Math.Clamp(Math.Asin(Math.Clamp(from.Y, -1, 1)), .25, 1.45));
    }

    private void DrawSwing(Canvas canvas, MapProjection view, FlightSession session, double now)
    {
        if (_desk.Plan is not { Swing: { } swing } plan || _desk.Destination != plan.To) return;
        if (Passed(session, plan) is { } by && (swing.Wanted ?? swing.Now) is { } pass && DrawPass(canvas, view, session, plan, swing, by, pass, now)) return;
        if (swing.Star is not { } star || Locate(session, Focus ?? session.Vessel.Parent.Name, now) is not { } middle) return;
        // Like the needle of a compass: the star is that way. It hangs on the line out, where one sees how far beside the way that leads.
        Vec3d way = star.Way.Normalized(), from = Leaving(canvas, view, session, swing, now) ?? middle + way * (Camera.Distance * .12);
        foreach (double far in (ReadOnlySpan<double>)[.34, .25, .17, .1])
        {
            Vec3d to = from + way * (Camera.Distance * far); if (view.TryProject(to, out var end) && !Open(view, end)) continue;
            if (Arrow(canvas, view, from, to, Theme.Guide with { W = .55f }, 1.4f, 7) is { } tip) { Star(canvas, tip, Theme.Guide); Tag(canvas, tip + new Vector2(5, 0), star.Name, Theme.Guide, false, true); }
            break;
        }
    }
    /// <summary>Whether a spot is well inside the picture and not behind the panel on the left.</summary>
    private bool Open(in MapProjection view, Vector2 at) => view.OnScreen(at, -60) && !(_tripOpen && at.X < TripWidth + 60);

    /// <summary>The pass from close by: which way that world goes, the ring to go through, and where the path leads after it.</summary>
    /// <returns>False from so far away that nothing of it could be seen.</returns>
    private bool DrawPass(Canvas canvas, MapProjection view, FlightSession session, TripPlan plan, SwingView swing, CelestialBody by, in Turning pass, double now)
    {
        double when = PassTime(plan, now), reach = pass.Lowest.Length; Vec3d anchor = Anchor(session, by, when, now); var c = view.ToCamera(anchor); float size = c.Z > 0 ? view.Extent(reach, c.Z) : 0; if (size < 9 || !float.IsFinite(size)) return false;
        Vec3d along = by.ParentRelativeState(when).Velocity.Normalized(); string star = swing.Star?.Name ?? ""; bool done = swing.Done;
        // Which way it goes itself decides which side is the right one.
        if (Arrow(canvas, view, anchor + along * (by.Radius * 1.15), anchor + along * (by.Radius * 1.15 + reach), Theme.Dim, 2, 6) is { } ahead) Tag(canvas, ahead, $"{The(by, true)} goes this way", Theme.Dim, false);
        if (swing.Wanted is { } aim && Path(by, aim) is { } path)
        {
            var color = done ? Theme.Good : Theme.Accent; double open = path.AnomalyAtRadius(Math.Min(by.SoiRadius, reach * 3.4)) ?? 1;
            if (!done) { OrbitLines.Trace(path, anchor, -open, open, view, _scratch); Stroke(canvas, _scratch, 1.8f, _ => Theme.Accent with { W = .9f }, 7); Onward(path, open, aim, Theme.Accent, swing.Star is null ? "then you stay" : $"then on to {star}", true); }
            if (view.TryProject(anchor + aim.Lowest, out var spot))
            {
                canvas.Ring(spot, 13, Theme.Color(color), 2.2f); if (!done) canvas.Ring(spot, 17, Theme.Color(color, .35f), 1.2f);
                if (view.TryProject(anchor + aim.Lowest * (by.Radius / aim.Lowest.Length), out var ground) && (ground - spot).Length() > 30) canvas.Dashes([ground, spot], [Theme.Color(color, .5f), Theme.Color(color, .5f)], 1.2f, 4, 3);
                Tag(canvas, spot + Vector2.Normalize(spot - view.ToScreen(c)) * 14, $"{(done ? "You pass here" : "Pass here")}, {Format.Distance(aim.Lowest.Length - by.Radius)} up", color, false, true);
            }
        }
        // Where the present path goes from there.
        if (swing is { Leads: { } leads, Now: { } at } && at.Lowest.Length > by.Radius && Path(by, at) is { } real)
            Onward(real, real.AnomalyAtRadius(Math.Min(by.SoiRadius, reach * 3.4)) ?? 1, at, done ? Theme.Good : Theme.Warning, swing.Star is null ? done ? "then you stay" : $"as things stand, {(swing.TooLow ? "too low" : Outcome(swing))}" : done ? $"then on to {star}, {Kilometres(leads.Excess)}" : leads.Excess <= 0 ? "as things stand, you stay with the Sun" : $"as things stand, {Degrees(leads.Off)} beside {star}", done);
        return true;

        void Onward(in ConicPath path, double end, in Turning turn, Vector4 color, string text, bool right)
        {
            Vec3d from = anchor + path.At(end); if (Arrow(canvas, view, from, from + turn.Leaves.Normalized() * (reach * .9), color, 2.4f, 9) is not { } tip) return;
            if (right && swing.Star is not null) Star(canvas, tip, Theme.Guide); bool steep = view.TryProject(from, out var start) && Math.Abs(tip.Y - start.Y) > Math.Abs(tip.X - start.X);
            Tag(canvas, tip + (steep ? new Vector2(6, 0) : new Vector2(0, 5)), text, color, !steep, true);
        }
    }

    /// <summary>What becomes of the craft once it has let go of everything, written far out on its line round the sun.</summary>
    /// <returns>Where that is, or null while it does not leave or that cannot be seen.</returns>
    private Vec3d? Leaving(Canvas canvas, in MapProjection view, FlightSession session, SwingView swing, double now)
    {
        if (swing.Star is not { } star || swing.Leads is not { Excess: > 0 } leads || _plan?.Legs.LastOrDefault() is not { } leg || !leg.Body.IsCentre || !leg.Leg.Elements.IsHyperbolic) return null;
        var path = new ConicPath(leg.Leg.Elements); double start = session.Clock.ToSeconds(new(leg.StartTick)), begins = path.AnomalyAt(start); Vec3d anchor = Anchor(session, leg.Body, start, now);
        foreach (double share in (ReadOnlySpan<double>)[1.1, .9, .75, .6, .48, .38, .3, .22])
        {
            if (path.AnomalyAtRadius(Camera.Distance * share) is not { } far || far < begins || !view.TryProject(anchor + path.At(far), out var at) || !Open(view, at)) continue; bool good = leads.Suits(star);
            canvas.Disc(at, 3.2f, Theme.Color(good ? Theme.Good : Theme.Warning)); Tag(canvas, at, good ? $"to {star.Name}, {Kilometres(leads.Excess)}" : $"{Degrees(leads.Off)} beside {star.Name}", good ? Theme.Good : Theme.Warning, false, true); return anchor + path.At(far);
        }
        return null;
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
    internal static void Star(Canvas canvas, Vector2 at, Vector4 color, float size = 11)
    {
        Span<Vector2> points = stackalloc Vector2[8]; for (int i = 0; i < 8; i++) { var (s, c) = MathF.SinCos(i * MathF.PI / 4); points[i] = at + new Vector2(s, c) * (i % 2 == 0 ? size : size * .3f); }
        if (size > 8) canvas.Disc(at, size + 3, Theme.Color(new Vector4(.012f, .018f, .03f, .7f))); canvas.FillShape(points, Theme.Color(color with { W = 1 }));
    }
}
