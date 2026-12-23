using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Flight;
using Game.Core.Vehicles;

namespace Game.Client.Flight;

// What the craft carries, top right. Only rows for things it has, and unasked only those that are running out or in use.
internal sealed partial class FlightHud
{
    private const float SystemsWidth = 232;
    private static readonly Vector4 Propellant = new(.46f, .72f, .9f, 1), Monopropellant = new(.72f, .66f, .95f, 1), Charge = new(.98f, .82f, .4f, 1),
        Shield = new(.9f, .6f, .35f, 1);

    private readonly record struct StoreRow(string Label, string Value, double Fraction, Vector4 Color, string? Tip = null, bool Sun = false, float Light = 0, bool Matters = false);
    private readonly record struct SystemLamp(string Label, LampState State, string Tip, bool Matters = false);
    private readonly List<StoreRow> _stores = []; private readonly List<SystemLamp> _lamps = []; private (object? Craft, bool Once) _linked;

    /// <summary>Returns the bottom edge.</summary>
    private float DrawSystems(FlightTelemetry t)
    {
        var corner = new Vector2(_screen.X - Margin, Margin); float shown = Panels.Shown(Instrument.Systems); if (shown < 1) Mark(Instrument.Systems, corner - new Vector2(24, 0), Icon.Gauge, 1 - shown); if (shown <= 0) return Margin + 24;
        const float row = 26; bool full = Panels.Of(Instrument.Systems) == Extent.Full; var stores = _stores.Where(s => full || s.Matters).ToArray(); var lamps = _lamps.Where(l => full || l.Matters).ToArray();
        float head = full ? 32 : 8, height = Panels.Tall(Instrument.Systems, head + stores.Length * row + (full ? 24 : 0) + (lamps.Length > 0 ? 28 : 0) + 6);
        var min = corner - new Vector2(SystemsWidth, 0); var canvas = Open(Instrument.Systems, "systems", min, new(SystemsWidth, height), "Systems");
        float x = min.X + 14, w = SystemsWidth - 28, y = min.Y + head; foreach (var s in stores) { DrawStore(canvas, s, new(x, y), w); y += row; }
        if (full) y = Kit.Row(canvas, new(x, y + 1), w, "Total mass", Format.Mass(t.MassKg)) + 5; float cell = lamps.Length > 0 ? (w - 6 * (lamps.Length - 1)) / lamps.Length : 0;
        for (int i = 0; i < lamps.Length; i++)
        {
            var (label, state, tip, _) = lamps[i]; var at = new Vector2(x + i * (cell + 6), y);
            Kit.Hit("lamp" + i, at, new(cell, 20), out bool hovered, out _, minor: true); if (hovered) Kit.Tooltip(tip);
            Kit.Lamp(canvas, at, new(cell, 20), label, state);
        }
        Shut(Instrument.Systems); return min.Y + height;
    }

    private static void DrawStore(Canvas canvas, in StoreRow s, Vector2 at, float width)
    {
        if (s.Tip is not null) { Kit.Hit(s.Label, at - new Vector2(4, 0), new(width + 8, 25), out bool hovered, out _, minor: true); if (hovered) Kit.Tooltip(s.Tip); }
        float end = canvas.Text(Fonts.Small, at + new Vector2(0, 7), s.Label, Theme.Color(Theme.Text), new(0, .5f));
        if (s.Sun) Icons.Draw(canvas, Icon.Light, new(end + 13, at.Y + 7), 6, Theme.Color(Theme.Mix(Theme.Faint, Charge, s.Light)), 1.2f);
        canvas.Text(Fonts.Small, at + new Vector2(width, 7), s.Value, Theme.Color(Theme.Dim), new(1, .5f));
        Kit.SegmentedBar(canvas, at + new Vector2(0, 16), new(width, 5), s.Fraction, s.Color);
    }

    private bool _chargeLow;
    private void Stores(FlightSession session, FlightTelemetry t, FlightPhase phase)
    {
        static double Share(double left, double all) => all > 0 ? left / all : 0; _stores.Clear();
        if (t.StageFuelCapacityKg > 0)
        {
            double left = Share(t.StageFuelKg, t.StageFuelCapacityKg);
            _stores.Add(new("Stage propellant", $"{t.StageFuelKg:N0} kg", left, Level(left, Propellant)));
        }
        if (t.FuelCapacityKg > t.StageFuelCapacityKg + 1)
        {
            double left = Share(t.FuelKg, t.FuelCapacityKg);
            _stores.Add(new(t.StageFuelCapacityKg > 0 ? "All stages" : "Propellant", $"{t.FuelKg:N0} kg", left, Propellant with { W = .65f }));
        }
        if (t.MonopropellantCapacityKg > 0)
        {
            double left = Share(t.MonopropellantKg, t.MonopropellantCapacityKg);
            _stores.Add(new("Monopropellant", $"{t.MonopropellantKg:N1} kg", left, Level(left, Monopropellant), "Feeds the thrusters (RCS).", Matters: session.Controls.Rcs || phase == FlightPhase.Docking));
        }
        if (t.ChargeCapacityJoules > 0)
        {
            // In time to do something about it, and until it is well over.
            double left = Share(t.ChargeJoules, t.ChargeCapacityJoules); _chargeLow = left < (_chargeLow ? .45 : .3); _stores.Add(ChargeRow(t) with { Matters = _chargeLow });
        }
        if (t.AblatorCapacityKg > 0)
        {
            double left = Share(t.AblatorKg, t.AblatorCapacityKg);
            _stores.Add(new("Heat shield", $"{t.AblatorKg:N0} kg", left, Level(left, Shield),
                "Coating that boils away instead of letting the craft heat up.", Matters: phase is FlightPhase.Descent && (t.HeatLoad > .15 || left < .99)));
        }
    }

    private static StoreRow ChargeRow(FlightTelemetry t)
    {
        double left = t.ChargeJoules / t.ChargeCapacityJoules, net = t.PowerWatts;
        string flow = Math.Abs(net) < .5 ? "steady" : $"{(net > 0 ? "+" : "−")}{Watts(Math.Abs(net))}";
        string sun = t.Sunlight > .05 ? $"Sunlight {t.Sunlight * 100:0}%" : "In shadow", lasts = net < -.5 && left > 0
            ? $"\nEmpty in {Rough(t.ChargeJoules / -net)}" : "";
        return new("Charge", $"{left * 100:0}% · {flow}", left, Level(left, Charge),
            $"{sun}\n{t.ChargeJoules / 3600:N0} of {t.ChargeCapacityJoules / 3600:N0} Wh{lasts}", true, (float)Math.Clamp(t.Sunlight, 0, 1));
    }
    private static string Watts(double w) => w < 999.5 ? $"{w:0} W" : $"{w / 1000:0.0} kW";
    private static string Rough(double seconds) => seconds < 90 ? $"{seconds:0} s" : seconds < 5400 ? $"{seconds / 60:0} min" : $"{seconds / 3600:0} h";

    /// <summary>How many people are in the craft, or in the one of a docked group that a part belongs to. Null in the sandbox, where nobody is named.</summary>
    private int? Aboard(FlightSession session, int? part = null)
    {
        if (Hatch?.Berths() is not { Count: > 0 } berths) return null;
        int? section = part is { } p ? session.Active.Loadout.Assembly.Sections.FirstOrDefault(s => s.Parts.Contains(p))?.Index : null;
        int people = 0; foreach (var b in berths) if (section is null || b.Section == section) people += b.Crew.Count; return people;
    }

    private void Lamps(FlightSession session, FlightTelemetry t)
    {
        var loadout = session.Active.Loadout; _lamps.Clear(); bool crew = loadout.CrewCapacity > 0;
        _lamps.Add(!t.HasControl ? new("No control", LampState.Alert, "Nobody and nothing aboard can fly this.", true) : crew && Aboard(session) == 0
            ? new("No crew", LampState.On, "Nobody is aboard. The capsule flies by itself.") : crew
            ? new("Pilot", LampState.On, session.Computer.Pilot is null ? "A pilot is at the controls." : "A pilot is aboard. A program is at the controls.")
            : new("Probe", LampState.On, "A probe core flies it, as long as there is power."));
        bool antenna = false; foreach (var p in loadout.Parts) antenna |= p.Definition.Antenna is not null;
        if (antenna || !crew)
        {
            // A craft that has never had a link does not miss it. One that has lost it wants to know.
            if (_linked.Craft != session.Active) _linked = (session.Active, false); if (t.Connected) _linked.Once = true;
            _lamps.Add(t.Connected ? new("Link", LampState.On, "An antenna reaches home.")
                : new("No link", _linked.Once && !crew ? LampState.Caution : LampState.Off, "No antenna aboard reaches home from here.", _linked.Once && !crew));
        }
    }
}
