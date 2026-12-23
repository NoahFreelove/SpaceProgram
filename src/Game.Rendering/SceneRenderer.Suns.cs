using System;
using System.Numerics;
using Engine.Core;

namespace Game.Rendering;

// Which suns light what. A place is lit by the two that are brightest there; the rest are only seen.
public sealed partial class SceneRenderer
{
    /// <summary>One sun as it shines on one place.</summary>
    /// <param name="Index">Its number in the view, or -1 for none.</param>
    /// <param name="Way">Unit vector towards it.</param>
    /// <param name="Block">The same for the GPU; w = angular radius.</param>
    /// <param name="Tint">Its colour, white for our own Sun.</param>
    private readonly record struct Lamp(int Index, Vec3d Way, Vector4 Block, double Strength, Vector3 Tint) { internal Vector3 Light => Tint * (float)Strength; }
    private static readonly Lamp NoLamp = new(-1, Vec3d.UnitY, new(0, 1, 0, 0), 0, Vector3.One);
    /// <summary>A second sun this much weaker than the first is left out: it would cost as much as the first and show nothing, day or night.</summary>
    internal const double FaintestSun = 5e-6;

    private Lamp _sun1, _sun2;
    /// <summary>Whether the camera's surroundings lie under two suns.</summary>
    private bool Twin => _sun2.Index >= 0;
    /// <summary>The second shadow of a craft. On Low only the brighter sun casts one.</summary>
    private bool TwoShadows => Twin && _quality != RenderQuality.Low;
    /// <summary>The form of a program that suits what it is about to draw.</summary>
    private ShaderProgram For(ShaderProgram program, BodyFrame? body) => (body?.Twin ?? Twin) ? program.Twin : program;

    /// <summary>Decides which suns light the camera's surroundings. Everything that knows only one takes the brighter.</summary>
    private void ChooseSuns(in Vec3d eye)
    {
        (_sun1, _sun2) = LampsAt(eye, -1, -1, false); if (_view.Suns.Count > 1) { var s = _view.Suns[_sun1.Index]; _view = _view with { SunPosition = s.Position, SunRadius = s.Radius }; }
    }

    /// <summary>The two brightest suns at a place, or the given ones as they look from there.</summary>
    /// <remarks>Each shines by its own share, whichever comes first, so nothing jumps when the two change places.</remarks>
    private (Lamp First, Lamp Second) LampsAt(in Vec3d at, int first, int second, bool given)
    {
        var suns = _view.Suns;
        if (suns.Count == 0)
        {
            Vec3d to = _view.SunPosition - at; double distance = Math.Max(1, to.Length); to /= distance;
            return (new(0, to, new(CameraRelative.ToRenderDirection(to), (float)Math.Asin(Math.Min(1, _view.SunRadius / distance))), SunStrength(distance), Vector3.One), NoLamp);
        }
        int brightest = 0; for (int i = 1; i < suns.Count; i++) if (Flux(i, at) > Flux(brightest, at)) brightest = i;
        double most = Flux(brightest, at), whole = SunStrength(Math.Sqrt(1 / Math.Max(1e-40, most)));
        if (!given)
        {
            double one = -1, two = 0; first = second = -1;
            for (int i = 0; i < suns.Count; i++)
            {
                double share = Flux(i, at) / most, light = share < FaintestSun ? 0 : Math.Pow(share, LesserSun) * Uncovered(i, at);
                if (light > one) { (second, two) = (first, one); (first, one) = (i, light); } else if (light > two) (second, two) = (i, light);
            }
            if (two <= 0) second = -1;
        }
        return (Shining(first, at, most, whole), second < 0 ? NoLamp : Shining(second, at, most, whole));
    }
    /// <summary>Eyes and film level off, and so does the light of a second sun beside the first: a hundredth of the light still throws a shadow one can see.</summary>
    private const double LesserSun = .8;
    private double Flux(int sun, in Vec3d at) => _view.Suns[sun].Luminosity / Math.Max(1, (_view.Suns[sun].Position - at).LengthSquared);
    private Lamp Shining(int i, in Vec3d at, double most, double whole)
    {
        var sun = _view.Suns[i]; Vec3d to = sun.Position - at; double distance = Math.Max(1, to.Length); to /= distance;
        return new(i, to, new(CameraRelative.ToRenderDirection(to), (float)Math.Asin(Math.Min(1, sun.Radius / distance))), whole * Math.Pow(Flux(i, at) / most, LesserSun) * Math.Max(1e-4, Uncovered(i, at)), sun.Color);
    }
    /// <summary>Share of a sun's disc that no nearer sun covers. From a world all are far away, so one answer does for all of it.</summary>
    private double Uncovered(int sun, in Vec3d at)
    {
        Vec3d a = _view.Suns[sun].Position - at; double da = a.Length, left = 1;
        for (int i = 0; i < _view.Suns.Count; i++)
        {
            Vec3d b = _view.Suns[i].Position - at; double db = b.Length; if (i == sun || db >= da) continue;
            left *= Uncovered(Math.Asin(Math.Min(1, _view.Suns[sun].Radius / da)), Math.Asin(Math.Min(1, _view.Suns[i].Radius / db)), Math.Atan2(Vec3d.Cross(a, b).Length, Vec3d.Dot(a, b)));
        }
        return left;
    }
    /// <summary>Share of a disc of angular radius <paramref name="r"/> left free by one of <paramref name="cover"/> whose centre is <paramref name="apart"/> away.</summary>
    internal static double Uncovered(double r, double cover, double apart)
    {
        if (apart >= r + cover || r <= 0) return 1; if (apart <= Math.Abs(cover - r)) return cover >= r ? 0 : 1 - cover * cover / (r * r);
        double x = (apart * apart + r * r - cover * cover) / (2 * apart), y = apart - x, a = Math.Acos(Math.Clamp(x / r, -1, 1)), b = Math.Acos(Math.Clamp(y / cover, -1, 1));
        return 1 - (r * r * (a - Math.Sin(2 * a) / 2) + cover * cover * (b - Math.Sin(2 * b) / 2)) / (Math.PI * r * r);
    }
}
