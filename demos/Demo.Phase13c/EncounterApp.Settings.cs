using System;
using System.IO;
using System.Numerics;
using System.Text.Json;
using Engine.Core;
using ImGuiNET;

namespace Demo.Phase13c;

internal sealed partial class EncounterApp
{
    private VisualSettings _visual = new();
    private const string VisualSettingsPath = "phase13c-visuals.json";
    private string? _visualError;
    private bool _sunView;
    private bool _visualDirty;
    private double _visualSaveDelay;

    private void LoadVisualSettings()
    {
        if (scene is not null || !File.Exists(VisualSettingsPath)) return;
        try { _visual = VisualSettings.Load(VisualSettingsPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        { _visualError = $"Could not load visual settings: {ex.Message}"; }
    }

    private void DrawVisualSettings()
    {
        if (!ImGui.CollapsingHeader("Visual settings")) return;
        bool changed = false;
        if (ImGui.Button("Low")) { _visual = VisualSettings.Preset(0); changed = true; }
        ImGui.SameLine();
        if (ImGui.Button("Balanced")) { _visual = VisualSettings.Preset(1); changed = true; }
        ImGui.SameLine();
        if (ImGui.Button("High")) { _visual = VisualSettings.Preset(2); changed = true; }
        changed |= ImGui.Checkbox("Visual effects", ref _visual.Effects);
        changed |= ImGui.Checkbox("Sun glare", ref _visual.SunGlare);
        changed |= ImGui.Checkbox("Lens flare", ref _visual.LensFlare);
        changed |= ImGui.Checkbox("Impact flash", ref _visual.ImpactFlash);
        changed |= ImGui.Checkbox("Impact camera glare", ref _visual.ImpactGlare);
        changed |= ImGui.Checkbox("Ejecta dust", ref _visual.Dust);
        changed |= ImGui.Checkbox("Glowing fragments", ref _visual.Embers);
        changed |= ImGui.Checkbox("Fragment trails", ref _visual.Streaks);
        changed |= ImGui.Checkbox("Surface ring", ref _visual.SurfaceRing);
        changed |= ImGui.Checkbox("Orbit comparison", ref _visual.OrbitLines);
        changed |= ImGui.SliderInt("Particle density", ref _visual.ParticlePercent, 0, 100, "%d%%");
        changed |= ImGui.SliderFloat("Particle / impact brightness", ref _visual.Brightness, 0, 6, "%.2f");
        changed |= ImGui.SliderFloat("Impact glare brightness", ref _visual.ImpactGlareBrightness, 0, 6, "%.2f");
        changed |= ImGui.SliderFloat("Sun glare brightness", ref _visual.GlareBrightness, 0, 6, "%.2f");
        changed |= ImGui.SliderFloat("Lens flare brightness", ref _visual.FlareBrightness, 0, 6, "%.2f");
        if (ImGui.Button(_sunView ? "Return to encounter" : "Look toward sun"))
            SetSunView(!_sunView);
        ImGui.TextWrapped("Sun effects appear when the sun is in view and not eclipsed. Lens flare also responds to a visible impact flash.");
        if (ImGui.SliderFloat("Scene resolution", ref _visual.RenderScale, .5f, 1, "%.2fx"))
        { changed = true; if (_visual.RenderScale < 1) _visual.Antialiasing = false; }
        changed |= ImGui.Checkbox("4x MSAA", ref _visual.Antialiasing);
        ImGui.TextDisabled("4x MSAA uses full scene resolution.");
        ImGui.TextWrapped("Settings save automatically to phase13c-visuals.json. Physics is unchanged. Bloom, atmospheric scattering and black-hole distortion are not implemented.");
        if (changed)
        {
            _visual.Normalize();
            _renderer!.SetQuality(_visual.Antialiasing ? 4 : 1, _visual.RenderScale);
            if (scene is null) { _visualDirty = true; _visualSaveDelay = .5; }
        }
        if (_visualError is not null) ImGui.TextWrapped(_visualError);
    }

    private void SetSunView(bool enabled)
    {
        _sunView = enabled;
        _camera.Distance = enabled ? _world.System.Root.Radius * 8 : 2e6;
        _camera.YawRadians = 0;
        _camera.PitchRadians = enabled ? -.2 : -1.1;
    }

    private void SaveVisualPreferences(double elapsed)
    {
        if (!_visualDirty) return;
        _visualSaveDelay -= elapsed;
        if (_visualSaveDelay > 0) return;
        _visualDirty = false;
        try { _visual.Save(VisualSettingsPath); _visualError = null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { _visualError = $"Settings applied but could not be saved: {ex.Message}"; }
    }

}
