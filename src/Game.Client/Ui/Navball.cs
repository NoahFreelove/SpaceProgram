using System;
using System.Numerics;
using Engine.Core;
using Silk.NET.OpenGL;

namespace Game.Client.Ui;

/// <summary>Orientation of the attitude ball. The ball shows every direction as seen from the
/// cockpit: its centre is where the nose points, right is the craft's right (+X) and up is the
/// pilot's up (+Z), so pulling the nose up always moves the horizon down.</summary>
internal readonly record struct NavballFrame(Vec3d Right, Vec3d Up, Vec3d Nose, Vec3d East, Vec3d North, Vec3d Zenith)
{
    internal static NavballFrame From(in QuatD attitude, in Vec3d east, in Vec3d north, in Vec3d zenith) =>
        new(attitude.Rotate(Vec3d.UnitX), attitude.Rotate(Vec3d.UnitZ), attitude.Rotate(Vec3d.UnitY), east, north, zenith);

    /// <summary>Where a direction sits on a ball of radius 1: screen axes, Y down. Depth is 1 at the
    /// centre, 0 on the rim and negative on the far side.</summary>
    internal (Vector2 Offset, float Depth) Project(in Vec3d direction)
    {
        double length = direction.Length; if (length < 1e-12) return (default, -1);
        return (new((float)(Vec3d.Dot(direction, Right) / length), (float)(-Vec3d.Dot(direction, Up) / length)), (float)(Vec3d.Dot(direction, Nose) / length));
    }

    /// <summary>Unit direction at a heading and pitch in degrees.</summary>
    internal Vec3d Direction(double heading, double pitch)
    {
        double h = heading * Math.PI / 180, p = pitch * Math.PI / 180; return (North * Math.Cos(h) + East * Math.Sin(h)) * Math.Cos(p) + Zenith * Math.Sin(p);
    }

    /// <summary>Rotation of the horizon on screen, degrees; 0 with the wings level.</summary>
    internal double RollDegrees => Math.Atan2(-Vec3d.Dot(Zenith, Right), Vec3d.Dot(Zenith, Up)) * 180 / Math.PI;
}

/// <summary>Paints the ball: sky, ground, ladder and meridians computed per pixel, so every line
/// stays one crisp width at any size and attitude.</summary>
internal sealed class Navball : IUiMaterial
{
    private const string Vertex = """
        #version 460 core
        layout (location = 0) in vec2 aPos; layout (location = 1) in vec2 aUv; layout (location = 2) in vec4 aColor;
        uniform mat4 uProjection; out vec2 vUv; out vec4 vColor;
        void main() { vUv = aUv; vColor = aColor; gl_Position = uProjection * vec4(aPos, 0, 1); }
        """;
    private const string Fragment = """
        #version 460 core
        in vec2 vUv; in vec4 vColor; out vec4 oColor;
        uniform mat3 uBody;     // columns: right, up and nose in (east, north, zenith) axes
        const float PI = 3.14159265;
        float mark(float distance, vec2 slope, float width) { return 1 - smoothstep(width * .5 - .5, width * .5 + .5, abs(distance) / max(length(slope), 1e-6)); }
        void main()
        {
            vec2 p = vUv * 2 - 1; p.y = -p.y; float r = length(p), pixel = fwidth(p.x), edge = 1 - smoothstep(1 - pixel, 1, r);
            if (edge <= 0) discard;
            float z = sqrt(max(1e-4, 1 - r * r)); vec3 d = normalize(uBody * vec3(p, z)), dx = dFdx(d), dy = dFdy(d);
            float pitch = asin(clamp(d.z, -1, 1)); float cosine = max(1e-4, sqrt(1 - d.z * d.z)); vec2 pitchSlope = vec2(dx.z, dy.z) / cosine;
            float up = clamp(pitch / (PI / 2), -1, 1);
            vec3 sky = mix(vec3(.33, .56, .71), vec3(.045, .13, .27), pow(max(up, 0), .55)), ground = mix(vec3(.53, .345, .185), vec3(.12, .07, .045), pow(max(-up, 0), .5));
            vec3 color = mix(ground, sky, smoothstep(-.6, .6, d.z / max(length(vec2(dx.z, dy.z)), 1e-6)));

            float heading = atan(d.x, d.y), step45 = PI / 4, nearest = round(heading / step45) * step45;
            vec3 plane = vec3(cos(nearest), -sin(nearest), 0); float across = dot(d, plane); vec2 acrossSlope = vec2(dot(dx, plane), dot(dy, plane));
            bool cardinal = mod(round(heading / step45), 2) == 0; float polar = 1 - smoothstep(1.36, 1.45, abs(pitch));
            float ink = mark(across, acrossSlope, cardinal ? 1.4 : 1.0) * (cardinal ? .55 : .3) * polar;

            float deg10 = PI / 18, rung = round(pitch / deg10); float ladder = mark(pitch - rung * deg10, pitchSlope, 1.2);
            bool third = mod(rung, 3) == 0; float reach = third ? .16 : (mod(rung, 1) == 0 ? .085 : 0);
            if (rung != 0 && abs(rung) < 9) { ink = max(ink, ladder * (1 - smoothstep(reach, reach + .015, abs(across))) * (cardinal ? .95 : .6)); if (third) ink = max(ink, ladder * .28); }
            float deg5 = pitch / (PI / 36), five = round(deg5); if (mod(five, 2) != 0 && abs(five) < 15) ink = max(ink, mark(pitch - five * PI / 36, pitchSlope, 1.0) * (1 - smoothstep(.035, .045, abs(across))) * .6);
            float pole = PI / 2 - abs(pitch); ink = max(ink, mark(pole - .1, pitchSlope, 1.3) * .8);
            color = mix(color, vec3(.95, .97, 1), ink);
            color = mix(color, vec3(1), mark(d.z, vec2(dx.z, dy.z), 2.2) * .95);

            color *= mix(.38, 1.0, smoothstep(0.0, .75, z));                                       // roundness
            vec2 g = (p - vec2(-.28, .5)) / vec2(.62, .36); color += vec3(.10, .12, .14) * pow(max(0, 1 - dot(g, g)), 1.5);   // glass
            oColor = vec4(color, edge) * vColor;
        }
        """;
    private readonly GL _gl; private readonly uint _program; private readonly int _projection, _body; private readonly nint _id; private Matrix4x4 _axes;

    internal Navball(GL gl, UiHost host) { _gl = gl; _program = GlProgram.Create(gl, Vertex, Fragment); _projection = gl.GetUniformLocation(_program, "uProjection"); _body = gl.GetUniformLocation(_program, "uBody"); _id = host.Register(this); }

    public unsafe void Bind(GL gl, in Matrix4x4 projection)
    {
        gl.UseProgram(_program); var p = projection; gl.UniformMatrix4(_projection, 1, false, (float*)&p); var a = _axes;
        var columns = stackalloc float[9] { a.M11, a.M12, a.M13, a.M21, a.M22, a.M23, a.M31, a.M32, a.M33 }; gl.UniformMatrix3(_body, 1, false, columns);
    }

    /// <summary>Draws the ball with its painted figures. One ball per frame: the attitude is a uniform.</summary>
    internal void Draw(Canvas canvas, in NavballFrame frame, Vector2 center, float radius)
    {
        var f = frame; Vector3 Local(Vec3d v) => new((float)Vec3d.Dot(v, f.East), (float)Vec3d.Dot(v, f.North), (float)Vec3d.Dot(v, f.Zenith));
        Vector3 right = Local(frame.Right), up = Local(frame.Up), nose = Local(frame.Nose);
        _axes = new(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, nose.X, nose.Y, nose.Z, 0, 0, 0, 0, 1);
        canvas.Material(_id, center - new Vector2(radius), center + new Vector2(radius));
        for (int heading = 0; heading < 360; heading += 45)
        {
            bool cardinal = heading % 90 == 0;
            Paint(canvas, frame, center, radius, cardinal ? heading switch { 0 => "N", 90 => "E", 180 => "S", _ => "W" } : heading.ToString("000"), heading, 5.5, cardinal ? 1.35f : .95f, cardinal ? 1 : .85f);
            for (int pitch = -60; pitch <= 60; pitch += 30)
                if (pitch != 0) Paint(canvas, frame, center, radius, Math.Abs(pitch) == 30 ? "30" : "60", heading + (Math.Abs(pitch) == 30 ? 14 : 23), pitch, .95f, cardinal ? .9f : .6f);
        }
    }

    /// <summary>Figures lie on the sphere: every glyph corner is projected, so they turn and foreshorten with it.</summary>
    private static void Paint(Canvas canvas, in NavballFrame frame, Vector2 center, float radius, string text, double heading, double pitch, float size, float opacity)
    {
        Vec3d anchor = frame.Direction(heading, pitch); float depth = frame.Project(anchor).Depth; if (depth < .12f) return;
        double h = heading * Math.PI / 180; Vec3d along = frame.East * Math.Cos(h) - frame.North * Math.Sin(h), above = Vec3d.Cross(along, anchor);
        if (Vec3d.Dot(above, frame.Zenith) < 0) above = -above;
        var font = Fonts.Strong; float scale = size * 11 / font.Size; double unit = scale / radius; var f = frame; float x = -font.Width(text) / 2, middle = font.Baseline - font.CapHeight / 2; uint color = Theme.Color(new Vector4(1, 1, 1, opacity * Math.Clamp((depth - .12f) * 3, 0, 1)));
        Vector2 On(float gx, float gy) => center + f.Project(anchor + along * (gx * unit) + above * ((middle - gy) * unit)).Offset * radius;
        foreach (char c in text)
        {
            ref readonly var g = ref font[c]; if (g.Visible) canvas.Glyph(g, On(x + g.X0, g.Y0), On(x + g.X1, g.Y0), On(x + g.X1, g.Y1), On(x + g.X0, g.Y1), color); x += g.Advance;
        }
    }
    internal void Dispose() => _gl.DeleteProgram(_program);
}
