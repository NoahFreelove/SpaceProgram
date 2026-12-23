using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Audio;
using Game.Client.Ui;
using Game.Core.Flight;
using ImGuiNET;

namespace Game.Client.Flight;

// Everything that is said in flight: one short line at the top, one longer text on the left, lamps for what is still wrong, and the log for the rest.
internal sealed partial class FlightHud
{
    private readonly OneVoice _voice = new(); private readonly List<CommsMessage> _comms = []; private readonly List<FlightLogLine> _notes = [];
    private CommsMessage? _speaking; private double _spoken, _quiet = 9; private CoachHint? _hint; private double _taught;

    /// <summary>The short line on the screen just now.</summary>
    internal string? Saying => _voice.Showing?.Text;
    /// <summary>The lesson on the screen just now.</summary>
    internal CoachHint? Lesson { get; private set; }
    /// <summary>Something to look at, for as long as it can be seen.</summary>
    internal Line? Offer { get; set; }

    /// <summary>Queues dialogue. Lines play one after another and never cover the craft. Those of scripts come last, and with more than a few waiting they are in the log only.</summary>
    internal void Say(CommsMessage message)
    {
        Note($"{message.Speaker}: {message.Text}"); int first = _comms.FindIndex(m => m.IsFromScript); if (first < 0) first = _comms.Count;
        if (!message.IsFromScript) _comms.Insert(first, message); else if (_comms.Count - first < 4) _comms.Add(message);
    }
    /// <summary>Says something at the top of the screen when its turn comes. News also goes into the flight log, so that nothing is lost when a lot happens.</summary>
    /// <param name="topic">What it is about; of several lines on one topic only the last is said.</param>
    internal void Notify(string text, Vector4? color = null, double seconds = 4, Urgency urgency = Urgency.Notice, string? topic = null, string? title = null)
    {
        Tell(new(text, color ?? Theme.Text, urgency, seconds, topic ?? text, title)); if (urgency == Urgency.News) Note(title is null ? text : $"{title}: {text}");
    }
    private void Tell(Line line)
    {
        // Whoever has the science panel open can see for himself what there is to measure.
        if (line.Topic != "measure" || _drawer != Drawer.Programme) _voice.Say(line);
    }
    private void Note(string text) { if (_notes.Count >= 100) _notes.RemoveAt(0); _notes.Add(new(_drawn?.MissionSeconds ?? 0, FlightEventKind.Message, text, true)); }
    /// <summary>What has been said and what has happened, in order.</summary>
    internal IEnumerable<FlightLogLine> Record(FlightSession session) => session.History.Log.Concat(_notes).OrderBy(l => l.MissionSeconds);
    private void Hush() { _voice.Clear(); _comms.Clear(); _notes.Clear(); _speaking = null; Lesson = null; _spoken = 0; }

    // ---- who is talking --------------------------------------------------

    private void Speak(double frameSeconds)
    {
        _spoken += frameSeconds; if (_speaking is not null && _spoken > Duration(_speaking)) _speaking = null;
        if (_speaking is not null || !_voice.MaySpeak || _comms.Count == 0 || _comms[0] is var next && next.IsFromScript && _voice.Showing is { Urgency: Urgency.Alarm }) return;
        _comms.RemoveAt(0); _speaking = next; _spoken = 0;
        if (next.Character is null) { services.Audio.PlayUi(UiSound.Notify); return; }
        // The caption outlasts the voice, so a slow reader is not chased off by a fast talker.
        double voice = services.Audio.PlayComms(next.Character, next.Text);
        _speaking = next with { Seconds = Math.Max(Duration(next), voice + 1.2) };
    }
    private static double Duration(CommsMessage m) => m.Seconds > 0 ? m.Seconds : Math.Clamp(2.5 + m.Text.Length * .06, 4, 14);

    /// <summary>A lesson waits until nobody is talking and nothing is wrong, and for a breath after that.</summary>
    private void Teach(double frameSeconds)
    {
        var hint = Coach?.Current; bool free = hint is not null && _speaking is null && _comms.Count == 0 && _voice.MayTeach(hint.Id); _quiet = free ? _quiet + frameSeconds : 0;
        if (hint?.Id != _hint?.Id) _taught = 0; _hint = hint; Lesson = free && _quiet >= .5 ? hint : null; if (Lesson is not null) { _taught += frameSeconds; _voice.Forget(hint!.Id); }
    }

    // ---- the longer text, on the left ------------------------------------

    private float TalkWidth => Math.Clamp(_screen.X / 2 - 298, 316, 372); private IReadOnlyList<string> _talk = []; private float _talkHeight; private float? _talkBottom; private object? _talked;
    /// <summary>Height of what is being said on the left, or 0.</summary>
    private float MeasureTalk()
    {
        _talk = _speaking is { } m ? Fonts.Body.Wrap(m.Text, TalkWidth - 90) : Lesson is { } hint ? Fonts.Body.Wrap(services.Keys.Expand(hint.Text), TalkWidth - 34) : [];
        return _talkHeight = _talk.Count == 0 ? 0 : _speaking is null ? 42 + _talk.Count * 19 : Math.Max(84, 42 + _talk.Count * 19);
    }

    /// <summary>Somebody talking, or else a lesson. Returns where what is above it has to end.</summary>
    /// <param name="beside">Where to put it instead while the map's own panel fills the column.</param>
    private float DrawTalk(Vector2 bottomLeft, Vector2? beside)
    {
        object? what = _speaking is { } line ? line.Text : Lesson?.Id; if (_talkHeight <= 0 || what is null) { _talked = null; return bottomLeft.Y; }
        if (beside is { } at) { if (_speaking is { } said) DrawSpeech(said, at); else DrawLesson(Lesson!, at); return bottomLeft.Y; }
        // A stage that drops makes the list below shorter. Nobody can read words that jump, so they stay where they began.
        if (!Equals(what, _talked) || _talkBottom > bottomLeft.Y) (_talked, _talkBottom) = (what, bottomLeft.Y);
        var min = new Vector2(bottomLeft.X, _talkBottom!.Value - _talkHeight); if (_speaking is { } m) DrawSpeech(m, min); else DrawLesson(Lesson!, min); return min.Y - 10;
    }

    private void DrawSpeech(CommsMessage m, Vector2 min)
    {
        float opacity = (float)Math.Min(Math.Clamp(_spoken / .25, 0, 1), Math.Clamp((Duration(m) - _spoken) / .4, 0, 1)); var size = new Vector2(TalkWidth, _talkHeight);
        var canvas = Kit.BeginPanel("comms", min, size, opacity: opacity); Vector2 face = min + new Vector2(12, 12), box = new(60, 60);
        if ((m.Portrait ?? m.Character) is { } who && Portrait.Known(who))
            Portrait.Draw(canvas, face, box.X, who, new(m.Mood, _clock, _spoken < m.Text.Length / 34.0 ? Portrait.Talking(_spoken) : 0), opacity);
        else
        {
            canvas.Gradient(face, face + box, new(.19f, .26f, .35f, opacity), new(.09f, .125f, .18f, opacity), 4);
            canvas.Text(Fonts.Number, face + box / 2, Initials(m.Speaker), Theme.Color(Theme.Accent, opacity), new(.5f, .5f));
        }
        float x = min.X + 84, end = canvas.Text(Fonts.Strong, new(x, min.Y + 13), m.Speaker, Theme.Color(Theme.Accent, opacity));
        if (m.Role.Length > 0) canvas.Text(Fonts.Small, new(end + 8, min.Y + 13 + Fonts.Strong.CapHeight), m.Role, Theme.Color(Theme.Dim, opacity), new(0, 1));
        for (int i = 0; i < _talk.Count; i++) canvas.Text(Fonts.Body, new(x, min.Y + 34 + i * 19), _talk[i], Theme.Color(Theme.Text, opacity));
        if (Kit.Hit("skip", min, size, out _, out _, "I have heard it")) { _spoken = Math.Max(_spoken, Duration(m) - .4); services.Audio.StopComms(); }
        Kit.EndPanel();
    }

    private void DrawLesson(CoachHint hint, Vector2 min)
    {
        float opacity = (float)Math.Clamp(_taught / .25, 0, 1); var size = new Vector2(TalkWidth, _talkHeight); var canvas = Kit.BeginPanel("hint", min, size, opacity: opacity);
        canvas.Text(Fonts.Strong, min + new Vector2(14, 13), hint.Title, Theme.Color(Theme.Accent, opacity));
        for (int i = 0; i < _talk.Count; i++) canvas.Text(Fonts.Body, min + new Vector2(14, 34 + i * 19), _talk[i], Theme.Color(Theme.Text, opacity));
        if (Kit.Hit("dismiss", min + new Vector2(size.X - 28, 6), new(22, 22), out _, out float glow, "Got it")) Coach?.Dismiss();
        Icons.Draw(canvas, Icon.Close, min + new Vector2(size.X - 17, 17), 6, Theme.Color(Theme.Mix(Theme.Faint, Theme.Text, glow), opacity)); Kit.EndPanel();
    }

    // ---- the short line, at the top ----------------------------------------

    private const float LineWidth = 420; private float _lineWidth; private string _lineTopic = "";
    private void DrawLine(Vector2 topCentre)
    {
        if (_voice.Showing is not { } line) { _lineTopic = ""; return; }
        bool alarm = line.Urgency == Urgency.Alarm; float cap = line.Key is { } key ? Kit.KeyCapWidth(key) + 10 : 0, left = 16 + cap; var text = Fonts.Body.Wrap(line.Text, LineWidth - cap); float width = line.Title is null ? 0 : Fonts.Strong.Width(line.Title);
        foreach (string l in text) width = Math.Max(width, Fonts.Body.Width(l)); width += left + 16;
        // Figures in it count, and the glass should not shiver with them.
        if (line.Topic != _lineTopic) (_lineTopic, _lineWidth) = (line.Topic, 0); width = _lineWidth = Math.Max(width, _lineWidth);
        float head = line.Title is null ? 0 : 19, height = 14 + head + text.Count * 18, opacity = line.Opacity; var min = Canvas.Snap(new(topCentre.X - width / 2, topCentre.Y - (1 - opacity) * 6)); var size = new Vector2(width, height); string name = Kit.Laid is null ? "" : "toast: " + line.Text;
        Canvas canvas; if (line.Act is null) { canvas = Covered ? Canvas.Background : Canvas.Foreground; Theme.Strength = GiveWay.Strength("line", min, size); Kit.Glass(canvas, min, min + size, opacity, name: name); }
        else { canvas = Kit.BeginPanel("line", min, size, opacity: opacity); if (Kit.Hit("offer", min, size, out _, out _)) line.Act(); }
        if (alarm) canvas.Fill(min, min + size, Theme.Color(line.Color, (_clock % .8 > .5 ? .08f : .2f) * opacity), Theme.Rounding);
        if (line.Key is { } sign) Kit.KeyCap(canvas, min + new Vector2(12, height / 2), sign);
        if (line.Title is { } title) canvas.Text(Fonts.Strong, min + new Vector2(left, 16), title, Theme.Color(Theme.Mix(line.Color, Vector4.One, .2f), opacity), new(0, .5f));
        var ink = line.Title is null && line.Color != Theme.Dim ? Theme.Mix(line.Color, Vector4.One, .45f) : Theme.Text;
        for (int i = 0; i < text.Count; i++) canvas.Text(Fonts.Body, new(min.X + left, min.Y + head + 16 + i * 18), text[i], Theme.Color(ink, opacity), new(0, .5f));
        if (line.Act is null) Theme.Strength = 1; else Kit.EndPanel();
    }

    // ---- what is still wrong, in a word --------------------------------------

    /// <summary>A small light and two words for every trouble that is not being talked about, from the bottom up. The rest of it is a tooltip.</summary>
    private void DrawLamps(Vector2 bottomRight)
    {
        float y = bottomRight.Y - 18; var canvas = Canvas.Background; int shown = 0;
        (Vector2 At, Vector2 Size) Lamp(string id, string title, string detail, Vector4 color, bool blink)
        {
            float width = Fonts.Small.Width(title) + 22; Vector2 min = Canvas.Snap(new(bottomRight.X - width, y)), size = new(width, 18); Theme.Strength = GiveWay.Strength("lamp" + id, min, size); if (Kit.Laid is not null) Kit.Lay("lamp", min, min + size);
            canvas.Fill(min - new Vector2(2, 0), min + size + new Vector2(4, 0), Theme.Color(Well, .5f), 9); canvas.Disc(min + new Vector2(width - 6, 9), 4, Theme.Color(color, blink && _clock % .8 > .5 ? .4f : 1)); canvas.Text(Fonts.Small, min + new Vector2(width - 16, 9), title, Theme.Color(Theme.Mix(color, Vector4.One, .3f)), new(1, .5f)); y -= 20;
            if (Kit.Inside(ImGui.GetIO().MousePos, min, min + size) && !ImGui.GetIO().WantCaptureMouse) Kit.Tooltip(detail, title); Theme.Strength = 1; return (min, size);
        }
        // Who flies is worth a sign for as long as it is not the player.
        if (_drawn?.Computer.Pilot is { } pilot) Lamp("program", Fonts.Small.Fit(pilot.Program.Name, 150), "This program is flying the craft. Touch the stick or the throttle, and you have it.", Theme.Guide, false);
        // The landing panel counts down to the braking by itself.
        foreach (var a in Warnings) if (!(_cued && a.Kind == AdvisoryKind.BrakeNow) && _voice.Showing?.Topic != TopicOf(a.Kind) && shown++ < 4) Lamp(a.Kind.ToString(), a.Title, services.Keys.Expand(a.Detail), ColorOf(a.Level), a.Level == AdvisoryLevel.Alert);
        if (Offer is { } offer && _voice.Showing?.Topic != offer.Topic)
        {
            var (at, size) = Lamp("offer", offer.Title!, offer.Text, offer.Color, false); Kit.BeginArea("lamp-offer", at, size); if (Kit.Hit("offered", at, size, out _, out _)) offer.Act?.Invoke(); Kit.EndPanel();
        }
    }
}
