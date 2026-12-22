using System;
using System.Numerics;
using Engine.Core;
using Engine.Rendering;
using Game.Core.Flight;
using Game.Rendering;
using ImGuiNET;

namespace Game.Client.Screens;

internal sealed class MainMenuScreen(GameServices services) : IScreen
{
    private double _time;
    public void Update(double frameSeconds) => _time += frameSeconds;
    public void Render(double alpha)
    {
        services.Renderer.BeginFrame(new SceneView(new CameraState(Vec3d.Zero, QuatD.FromYawPitchRoll(_time * .01, 0, 0), Math.PI / 3, .05), new(1.5e11, 0, 0), 7e8, _time));
        services.Renderer.EndFrame();
    }
    public void DrawUi(double frameSeconds)
    {
        var size = ImGui.GetIO().DisplaySize;
        ImGui.SetNextWindowPos(size / 2, ImGuiCond.Always, new Vector2(.5f)); ImGui.Begin("Space Program", ImGuiWindowFlags.NoCollapse | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoMove);
        if (ImGui.Button("Launch", new(220, 34))) services.App.Show(new FlightScreen(services, FlightScreen.StockFlight(services, LaunchKind.Pad)));
        if (ImGui.Button("Start in orbit", new(220, 34))) services.App.Show(new FlightScreen(services, FlightScreen.StockFlight(services, LaunchKind.Orbit)));
        if (ImGui.Button("Quit", new(220, 34))) services.App.Exit();
        ImGui.End();
    }
}
