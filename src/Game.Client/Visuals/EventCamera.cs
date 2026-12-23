using System;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Flight;
using Game.Rendering;
using Silk.NET.Input;

namespace Game.Client.Visuals;

internal enum EventView { Approach, Fireball, Impact, DarkMass, Tide, Breakup, Ring, Stray }

/// <summary>A place to stand for something the universe is doing. Changing <see cref="Cut"/> means the camera jumps.</summary>
/// <param name="Subject">Name of the body it happens to.</param>
/// <param name="Place">Where it happens, for telling how far off it is.</param>
/// <param name="Toward">Unit vector from the focus to the camera.</param>
/// <param name="Live">Happening now and worth a prompt; otherwise only there for whoever asks.</param>
/// <param name="Grand">Deserves letterbox bars and a slow drift.</param>
internal readonly record struct EventShot(EventView View, int Cut, string Subject, Vec3d Place, Vec3d Focus, Vec3d Toward, double Distance, Vec3d Up,
    bool Live, bool Grand)
{
    internal string Title => View switch
    {
        EventView.Approach => $"Object approaching {Subject}", EventView.Fireball => $"Fireball over {Subject}", EventView.Impact
            => $"Impact on {Subject}", EventView.DarkMass => $"Dark mass near {Subject}",
        EventView.Stray => $"Passing {Subject}", EventView.Tide => $"{Subject} is coming apart", EventView.Breakup => $"Break-up of {Subject}", _ => $"Ring of {Subject}",
    };
}

/// <summary>Frames running universe events. It only looks: the craft stays under control, and one key goes back to it.</summary>
internal sealed class EventCamera
{
    private const double HeadingUp = 9000, HeadingBack = 30000;
    private readonly FlightCamera _camera = new() { MinDistance = 3 };
    private EventShot _shot; private int _cut; private double _yaw, _pitch, _zoom = 1, _seconds, _bars, _captionAge = 99; private string _title = "", _where = "";
    private string? _offered; private double _offerAge;

    internal bool Active { get; private set; }
    internal FlightCamera Camera => _camera;

    /// <summary>A stray the craft is going by right now.</summary>
    internal StrayBeside? Passing { get; set; }
    /// <summary>What there is to look at from this craft: whatever the universe is doing, or else something small going by.</summary>
    internal EventShot? See(FlightSession session) => Suggest(session) is { } shot && (shot.Live || Passing is null) ? shot : Passing is { } p ? Beside(session, p) : null;

    /// <summary>As through the telescope of the Survey Camera: close up, lit from the side, with the tail running out of the picture.</summary>
    private static EventShot Beside(FlightSession session, StrayBeside p)
    {
        double now = session.Clock.CurrentSeconds; var sun = session.Vessel.Parent; Vec3d out_ = p.Stray.At(now).Position, at = sun.AbsolutePosition(now) + out_, light = -out_.Normalized(), own = session.Vessel.AbsolutePosition(now);
        // From the side the craft is on, but never so far round that the lit half is out of sight.
        Vec3d mine = (own - at).Normalized(), side = mine - light * Vec3d.Dot(mine, light); side = side.LengthSquared < .01 ? Vec3d.Cross(light, Vec3d.UnitY).Normalized() : side.Normalized();
        return new(EventView.Stray, 70, p.Name, at, at, (light * .55 + side * .8 + Vec3d.UnitY * .2).Normalized(), p.Stray.Radius * 5.2, Vec3d.UnitY, true, true);
    }

    /// <summary>The event most worth seeing now, framed, or null. Allocates nothing, so it can be asked every frame.</summary>
    internal static EventShot? Suggest(FlightSession session)
    {
        var chronicle = EventChronicle.Of(session); chronicle.Update(session); double now = session.Clock.CurrentSeconds;
        Vec3d craft = session.Vessel.AbsolutePosition(now);
        Strike? next = null;
        foreach (var s in chronicle.Strikes) { double until = s.Landing - now; if (until is > -600 and < 130) return Falling(session, s, now, craft);
            if (until > 0 && until < WorldEventVisuals.Foreshadow && (next is null || s.Landing < next.Landing)) next = s; }
        // A dark mass comes before the moon it has torn, until it has gone some way off.
        var dark = Dark(chronicle, now, out double gap); if (dark is { } close && gap < 3e7) return close;
        foreach (var b in chronicle.Breakups)
        {
            if (double.IsPositiveInfinity(b.Broken)) {
                if (b.Due - now is > 0 and < 14000 && chronicle.Find(b.Moon) is { } doomed) return Orbiting(EventView.Tide, 50, b.Moon, doomed,
                doomed.Radius * 4.6, now, true); continue; }
            double age = now - b.Broken; if (age is < 0 or > 43200) continue; CelestialBody? heir = null;
            foreach (string name in b.Fragments) if (chronicle.Find(name) is { } f && (heir is null || f.Radius > heir.Radius)) heir = f;
            if (heir?.Parent is not { } parent) continue; double wide = heir.ParentRelativeState(now).Position.Length;
            return age < 7000 ? Orbiting(EventView.Breakup, 51, b.Moon, heir, Math.Min(wide, heir.Radius * 6 + 620 * age), now, true)
                : Orbiting(EventView.Breakup, 52, b.Moon, parent, wide * 2.4, now, true, .45);
        }
        if (dark is not null) return dark;
        if (next is not null) return FromCraft(session, new(EventView.Approach, 10, next.Body.Name, RockAt(next, now), default, default, 0, default,
            next.Landing - now < 900, false), craft, now);
        foreach (var field in session.Bodies.DebrisFields) if (field.Particles.Count > 0) return Orbiting(EventView.Ring, 60 + field.Id,
            field.Parent.Name, field.Parent, field.Particles[0].Orbit.SemiMajorAxis * 2.6, now, false, .30);
        return null;
    }

    private static EventShot? Dark(EventChronicle chronicle, double now, out double nearest)
    {
        nearest = double.MaxValue;
        foreach (var hole in chronicle.Bodies)
        {
            if (!WorldEventVisuals.IsDark(hole)) continue; Vec3d at = hole.AbsolutePosition(now); CelestialBody? moon = null;
            foreach (var b in chronicle.Bodies) if (!WorldEventVisuals.IsDark(b) && b.Parent is not null
                && (b.AbsolutePosition(now) - at).Length is var d && d < nearest) { nearest = d; moon = b; }
            if (moon is null || nearest > 4e8) continue;
            Vec3d here = moon.AbsolutePosition(now), away = (here - at).Normalized(), night = here.Normalized();
            night -= away * Vec3d.Dot(night, away);
            night = night.LengthSquared < .01 ? Vec3d.Cross(away, Vec3d.UnitY).Normalized() : night.Normalized();
            // Close in, the moon stands before it, seen from its night side so that faint light and glowing cracks show.
            // Far out there is only the thing itself and the bent sky.
            return nearest < 1.2e7 ? new(EventView.DarkMass, 40, moon.Name, at, here - away * (moon.Radius * 1.5),
                (away * .66 + night * .75 + Vec3d.UnitY * .12).Normalized(), moon.Radius * 4.4, Vec3d.UnitY, true, true)
                : new(EventView.DarkMass, 41, moon.Name, at, at, (away * .5 + night * .8 + Vec3d.UnitY * .3).Normalized(),
                    Lensing.HorizonRadius(hole.GravitationalParameter) * 32, Vec3d.UnitY, nearest < 1.5e8, true);
        }
        return null;
    }

    private static Vec3d RockAt(Strike s, double now) => s.Body.AbsolutePosition(now) + OrbitalMechanics.ToStateVectors(s.Path, now).Position;

    private static EventShot Orbiting(EventView view, int cut, string subject, CelestialBody around, double distance, double now, bool live, double high = .22)
    {
        Vec3d at = around.AbsolutePosition(now), sun = -at.Normalized(), side = Vec3d.Cross(sun, Vec3d.UnitY).Normalized();   // three-quarter light
        return new(view, cut, subject, at, at, (sun * .62 + side * .75 + Vec3d.UnitY * high).Normalized(), distance, Vec3d.UnitY, live, view != EventView.Ring);
    }

    private static EventShot Falling(FlightSession session, Strike s, double now, in Vec3d craft)
    {
        double until = s.Landing - now;
        Vec3d ground = s.Ground(now), up = s.Turned(s.Site, now), rock = until > 0 ? RockAt(s, now) : ground, centre = s.Body.AbsolutePosition(now);
        double rise = until > 0 ? 0 : EventPhysics.CloudTop(s.Energy) * .42 * (1 - Math.Exp(until / 45));
        var view = until > 0 ? EventView.Fireball : EventView.Impact; Vec3d subject = until > 0 ? rock : ground + up * rise;
        // Whoever is close enough sees it from where they are; that is worth more than any other angle.
        if (ReferenceEquals(session.Vessel.Parent, s.Body) && (craft - ground).Length < 4e5
            && (craft - centre).Length - s.Body.Radius < 1e5) return FromCraft(session,
            new(view, 20, s.Body.Name, subject, default, default, 0, default, true, true), craft, now);
        Vec3d along = s.Turned(s.Along, now), across = Vec3d.Cross(along, up).Normalized();
        if (Vec3d.Dot(across, centre) > 0) across = -across;   // keeps the sun behind the camera
        if (until > 14) { Vec3d back = (across * .80 + along * .20 + (rock - centre).Normalized() * .30).Normalized();
            return new(view, 21, s.Body.Name, subject, rock - (rock - ground).Normalized() * -5000, back, 17000, (rock - centre).Normalized(), true, true); }
        Vec3d eye = ground + across * HeadingBack - along * 6000 + up * HeadingUp, look = subject + up * 2500 - eye;
        return new(view, 22, s.Body.Name, subject, eye + look, -look.Normalized(), look.Length, up, true, true);
    }

    /// <summary>Over the craft's shoulder, with the event in the middle and the craft a little to the left.</summary>
    private static EventShot FromCraft(FlightSession session, EventShot shot, in Vec3d craft, double now)
    {
        Vec3d up = (craft - session.Vessel.Parent.AbsolutePosition(now)).Normalized(), to = shot.Place - craft, flat = to - up * Vec3d.Dot(to, up);
        if (flat.LengthSquared < 1e-6 * to.LengthSquared) flat = Vec3d.Cross(up, Vec3d.UnitX);
        flat = flat.Normalized(); double size = Math.Max(12, session.Active.Loadout.HeightMeters), back = size * 2.1;
        Vec3d eye = craft - flat * back + Vec3d.Cross(flat, up) * (back * .42) - up * (size * .25), look = shot.Place - eye;
        // Lift what lies on the horizon to the lower third instead of the middle.
        look = look.Normalized() + up * .10; return shot with { Focus = eye + look.Normalized() * back, Toward = -look.Normalized(), Distance = back, Up = up };
    }

    internal void Toggle(FlightSession session) { if (Active) { Stop(); return; } if (See(session) is not { } shot) return; Active = true;
        _shot = shot; _cut = 0; }
    internal void Stop() => Active = false;
    internal void Scroll(float amount) => _zoom = Math.Clamp(_zoom * Math.Pow(1.2, -amount), .15, 8);

    /// <summary>Dragging looks around from the suggested view, which goes on following the event.</summary>
    internal void Turn(IMouse mouse, bool allowed, GameSettings settings) {
        double yaw = _camera.Yaw, pitch = _camera.Pitch; _camera.Update(mouse, allowed, settings); if (Active) {
        _yaw += _camera.Yaw - yaw; _pitch += _camera.Pitch - pitch; } }

    internal void Turn(double right, double up) { _yaw -= right; _pitch -= up; }

    internal void Frame(FlightSession session, double frameSeconds)
    {
        if (!Active) return; if (See(session) is not { } shot) { Stop(); return; }
        if (shot.Cut != _cut) { _cut = shot.Cut; _seconds = _yaw = _pitch = 0; _zoom = 1; _captionAge = 99; }
        _shot = shot; if (!session.Paused) _seconds += Math.Min(frameSeconds, .1);
        Vec3d axis = Math.Abs(Vec3d.Dot(shot.Up, Vec3d.UnitY)) < .95 ? Vec3d.UnitY
            : Vec3d.UnitX, local = FlightCameraFrame.Upright(shot.Up, axis).Conjugate().Rotate(shot.Toward);
        double settle = Math.Exp(-_seconds / 2.5), drift = shot.Grand && shot.Cut != 20 ? .006 * _seconds : 0;
        _camera.Up = shot.Up; _camera.Axis = axis; _camera.Focus = shot.Focus;
        _camera.Distance = shot.Distance * _zoom * (shot.Cut is 20 or 10 ? 1 : 1 + .12 * settle);
        _camera.Yaw = Math.Atan2(local.X, local.Z) + drift + _yaw; _camera.Pitch = Math.Clamp(Math.Asin(Math.Clamp(local.Y, -1, 1)) + _pitch, -1.55, 1.55);
    }

    /// <summary>The bars and caption while watching, or the offer to watch. Returns the height it takes at the top of the screen.</summary>
    internal float DrawUi(GameServices services, FlightSession session, Vector2 screen, bool instruments, double frameSeconds)
    {
        var shot = Active ? _shot : See(session); double open = Active && _shot.Grand ? 1 : 0;
        _bars += (open - _bars) * (1 - Math.Exp(-frameSeconds / .35)); float bar = (float)(screen.Y * .105 * _bars); var over = Canvas.Foreground;
        if (bar > .5f) { uint black = Theme.Color(new Vector4(0, 0, 0, 1)); over.Fill(Vector2.Zero, new(screen.X, bar), black);
            over.Fill(new(0, screen.Y - bar), screen, black); }
        if (shot is not { } s || !Active && (!s.Live || !instruments)) return 0;
        if ((_captionAge += frameSeconds) > .5 || _title.Length == 0) { _captionAge = 0; _title = s.Title; _where = Where(session, s); }
        string key = services.Keys.NameOf(GameAction.WatchEvent);
        if (Active)
        {
            float y = screen.Y - Math.Max(bar, 54) / 2; over.TextOver(Fonts.Strong, new(28, y - 8), _title, Theme.Color(Theme.Text), new(0, .5f));
            over.TextOver(Fonts.Small, new(28, y + 10), _where, Theme.Color(Theme.Dim), new(0, .5f));
            over.TextOver(Fonts.Small, new(screen.X - 28, y), $"{key} returns to the craft", Theme.Color(Theme.Dim), new(1, .5f)); return 0;
        }
        // Offered once per event, and most of them last a minute: it says what the key does, and beats until it has been read.
        string offer = $"Press {key} to watch · {_where}"; if (s.Title != _offered) { _offered = s.Title; _offerAge = 0; } _offerAge += frameSeconds;
        float width = Math.Max(Fonts.Strong.Width(_title), Fonts.Small.Width(offer)) + 70 + Math.Max(0, Fonts.Body.Width(key) - 26);
        Vector2 min = Canvas.Snap(new((screen.X - width) / 2, 14)), size = new(width, 44); var canvas = Kit.BeginPanel("watch-event", min, size);
        if (Kit.Hit("watch", min, size, out _, out float glow, "Look at it; the craft stays under control")) Toggle(session);
        float cap = Math.Max(50, 24 + Kit.KeyCap(canvas, min + new Vector2(14, 22), key));
        canvas.Text(Fonts.Strong, min + new Vector2(cap, 14), _title, Theme.Color(Theme.Mix(Theme.Accent, Theme.Text, glow)), new(0, .5f));
        canvas.Text(Fonts.Small, min + new Vector2(cap, 31), offer, Theme.Color(Theme.Text), new(0, .5f));
        canvas.Outline(min + Vector2.One, min + size - Vector2.One, Theme.Color(Theme.Accent, _offerAge < 12 ? .55f + .45f * MathF.Cos((float)_offerAge * 4) : .5f), 6, 1.6f);
        Kit.EndPanel(); return size.Y + 8;
    }

    /// <summary>How far off, and on the same body which way.</summary>
    internal static string Where(FlightSession session, in EventShot shot)
    {
        double now = session.Clock.CurrentSeconds; Vec3d craft = session.Vessel.AbsolutePosition(now), to = shot.Place - craft;
        string far = Format.Distance(to.Length) + " away";
        if (shot.View is not (EventView.Fireball or EventView.Impact) || session.Vessel.Parent.Name != shot.Subject
            || to.Length > session.Vessel.Parent.Radius) return far;
        Vec3d up = (craft - session.Vessel.Parent.AbsolutePosition(now)).Normalized(), axis = session.Vessel.Parent.Rotation?.SpinAxis ?? Vec3d.UnitY,
            east = Vec3d.Cross(axis, up).Normalized(), north = Vec3d.Cross(up, east);
        return $"{Format.Distance(to.Length)} {Compass(Math.Atan2(Vec3d.Dot(to, east), Vec3d.Dot(to, north)))} of you";
    }
    private static readonly string[] Points = ["north", "north-east", "east", "south-east", "south", "south-west", "west", "north-west"];
    internal static string Compass(double radians) => Points[((int)Math.Round(radians / (Math.PI / 4)) % 8 + 8) % 8];
}
