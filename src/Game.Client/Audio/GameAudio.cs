using System;
using Engine.Platform;
using Game.Core.Content;
using Game.Core.Flight;

namespace Game.Client.Audio;

internal enum UiSound { Hover, Click, Confirm, Back, Error, Notify, Warning }

/// <summary>All sound. Screens call this; it owns the device, mixing and any generated samples.</summary>
internal sealed class GameAudio(ContentDatabase content, GameSettings settings, bool silent) : IDisposable
{
    private readonly AudioSystem _system = silent ? AudioSystem.CreateSilent("capture") : AudioSystem.Create();
    internal ContentDatabase Content => content;

    /// <summary>Per-frame mixing; reads volumes from the settings so sliders act immediately.</summary>
    internal void Update(double frameSeconds) { _system.MasterGain = settings.MasterVolume; _system.Update(); }
    internal void PlayUi(UiSound sound) { }
    /// <summary>Continuous flight ambience (engines, wind, RCS) for the current telemetry. Call every frame while flying.</summary>
    internal void Flight(FlightSession session, bool paused, bool interior = false) { }
    /// <summary>One-shot reaction to something that happened.</summary>
    internal void On(FlightEvent flightEvent) { }
    /// <summary>Leaves flight: fades loops out.</summary>
    internal void StopFlight() { }
    public void Dispose() => _system.Dispose();
}
