using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>People talking at the space centre: one line at a time with a face and a voice, at the listener's pace.</summary>
internal sealed class Speech(GameServices services, Career career)
{
    private const double CharactersPerSecond = 34, Breath = 1.1;
    private DialogueLine? _line; private double _age, _length, _idle; private int _said, _batch;

    internal DialogueLine? Current => _line;
    internal bool Busy => _line is not null || career.Waiting.Count > 0;
    /// <summary>Raised when somebody begins to speak.</summary>
    internal event Action<DialogueLine>? Began;
    /// <summary>Holds the next line back, for example under a chapter title.</summary>
    internal bool Held { get; set; }

    internal void Update(double seconds)
    {
        _age += seconds; _idle += seconds; if (_line is not null && _age > _length) End();
        if (_line is not null || Held || !career.Waiting.TryDequeue(out var next)) return;
        bool follows = _batch > 0 && next.DialogueId == _spoken; _said = follows ? _said + 1 : 1;
        if (!follows) _batch = 1 + career.Waiting.TakeWhile(l => l.DialogueId == next.DialogueId).Count();
        _spoken = next.DialogueId;
        _line = next; _age = 0;
        double voice = services.IsCapture ? 0 : services.Audio.PlayComms(next.Speaker, next.Text);
        _length = Math.Max(Math.Max(voice, next.Text.Length / CharactersPerSecond), Campaign.ReadingSeconds(next.Text)) + Breath;
        Began?.Invoke(next);
    }
    private string _spoken = "";
    private void End() { _line = null; _idle = 0; }

    /// <summary>First finishes the sentence, then moves on.</summary>
    internal void Next()
    {
        if (_line is null) return;
        if (Shown(_line.Text) < _line.Text.Length)
        {
            _age = _line.Text.Length / CharactersPerSecond; _length = _age + Campaign.ReadingSeconds(_line.Text);
        }
        else { services.Audio.StopComms(); End(); }
    }
    /// <summary>Drops the rest of this conversation; every line stays in the log.</summary>
    internal void SkipAll()
    {
        string? id = _line?.DialogueId; services.Audio.StopComms(); End();
        while (career.Waiting.TryPeek(out var next) && next.DialogueId == id) career.Waiting.Dequeue();
    }
    internal void Clear() { services.Audio.StopComms(); career.Waiting.Clear(); End(); }

    private int Shown(string text) => (int)Math.Min(text.Length, _age * CharactersPerSecond);
    private bool Speaking => _line is { } l && Shown(l.Text) < l.Text.Length;

    /// <summary>What a line sounds like, judged by the occasion it belongs to.</summary>
    internal static Expression MoodOf(CampaignContent content, string dialogueId) =>
        dialogueId.StartsWith("debrief.", StringComparison.Ordinal) ? Expression.Pleased
        : content.Dialogue.FirstOrDefault(d => d.Id == dialogueId)?.On switch
    {
        "missionCompleted" or "objectiveMet" or "objectivesComplete" or "landed" or "orbit" or "splashdown" or "crewPromoted" or "techUnlocked"
        or "crewReturned" or "touchdown" or "reliefGranted" or "docked" => Expression.Pleased,
        "missionFailed" or "destroyed" or "crewLost" or "crewInjured" or "damaged" or "partFailed" or "tumbling" or "overheating" or "lowFuel"
        or "fundsLow" or "structuralFailure" or "powerLost" or "chuteTorn" or "tippedOver" or "objectiveFailed" or "bodyLost" or "impact"
        or "overstressed" or "collision" => Expression.Worried,
        _ => Expression.Calm,
    };
    internal Portrait.Pose Pose(double clock) =>
        _line is { } l ? new(MoodOf(career.Campaign.Content, l.DialogueId), clock, Speaking ? Portrait.Talking(_age) : 0)
        : new(Expression.Calm, clock);

    // ---- in the open ----------------------------------------------------

    /// <summary>The line as a caption with a portrait, anchored at its lower left corner.</summary>
    internal void DrawCaption(Vector2 lowerLeft, float width, double clock, bool large = false)
    {
        if (_line is not { } line) return;
        float face = large ? 168 : 116, inner = width - face - 44; var font = large ? Fonts.Number : Fonts.Body;
        float leading = large ? 28 : 20; var lines = font.Wrap(line.Text, inner);
        float height = Math.Max(face, 52 + lines.Count * leading + 18), opacity = (float)Math.Min(1, Math.Min(_age / .22, (_length - _age) / .25));
        var min = Canvas.Snap(lowerLeft - new Vector2(0, height)); min.X -= (1 - opacity) * 12;
        var canvas = Kit.BeginPanel("speech", min, new(width, height), opacity: opacity);
        var color = Ink.Hex(line.Color);
        Portrait.Draw(canvas, min + new Vector2(0, height - face), face, line.Speaker, Pose(clock), opacity);
        canvas.Fill(new(min.X + face, min.Y), new(min.X + face + 3, min.Y + height), Theme.Color(color, opacity)); float x = min.X + face + 22;
        float end = canvas.Text(Fonts.Strong, new(x, min.Y + 17), line.SpeakerName, Theme.Color(color, opacity));
        if (career.Campaign.Content.Characters.GetValueOrDefault(line.Speaker) is { } who)
            canvas.Text(Fonts.Small, new(end + 10, min.Y + 17 + Fonts.Strong.CapHeight), who.Role, Theme.Color(Theme.Dim, opacity), new(0, 1));
        Reveal(canvas, font, new(x, min.Y + 45), leading, lines, Shown(line.Text), opacity);
        Controls(canvas, min, new(width, height), clock, opacity); Kit.EndPanel();
    }

    private static void Reveal(Canvas canvas, UiFont font, Vector2 at, float leading, IReadOnlyList<string> lines, int shown, float opacity)
    {
        foreach (string l in lines)
        {
            if (shown <= 0) return;
            canvas.Text(font, at, l.AsSpan(0, Math.Min(l.Length, shown)), Theme.Color(Theme.Text, opacity));
            shown -= l.Length + 1; at.Y += leading;
        }
    }

    private void Controls(Canvas canvas, Vector2 min, Vector2 size, double clock, float opacity)
    {
        var max = min + size;
        if (_batch > 1)
            for (int i = 0; i < _batch; i++)
                canvas.Disc(new(max.X - 60 - (_batch - 1 - i) * 10, min.Y + 21), 2.4f, Theme.Color(i < _said ? Theme.Text : Theme.Faint, opacity));
        if (Kit.Hit("skip", new(max.X - 44, min.Y + 6), new(36, 30), out _, out float glow, _batch > 1 ? "Skip this conversation" : "Skip", true))
        {
            SkipAll(); return;
        }
        Marks.Draw(canvas, Mark.Skip, new(max.X - 26, min.Y + 21), 7, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow), opacity));
        bool done = !Speaking;
        if (done)
        {
            float bob = (float)Math.Sin(clock * 5) * 1.5f;
            if (Focus.Shown) canvas.Text(Fonts.Body, new(max.X - 34, max.Y - 15), PadGlyphs.Of(PadButton.West), Theme.Color(Theme.Text, opacity), new(1, .5f));
            canvas.Triangle(new(max.X - 28, max.Y - 18 + bob), new(max.X - 18, max.Y - 18 + bob), new(max.X - 23, max.Y - 12 + bob),
                Theme.Color(Theme.Dim, opacity));
        }
        if (Kit.Hit("next", min, size, out _, out _, minor: true)) Next();
    }

    // ---- beside a desk --------------------------------------------------

    /// <summary>The person whose room this is, or whoever has walked in and is talking.</summary>
    internal void DrawHost(Vector2 min, Vector2 size, string host, string remark, double clock)
    {
        string speaker = _line?.Speaker ?? host;
        var who = career.Campaign.Content.Characters.GetValueOrDefault(speaker);
        var color = Ink.Hex(who?.Color ?? "#C8D0D8"); string text = _line?.Text ?? remark; float face = Math.Min(size.X, size.Y * .46f);
        // As tall as what is being said, so that the view outside is not covered for nothing.
        size.Y = Math.Min(size.Y, face + 110 + Fonts.Body.Wrap(text, size.X - 32).Count * 20 + (_line is null ? 0 : 26));
        var canvas = Kit.BeginPanel("host", min, size);
        canvas.Fill(min + new Vector2(1), min + new Vector2(size.X - 1, face), Theme.Color(Ink.Dark(color, .4f)));
        Portrait.Draw(canvas, min + new Vector2((size.X - face) / 2, 0), face, speaker, Pose(clock));
        canvas.Fill(min + new Vector2(0, face), min + new Vector2(size.X, face + 3), Theme.Color(color));
        float x = min.X + 16, y = min.Y + face + 20, width = size.X - 32;
        canvas.Text(Fonts.Strong, new(x, y), who?.Name ?? speaker, Theme.Color(color));
        y = Paper.Write(canvas, Fonts.Small, new(x, y + 21), width, who?.Role ?? "", Theme.Dim, 16) + 10;
        canvas.Rule(new(x, y), width, Theme.Color(Theme.Line)); y += 14;
        var lines = Fonts.Body.Wrap(text, width);
        float room = min.Y + size.Y - (_line is null ? 12 : 34) - y, leading = Math.Min(20, room / Math.Max(1, lines.Count));
        var font = leading < 17 ? Fonts.Small : Fonts.Body;
        if (leading < 17) { lines = Fonts.Small.Wrap(text, width); leading = Math.Min(17, room / Math.Max(1, lines.Count)); }
        Reveal(canvas, font, new(x, y), leading, lines, _line is null ? (int)Math.Min(text.Length, (_idle + .2) * 60) : Shown(text), 1);
        if (_line is not null)
        {
            var max = min + size;
            if (_batch > 1)
                for (int i = 0; i < _batch; i++)
                    canvas.Disc(new(x + 3 + i * 10, max.Y - 17), 2.4f, Theme.Color(i < _said ? Theme.Text : Theme.Faint));
            if (Kit.Hit("skip", new(max.X - 40, max.Y - 32), new(32, 28), out _, out float glow, "Skip this conversation", true)) SkipAll();
            else if (Kit.Hit("next", min, size, out _, out _, minor: true)) Next();
            if (Focus.Shown) canvas.Text(Fonts.Body, new(max.X - 46, max.Y - 17), PadGlyphs.Of(PadButton.West), Theme.Color(Theme.Text), new(1, .5f));
            Marks.Draw(canvas, Mark.Skip, new(max.X - 24, max.Y - 17), 7, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow)));
        }
        Kit.EndPanel();
    }
}
