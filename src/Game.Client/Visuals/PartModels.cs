using System;
using System.Collections.Generic;
using System.Numerics;
using Engine.Rendering;
using Game.Craft;

namespace Game.Client.Visuals;

internal sealed record PartModelSection(MeshData Mesh, Vector4 Color);

// Small, texture-free LOCAL-space models. +Y is the stack axis; ports are at
// y=0 and y=Height. Deployed gear extends beneath the bottom port.
// Placement/rotation remains double precision in the caller.
internal static class PartModels
{
    private static readonly Vector4 White = new(.82f, .86f, .89f, 1);
    private static readonly Vector4 Metal = new(.30f, .35f, .40f, 1);
    private static readonly Vector4 Dark = new(.07f, .09f, .12f, 1);
    private static readonly Vector4 Orange = new(.90f, .42f, .10f, 1);
    private static readonly Vector4 Glass = new(.08f, .37f, .58f, 1);

    internal static double Height(PartDefinition part)
    {
        return PartDimensions.Height(part);
    }

    internal static IReadOnlyList<PartModelSection> Create(PartDefinition part) => Create(part, deployed: true);

    internal static IReadOnlyList<PartModelSection> Create(PartDefinition part, bool deployed)
    {
        double h = Height(part), rb = PartRules.Diameter(part.Bottom) / 2,
            rt = PartRules.Diameter(part.Top) / 2, d = Math.Max(rb, rt) * 2;
        var result = new List<PartModelSection>();
        void Body(Vector4 color, params (double Y, double R)[] profile) =>
            result.Add(new(Lathe(profile), color));
        void Band(double y, double width, double radius, Vector4 color) =>
            Body(color, (y, 0), (y, radius), (y + width, radius), (y + width, 0));
        switch (part.Kind)
        {
            case PartKind.Command:
                Body(White, (0, 0), (0, rb), (.12*h, rb), (.75*h, .23*d), (h, .12*d), (h, 0));
                Band(0, .07*h, rb, Dark);
                Band(.08*h, .035*h, rb * 1.001, Orange);
                // Four conforming blue window panels on the tapered pressure shell.
                for (int i = 0; i < 4; i++)
                {
                    double y0 = .40*h, y1 = .65*h;
                    double Radius(double y) => rb + (y/h-.12)/.63 * (.23*d-rb) + .002*d;
                    result.Add(new(Lathe([(y0, Radius(y0)), (y1, Radius(y1))],
                        i*Math.PI/2-.22, .44, 4), Glass));
                }
                break;
            case PartKind.Tank:
                Body(White, (0, 0), (0, rb*.92), (.06*h, rb*.98), (.94*h, rt*.98), (h, rt*.92), (h, 0));
                Band(.045*h, .045*h, rb, Metal);
                Band(.91*h, .045*h, rt, Metal);
                Band(.48*h, .04*h, rb*.985, Orange);
                break;
            case PartKind.Engine:
                Band(.83*h, .17*h, rt, Metal);
                Body(Dark, (.57*h, 0), (.57*h, .23*d), (.83*h, .32*d), (.83*h, 0));
                if (part.Role == EngineRole.HeavyLift)
                {
                    // Four compact bells distinguish the booster from a vacuum nozzle.
                    for (int i = 0; i < 4; i++)
                    {
                        double a = Math.PI/4 + i*Math.PI/2;
                        result.Add(new(Lathe(Bell(.19*d, .66*h), offsetX: .235*d*Math.Cos(a),
                            offsetZ: .235*d*Math.Sin(a)), Metal));
                    }
                    Band(.78*h, .045*h, .40*d, Orange);
                }
                else
                {
                    double mouth = (part.Role == EngineRole.Vacuum ? .48 : .34)*d;
                    Body(part.Role == EngineRole.Vacuum ? new Vector4(.48f,.36f,.25f,1) : Metal,
                        Bell(mouth, .72*h));
                    Band(.77*h, .045*h, .32*d, Orange);
                }
                break;
            case PartKind.Decoupler:
                Body(Metal, (0, rb*.83), (0, rb), (h, rt), (h, rt*.83), (0, rb*.83));
                Body(Orange, (.27*h, rb*1.001), (.73*h, rb*1.001));
                break;
            case PartKind.RadialDecoupler:
                // A shallow side bracket, not an axial ring: two steel plates
                // joined by orange release rails, with exposed hex bolt heads.
                // X is radial depth. Geometry stays centered on the mount plane.
                result.Add(new(Box(-.08*d, -.06*d, 0, h, -.22*d, .22*d), Metal));
                result.Add(new(Box(.06*d, .08*d, 0, h, -.22*d, .22*d), Metal));
                result.Add(new(Box(-.06*d, .06*d, .08*h, .26*h, -.20*d, .20*d), Orange));
                result.Add(new(Box(-.06*d, .06*d, .74*h, .92*h, -.20*d, .20*d), Orange));
                foreach (int side in new[] { -1, 1 })
                    foreach (double y in new[] { .22*h, .78*h })
                        foreach (double z in new[] { -.16*d, .16*d })
                        {
                            var bolt = Lathe([(0,0), (0,.024*d), (.014*d,.024*d),
                                (.02*d,.018*d), (.02*d,0)], segments: 6);
                            // Proper rotation (determinant +1), so winding and
                            // face normals survive both opposing mount faces.
                            for (int i=0; i<bolt.VertexCount; i++)
                            {
                                var p=bolt.Positions[i]; var n=bolt.Normals[i];
                                bolt.Positions[i]=new Vector3((float)(side*(.08*d+p.Y)),
                                    (float)(y-side*p.X), (float)(z+p.Z));
                                bolt.Normals[i]=new Vector3(side*n.Y,-side*n.X,n.Z);
                            }
                            result.Add(new(bolt, Dark));
                        }
                break;
            case PartKind.Adapter:
                Body(White, (0, 0), (0, rb), (h, rt), (h, 0));
                // Rings follow the taper; offsets only avoid coincident faces.
                for (int i = 0; i < 2; i++)
                {
                    double y0 = i == 0 ? .02*h : .92*h, y1 = y0+.06*h;
                    Body(Metal, (y0, rb+(rt-rb)*y0/h+.0005*d), (y1, rb+(rt-rb)*y1/h+.0005*d));
                }
                break;
            case PartKind.LandingGear:
                Body(White, (0,rt*.84), (0,rt*.92), (h,rt*.92), (h,rt*.84), (0,rt*.84));
                Body(Orange, (.82*h,rt*.925), (.92*h,rt*.925));
                for (int i = 0; i < 4; i++)
                {
                    double a = i*Math.PI/2;
                    Vector3 P(double radius, double y) => new(
                        (float)(radius*Math.Cos(a)), (float)y, (float)(radius*Math.Sin(a)));
                    double footY = deployed ? -1.4*d : .04*h;
                    double footRadius = deployed ? .82*d : .445*d;
                    double padRadius = deployed ? .08*d : .045*d;
                    Vector3 top=P(.43*d,.72*h), ankle=P(footRadius,footY+.055*d);
                    result.Add(new(Rod(top,ankle,.025*d), Metal));
                    // A second diagonal brace makes the deployed leg visibly
                    // triangulated; it folds alongside the main strut when stowed.
                    result.Add(new(Rod(P(.40*d,.20*h),Vector3.Lerp(top,ankle,.60f),.015*d), Dark));
                    result.Add(new(Lathe([(footY,0), (footY,padRadius),
                        (footY+.035*d,padRadius), (footY+.055*d,padRadius*.6), (footY+.055*d,0)],
                        segments: 12, offsetX:footRadius*Math.Cos(a), offsetZ:footRadius*Math.Sin(a)), Metal));
                }
                break;
        }
        return result.AsReadOnly();
    }

    // Hollow bell: outer lip -> throat -> inner throat -> inner lip. No disk
    // seals the exhaust opening; the wall itself has a real visible thickness.
    private static (double Y, double R)[] Bell(double radius, double height) =>
        [(0,radius), (.20*height,.78*radius), (.62*height,.36*radius),
         (height,.27*radius), (height,.21*radius), (.62*height,.30*radius),
         (.20*height,.72*radius), (0,.94*radius), (0,radius)];

    private static MeshData Box(double x0, double x1, double y0, double y1, double z0, double z1)
    {
        var mesh = MeshGenerators.Cube();
        for (int i=0; i<mesh.VertexCount; i++)
        {
            var p=mesh.Positions[i];
            mesh.Positions[i]=new Vector3((float)((x0+x1)/2+p.X*(x1-x0)),
                (float)((y0+y1)/2+p.Y*(y1-y0)), (float)((z0+z1)/2+p.Z*(z1-z0)));
        }
        return mesh;
    }

    private static MeshData Rod(Vector3 start, Vector3 end, double radius)
    {
        Vector3 axis=Vector3.Normalize(end-start);
        Vector3 across=Vector3.Normalize(Vector3.Cross(axis, Math.Abs(axis.Z)<.9f ? Vector3.UnitZ : Vector3.UnitX));
        Vector3 third=Vector3.Cross(across,axis);
        double length=Vector3.Distance(start,end);
        var mesh=Lathe([(0,0),(0,radius),(length,radius),(length,0)],segments:8);
        for (int i=0;i<mesh.VertexCount;i++)
        {
            var p=mesh.Positions[i]; var n=mesh.Normals[i];
            mesh.Positions[i]=start+across*p.X+axis*p.Y+third*p.Z;
            mesh.Normals[i]=across*n.X+axis*n.Y+third*n.Z;
        }
        return mesh;
    }

    private static MeshData Lathe((double Y, double R)[] profile, double start = 0,
        double sweep = Math.PI*2, int segments = 32, double offsetX = 0, double offsetZ = 0)
    {
        var mesh = new Builder();
        Vector3 P((double Y,double R) p, double angle) => new(
            (float)(offsetX+p.R*Math.Cos(angle)), (float)p.Y, (float)(offsetZ+p.R*Math.Sin(angle)));
        for (int row=0; row<profile.Length-1; row++)
            for (int j=0; j<segments; j++)
            {
                double a=start+sweep*j/segments, b=start+sweep*(j+1)/segments;
                mesh.Quad(P(profile[row],a), P(profile[row+1],a), P(profile[row+1],b), P(profile[row],b));
            }
        return mesh.Build();
    }

    // Flat normals preserve small machined facets and avoid normal seam issues.
    private sealed class Builder
    {
        private readonly List<Vector3> _positions = [], _normals = [];
        private readonly List<Vector2> _uvs = [];
        private readonly List<uint> _indices = [];
        internal void Triangle(Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 cross = Vector3.Cross(b-a,c-a);
            if (cross.LengthSquared() < 1e-18f) return; // Pole fans have one empty half-quad.
            Vector3 normal = Vector3.Normalize(cross);
            uint first = (uint)_positions.Count;
            _positions.AddRange([a,b,c]); _normals.AddRange([normal,normal,normal]);
            _uvs.AddRange([Vector2.Zero,Vector2.UnitY,Vector2.One]);
            _indices.AddRange([first,first+1,first+2]);
        }
        internal void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d)
        { Triangle(a,b,c); Triangle(a,c,d); }
        internal MeshData Build() => new(_positions.ToArray(),_normals.ToArray(),_uvs.ToArray(),_indices.ToArray());
    }
}
