using System;
using Engine.Core;
using Game.Core.Scripts;
using Game.Core.Vehicles;

namespace Game.Core.Flight;

// What scripts find when they get at the craft: the same instruments and the same levers as the pilot, and the same refusals.
public sealed partial class FlightSession
{
    /// <summary>Programs on the computer of the craft, and scripts of mods that run beside the flight.</summary>
    public FlightComputer Computer => _computer ??= new(this);
    private FlightComputer? _computer;

    /// <summary>Whether the active craft obeys commands, whoever gives them.</summary>
    internal bool Answers => Operable;
    /// <summary>The stick, whoever holds it: pitch, roll and yaw. The pilot's hand comes first.</summary>
    private Vec3d Hands => Controls.HasRotationInput ? new(Controls.Pitch, Controls.Roll, Controls.Yaw) : _computer?.Stick ?? Vec3d.Zero;
    private bool HandsOn => Hands != Vec3d.Zero;

    /// <summary>The state of everything at this very tick.</summary>
    /// <param name="anew">Works out as well what the stages can do. The first look in a step has to: when that was done last is not in a save.</param>
    internal GameInterface.Moment LookAtInstruments(bool anew = true) { UpdateTelemetry(anew); return new(this); }

    private bool _isAsked; private string? _refusal;
    /// <summary>Does something that may be refused. The reason goes to whoever asked, instead of on the screen.</summary>
    /// <returns>Null when it was done.</returns>
    internal string? Asked(Action action)
    {
        _isAsked = true; _refusal = null; try { action(); return _refusal; } finally { _isAsked = false; _refusal = null; }
    }
    internal string? Asked(Func<bool> action) { bool done = false; return Asked(() => { done = action(); if (!done) _refusal ??= "that is not possible now"; }); }

    /// <summary>Holds the nose at an angle above the horizon and a course on the compass.</summary>
    internal string? Point(double pitch, double heading) { Controls.Sas = SasMode.Course; Controls.CoursePitch = Math.Clamp(pitch, -90, 90); Controls.CourseHeading = Math.IEEERemainder(heading, 360); Computer.Stick = Vec3d.Zero; return null; }
    internal string? Face(SasMode mode, SpeedFrame? frame)
    {
        if (mode == SasMode.Maneuver && Plan.Next is null) return "there is no burn planned"; if (mode is SasMode.Target or SasMode.AntiTarget && TargetState() is null) return "there is no target";
        Controls.Sas = mode; if (frame is { } f) Controls.Frame = f; Computer.Stick = Vec3d.Zero; return null;
    }
    private const int MostPlanned = 20;
    internal string? PlanBurn(double clock, in Vec3d deltaV)
    {
        if (deltaV == Vec3d.Zero) return "a burn needs some speed to give"; if (Plan.Nodes.Count >= MostPlanned) return $"there are {MostPlanned} burns planned already";
        long tick = (long)Math.Round((clock - Clock.EpochSeconds) / Clock.FixedDeltaTime); if (tick <= Clock.TickCount) return "that moment has gone by"; Plan.Add(new(tick, deltaV)); return null;
    }
    internal bool SetPanels(bool open)
    {
        bool any = false, asked = false, done = true;
        foreach (int i in Active.Loadout.PowerParts)
        {
            if (Active.Loadout.Parts[i] is not { Definition.Solar.Deployable: true } part || Active.Loadout.Status[i].Broken) continue;
            any = true; if (Active.Loadout.Status[i].Phase != (open ? PartPhase.Stowed : PartPhase.Deployed)) continue;
            if (!asked && Computer.Moves(panels: true) is { } why) { Refuse(why); return false; } asked = true; done &= TogglePanel(part.Id);
        }
        if (!any) Refuse("No folding solar panels aboard"); return any && done;
    }
    /// <summary>Tells the events in this world that something has happened. False when none of them waits for it.</summary>
    internal bool Tell(string flag) { if (Bodies.Events?.Scenario.Flags.Contains(flag) != true) return false; RaiseStoryFlag(flag); return true; }
}
