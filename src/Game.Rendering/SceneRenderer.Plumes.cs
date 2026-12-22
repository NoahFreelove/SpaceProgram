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
    public static readonly PlumeStyle Kerolox = new(new(5.2f, 2.35f, .72f), new(1.5f, .36f, .05f)) { Length = 25, Diamonds = .9f, Soot = .34f };
    /// <summary>Hydrogen and oxygen: nearly transparent blue with sharp diamonds.</summary>
    public static readonly PlumeStyle Hydrolox = new(new(.62f, .95f, 1.9f), new(.10f, .16f, .52f)) { Length = 17, Diamonds = 1.7f, Soot = .02f, Turbulence = .6f };
    /// <summary>Aluminised solid propellant: opaque yellow-white.</summary>
    public static readonly PlumeStyle Solid = new(new(9f, 5.6f, 2.3f), new(3.0f, 1.25f, .32f)) { Length = 38, Diamonds = .15f, Soot = .85f, Turbulence = 1.5f };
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
                0 => s.Length * (.3f + .7f * p.Throttle) * (1.5f + 2.2f * open),
                1 => length * 1.4f + 9,
                _ => length,
            };
            // Bounding radius of the density function in the shader, in nozzle radii.
            float radius = mode switch { 0 => 1.6f + 3.6f * open + reach * (.075f + .38f * open), 1 => 2.2f + reach * .32f, _ => 3.4f };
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
                + mix(0.16, 3.6, open) * (1.0 - exp(-down / mix(3.2, 2.4, open))) + down * mix(0.05, 0.36, open);
            float splash = vExtra.w > 0.0 ? exp(-max(vExtra.w - z, 0.0) / 1.3) : 0.0;
            bound *= 1.0 + 2.2 * splash;
            float grow = smoothstep(0.0, 9.0, down);
            vec3 q = vec3(p.xy / bound * 0.23, z * mix(0.045, 0.02, open) - uTime * 1.25) + vec3(seed * 7.0, seed * 3.0, seed);
            float n1 = textureLod(uNoise, q, 0.0).a, n2 = textureLod(uNoise, q * vec3(3.0, 3.0, 2.0) + 0.21, 0.0).b;
            float churn = (n1 - 0.5) * 1.1 + (n2 - 0.5) * 0.7;
            float rr = r / bound + churn * vExtra.z * mix(0.10, 0.85, grow) * mix(1.0, 0.45, open);
            float body = 1.0 - smoothstep(0.45, 1.05, rr);
            if (body <= 0.0) return vec4(0.0);
            float fade = exp(-down / (reach * mix(0.42, 0.30, open))) * (1.0 - smoothstep(reach * 1.1, reach * 1.5 + reach * 2.0 * open, down));
            float thin = mix(1.0, 1.0 / (bound * bound), open);
            float core = exp(-rr * rr * mix(4.5, 6.5, open));
            float hot = core * fade * mix(1.0, 0.8 + 0.6 * n2, grow);
            // Fuel-rich gas leaves the bell dim and lights up as it mixes.
            float mixing = mix(0.45 + 0.55 * smoothstep(0.0, 2.8, down), 1.0, max(open, ignition));

            // Shock cells: a train of crossing cones with a Mach disk at each waist.
            float cell = 2.5, sharp = (1.0 - open) * (1.0 - open) * vExtra.y * vThrottle;
            float phase = fract(down / cell), train = exp(-down / (cell * 3.2)) * smoothstep(0.02, 0.5, down);
            float cone = abs(phase * 2.0 - 1.0) * 0.72;
            float shock = exp(-pow((r - cone) / 0.13, 2.0)) * 0.55;
            float disk = exp(-pow((phase - 0.5) * cell / 0.42, 2.0)) * exp(-r * r * 9.0) * 1.9;
            float diamond = (shock + disk) * train * sharp;

            vec3 cool = vEdge.rgb, warm = vCore.rgb;
            vec3 glow = mix(cool, warm, clamp(hot * 1.5, 0.0, 1.0));
            // Rarefied gas has little soot left to glow: shift towards a cold blue-white haze.
            glow = mix(glow, vec3(0.30, 0.42, 0.75) * (0.35 + 0.9 * core) + glow * 0.22, open * smoothstep(0.0, 6.0, down) * 0.75);
            float strength = body * fade * mixing * thin * mix(0.35, 1.0, vThrottle);
            vec3 light = glow * strength * mix(0.55, 1.6, core) + (warm + vec3(0.6, 0.6, 0.9)) * diamond;
            light *= 1.0 + ignition * vec3(0.8, 1.3, 0.5) * exp(-down * 0.35);
            light += warm * splash * body * 0.35;
            float soot = vEdge.a * body * thin * mix(0.6, 1.0, grow) * fade * mix(0.4, 1.0, vThrottle) * (1.0 - 0.8 * open);
            // Inside the bell only the bright chamber end shows.
            return vec4(light * (z < 0.0 ? 0.9 : 1.0), soot);
        }

        vec4 plasma(vec3 p)
        {
            float length_ = vExtra.w, z = p.z + 0.32, r = length(p.xy);
            // Bow shock: a paraboloid standing off the nose that opens to the Mach angle.
            float shell = z > 0.0 ? sqrt(z * 1.9) * (1.0 + 0.02 * z) : 0.0;
            float ahead = z < 0.0 ? exp(z * 9.0) : 1.0;
            vec3 q = vec3(p.xy * 0.13, p.z * 0.045 - uTime * 1.5) + seed;
            float n = textureLod(uNoise, q, 0.0).a, m = textureLod(uNoise, q * 3.0, 0.0).b;
            float width = 0.17 + 0.055 * max(z, 0.0);
            float d = (r - shell) / width + (n - 0.5) * 1.4 * smoothstep(0.0, 4.0, z);
            float skin = exp(-d * d) * ahead * exp(-max(z, 0.0) / (1.6 + length_ * 0.55));
            float cap = exp(-pow(z / 0.30, 2.0)) * exp(-r * r * 1.1);
            float tail = z > 0.0 ? smoothstep(length_ * 0.6, length_ + 1.0, z) * exp(-r * r / (0.5 + 0.14 * z)) * exp(-(z - length_) / 5.0) * smoothstep(0.30, 0.75, m) : 0.0;
            vec3 light = mix(vEdge.rgb, vCore.rgb, clamp(cap + skin * exp(-max(z, 0.0) * 0.7), 0.0, 1.0)) * (cap * 1.5 + skin * (0.55 + 0.9 * m)) + vEdge.rgb * tail * 0.55;
            return vec4(light * vThrottle, 0.12 * (cap + skin) * vThrottle);
        }

        vec4 vapour(vec3 p)
        {
            float z = p.z, r = length(p.xy);
            vec3 q = vec3(normalize(p.xy + 1e-4) * 0.28, z * 0.06 - uTime * 0.75) + seed;
            float n = textureLod(uNoise, q, 0.0).r;
            float skirt = 1.02 + 0.62 * max(z + 0.35, 0.0);
            float d = (r - skirt) / (0.16 + 0.16 * max(z + 0.35, 0.0));
            float a = exp(-d * d) * smoothstep(-0.5, -0.1, z) * exp(-max(z, 0.0) * 0.95) * smoothstep(0.12, 0.6, n + 0.22);
            float disk = exp(-pow((z + 0.28) / 0.16, 2.0)) * smoothstep(3.1, 1.2, r) * step(1.0, r) * 0.5;
            a = (a * 2.6 + disk) * vThrottle;
            return vec4(vCore.rgb * a * mix(0.55, 1.0, n), a);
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
            float cosine = -(mat3(uView) * dir).z;
            far = min(far, sceneDistance() / max(cosine, 1e-3) / vRadius);
            if (far <= near) discard;
            int steps = mode == 0 ? 30 : 26;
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
