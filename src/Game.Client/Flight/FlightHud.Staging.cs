using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Engine.Sim;
using Game.Core.Flight;
using Game.Core.Vehicles;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Flight;

// Staging, bottom left. The stack reads like the rocket: what flies now is at the bottom, the last press at the top.
internal sealed partial class FlightHud
{
    private const float StackWidth = 212, CurrentHeight = 62, PressHeight = 34, StackGap = 5, StageButton = 30;

    /// <summary>Returns the top edge.</summary>
    /// <param name="ceiling">Nothing may reach higher.</param>
    private float DrawStages(FlightSession session, FlightTelemetry t, float ceiling, int least)
    {
        var stages = session.Stages; float bottom = _screen.Y - Margin, shown = Panels.Shown(Instrument.Stages); ReadStageButton(session, t); if (shown < 1) Mark(Instrument.Stages, new(Margin, bottom - 24), Icon.Stack, 1 - shown); if (shown <= 0) return bottom - 24;
        // From the bottom up: the button, what burns now, and with everything on the table the presses after that.
        bool full = Panels.Of(Instrument.Stages) == Extent.Full, lit = full || stages[0].Engines.Count > 0; int presses = stages.Count - 1; const float row = PressHeight + StackGap;
        // A button that can do nothing any more is only in the way.
        bool press = full || !lit || stages.Count > 1; float basis = 8 + (press ? StageButton + 8 : 0) + (lit ? CurrentHeight + StackGap : 0);
        int room = (int)((bottom - ceiling - basis - 26) / row), count = !full || least == 0 ? 0 : Math.Min(presses, Math.Max(least, room)); float height = Panels.Tall(Instrument.Stages, basis + count * row + (full ? 26 : 0));
        var min = new Vector2(Margin, bottom - height); var canvas = Open(Instrument.Stages, "stages", min, new(StackWidth, height), presses > count ? $"Staging · {presses - count} more" : "Staging");
        float y = bottom - 8 + (press ? -StageButton : StackGap); if (press) DrawStageButton(session, new(min.X + 8, y)); y -= StackGap + CurrentHeight; if (lit) { DrawCurrentStage(canvas, session, t, stages[0], new(min.X + 8, y)); y -= row; } else y += CurrentHeight + StackGap - row;
        for (int i = 1; i <= count; i++, y -= row) DrawPress(canvas, stages[i], new(min.X + 8, y), i == 1); Shut(Instrument.Stages); return min.Y;
    }

    /// <summary>One press of the stage key: what it does to which parts, and the delta-v it brings.</summary>
    private static void DrawPress(Canvas canvas, StageReadout stage, Vector2 a, bool next)
    {
        const float width = StackWidth - 16; var b = a + new Vector2(width, PressHeight);
        Kit.Hit("press" + stage.Index, a, b - a, out bool hovered, out float glow, minor: true);
        if (hovered) Kit.Tooltip(string.Join("\n", stage.Steps.Select(Sentence)), $"Stage {stage.Index}");
        canvas.Fill(a, b, Theme.Color(Theme.Mix(new(.07f, .1f, .145f, .8f), new(.13f, .175f, .235f, .95f), Math.Max(glow, next ? .45f : 0))), 4);
        if (next) canvas.Outline(a, b, Theme.Color(Theme.Accent, .4f), 4);
        float middle = a.Y + PressHeight / 2; var ink = Theme.Color(next ? Theme.Text : Theme.Dim);
        canvas.Text(Fonts.Strong, new(a.X + 17, middle), stage.Index.ToString(), Theme.Color(next ? Theme.Accent : Theme.Faint), new(.5f, .5f));
        float x = a.X + 44, end = b.X - 10; string right = stage.DeltaV > 0 ? Format.DeltaV(stage.DeltaV) : "";
        canvas.Text(Fonts.Small, new(end, middle), right, Theme.Color(next ? Theme.Text : Theme.Dim), new(1, .5f)); end -= Fonts.Small.Width(right) + 6;
        foreach (var step in stage.Steps)
        {
            if (x > end - 8) break;
            PartIcons.Draw(canvas, IconOf(step), new(x, middle), 8, ink); x += 13;
            if (step.Parts.Count > 1) x = canvas.Text(Fonts.Small, new(x, middle), $"×{step.Parts.Count}", Theme.Color(Theme.Dim), new(0, .5f)) + 1;
            x += 14;
        }
        if (stage is { DeltaV: <= 0, Steps.Count: 1 })
            canvas.Text(Fonts.Small, new(x - 4, middle), Fonts.Small.Fit(Naming(stage.Command), end - x + 4), Theme.Color(Theme.Dim), new(0, .5f));
    }

    private static PartKind IconOf(StageStep step) =>
        step.Act == StageAct.Ignite && step.Parts.All(p => p.Definition.IsSolid) ? PartKind.SolidBooster : PartIcons.KindOf(step.Act);

    private static string Sentence(StageStep step)
    {
        string what = string.Join(", ", step.Parts.GroupBy(p => p.Definition.Name).Select(g => g.Count() > 1 ? $"{g.Count()}× {g.Key}" : g.Key));
        return step.Act switch
        {
            StageAct.Ignite => $"Lights {what}", StageAct.Separate => $"Separates at {what}", StageAct.ReleaseSide => $"Lets go of the sides at {what}",
            StageAct.JettisonFairing => $"Drops {what}", _ => $"Opens {what}",
        };
    }

    private void DrawCurrentStage(Canvas canvas, FlightSession session, FlightTelemetry t, StageReadout stage, Vector2 a)
    {
        const float width = StackWidth - 16; var b = a + new Vector2(width, CurrentHeight); bool burning = stage.Engines.Count > 0;
        canvas.Fill(a, b, Theme.Color(new Vector4(.13f, .175f, .235f, .95f)), 4);
        canvas.Fill(a + new Vector2(0, 6), new(a.X + 3, b.Y - 6), Theme.Color(Theme.Accent), 1.5f);
        canvas.Text(Fonts.Number, new(a.X + 20, a.Y + 21), stage.Index.ToString(), Theme.Color(Theme.Accent), new(.5f, .5f));
        float x = a.X + 36, right = b.X - 10;
        canvas.Text(Fonts.Strong, new(x, a.Y + 14), Fonts.Strong.Fit(burning ? EnginesOf(stage) : Resting(t), right - x), Theme.Color(Theme.Text), new(0, .5f));
        if (!burning)
        {
            canvas.Text(Fonts.Small, new(x, a.Y + 36), Fonts.Small.Fit(Contents(session.Active.Loadout), right - x), Theme.Color(Theme.Dim),
                new(0, .5f));
            return;
        }
        canvas.Text(Fonts.Small, new(x, a.Y + 32), stage.DeltaV > 0 ? Format.DeltaV(stage.DeltaV) : session.EnginesOff ? "Shut down" : "Burned out", Theme.Color(Theme.Dim), new(0, .5f));
        if (stage.BurnSeconds > 0)
            canvas.Text(Fonts.Small, new(right, a.Y + 32), CalendarOf(session).Duration(Math.Ceiling(stage.BurnSeconds)), Theme.Color(Theme.Dim),
                new(1, .5f));
        double left = stage.FuelCapacityKg > 0 ? stage.FuelKg / stage.FuelCapacityKg : 0;
        Kit.SegmentedBar(canvas, new(x, b.Y - 15), new(right - x, 6), left, Level(left, Theme.Accent));
    }
    /// <summary>Amber below a quarter, red below a tenth.</summary>
    private static Vector4 Level(double left, Vector4 normal) => left < .1 ? Theme.Danger : left < .25 ? Theme.Warning : normal;

    private static string Resting(FlightTelemetry t) => t.Situation switch
    { FlightSituation.Prelaunch => "Held on the pad", FlightSituation.Landed => "On the ground", FlightSituation.Splashed => "Afloat", _ => "Coasting" };
    private static string Contents(CraftLoadout loadout) => loadout.CrewCapacity > 0 && loadout.Parts.Count < 8 ? "Capsule" : $"{loadout.Parts.Count} parts";

    /// <summary>"3× Long Evening" from parts called "Long Evening Engine"; the icon already says engine.</summary>
    private static string EnginesOf(StageReadout stage) =>
        string.Join(" + ", stage.Engines.GroupBy(e => PlainName.Replace(e.Definition.Name, "")).Select(g => g.Count() > 1 ? $"{g.Count()}× {g.Key}" : g.Key));

    private static readonly System.Text.RegularExpressions.Regex PlainName = new(@" (Solid )?(Engine|Motor|Booster)$");

    private static string Naming(StageCommand command) => command switch
    {
        StageCommand.Ignition => "Ignition", StageCommand.Separate => "Separate", StageCommand.Release => "Release boosters", StageCommand.Jettison =>
            "Jettison fairing",
        StageCommand.DeployParachutes => "Open parachutes", _ => "Nothing left to stage",
    };

    /// <summary>What the stage button says, while it can be pressed.</summary>
    internal string? StageNext { get; private set; }
    /// <summary>The craft is waiting for the next press.</summary>
    private bool _stageDue; private bool _stageCan, _stageTorn;
    private void ReadStageButton(FlightSession session, FlightTelemetry t)
    {
        var steps = session.Stages.Count > 1 ? session.Stages[1].Steps : []; var command = StageAnalysis.CommandOf(steps); _stageCan = steps.Count > 0 && t.HasControl && t.Condition != HullCondition.Destroyed && !session.AwaitsThrottle;
        _stageTorn = command == StageCommand.DeployParachutes && t.Chutes == ChuteSafety.Unsafe; StageNext = _stageCan ? Naming(command) : null;
        _stageDue = _stageCan && command switch
        {
            StageCommand.Ignition => t.Situation == FlightSituation.Prelaunch && t.Throttle > 0 || session.StageSpent,
            StageCommand.DeployParachutes => t.VerticalSpeed < -5 && t.Chutes is ChuteSafety.Safe or ChuteSafety.Risky, _ => session.StageSpent,
        } || _stageCan && t.Mode != VesselMode.Landed && session.EnginesCold && (t.Throttle > 0 || session.Maneuver is { TimeToIgnition: < 60 });
    }
    private void DrawStageButton(FlightSession session, Vector2 at)
    {
        var steps = session.Stages.Count > 1 ? session.Stages[1].Steps : [];
        string tip = !_stageCan ? steps.Count == 0 ? "That was the last stage." : session.AwaitsThrottle ? $"The engine is ready. Open the throttle first. ({services.Keys.NameOf(GameAction.ThrottleFull)})" : "The craft does not answer."
            : _stageTorn ? "Too fast. The parachute would tear off." : $"{string.Join(". ", steps.Select(Sentence))}. ({services.Keys.NameOf(GameAction.Stage)})";
        ImGui.SetCursorScreenPos(at); var kind = _stageTorn ? ButtonKind.Danger : _stageDue ? ButtonKind.Primary : ButtonKind.Normal;
        string sign = services.Pad.InUse && _stageCan ? services.Keys.NameOf(GameAction.Stage) + " " : "";
        if (Kit.Button(sign + Naming(StageAnalysis.CommandOf(steps)) + "##stage", new(StackWidth - 16, StageButton), kind, _stageCan, tip)) session.Stage();
    }
}
