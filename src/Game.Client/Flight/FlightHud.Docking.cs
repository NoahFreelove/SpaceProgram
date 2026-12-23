using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Core;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Core.Vehicles;
using ImGuiNET;

namespace Game.Client.Flight;

/// <summary>People in a docked group, for flights that have any on the books.</summary>
/// <param name="Move">Sends somebody through to the craft named.</param>
internal sealed record HatchDesk(Func<IReadOnlyList<Berth>> Berths, Func<string, string, string?> Problem, Action<string, string> Move);

/// <summary>What the pilot should do next to dock, in one sentence.</summary>
/// <param name="Push">Which way to push, looking out of the port: right, forward, up, each -1, 0 or 1.</param>
internal readonly record struct DockingAdvice(string Text, Vector4 Color, Vec3d Push);

// The last hundred metres: one instrument for the port ahead, marks on the port itself, and what can be done once two craft are one.
internal sealed partial class FlightHud
{
    /// <summary>The instrument takes over from the plain target panel inside this distance, m.</summary>
    internal const double DockingRange = 300;
    private const float DockWidth = 252, ScopeSize = 148;
    private static readonly double[] Ranges = [1, 2, 5, 10, 20, 50, 100, 200, 400];
    private float _scope = 1; private int _beside = 1;
    internal HatchDesk? Hatch { get; set; }
    /// <summary>Opens the trip planner on another craft.</summary>
    internal Action<string>? MeetWith { get; set; }

    /// <summary>The docking picture while it matters, or null.</summary>
    internal static DockingReadout? Close(FlightTelemetry t) => t.Docking is { } d && Math.Abs(d.Ahead) < DockingRange && d.Offset < DockingRange ? d : null;

    /// <summary>The instrument, the stores of a docked group or nothing. Either takes the place of the orbit panel, which has nothing to say down here.</summary>
    /// <summary>Returns the top edge, or null when there is nothing to show.</summary>
    private float? DrawDocking(FlightSession session, FlightTelemetry t)
    {
        if (Close(t) is { } d) return DrawScope(session, t, d);
        return session.DockedHere.Count == 0 ? null : DrawStores(session);
    }

    // ---- lining up ------------------------------------------------------

    /// <summary>Speed that leaves time to stop, and that the ports still take at the end.</summary>
    internal static double SafeClosing(DockingReadout d) => Math.Max(.8 * d.CaptureSpeed, Math.Min(3, .06 * Math.Max(0, d.Ahead)));

    internal static DockingAdvice Advise(DockingReadout d, bool thrusters, double gasKg, bool facing, Func<GameAction, string> key)
    {
        if (d.Held) return new("Caught. Hands off: the magnets do the rest.", Theme.Good, Vec3d.Zero);
        if (gasKg <= .01) return new("There is no thruster gas left. Only the main engine can push now.", Theme.Danger, Vec3d.Zero);
        if (!thrusters) return new($"Turn the thrusters on ({key(GameAction.ToggleRcs)}). They are what moves you from here.", Theme.Warning, Vec3d.Zero);
        double safe = SafeClosing(d);
        double Slide(double off, double drift) => Math.Abs(off) < .4 * d.Reach ? Math.Abs(drift) > .05 ? -Math.Sign(drift) : 0
            : drift * Math.Sign(off) < Math.Clamp(.06 * Math.Abs(off), .04, 1) ? Math.Sign(off) : 0;
        double right = Slide(d.Right, d.DriftRight), up = Slide(d.Up, d.DriftUp); string stop = $"hold {key(GameAction.TranslateBack)}";
        if (d.Closing > safe + .05) return new($"Too fast. {Upper(stop)} until it is below {safe:0.0} m/s.", Theme.Danger, new(0, -1, 0));
        if (!d.Square) return new(facing ? "Turning to face the port. Wait for it." : "Turn to face the port. The button below does it for you.", Theme.Warning,
            new(0, d.Ahead < 6 && d.Closing > .02 ? -1 : 0, 0));
        if (d.Ahead < 3 && d.Offset > Math.Max(1, 3 * d.Reach))
            return new($"Its port faces the other way from here. {Upper(stop)} and back off until you are in front of it.", Theme.Warning,
                new(0, d.Closing > -1 ? -1 : 0, 0));
        if (!d.OnLine)
        {
            var ways = new List<string>(); if (Math.Abs(d.Right) > .4 * d.Reach) ways.Add($"{Metres(d.Right)} {(d.Right > 0 ? "right" : "left")}");
            if (Math.Abs(d.Up) > .4 * d.Reach) ways.Add($"{Metres(d.Up)} {(d.Up > 0 ? "up" : "down")}");
            bool wait = d.Ahead < 2.5 && d.Closing > .02;
            return new($"Slide onto its line: {string.Join(" and ", ways)}.", Theme.Text, new(right, wait ? -1 : 0, up));
        }
        if (d.Closing < Math.Min(.1, .3 * d.CaptureSpeed)) return new($"On its line. Tap {key(GameAction.TranslateForward)} and drift in at about {Math.Min(safe, Math.Max(.3, .05 * d.Ahead)):0.0} m/s.", Theme.Good, new(right, 1, up));
        return new($"On its line and coming in. Up to {d.CaptureSpeed:0.0} m/s will hold.", Theme.Good, new(right, 0, up));
    }
    private static string Upper(string s) => char.ToUpperInvariant(s[0]) + s[1..];
    private static string Metres(double v, bool signed = false) => Format.Fixed(signed ? v : Math.Abs(v), Math.Abs(v) < 10 ? 1 : 0) + " m";

    private float DrawScope(FlightSession session, FlightTelemetry t, DockingReadout d)
    {
        bool facing = session.Controls.Sas == SasMode.Dock; var advice = Advise(d, session.Controls.Rcs, t.MonopropellantKg, facing, KeyOf);
        // The keys stand round the picture; with a pad one stick does it, and it is enough to say so once.
        string how = Focus.Shown && (advice.Push.X != 0 || advice.Push.Z != 0) ? $" {KeyOf(GameAction.TranslateRight)} pushes that way." : "";
        var text = Fonts.Small.Wrap(advice.Text + how, DockWidth - 28);
        float height = 46 + ScopeSize + 14 + 3 * 16 + 38; var min = new Vector2(_screen.X - Margin - DockWidth, _screen.Y - Margin - height);
        var canvas = Kit.BeginPanel("docking", min, new(DockWidth, height));
        Icons.Draw(canvas, Icon.Dock, min + new Vector2(21, 17), 7, Theme.Color(Theme.Target));
        canvas.Text(Fonts.Strong, min + new Vector2(36, 17), Fonts.Strong.Fit(d.Craft, DockWidth - 74), Theme.Color(Theme.Target), new(0, .5f));
        if (Kit.Hit("undock-target", min + new Vector2(DockWidth - 30, 6), new(22, 22), out _, out float glow, "Clear the target")) session.Target = null;
        Icons.Draw(canvas, Icon.Close, min + new Vector2(DockWidth - 19, 17), 5.5f, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow)));

        float r = ScopeSize / 2; var centre = min + new Vector2(14 + r, 38 + r); Scope(canvas, d, advice, centre, r);
        float x = min.X + 14 + ScopeSize + 12, right = min.X + DockWidth - 14, y = min.Y + 40;
        void Read(string label, string value, Vector4 color)
        {
            canvas.Text(Fonts.Small, new(x, y + 5), label, Theme.Color(Theme.Dim), new(0, .5f));
            canvas.Text(Fonts.Strong, new(right, y + 21), value, Theme.Color(color), new(1, .5f)); y += 37;
        }
        double safe = SafeClosing(d);
        Read("Ahead", Metres(d.Ahead, true), d.Ahead < 0 ? Theme.Warning : Theme.Text);
        Read("Closing", Format.Fixed(d.Closing, 2) + " m/s", d.Closing > safe ? Theme.Danger : d.Closing < -.02 ? Theme.Warning : Theme.Text);
        Read("Off line", Metres(d.Offset), d.OnLine ? Theme.Good : Theme.Text);
        Read("Tilt", $"{d.Tilt * 180 / Math.PI:0}°", d.Square ? Theme.Good : Theme.Warning);

        y = min.Y + 38 + ScopeSize + 12;
        foreach (string line in text.Take(3)) { canvas.Text(Fonts.Small, new(min.X + 14, y + 6), line, Theme.Color(advice.Color), new(0, .5f)); y += 16; }
        y = min.Y + height - 38; ImGui.SetCursorScreenPos(new(min.X + 12, y)); bool others = Fitting(session).Count > 1;
        float w = others ? (DockWidth - 32) / 2 : DockWidth - 24;
        if (Kit.Button(facing ? "Facing it" : "Face the port", new(w, 27), facing ? ButtonKind.Quiet : ButtonKind.Primary, t.HasControl,
            "Turns this craft so that the two ports look at each other, and keeps it so")) session.Controls.Sas = facing ? SasMode.Hold : SasMode.Dock;
        if (others)
        {
            ImGui.SetCursorScreenPos(new(min.X + 20 + w, y)); string tip = $"Another door of {d.Craft} ({KeyOf(GameAction.NextPort)}).{(Focus.Shown ? "" : " You can also click the port itself")}";
            if (Kit.Button("Next port", new(w, 27), tip: tip)) session.NextTargetPort();
        }
        Kit.EndPanel(); return min.Y;
    }

    /// <summary>The other port as seen looking out of one's own: where it is, which way it looks, how it is turned and where it is drifting.</summary>
    private void Scope(Canvas canvas, DockingReadout d, DockingAdvice advice, Vector2 centre, float r)
    {
        double wide = Ranges.First(v => v >= Math.Min(Ranges[^1], 1.5 * Math.Max(Math.Abs(d.Right), Math.Abs(d.Up)))); _scope += ((float)wide - _scope) * .22f;
        if (Math.Abs(_scope - wide) < .01 * wide) _scope = (float)wide;
        float scale = (r - 6) / _scope; uint faint = Theme.Color(Theme.Line);
        canvas.Disc(centre, r, Theme.Color(Well)); canvas.Ring(centre, r, Theme.Color(new Vector4(.33f, .4f, .48f, 1)), 2); canvas.Ring(centre, r * .5f, faint);
        canvas.Line(centre - new Vector2(r - 3, 0), centre + new Vector2(r - 3, 0), faint);
        canvas.Line(centre - new Vector2(0, r - 3), centre + new Vector2(0, r - 3), faint);
        // In the quarter opposite the mark, where it is never in the way.
        var clear = new Vector2(d.Right > 0 ? -.38f : .38f, d.Up > 0 ? .38f : -.38f) * r;
        canvas.Text(Fonts.Label, centre + clear, $"{wide / 2:0.#} m", Theme.Color(Theme.Dim), new(d.Right > 0 ? 1 : 0, .5f));
        // What the ports accept, drawn to scale: bring the mark in here.
        float reach = Math.Max(5, (float)d.Reach * scale); canvas.Ring(centre, reach, Theme.Color(Theme.Good, d.OnLine ? .95f : .55f), 1.6f);

        // Roll, on the rim: the pointer meets the notch when the two are square to each other.
        canvas.Triangle(centre + new Vector2(0, -r + 1), centre + new Vector2(-4, -r - 6), centre + new Vector2(4, -r - 6), Theme.Color(Theme.Text));
        var turned = Polar(-90 + (float)(d.Roll * 180 / Math.PI)); var across = new Vector2(-turned.Y, turned.X) * 4; var tip = centre + turned * (r - 2);
        canvas.Triangle(tip, tip - turned * 8 + across, tip - turned * 8 - across, Theme.Color(Math.Abs(d.Roll) < .06 ? Theme.Good : Theme.Accent));

        var at = new Vector2((float)d.Right, -(float)d.Up) * scale; bool outside = at.Length() > r - 8; if (outside) at *= (r - 8) / at.Length();
        var mark = centre + at; var ink = d.Square && d.OnLine ? Theme.Good : Theme.Target;
        var drift = new Vector2(-(float)d.DriftRight, (float)d.DriftUp) * scale * 5;
        if (drift.Length() is > 3 and var far)
        {
            if (far > 40) drift *= 40 / far;
            canvas.Line(mark, mark + drift, Theme.Color(Theme.Text, .45f), 1.4f); canvas.Disc(mark + drift, 2, Theme.Color(Theme.Text, .6f));
        }
        float size = Math.Clamp((float)d.Reach * 2.2f * scale, 9, 26); canvas.Ring(mark, size + 1, Theme.Color(new Vector4(0, 0, 0, .6f)), 4);
        canvas.Ring(mark, size, Theme.Color(ink), 2);
        for (int i = 0; i < 4; i++) { var way = Polar((float)(d.Roll * 180 / Math.PI) + 90 * i); canvas.Line(mark + way * size, mark + way * (size + 4),
            Theme.Color(ink), 2); }
        // A pole standing on the port, seen from the front: when the two are square it points straight at the eye.
        var pole = new Vector2((float)d.TiltRight, -(float)d.TiltUp) * (float)(size / FlightSession.CaptureAngle);
        if (pole.Length() > 34) pole *= 34 / pole.Length();
        canvas.Line(mark, mark + pole, Theme.Color(d.Square ? ink : Theme.Warning), 2);
        canvas.Disc(mark + pole, 3, Theme.Color(d.Square ? ink : Theme.Warning));

        Push(canvas, centre + new Vector2(r - 15, 0), GameAction.TranslateRight, advice.Push.X > 0);
        Push(canvas, centre - new Vector2(r - 15, 0), GameAction.TranslateLeft, advice.Push.X < 0);
        Push(canvas, centre + new Vector2(0, r - 15), GameAction.TranslateDown, advice.Push.Z < 0);
        Push(canvas, centre - new Vector2(0, r - 17), GameAction.TranslateUp, advice.Push.Z > 0);
    }

    /// <summary>The key that pushes this way, lit when it is the one to press.</summary>
    private void Push(Canvas canvas, Vector2 at, GameAction action, bool lit)
    {
        if (Focus.Shown)
        {
            var way = action switch { GameAction.TranslateRight => Vector2.UnitX, GameAction.TranslateLeft => -Vector2.UnitX, GameAction.TranslateDown => Vector2.UnitY, _ => -Vector2.UnitY }; var side = new Vector2(-way.Y, way.X);
            float big = lit ? 8 : 5.5f; canvas.Triangle(at + way * big, at - way * big * .55f + side * big * .9f, at - way * big * .55f - side * big * .9f, Theme.Color(lit ? Theme.Accent : Theme.Faint)); return;
        }
        string key = KeyOf(action); float half = Math.Max(8, Fonts.Small.Width(key) / 2 + 4); var size = new Vector2(half, 8);
        canvas.Fill(at - size, at + size, Theme.Color(lit ? Theme.Accent : new Vector4(.06f, .085f, .13f, .85f)), 3);
        if (!lit) canvas.Outline(at - size, at + size, Theme.Color(Theme.Line), 3);
        canvas.Text(Fonts.Small, at, key, Theme.Color(lit ? new Vector4(.09f, .06f, .03f, 1) : Theme.Dim), new(.5f, .5f));
    }

    /// <summary>Free ports of the target that something aboard fits.</summary>
    private static List<InstalledPart> Fitting(FlightSession session)
    {
        if (session.TargetCraft is not { } other) return []; var sizes = FlightSession.FreePorts(session.Active).Select(p => p.Definition.Top).ToHashSet();
        return FlightSession.FreePorts(other).Where(p => sizes.Contains(p.Definition.Top)).ToList();
    }

    // ---- two craft in one ----------------------------------------------

    /// <summary>What each side of a docked pair carries, with pumps and a hatch between them.</summary>
    private float DrawStores(FlightSession session)
    {
        var loadout = session.Active.Loadout; var sections = loadout.Assembly.Sections; if (_beside >= sections.Count) _beside = 1;
        var berths = Hatch?.Berths() ?? [];
        SectionStores mine = loadout.StoresOf(0), theirs = loadout.StoresOf(_beside);
        Berth? here = berths.FirstOrDefault(b => b.Section == 0), there = berths.FirstOrDefault(b => b.Section == _beside);
        int people = Math.Max(here?.Crew.Count ?? 0, there?.Crew.Count ?? 0); bool crewed = people > 0; bool many = sections.Count > 2;
        float height = 66 + 2 * 44 + (crewed ? 24 + people * 24 : 0) + 42; var min = new Vector2(_screen.X - Margin - DockWidth, _screen.Y - Margin - height);
        var canvas = Kit.BeginPanel("stores", min, new(DockWidth, height));
        float x = min.X + 14, w = DockWidth - 28, side = 88, y = min.Y + 17; Icons.Draw(canvas, Icon.Dock, new(x + 7, y), 7, Theme.Color(Theme.Good));
        canvas.Text(Fonts.Strong, new(x + 22, y), "Docked", Theme.Color(Theme.Good), new(0, .5f));
        if (many) { ImGui.SetCursorScreenPos(new(x + w - 74, min.Y + 5)); if (Kit.Button($"Next of {sections.Count - 1}", new(74, 23),
            ButtonKind.Quiet)) _beside = _beside % (sections.Count - 1) + 1; }
        y = min.Y + 46; canvas.Text(Fonts.Strong, new(x, y), Fonts.Strong.Fit(mine.Name, w / 2 - 6), Theme.Color(Theme.Text), new(0, .5f));
        canvas.Text(Fonts.Strong, new(x + w, y), Fonts.Strong.Fit(theirs.Name, w / 2 - 6), Theme.Color(Theme.Text), new(1, .5f)); y += 16;
        foreach (var (kind, title) in new[] { (StoreKind.Propellant, "Fuel"), (StoreKind.Monopropellant, "Gas") })
        {
            Level a = mine.Of(kind), b = theirs.Of(kind); canvas.Text(Fonts.Small, new(x + w / 2, y + 7), title, Theme.Color(Theme.Dim), new(.5f, .5f));
            canvas.Text(Fonts.Small, new(x, y + 9), a.Capacity > 0 ? $"{a.Now:N0} kg" : "no tank", Theme.Color(a.Capacity > 0 ? Theme.Text : Theme.Faint),
                new(0, .5f));
            canvas.Text(Fonts.Small, new(x + w, y + 9), b.Capacity > 0 ? $"{b.Now:N0} kg" : "no tank", Theme.Color(b.Capacity > 0 ? Theme.Text : Theme.Faint),
                new(1, .5f));
            if (a.Capacity > 0) Kit.SegmentedBar(canvas, new(x, y + 20), new(side, 7), a.Share, Theme.Accent, 4);
            if (b.Capacity > 0) Kit.SegmentedBar(canvas, new(x + w - side, y + 20), new(side, 7), b.Share, Theme.Accent, 4);
            Pump(session, canvas, kind, _beside, 0, new(x + w / 2 - 22, y + 15), true);
            Pump(session, canvas, kind, 0, _beside, new(x + w / 2 + 1, y + 15), false); y += 44;
        }
        if (crewed)
        {
            canvas.Text(Fonts.Small, new(x, y + 7), here is { Seats: > 0 } ? $"{here.Crew.Count} of {here.Seats} seats" : "no seats", Theme.Color(Theme.Dim),
                new(0, .5f));
            canvas.Text(Fonts.Small, new(x + w, y + 7), there is { Seats: > 0 } ? $"{there.Crew.Count} of {there.Seats} seats"
                : "no seats", Theme.Color(Theme.Dim), new(1, .5f));
            y += 18;
            for (int i = 0; i < people; i++) { Person(canvas, here, there, i, new(x, y), w / 2 - 4, false); Person(canvas, there, here, i, new(x + w / 2 + 4, y),
                w / 2 - 4, true); y += 24; }
        }
        y = min.Y + height - 36; var seam = SeamPort(session, _beside); float half = (w - 8) / 2; ImGui.SetCursorScreenPos(new(x, y));
        if (Kit.Button("Let go", new(half, 27), enabled: seam is not null, tip: $"Undocks from {theirs.Name}")) session.Undock(seam!);
        ImGui.SetCursorScreenPos(new(x + half + 8, y));
        if (Kit.Button("Fly the other", new(half, 27),
            tip: $"Takes the controls of {theirs.Name}: its engines, its stages and its nose, for both")) session.FlyFrom(_beside);
        Kit.EndPanel(); return min.Y;
    }

    /// <summary>One arrow between two tanks. Lit while it pumps; pressed again it stops.</summary>
    private static void Pump(FlightSession session, Canvas canvas, StoreKind kind, int from, int to, Vector2 at, bool left)
    {
        bool on = session.Transfer is { } run && run.Kind == kind && run.From == from && run.To == to;
        string? why = on ? null : session.TransferProblem(kind, from, to); var size = new Vector2(21, 18);
        string tip = on ? "Stop" : why is not null ? why + "."
            : $"Pump {(kind == StoreKind.Propellant ? "fuel" : "thruster gas")} into {session.Active.Loadout.Assembly.Sections[to].Name ?? session.Active.VesselName}";
        if (Kit.Hit($"pump{kind}{from}-{to}", at, size, out _, out float glow, tip))
        { if (on) session.StopTransfer(); else if (why is null) session.StartTransfer(kind, from, to); }
        var middle = at + size / 2; float way = left ? -1 : 1; bool blink = on && ImGui.GetTime() % .6 < .4;
        canvas.Fill(at, at + size, Theme.Color(on ? Theme.Accent : Theme.Raised, on ? .9f : why is null ? .5f + .5f * glow : .2f), 3);
        canvas.Triangle(middle + new Vector2(5 * way, 0), middle + new Vector2(-3 * way, -5), middle + new Vector2(-3 * way, 5), on
            ? Theme.Color(new Vector4(.09f, .06f, .03f, blink ? 1 : .4f)) : Theme.Color(Theme.Text, why is null ? .9f : .2f));
    }

    private void Person(Canvas canvas, Berth? from, Berth? to, int index, Vector2 at, float width, bool right)
    {
        if (from is null || index >= from.Crew.Count || Hatch is not { } hatch) return; var who = from.Crew[index];
        string? why = to is null ? "Nowhere to go" : hatch.Problem(who.Id, to.Vessel); var size = new Vector2(width, 21);
        if (Kit.Hit("hatch-" + who.Id, at, size, out _, out float glow, why is null ? $"Send {who.Name} through the hatch to {to!.Vessel}" : why + ".")
            && why is null) hatch.Move(who.Id, to!.Vessel);
        canvas.Fill(at, at + size, Theme.Color(Theme.Raised, why is null ? .45f + .55f * glow : .25f), 3); float text = right ? at.X + width - 7 : at.X + 7;
        canvas.Text(Fonts.Small, new(text, at.Y + 10), Fonts.Small.Fit(who.Name, width - 14), Theme.Color(why is null ? Theme.Text : Theme.Dim),
            new(right ? 1 : 0, .5f));
    }

    /// <summary>A port that holds a section of the group to the rest of it.</summary>
    private static string? SeamPort(FlightSession session, int section)
    {
        var a = session.Active.Loadout.Assembly; if (section >= a.Sections.Count) return null;
        foreach (int part in a.Sections[section].Parts)
        { string id = a.Blueprint.Parts[part].Id; if (a.JointAt(id) is { } j && j.GuestPortId == id) return id; }
        foreach (int part in a.Sections[section].Parts) { string id = a.Blueprint.Parts[part].Id; if (a.JointAt(id) is not null) return id; }
        return null;
    }

    // ---- in the scene ---------------------------------------------------

    /// <summary>Marks the port to dock with and the line that leads to it, and lets the pilot pick another by clicking it.</summary>
    /// <returns>Whether the pointer is on a port or a craft that can be picked.</returns>
    private bool DrawPorts(Canvas canvas, in MapProjection view, FlightSession session, FlightTelemetry t, bool free, Vector2 mouse)
    {
        double now = session.Clock.CurrentSeconds; var close = Close(t);
        if (close is { Held: false } d && session.TargetCraft is { } target && target.Loadout.Has(d.OtherPortId))
        {
            var (face, axis) = Face(session, target, target.Loadout[d.OtherPortId], now); var ink = d.OnLine && d.Square ? Theme.Good : Theme.Target;
            if (view.TryProject(face, out var p))
            {
                // Dots along the way in, further apart the further out.
                Vector2 last = p;
                foreach (double far in (double[])[1, 2, 3, 5, 7, 10, 14, 19, 25])
                { if (far > Math.Max(8, 1.2 * d.Ahead) || !view.TryProject(face + axis * far,
                    out var dot)) break; if ((dot - last).Length() < 5) continue; canvas.Disc(dot, 1.8f, Theme.Color(ink, .75f)); last = dot; }
                Icons.Draw(canvas, Icon.Dock, p, 11, Theme.Color(new Vector4(0, 0, 0, .5f)), 3.6f);
                Icons.Draw(canvas, Icon.Dock, p, 11, Theme.Color(ink), 1.7f);
            }
            if (session.Active.Loadout.Has(d.PortId))
            { var (own, _) = Face(session, session.Active, session.Active.Loadout[d.PortId], now); if (view.TryProject(own, out var q)) canvas.Ring(q, 5,
                Theme.Color(ink, .8f), 1.4f); }
        }
        if (!free) return false; InstalledPart? under = null; FlightCraft? whose = null; double nearest = PickRange; Vec3d ray = view.Ray(mouse);
        foreach (var craft in session.Crafts)
        {
            if (craft == session.Active || craft.IsDebris || session.VesselOf(craft).Parent != session.Vessel.Parent) continue;
            var (origin, turn) = FrameOf(session, craft, now); double away = (origin - view.Eye).Length; if (away > nearest) continue;
            var back = turn.Conjugate(); if (CraftPicker.Pick(craft.Loadout, back.Rotate(view.Eye - origin), back.Rotate(ray)) is not { } part) continue;
            (under, whose, nearest) = (part, craft, away);
        }
        if (under is null || whose is null) return false;
        bool port = FlightSession.FreePorts(whose).Any(p => p.Id == under.Id), fits = port
            && FlightSession.FreePorts(session.Active).Any(p => p.Definition.Top == under.Definition.Top);
        var (at, facing) = FrameOf(session, whose, now);
        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        Outline(canvas, view, whose.Loadout, under, at, facing, fits ? Theme.Target : Theme.Text with { W = .45f });
        Kit.Tooltip(port ? fits ? "Dock here" : "Nothing aboard fits this one" : $"Make {whose.VesselName} the target", port ? under.Definition.Name
            : whose.VesselName);
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) session.SelectTarget(whose.VesselName, fits ? under.Id : null);
        return true;
    }
    private const double PickRange = 400;

    private static (Vec3d Origin, QuatD Turn) FrameOf(FlightSession session, FlightCraft craft, double now)
    { var vessel = session.VesselOf(craft); var turn = vessel.ParentRelativeAttitude(now).Orientation; return (FlightView.RenderPosition(session, vessel,
        1) - turn.Rotate(vessel.CenterOfMass), turn); }
    private static (Vec3d At, Vec3d Axis) Face(FlightSession session, FlightCraft craft, InstalledPart port, double now)
    { var (origin, turn) = FrameOf(session, craft, now); var face = craft.Loadout.Assembly.FaceOf(port.Index); return face is { } f
        ? (origin + turn.Rotate(f.Position), turn.Rotate(f.Axis)) : (origin, turn.Rotate(Vec3d.UnitY)); }
}
