using System;
using System.Numerics;
using Engine.Platform;
using Game.Client.Ui;
using Game.Core.Campaigns;

namespace Game.Client.Screens.Centre;

/// <summary>A page that asks for a moment of quiet before anything else goes on. Most are dark; one may bring a picture.</summary>
internal abstract class Page(Action read)
{
    private double _leaving = -1; protected double Age { get; set; }
    /// <summary>Seconds it takes to fade.</summary>
    protected virtual double Parting => .5;
    protected float Leave => _leaving < 0 ? 1 : (float)Math.Clamp(1 - _leaving / Parting, 0, 1);
    internal bool Finished => _leaving > Parting;
    internal virtual void Finish() => read();
    /// <summary>Turns the page.</summary>
    internal void Next() { if (_leaving < 0 && Age >= .35 && !Turn()) _leaving = 0; }
    /// <summary>Passes over whatever is left of it.</summary>
    internal virtual void Skip() => Next();
    protected void Close() { if (_leaving < 0) _leaving = 0; }
    /// <summary>Goes on to more of the same; false when there is no more.</summary>
    protected virtual bool Turn() => false;
    internal virtual void Update(double seconds, GameServices services) { Age += seconds; if (_leaving >= 0) _leaving += seconds; }
    protected float In(double from) => (float)Math.Clamp((Age - from) / .7, 0, 1) * Leave;
    protected abstract void Write(Canvas canvas, Vector2 screen, double clock);
    /// <summary>Whether a click anywhere turns the page. Not while there is something on it to choose.</summary>
    protected virtual bool Whole => true;
    /// <summary>True when the page draws a scene of its own instead of the yard.</summary>
    internal virtual bool HasScene => false;
    internal virtual void DrawScene() { }
    protected virtual void Backdrop(Canvas canvas, Vector2 screen) =>
        canvas.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(.014f, .02f, .034f, Leave)));
    protected virtual string? Hint => Age > 2 ? Focus.Shown ? $"{PadGlyphs.Of(PadButton.South)} goes on" : "Click or press Space" : null;

    internal void Draw(Vector2 screen, double clock)
    {
        var canvas = Kit.BeginArea("chapter", Vector2.Zero, screen);
        Backdrop(canvas, screen);
        if (Whole && Kit.Hit("turn", Vector2.Zero, screen, out _, out _)) Next();
        Write(canvas, screen, clock);
        if (Hint is { } hint)
            canvas.TextOver(Focus.Shown ? Fonts.Body : Fonts.Small, new(screen.X - 40, screen.Y - 44), hint, Theme.Color(Theme.Faint, In(2)), new(1, .5f));
        Kit.EndPanel();
    }
}

/// <summary>A part of the story: an act's opening, or the closing inventory. One passage at a time, at the reader's pace.</summary>
internal sealed class Chapter(StoryText text, string kicker, Action read) : Page(read)
{
    private int _at; private bool _cover = true, _said = true; private bool Short => text.Paragraphs.Count <= 1;

    protected override bool Turn()
    {
        if (_cover && !Short) _cover = false; else if (_at + 1 < text.Paragraphs.Count) _at++; else return false;
        Age = 0; _said = false; return true;
    }
    internal override void Update(double seconds, GameServices services)
    {
        if (!_said && text.Paragraphs[_at] is { Speaker: { } speaker } line && !services.IsCapture) services.Audio.PlayComms(speaker, line.Text);
        _said = true; base.Update(seconds, services);
    }

    protected override void Write(Canvas canvas, Vector2 screen, double clock)
    {
        float width = Math.Min(680, screen.X - 160), x = Canvas.Snap(new((screen.X - width) / 2, 0)).X;
        if (_cover)
        {
            // A chapter of one passage shares the page with its title.
            var lines = Short ? Fonts.Number.Wrap(text.Paragraphs[0].Text, width) : []; float y = screen.Y / 2 - 60 - lines.Count * 14;
            canvas.Label(new(x, y), kicker, Theme.Color(Theme.Accent, In(.1)));
            canvas.Fill(new(x, y + 20), new(x + 44, y + 22), Theme.Color(Theme.Accent, In(.1)));
            canvas.Text(Fonts.Title, new(x - 3, y + 40), text.Title, Theme.Color(Theme.Text, In(.3))); y += 118;
            foreach (string l in lines)
            {
                canvas.Text(Fonts.Number, new(x, y), l, Theme.Color(Theme.Mix(Theme.Text, Theme.Dim, .35f), In(1.1))); y += 29;
            }
            return;
        }
        var (speaker, passage) = text.Paragraphs[_at]; float side = speaker is null ? 0 : 190; var told = Fonts.Number.Wrap(passage, width - side);
        float top = screen.Y / 2 - told.Count * 15; const float face = 160;
        if (speaker is not null)
            Portrait.Draw(canvas, new(x, screen.Y / 2 - face / 2), face, speaker,
                new(Expression.Calm, clock, Age < passage.Length / 34.0 ? Portrait.Talking(Age) : 0), In(0));
        foreach (string l in told) { canvas.Text(Fonts.Number, new(x + side, top), l, Theme.Color(Theme.Text, In(0))); top += 30; }
        canvas.Text(Fonts.Small, new(screen.X / 2, screen.Y - 44), $"{_at + 1} / {text.Paragraphs.Count}", Theme.Color(Theme.Faint, Leave),
            new(.5f, .5f));
    }
}

/// <summary>Somebody did not come back. This is all that is said about it.</summary>
internal sealed class Memoriam(CrewMember person, string date, Action read) : Page(read)
{
    protected override void Write(Canvas canvas, Vector2 screen, double clock)
    {
        const float face = 230; float x = screen.X / 2, y = screen.Y / 2 - 210; var min = Canvas.Snap(new(x - face / 2, y));
        canvas.Fill(min - new Vector2(8), min + new Vector2(face + 8), Theme.Color(new Vector4(.93f, .91f, .85f, 1), In(.2)));
        Portrait.Draw(canvas, min, face, person.Character ?? person.Id, default, In(.2), person.Role, faded: true); y += face + 42;
        canvas.Text(Fonts.Big, new(x, y), person.Name, Theme.Color(Theme.Text, In(1)), new(.5f, 0));
        canvas.Text(Fonts.Body, new(x, y + 42), $"{CrewRoom.TradeOf(person.Role)}. {date}.", Theme.Color(Theme.Dim, In(1.3)), new(.5f, 0)); y += 84;
        foreach (string l in Fonts.Number.Wrap(person.Epitaph ?? "", Math.Min(640, screen.X - 120)))
        { canvas.Text(Fonts.Number, new(x, y), l, Theme.Color(Theme.Mix(Theme.Text, Theme.Dim, .3f), In(2)), new(.5f, 0)); y += 29; }
    }
}
