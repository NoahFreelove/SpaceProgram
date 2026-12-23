using System;
using System.Collections.Generic;
using System.Linq;
using Engine.Core;
using Engine.Sim;
using Game.Core.Content;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using Game.Scripting;

namespace Game.Core.Scripts;

/// <summary>One thing a script can read.</summary>
/// <param name="Name">As a script writes it, such as <c>flight.altitude</c>.</param>
public sealed record ScriptReading(string Name, string Unit, string Meaning);

/// <summary>One thing a script can call.</summary>
/// <param name="Call">With its arguments, as it is shown to people.</param>
/// <param name="Needs">What a mod has to declare for it; null when anybody may.</param>
public sealed record ScriptCommand(string Name, string Call, ScriptRight? Needs, string Meaning);

/// <summary>Everything of the game that a script can reach: a list of readings and a list of commands. docs/SCRIPTING.md shows both, and a test compares them.</summary>
/// <remarks>Metres, seconds, kilograms and newtons throughout; angles are in degrees, because that is what the instruments show. There is nothing here that
/// moves a craft, changes an orbit or a mode, or knows the real time: a program flies as a pilot does.</remarks>
public static class GameInterface
{
    /// <summary>The state of things at one moment, for all scripts that have a turn then.</summary>
    internal sealed class Moment(FlightSession session)
    {
        internal readonly FlightSession Session = session; internal readonly FlightTelemetry T = session.Telemetry; internal readonly ManeuverReadout? Burn = session.Maneuver; internal ScriptMachine Machine = null!;
        internal CelestialBody Body => Session.Vessel.Parent; internal CraftLoadout Craft => Session.Active.Loadout;
        internal ScriptValue Text(string text) => Machine.Text(Cut(text, 200));
    }
    /// <summary>Names of craft and worlds come out of files, and a script has no room for just any of them.</summary>
    internal static string Cut(string text, int most) => text.Length > most ? text[..most] : text;
    private sealed record Reading(string Name, string Unit, string Meaning, Func<Moment, ScriptValue> Read);

    private const string M = "m", S = "s", Speed = "m/s", Kg = "kg", N = "N", Degrees = "degrees", Share = "0 to 1", YesNo = "true or false", Word = "text", None = "";
    private static ScriptValue Orbit(Moment m, Func<OrbitSummary, double> value) => m.T.Orbit is { } o ? value(o) : ScriptValue.Nil;
    private static ScriptValue Career(Moment m, Func<IScriptCareer, double> value) => m.Session.Computer.Career is { } c ? value(c) : ScriptValue.Nil;
    private static double Over(Moment m, in Vec3d way) => Vec3d.Dot(m.T.SurfaceVelocity, way);
    private static string Doing(StageCommand command) => command == StageCommand.DeployParachutes ? "parachutes" : command.ToString().ToLowerInvariant();
    private static double Part(double some, double all) => all > 0 ? some / all : 0;

    private static readonly (string Name, Reading[] Fields)[] Tables =
    [
        ("flight",
        [
            new("time", S, "since the start of the flight", m => m.Session.MissionSeconds),
            new("clock", S, "the clock of the whole world, for `ship.plan` and `ship.warp_to`", m => m.Session.Clock.CurrentSeconds),
            new("altitude", M, "above sea level", m => m.T.AltitudeDatum),
            new("height", M, "from the lowest part of the craft down to the ground or the water; 0 for one that swims", m => Math.Abs(m.T.AltitudeTerrain) < 1e-3 ? 0 : m.T.AltitudeTerrain),
            new("vertical_speed", Speed, "upwards; less than 0 on the way down", m => m.T.VerticalSpeed),
            new("horizontal_speed", Speed, "over the ground", m => m.T.HorizontalSpeed),
            new("speed_east", Speed, "over the ground; less than 0 towards the west", m => Over(m, m.T.East)),
            new("speed_north", Speed, "over the ground; less than 0 towards the south", m => Over(m, m.T.North)),
            new("surface_speed", Speed, "past the ground and the air, in all directions together", m => m.T.SurfaceSpeed),
            new("orbital_speed", Speed, "as orbits count it, without the turning of the world", m => m.T.OrbitalSpeed),
            new("pitch", Degrees, "of the nose above the horizon: 90 is straight up", m => m.T.PitchDegrees),
            new("heading", Degrees, "of the nose on the compass: 0 is north, 90 is east", m => m.T.HeadingDegrees),
            new("climb_angle", Degrees, "of the way it is going over the ground, above the horizon", m => m.T.SurfaceSpeed > 0 ? Math.Atan2(m.T.VerticalSpeed, m.T.HorizontalSpeed) * 180 / Math.PI : 0),
            new("roll", Degrees, "about the long axis", m => m.T.RollDegrees),
            new("latitude", Degrees, "north of the equator", m => m.T.LatitudeDegrees),
            new("longitude", Degrees, "east", m => m.T.LongitudeDegrees),
            new("situation", Word, "prelaunch, landed, splashed (in the water), flying, suborbital, orbiting or escaping", m => m.Text(m.T.Situation.ToString().ToLowerInvariant())),
            new("landed", YesNo, "standing on the ground, lying on another craft or in the water. A craft that has just come down on water rolls about for some seconds", m => m.T.Mode == VesselMode.Landed),
            new("pressure", None, "of the air; 1 is Terra at sea level", m => m.T.PressureAtm),
            new("air_density", "kg/m3", "", m => m.T.AirDensity),
            new("dynamic_pressure", "Pa", "the push of the air", m => m.T.DynamicPressure),
            new("mach", None, "times the speed of sound", m => m.T.Mach),
            new("angle_of_attack", Degrees, "between the nose and the way through the air", m => m.T.AngleOfAttackDegrees),
            new("g_force", "g", "what somebody aboard feels", m => m.T.GForce),
            new("sunlight", None, "1 in full sun at home, 0 in the shadow", m => m.T.Sunlight),
            new("warp", None, "how many times faster time goes", m => m.Session.RequestedWarp),
        ]),
        ("orbit",
        [
            new("apoapsis", M, "highest point above sea level; `math.huge` on the way out of here", m => Orbit(m, o => o.ApoapsisAltitude)),
            new("periapsis", M, "lowest point above sea level; less than 0 when the way leads into the ground", m => Orbit(m, o => o.PeriapsisAltitude)),
            new("time_to_apoapsis", S, "", m => Orbit(m, o => o.TimeToApoapsis)),
            new("time_to_periapsis", S, "", m => Orbit(m, o => o.TimeToPeriapsis)),
            new("period", S, "once round", m => Orbit(m, o => o.PeriodSeconds)),
            new("eccentricity", None, "0 is a circle; 1 and more does not come back", m => Orbit(m, o => o.Eccentricity)),
            new("inclination", Degrees, "against the equator", m => Orbit(m, o => o.InclinationRadians * 180 / Math.PI)),
        ]),
        ("craft",
        [
            new("name", Word, "", m => m.Text(m.T.VesselName)),
            new("mass", Kg, "", m => m.T.MassKg),
            new("weight", N, "what the world here pulls it down with; `craft.weight / craft.max_thrust` is the throttle that carries it", m => m.T.MassKg * m.Body.GravitationalParameter / m.T.Position.LengthSquared),
            new("throttle", Share, "", m => m.T.Throttle),
            new("thrust", N, "of the engines now", m => m.T.ThrustNewtons),
            new("max_thrust", N, "of the engines at full throttle, at this height", m => m.T.MaxThrustNewtons),
            new("max_acceleration", "m/s2", "what full throttle would give, without gravity", m => Part(m.T.MaxThrustNewtons, m.T.MassKg)),
            new("delta_v", Speed, "what all stages have left", m => m.T.TotalDeltaV),
            new("stage_delta_v", Speed, "what the burning stage has left", m => m.T.StageDeltaV),
            new("stage_burn_time", S, "how long the burning stage lasts at full throttle", m => m.T.StageBurnSeconds),
            new("stages", None, "how often `ship.stage` can still be called", m => m.Craft.RemainingStages.Count),
            new("stage_spent", YesNo, "time for `ship.stage`: no engine is lit yet, or those that are have burned out, and there are more to come", m => m.Session.StageSpent || m.Craft.ActiveFuelKg <= 0 && m.T.MaxThrustNewtons <= 0 && m.Craft.RemainingStages.Any(s => s.ArmEngineGroupIds.Count > 0)),
            new("next_stage", Word, "what `ship.stage` would do: ignition, separate, release, jettison or parachutes; none if there is no other", m => m.Text(Doing(StageAnalysis.CommandOf(StageAnalysis.NextSteps(m.Craft))))),
            new("fuel", Kg, "in all tanks", m => m.T.FuelKg),
            new("stage_fuel", Kg, "for the engines of the burning stage", m => m.T.StageFuelKg),
            new("monopropellant", Kg, "for the small thrusters", m => m.T.MonopropellantKg),
            new("charge", Share, "of the batteries", m => Part(m.T.ChargeJoules, m.T.ChargeCapacityJoules)),
            new("stress", None, "on the joints; at 1 something breaks", m => m.T.Stress),
            new("heat", None, "of the hottest part; at 1 it is lost", m => m.T.HeatLoad),
            new("has_lights", YesNo, "there are lamps on it", m => m.Craft.HasLights),
            new("lights", YesNo, "they are on", m => m.Session.Controls.Lights && m.Craft.HasLights),
            new("seats", None, "for people", m => m.Craft.CrewCapacity),
            new("gear_down", YesNo, "", m => m.Session.Active.GearDeployed && m.Craft.HasLandingGear),
            new("parachutes", None, "still packed", m => m.Session.Parachutes?.Packed ?? 0),
            new("parachutes_open", None, "", m => m.Session.Parachutes?.Open ?? 0),
            new("parachute_state", Word, "what would become of a packed one here: waiting in thin air, safe, risky or unsafe; none if there is none", m => m.Text(m.T.Chutes.ToString().ToLowerInvariant())),
            new("damaged", YesNo, "something has been lost already", m => m.T.Condition != HullCondition.Intact),
            new("has_control", YesNo, "somebody or something aboard obeys", m => m.T.HasControl),
            new("connected", YesNo, "an antenna reaches home", m => m.T.Connected),
        ]),
        ("body",
        [
            new("name", Word, "of the world whose pull counts here", m => m.Text(m.Body.Name)),
            new("radius", M, "up to sea level", m => m.Body.Radius),
            new("mu", "m3/s2", "strength of its pull: a circle at the distance r from the middle takes the speed `math.sqrt(body.mu / r)`", m => m.Body.GravitationalParameter),
            new("gravity", "m/s2", "here", m => m.Body.GravitationalParameter / m.T.Position.LengthSquared),
            new("air_height", M, "where the air ends; 0 without any", m => m.Body.Atmosphere?.TopAltitude ?? 0),
            new("air_density", "kg/m3", "at sea level; 0 without any", m => m.Body.Atmosphere?.SeaLevelDensity ?? 0),
            new("day", S, "once round itself; `math.huge` if it does not turn", m => m.Body.Rotation?.SiderealPeriodSeconds ?? double.PositiveInfinity),
        ]),
        ("target",
        [
            new("name", Word, "of the craft or world that is targeted", m => m.T.Target is { } a ? m.Text(a.Name) : ScriptValue.Nil),
            new("distance", M, "", m => m.T.Target is { } a ? a.Distance : ScriptValue.Nil),
            new("closing_speed", Speed, "less than 0 when it gets further away", m => m.T.Target is { } a ? a.ClosingSpeed : ScriptValue.Nil),
            new("closest_distance", M, "how near the two come if nobody does anything", m => m.T.Target is { } a ? a.ClosestApproachDistance : ScriptValue.Nil),
            new("time_to_closest", S, "", m => m.T.Target is { } a ? a.ClosestApproachSeconds : ScriptValue.Nil),
        ]),
        ("burn",
        [
            new("delta_v", Speed, "what is left of the next planned burn", m => m.Burn is { } b ? b.RemainingDeltaV : ScriptValue.Nil),
            new("duration", S, "at full throttle; `math.huge` if the fuel does not last", m => m.Burn is { } b ? b.BurnSeconds : ScriptValue.Nil),
            new("time_to_ignition", S, "so that the middle of the burn falls on its moment", m => m.Burn is { } b ? b.TimeToIgnition : ScriptValue.Nil),
            new("time_to_node", S, "until that moment", m => m.Burn is { } b ? b.TimeToNode : ScriptValue.Nil),
        ]),
        ("career",
        [
            new("here", YesNo, "this flight belongs to a career", m => m.Session.Computer.Career is not null),
            new("pilot", Word, "the name of whoever flies this craft; nil if nobody is aboard", m => m.Session.Computer.Career?.PilotOf(m.T.VesselName) is { } name ? m.Text(name) : ScriptValue.Nil),
            new("days", None, "since it began", m => Career(m, c => c.Days)),
            new("funds", None, "", m => Career(m, c => c.Funds)),
            new("science", None, "", m => Career(m, c => c.Science)),
            new("reputation", None, "", m => Career(m, c => c.Reputation)),
        ]),
    ];

    /// <summary>All readings, table by table.</summary>
    public static IReadOnlyList<ScriptReading> Readings { get; } = Tables.SelectMany(t => t.Fields.Select(f => new ScriptReading($"{t.Name}.{f.Name}", f.Unit, f.Meaning))).ToArray();

    /// <summary>What events are called. The same names as in the rest of a mod, which has its own words for some.</summary>
    internal static readonly Dictionary<FlightEventKind, string> EventNames = Enum.GetValues<FlightEventKind>()
        .Except([FlightEventKind.WarpChanged, FlightEventKind.WarpLimited, FlightEventKind.Message, FlightEventKind.DebrisRemoved, FlightEventKind.CraftRemoved]).ToDictionary(k => k, k => k switch
        {
            FlightEventKind.EnteredAtmosphere => "reentry", FlightEventKind.LeftAtmosphere => "space", FlightEventKind.BodyChanged => "enteredBody", FlightEventKind.OrbitReached => "orbit",
            FlightEventKind.BodyImpact => "impact", FlightEventKind.ScienceCollected => "science", FlightEventKind.PropellantLow => "monopropellantGone", _ => Lower(k.ToString())
        });
    internal static string Lower(string name) => char.ToLowerInvariant(name[0]) + name[1..];
    /// <summary>What a career has to tell besides.</summary>
    internal static readonly string[] CareerEvents = ["missionAccepted", "missionCompleted", "missionFailed", "objectiveMet"];
    /// <summary>Everything that <c>on</c> and <c>wait_for</c> know.</summary>
    public static IReadOnlyList<string> Events { get; } = [.. EventNames.Values, .. CareerEvents];

    /// <summary>What <c>ship.hold</c> knows.</summary>
    internal static readonly (string Name, SasMode Mode, SpeedFrame? Frame)[] Directions =
    [
        ("attitude", SasMode.Hold, null), ("prograde", SasMode.Prograde, SpeedFrame.Orbit), ("retrograde", SasMode.Retrograde, SpeedFrame.Orbit),
        ("surface_prograde", SasMode.Prograde, SpeedFrame.Surface), ("surface_retrograde", SasMode.Retrograde, SpeedFrame.Surface), ("normal", SasMode.Normal, null), ("antinormal", SasMode.AntiNormal, null),
        ("up", SasMode.RadialOut, null), ("down", SasMode.RadialIn, null), ("burn", SasMode.Maneuver, null), ("target", SasMode.Target, null), ("away_from_target", SasMode.AntiTarget, null),
    ];
    public static IReadOnlyList<string> DirectionNames { get; } = Directions.Select(d => d.Name).ToArray();

    private static readonly List<ScriptCommand> _commands = [];
    /// <summary>All commands that the game adds to the language.</summary>
    public static IReadOnlyList<ScriptCommand> Commands => _commands;
    /// <summary>One for all scripts there are.</summary>
    internal static ScriptHost Host { get; } = Build();

    /// <summary>Lua that every program finds there already.</summary>
    /// <summary>Letters in a name, and in what somebody says at a time.</summary>
    internal const int WhoLength = 60, LineLength = 400;
    internal const string PreludeName = "game.lua", Prelude = """
        function wait_until(condition, seconds)
          if type(condition) ~= "function" then
            error("wait_until needs a function, as in: wait_until(function() return flight.altitude > 1000 end)", 2)
          end
          local start = flight.clock
          while not condition() do
            if seconds and flight.clock - start >= seconds then return false end
            wait(0.1)
          end
          return true
        end
        """;

    private static ScriptHost Build()
    {
        var host = new ScriptHost(); foreach (var (name, fields) in Tables) host.Table(name, fields.Select(f => f.Name).ToArray());
        static RunningScript Script(ScriptCall c) => (RunningScript)c.Machine.Owner!;

        // Time.
        void Waits(string name, string call, string meaning, ScriptFunctionBody body, params ScriptParameter[] parameters) { _commands.Add(new(name, call, null, meaning)); host.WaitingFunction(name, 20, body, parameters); }
        Waits("wait", "wait(seconds)", "Does nothing for so long. The game goes on.", c => c.Wait(Script(c).Computer.WakeAfter(Math.Max(0, c.Number(0)))), ScriptParameter.Number("seconds", double.MinValue, FlightComputer.LongestWait));
        _commands.Add(new("wait_until", "wait_until(function, seconds)", null, "Waits until the function gives true. Gives false if the seconds are over before that; they can be left out."));
        Waits("wait_for", "wait_for(event, seconds)", "Waits for something to happen, and gives what is known about it: a table with `name`, `time`, `subject`, `text`, `amount` and `body`. Nil if the seconds are over before that.",
            c => { Known(c); c.Wait(c[1].IsNil ? long.MaxValue : Script(c).Computer.WakeAfter(c.Number(1))); }, ScriptParameter.Text("event", 60), ScriptParameter.Number("seconds", 0, FlightComputer.LongestWait).Optional());
        void Plain(string name, string call, string meaning, ScriptFunctionBody body, params ScriptParameter[] parameters) { _commands.Add(new(name, call, null, meaning)); host.Function(name, 20, body, parameters); }
        Plain("on", "on(event, function)", "Calls the function each time this happens, with the same table. The program goes on in the meantime.", c => { Known(c); Script(c).Listen(c.Text(0), c[1]); }, ScriptParameter.Text("event", 60), ScriptParameter.Function("function"));
        static void Known(ScriptCall c)
        {
            string name = c.Text(0); if (Events.Contains(name)) return;
            string? near = Events.FirstOrDefault(e => string.Equals(e, name.Replace("_", "").Replace(" ", ""), StringComparison.OrdinalIgnoreCase)); throw c.Fail(near is null ? $"there is no event called '{name}'" : $"there is no event called '{name}'; it is '{near}'");
        }

        // What can be seen. Looking costs far more than counting does: the shape of the ground is worked out anew for every place.
        _commands.Add(new("ground.look", "ground.look(east, north)", null, "Looks at the ground so many metres east and north of the place right below the craft. Gives its slope in degrees, as the landing panel shows it, how many metres higher it is there, and its latitude and longitude. "
            + "Nil over water, and more than 5 km from the craft. Four looks fill a turn."));
        host.Function("ground.look", 1000, c => { if (Script(c).Computer.Session.LookAt(c.Number(0), c.Number(1)) is { } seen) { c.Return(seen.SlopeDegrees); c.Return(seen.Rise); c.Return(seen.Latitude); c.Return(seen.Longitude); } else c.Return(ScriptValue.Nil); },
            ScriptParameter.Number("east"), ScriptParameter.Number("north"));

        // The controls. Each of these gives true, or false and why the craft does not obey.
        void Ship(string name, string call, string meaning, Func<ScriptCall, FlightSession, string?> body, params ScriptParameter[] parameters)
        {
            _commands.Add(new($"ship.{name}", $"ship.{call}", ScriptRight.Fly, meaning));
            host.Function($"ship.{name}", 40, c =>
            {
                Allowed(c, ScriptRight.Fly, $"ship.{name}"); var computer = Script(c).Computer; string? why = computer.TakeControls(Script(c)) ?? body(c, computer.Session);
                c.Return(why is null); if (why is not null) c.Return(why);
            }, parameters);
        }
        static void Allowed(ScriptCall c, ScriptRight right, string what)
        {
            if (Script(c) is { } s && !s.Program.May.Contains(right)) throw c.Fail(s.Program.IsOwn ? $"a program of your own cannot use {what}; that takes a mod" : $"{what} is not something this script may do: its entry in scripts/ has to say \"may\": [\"{right}\"]");
        }
        static ScriptParameter Yes(string name) => ScriptParameter.Boolean(name);
        Ship("throttle", "throttle(share)", "0 is off, 1 is full, and the lever stops there.", (c, s) =>
        {
            // Weight over thrust is infinite in the moment a stage runs dry. That is as far as the lever goes, and no reason to stop flying.
            if (c[0].AsNumber is not { } share || double.IsNaN(share)) throw c.Fail("ship.throttle: 'share' should be a number from 0 to 1");
            s.Controls.Throttle = Math.Clamp(share, 0, 1); return null;
        }, ScriptParameter.Any("share"));
        Ship("point", "point(pitch, heading)", "Turns the nose there and keeps it there, as the world turns below: degrees above the horizon, and on the compass.", (c, s) => s.Point(c.Number(0), c.Number(1)), ScriptParameter.Number("pitch"), ScriptParameter.Number("heading"));
        Ship("hold", "hold(direction)", "Turns the nose there and keeps it there: one of the directions below.", (c, s) =>
        {
            string name = c.Text(0); int at = Array.FindIndex(Directions, d => d.Name == name); if (at < 0) throw c.Fail($"there is no direction '{name}'; there are {string.Join(", ", DirectionNames)}");
            return s.Face(Directions[at].Mode, Directions[at].Frame);
        }, ScriptParameter.Text("direction", 60));
        Ship("steer", "steer(pitch, yaw, roll)", "Moves the stick and leaves it there, from -1 to 1 each. `ship.steer(0, 0, 0)` lets go of it.", (c, s) => { s.Computer.Stick = new(Math.Clamp(c.Number(0), -1, 1), Math.Clamp(c.Number(2, 0), -1, 1), Math.Clamp(c.Number(1), -1, 1)); return null; },
            ScriptParameter.Number("pitch"), ScriptParameter.Number("yaw"), ScriptParameter.Number("roll").Optional());
        Ship("stage", "stage()", "Fires the next stage.", (_, s) => s.Asked(s.Stage));
        Ship("gear", "gear(down)", "Landing legs out, or in. Once a second at most.", (c, s) => s.Active.GearDeployed == c.Boolean(0) && s.Active.Loadout.HasLandingGear ? null : s.Computer.Moves(panels: false) ?? s.Asked(s.ToggleGear), Yes("down"));
        Ship("lights", "lights(on)", "The lamps on the outside.", (c, s) => s.Controls.Lights == c.Boolean(0) ? null : s.Asked(s.ToggleLights), Yes("on"));
        Ship("thrusters", "thrusters(on)", "The small ones that turn and shift the craft.", (c, s) => s.Controls.Rcs == c.Boolean(0) ? null : s.Asked(s.ToggleThrusters), Yes("on"));
        Ship("panels", "panels(open)", "Solar panels that fold. Once a second at most.", (c, s) => s.Asked(() => s.SetPanels(c.Boolean(0))), Yes("open"));
        Ship("parachutes", "parachutes()", "Lets go of all that are packed.", (_, s) => s.Asked(() => s.DeployParachutes()));
        Ship("plan", "plan(clock, prograde, normal, up)", "Plans a burn for a moment of `flight.clock`: m/s along the way, across it and away from the world.", (c, s) => s.PlanBurn(c.Number(0), new(c.Number(1), c.Number(2, 0), c.Number(3, 0))),
            ScriptParameter.Number("clock"), ScriptParameter.Number("prograde", -1e6, 1e6), ScriptParameter.Number("normal", -1e6, 1e6).Optional(), ScriptParameter.Number("up", -1e6, 1e6).Optional());
        Ship("clear_plan", "clear_plan()", "Forgets all planned burns.", (_, s) => { s.Plan.Clear(); return null; });
        Ship("warp_to", "warp_to(clock)", "Lets time run faster until then, and slows down in time.", (c, s) => s.Computer.Warp(Script(c), c.Number(0)), ScriptParameter.Number("clock"));
        _commands.Add(new("ship.let_go", "ship.let_go()", ScriptRight.Fly, "Gives the controls back to the pilot, with the throttle and the nose as they are."));
        host.Function("ship.let_go", 20, c => { Allowed(c, ScriptRight.Fly, "ship.let_go"); Script(c).Computer.LetGo(Script(c)); });

        // The story.
        void Story(string name, string call, ScriptRight right, string meaning, ScriptFunctionBody body, params ScriptParameter[] parameters)
        { _commands.Add(new(name, call, right, meaning)); host.Function(name, 60, c => { Allowed(c, right, name); body(c); }, parameters); }
        Story("say", "say(who, text)", ScriptRight.Speak, "Somebody speaks on the radio: one of the people in `characters`, or any other name. Gives the seconds until it has been said, or false if there is too much to say already.", c =>
        { if (Script(c).Computer.Say(Script(c), FoundMods.Printable(c.Text(0), WhoLength), FoundMods.Printable(c.Text(1), LineLength)) is { } seconds) c.Return(seconds); else c.Return(false); }, ScriptParameter.Text("who", WhoLength), ScriptParameter.Text("text", LineLength));
        Story("career.note", "career.note(name, value)", ScriptRight.Career, "Writes something down in the career: true, false, a number or a text. The flag is called `your-mod.name`, and missions, conversations and texts can wait for it. Gives false outside of a career.", c =>
        {
            string name = c.Text(0); if (name.Length == 0 || name.Any(ch => !char.IsAsciiLetterOrDigit(ch) && ch is not ('-' or '_'))) throw c.Fail("a note is called by letters, digits, '-' and '_'");
            var value = c[1]; string? text = value.AsBoolean is { } yes ? yes ? "true" : "false" : value.AsWhole?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? value.AsNumber?.ToString("R", System.Globalization.CultureInfo.InvariantCulture) ?? value.AsText;
            if (text is null || text.Length > 200 || value.AsNumber is { } number && !double.IsFinite(number) || !text.All(FoundMods.IsPrintable)) throw c.Fail("a note is true, false, an ordinary number or a short text in one line");
            c.Return(Script(c).Computer.Career?.Note(Script(c).Program.Pack!, name, text) ?? false);
        }, ScriptParameter.Text("name", 60), ScriptParameter.Any("value"));
        _commands.Add(new("career.flag", "career.flag(name)", null, "Reads any flag of the career as a text, those of the game included. Nil if it is not there."));
        host.Function("career.flag", 30, c => { if (Script(c).Computer.Career?.Flag(c.Text(0)) is { } flag) c.Return(flag); else c.Return(ScriptValue.Nil); }, ScriptParameter.Text("name", 100));
        Story("world.tell", "world.tell(flag)", ScriptRight.Events, "Tells the events in `events` that something has happened: those with this `onFlag` begin. Gives false if nothing in this world waits for it.", c => c.Return(Script(c).Computer.Session.Tell(c.Text(0))), ScriptParameter.Text("flag", 100));
        return host;
    }

    internal static void Show(Moment moment, ScriptMachine machine)
    {
        moment.Machine = machine;
        foreach (var (name, fields) in Tables) { var table = machine.Fields(name); for (int i = 0; i < fields.Length; i++) table[i] = fields[i].Read(moment); }
    }
}
