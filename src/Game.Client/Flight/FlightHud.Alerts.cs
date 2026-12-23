using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Screens.Centre;
using Game.Client.Ui;
using Game.Core.Flight;

namespace Game.Client.Flight;

// What has to be said in flight, and how urgent it is. FlightHud.Voice.cs says it.
internal sealed partial class FlightHud
{
    private readonly FlightAdvisor _advisor = new(); private double _lostAt = -10; private int _lost;

    /// <summary>Warnings to show in place of the real ones, for a test that cannot wait until everything goes wrong at once.</summary>
    internal IReadOnlyList<Advisory>? Rehearsed { get; set; }
    private IReadOnlyList<Advisory> Warnings => Rehearsed ?? _advisor.Current;

    /// <summary>Lets a still picture show warnings that need a moment to appear.</summary>
    internal void SettleAdvice(FlightSession session) { Meet(session); _advisor.Update(session, 1); }

    internal void On(FlightEvent e, FlightSession session)
    {
        Coach?.On(e);
        // Nothing is to be seen of a lit engine while the throttle is shut.
        if (e.Kind == FlightEventKind.StageActivated && e.Magnitude > 0 && session.HasNotLeft && session.Controls.Throttle <= 0 && session.Stages[0].Engines.Any(p => !p.Definition.IsSolid) && Lesson?.Id != "throttle")
            Tell(new(services.Keys.Expand("The engine is ready. {ThrottleFull} opens the throttle"), Theme.Text, Urgency.Notice, 5, "throttle"));
        if (session.Announcement(e) is not { } text) return;
        switch (e.Kind)
        {
            case FlightEventKind.PartFailed: PartLost(text); return;
            case FlightEventKind.WorldsClosing: Tell(new(text, Theme.Danger, Urgency.News, 8, "worlds")); return;
            case FlightEventKind.WorldEvent or FlightEventKind.BodyImpact or FlightEventKind.WorldsCollided: Tell(new(text, Theme.Accent, Urgency.News, Math.Max(7, 3 + text.Length * .065), text, "News")); return;
            case FlightEventKind.Touchdown or FlightEventKind.Splashdown when e.Magnitude > 12: Tell(new(text, Theme.Danger, Urgency.News, 5, text)); return;
            // One of a docked group is gone and the rest flies on; when nothing does, the summary says so.
            case FlightEventKind.Destroyed: if (session.Active.Condition != HullCondition.Destroyed) Tell(new(text, Theme.Danger, Urgency.News, 6, text)); return;
            case FlightEventKind.Blast: Tell(new(text, e.Magnitude > 0 ? Theme.Danger : Theme.Text, Urgency.News, 5, "blast")); return;
            case FlightEventKind.WarpLimited: Tell(new(text, Theme.Warning, Urgency.Notice, 5, "warp")); return;
            case FlightEventKind.ScienceCollected: Tell(new(text, Marks.Science, Urgency.Echo, 4, "reading")); return;
        }
        if (Shown(e.Kind) is { } color) Tell(new(text, color, color == Theme.Danger ? Urgency.News : Urgency.Echo, 4, text));
    }

    /// <summary>Colour of the line, or null for events that another instrument already shows.</summary>
    private static Vector4? Shown(FlightEventKind kind) => kind switch
    {
        FlightEventKind.WarpChanged or FlightEventKind.Ignition or FlightEventKind.Shutdown
            or FlightEventKind.StageActivated => null,
        FlightEventKind.Overheating or FlightEventKind.Overstressed or FlightEventKind.Flameout or FlightEventKind.PowerLost or FlightEventKind.PropellantLow
            or FlightEventKind.TippedOver or FlightEventKind.Damaged or FlightEventKind.DebrisRemoved => null,
        FlightEventKind.StructuralFailure or FlightEventKind.ChuteTorn => Theme.Danger,
        FlightEventKind.OrbitReached or FlightEventKind.ManeuverComplete or FlightEventKind.PowerRestored or FlightEventKind.Touchdown or FlightEventKind.Splashdown => Theme.Good,
        _ => Theme.Dim,
    };

    /// <summary>A crash breaks many parts within a moment; they share one line.</summary>
    private void PartLost(string text)
    {
        _lost = _clock - _lostAt < 2 ? _lost + 1 : 1; _lostAt = _clock;
        Tell(new(_lost == 1 ? text : $"{_lost} parts lost", Theme.Danger, Urgency.News, 5, "parts"));
    }

    // ---- what is wrong just now -----------------------------------------

    private readonly List<Line> _standing = [];

    /// <summary>Lessons and warnings about the same thing. The lesson says it with more patience, so while it is on the screen the warning is only a lamp.</summary>
    private static string TopicOf(AdvisoryKind kind) => kind switch
    {
        AdvisoryKind.StageEmpty or AdvisoryKind.Flameout => "stage", AdvisoryKind.ParachutesPacked => "parachute", AdvisoryKind.ParachuteUnsafe => "parachute-wait",
        AdvisoryKind.GearUp => "land", _ => kind.ToString(),
    };
    private static Vector4 ColorOf(AdvisoryLevel level) => level switch { AdvisoryLevel.Alert => Theme.Danger, AdvisoryLevel.Caution => Theme.Warning, _ => Theme.Dim };

    /// <summary>Conditions that want to be said: alarms for as long as they last, cautions once and then again only where the pilot has to press something.</summary>
    private IReadOnlyList<Line> Standing()
    {
        _standing.Clear();
        foreach (var a in Warnings)
        {
            string topic = TopicOf(a.Kind); if (a.Level == AdvisoryLevel.Note || a.Level != AdvisoryLevel.Alert && topic == Lesson?.Id) continue;
            _standing.Add(new(services.Keys.Expand(a.Detail), ColorOf(a.Level), a.Level == AdvisoryLevel.Alert ? Urgency.Alarm : Urgency.Warning, 8, topic, a.Title)
            { Stays = a.Kind is AdvisoryKind.ParachutesPacked or AdvisoryKind.GearUp or AdvisoryKind.Flameout });
        }
        if (Offer is { } offer) _standing.Add(offer); return _standing;
    }
}
