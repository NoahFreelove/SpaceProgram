using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using Game.Client.Ui;
using Game.Core.Campaigns;
using ImGuiNET;
using Silk.NET.Input;

namespace Game.Client.Screens.Centre;

/// <summary>One of the places at the centre, once you are inside: a host on the left and the work on the right.</summary>
internal abstract class Room(SpaceCentreScreen centre)
{
    protected const float HostWidth = 236, Gap = 12;
    protected SpaceCentreScreen Centre => centre;
    protected GameServices Services => centre.Services;
    protected Career Career => centre.Career;
    protected Campaign Campaign => centre.Career.Campaign;

    internal abstract Place Place { get; }
    /// <summary>Character id of the person whose room it is.</summary>
    internal abstract string Host { get; }
    internal virtual string Mood => "meridian";
    /// <summary>True when the room draws its own scene instead of the view outside.</summary>
    internal virtual bool HasScene => false;
    internal virtual void DrawScene(double seconds) { }
    internal virtual void Update(double seconds) { }
    /// <summary>Draws the room into the space between the top strip and the bottom bar.</summary>
    internal abstract void Draw(Vector2 min, Vector2 size, double seconds);
    internal virtual bool KeyDown(Key key) => false;
    internal virtual void Left() { }

    private string? _remark; private int _remarkAt = -1;
    /// <summary>What the host has to say when nothing else is going on. Changes from flight to flight, not from second to second.</summary>
    protected string Remark
    {
        get
        {
            int at = (int)Campaign.State.Statistics.GetValueOrDefault("flights") + (int)(Campaign.State.TimeSeconds / Units.DaySeconds / 6);
            if (_remark is not null && at == _remarkAt) return _remark;
            _remarkAt = at;
            string id = "room-" + Place.ToString().ToLowerInvariant();
            var said = Campaign.Content.Texts.ContainsKey(id) ? Campaign.Compose(id).Paragraphs : [];
            return _remark = said.Count == 0 ? "" : said[^(1 + at % said.Count)].Text;
        }
    }
    /// <summary>Puts the host in the left column and returns the space beside it.</summary>
    protected (Vector2 Min, Vector2 Size) WithHost(Vector2 min, Vector2 size)
    {
        centre.Speech.DrawHost(min, new(HostWidth, size.Y), Host, Remark, centre.Clock);
        return (min + new Vector2(HostWidth + Gap, 0), size - new Vector2(HostWidth + Gap, 0));
    }

    /// <summary>A child area that scrolls. Draw into <see cref="Canvas.Window"/>, then call <see cref="EndScroll"/> with the height used.</summary>
    protected static Vector2 BeginScroll(string id, Vector2 min, Vector2 size)
    {
        ImGui.SetCursorScreenPos(min); ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild(id, size); ImGui.PopStyleVar(); return ImGui.GetCursorScreenPos();
    }
    protected static void EndScroll(Vector2 origin, float height)
    {
        ImGui.SetCursorScreenPos(origin); ImGui.Dummy(new(1, Math.Max(1, height))); ImGui.EndChild();
    }

    /// <summary>A row of tabs along the top of a panel; returns the chosen one.</summary>
    protected static int Tabs(Canvas canvas, Vector2 min, IReadOnlyList<(string Label, int Count)> tabs, int selected)
    {
        float x = min.X;
        for (int i = 0; i < tabs.Count; i++)
        {
            var (label, count) = tabs[i]; string number = count > 0 ? count.ToString() : "";
            float width = Fonts.Strong.Width(label) + (count > 0 ? Fonts.Small.Width(number) + 22 : 0) + 24;
            if (Kit.Hit("tab" + i, new(x, min.Y), new(width, 34), out _, out float glow)) selected = i;
            float on = Kit.Ease(ImGui.GetItemID() ^ 0x5bd1e995, selected == i);
            canvas.Text(Fonts.Strong, new(x + 12, min.Y + 17), label, Theme.Color(Theme.Mix(Theme.Dim, Theme.Text, Math.Max(on, glow))), new(0, .5f));
            if (count > 0)
            {
                float w = Fonts.Small.Width(number) + 12, left = x + width - w - 10;
                canvas.Fill(new(left, min.Y + 8), new(left + w, min.Y + 26), Theme.Color(Theme.Raised), 9);
                canvas.Text(Fonts.Small, new(left + w / 2, min.Y + 17), number, Theme.Color(Theme.Mix(Theme.Dim, Theme.Accent, on)), new(.5f, .5f));
            }
            if (on > 0)
                canvas.Fill(new(x + width / 2 - (width / 2 - 12) * on, min.Y + 32), new(x + width / 2 + (width / 2 - 12) * on, min.Y + 34),
                    Theme.Color(Theme.Accent));
            x += width;
        }
        return selected;
    }
    protected static void Empty(Canvas canvas, Vector2 min, Vector2 size, string text)
    {
        var lines = Fonts.Body.Wrap(text, Math.Min(360, size.X - 40));
        float y = min.Y + size.Y / 2 - lines.Count * 10;
        foreach (string l in lines) { canvas.Text(Fonts.Body, new(min.X + size.X / 2, y), l, Theme.Color(Theme.Dim), new(.5f, 0)); y += 20; }
    }

    protected string NameOf(string character) => Campaign.Content.Characters.GetValueOrDefault(character)?.Name ?? character;
    protected Vector4 ColorOf(string character) => Ink.Hex(Campaign.Content.Characters.GetValueOrDefault(character)?.Color ?? "#C8D0D8");
}
