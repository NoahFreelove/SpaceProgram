using System;
using System.Collections.Generic;
using System.Numerics;
using Silk.NET.GLFW;
using Silk.NET.Input;

namespace Engine.Platform;

/// <summary>The buttons of a pad by where they are, because what is printed on them differs from maker to maker.</summary>
public enum PadButton
{
    South, East, West, North, LeftBumper, RightBumper, Back, Start, Guide, LeftStick, RightStick, Up, Right, Down, Left,
    /// <summary>The triggers count as buttons once they are pulled far enough; how far is in <see cref="PadReading"/>.</summary>
    LeftTrigger, RightTrigger,
}

/// <summary>A pad as the driver reports it at one instant.</summary>
/// <param name="Slot">Tells two pads of the same make apart. A slot is used again once its pad has gone.</param>
/// <param name="Buttons">One bit per <see cref="PadButton"/>, without the triggers.</param>
/// <param name="Left">-1 to 1, right and up being positive.</param>
/// <param name="LeftTrigger">0 to 1.</param>
public readonly record struct PadReading(int Slot, string Name, uint Buttons, Vector2 Left, Vector2 Right, float LeftTrigger, float RightTrigger)
{
    public static uint Bit(PadButton button) => 1u << (int)button;
    public bool Has(PadButton button) => (Buttons & Bit(button)) != 0;
}

/// <summary>Where pads come from: the window library in the game, a script in tests and captures.</summary>
public interface IPadSource
{
    /// <summary>Adds every pad whose layout is known, and the names of devices that could be pads but whose layout is not.</summary>
    void Read(List<PadReading> pads, List<string> strangers);
}

/// <summary>Pads that the window library knows. It only calls something a pad when it has a table that says which button is which.</summary>
public sealed class SilkPads(IInputContext input) : IPadSource
{
    /// <summary>Tells the window library about pads it has no table for. Steam names its own this way, and so do players
    /// who have made one with a tool.</summary>
    public static void Learn(string? tables)
    {
        if (!string.IsNullOrWhiteSpace(tables)) GlfwProvider.GLFW.Value.UpdateGamepadMappings(tables);
    }

    public void Read(List<PadReading> pads, List<string> strangers)
    {
        foreach (var pad in input.Gamepads)
        {
            // The library's own dead zone would cut a cross out of the middle of the stick.
            pad.Deadzone = default; uint buttons = 0;
            foreach (var b in pad.Buttons) if (b.Pressed && b.Index is >= 0 and <= (int)PadButton.Left) buttons |= 1u << b.Index;
            pads.Add(new(pad.Index, pad.Name, buttons, Stick(pad, 0), Stick(pad, 1), Pull(pad, 0), Pull(pad, 1)));
        }
        foreach (var other in input.Joysticks) if (other.Buttons.Count > 0) strangers.Add(other.Name);
    }

    private static Vector2 Stick(IGamepad pad, int i) => i < pad.Thumbsticks.Count ? new(pad.Thumbsticks[i].X, -pad.Thumbsticks[i].Y) : default;
    private static float Pull(IGamepad pad, int i) => i < pad.Triggers.Count ? (pad.Triggers[i].Position + 1) / 2 : 0;
}

/// <summary>How a thumb on a stick becomes a number.</summary>
public static class PadFeel
{
    /// <summary>Below the dead zone nothing, then rising from zero to one at the rim, in the direction the stick points.
    /// Worn sticks stop short of the rim, so the last few hundredths count as all the way.</summary>
    /// <param name="curve">1 is straight; more makes small movements finer.</param>
    public static Vector2 Stick(Vector2 raw, float deadZone, float curve)
    {
        if (!float.IsFinite(raw.X) || !float.IsFinite(raw.Y)) return default;
        float length = raw.Length(); if (length <= deadZone) return default;
        return raw / length * Curve((length - deadZone) / (Rim - deadZone), curve);
    }
    public static float Trigger(float raw, float curve) => float.IsFinite(raw) ? Curve((raw - TriggerRest) / (Rim - TriggerRest), curve) : 0;
    private const float Rim = .96f, TriggerRest = .06f;
    private static float Curve(float x, float power) => MathF.Pow(Math.Clamp(x, 0, 1), power);
}

/// <summary>A button that has just gone down or up.</summary>
public readonly record struct PadEvent(PadButton Button, bool Down);

/// <summary>All pads as one pair of hands. Whichever was touched last is the one that counts, so that a second pad on the shelf
/// with a worn stick does not fly along.</summary>
/// <remarks>Nothing on a pad counts before it has been seen at rest: not a button held while it was plugged in or while the window was
/// in the background, and not a trigger that reads half way until it is first pulled.</remarks>
public sealed class PadDeck(IPadSource source)
{
    private const float TriggerOn = .5f, TriggerOff = .35f, StickWakes = .5f;
    private sealed class Pad { internal PadReading Now; internal uint Down, Rested; internal bool Left, Right, Seen; }
    private readonly Dictionary<int, Pad> _pads = []; private readonly List<PadReading> _read = []; private readonly List<string> _strangers = [];
    private readonly Queue<PadEvent> _events = new(); private int _active = -1; private bool _listening = true;

    /// <summary>Sticks count as pushed beyond this.</summary>
    public float DeadZone { get; set; } = .14f;
    /// <summary>False while the window is in the background: pads are heard there too, and must not fly the craft from the sofa.</summary>
    public bool Listening
    {
        get => _listening;
        set { if (_listening == value) return; _listening = value; LetGo(); }
    }
    public bool Connected => _pads.Count > 0;
    /// <summary>Name of the pad in use, or of the first one there is.</summary>
    public string? Name { get; private set; }
    /// <summary>Devices that look like pads but do not say which button is which. They are left alone.</summary>
    public IReadOnlyList<string> Strangers => _strangers;
    /// <summary>Raised with the name of a pad that has just been plugged in, or has gone.</summary>
    public event Action<string, bool>? Changed;
    /// <summary>True from the moment the pad in use goes until another one is touched.</summary>
    public bool Lost { get; private set; }

    public bool Held(PadButton button) => Active is { } pad && (pad.Down & PadReading.Bit(button)) != 0;
    /// <summary>Sticks as they are, without dead zone and curve.</summary>
    public Vector2 LeftStick => Active is { Left: true } pad ? pad.Now.Left : default;
    public Vector2 RightStick => Active is { Right: true } pad ? pad.Now.Right : default;
    public float LeftTrigger => Active is { } pad && (pad.Rested & PadReading.Bit(PadButton.LeftTrigger)) != 0 ? pad.Now.LeftTrigger : 0;
    public float RightTrigger => Active is { } pad && (pad.Rested & PadReading.Bit(PadButton.RightTrigger)) != 0 ? pad.Now.RightTrigger : 0;
    /// <summary>Whether a hand is on the pad this instant.</summary>
    public bool Busy => Active is { } pad && (pad.Down != 0 || LeftStick.Length() > StickWakes || RightStick.Length() > StickWakes);
    private Pad? Active => _pads.GetValueOrDefault(_active);

    /// <summary>Buttons that went down or up since the last call, in order.</summary>
    public bool Next(out PadEvent press) => _events.TryDequeue(out press);

    /// <summary>Looks at every pad. Call whenever the window has handled its events.</summary>
    public void Poll()
    {
        _read.Clear(); _strangers.Clear(); source.Read(_read, _strangers);
        foreach (var pad in _pads.Values) pad.Seen = false;
        foreach (var now in _read)
        {
            // Another make in the same slot is another pad, even if nobody saw the slot empty.
            if (_pads.TryGetValue(now.Slot, out var known) && known.Now.Name != now.Name) Remove(now.Slot);
            if (!_pads.TryGetValue(now.Slot, out var pad)) { _pads[now.Slot] = pad = new() { Now = now }; Changed?.Invoke(now.Name, true); }
            pad.Seen = true; Take(now.Slot, pad, now);
        }
        foreach (int slot in Gone()) Remove(slot);
        Name = (Active ?? First())?.Now.Name;
    }
    private int[] Gone()
    {
        int n = 0; foreach (var pad in _pads.Values) if (!pad.Seen) n++;
        if (n == 0) return [];
        var gone = new int[n]; foreach (var (slot, pad) in _pads) if (!pad.Seen) gone[--n] = slot;
        return gone;
    }
    private Pad? First() { foreach (var pad in _pads.Values) return pad; return null; }

    private void Take(int slot, Pad pad, PadReading now)
    {
        pad.Now = now; if (!_listening) return;
        uint left = PadReading.Bit(PadButton.LeftTrigger), right = PadReading.Bit(PadButton.RightTrigger), down = now.Buttons & ~(left | right);
        if (now.LeftTrigger > ((pad.Down & left) != 0 ? TriggerOff : TriggerOn)) down |= left;
        if (now.RightTrigger > ((pad.Down & right) != 0 ? TriggerOff : TriggerOn)) down |= right;
        // A trigger has rested once it has been let go of entirely; half way is where some start.
        uint resting = ~down; if (now.LeftTrigger > .2f) resting &= ~left; if (now.RightTrigger > .2f) resting &= ~right;
        pad.Rested |= resting; pad.Left |= now.Left.Length() < Math.Max(DeadZone, .25f); pad.Right |= now.Right.Length() < Math.Max(DeadZone, .25f);
        down &= pad.Rested; uint changed = down ^ pad.Down, pressed = changed & down;
        bool pushed = pad.Left && now.Left.Length() > StickWakes || pad.Right && now.Right.Length() > StickWakes;
        if (slot != _active && (pressed != 0 || pushed) && Active is not { Down: not 0 }) { LetGoOf(Active); _active = slot; Lost = false; }
        pad.Down = down; if (slot != _active) return;
        for (int b = 0; changed != 0; b++, changed >>= 1) if ((changed & 1) != 0) _events.Enqueue(new((PadButton)b, (down >> b & 1) != 0));
    }

    private void Remove(int slot)
    {
        var pad = _pads[slot]; if (slot == _active) { LetGoOf(pad); _active = -1; Lost = true; }
        _pads.Remove(slot); Changed?.Invoke(pad.Now.Name, false);
    }
    /// <summary>Everything that was held is let go of, and has to be pressed again to count.</summary>
    public void LetGo()
    {
        LetGoOf(Active);
        foreach (var pad in _pads.Values) { pad.Down = pad.Rested = 0; pad.Left = pad.Right = false; }
    }
    private void LetGoOf(Pad? pad)
    {
        if (pad is null) return;
        for (int b = 0; b <= (int)PadButton.RightTrigger; b++) if ((pad.Down >> b & 1) != 0) _events.Enqueue(new((PadButton)b, false));
        pad.Down = 0;
    }
}
