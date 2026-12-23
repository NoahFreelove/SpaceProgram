using System;
using System.Numerics;
using Engine.Core;
using Engine.Sim;
using Game.Client.Flight;
using Game.Core.Flight;
using Game.Core.World;
using Game.Craft;
using Game.Rendering;

namespace Game.Client.Visuals;

// What happens to a sea that something falls into, blows on, or blows up in.
internal sealed partial class FlightEffects
{
    /// <summary>Foam that stays behind on the water, and the ring that ran out from it.</summary>
    /// <param name="Place">On the flat sea, turning with the body.</param>
    /// <param name="Ring">How steep its waves were at first; 0 for foam alone.</param>
    private record struct Stain(Vec3d Place, double Born, float Size, float Foam, float Stays, float Ring);
    /// <summary>Water that closes over what went in, and shoots up in the middle a moment later.</summary>
    private record struct Spout(Vec3d Place, double Due, float Size, float Speed);

    private const int MostStains = 12;
    private readonly Stain[] _stains = new Stain[MostStains]; private int _stainCount;
    private readonly Spout[] _spouts = new Spout[4]; private int _spoutCount;
    private (Vec3d Place, float Level, float Size, float Carry) _wash; private Vec3d _washLeft; private double _washSeen;

    internal int StainCount => _stainCount;
    private void ClearWater() { _stainCount = _spoutCount = 0; _wash = default; }

    /// <summary>The ground there was, as long as it is drawn: after another world has come down its sea is there until the fire comes.</summary>
    private StruckWorld? _struck; private (CelestialBody? Of, BodyRotation? Spin) _turning;
    private double SeaRadius => _struck is { } s ? s.Body.Radius + (s.Body.SeaLevelAltitude ?? 0) + s.Lift : _body!.Radius + (_body.SeaLevelAltitude ?? 0);
    /// <summary>Foam stays on its water when the simulation gives the world other axes.</summary>
    private void FollowSea(FlightSession session)
    {
        _struck = SeaRide.Of(session).Struck(_body!); if (_turning.Of == _body && _turning.Spin == _body!.Rotation) return; if (_turning.Of == _body && _turning.Spin is { } was && _body!.Rotation is { } now)
        {
            QuatD turn = now.OrientationAt(_time).Conjugate() * was.OrientationAt(_time); for (int i = 0; i < _stainCount; i++) _stains[i].Place = turn.Rotate(_stains[i].Place);
            for (int i = 0; i < _spoutCount; i++) _spouts[i].Place = turn.Rotate(_spouts[i].Place); _wash.Place = turn.Rotate(_wash.Place); _washLeft = turn.Rotate(_washLeft);
        }
        _turning = (_body, _body!.Rotation);
    }
    private double Pull => _body!.GravitationalParameter / (SeaRadius * SeaRadius);
    /// <summary>Whether there is open water at a place of the turning frame.</summary>
    private bool OverWater(in Vec3d up) => _struck is { } s ? s.HasWater(s.Here(up)) && !Climate.IsFrozen(services.Content, s.Body, s.Here(up)) : _body!.SeaLevelAltitude is not null && _body.SurfaceRadiusAt(up) <= SeaRadius + .01 && !Climate.IsFrozen(services.Content, _body, up);
    /// <summary>Radius of the surface as it is drawn there, with its waves.</summary>
    private double WaterLine(FlightSession session, in Vec3d up) => SeaRadius + SeaRide.Of(session).HeightAt(_body!, up);

    /// <summary>What flies up is white because it is full of air. In a sea that does not foam it keeps its colour.</summary>
    private Vector3 SprayColor()
    {
        if (_spray.Of == _body) return _spray.Color; var white = new Vector3(.88f, .93f, .95f); _spray = (_body, white); if ((_struck?.Look ?? FlightView.AppearanceOf(services.Content, _body!)).Ocean is not { } sea) return white;
        var own = new Vector3(sea.ShallowColor[0], sea.ShallowColor[1], sea.ShallowColor[2]); float most = Math.Max(own.X, Math.Max(own.Y, own.Z)); if (most > 0) _spray.Color = Vector3.Lerp(own * (.5f / most), white, Math.Clamp(sea.Foam * 2, 0, 1)); return _spray.Color;
    }
    private (CelestialBody? Of, Vector3 Color) _spray;

    /// <summary>Hitting water: a crown that is thrown up and falls back, mist, a ring that runs out and foam that stays.</summary>
    /// <param name="along">From the middle of the hull to its end, as far as it lies along the water.</param>
    private void Splash(FlightSession session, in Vec3d place, in Vec3d along, double speed, double radius)
    {
        Vec3d up = place.Normalized(), side = Side(up), other = Vec3d.Cross(up, side); double sea = WaterLine(session, up), pull = Pull; Vec3d lying = along - up * Vec3d.Dot(along, up); double length = lying.Length; bool air = _body!.Atmosphere is not null;
        float force = (float)Math.Clamp(speed / 7, .3, 5), size = (float)(radius * (.75 + .35 * force)), fast = (float)Math.Min(1.2 + speed * .85, 34); Vector3 white = SprayColor();
        int count = (int)Math.Clamp((70 + 60 * force) * (1 + length / (radius * 4)), 60, 420);
        for (int i = 0; i < count; i++)
        {
            // Around a hull that lies down the crown is as long as the hull.
            double a = Math.PI * 2 * (i + _pool.Next()) / count; Vec3d out_ = side * Math.Cos(a) + other * Math.Sin(a), end = length > .01 ? lying * Math.Clamp(Vec3d.Dot(out_, lying) / length * 1.6 + _pool.Range(-.35f, .35f), -1, 1) : Vec3d.Zero;
            Vec3d from = up * (sea + .05) + end + out_ * (radius * _pool.Range(.85f, 1.15f)); float rise = fast * _pool.Range(.25f, 1) * _pool.Range(.7f, 1), wide = fast * _pool.Range(.18f, .5f), life = (float)Math.Min(2.1 * rise / pull + .25, 9), thick = _pool.Range(.6f, 1);
            _pool.Add(new() { Position = from, Velocity = out_ * wide + up * rise, Wind = Wind(place, 0) * .5, Drag = air ? .22f + .05f * force : 0, Lift = -(float)pull, Turbulence = .5f, Floor = sea, Start = new(white, thick), End = new(white * .95f, .04f), Life = life, StartSize = .12f * size + .05f, EndSize = (.42f + .02f * force) * size + .15f, Rotation = _pool.Next() * 40, FadeIn = .02f, Shape = SpriteShape.Spray });
            // Single drops, which glint.
            if (i % 2 == 0) _pool.Add(new() { Position = from, Velocity = out_ * (wide * 1.5) + up * (rise * 1.15), Drag = air ? .12f : 0, Lift = -(float)pull, Floor = sea - .3, Start = new(white * .30f, .8f), End = new(white * .16f, .4f), Life = life * 1.1f, StartSize = .018f + .006f * size, EndSize = .012f, Streak = .03f });
            if (air && i % 6 == 0) _pool.Add(new() { Position = from + up * (.2 * size), Velocity = out_ * (_pool.Range(1, 3) * MathF.Sqrt(force)) + up * _pool.Range(.5f, 2.2f), Wind = Wind(place, 0) * .8, Drag = .9f, Lift = .05f, Turbulence = .8f, Floor = sea, Start = new(white, .08f), End = new(white, .01f), Life = _pool.Range(3, 7), StartSize = .5f * size, EndSize = size * _pool.Range(1.6f, 3), Rotation = _pool.Next() * 40, FadeIn = .12f, Shape = SpriteShape.Smoke });
        }
        // The surface around it is swept white first of all.
        for (int i = 0; i < 36; i++)
        {
            double a = Math.PI * 2 * (i + _pool.Next()) / 36; Vec3d out_ = side * Math.Cos(a) + other * Math.Sin(a);
            _pool.Add(new() { Position = up * (sea + .1) + out_ * (radius * 1.1) + (length > .01 ? lying * _pool.Range(-1, 1) : Vec3d.Zero), Velocity = out_ * (fast * _pool.Range(.35f, .75f)) + up * _pool.Range(.3f, 1.2f), Drag = 1.9f, Lift = -.6f, Turbulence = .6f, Floor = sea + .05, Start = new(white, .9f), End = new(white, .06f), Life = _pool.Range(.9f, 2), StartSize = .2f * size + .1f, EndSize = .75f * size, Rotation = _pool.Next() * 40, FadeIn = .03f, Shape = SpriteShape.Spray });
        }
        Vec3d flat = up * SeaRadius; float foam = Math.Min(1, .75f + .15f * force), stays = 14 + 6 * Math.Min(force, 4), ring = Math.Min(.5f, .26f + .1f * force);
        Leave(new(flat, _time, (float)(radius * 2 + size * .9), foam, stays, ring)); if (length > radius) foreach (int sign in new ReadOnlySpan<int>([-1, 1])) Leave(new(flat + lying * (sign * .62), _time, (float)(radius * 2 + size * .6), foam, stays * .9f, 0));
        if (speed > 2.5) Await(new(up, _time + .22 + .08 * size, size, fast * .62f));
    }

    private void Leave(in Stain stain)
    {
        // Of too many the one that shows least makes room.
        if (_stainCount == MostStains) { int least = 0; double left = double.PositiveInfinity; for (int i = 0; i < _stainCount; i++) { double shows = _stains[i].Foam * Math.Exp(-(_time - _stains[i].Born) / _stains[i].Stays) * _stains[i].Size; if (shows < left) (least, left) = (i, shows); } _stains[least] = stain; return; }
        _stains[_stainCount++] = stain;
    }
    private void Await(in Spout spout) { if (_spoutCount < _spouts.Length) _spouts[_spoutCount++] = spout; }

    /// <summary>Everything about the water that takes its time.</summary>
    private void StepWater(FlightSession session, double dt)
    {
        for (int i = 0; i < _spoutCount;)
        {
            var s = _spouts[i]; if (_time < s.Due) { i++; continue; }
            _spouts[i] = _spouts[--_spoutCount]; double sea = WaterLine(session, s.Place), pull = Pull; Vector3 white = SprayColor(); Vec3d side = Side(s.Place), other = Vec3d.Cross(s.Place, side); int count = (int)(24 + 14 * s.Size);
            for (int k = 0; k < Math.Min(count, 90); k++)
            {
                double a = _pool.Next() * Math.PI * 2; Vec3d out_ = side * Math.Cos(a) + other * Math.Sin(a); float rise = s.Speed * _pool.Range(.3f, 1.1f), life = (float)Math.Min(2.05 * rise / pull + .2, 9);
                _pool.Add(new() { Position = s.Place * (sea + .05) + out_ * (s.Size * .25 * _pool.Next()), Velocity = s.Place * rise + out_ * (s.Speed * _pool.Range(.02f, .16f)), Drag = .12f, Lift = -(float)pull, Turbulence = .35f, Floor = sea, Start = new(white, 1), End = new(white * .95f, .15f), Life = life, StartSize = .14f * s.Size + .05f, EndSize = .45f * s.Size, Rotation = _pool.Next() * 40, FadeIn = .03f, Shape = SpriteShape.Spray });
            }
            Leave(new(s.Place * SeaRadius, _time, s.Size * .9f, .5f, 9, .16f));
        }
        for (int i = 0; i < _stainCount;) if (_time - _stains[i].Born > _stains[i].Stays * 3.2) _stains[i] = _stains[--_stainCount]; else i++;
        if (_wash.Level > 0)
        {
            bool blown = _time - _washSeen < .1; if (!blown) _wash.Level -= (float)(dt / 2.5); if (_wash.Level <= 0) { _wash = default; return; }
            // A jet that moves on leaves a wake of foam.
            if ((_wash.Place - _washLeft).Length > _wash.Size * 1.2) { if (_washLeft != Vec3d.Zero && blown) Leave(new(_washLeft, _time, _wash.Size, .6f * _wash.Level, 7, 0)); _washLeft = _wash.Place; }
        }
        else _washLeft = Vec3d.Zero;
    }

    /// <summary>An engine blowing on water: it presses a hollow into it, tears spray off the edge and drives waves outwards.</summary>
    private void Wash(FlightSession session, in Vec3d below, double height, float strength, float scale, double dt)
    {
        strength = MathF.Sqrt(strength); double sea = WaterLine(session, below); Vec3d hit = below * sea, side = Side(below), other = Vec3d.Cross(below, side); float size = scale * (1.3f + 1.7f * strength + .05f * (float)Math.Max(0, height)); bool air = _body!.Atmosphere is not null; Vector3 white = SprayColor();
        if (_wash.Level <= 0) _washLeft = below * SeaRadius; _wash.Place = below * SeaRadius; _wash.Level += (Math.Max(strength, .25f) - _wash.Level) * (float)(1 - Math.Exp(-dt * 4)); _wash.Size += (size - _wash.Size) * (float)(1 - Math.Exp(-dt * 3)); _washSeen = _time;
        for (_wash.Carry += (float)(dt * 170 * strength); _wash.Carry >= 1; _wash.Carry--)
        {
            double a = _pool.Next() * Math.PI * 2; Vec3d out_ = side * Math.Cos(a) + other * Math.Sin(a); float speed = _pool.Range(9, 26) * MathF.Sqrt(scale) * (.4f + .6f * strength);
            _pool.Add(new() { Position = hit + out_ * (size * _pool.Range(.5f, .9f)) + below * .1, Velocity = out_ * speed + below * _pool.Range(1, 6.5f), Wind = Wind(hit, 0), Drag = air ? 1.1f : 0, Lift = -(float)Pull * .45f, Turbulence = 1.4f, Floor = sea + .05, Start = new(white, .9f * strength), End = new(white, .08f), Life = _pool.Range(1, 2.6f), StartSize = .4f * scale, EndSize = _pool.Range(1.6f, 3.2f) * scale, Rotation = _pool.Next() * 40, FadeIn = .04f, Shape = SpriteShape.Spray });
            if (_pool.Next() < .5f) _pool.Add(new() { Position = hit + out_ * (size * .8), Velocity = out_ * (speed * 1.2) + below * _pool.Range(2, 9), Drag = air ? .5f : 0, Lift = -(float)Pull, Floor = sea - .3, Start = new(white * .28f, .8f), End = new(white * .14f, .3f), Life = _pool.Range(.6f, 1.6f), StartSize = .022f, EndSize = .012f, Streak = .03f });
            // What is hot enough goes up as steam.
            if (air && _pool.Next() < .22f * strength) _pool.Add(new() { Position = hit + out_ * size, Velocity = out_ * (speed * .4) + below * _pool.Range(2, 5), Wind = Wind(hit, 0), Drag = .6f, Lift = .9f, Turbulence = 1.6f, Floor = sea + .3, Start = new(.92f, .93f, .94f, .34f * strength), End = new(.92f, .93f, .94f, .05f), Life = _pool.Range(4, 9), StartSize = 1.1f * scale, EndSize = _pool.Range(5, 9) * scale, Rotation = _pool.Next() * 40, FadeIn = .08f, Shape = SpriteShape.Smoke });
        }
    }

    /// <summary>A piece of wreck going under.</summary>
    private void Plop(in Vec3d place, double size, double speed)
    {
        Vec3d up = place.Normalized(), side = Side(up), other = Vec3d.Cross(up, side); double sea = SeaRadius, pull = Pull; float s = (float)Math.Clamp(size, .1, 1.2), fast = (float)Math.Clamp(speed * .5, 1.5, 9); Vector3 white = SprayColor();
        for (int i = 0; i < 9; i++)
        {
            double a = _pool.Next() * Math.PI * 2; Vec3d out_ = side * Math.Cos(a) + other * Math.Sin(a); float rise = fast * _pool.Range(.4f, 1);
            _pool.Add(new() { Position = up * (sea + .05) + (place - up * place.Length) + out_ * (s * .3), Velocity = up * rise + out_ * (fast * _pool.Range(.05f, .3f)), Drag = .2f, Lift = -(float)pull, Floor = sea, Start = new(white, 1), End = new(white, .1f), Life = (float)Math.Min(2.1 * rise / pull + .3, 6), StartSize = .16f * s + .04f, EndSize = .8f * s, Rotation = _pool.Next() * 40, FadeIn = .03f, Shape = SpriteShape.Spray });
        }
    }

    /// <summary>Tells the renderer what the water still shows of all this.</summary>
    private void MarkWater(in Vec3d centre, in QuatD orientation, double lead)
    {
        if (_struck is { } struck && !struck.HasWater(struck.Here((_stainCount > 0 ? _stains[0].Place : _wash.Place).Normalized()))) { ClearWater(); return; }
        var renderer = services.Renderer; double sea = SeaRadius, now = _time + lead, brisk = Math.Sqrt(Pull / 9.81);
        for (int i = 0; i < _stainCount; i++)
        {
            ref readonly var s = ref _stains[i]; float age = (float)Math.Max(0, now - s.Born), grown = s.Size * (1 + .8f * (1 - MathF.Exp(-age / 3))), foam = s.Foam * MathF.Exp(-age / s.Stays) * Math.Min(1, age * 8), width = .16f * s.Size + .3f, ring = s.Size * .7f + 2.3f * MathF.Sqrt(width) * (float)brisk * age;
            float steep = s.Ring / (1 + ring / s.Size * .35f) * Math.Clamp((16 - age) / 8, 0, 1) * Math.Min(1, age * 4); if (foam < .02f && steep < .004f) continue;
            renderer.AddSeaMark(new(centre + orientation.Rotate(s.Place.Normalized() * sea), grown, foam, ring, steep, width * (1 + .05f * age)));
        }
        if (_wash.Level <= 0) return; float level = _wash.Level, size = _wash.Size;
        for (int k = 0; k < 2; k++)
        { float part = (float)((now * 1.1 + k * .5) % 1); renderer.AddSeaMark(new(centre + orientation.Rotate(_wash.Place.Normalized() * sea), size * 1.5f, k == 0 ? Math.Min(1, .35f + level) : 0, size * (1 + 2.2f * part), .30f * level * 4 * part * (1 - part), .25f * size + .2f)); }
    }
}
