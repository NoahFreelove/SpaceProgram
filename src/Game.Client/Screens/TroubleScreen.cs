using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using ImGuiNET;
using Silk.NET.Input;
using Silk.NET.OpenGL;

namespace Game.Client.Screens;

/// <summary>Something for the player to read when a screen had to be given up.</summary>
/// <param name="While">What was going on, to follow "while": "you were flying".</param>
/// <param name="Report">The crash report, or null when none could be written.</param>
/// <param name="Again">The last failure was only just before this one.</param>
/// <param name="Trusted">The state of play was still whole, so if nothing was saved there was nothing to save.</param>
internal sealed record TroubleNotice(string While, string? Report, Kept Kept, bool Again, bool Trusted);

/// <summary>Takes the place of a screen that failed: says so plainly and offers ways on. It draws with as little as it can,
/// because nobody knows what else is broken.</summary>
internal sealed class TroubleScreen(GameServices services, TroubleNotice notice, IReadOnlyList<WayOn> ways, Func<WayOn, string?> take) : IScreen
{
    private const float Width = 620, Row = 54; private readonly List<WayOn> _ways = [.. ways]; private string? _problem; private bool _copied; private int _frames;
    public string Called => "this message was on the screen";

    private string Story => $"The game ran into a mistake while {notice.While}, and could not go on from there. " + (notice.Kept switch
    {
        { Saved: true } => "Everything up to that moment has been saved.",
        { Problem: { } problem } => $"{problem.TrimEnd('.')}. Older saves have not been touched.",
        _ when notice.Trusted => "Nothing was lost.",
        _ when notice.Again => "It has only just happened before, so nothing was saved this time. If one save keeps failing, go back to an earlier one.",
        _ => "Nothing was saved from that moment, because it may be damaged. Your saves are as they were.",
    });

    public void Render(double alpha)
    {
        // Whatever was being drawn may have been left halfway.
        var gl = services.App.Gl;
        gl.BindFramebuffer(FramebufferTarget.Framebuffer, 0); gl.UseProgram(0); gl.BindVertexArray(0); gl.Disable(EnableCap.ScissorTest);
        gl.ColorMask(true, true, true, true);
        gl.DepthMask(true); for (int i = 0; i < 16 && gl.GetError() is not (GLEnum.NoError or GLEnum.ContextLost); i++) { }
        gl.ClearColor(.018f, .028f, .046f, 1); gl.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit); _frames++;
    }

    public void DrawUi(double frameSeconds)
    {
        Drill.Fail("trouble"); Kit.KeyboardNavigation(true);
        var screen = ImGui.GetIO().DisplaySize; var story = Fonts.Body.Wrap(Story, Width); var said = _problem is null ? [] : Fonts.Small.Wrap(_problem, Width);
        var report = Fonts.Small.Wrap(notice.Report is { } path ? $"A crash report was written to {path}" : "No crash report could be written.", Width);
        float height = 92 + story.Count * 21 + 20 + _ways.Count * Row + said.Count * 18 + (said.Count > 0 ? 12 : 0) + 34 + report.Count * 17 + 66;
        var min = Canvas.Snap(Vector2.Max((screen - new Vector2(Width, height)) / 2, new(24, 24)));
        var canvas = Kit.BeginArea("trouble", Vector2.Zero, screen); float y = min.Y;
        canvas.Fill(new(min.X, y), new(min.X + 40, y + 2), Theme.Color(Theme.Warning));
        canvas.Text(Fonts.Title, new(min.X, y + 22), "Something went wrong", Theme.Color(Theme.Text)); y += 92;
        foreach (string line in story) { canvas.Text(Fonts.Body, new(min.X, y), line, Theme.Color(Theme.Text)); y += 21; }
        y += 20;
        foreach (var way in _ways.ToArray())
        {
            ImGui.SetCursorScreenPos(new(min.X - 10, y)); y += Row; ImGui.PushID(way.Key ?? way.Label);
            bool chosen = Kit.MenuItem(way.Label, Width + 20, way.Detail, true, 52); ImGui.PopID();
            // The first frames would still see the click or key that the last screen died of.
            if (chosen && _frames > 5) { _problem = take(way); if (_problem is not null) _ways.Remove(way); break; }
        }
        if (said.Count > 0) { y += 6; foreach (string line in said) { canvas.Text(Fonts.Small, new(min.X, y), line, Theme.Color(Theme.Danger)); y += 18; } y += 6; }
        y += 14; canvas.Rule(new(min.X, y), Width, Theme.Color(Theme.Line)); y += 20;
        foreach (string line in report) { canvas.Text(Fonts.Small, new(min.X, y), line, Theme.Color(Theme.Dim)); y += 17; }
        canvas.Text(Fonts.Small, new(min.X, y), "It stays on this computer. Pass it on yourself if you want this looked at.", Theme.Color(Theme.Dim)); y += 26;
        ImGui.SetCursorScreenPos(new(min.X, y));
        if (notice.Report is not null && Kit.Button(_copied ? "Copied" : "Copy the report", new(150, 30), ButtonKind.Normal,
            services.Input.Keyboards.Count > 0)) Copy(notice.Report);
        Kit.EndPanel();
    }

    private void Copy(string path)
    {
        try { services.Input.Keyboards[0].ClipboardText = File.ReadAllText(path); _copied = true; }
        catch (Exception ex) when (SafeFile.IsFileError(ex)) { _problem = $"The report could not be read, because {SafeFile.Say(ex)}."; }
    }
    public void KeyDown(Key key) { }
}
