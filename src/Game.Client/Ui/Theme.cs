using System;
using System.Numerics;
using ImGuiNET;

namespace Game.Client.Ui;

/// <summary>Shared colours and ImGui styling. Deep blue-black glass, thin rules and one warm
/// amber accent; every other hue carries a meaning.</summary>
internal static class Theme
{
    internal static readonly Vector4
        Accent = new(1, .67f, .28f, 1), Good = new(.47f, .9f, .64f, 1), Warning = new(1, .82f, .36f, 1), Danger = new(1, .37f, .32f, 1),
        Text = new(.91f, .945f, .975f, 1), Dim = new(.58f, .66f, .75f, 1), Faint = new(.37f, .44f, .53f, 1),
        Panel = new(.035f, .055f, .088f, .84f), PanelDeep = new(.018f, .028f, .05f, .9f), Raised = new(.11f, .155f, .215f, .92f), Line = new(.55f, .7f, .86f, .17f);

    /// <summary>Direction families, the same on the navball, the SAS ring and the maneuver handles.</summary>
    internal static readonly Vector4
        Prograde = new(.8f, .93f, .32f, 1), Normal = new(.8f, .52f, 1, 1), Radial = new(.32f, .83f, .95f, 1), Target = new(1, .5f, .72f, 1),
        Orbit = new(.45f, .82f, 1, 1), Plan = new(1, .67f, .28f, 1), Encounter = new(.76f, .6f, 1, 1), Guide = new(1, .42f, .95f, 1);

    internal const float Rounding = 5, Padding = 14;

    /// <summary>How strongly everything is drawn just now: less than 1 while a panel is stepping back.</summary>
    internal static float Strength { get; set; } = 1;
    internal static uint Color(Vector4 c)
    {
        static uint Byte(float v) => (uint)(Math.Clamp(v, 0, 1) * 255 + .5f);
        return Byte(c.X) | Byte(c.Y) << 8 | Byte(c.Z) << 16 | Byte(c.W * Strength) << 24;
    }
    internal static uint Color(Vector4 c, float opacity) => Color(c with { W = c.W * opacity });
    internal static Vector4 Mix(Vector4 a, Vector4 b, float t) => Vector4.Lerp(a, b, Math.Clamp(t, 0, 1));

    internal static void Apply()
    {
        var style = ImGui.GetStyle(); var c = style.Colors;
        style.WindowRounding = Rounding; style.FrameRounding = style.PopupRounding = style.GrabRounding = style.ScrollbarRounding = 4; style.WindowBorderSize = 1; style.FrameBorderSize = 1;
        style.WindowPadding = new(Padding, 12); style.FramePadding = new(10, 6); style.ItemSpacing = new(8, 8); style.ScrollbarSize = 8; style.DisabledAlpha = .45f;
        c[(int)ImGuiCol.Text] = Text; c[(int)ImGuiCol.TextDisabled] = Dim; c[(int)ImGuiCol.WindowBg] = Panel; c[(int)ImGuiCol.PopupBg] = PanelDeep with { W = .97f }; c[(int)ImGuiCol.Border] = Line;
        c[(int)ImGuiCol.Button] = Raised; c[(int)ImGuiCol.ButtonHovered] = new(.17f, .235f, .315f, 1); c[(int)ImGuiCol.ButtonActive] = new(.45f, .31f, .14f, 1);
        c[(int)ImGuiCol.FrameBg] = new(.05f, .075f, .115f, .95f); c[(int)ImGuiCol.FrameBgHovered] = new(.075f, .11f, .165f, 1); c[(int)ImGuiCol.FrameBgActive] = new(.09f, .13f, .19f, 1);
        c[(int)ImGuiCol.SliderGrab] = c[(int)ImGuiCol.SliderGrabActive] = c[(int)ImGuiCol.CheckMark] = Accent; c[(int)ImGuiCol.TextSelectedBg] = Accent with { W = .35f };
        c[(int)ImGuiCol.TitleBg] = c[(int)ImGuiCol.TitleBgActive] = c[(int)ImGuiCol.TitleBgCollapsed] = new(.045f, .07f, .11f, .97f);
        c[(int)ImGuiCol.Header] = Raised; c[(int)ImGuiCol.HeaderHovered] = new(.17f, .235f, .315f, 1); c[(int)ImGuiCol.HeaderActive] = new(.45f, .31f, .14f, 1);
        c[(int)ImGuiCol.ScrollbarBg] = default; c[(int)ImGuiCol.ScrollbarGrab] = new(.3f, .4f, .5f, .5f); c[(int)ImGuiCol.NavHighlight] = Accent; c[(int)ImGuiCol.Separator] = Line; c[(int)ImGuiCol.ModalWindowDimBg] = default;
    }
}
