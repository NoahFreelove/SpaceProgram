using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Numerics;
using Engine.Platform;
using Game.Client.Pads;
using Game.Client.Ui;
using Game.Craft;
using ImGuiNET;

namespace Game.Client.Screens.Hangar;

// The bar along the top, the tools under the craft, the first-time greeting and the menu of a part.
internal sealed partial class HangarScreen
{
    private const float StripHeight = 46, StripWidth = 492;
    private (Vector2 Min, Vector2 Max) _strip, _menuArea; private (Vector2 Min, Vector2 Max)? _welcome;
    private (string Node, Vector2 At)? _menu; private string _name = ""; private bool _naming;

    // ---- top bar ---------------------------------------------------------------

    private void DrawBar(Vector2 screen)
    {
        var canvas = Kit.BeginArea("bar", Vector2.Zero, new(screen.X, BarHeight)); float middle = BarHeight / 2, x = 10;
        canvas.Gradient(Vector2.Zero, new(screen.X, BarHeight), new(.05f, .078f, .122f, .95f), new(.026f, .04f, .068f, .95f));
        canvas.Rule(new(0, BarHeight - 1), screen.X, Theme.Color(Theme.Line));
        bool Button(string id, Glyph glyph, string tip, bool enabled = true)
        { bool clicked = HangarGlyphs.Button(id, glyph, new(x, middle - 17), 34, tip, enabled: enabled); x += 36; return clicked; }
        string Hint(string text, GameAction action) => $"{text} ({_services.Keys.NameOf(action)})";

        if (Button("menu", Glyph.Menu, $"Menu ({_services.Keys.Say("Esc", PadButton.Start)})")) Overlays.Push(new HangarMenuOverlay(this));
        x = canvas.Text(Fonts.Strong, new(x + 6, middle), Fonts.Strong.Fit(Request.Title, 190), Theme.Color(Theme.Accent), new(0, .5f)) + 14;
        canvas.Fill(new(x, 14), new(x + 1, BarHeight - 14), Theme.Color(Theme.Line)); x += 8;
        x = DrawCraftName(canvas, x, middle);
        if (Button("about", Glyph.Pencil, "Name and description", Design.Parts.Count > 0)) Rename();
        if (Button("new", Glyph.New, Hint("New craft", GameAction.HangarNew))) StartNew();
        if (Button("open", Glyph.Open, Hint("Open a craft", GameAction.HangarOpen))) Open();
        if (Button("save", Glyph.Save, Hint("Save", GameAction.HangarSave), Design.Parts.Count > 0)) Save();
        x += 10;
        if (Button("undo", Glyph.Undo, Hint("Undo", GameAction.HangarUndo), Bench.Editor.CanUndo || Bench.HoldingLifted)) Bench.Undo();
        if (Button("redo", Glyph.Redo, Hint("Redo", GameAction.HangarRedo), Bench.Editor.CanRedo && Bench.Held is null)) Bench.Redo();

        bool ready = Design.Parts.Count > 0; string? again = Request.Launch is null && _services.Settings.LastStart is { } last ? $"Straight away, {Screens.Start.StartChoice.Say(last)}" : null; float right = screen.X - 10;
        if (again is not null && HangarGlyphs.Button("again", Glyph.Redo, new(right - 30, middle - 17), 34, again, enabled: ready)) Launch(again: true);
        right -= again is not null ? 34 : 0; ImGui.SetCursorScreenPos(new(right - 128, middle - 17));
        if (Kit.Button("Launch", new(128, 34), ButtonKind.Primary, ready, !ready ? "Build something first" : Request.Launch is null ? "Roll it out, to any world" : "Roll it out to the pad")) Launch();
        if (Request.Funds is { } funds) DrawFunds(canvas, right - 148, middle, funds);
        Kit.EndPanel();
    }

    private float DrawCraftName(Canvas canvas, float x, float middle)
    {
        const float width = 236; if (!_naming) _name = Design.Name;
        ImGui.SetCursorScreenPos(new(x, middle - 16)); ImGui.SetNextItemWidth(width);
        ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8, (32 - ImGui.GetFontSize()) / 2));
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0);
        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero); bool typed = Kit.Field("##craft-name", ref _name, 48, width, "Name of the craft", flags: ImGuiInputTextFlags.AutoSelectAll) && WithPad;
        ImGui.PopStyleColor(); ImGui.PopStyleVar(2);
        _naming = ImGui.IsItemActive(); bool hovered = ImGui.IsItemHovered(); float glow = Kit.Ease(ImGui.GetItemID() ^ 0x51ed, hovered || _naming);
        if (glow > 0) canvas.Outline(new(x, middle - 16), new(x + width, middle + 16), Theme.Color(_naming ? Theme.Accent : Theme.Line, glow), 4);
        if ((typed || ImGui.IsItemDeactivatedAfterEdit()) && _name.Trim().Length > 0 && _name.Trim() != Design.Name)
        {
            if (Bench.Held is not null) Bench.Cancel(); Bench.Editor.Rename(_name);
        }
        if (Changed && !_naming)
        {
            var dot = new Vector2(Math.Min(x + width - 10, x + 20 + Fonts.Body.Width(_name)), middle); canvas.Disc(dot, 3.5f, Theme.Color(Theme.Accent));
            if (Kit.Inside(ImGui.GetIO().MousePos, dot - new Vector2(8), dot + new Vector2(8)))
                Kit.Tooltip("Not saved yet. Your work is kept between visits either way.");
        }
        return x + width + 6;
    }

    /// <summary>What is left after paying for the craft.</summary>
    private void DrawFunds(Canvas canvas, float right, float middle, double funds)
    {
        double cost = Request.CostOf(Bench.Editor.Stats), left = funds - cost; var color = left < 0 ? Theme.Danger : Theme.Text;
        float start = right - Fonts.Number.Width(PartFacts.Money(Math.Abs(left)));
        canvas.Text(Fonts.Number, new(right, middle - 1), PartFacts.Money(Math.Abs(left)), Theme.Color(color), new(1, .5f));
        HangarGlyphs.Draw(canvas, Glyph.Funds, new(start - 14, middle), 8, Theme.Color(color, .8f));
        canvas.Text(Fonts.Small, new(start - 30, middle), left < 0 ? "Over budget by" : "Left to spend", Theme.Color(Theme.Dim), new(1, .5f));
    }

    // ---- tools under the craft -----------------------------------------------------

    private void DrawStrip(Vector2 screen)
    {
        var min = new Vector2(Middle(screen) - StripWidth / 2, screen.Y - Margin - StripHeight); _strip = (min, min + new Vector2(StripWidth, StripHeight));
        var canvas = Kit.BeginPanel("tools", min, new(StripWidth, StripHeight)); float x = min.X + 8, y = min.Y + 6; var keys = _services.Keys;
        void Gap() { canvas.Fill(new(x + 4, y + 6), new(x + 5, y + 28), Theme.Color(Theme.Line)); x += 11; }

        for (int i = 0; i < HangarBench.Symmetries.Length; i++)
        {
            int copies = HangarBench.Symmetries[i];
            bool on = Bench.Symmetry == copies; var at = new Vector2(x, y);
            string tip = copies == 1 ? "One at a time" : $"{copies} around the middle";
            if (Kit.Hit("copies" + copies, at, new(36, 34), out _, out float glow, $"{tip} ({keys.NameOf(GameAction.HangarSymmetry)})"))
                Bench.SetSymmetry(copies);
            if (on)
            {
                canvas.Fill(at, at + new Vector2(36, 34), Theme.Color(new Vector4(.2f, .27f, .36f, 1)), 4);
                canvas.Fill(at + new Vector2(8, 31), at + new Vector2(28, 33), Theme.Color(Theme.Accent));
            }
            else if (glow > 0) canvas.Fill(at, at + new Vector2(36, 34), Theme.Color(Theme.Raised, glow), 4);
            HangarGlyphs.Copies(canvas, at + new Vector2(18, 16), 11, copies,
                Theme.Color(Theme.Mix(Theme.Dim, on ? Theme.Accent : Theme.Text, on ? 1 : glow)));
            x += 38;
        }
        Gap();
        if (HangarGlyphs.Button("steps", Glyph.Steps, new(x, y), 34,
            $"Snap to steps of {PartSnapping.AngleStep:0}° ({keys.NameOf(GameAction.HangarAngleSnap)})", Bench.AngleSnap))
            Bench.AngleSnap = !Bench.AngleSnap;
        x += 36; Gap();
        if (HangarGlyphs.Button("mass", Glyph.Mass, new(x, y), 34, "Show the centre of mass", ShowMass)) ShowMass = !ShowMass;
        x += 36;
        if (HangarGlyphs.Button("pressure", Glyph.Pressure, new(x, y), 34, "Show the centre of pressure. Keep it below the mass.", ShowPressure))
            ShowPressure = !ShowPressure;
        x += 36; if (HangarGlyphs.Button("thrust", Glyph.Thrust, new(x, y), 34, "Show where the engines push", ShowThrust)) ShowThrust = !ShowThrust;
        x += 36; Gap();
        if (HangarGlyphs.Button("frame", Glyph.Frame, new(x, y), 34, $"Show the whole craft ({keys.NameOf(GameAction.HangarFrame)})")) Bench.FrameAll();
        x += 36;
        if (HangarGlyphs.Button("bin", Glyph.Bin, new(x, y), 34, $"Throw away what is in the hand ({keys.NameOf(GameAction.HangarDelete)})",
            enabled: Bench.Held is not null))
            Bench.Discard();
        Kit.EndPanel();
    }

    /// <summary>What the mouse and keys would do right now.</summary>
    private void DrawHints(Vector2 middle)
    {
        if (WithPad) { DrawPadHints(middle); return; }
        if (Bench.Placed.Count == 0 && Bench.Held is null) return;
        var keys = _services.Keys; string Two(GameAction a, GameAction b) => $"{keys.NameOf(a)} {keys.NameOf(b)}";
        var hints = new List<(string Key, string Does)>();
        if (Bench.Held is null) hints.AddRange([("Click", "pick up"), ("Alt+Click", "copy"), ("Right click", "more"), ("Drag", "look around")]);
        else if (Bench.Snap.Where is { At: DesignSocket.Side, Parent: not null })
        {
            hints.AddRange([("Click", "attach"), ("Shift", "keep one in hand")]); bool around = !Bench.OnSideSeparator;
            if (around) hints.Add((Two(GameAction.HangarTurnLeft, GameAction.HangarTurnRight), "around"));
            hints.Add((Two(GameAction.HangarRaise, GameAction.HangarLower), "up, down")); if (around) hints.Add((keys.NameOf(GameAction.HangarSymmetry), "copies"));
        }
        else
            hints.AddRange([("Click", Bench.Snap.Fits ? "attach" : "put down"), ("Right click", Bench.HoldingLifted ? "put it back" : "never mind"),
                (keys.NameOf(GameAction.HangarDelete), "throw away")]);
        float Cap(string key) => Math.Max(22, Fonts.Small.Width(key) + 12); var canvas = Canvas.Background;
        float width = hints.Sum(h => Cap(h.Key) + 6 + Fonts.Small.Width(h.Does)) + (hints.Count - 1) * 16, x = middle.X - width / 2;
        canvas.Fill(new(x - 10, middle.Y - 15), new(x + width + 12, middle.Y + 15), Theme.Color(new Vector4(.03f, .046f, .075f, .72f)), 6);
        foreach (var (key, does) in hints)
        {
            x += Kit.KeyCap(canvas, new(x, middle.Y), key) + 6;
            x = canvas.Text(Fonts.Small, new(x, middle.Y), does, Theme.Color(Theme.Text), new(0, .5f)) + 16;
        }
    }

    // ---- an empty floor --------------------------------------------------------------

    private void DrawWelcome(Vector2 screen)
    {
        _welcome = null; if (Bench.Placed.Count > 0 || Bench.Held is not null || Focus.On && Shelf.Reading) return;
        var size = new Vector2(392, 148); var min = new Vector2(Middle(screen) - size.X / 2, BarHeight + Math.Max(28, screen.Y * .10f));
        _welcome = (min, min + size);
        var canvas = Kit.BeginPanel("welcome", min, size);
        float middle = min.X + size.X / 2;
        var (title, first, second) = Design.Parts.Count == 0 ? ("The floor is yours", "Begin with a capsule or a probe core from the shelf.", "Everything else hangs from that.")
            : ("This craft cannot be shown", Bench.Editor.Missing.Count > 0 ? "It begins with a part that is not installed." : "Its drawing does not add up.", "What is wrong with it is listed on the right.");
        canvas.Text(Fonts.Number, new(middle, min.Y + 32), title, Theme.Color(Theme.Text), new(.5f, .5f));
        canvas.Text(Fonts.Body, new(middle, min.Y + 60), first, Theme.Color(Theme.Dim), new(.5f, .5f));
        canvas.Text(Fonts.Body, new(middle, min.Y + 79), second, Theme.Color(Theme.Dim), new(.5f, .5f));
        ImGui.SetCursorScreenPos(new(middle - 105, min.Y + 101)); if (Kit.Button("Open a ready-made craft", new(210, 32))) Open();
        Kit.EndPanel();
    }

    // ---- the menu of one part ----------------------------------------------------------

    internal void OpenMenu(string node) => _menu = (node, Pointing);

    private void DrawMenu(Vector2 screen)
    {
        if (_menu is not { } menu) return;
        if (Bench.Held is not null || Bench.Editor.Design.Find(menu.Node) is not { } node || _services.Parts.Find(node.Part) is not { } part)
        {
            _menu = null; return;
        }
        bool side = node.At == DesignSocket.Side, root = node.Parent is null; int branch = Bench.Editor.Design.Branch(node.Id).Count; const float width = 236;
        var size = new Vector2(width, 46 + (side ? 62 : 0) + 34 * (root ? 3 : 4) + 8);
        var min = Vector2.Min(menu.At + new Vector2(4, 4), new(screen.X - CraftPanel.Width - Margin * 2 - width, screen.Y - size.Y - Margin));
        _menuArea = (min, min + size);
        ImGui.SetNextWindowFocus(); Focus.Scope("part-menu", true); var canvas = Kit.BeginPanel("part-menu", min, size, front: true);
        canvas.Fill(min, min + size, Theme.Color(new Vector4(.035f, .055f, .09f, .75f)), Theme.Rounding);
        canvas.Text(Fonts.Strong, min + new Vector2(14, 16), Fonts.Strong.Fit(part.Name, width - 28), Theme.Color(Theme.Text), new(0, .5f));
        canvas.Text(Fonts.Small, min + new Vector2(14, 32), PartFacts.KeyFigure(part), Theme.Color(Theme.Dim), new(0, .5f));
        float y = min.Y + 46; var keys = _services.Keys;
        bool Item(string label, string key, Vector4? color = null)
        {
            var at = new Vector2(min.X + 5, y); y += 34;
            bool clicked = Kit.Hit(label, at, new(width - 10, 32), out _, out float glow);
            if (glow > 0) canvas.Fill(at, at + new Vector2(width - 10, 32), Theme.Color(Theme.Raised, glow), 4);
            canvas.Text(Fonts.Body, at + new Vector2(10, 16), label, Theme.Color(color ?? Theme.Text), new(0, .5f));
            canvas.Text(Fonts.Small, at + new Vector2(width - 20, 16), key, Theme.Color(Theme.Faint), new(1, .5f));
            if (clicked) _menu = null;
            return clicked;
        }
        if (side)
        {
            var counted = Bench.Editor.Copied(node.Id) ?? node; canvas.Label(new(min.X + 14, y + 6), counted == node ? "Copies around the middle" : "Copies, with its separator", Theme.Color(Theme.Dim)); ImGui.SetCursorScreenPos(new(min.X + 12, y + 22));
            string[] counts = HangarBench.Symmetries.Select(s => s.ToString(CultureInfo.InvariantCulture)).ToArray();
            int now = Math.Max(0, Array.IndexOf(HangarBench.Symmetries, counted.Symmetry)), next = Kit.Segmented("around", counts, now, width - 24, 28);
            if (next != now) Bench.Edit(e => e.SetSymmetry(node.Id, HangarBench.Symmetries[next]));
            y += 62;
        }
        if (Item(branch > 1 ? $"Pick up with {branch - 1} more" : "Pick up", keys.Say("Click", PadButton.South))) Bench.PickUp(node.Id);
        if (Item("Copy", WithPad ? new PadChord(PadButton.South, PadLayer.Left).Sign() : "Alt+Click")) Bench.PickUp(node.Id, copy: true);
        if (!root && Item("Build from here", ""))
        {
            if (Bench.Edit(e => e.Reroot(node.Id)).Ok) _toasts.Add($"{part.Name} is now what everything else hangs from", Theme.Accent);
        }
        if (Item("Throw away", _services.Keys.NameOf(GameAction.HangarDelete), Theme.Danger)) Bench.Remove(node.Id);
        if ((ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
            && !Kit.Inside(ImGui.GetIO().MousePos, min, min + size) && ImGui.IsWindowAppearing() == false)
            _menu = null;
        Kit.EndPanel();
    }
}
