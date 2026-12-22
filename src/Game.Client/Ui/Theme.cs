using System.Numerics;
using ImGuiNET;

namespace Game.Client.Ui;

/// <summary>Shared colours and ImGui styling.</summary>
internal static class Theme
{
    internal static readonly Vector4 Accent = new(1, .62f, .2f, 1), Good = new(.45f, .95f, .6f, 1), Warning = new(1, .8f, .25f, 1), Danger = new(1, .33f, .28f, 1),
        Text = new(.9f, .94f, .97f, 1), Dim = new(.55f, .62f, .7f, 1), Panel = new(.035f, .05f, .075f, .86f), Line = new(.25f, .35f, .45f, .6f);

    internal static void Apply(GameSettings settings)
    {
        var style = ImGui.GetStyle(); var c = style.Colors;
        style.WindowRounding = style.FrameRounding = style.PopupRounding = style.GrabRounding = 3; style.WindowBorderSize = 1; style.WindowPadding = new(12, 10);
        ImGui.GetIO().FontGlobalScale = settings.UiScale;
        c[(int)ImGuiCol.Text] = Text; c[(int)ImGuiCol.TextDisabled] = Dim; c[(int)ImGuiCol.WindowBg] = Panel; c[(int)ImGuiCol.Border] = Line;
        c[(int)ImGuiCol.Button] = new(.12f, .18f, .25f, 1); c[(int)ImGuiCol.ButtonHovered] = new(.2f, .3f, .4f, 1); c[(int)ImGuiCol.ButtonActive] = Accent;
        c[(int)ImGuiCol.FrameBg] = new(.08f, .11f, .15f, 1); c[(int)ImGuiCol.SliderGrab] = Accent; c[(int)ImGuiCol.CheckMark] = Accent;
        c[(int)ImGuiCol.TitleBg] = c[(int)ImGuiCol.TitleBgActive] = new(.06f, .09f, .13f, 1);
        c[(int)ImGuiCol.Header] = new(.14f, .21f, .29f, 1); c[(int)ImGuiCol.HeaderHovered] = new(.2f, .3f, .4f, 1); c[(int)ImGuiCol.HeaderActive] = Accent;
    }
    internal static uint Color(Vector4 color) => ImGui.ColorConvertFloat4ToU32(color);
}
