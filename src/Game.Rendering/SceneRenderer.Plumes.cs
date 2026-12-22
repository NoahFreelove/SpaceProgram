using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Engine.Core;
using Engine.Rendering;
using Silk.NET.OpenGL;

namespace Game.Rendering;

/// <summary>Propellant-dependent look of an exhaust plume. Colours are linear HDR radiance per nozzle radius of gas.</summary>
/// <param name="Core">Hot inner flame.</param>
/// <param name="Edge">Cooler mixing layer.</param>
public readonly record struct PlumeStyle(Vector3 Core, Vector3 Edge)
{
    /// <summary>Visible length at sea level in nozzle radii.</summary>
    public float Length { get; init; } = 22;
    /// <summary>Strength of the shock diamonds.</summary>
    public float Diamonds { get; init; } = 1;
    /// <summary>Opacity of the exhaust itself; soot and alumina hide what is behind them.</summary>
    public float Soot { get; init; } = .2f;
    /// <summary>Turbulent breakup of the outer edge.</summary>
    public float Turbulence { get; init; } = 1;
    /// <summary>0..1 overshoot just after ignition.</summary>
    public float Ignition { get; init; }
    /// <summary>Metres from the nozzle to a surface that deflects the flow; 0 when unobstructed.</summary>
    public float Floor { get; init; }

    /// <summary>Kerosene and oxygen: sooty orange.</summary>
    public static readonly PlumeStyle Kerolox = new(new(11f, 5.4f, 1.9f), new(2.3f, .62f, .10f)) { Length = 40, Diamonds = 1.25f, Soot = .26f };
    /// <summary>Hydrogen and oxygen: nearly transparent blue with sharp diamonds.</summary>
    public static readonly PlumeStyle Hydrolox = new(new(1.0f, 1.6f, 3.2f), new(.12f, .20f, .66f)) { Length = 24, Diamonds = 1.7f, Soot = .02f, Turbulence = .6f };
    /// <summary>Aluminised solid propellant: opaque yellow-white.</summary>
    public static readonly PlumeStyle Solid = new(new(17f, 11f, 5f), new(4.2f, 1.9f, .55f)) { Length = 46, Diamonds = .15f, Soot = .85f, Turbulence = 1.5f };
    /// <summary>Cold or monopropellant thrusters.</summary>
    public static readonly PlumeStyle ColdGas = new(new(.55f, .62f, .72f), new(.2f, .24f, .3f)) { Length = 14, Diamonds = .2f, Soot = .1f, Turbulence = .5f };
}

// Exhaust, re-entry plasma and vapour cones: one raymarched volume per instance,
// all in a single instanced draw clipped against the copied scene depth.
public sealed partial class SceneRenderer
{
    public const int MaxPlumes = 96;

    [StructLayout(LayoutKind.Sequential)]
    private struct PlumeData { public Vector4 Center, Axis, Core, Edge, Shape, Extra; }

    private readonly List<(PlumeInstance Plume, PlumeStyle Style, int Mode, float Length)> _exhaust = [];
    private readonly PlumeData[] _plumeData = new PlumeData[MaxPlumes];
    private readonly float[] _plumeDepth = new float[MaxPlumes];
    private FxProgram? _plumeProgram;
    private uint _plumeVao, _plumeVbo;

    /// <summary>Exhaust with an explicit propellant look.</summary>
    public void DrawPlume(in PlumeInstance plume, in PlumeStyle style) => _exhaust.Add((plume, style, 0, 0));

    /// <summary>Shock-heated air around a blunt body.</summary>
    /// <param name="nose">World position of the windward end of the craft.</param>
    /// <param name="flow">Unit direction of the air relative to the craft.</param>
    /// <param name="radius">Radius of the windward face, metres.</param>
    /// <param name="length">Length of the craft along the flow, metres.</param>
    public void DrawPlasma(in Vec3d nose, in Vec3d flow, float radius, float length, float intensity, Vector3 core, Vector3 edge, int seed) =>
        _exhaust.Add((new(nose, flow, radius, intensity, 0, default, seed), new(core, edge), 1, length / radius));

    /// <summary>Transonic condensation: a skirt of cloud standing on the widest part of the craft.</summary>
    /// <param name="brightness">Sunlight reaching the cloud; it does not glow.</param>
    public void DrawVapourCone(in Vec3d centre, in Vec3d flow, float radius, float density, Vector3 brightness, int seed) =>
        _exhaust.Add((new(centre, flow, radius, density, 0, default, seed), new(brightness, brightness), 2, 4));

    private unsafe void InitPlumes()
    {
        _plumeProgram = new(_gl, PlumeVertex, PlumeFragment);
        _plumeVao = _gl.GenVertexArray(); _plumeVbo = _gl.GenBuffer();
        _gl.BindVertexArray(_plumeVao); _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _plumeVbo);
        _gl.BufferData(BufferTargetARB.ArrayBuffer, (nuint)(MaxPlumes * sizeof(PlumeData)), null, BufferUsageARB.StreamDraw);
        for (uint i = 0; i < 6; i++)
        {
            _gl.EnableVertexAttribArray(i); _gl.VertexAttribDivisor(i, 1);
            _gl.VertexAttribPointer(i, 4, VertexAttribPointerType.Float, false, (uint)sizeof(PlumeData), (void*)(i * 16));
        }
        _gl.BindVertexArray(0);
    }

    private void DisposePlumes() { _plumeProgram?.Dispose(); _gl.DeleteVertexArray(_plumeVao); _gl.DeleteBuffer(_plumeVbo); }

    private unsafe void RenderPlumes()
    {
        foreach (var plume in _plumes) _exhaust.Add((plume, PlumeStyle.Kerolox, 0, 0));
        if (_exhaust.Count == 0) return;
        int count = 0; float nearest = float.MaxValue; var camera = _view.Camera;
        Vector3 forward = CameraRelative.ToRenderDirection(camera.WorldOrientation.Rotate(-Vec3d.UnitZ));
        foreach (ref readonly var item in CollectionsMarshal.AsSpan(_exhaust))
        {
            var (p, s, mode, length) = item;
            if (count == MaxPlumes || p.Throttle <= 0 || p.NozzleRadius <= 0) continue;
            Vector3 centre = CameraRelative.ToRenderPosition(p.Position, camera.WorldPosition), axis = CameraRelative.ToRenderDirection(p.Direction);
            float open = p.Expansion * p.Expansion * (3 - 2 * p.Expansion);
            float reach = mode switch
            {
                0 => s.Length * (.3f + .7f * p.Throttle) * (1.5f + 2.6f * open),
                1 => length * 1.5f + 11,
                _ => length,
            };
            // Bounding radius of the density function in the shader, in nozzle radii.
            float radius = mode switch { 0 => 1.6f + 4.2f * open + reach * (.075f + .50f * open), 1 => 2.4f + reach * .30f, _ => 5.0f };
            if (mode == 0 && s.Floor > 0) { reach = Math.Min(reach, s.Floor / p.NozzleRadius + .5f); radius += 5; }
            float depth = Vector3.Dot(centre + axis * (Math.Min(reach, 6) * .5f * p.NozzleRadius), forward);
            if (Vector3.Dot(centre, forward) < -(reach + radius) * p.NozzleRadius) continue;
            nearest = Math.Min(nearest, depth); _plumeDepth[count] = -depth;
            _plumeData[count++] = new()
            {
                Center = new(centre, p.NozzleRadius), Axis = new(axis, p.Throttle), Core = new(s.Core, p.Expansion), Edge = new(s.Edge, s.Soot),
                Shape = new(reach, radius, mode, (p.Seed & 1023) / 1024f), Extra = new(s.Length, s.Diamonds, s.Turbulence, mode == 1 ? length : s.Floor / p.NozzleRadius),
            };
            _plumeData[count - 1].Center.W = p.NozzleRadius; _plumeData[count - 1].Shape.Z = mode + Math.Clamp(s.Ignition, 0, .99f);
        }
        _exhaust.Clear();
        if (count == 0) return;
        Array.Sort(_plumeDepth, _plumeData, 0, count);
        BeginFx(); DrawSpritesBehind(nearest);
        _gl.BindBuffer(BufferTargetARB.ArrayBuffer, _plumeVbo); _gl.InvalidateBufferData(_plumeVbo);
        fixed (PlumeData* data = _plumeData) _gl.BufferSubData(BufferTargetARB.ArrayBuffer, 0, (nuint)(count * sizeof(PlumeData)), data);
        var program = _plumeProgram!; program.Use(); BindFxInputs(program);
        // Back faces, no depth test: the march clips itself, so the camera may sit inside the plume.
        _gl.Enable(EnableCap.CullFace); _gl.CullFace(GLEnum.Front); _gl.Disable(EnableCap.DepthTest);
        _gl.BindVertexArray(_plumeVao); _gl.DrawArraysInstanced(PrimitiveType.Triangles, 0, 36, (uint)count); _gl.BindVertexArray(0);
        _gl.CullFace(GLEnum.Back); EndFx();
    }

    private const string PlumeVertex = """
        #version 460 core
        layout (location = 0) in vec4 aCenter;
        layout (location = 1) in vec4 aAxis;
        layout (location = 2) in vec4 aCore;
        layout (location = 3) in vec4 aEdge;
        layout (location = 4) in vec4 aShape;
        layout (location = 5) in vec4 aExtra;
        uniform mat4 uView, uProj;
        out vec3 vRay;
        flat out vec3 vOrigin;     // camera in plume space, nozzle radii
        flat out mat3 vBasis;
        flat out vec4 vCore, vEdge, vShape, vExtra;
        flat out float vRadius, vThrottle;
        const int faces[36] = int[36](0,2,1, 1,2,3, 4,5,6, 5,7,6, 0,1,4, 1,5,4, 2,6,3, 3,6,7, 0,4,2, 2,4,6, 1,3,5, 3,7,5);
        void main()
        {
            vec3 d = aAxis.xyz, t = normalize(cross(d, abs(d.y) < 0.9 ? vec3(0, 1, 0) : vec3(1, 0, 0))), b = cross(d, t);
            mat3 basis = mat3(t, b, d);
            int i = faces[gl_VertexID];
            float start = int(aShape.z) == 0 ? -1.2 : -2.5;
            vec3 corner = vec3((i & 1) != 0 ? aShape.y : -aShape.y, (i & 2) != 0 ? aShape.y : -aShape.y, (i & 4) != 0 ? aShape.x : start);
            vec3 world = aCenter.xyz + basis * corner * aCenter.w;
            vRay = world; vBasis = basis; vOrigin = transpose(basis) * (-aCenter.xyz) / aCenter.w;
            vCore = aCore; vEdge = aEdge; vShape = aShape; vExtra = aExtra; vRadius = aCenter.w; vThrottle = aAxis.w;
            gl_Position = uProj * uView * vec4(world, 1.0);
        }
        """;

    private const string PlumeFragment = FxCommon + "\n" + """
        in vec3 vRay;
        flat in vec3 vOrigin;
        flat in mat3 vBasis;
        flat in vec4 vCore, vEdge, vShape, vExtra;
        flat in float vRadius, vThrottle;
        out vec4 fragColor;
        float seed, ignition, open;

        // rgb emission and a extinction, both per nozzle radius travelled.
        vec4 exhaust(vec3 p)
        {
            float z = p.z, r = length(p.xy);
            float reach = vExtra.x * (0.3 + 0.7 * vThrottle);
            float inside = max(-z, 0.0);
            float down = max(z, 0.0);
            float bound = 1.0 - 0.35 * inside
                + mix(0.16, 4.2, open) * (1.0 - exp(-down / mix(3.2, 2.4, open))) + down * mix(0.05, 0.48, open);
            float splash = vExtra.w > 0.0 ? exp(-max(vExtra.w - z, 0.0) / 1.3) : 0.0;
            bound *= 1.0 + 2.2 * splash;
            float grow = smoothstep(0.0, 9.0, down);
            vec3 q = vec3(p.xy / bound * 0.23, z * mix(0.045, 0.02, open) - uTime * 1.25) + vec3(seed * 7.0, seed * 3.0, seed);
            float n1 = textureLod(uNoise, q, 0.0).a, n2 = textureLod(uNoise, q * vec3(3.0, 3.0, 2.0) + 0.21, 0.0).b;
            float churn = (n1 - 0.5) * 1.1 + (n2 - 0.5) * 0.7;
            float rr = r / bound + churn * vExtra.z * mix(0.10, 0.85, grow) * mix(1.0, 0.45, open);
            float body = 1.0 - smoothstep(0.45, 1.05, rr);
            if (body <= 0.0) return vec4(0.0);
            float fade = exp(-down / (reach * mix(0.42, 0.30, open))) * (1.0 - smoothstep(reach * 0.9, reach * 1.5 + reach * 2.4 * open, down));
            float thin = mix(1.0, 1.25 / pow(bound, 1.75), open);
            float core = exp(-rr * rr * mix(4.5, 6.5, open));
            float hot = core * fade * mix(1.0, 0.8 + 0.6 * n2, grow);
            // Fuel-rich gas leaves the bell dim and lights up as it mixes.
            float mixing = mix(0.45 + 0.55 * smoothstep(0.0, 2.8, down), 1.0, max(open, ignition));

            // Shock cells: a short train of crossing cones with a Mach disk at each waist. Turbulence
            // eats into it from outside, so each cell is fainter and more ragged than the last.
            float cell = 2.6 * (1.0 + 1.6 * open), sharp = (1.0 - open) * (1.0 - open) * vExtra.y * vThrottle, worn = down / cell;
            float phase = fract(worn + (n2 - 0.5) * 0.05 * worn), train = exp(-worn * 0.34) * (1.0 - smoothstep(4.5, 7.0, worn)) * smoothstep(0.02, 0.5, down);
            float s = (r + (n1 - 0.5) * 0.12 * worn) / (1.0 + 1.3 * open), cone = abs(phase * 2.0 - 1.0) * 0.74, blur = 0.14 + 0.05 * worn;
            float shock = exp(-pow((s - cone) / blur, 2.0)) * 0.42;
            float disk = exp(-pow((phase - 0.5) * 2.6 / 0.46, 2.0)) * exp(-s * s * 8.0) * 2.4;
            float diamond = (shock + disk) * train * sharp;
            // Between the disks the gas has expanded and cooled, which is what makes the disks stand out.
            float gap = clamp(train * sharp * 1.25, 0.0, 1.0) * exp(-s * s * 0.45) * (1.0 - exp(-pow((phase - 0.5) * 2.6 / 0.55, 2.0))), beads = 1.0 - 0.80 * gap;

            vec3 cool = vEdge.rgb, warm = vCore.rgb;
            vec3 glow = mix(mix(cool, warm, clamp(hot * 1.5, 0.0, 1.0)), cool * 1.1, min(gap * 1.1, 0.96));
            // Rarefied gas has little soot left to glow: shift towards a cold blue-white haze.
            glow = mix(glow, vec3(0.30, 0.42, 0.75) * (0.35 + 0.9 * core) + glow * 0.22, open * smoothstep(0.0, 6.0, down) * 0.75);
            float strength = body * fade * mixing * thin * beads * mix(0.35, 1.0, vThrottle);
            vec3 light = glow * strength * mix(0.55, 1.6, core) + (warm * 0.9 + vec3(0.8, 0.9, 1.3)) * diamond;
            light *= 1.0 + ignition * vec3(0.8, 1.3, 0.5) * exp(-down * 0.35);
            light += warm * splash * body * 0.35;
            float soot = vEdge.a * body * thin * mix(0.6, 1.0, grow) * fade * mix(0.4, 1.0, vThrottle) * (1.0 - 0.8 * open);
            // Inside the bell only the bright chamber end shows.
            return vec4(light * (z < 0.0 ? 0.9 : 1.0), soot);
        }

        vec4 plasma(vec3 p)
        {
            float length_ = vExtra.w, z = p.z + 0.32, r = length(p.xy), back = max(z, 0.0);
            // Bow shock: a paraboloid standing off the nose, bright where the air is stopped dead.
            float shell = sqrt(back * 1.5), ahead = z < 0.0 ? exp(z * 9.0) : 1.0;
            vec2 round_ = p.xy / max(r, 0.2);
            // Flames are long filaments: stretched along the flow and rushing down it.
            vec3 q = vec3(p.xy * 0.16, p.z * 0.028 - uTime * 1.7) + seed;
            float n = textureLod(uNoise, q, 0.0).a, m = textureLod(uNoise, vec3(round_ * 0.55 + p.xy * 0.10, p.z * 0.022 - uTime * 2.3) + seed, 0.0).b;
            float strand = smoothstep(0.38, 0.72, m * 0.65 + n * 0.45);
            float d = (r - shell) / (0.16 + 0.10 * back) + (n - 0.5) * 1.6 * smoothstep(0.0, 3.0, z);
            float skin = exp(-d * d) * ahead * exp(-back / (0.9 + length_ * 0.10));
            float cap = exp(-pow(z / 0.30, 2.0)) * exp(-r * r * 1.1);
            // Sheath torn off the shoulders, closing into a ragged wake behind the craft.
            float lane = 1.12 + 0.05 * back - 0.55 * smoothstep(length_, length_ + 7.0, z);
            float f = (r - lane) / (0.34 + 0.05 * back), sheath = exp(-f * f) * smoothstep(0.2, 1.4, z) * exp(-max(z - length_, 0.0) / 4.5) * mix(1.0, 0.35, clamp(back / (length_ + 1.0), 0.0, 1.0)) * strand * strand;
            float wake = smoothstep(length_ * 0.9, length_ + 1.5, z) * exp(-r * r / (0.55 + 0.06 * back)) * exp(-max(z - length_, 0.0) / 4.0) * strand;
            float hot = clamp(cap * 1.2 + skin * exp(-back * 0.8), 0.0, 1.0);
            vec3 light = mix(vEdge.rgb, vCore.rgb, hot) * (cap * 1.6 + skin * (0.5 + 0.9 * m)) + mix(vEdge.rgb, vCore.rgb, 0.10 * strand) * (sheath * 0.30 + wake * 0.42);
            float level = vThrottle * sqrt(vThrottle);
            return vec4(light * level, 0.10 * (cap + skin) * level);
        }

        vec4 vapour(vec3 p)
        {
            float z = p.z, r = length(p.xy);
            vec3 q = vec3(normalize(p.xy + 1e-4) * 0.28, z * 0.06 - uTime * 0.75) + seed;
            float n = textureLod(uNoise, q, 0.0).r;
            float skirt = 1.04 + 0.78 * max(z + 0.35, 0.0);
            float d = (r - skirt) / (0.17 + 0.20 * max(z + 0.35, 0.0));
            float a = exp(-d * d) * smoothstep(-0.5, -0.1, z) * exp(-max(z, 0.0) * 0.55) * smoothstep(3.4, 0.6, z) * smoothstep(0.05, 0.55, n + 0.25);
            float disk = exp(-pow((z + 0.28) / 0.16, 2.0)) * smoothstep(3.6, 1.2, r) * step(1.0, r) * 0.9;
            a = (a * 4.2 + disk) * vThrottle;
            return vec4(vCore.rgb * a * mix(0.8, 1.1, n), a);
        }

        void main()
        {
            seed = vShape.w; int mode = int(vShape.z); ignition = fract(vShape.z);
            open = vCore.a * vCore.a * (3.0 - 2.0 * vCore.a);
            vec3 dir = normalize(vRay), rd = transpose(vBasis) * dir, ro = vOrigin;
            // Slab along the axis, cylinder across it.
            float z0 = mode == 0 ? -1.2 : -2.5, near = 0.0, far = 1e9;
            float iz = 1.0 / (abs(rd.z) > 1e-6 ? rd.z : 1e-6), ta = (z0 - ro.z) * iz, tb = (vShape.x - ro.z) * iz;
            near = max(near, min(ta, tb)); far = min(far, max(ta, tb));
            float A = dot(rd.xy, rd.xy), B = dot(ro.xy, rd.xy), C = dot(ro.xy, ro.xy) - vShape.y * vShape.y;
            float D = B * B - A * C;
            if (A > 1e-9) { if (D <= 0.0) discard; D = sqrt(D); near = max(near, (-B - D) / A); far = min(far, (-B + D) / A); }
            // The plume fills a cone, not the cylinder: keep the samples where the gas is.
            if (mode == 0 && vExtra.w <= 0.0)
            {
                float k = 0.075 + 0.50 * open, a = 1.6 + 4.2 * open, w = a + k * ro.z;
                A = dot(rd.xy, rd.xy) - k * k * rd.z * rd.z; B = dot(ro.xy, rd.xy) - k * rd.z * w; C = dot(ro.xy, ro.xy) - w * w; D = B * B - A * C;
                if (A > 1e-4) { if (D <= 0.0) discard; D = sqrt(D); near = max(near, (-B - D) / A); far = min(far, (-B + D) / A); }
            }
            float cosine = -(mat3(uView) * dir).z;
            far = min(far, sceneDistance() / max(cosine, 1e-3) / vRadius);
            if (far <= near) discard;
            int steps = mode == 0 ? 36 : 40;
            float dt = (far - near) / float(steps);
            float jitter = fract(52.9829189 * fract(dot(gl_FragCoord.xy, vec2(0.06711056, 0.00583715))));
            vec3 sum = vec3(0.0); float through = 1.0;
            for (int i = 0; i < steps; i++)
            {
                vec3 p = ro + rd * (near + (float(i) + jitter) * dt);
                vec4 s = mode == 0 ? exhaust(p) : mode == 1 ? plasma(p) : vapour(p);
                float keep = exp(-s.a * dt);
                // Emission inside an absorbing step is attenuated by the step itself.
                sum += through * s.rgb * (s.a * dt > 1e-3 ? (1.0 - keep) / s.a : dt);
                through *= keep;
                if (through < 0.02) break;
            }
            float flicker = 1.0 + 0.09 * (textureLod(uNoise, vec3(uTime * 2.25, seed, 0.5), 0.0).a - 0.5) * 4.0;
            sum *= flicker;
            if (max(sum.r, max(sum.g, sum.b)) < 0.001 && through > 0.998) discard;
            fragColor = vec4(present(sum), 1.0 - through);
        }
        """;
}
