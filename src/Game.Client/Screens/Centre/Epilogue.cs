using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Ui;
using Game.Core.Campaigns;
using Game.Core.Content;

namespace Game.Client.Screens.Centre;

/// <summary>The end of the story: the closing inventory, read over the places it speaks of in the sky this career has left behind,
/// from one evening at the cape to the next morning, and then the credits.</summary>
internal sealed class Epilogue : Page
{
    private enum Hour { Any, Dusk, Night, Dawn }
    private enum Shot { Office, Luna, Ground, Away, Observatory, Crew, Pad, Morning }
    /// <summary>What to look at while a paragraph of a group is read. Any other group stays with what is there.</summary>
    private static readonly Dictionary<string, Shot> Shots = new(StringComparer.Ordinal)
    {
        ["luna"] = Shot.Luna, ["hut"] = Shot.Ground, ["record"] = Shot.Observatory, ["known"] = Shot.Away, ["credit"] = Shot.Observatory,
        ["hearing"] = Shot.Observatory, ["lost"] = Shot.Crew, ["relief"] = Shot.Office, ["closing"] = Shot.Morning,
    };
    private const double Dimming = .7, Brightening = 1.3, Speed = 44;

    private readonly GameServices _services; private readonly CentreScene _scene; private readonly StoryText _text; private readonly Career _career;
    private readonly EndingViews _views; private readonly List<(UiFont Font, string Text, Vector4 Color, float After)> _credits = [];
    private int _at = -1; private Shot _shot = Shot.Office; private Shot? _next; private bool _said = true;
    private double _onShot, _dark = 1, _held, _time, _rolled = -1;

    internal Epilogue(GameServices services, Career career, CentreScene scene, StoryText text, Action read) : base(read)
    {
        _services = services; _career = career; _scene = scene; _text = text; _time = career.State.TimeSeconds; var content = career.Campaign.Content;
        string home = content.Rules.HomeBody;
        string? moon = content.World.Build().Bodies.Where(b => b.Parent?.Name == home).MaxBy(b => b.Radius)?.Name;
        var now = scene.Session; _views = new(now.System, now.Clock, now.Bodies.DebrisFields, home, moon);
        List(services.Content); Pass(_shot);
    }

    internal override bool HasScene => true;
    protected override double Parting => 1.4;
    protected override string? Hint => _rolled >= 0 ? null : Age > 2.5 ? Focus.Shown ? $"{PadGlyphs.Of(PadButton.South)} for more, {PadGlyphs.Of(PadButton.East)} to leave" : "Space for more, Esc to leave" : null;
    private bool Rolling => _rolled >= 0;
    /// <summary>0..1: how much of the picture shows.</summary>
    private float Light => (float)(1 - _dark) * Leave;

    // ---- turning over ----------------------------------------------------

    protected override bool Turn()
    {
        if (Rolling) return false;
        if (_next is not null || _dark > .6) return true;   // between two places: there is nothing to read yet
        if (_at + 1 >= _text.Paragraphs.Count) { _rolled = 0; Age = 0; return true; }
        _at++; Age = 0; _said = false; var shot = Of(_at); if (shot != _shot) _next = shot; return true;
    }
    internal override void Skip() => Close();
    /// <summary>Opens at the first paragraph of a group, or at the credits.</summary>
    internal void OpenAt(string group)
    {
        int last = _text.Paragraphs.Count - 1; _at = group == "credits" ? last : Enumerable.Range(0, last + 1).First(i => _text.Groups[i] == group);
        // The way there decides what an unnamed paragraph is read over.
        int asked = _at; for (_at = 0; _at <= asked; _at++) _shot = Of(_at);
        _at = asked; _dark = 1; _held = _onShot = Age = 0; Pass(_shot); if (group == "credits") _rolled = 0;
    }

    private Shot Of(int paragraph)
    {
        if (_text.Groups.ElementAtOrDefault(paragraph) is { } group) return Shots.GetValueOrDefault(group, _shot);
        // The last of the inventory is about flying.
        return paragraph + 1 < _text.Paragraphs.Count && _text.Groups.ElementAtOrDefault(paragraph + 1) == "closing" ? Shot.Pad : _shot;
    }
    private static Hour HourOf(Shot shot) => shot switch
    { Shot.Morning => Hour.Dawn, Shot.Observatory or Shot.Crew or Shot.Pad => Hour.Night, Shot.Office => Hour.Dusk, _ => Hour.Any };

    /// <summary>Lets the evening go on until the light is right for a place. Time only ever goes forward here.</summary>
    private void Pass(Shot shot)
    {
        double sun = _scene.SunAt(_time), day = _career.Calendar.DaySeconds; bool rising = _scene.SunAt(_time + 60) > sun;
        switch (HourOf(shot))
        {
            // Back at the office later in the night it is simply night.
            case Hour.Dusk when _at < 0 && (rising || sun is < -.1 or > .12): _time = _scene.NextSun(_time, day, .05, rising: false); break;
            case Hour.Night when sun > -.12: _time = _scene.NextSun(_time, day, -.15, rising: false); break;
            case Hour.Dawn when !rising || sun is < -.06 or > .1: _time = _scene.NextSun(_time, day, -.035, rising: true); break;
        }
        _scene.ShowTime(_time); _views.Begin();
    }

    internal override void Update(double seconds, GameServices services)
    {
        base.Update(seconds, services); _onShot += seconds;
        if (_next is { } next)
        {
            _dark = Math.Min(1, _dark + seconds / Dimming); Age = 0;
            if (_dark >= 1) { _shot = next; _next = null; _onShot = _held = 0; Pass(next); }
        }
        else if (_dark > 0)
        {
            // The first moments of a new place are spent loading its ground, and the sky may have a night to catch up on.
            _held += seconds; if (_held > .5 && !_scene.Catching || _held > 4) _dark = Math.Max(0, _dark - seconds / Brightening); if (_dark > .3) Age = 0;
        }
        if (_dark < 1) { _time += seconds * (Rolling ? 16 : 5); _scene.ShowTime(_time); }
        if (!_said && _dark <= .3 && _next is null)
        {
            if (_text.Paragraphs[_at] is { Speaker: { } speaker } line && !services.IsCapture) services.Audio.PlayComms(speaker, line.Text);
            _said = true;
        }
        if (Rolling && (_rolled += seconds) * Speed > _credits.Sum(l => l.After) + ImGuiNET.ImGui.GetIO().DisplaySize.Y * .62f) Close();
    }

    // ---- the picture -----------------------------------------------------

    internal override void DrawScene()
    {
        double t = _onShot, aspect = _services.Renderer.Width / (double)Math.Max(1, _services.Renderer.Height);
        // A long move that never quite stops.
        double way = 1 - Math.Exp(-t / 30), roll = Rolling ? 1 - Math.Exp(-_rolled / 35) : 0;
        switch (_shot)
        {
            case Shot.Luna: _scene.DrawFrom(_views.Luna(t, aspect)); break;
            case Shot.Ground: _scene.DrawFrom(_views.Ground(t, aspect)); break;
            case Shot.Away: _scene.DrawFrom(_views.Away(t, aspect)); break;
            case Shot.Observatory: _scene.DrawFrom(new Viewpoint(new(-392, 24, -330), .75 + way * .12, -.04, 86 - way * 8), .34); break;
            case Shot.Crew: _scene.DrawFrom(new Viewpoint(new(-352, 7, -520), -.35 - way * .1, .06, 80 - way * 6), .34); break;
            case Shot.Pad: _scene.DrawFrom(new Viewpoint(new(0, 22, 0), -.6 + way * .12, .03, 170 - way * 12), .34); break;
            case Shot.Morning:
                // The camera rises with the sun while the credits pass.
                var over = new Vector3(0, (float)(20 + roll * 34), 0); double far = 150 - way * 8 + roll * 190;
                _scene.DrawFrom(new Viewpoint(over, -1.42 + way * .1, -.015 - roll * .05, far), .34 * (1 - roll)); break;
            default: _scene.DrawFrom(new Viewpoint(new(-190, 12, -545), .35 + way * .1, .07, 120 - way * 10), .34); break;
        }
    }

    protected override void Backdrop(Canvas canvas, Vector2 screen)
    {
        // Shade under the words, bars above and below, and the dark between two places.
        var ink = new Vector3(.008f, .013f, .024f); float bar = MathF.Round(screen.Y * .075f); const int steps = 14; var column = Column(screen);
        float reach = Math.Min(column.X + column.Y + 300, screen.X);
        float words = Rolling ? (float)Math.Clamp(1 - _rolled / 2, 0, 1) : _at < 0 ? .55f : 1;
        for (int i = 0; i < steps && words > 0; i++)
        {
            float a = i / (float)steps, b = (i + 1) / (float)steps;
            canvas.Across(new(reach * a, 0), new(reach * b, screen.Y), new(ink, Shade(a)), new(ink, Shade(b)));
        }
        float Shade(float f) { f = Math.Clamp((f - .3f) / .7f, 0, 1); return .84f * words * Leave * (1 - f * f * (3 - 2 * f)); }
        if (Rolling) canvas.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(ink, .52f * Leave * (float)Math.Clamp(_rolled / 3, 0, 1))));
        uint black = Theme.Color(new Vector4(ink * .4f, 1));
        canvas.Fill(Vector2.Zero, new(screen.X, bar), black); canvas.Fill(new(0, screen.Y - bar), screen, black);
        canvas.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(ink * .4f, 1 - Light)));
    }

    /// <summary>Left edge and width of the words.</summary>
    private static Vector2 Column(Vector2 screen) => new(MathF.Round(Math.Clamp(screen.X * .06f, 40, 150)), Math.Clamp(screen.X * .42f, 360, 600));

    protected override void Write(Canvas canvas, Vector2 screen, double clock)
    {
        if (Rolling) { Roll(canvas, screen); return; }
        var column = Column(screen); float x = column.X;
        if (_at < 0)
        {
            float middle = screen.Y / 2 - 40; canvas.Label(new(x, middle), "Some time later", Theme.Color(Theme.Accent, In(.4) * Light));
            canvas.Fill(new(x, middle + 20), new(x + 44, middle + 22), Theme.Color(Theme.Accent, In(.4) * Light));
            canvas.Text(Fonts.Title, new(x - 3, middle + 40), _text.Title, Theme.Color(Theme.Text, In(1) * Light)); return;
        }
        if (_next is not null) return;
        var (speaker, passage) = _text.Paragraphs[_at]; var told = Fonts.Number.Wrap(passage, column.Y);
        const float face = 104, line = 30; float show = In(.2) * Light;
        float height = told.Count * line + (speaker is null ? 0 : face + 26), top = Math.Max(screen.Y * .075f + 24, screen.Y * .56f - height / 2);
        if (speaker is not null)
        {
            float mouth = Age < passage.Length / 34.0 ? Portrait.Talking(Age) : 0;
            Portrait.Draw(canvas, Canvas.Snap(new(x, top)), face, speaker, new(Expression.Calm, clock, mouth), show);
            if (_career.Campaign.Content.Characters.GetValueOrDefault(speaker) is { } who)
                canvas.TextOver(Fonts.Strong, new(x + face + 16, top + face - 4), who.Name, Theme.Color(Theme.Dim, show), new(0, 1));
            top += face + 26;
        }
        foreach (string l in told) { canvas.TextOver(Fonts.Number, new(x, top), l, Theme.Color(Theme.Text, show)); top += line; }
    }

    // ---- the credits -----------------------------------------------------

    private void List(ContentDatabase content)
    {
        void Line(UiFont font, string text, Vector4 color, float after) => _credits.Add((font, text, color, after));
        void Section(string title, IEnumerable<string> lines)
        {
            string[] all = lines.ToArray(); if (all.Length == 0) return; Line(Fonts.Label, title.ToUpperInvariant(), Theme.Accent, 30);
            foreach (string l in all) Line(Fonts.Number, l, Theme.Text, 30); _credits[^1] = _credits[^1] with { After = 84 };
        }
        Line(Fonts.Big, _career.Title, Theme.Text, 96);
        var flown = _career.State.Crew.Values.Where(c => c.Flights > 0).OrderBy(c => c.Name, StringComparer.Ordinal);
        Section("Flown by", flown.Where(c => c.Status != CrewStatus.Lost).Select(c => c.Name));
        Section("Remembered", _career.Campaign.Memorial.Select(c => c.Name));
        foreach (var s in content.All<CreditSection>("credits").OrderBy(s => s.Order)) Section(s.Title, s.Lines);
    }

    private void Roll(Canvas canvas, Vector2 screen)
    {
        float y = screen.Y * .925f - (float)(_rolled * Speed), low = screen.Y * .925f, high = screen.Y * .075f;
        foreach (var (font, text, color, after) in _credits)
        {
            // They come up out of the lower bar and thin out below the upper one.
            float show = Math.Clamp((low - 26 - y) / 60, 0, 1) * Math.Clamp((y - high - 8) / 90, 0, 1) * Leave;
            if (show > 0) canvas.TextOver(font, new(screen.X / 2, y), text, Theme.Color(color, show), new(.5f, 0)); y += after;
        }
    }
}
