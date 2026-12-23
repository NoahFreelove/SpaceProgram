using System;
using System.Collections.Generic;
using Engine.Core;
using Game.Client.Audio.Synth;
using Game.Core.Flight;

namespace Game.Client.Audio;

/// <summary>Owns the continuous flight sounds and turns flight events into one-shots.</summary>
internal sealed class FlightSoundscape(SoundBank bank, Mixer mixer)
{
    private readonly Dictionary<string, Voice> _loops = new(StringComparer.Ordinal);
    private readonly Queue<FlightEvent> _events = new();
    private FlightSoundState _state;
    private SplitMix64 _random = new(0x5041);
    private SasMode? _sas;
    private bool? _rcs;
    private string _vessel = "";
    private bool _flying, _canopy, _fuelWarned, _igniting;
    private double _g = 1, _creakWait = 2, _boomWait, _soak, _lastEngine, _lastSize, _breaks;
    private uint _take;
    private readonly Dictionary<string, double> _alarms = new(StringComparer.Ordinal);

    internal IReadOnlyDictionary<string, Voice> Loops => _loops;
    internal bool Flying => _flying;
    internal void On(FlightEvent e) => _events.Enqueue(e);
    internal bool IsOwn(string subject) => subject.Length == 0 || _vessel.Length == 0 || subject == _vessel;

    internal void Update(in FlightSoundState state, SasMode sas, bool rcs, string vessel, double seconds)
    {
        // Another craft is another flight: nothing it does differently is something that just happened.
        bool same = _flying && vessel == _vessel; var before = same ? _state : state; _state = state; _vessel = vessel; _flying = true;
        if (!same) { _canopy = _fuelWarned = false; _g = state.GForce; _soak = 0; _rcs = null; _sas = null; }
        if (_sas is { } wasSas && wasSas != sas) Interface(sas == SasMode.Off ? "switch.off" : wasSas == SasMode.Off ? "switch.on" : "switch.mode");
        if (_rcs is { } wasRcs && wasRcs != rcs) Interface(rcs ? "switch.on" : "switch.off", .9);
        _sas = sas; _rcs = rcs;
        while (_events.TryDequeue(out var e)) React(e);
        _canopy = state.Canopy ?? _canopy && !state.Landed && !state.Destroyed; _breaks = Math.Max(0, _breaks - seconds * 6);
        if (_igniting && state.ThrustNewtons > 0) Ignite();
        if (state.ThrustNewtons > 0) { _lastEngine = FlightMix.EngineGain(state.ThrustNewtons); _lastSize = FlightMix.EngineSize(state.ThrustNewtons, state.Engines); }

        foreach (var (id, level) in FlightMix.Compute(state, _canopy)) Loop(id, level);
        if (state.RcsFiring && !before.RcsFiring) Own("rcs.puff", .7);
        SonicBoom(before, seconds); Structure(before, seconds); Cautions(state, seconds);
    }

    private void Loop(string id, in LoopLevel level)
    {
        if (!_loops.TryGetValue(id, out var voice))
        {
            if (level.Gain <= 0 || bank.Find(id) is not { } clip) return;
            voice = new Voice(clip with { Loop = true }, Bus.Flight, 0) { Rise = id switch { "engine.roar" => .28f, "engine.crackle" => .45f, "engine.sub" => .2f, _ => .1f }, Fall = id.StartsWith("engine.", StringComparison.Ordinal) ? .14f : .25f };
            _loops[id] = voice; mixer.Add(voice);
        }
        voice.Gain = level.Gain; voice.Cutoff = level.Cutoff; voice.Rate = level.Rate; voice.Send = level.Send;
    }

    /// <summary>Lets everything of the flight fade and forgets it.</summary>
    internal void Stop()
    {
        mixer.EndFlight(); _loops.Clear(); _events.Clear(); _alarms.Clear(); _flying = _canopy = _fuelWarned = _igniting = false; _sas = null; _rcs = null; _g = 1; _soak = 0;
    }

    // ---- one-shots ------------------------------------------------------

    private void Interface(string id, double rate = 1, double gain = 1)
    { if (bank.Find(id, (int)_take++) is { } clip) mixer.Add(new Voice(clip, Bus.Ui, (float)gain) { Rate = (float)rate }); }

    private void Own(string id, double gain = 1, double rate = 1, double delay = 0) => Play(id, SoundPath.Own(_state.AirDensity, _state.CameraDistance, _state.Interior), gain, rate, delay);
    private void Play(string id, in SoundPath path, double gain, double rate = 1, double delay = 0)
    {
        if (path.Gain * gain < 1e-4 || bank.Find(id, (int)_take++) is not { } clip) return;
        mixer.Add(new Voice(clip, Bus.Flight, (float)(path.Gain * gain), delay + path.DelaySeconds) { Rate = (float)rate, Cutoff = (float)Math.Clamp(path.Cutoff, 60, 20000), Send = (float)path.Send, Pan = (float)_random.NextInRange(-.12, .12) });
    }

    private void Ignite()
    {
        _igniting = false; double level = FlightMix.EngineGain(_state.ThrustNewtons), size = FlightMix.EngineSize(_state.ThrustNewtons, _state.Engines);
        Own(_state.SolidShare > .5 ? "engine.ignite.solid" : "engine.ignite", level * 1.7, Dsp.Lerp(1.4, .85, size));
        // Clusters do not light in the same instant.
        for (int i = 1; i < Math.Min(_state.Engines, 4); i++) Own("engine.ignite", level * .45, Dsp.Lerp(1.4, .85, size) * (1 + .04 * i), .07 * i + _random.NextInRange(0, .03));
    }

    private void React(FlightEvent e)
    {
        bool own = IsOwn(e.Subject);
        switch (e.Kind)
        {
            case FlightEventKind.Ignition when own: _igniting = true; break;
            case FlightEventKind.Shutdown when own: _igniting = false; Own("engine.cutoff", Math.Max(.1, _lastEngine), Dsp.Lerp(1.35, .85, _lastSize)); break;
            case FlightEventKind.Flameout when own: Own("engine.flameout", Math.Max(.1, _lastEngine), Dsp.Lerp(1.3, .85, _lastSize)); break;
            case FlightEventKind.StageSeparated: Own("stage.pyro"); Own("stage.clunk", 1, 1, .045); break;
            case FlightEventKind.Liftoff when own && _state.AirDensity > .1: Own("pad.release", .9); break;
            case FlightEventKind.Touchdown: Touchdown(e, own); break;
            case FlightEventKind.Damaged when own: Own("hull.crunch"); Alarm("alarm.master"); break;
            case FlightEventKind.Destroyed: Explode(e, own, "explosion", 1.2); break;
            // A crash crushes dozens of parts at once; a few bangs say it all.
            case FlightEventKind.PartFailed when _breaks < 3: _breaks++; Explode(e, own, "explosion.small", .9); if (own) Alarm("alarm.master"); break;
            case FlightEventKind.StructuralFailure when own: Own("stage.pyro", .8, .8); Own("hull.crunch", 1.1); Alarm("alarm.master"); break;
            case FlightEventKind.ChuteTorn when own: Own("chute.snap", 1, 1.35); Own("hull.crunch", .5, 1.3, .06); _canopy = false; Alarm("alarm.master"); break;
            case FlightEventKind.TippedOver when own: Own("hull.creak", .9, .8); Own("touch.thud", .8, .85, .3); break;
            case FlightEventKind.Splashdown: Splash(e, own); break;
            case FlightEventKind.FairingJettisoned when own: Own("stage.pyro", .7, 1.2); Own("stage.clunk", .7, 1.15, .05); break;
            case FlightEventKind.PanelsDeployed or FlightEventKind.PanelsRetracted when own: Own("gear.servo", .5, e.Kind == FlightEventKind.PanelsDeployed ? 1.35 : 1.5); break;
            case FlightEventKind.GearDeployed or FlightEventKind.GearRetracted when own:
                Own("gear.servo", .8, e.Kind == FlightEventKind.GearDeployed ? 1 : 1.12); Own("gear.lock", .9, e.Kind == FlightEventKind.GearDeployed ? 1 : 1.15, e.Kind == FlightEventKind.GearDeployed ? .92 : .8); break;
            case FlightEventKind.Collision when own: Own("touch.thud", Math.Clamp(.35 + e.Magnitude / 8, .35, 1.2), 1.1); if (e.Magnitude > 3) Own("hull.creak", .8, .9, .05); break;
            case FlightEventKind.PortsCaught when own: Own("gear.lock", .5, 1.4); break;
            case FlightEventKind.Docked when own: Own("stage.clunk", .8, .8); Own("gear.lock", 1, .8, .35); Interface("ui.complete", .8); break;
            case FlightEventKind.Undocked when own: Own("gear.lock", .8, 1.1); Own("stage.clunk", .5, 1.3, .12); break;
            case FlightEventKind.Blast when own: Own("hull.creak", e.Magnitude > 0 ? 1.1 : .5, .8); break;
            case FlightEventKind.StoresMoved when own: Interface("ui.complete", .6, 1.1); break;
            case FlightEventKind.ParachuteDeployed when own: Own("chute.snap"); _canopy = true; break;
            case FlightEventKind.Overheating when own: Alarm("alarm.heat"); break;
            case FlightEventKind.Overstressed when own: Own("hull.creak", 1, .8); Alarm("alarm.master"); break;
            case FlightEventKind.PowerLost when own: Interface("switch.off", .7); Alarm("alarm.master"); break;
            case FlightEventKind.PowerRestored when own: Interface("switch.on"); break;
            case FlightEventKind.PropellantLow when own && !_fuelWarned: _fuelWarned = true; Alarm("alarm.fuel"); break;
            case FlightEventKind.BodyImpact: Impact(e); break;
            case FlightEventKind.WorldsClosing: Interface("ui.notify", .8); Alarm("alarm.master"); break;
            case FlightEventKind.WorldsCollided: Meeting(); break;
            case FlightEventKind.WarpChanged: Interface("ui.warp", 1 + .06 * Math.Log10(Math.Max(1, e.Magnitude))); break;
            case FlightEventKind.ScienceCollected: Interface("ui.printer"); break;
            case FlightEventKind.ManeuverComplete: Interface("ui.complete"); break;
            case FlightEventKind.OrbitReached when own: Interface("ui.complete", .85); break;
            case FlightEventKind.CraftSwitched: Interface("switch.mode"); break;
            case FlightEventKind.WarpLimited: Interface("ui.back", 1, .6); break;
            case FlightEventKind.WorldEvent: Interface("ui.notify", .8); break;
            case FlightEventKind.BodyChanged when own: Interface("ui.crossing"); break;
            case FlightEventKind.Message when own: Interface("ui.notify", .9, .7); break;
        }
    }

    private double DistanceTo(FlightEvent e) => e.Position is { } p && _state.Position != default ? (p - _state.Position).Length : 5000;

    private void Touchdown(FlightEvent e, bool own)
    {
        var path = own ? SoundPath.Own(_state.AirDensity, _state.CameraDistance, _state.Interior) : SoundPath.Air(_state.AirDensity, Math.Max(_state.CameraDistance, DistanceTo(e)));
        double hard = Math.Clamp(e.Magnitude / 10, .05, 1.6); Play("touch.thud", path, Math.Pow(hard, .6), 1.15 - .2 * Math.Min(1, hard));
        if (e.Magnitude < 1) return;
        Play("touch.legs", path, .35 + .4 * Math.Min(1, hard), 1, .03);
        if (e.Magnitude > 3 && own) Own("hull.creak", .8, .9, .25);
    }

    /// <summary>The harder it hits, the deeper: a capsule slaps, a rocket goes in like a building.</summary>
    private void Splash(FlightEvent e, bool own)
    {
        var path = own ? SoundPath.Own(_state.AirDensity, _state.CameraDistance, _state.Interior) : SoundPath.Air(_state.AirDensity, Math.Max(_state.CameraDistance, DistanceTo(e)));
        double hard = Math.Clamp(e.Magnitude / 10, .1, 1.8);
        Play("touch.splash", path, Math.Pow(hard, .55), 1.18 - .24 * Math.Min(1.2, hard)); if (hard > .5) Play("touch.thud", path with { Cutoff = Math.Min(path.Cutoff, 700) }, .5 * hard, .7);
    }

    private void Explode(FlightEvent e, bool own, string id, double gain)
    {
        double distance = own ? _state.CameraDistance : Math.Max(_state.CameraDistance, DistanceTo(e)); if (own) { _igniting = false; if (e.Kind == FlightEventKind.Destroyed) _canopy = false; }
        // With no air there is no bang, only what the hull carried until it stopped being a hull.
        if (own && !_state.Interior && SoundPath.Air(_state.AirDensity, distance).Gain < .02) { Own("hull.crunch", gain); return; }
        Play(id, own ? SoundPath.Own(_state.AirDensity, distance, _state.Interior) : SoundPath.Air(_state.AirDensity, distance), gain, _random.NextInRange(.92, 1.06));
        if (distance > 900) Play("impact.distant", SoundPath.Air(_state.AirDensity, distance * .5), gain * .5);
    }

    /// <summary>Something hit the planet. It is heard through air and ground, late and low, or not at all from space.</summary>
    private void Impact(FlightEvent e)
    {
        if (e.Data is { } struck && _state.Body is { } here && struck != here) return;
        double air = Math.Min(1, _state.AirDensity / SoundPath.SeaLevelDensity), coupling = _state.Landed ? 1 : air * Dsp.Smoothstep(20000, 500, _state.AltitudeTerrain); if (coupling < .02) return;
        double distance = e.Position is null ? 40000 : DistanceTo(e), size = e.Magnitude > 0 ? Math.Clamp(.35 + .06 * Math.Log10(e.Magnitude), .4, 1.2) : .8;
        // Ground waves outrun the air by far; the cap keeps cause and effect connected for the player.
        Play("impact.distant", new(1, Dsp.Lerp(1200, 160, Math.Min(1, distance / 400000)), .5, 0), coupling * size * Math.Pow(20000 / Math.Max(20000, distance), .3), 1, Math.Min(14, distance / 5500));
    }

    /// <summary>Two worlds have run into each other. Out there it is silent, and that is the worst of it: one low note from the panel, and then the hull, ticking as the light warms it.
    /// Whoever stands on the ground hears it when it comes, and not for long.</summary>
    private void Meeting()
    {
        Interface("ui.notify", .5); if (_state.Landed) return;
        for (int i = 0; i < 9; i++) Own("hull.tick", .25 + .06 * i, _random.NextInRange(.7, 1.1), 1.5 + i * _random.NextInRange(.8, 1.6)); Own("hull.creak", .5, .7, 6);
    }

    // ---- continuous observations ---------------------------------------

    private void SonicBoom(in FlightSoundState before, double seconds)
    {
        _boomWait -= seconds;
        if (_boomWait > 0 || before.Mach >= 1 == _state.Mach >= 1 || Math.Abs(before.Mach - _state.Mach) > .5 || _state.DynamicPressure < 800) return;
        _boomWait = 20; Own("aero.boom", Math.Min(1, .35 + _state.DynamicPressure / 20000));
    }

    /// <summary>Metal complains when load changes, and ticks as it cools after a burn.</summary>
    private void Structure(in FlightSoundState before, double seconds)
    {
        if (seconds <= 0) return;
        double previous = _g; _g += (_state.GForce - _g) * (1 - Math.Exp(-seconds / .25)); double jerk = Math.Abs(_g - previous) / seconds, stress = Math.Max(0, _g - 1.7) * .22 + Math.Max(0, jerk - .25) * .5 + Math.Max(0, _state.Stress - .35) * 2;
        _soak = _state.ThrustNewtons > 0 ? Math.Min(1, _soak + seconds / 20) : _soak * Math.Exp(-seconds / 28);
        _creakWait -= seconds; if (_creakWait > 0 || _state.Destroyed || _state.Landed && stress < .5) return;
        if (_random.NextUnitDouble() < stress * seconds) { _creakWait = _random.NextInRange(.8, 3); Own("hull.creak", Math.Clamp(.25 + stress * .5, .25, .9), _random.NextInRange(.8, 1.2)); }
        else if (_state.ThrustNewtons <= 0 && _random.NextUnitDouble() < .55 * _soak * _soak * seconds) { _creakWait = _random.NextInRange(.25, 1.5); Own("hull.tick", _random.NextInRange(.3, .8), _random.NextInRange(.8, 1.3)); }
    }

    /// <summary>Each alarm may repeat only after a while, but never holds back a different one.</summary>
    private void Alarm(string id) { if (_alarms.ContainsKey(id) || _state.Destroyed) return; _alarms[id] = 9; Interface(id); }
    internal IReadOnlyCollection<string> ActiveAlarms => _alarms.Keys;

    private void Cautions(in FlightSoundState s, double seconds)
    {
        foreach (string id in new List<string>(_alarms.Keys)) if ((_alarms[id] -= seconds) <= 0) _alarms.Remove(id);
        if (s.StageFuelFraction > .2) _fuelWarned = false;
        else if (s.StageFuelFraction < .1 && s.ThrustNewtons > 0 && !_fuelWarned) { _fuelWarned = true; Alarm("alarm.fuel"); }
    }
}
