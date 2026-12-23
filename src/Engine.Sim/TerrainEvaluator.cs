using System;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.Intrinsics;
using Engine.Core;

namespace Engine.Sim;

/// <summary>A <see cref="TerrainShape"/> compiled for evaluation. Immutable, so any thread may use it.</summary>
/// <remarks>The function is pure and uses only +, -, *, /, sqrt and floor (PRECISION.md §70).</remarks>
internal sealed class TerrainEvaluator
{
    private readonly record struct Site(Vec3d Direction, double CosineOuter, double Radius, double Blend, double Height);
    private readonly record struct Form(LandformKind Kind, Vec3d Centre, double Radius, double RadiusSquared, double Height);
    /// <summary>Four octaves: noise, their weights, and the largest scale among them.</summary>
    private readonly record struct Octaves(NoiseBatch Noise, Vector256<double> Weights, double LargestScale);

    internal TerrainShape Shape { get; }
    internal int Seed { get; }
    internal double Amplitude { get; }

    private const double MountainErosion = 14;
    private readonly double _radius, _warp, _coastalLow, _coastalRange;
    private readonly bool _submerges;
    private readonly NoiseBatch _warpNoise, _masks, _canyonNoise, _crackNoise, _duneNoise;
    private readonly Octaves[] _continents = [], _ridges = [], _hills = [];
    private readonly double[] _curveX = [], _curveY = [], _curveSlope = [];
    private readonly Form[] _forms = [];
    private readonly Site[] _sites = [];
    private readonly CraterOctave[] _craters = [];
    private readonly int _oldCraters;
    private readonly double _duneLow, _duneHigh, _duneThreshold, _capSine, _capBlend, _beltWidth, _canyonThreshold, _crackThreshold;
    private readonly Vector256<double> _crackWidths;

    internal TerrainEvaluator(TerrainShape shape, int seed, double amplitude)
    {
        Shape = shape; Seed = seed; Amplitude = amplitude; _radius = shape.ReferenceRadius;
        double far = _radius * 8;   // an unused lane: one lattice cell covers the body
        int Salt(int n) => unchecked(seed * 31 + n * 0x5BD1E995);
        double warpScale = shape.Warp?.ScaleMeters ?? far; _warp = shape.Warp?.AmountMeters ?? 0;
        _warpNoise = new([warpScale, warpScale, warpScale, _radius * .11], Salt(1));

        if (shape.Continents is { } c)
        {
            _continents = Fractal(c.ScaleMeters, c.Octaves, c.Gain, 1, Salt(2), normalize: true);
            (_curveX, _curveY, _curveSlope) = MonotoneCurve(c.Profile);
            if (c.SeaLevelMeters is { } sea)
            {
                _submerges = true; double span = c.Profile.Max(p => p[1]) - sea;
                _coastalLow = sea - .05 * span; _coastalRange = .17 * span;
            }
        }
        double belt = shape.Mountains?.BeltScaleMeters ?? far;
        _beltWidth = .08 + .7 * (shape.Mountains?.Coverage ?? 0);
        _masks = new([belt, belt * 2.3, (shape.Hills?.ScaleMeters ?? far) * 7, (shape.Canyons?.ScaleMeters ?? shape.Cracks?.ScaleMeters ?? far) * 2.1], Salt(3));
        if (shape.Mountains is { } m) _ridges = Fractal(m.ScaleMeters, Count(m.ScaleMeters, m.SmallestMeters), .5, m.HeightMeters * .8, Salt(4));
        if (shape.Hills is { } h) _hills = Fractal(h.ScaleMeters, Count(h.ScaleMeters, h.SmallestMeters), h.Gain, h.HeightMeters, Salt(5));
        if (shape.Canyons is { } y) { _canyonNoise = new([y.ScaleMeters, y.ScaleMeters * .37, far, far], Salt(6)); _canyonThreshold = Quantile(1 - y.Coverage); }
        if (shape.Cracks is { } x)
        {
            _crackNoise = new([x.ScaleMeters, x.ScaleMeters * .61, x.ScaleMeters * .31, x.ScaleMeters * .13], Salt(7));
            _crackWidths = Vector256.Create(1, .62, .36, .17) * x.WidthMeters; _crackThreshold = Quantile(1 - x.Coverage);
        }
        if (shape.Dunes is { } d)
        {
            _duneNoise = new([d.SpacingMeters, d.SpacingMeters / 2.7, d.SpacingMeters / 11, d.RegionMeters], Salt(8));
            _duneLow = Stable(Math.Sin(d.MinLatitude * Math.PI / 180)); _duneHigh = Stable(Math.Sin(d.MaxLatitude * Math.PI / 180)); _duneThreshold = Quantile(1 - d.Coverage);
        }
        if (shape.PolarCaps is { } i) { _capSine = Stable(Math.Sin(i.Latitude * Math.PI / 180)); _capBlend = .3 * (1 - _capSine) + .002; }
        if (shape.Craters is { } k)
        {
            int count = Count(k.LargestMeters, k.SmallestMeters), layers = k.Density > 1 ? 2 : 1;
            _craters = new CraterOctave[count * layers];
            for (int o = 0; o < count; o++)
                for (int l = 0; l < layers; l++)
                    _craters[o * layers + l] = new(_radius, k.LargestMeters / (1L << o), k.Density / layers, k.DepthRatio, k.ComplexMeters, Salt(100 + o * 4 + l));
            _oldCraters = shape.Flood is { } f ? _craters.Count(z => z.RimMeters > f.BuriesCratersAbove) : 0;
        }
        _sites = (shape.Plateaus ?? []).Select(p =>
        {
            double outer = (p.RadiusMeters + p.BlendMeters) / _radius;
            return new Site(Unit(p.Direction), 1 - Math.Min(2, outer * outer / 2), p.RadiusMeters, p.BlendMeters, p.HeightMeters);
        }).ToArray();
        // Sampling is warped but authored positions are not: move each centre with the warp there.
        _forms = (shape.Landforms ?? []).Select(f => new Form(f.Kind, Warped(Rotate(Unit(f.Direction)) * _radius, out _), f.RadiusMeters, f.RadiusMeters * f.RadiusMeters, f.Height)).ToArray();
    }

    private static Vec3d Unit(double[] v) => new Vec3d(v[0], v[1], v[2]).Normalized();
    private static int Count(double largest, double smallest)
    {
        int n = 1;
        while (n < 24 && largest / (1L << n) >= smallest) n++;
        return n;
    }
    /// <summary>The noise value exceeded by the given share of the globe, for noise of standard deviation 0.36.</summary>
    private static double Quantile(double share)
    {
        double lo = -1.5, hi = 1.5;
        for (int i = 0; i < 40; i++)
        {
            double mid = (lo + hi) / 2, t = mid / .36;
            // Logistic approximation of the normal distribution; authoring only needs a few percent.
            if (1 / (1 + Math.Exp(-1.702 * t)) < share) lo = mid; else hi = mid;
        }
        return Stable(lo);
    }
    /// <summary>Drops the last bits of a set-up constant that came from a library transcendental, so
    /// machines whose libraries round differently still build the same terrain.</summary>
    private static double Stable(double v) => Math.Round(v * 1099511627776.0) / 1099511627776.0;

    private static Octaves[] Fractal(double scale, int count, double gain, double height, int seed, bool normalize = false)
    {
        double total = 0, w = 1;
        for (int i = 0; i < count; i++, w *= gain) total += w * w;
        double unit = normalize ? height / Math.Sqrt(total) : height;
        var result = new Octaves[(count + 3) / 4]; double size = scale, amount = unit;
        for (int b = 0; b < result.Length; b++)
        {
            var scales = new double[4]; var weights = new double[4];
            for (int l = 0; l < 4; l++)
            {
                scales[l] = size; weights[l] = b * 4 + l < count ? amount : 0;
                // 2.03 rather than 2 keeps successive lattices from drifting back into step.
                if (b * 4 + l < count - 1) { size /= 2.03; amount *= gain; }
            }
            result[b] = new(new(scales, unchecked(seed + b * 7919)), Vector256.Create(weights), scales[0]);
        }
        return result;
    }

    /// <summary>Fritsch-Carlson tangents: smooth through the points, never overshooting between them.</summary>
    private static (double[] X, double[] Y, double[] Slope) MonotoneCurve(double[][] points)
    {
        int n = points.Length; var x = points.Select(p => p[0]).ToArray(); var y = points.Select(p => p[1]).ToArray();
        var d = new double[n - 1]; var m = new double[n];
        for (int i = 0; i < n - 1; i++) d[i] = (y[i + 1] - y[i]) / (x[i + 1] - x[i]);
        m[0] = d[0]; m[n - 1] = d[n - 2];
        for (int i = 1; i < n - 1; i++) m[i] = d[i - 1] * d[i] <= 0 ? 0 : 2 * d[i - 1] * d[i] / (d[i - 1] + d[i]);
        return (x, y, m);
    }
    private double Curve(double v)
    {
        var x = _curveX; int n = x.Length;
        if (v <= x[0]) return _curveY[0];
        if (v >= x[n - 1]) return _curveY[n - 1];
        int i = 0; while (v >= x[i + 1]) i++;
        double w = x[i + 1] - x[i], t = (v - x[i]) / w, s = 1 - t;
        return (1 + 2 * t) * s * s * _curveY[i] + t * s * s * w * _curveSlope[i] + t * t * (3 - 2 * t) * _curveY[i + 1] - t * t * s * w * _curveSlope[i + 1];
    }

    // A fixed rotation takes the equator and the prime meridian off the lattice planes, where
    // gradient noise is weakest.
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vec3d Rotate(in Vec3d v) => new(
        .36 * v.X + .48 * v.Y - .8 * v.Z, -.8 * v.X + .6 * v.Y, .48 * v.X + .64 * v.Y + .6 * v.Z);

    private Vec3d Warped(in Vec3d q, out double spare)
    {
        var v = _warpNoise.Evaluate(q); spare = v.GetElement(3);
        return new(q.X + _warp * v.GetElement(0), q.Y + _warp * v.GetElement(1), q.Z + _warp * v.GetElement(2));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static double Smooth(double t) => t <= 0 ? 0 : t >= 1 ? 1 : t * t * (3 - 2 * t);
    /// <summary>Fixed pairing order: a library horizontal sum could differ between machines.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static double Sum(Vector256<double> v) => v.GetElement(0) + v.GetElement(2) + (v.GetElement(1) + v.GetElement(3));

    /// <summary>Enforces the hard bound without flat tops: exact to 80% of the amplitude, then easing towards it.</summary>
    private double Limit(double h)
    {
        double knee = .8 * Amplitude, over = Math.Abs(h) - knee; if (over <= 0) return h;
        double room = Amplitude - knee, limited = knee + room * (over / (room + over)); return h < 0 ? -limited : limited;
    }

    /// <summary>Fractal sum in which every octave is damped by the slope built up so far: valley floors and
    /// summits keep their detail, hillsides are worn smooth.</summary>
    private static double Eroded(Octaves[] octaves, in Vec3d p, double smallest, double erosion)
    {
        double sx = 0, sy = 0, sz = 0, sum = 0;
        foreach (ref readonly var o in octaves.AsSpan())
        {
            if (o.LargestScale < smallest) break;
            var v = o.Noise.Evaluate(p, out var gx, out var gy, out var gz) * o.Weights; gx *= o.Weights; gy *= o.Weights; gz *= o.Weights;
            for (int i = 0; i < 4; i++)
            {
                sx += gx.GetElement(i); sy += gy.GetElement(i); sz += gz.GetElement(i);
                sum += v.GetElement(i) / (1 + erosion * (sx * sx + sy * sy + sz * sz));
            }
        }
        return sum;
    }

    /// <param name="n">Unit body-fixed direction.</param>
    /// <param name="smallest">Features smaller than this many metres may be left out; 0 for the real ground.</param>
    /// <param name="traits">False lets level sites return early.</param>
    internal TerrainTraits Evaluate(in Vec3d n, double smallest, bool traits)
    {
        double level = 0, flat = 0;
        foreach (ref readonly var site in _sites.AsSpan())
        {
            if (Vec3d.Dot(n, site.Direction) < site.CosineOuter) continue;
            double t = ((n - site.Direction).Length * _radius - site.Radius) / site.Blend;
            if (t >= 1) continue;
            double weight = t <= 0 ? 1 : 1 - t * t * t * (t * (6 * t - 15) + 10);
            if (weight <= flat) continue;
            flat = weight; level = site.Height;
            if (flat == 1 && !traits) return new(level, Plateau: 1);
        }

        Vec3d unit = Rotate(n), q = unit * _radius, p = Warped(q, out double spare);
        double h = 0, range = 0, crater = 0, volcano = 0, rise = 0, bias = 0;
        foreach (ref readonly var form in _forms.AsSpan())
        {
            double d2 = (p - form.Centre).LengthSquared;
            if (d2 >= form.RadiusSquared * 1.3) continue;
            double x = Math.Min(1, Math.Sqrt(d2) / form.Radius * (1 + .13 * spare)), bump = (1 - x * x) * (1 - x * x);
            switch (form.Kind)
            {
                case LandformKind.Bias: bias += form.Height * bump; break;
                case LandformKind.Rise: rise += form.Height * bump; break;
                case LandformKind.Range: range = Math.Max(range, form.Height * bump); break;
                case LandformKind.Basin:
                    // Flat floor, terraced wall, rim crest at 0.78 and a long apron.
                    rise += x < .78 ? form.Height * (-1 + 1.16 * (.35 * Smooth((x - .3) / .2) + .3 * Smooth((x - .48) / .14) + .35 * Smooth((x - .62) / .16))) : form.Height * .16 * (1 - Smooth((x - .78) / .22));
                    crater = Math.Max(crater, 1 - Smooth((x - .5) / .25)); break;
                case LandformKind.Volcano:
                    double cone = (1 - x) * (1 - x) * (1 + .6 * x), pit = 1 - Smooth((x - .045) / .03);
                    rise += form.Height * (cone - .16 * pit); volcano = Math.Max(volcano, Smooth(1.6 * (1 - x))); break;
            }
        }
        if (_continents.Length > 0)
        {
            double c = bias;
            foreach (ref readonly var o in _continents.AsSpan())
            {
                if (o.LargestScale < smallest) break;
                c += Sum(o.Noise.Evaluate(p) * o.Weights);
            }
            h = Curve(c);
        }
        h += rise;
        double land = _submerges ? Smooth((h - _coastalLow) / _coastalRange) : 1;

        var masks = _masks.Evaluate(p);
        double mountains = 0;
        if (_ridges.Length > 0 && land > 0)
        {
            double belt = Smooth(1.35 * (1 - Math.Abs(masks.GetElement(0)) / _beltWidth)) * Smooth((masks.GetElement(1) + .3) / .45);
            mountains = Math.Min(1, Math.Max(belt, range)) * land;
            if (mountains > 0)
            {
                double sum = Eroded(_ridges, p, smallest, MountainErosion);
                // Skewed so that valleys are broad and peaks are few.
                double lift = .5 + sum / Shape.Mountains!.HeightMeters; lift = Math.Max(0, lift); lift = lift * lift * (1.35 - .35 * lift);
                h += Shape.Mountains.HeightMeters * mountains * (.12 + .88 * lift);
            }
        }

        double canyon = 0;
        if (Shape.Canyons is { } gorge && land > 0)
        {
            double allowed = Smooth((masks.GetElement(3) - _canyonThreshold) / .12) * land;
            if (allowed > 0)
            {
                var v = _canyonNoise.Evaluate(p, out var gx, out var gy, out var gz);
                for (int i = 0; i < 2; i++)
                {
                    double slope = Math.Sqrt(gx.GetElement(i) * gx.GetElement(i) + gy.GetElement(i) * gy.GetElement(i) + gz.GetElement(i) * gz.GetElement(i));
                    double size = i == 0 ? 1 : .35, t = Math.Abs(v.GetElement(i)) / Math.Max(slope, .25 * _canyonNoise.InverseScale.GetElement(i)) / (.5 * gorge.WidthMeters * size);
                    if (t >= 1) continue;
                    double cut = .55 * (1 - Smooth((t - .22) / .3)) + .45 * (1 - Smooth((t - .68) / .32));
                    canyon = Math.Max(canyon, cut * size * allowed);
                }
                h -= gorge.DepthMeters * canyon;
            }
        }

        if (Shape.Terraces is { } steps)
        {
            double t = h / steps.StepMeters, floor = Math.Floor(t), f = t - floor;
            double stepped = steps.StepMeters * (floor + Smooth((f - .5) / steps.RiserFraction + .5));
            h += (stepped - h) * steps.Strength;
        }

        for (int i = 0; i < _oldCraters; i++) if (_craters[i].RimMeters * 4 >= smallest) h += _craters[i].Height(q, unit, ref crater);
        double flooded = 0;
        if (Shape.Flood is { } lava)
        {
            // Polynomial smooth maximum: exact outside the shore band, C1 across it.
            double over = lava.LevelMeters - h, k = lava.ShoreMeters;
            flooded = Smooth(.5 + over / (2 * k));
            if (over > -k) { double e = Math.Max(0, k - Math.Abs(over)); h = Math.Max(h, lava.LevelMeters) + e * e / (4 * k); }
        }

        double rugged = 0, cap = 0;
        if (Shape.PolarCaps is { } ice)
        {
            cap = Smooth((Math.Abs(n.Y) + .8 * _capBlend * spare - _capSine) / _capBlend);
            h += ice.ThicknessMeters * cap;
        }
        if (Shape.Hills is { } hills && land > 0)
        {
            rugged = Smooth((masks.GetElement(2) + .35) / .7);
            double relief = (hills.Plains + (1 - hills.Plains) * rugged) * (1 - .85 * flooded) * (1 - .6 * cap) * (1 - .5 * canyon) * land * (1 + mountains);
            h += relief * Eroded(_hills, p, smallest, hills.Erosion);
        }

        double dunes = 0;
        if (Shape.Dunes is { } sand)
        {
            double y = Math.Abs(n.Y); if (sand.Ragged > 0) y += sand.Ragged * (.32 * masks.GetElement(0) + .10 * spare); double band = Smooth((_duneHigh - y) / (.15 * _duneHigh)) * (_duneLow > 0 ? Smooth((y - _duneLow) / (.15 * _duneLow)) : 1);
            if (band > 0)
            {
                // Compressing the polar axis stretches the crests north-south, across the trade winds.
                var v = _duneNoise.Evaluate(new Vec3d(n.X, n.Y * .22, n.Z) * _radius);
                double region = v.GetElement(3);
                // The stretched noise has upright edges, and the latitudes cut it off above and below: a tablecloth. Ragged fields have the outline of a noise that is not stretched, and keep off high ground.
                if (sand.Ragged > 0) region += sand.Ragged * (_duneNoise.Evaluate(p).GetElement(3) - region - .30 * Smooth((h - 200) / 1600));
                dunes = band * Smooth((region - _duneThreshold) / .15) * land * (1 - mountains) * (1 - cap);
                if (dunes > 0)
                {
                    double a = 1 - Math.Min(1, 1.9 * Math.Abs(v.GetElement(0))), b = 1 - Math.Min(1, 1.9 * Math.Abs(v.GetElement(1)));
                    h += sand.HeightMeters * dunes * (.72 * a * a + .24 * b * b * a + .04 * v.GetElement(2));
                }
            }
        }

        double cracks = 0;
        if (Shape.Cracks is { } ridge && Smooth((masks.GetElement(3) - _crackThreshold) / .2) is > 0 and var broken)
        {
            // Squeezing one tilted axis draws the fractures out into long arcs instead of closed loops.
            double along = .6 * p.X + .8 * p.Z; Vec3d drawn = new(p.X - .42 * along, p.Y, p.Z - .56 * along);
            var v = Vector256.Abs(_crackNoise.Evaluate(drawn, out var gx, out var gy, out var gz));
            var slope = Vector256.Max(Vector256.Sqrt(gx * gx + gy * gy + gz * gz), _crackNoise.InverseScale * .3);
            var t = v / slope / _crackWidths;
            for (int i = 0; i < 4; i++)
            {
                double x = t.GetElement(i); if (x >= 1.5) continue;
                double size = broken * i switch { 0 => 1, 1 => .62, 2 => .36, _ => .17 };
                // A trough between twin ridges that fall away outside.
                double wall = x < .5 ? Smooth(x / .5) : 1 - Smooth(x - .5), cut = 1 - Smooth(x / .5);
                h += size * (ridge.RidgeMeters * wall - ridge.DepthMeters * cut);
                cracks = Math.Max(cracks, size * (1 - x / 1.5));
            }
        }

        if (_craters.Length > _oldCraters)
        {
            double young = 0, fade = (1 - (1 - Shape.Craters!.FloodedDensity) * flooded) * (1 - .8 * cap);
            for (int i = _oldCraters; i < _craters.Length; i++) if (_craters[i].RimMeters * 4 >= smallest) young += _craters[i].Height(q, unit, ref crater);
            h += young * fade;
        }

        h = Limit(h);
        if (flat > 0) h += (level - h) * flat;
        if (flat == 1) h = level;
        return new(h, mountains, rugged, flooded, crater, canyon, dunes, cracks, cap, volcano, flat);
    }

    /// <summary>One size class of craters: at most one centre per cell of a 3D lattice, kept when
    /// it lies close enough to the surface.</summary>
    /// <remarks>A crater reaches at most 0.38 cells sideways and its centre lies within 0.3 cells of the
    /// surface, so for bodies at least four cells across the eight cells around a point hold every
    /// crater that can touch it.</remarks>
    private sealed class CraterOctave
    {
        private const double Reach = .38, Shell = .3, Apron = 1.5;
        private readonly double _inverse, _surface, _curvature, _density, _depth, _peak, _floor, _ox, _oy, _oz;
        private readonly uint _seed;
        private readonly double _cell;
        private readonly bool _large;
        /// <summary>Largest rim radius of this class.</summary>
        internal double RimMeters { get; }

        internal CraterOctave(double bodyRadius, double rim, double density, double depthRatio, double complex, int seed)
        {
            RimMeters = rim; _cell = rim * Apron / Reach; _inverse = 1 / _cell; _surface = bodyRadius * _inverse; _curvature = .5 / _surface; _density = density;
            // Big craters collapse: shallower for their size, with flat floors and central peaks.
            double over = Math.Max(1, rim / complex);
            _depth = depthRatio * 2 * Stable(Math.Pow(over, -.45)); _floor = over > 1 ? .5 : 0; _peak = over > 1.4 ? .3 : 0; _large = rim * 40 > bodyRadius;
            ulong s = NoiseBatch.Mix(unchecked((ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 1));
            _seed = (uint)s; s = NoiseBatch.Mix(s); _ox = (s >> 44) / 4096.0; s = NoiseBatch.Mix(s); _oy = (s >> 44) / 4096.0; s = NoiseBatch.Mix(s); _oz = (s >> 44) / 4096.0;
        }

        /// <param name="q">Rotated position on the datum sphere, metres.</param>
        /// <param name="up">Its unit direction.</param>
        internal double Height(in Vec3d q, in Vec3d up, ref double bowl)
        {
            double x = q.X * _inverse + _ox, y = q.Y * _inverse + _oy, z = q.Z * _inverse + _oz;
            double cx = Math.Floor(x - .5), cy = Math.Floor(y - .5), cz = Math.Floor(z - .5), sum = 0;
            var ux = Vector256.Create(up.X); var uy = Vector256.Create(up.Y); var uz = Vector256.Create(up.Z);
            uint kx = 0x8DA6B343U, ky = 0xD8163841U, kz = 0xCB1AB31FU;
            uint hx = unchecked((uint)(int)(long)cx * kx), hy = unchecked((uint)(int)(long)cy * ky), hz = unchecked((uint)(int)(long)cz * kz);
            var cellX = Vector256.Create(cx - x, cx - x + 1, cx - x, cx - x + 1); var cellY = Vector256.Create(cy - y, cy - y, cy - y + 1, cy - y + 1);
            var tiles = Vector256.Create(hx, 0, unchecked(hx + kx), 0, hx, 0, unchecked(hx + kx), 0) ^ Vector256.Create(hy, 0, hy, 0, unchecked(hy + ky), 0, unchecked(hy + ky), 0);
            for (int layer = 0; layer < 2; layer++)
            {
                var hash = tiles ^ Vector256.Create((ulong)(unchecked(hz + (uint)layer * kz) ^ _seed)).AsUInt32();
                hash ^= hash >>> 15; hash *= Vector256.Create(0x2C1B3C6DU); hash ^= hash >>> 12;
                var dx = cellX + Unit(hash, 0); var dy = cellY + Unit(hash, 10); var dz = Vector256.Create(cz - z + layer) + Unit(hash, 20);
                var radial = dx * ux + dy * uy + dz * uz; var square = dx * dx + dy * dy + dz * dz;
                var side = square - radial * radial;
                // Second-order height of the centre above the sphere: a filter with a little slack.
                var rough = Vector256.Abs(radial + side * _curvature);
                uint near = (Vector256.LessThan(side, Vector256.Create(Reach * Reach)) & Vector256.LessThan(rough, Vector256.Create(Shell + .003))).ExtractMostSignificantBits();
                while (near != 0)
                {
                    int i = System.Numerics.BitOperations.TrailingZeroCount(near); near &= near - 1;
                    // Exact, so that every point agrees on whether this crater exists.
                    double scaled = 2 * _surface * radial.GetElement(i) + square.GetElement(i);
                    if (Math.Abs(scaled / (Math.Sqrt(_surface * _surface + scaled) + _surface)) >= Shell) continue;
                    ulong detail = NoiseBatch.Mix(hash.AsUInt64().GetElement(i) & 0xFFFFFFFF);
                    if ((detail & 0xFFFF) * (1.0 / 65536) >= _density) continue;
                    double rim = Reach / Apron * (.5 + .5 * ((detail >> 16 & 0xFFFF) * (1.0 / 65536)));
                    double t = Math.Sqrt(Math.Max(0, side.GetElement(i))) / rim;
                    if (t >= Apron) continue;
                    double age = (detail >> 32 & 0xFFFF) * (1.0 / 65536), fresh = .22 + .78 * age * age, depth = _depth * rim * _cell * fresh;
                    sum += depth * Profile(t, fresh);
                    if (_large && t < 1) bowl = Math.Max(bowl, 1 - t * t);
                }
            }
            return sum;
        }

        /// <summary>Height over depth at <paramref name="t"/> rim radii: bowl or flat floor, crest at 1, apron to 1.5.</summary>
        private double Profile(double t, double fresh)
        {
            const double crest = .22;
            if (t >= 1) { double a = (Apron - t) / (Apron - 1); return crest * a * a * (.6 + .4 * a); }
            double s = _floor > 0 ? Math.Max(0, (t - _floor) / (1 - _floor)) : t;
            // Worn craters have rounder rims: blend the sharp parabola towards a smoothstep.
            double wall = s * s, soft = s * s * (3 - 2 * s), lift = wall + (soft - wall) * (1 - fresh) * .6;
            double height = -1 + (1 + crest) * lift;
            if (_peak > 0 && t < .24) { double a = 1 - t / .24; height += _peak * a * a * (3 - 2 * a); }
            return height;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static Vector256<double> Unit(Vector256<uint> hash, int shift) =>
            (((hash >>> shift).AsUInt64() & Vector256.Create(0x3FFUL) | Vector256.Create(0x4330000000000000UL)).AsDouble() - Vector256.Create(4503599627370496.0)) * (1.0 / 1024);
    }
}
