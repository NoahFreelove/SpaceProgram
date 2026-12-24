using System;
using System.Globalization;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;

namespace Game.Client.Screens.Centre;

/// <summary>What is written down at home about a craft that has gone to another star. The leaf can be turned, and on the other side the time goes by that it takes.</summary>
/// <param name="turned">Goes on where the craft wakes up.</param>
internal sealed class FarewellPage(Farewell words, string date, Action turned) : Page(() => { })
{
    private const double Turning = 1.1, Counting = 3.2;
    private int _at = -1; private double _turn; private bool _through;

    protected override double Parting => _through ? 1.3 : .5;
    protected override bool Whole => _at >= 0;
    protected override string? Hint => _at < 0 ? null : base.Hint;
    /// <summary>Opens at one of the lines between, with the leaf already turned.</summary>
    internal void OpenAt(int line) { _at = line; _turn = 1; Age = Counting; }

    protected override bool Turn()
    {
        if (_at + 1 < words.Between.Count) { _at++; Age = _at == 0 ? -Turning * .7 : 0; return true; }
        _through = true; return false;
    }
    internal override void Skip() { if (_at >= 0) { _at = words.Between.Count - 1; _through = true; } Close(); }
    internal override void Finish() { if (_through) turned(); }
    internal override void Update(double seconds, GameServices services) { base.Update(seconds, services); if (_at >= 0) _turn = Math.Min(1, _turn + seconds / Turning); }

    protected override void Backdrop(Canvas canvas, Vector2 screen) =>
        canvas.Fill(Vector2.Zero, screen, Theme.Color(new Vector4(.006f, .009f, .016f, (.8f + .2f * (float)_turn) * (_through ? 1 : Leave))));

    protected override void Write(Canvas canvas, Vector2 screen, double clock)
    {
        float wide = Math.Min(660, screen.X - 60); var size = new Vector2(wide, 262 + 29 * Fonts.Number.Wrap(words.Text, wide - 88).Count); var min = Canvas.Snap(new((screen.X - size.X) / 2, (screen.Y - size.Y) / 2 - 24)); var max = min + size; if (_at >= 0) Between(canvas, screen);
        if (_turn >= 1) return;
        if (_turn > 0) { Lift(canvas, min, max, (float)_turn); return; }
        float ink = In(-.4); Paper.Leaf(canvas, min, max); float x = min.X + 44, width = size.X - 88, y = min.Y + 38;
        canvas.Label(new(x, y), date, Theme.Color(Paper.Faded, ink)); canvas.Text(Fonts.Title, new(x - 2, y + 22), Fonts.Title.Fit(words.Vessel, width), Theme.Color(Paper.Ink, ink)); y += 92;
        y = Paper.Write(canvas, Fonts.Number, new(x, y), width, words.Text, Paper.Ink with { W = In(.5) }, 29);
        y = max.Y - 82; canvas.Rule(new(x, y), width, Theme.Color(Paper.Rule)); float cell = width / 3; int n = 0;
        void Fact(string label, string value) { var at = new Vector2(x + n++ * cell, y + 14); canvas.Text(Fonts.Small, at, label, Theme.Color(Paper.Faded, In(1))); canvas.Text(Fonts.Number, at + new Vector2(0, 18), value, Theme.Color(Paper.Ink, In(1))); }
        var plain = CultureInfo.InvariantCulture; Fact("Speed left over", string.Create(plain, $"{words.Speed / 1000:0.0} km/s")); Fact("Beside the way", string.Create(plain, $"{words.Off * 180 / Math.PI:0.0}°")); Fact($"To {words.Star}", string.Create(plain, $"{words.LightYears:0.0} light years"));
        ImGui.SetCursorScreenPos(new(max.X - 190, max.Y + 22)); if (Kit.Button("Turn the page", new(190, 38), ButtonKind.Primary)) Next();
        ImGui.SetCursorScreenPos(new(min.X, max.Y + 22)); if (Kit.Button("Back to the office", new(170, 38), ButtonKind.Quiet, tip: "The craft waits. It has had practice")) Close();
    }

    private void Between(Canvas canvas, Vector2 screen)
    {
        float width = Math.Min(760, screen.X - 120), x = Canvas.Snap(new((screen.X - width) / 2, 0)).X, y = screen.Y / 2 - words.Between.Count * 31; string years = words.Years.ToString("N0", CultureInfo.InvariantCulture);
        for (int i = 0; i <= _at; i++)
        {
            string line = words.Between[i]; float light = i < _at ? .42f * Leave : In(0);
            // The years are counted while one waits, slowly at first.
            if (i == _at && Age < Counting && line.Contains(years, StringComparison.Ordinal)) { double t = Math.Clamp(Age / Counting, 0, 1); line = line.Replace(years, Math.Round(words.Years * Math.Pow(t, 4)).ToString("N0", CultureInfo.InvariantCulture), StringComparison.Ordinal); }
            canvas.Text(Fonts.Big, new(x, y), line, Theme.Color(Theme.Text, light)); y += 62;
        }
    }

    /// <summary>The leaf on its way over, held at the left edge.</summary>
    private static void Lift(Canvas canvas, Vector2 min, Vector2 max, float t)
    {
        t = t * t * (3 - 2 * t); float angle = t * MathF.PI * .98f, reach = MathF.Cos(angle) * (max.X - min.X), near = MathF.Sin(angle), fade = Math.Clamp((1 - t) * 4, 0, 1);
        // The free edge comes towards the reader, so it stands taller than the one that is held.
        float rise = near * 46, light = reach > 0 ? 1 - .35f * near : .62f - .3f * (1 - near); var tint = Paper.Sheet with { X = Paper.Sheet.X * light, Y = Paper.Sheet.Y * light, Z = Paper.Sheet.Z * light, W = fade };
        canvas.FillConvex([min, new(min.X + reach, min.Y - rise), new(min.X + reach, max.Y + rise), new(min.X, max.Y)], Theme.Color(tint));
        // What is written on it can no longer be read, only seen.
        if (reach > 0) foreach (var (height, from, to) in (ReadOnlySpan<(float, float, float)>)[(.17f, .07f, .2f), (.27f, .07f, .42f), (.31f, .07f, .42f), (.49f, .07f, .88f), (.75f, .07f, .93f), (.86f, .07f, .2f), (.86f, .36f, .47f), (.86f, .64f, .82f)])
        { Vector2 On(float x) => new(min.X + reach * x, min.Y - rise * x + height * (max.Y - min.Y + 2 * rise * x)); canvas.Line(On(from), On(to), Theme.Color(Paper.Ink, .5f * fade), height is .75f ? 1 : 3); }
        canvas.Line(new(min.X + reach, min.Y - rise), new(min.X + reach, max.Y + rise), Theme.Color(Paper.Ink, .25f * fade), 1);
    }
}
