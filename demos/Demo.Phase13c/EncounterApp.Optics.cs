using System;
using System.Numerics;
using Engine.Core;
using ImGuiNET;

namespace Demo.Phase13c;

internal sealed partial class EncounterApp
{
    private double SunVisibility(double time)
    {
        Vec3d source = _world.System.Root.AbsolutePosition(time) - _camera.Position;
        double visibility = 1;
        foreach (var body in _world.System.Bodies)
        {
            if (body.Parent is null) continue;
            // Multiple simultaneous occultors approximate independent coverage.
            // One occultor uses exact circle overlap in the angular-disk model.
            visibility *= LensOptics.VisibleDiskFraction(source, _world.System.Root.Radius,
                body.AbsolutePosition(time) - _camera.Position, body.Radius);
        }
        return visibility;
    }

    private void DrawCameraOptics(double time)
    {
        if (!_visual.Effects) return;
        Vec3d sun = _world.System.Root.AbsolutePosition(time);
        if (ProjectLight(sun, out var sunPixel, out float sunFacing))
        {
            float visibility = (float)SunVisibility(time);
            DrawGhosts(sunPixel, visibility * sunFacing);
            if (_visual.SunGlare && visibility > 0)
            {
                float diskRadius = (float)(ImGui.GetIO().DisplaySize.Y * _world.System.Root.Radius /
                    (2 * Math.Max(_world.System.Root.Radius, (sun - _camera.Position).Length) * Math.Tan(Math.PI / 6)));
                DrawHalo(sunPixel, Math.Max(100, diskRadius * 3), new(1, .8f, .45f), visibility * sunFacing * _visual.GlareBrightness * .025f);
                DrawHalo(sunPixel, Math.Max(40, diskRadius * 1.5f), new(1, .96f, .8f), visibility * sunFacing * _visual.GlareBrightness * .04f);
            }
        }
        if (!_visual.ImpactFlash || _world.ImpactTick is not { } tick) return;
        double age = time - _world.Clock.ToSeconds(new SimTime(tick));
        float envelope = (float)LensOptics.ImpactEnvelope(age);
        if (envelope <= 0) return;
        var parent = _world.System["A"];
        Vec3d normal = parent.Craters[^1].BodyFixedDirection;
        Vec3d point = parent.AbsolutePosition(time) + normal * (parent.Radius + 1800);
        if (!ProjectLight(point, out var impactPixel, out float facing)) return;
        facing *= (float)LensOptics.SurfaceFalloff(Vec3d.Dot(normal, (_camera.Position - point).Normalized()));
        foreach (var body in _world.System.Bodies)
        {
            if (ReferenceEquals(body, parent)) continue; // Surface falloff reaches zero before occlusion.
            facing *= (float)LensOptics.VisibleDiskFraction(point - _camera.Position, 1800,
                body.AbsolutePosition(time) - _camera.Position, body.Radius);
        }
        if (facing <= 0) return;
        DrawGhosts(impactPixel, envelope * facing);
        if (_visual.ImpactGlare && _visual.ImpactGlareBrightness > 0)
        {
            float strength = envelope * facing * _visual.ImpactGlareBrightness;
            Vector2 display = ImGui.GetIO().DisplaySize;
            float radius = display.Y * .55f;
            DrawHalo(impactPixel, radius, new(1, .9f, .65f), strength * .024f);
            DrawHalo(impactPixel, radius * .22f, new(1, 1, .98f), strength * .10f);
            var draw = ImGui.GetBackgroundDrawList();
            // A bounded stack of soft horizontal streaks; optical glare crosses
            // foreground silhouettes, while its source is visibility-tested above.
            for (int layer = 12; layer >= 1; layer--)
            {
                float height = 1 + layer * .7f;
                float width = display.X * .38f;
                uint bright = ImGui.ColorConvertFloat4ToU32(new Vector4(1, .96f, .82f, Math.Min(.2f, strength * .025f)));
                uint clear = bright & 0x00ffffff;
                draw.AddRectFilledMultiColor(impactPixel - new Vector2(width, height), impactPixel + new Vector2(0, height), clear, bright, bright, clear);
                draw.AddRectFilledMultiColor(impactPixel - new Vector2(0, height), impactPixel + new Vector2(width, height), bright, clear, clear, bright);
            }
        }
    }

    private bool ProjectLight(Vec3d world, out Vector2 pixel, out float facing)
    {
        pixel = default; facing = 0;
        if (!_renderer!.TryProjectToScreen(world, out var projected)) return false;
        pixel = _ui!.FramebufferToOverlay(projected);
        Vector2 display = ImGui.GetIO().DisplaySize;
        Vector2 edge = new(Math.Abs(pixel.X - display.X * .5f) / (display.X * .5f),
            Math.Abs(pixel.Y - display.Y * .5f) / (display.Y * .5f));
        facing = (float)LensOptics.ViewFalloff(edge.X, edge.Y);
        return facing > 0;
    }

    private static void DrawHalo(Vector2 centre, float radius, Vector3 color, float opacity)
    {
        if (opacity <= 0) return;
        var draw = ImGui.GetBackgroundDrawList();
        // Interpolated vertex alpha avoids visible concentric bands and keeps
        // cost bounded (16 rings x 48 segments, no texture or post-process pass).
        Vector2 uv = ImGui.GetIO().Fonts.TexUvWhitePixel;
        const int rings = 16, segments = 48;
        for (int ring = 0; ring < rings; ring++)
        {
            float inner = ring / (float)rings, outer = (ring + 1f) / rings;
            uint innerColor = Color(inner), outerColor = Color(outer);
            for (int segment = 0; segment < segments; segment++)
            {
                float a = segment * (MathF.Tau / segments), b = (segment + 1) * (MathF.Tau / segments);
                Vector2 first = new(MathF.Cos(a) * radius, MathF.Sin(a) * radius);
                Vector2 second = new(MathF.Cos(b) * radius, MathF.Sin(b) * radius);
                draw.PrimReserve(6, 4);
                uint index = draw._VtxCurrentIdx;
                draw.PrimWriteIdx((ushort)index); draw.PrimWriteIdx((ushort)(index + 1)); draw.PrimWriteIdx((ushort)(index + 2));
                draw.PrimWriteIdx((ushort)index); draw.PrimWriteIdx((ushort)(index + 2)); draw.PrimWriteIdx((ushort)(index + 3));
                draw.PrimWriteVtx(centre + first * inner, uv, innerColor);
                draw.PrimWriteVtx(centre + first * outer, uv, outerColor);
                draw.PrimWriteVtx(centre + second * outer, uv, outerColor);
                draw.PrimWriteVtx(centre + second * inner, uv, innerColor);
            }
        }
        uint Color(float distance) => ImGui.ColorConvertFloat4ToU32(new Vector4(color,
            1 - MathF.Exp(-opacity * 32 * (1 - distance) * (1 - distance))));
    }

    private void DrawGhosts(Vector2 source, float visibility)
    {
        if (!_visual.LensFlare || _visual.FlareBrightness <= 0 || visibility <= 0) return;
        Vector2 centre = ImGui.GetIO().DisplaySize * .5f;
        for (int ghost = 0; ghost < 5; ghost++)
            DrawHalo(Vector2.Lerp(source, centre, .4f + ghost * .45f), 12 + ghost * 7,
                new(.5f + .1f * ghost, .65f, 1), visibility * _visual.FlareBrightness * .017f);
    }
}
