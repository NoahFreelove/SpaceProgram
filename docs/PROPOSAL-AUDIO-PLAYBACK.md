# PROPOSAL — Audio playback (Phase 6 round 6)

**Status: scoped by Noah 2026-07-24 ("Audio playback" chosen from the
remaining contract candidates, over input rebinding and closing Phase 6).
Implemented same session under the standing delegation; decisions logged
in docs/REVIEW-QUEUE.md for ratify-or-veto.**

Scope as ruled: the engine gains the ability to *play a sound at a place
in the world*. Loading (WAV), device lifetime, 3D positional playback at
real scale, and the gain/pitch/doppler knobs are engine-side. Which
sound plays when, and what it sounds like, stays game-side — the demo
synthesizes its own placeholders rather than shipping assets.

## Why now (irritation-driven, Invariant 10)

Every other presentation channel exists: geometry, textures, orbit
lines, labels, ImGui. Audio is the last capability the engine simply
does not have — nothing in Phases 0–9b can make a sound, so nothing
built on top can either. It is also the last candidate that adds a
*capability* rather than a convenience (input rebinding is a config
layer over `Silk.NET.Input`, which demos already use directly).

## The one structural insight

**OpenAL is a float-only API.** Listener and source positions are
`float[3]`. Feeding it world coordinates at 1e11 m would put the
listener and a 5 m-away source in the same float bucket (ULP ≈ 8192 m at
1e11) — the exact catastrophe Invariant 2 exists to prevent, in a
subsystem that never touches the GPU.

So audio gets the *same* treatment as rendering, through the *same*
function: **the AL listener is pinned at the origin forever**, and every
source is placed at `CameraRelative.ToRenderPosition(sourceWorld,
listenerWorld)`. Velocities (for doppler) are relative for the same
reason. This is Invariant 2 earning its keep a third time, and it means
the audio scene is exact near the listener at any distance from the
system barycenter — which is the only place accuracy matters, since
that is where the ear is.

## Where it lives

`Engine.Platform` — the OS-facing layer that already owns the window,
the input devices, and the main loop. An audio device is that same kind
of resource, and `Engine.Sim` cannot reference the project (enforced by
project refs), so the headless-simulation invariant is untouched.

The alternative — a new `Engine.Audio` project — would edit the
solution layout in CLAUDE.md, a contract-level change bigger than this
round warrants. Flagged as a decision; easy to split later if audio
grows (it should not).

## Dependencies (contract requires justification)

- **Silk.NET.OpenAL 2.23.0** — the OpenAL bindings from the Silk.NET
  family we are already pinned to at 2.23.0, so no version skew and no
  new vendor.
- **Silk.NET.OpenAL.Soft.Native 1.23.1** — prebuilt OpenAL Soft
  binaries, so a demo runs on a machine with no system-installed
  OpenAL (Windows has none by default). Contract-permitted: "native
  code enters only via prebuilt NuGet-packaged bindings." On this
  machine the *system* `libopenal.so.1.25.1` wins the loader search and
  the packaged copy is never touched — it is a fallback, not a
  replacement.

Explicitly NOT taken: `Silk.NET.OpenAL.Extensions.Creative` (EFX
reverb) and `.Extensions.EXT` (float formats). Both restore fine; both
are speculative under Invariant 10.

## Public API (all additive — Invariant 9)

```csharp
namespace Engine.Platform;

/// <summary>16-bit signed PCM in memory, interleaved when stereo.
/// Pure CPU — exists with or without an audio device.</summary>
public sealed record SoundData(int SampleRate, int ChannelCount, short[] Samples)
{
    public int FrameCount { get; }            // Samples.Length / ChannelCount
    public double DurationSeconds { get; }    // FrameCount / SampleRate
    public void Validate();                   // rate >= 1; channels 1..2; length % channels == 0
    public SoundData ToMono();                // documented downmix (§37)
}

/// <summary>RIFF/WAVE decoding. Hand-rolled — no dependency; the format
/// we need is 40 lines of header parsing.</summary>
public static class WavLoader
{
    public static SoundData Load(string path);
    public static SoundData Decode(ReadOnlySpan<byte> bytes);
}

/// <summary>The device. Never throws for a missing or broken device:
/// it returns a system whose <see cref="IsAvailable"/> is false and
/// whose every operation is a silent no-op.</summary>
public sealed class AudioSystem : IDisposable
{
    public static AudioSystem Create();
    public static AudioSystem CreateSilent(string reason);   // --no-audio, and tests

    public bool IsAvailable { get; }
    public string? UnavailableReason { get; }
    public string DeviceName { get; }

    public float MasterGain { get; set; }        // 0..1, default 1
    public float DopplerFactor { get; set; }     // default 0 = OFF (§37)
    public double SpeedOfSound { get; set; }     // m/s, default 343

    public Sound CreateSound(SoundData data);
    public AudioSource CreateSource();

    /// <summary>Where the ear is, in world space. Forward/up are
    /// normalized and orthogonalized in double before narrowing.</summary>
    public void SetListener(in Vec3d worldPosition, in Vec3d forward,
                            in Vec3d up, in Vec3d worldVelocity);

    /// <summary>Once per frame: pushes the listener pose and re-places
    /// every live source relative to it. Sources move whenever the
    /// LISTENER moves, so this cannot be done in the setters.</summary>
    public void Update();
}

public sealed class Sound : IDisposable
{
    public int ChannelCount { get; }
    public double DurationSeconds { get; }
}

public enum AudioPlayback { Stopped, Playing, Paused }

public sealed class AudioSource : IDisposable
{
    public Vec3d WorldPosition { get; set; }
    public Vec3d WorldVelocity { get; set; }     // doppler only
    public bool Positional { get; set; }         // false = head-relative (UI/ambient)
    public float Gain { get; set; }              // 0..1
    public float Pitch { get; set; }             // > 0, 1 = authored rate
    public bool Looping { get; set; }
    public double ReferenceDistance { get; set; } // m, default 10
    public double MaxDistance { get; set; }       // m, default 1e9
    public double RolloffFactor { get; set; }     // default 1

    public void Play(Sound sound);   // stereo + Positional => ArgumentException (§37)
    public void Pause();
    public void Resume();
    public void Stop();
    public AudioPlayback State { get; }
}

/// <summary>The device-free half of the placement math, public so the
/// acceptance tests can pin it without opening a device. AudioSystem
/// .Update() is the only production caller.</summary>
public static class AudioScene
{
    public static Vector3 ListenerRelativePosition(in Vec3d sourceWorld, in Vec3d listenerWorld);
    public static Vector3 RelativeVelocity(in Vec3d sourceWorldVel, in Vec3d listenerWorldVel);
    public static void ListenerOrientation(in Vec3d forward, in Vec3d up, Span<float> atUp6);
}
```

## Semantic decisions (for the queue)

1. **Listener at the origin, sources camera-relative** in position *and*
   velocity, through `CameraRelative` — no new double→float crossing.
2. **Doubles for meters and m/s at the API**; float only past the AL
   boundary. Gain/pitch are dimensionless and float throughout.
3. **Doppler defaults to OFF** (`DopplerFactor = 0`). AL's shift is
   `(c − f·v_l) / (c + f·v_s)`; at an orbital 7.8 km/s with c = 343 m/s
   a receding source lands at pitch 0.042 and an approaching one makes
   the denominator negative (AL clamps). Sound in vacuum is a game
   fiction; the engine ships the two knobs (`DopplerFactor`,
   `SpeedOfSound`) and a neutral default rather than a wrong one.
4. **One global distance model**: inverse-distance-clamped, with
   per-source reference/max/rolloff in metres. Defaults 10 m / 1e9 m / 1.
5. **Audio is wall-clock presentation.** It is never scaled by sim time
   or by warp; the engine does not touch pitch when warp changes.
   Ducking at warp is game policy — the demo does it with `MasterGain`.
6. **WAV support matrix**: PCM u8, PCM s16, IEEE float32 (converted to
   s16, documented rounding + clamp), and `WAVE_FORMAT_EXTENSIBLE`
   unwrapped to those. Anything else (ADPCM, µ-law, …) →
   `InvalidDataException` naming the format tag. Unknown chunks are
   skipped with the RIFF odd-size pad rule.
7. **Stereo is not spatializable** (an AL fact, not our choice): a
   *positional* source given a stereo `Sound` throws, with `ToMono()`
   named in the message, instead of silently playing unspatialized.
   Non-positional sources take either.
8. **No device is not an error**: `IsAvailable == false` +
   `UnavailableReason`, every call a no-op. Demos keep running; tests
   use `CreateSilent`.
9. **Sample sounds are synthesized demo-side at first run** (the repo
   carries no binary assets — ratified round 4). `WavWriter` joins
   `PngWriter` in `demos/Demo.Common`, per round 5's review ruling that
   file *writers* are demo-side, not engine API.

## Demo shape (Demo.Phase4 — one demo, deliberately)

Phase 4's demo is the right host: it already has a throttle, a warp
control, and the Invariant-7 mode chokepoint.

- **Engine rumble**: looping positional source at the vessel, gain and
  pitch driven by throttle, playing only while thrusting.
- **Mode beep**: a one-shot at every rails↔physics transition — the
  chokepoint made audible.
- **Warp duck**: `MasterGain` → 0 whenever applied warp > 1×
  (real-time audio is meaningless at 1e6×).
- **`K` parks the listener** at its current world point and lets the
  vessel fly away: distance attenuation and (with `J`) doppler at real
  orbital speed, which is the whole camera-relative story made audible.
- **`--no-audio`** for machines with no device and for capture runs.

## Acceptance

- (a) **Architecture test, audio edition**: a source 5 m from the
  listener lands at the exact float offset — bitwise at 1e9 m, and
  within ~15 µm at 1e11 m, where one double ULP (1.5e-5 m) is already
  coarser than a float ULP at 5 m. *(Amended after review wf_185bdc54:
  the first draft claimed bitwise at 1e11 too, which is not achievable
  and not what the test asserts. The same review found the test only
  exercised `AudioScene` directly — it now runs through
  `AudioSystem.Update` → `AudioSource.PushPlacement`, i.e. "through the
  audio path" as promised.)*
- (b) WAV decode pinned against externally-authored fixtures (Python
  stdlib `wave`, OpenAL Soft's own capture output for the
  EXTENSIBLE+float32 case, plus hand-built malformed headers for every
  refusal path).
- (c) `WavWriter` → `WavLoader` round-trips bitwise, its header is
  verified field-by-field in-suite (a round trip through a matched pair
  of bugs would still pass), and `tools/make_wav_fixtures.py --verify`
  reads a writer-produced file with Python's stdlib `wave` as a
  cross-implementation check. *(Amended: the first draft implied the
  Python check lived in the suite; it is a tool step, run and recorded
  like §36's PIL check.)*
- (d) Downmix, listener orthonormalization, and relative velocity pinned.
- (e) Silent mode: every operation is a no-op that does not throw.
- (f) Stereo-into-positional rejection pinned.
- (g) Device-side behaviour. *(Amended after review wf_185bdc54, which
  found three bugs that only exist on real hardware — a retrigger that
  threw, post-dispose calls that SEGFAULTED the process, and stale AL
  errors blamed on the next call. "Not unit-testable" was too
  convenient: `AudioDeviceTests` now opens the machine's device, muted,
  and pins all three. On a machine without a device they pass trivially,
  which is stated in the file rather than hidden.)*

## Open decisions for Noah

- Audio in `Engine.Platform` vs a new `Engine.Audio` project (contract
  layout edit).
- The two packages above.
- Doppler default (off) and the wall-clock/warp stance.
- Whether Phase 7's atmospheric demo should also get sound later —
  deliberately untouched this round.
