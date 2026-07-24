"""Authors the WAV fixtures embedded in tests/Engine.Platform.Tests/WavLoaderTests.cs.

Phase 6 round 6 (audio playback). Standard library only — this machine has no
SciPy or numpy, and reference data must be reproducible without them.

Part 1 writes the ordinary files with Python's stdlib `wave` module, i.e. an
encoder this project did not write, which is what makes them evidence rather
than a tautology. The exotic ones (IEEE float, WAVE_FORMAT_EXTENSIBLE, chunk
padding, ADPCM, truncation) are hand-built to the RIFF spec because `wave`
writes PCM 8/16-bit only.

Part 2 extracts the strongest fixture of all from a file OpenAL Soft itself
wrote. Point OpenAL Soft's wave-writer backend at a file:

    cat > alsoft.conf <<'EOF'
    [general]
    drivers = wave
    [wave]
    file = /tmp/al-out.wav
    EOF
    ALSOFT_CONF=alsoft.conf ALSOFT_DRIVERS=wave dotnet run --project demos/Demo.Phase4

then run this script with the capture's path to cut 24 frames out of it. The
result is EXTENSIBLE + float32 + stereo at once — a combination Python's own
`wave` module refuses to read.

Usage:
    python3 tools/make_wav_fixtures.py [openal-capture.wav]
"""
import base64
import io
import math
import struct
import sys
import wave


def b64(raw: bytes) -> str:
    return base64.b64encode(raw).decode("ascii")


def wrap(text: str, width: int = 76) -> str:
    return "\n".join(text[i:i + width] for i in range(0, len(text), width))


def show(name: str, raw: bytes, note: str = "") -> None:
    print(f"--- {name} ({len(raw)} bytes) {note}")
    print(wrap(b64(raw)))
    print()


def wave_file(nchannels: int, sampwidth: int, rate: int, frames: bytes) -> bytes:
    buf = io.BytesIO()
    with wave.open(buf, "wb") as w:
        w.setnchannels(nchannels)
        w.setsampwidth(sampwidth)
        w.setframerate(rate)
        w.writeframes(frames)
    return buf.getvalue()


def riff(fmt_chunk: bytes, data: bytes, extra: bytes = b"", declared_data_size=None) -> bytes:
    size = len(data) if declared_data_size is None else declared_data_size
    body = b"WAVE" + fmt_chunk + extra + b"data" + struct.pack("<I", size) + data
    return b"RIFF" + struct.pack("<I", len(body)) + body


def fmt(tag: int, channels: int, rate: int, bits: int, extension: bytes = b"") -> bytes:
    block_align = channels * bits // 8
    byte_rate = (rate * block_align) & 0xFFFFFFFF   # absurd rates are fixtures too
    payload = struct.pack("<HHIIHH", tag, channels, rate, byte_rate, block_align, bits) + extension
    return b"fmt " + struct.pack("<I", len(payload)) + payload


def to_short(x: float) -> int:
    """The engine's documented float -> 16-bit rule (PRECISION.md section 37):
    clamp to [-1, 1], scale by 32767, round half AWAY from zero."""
    x = max(-1.0, min(1.0, x))
    v = x * 32767.0
    return int(math.floor(v + 0.5)) if v >= 0 else int(math.ceil(v - 0.5))


# ---------------------------------------------------------------- part 1

# 1. mono 16-bit, stdlib-written: samples 0, 1, -1, 32767, -32768 at 8 kHz
show("mono16 (wave module)",
     wave_file(1, 2, 8000, struct.pack("<5h", 0, 1, -1, 32767, -32768)),
     "-> 0, 1, -1, 32767, -32768 @ 8000 Hz")

# 2. mono 8-bit UNSIGNED, stdlib-written: 0, 128, 255, 64
show("mono8 (wave module)",
     wave_file(1, 1, 8000, bytes([0, 128, 255, 64])),
     "-> -32768, 0, 32512, -16384")

# 3. stereo 16-bit, stdlib-written: (1,-1), (2,-2), (3,-3) at 22050 Hz
show("stereo16 (wave module)",
     wave_file(2, 2, 22050, struct.pack("<6h", 1, -1, 2, -2, 3, -3)),
     "-> interleaved 1,-1,2,-2,3,-3 @ 22050 Hz")

# 4. mono 32-bit IEEE float, hand-built (wave cannot write float)
floats = [0.0, 1.0, -1.0, 0.5, -0.5, 2.0, -2.0, float("nan")]
show("float32 (hand-built)",
     riff(fmt(3, 1, 48000, 32), struct.pack("<8f", *floats)),
     "-> 0, 32767, -32767, 16384, -16384, 32767, -32767, 0")

# 5. WAVE_FORMAT_EXTENSIBLE wrapping 16-bit PCM, hand-built.
#    cbSize=22, validBits=16, channelMask=4 (front centre), SubFormat GUID
#    KSDATAFORMAT_SUBTYPE_PCM = 00000001-0000-0010-8000-00aa00389b71.
guid_pcm = struct.pack("<I", 1) + bytes.fromhex("0000") + bytes.fromhex("1000") + \
    bytes.fromhex("800000aa00389b71")
ext = struct.pack("<HHI", 22, 16, 4) + guid_pcm
show("extensible16 (hand-built)",
     riff(fmt(0xFFFE, 1, 8000, 16, ext), struct.pack("<3h", 100, -100, 300)),
     "-> 100, -100, 300 @ 8000 Hz")

# 6. An odd-sized LIST chunk (5 bytes + pad) ahead of data: exercises the RIFF
#    word-alignment rule.
show("oddChunk16 (hand-built)",
     riff(fmt(1, 1, 8000, 16), struct.pack("<2h", 7, -7),
          extra=b"LIST" + struct.pack("<I", 5) + b"INFOx" + b"\x00"),
     "-> 7, -7 after a 5-byte LIST + pad")

# 7. IMA ADPCM (tag 0x0011): must be refused by name, not mis-decoded.
show("adpcm (hand-built)", riff(fmt(0x0011, 1, 8000, 4), bytes(16)),
     "-> InvalidDataException naming 0x0011")

# 8. Truncated: 'data' declares 100 bytes, 8 present.
show("truncated16 (hand-built)",
     riff(fmt(1, 1, 8000, 16), struct.pack("<4h", 1, 2, 3, 4), declared_data_size=100),
     "-> InvalidDataException, truncated file")


# --- refusal paths (review wf_185bdc54: seven guards were deletable) -----

# 9. three channels: mono and stereo only
show("threeChannel (hand-built)", riff(fmt(1, 3, 8000, 16), struct.pack("<6h", *range(6))),
     "-> InvalidDataException naming 3 channels")

# 10. 'data' before 'fmt '
_fmt = fmt(1, 1, 8000, 16)
_data = b"data" + struct.pack("<I", 4) + struct.pack("<2h", 1, 2)
show("dataBeforeFmt (hand-built)",
     b"RIFF" + struct.pack("<I", len(b"WAVE" + _data + _fmt)) + b"WAVE" + _data + _fmt,
     "-> InvalidDataException, data before fmt")

# 11. EXTENSIBLE with a short (18-byte) fmt chunk: no SubFormat GUID to read
show("extensibleShortFmt (hand-built)",
     riff(fmt(0xFFFE, 1, 8000, 16, struct.pack("<H", 0)), struct.pack("<2h", 1, 2)),
     "-> InvalidDataException, EXTENSIBLE needs 40 bytes")

# 12. 16-bit data chunk with an odd byte count
show("odd16DataBytes (hand-built)", riff(fmt(1, 1, 8000, 16), b"\x01\x02\x03"),
     "-> InvalidDataException, odd byte count")

# 13. stereo data with an odd number of samples (not whole frames)
show("stereoOddSamples (hand-built)", riff(fmt(1, 2, 8000, 16), struct.pack("<3h", 1, 2, 3)),
     "-> InvalidDataException, not whole frames")

# 14. RIFF size field lying (0), buffer intact: the loader must ignore it (§37)
_body = riff(fmt(1, 1, 8000, 16), struct.pack("<2h", 9, -9))
show("lyingRiffSize (hand-built)", b"RIFF" + struct.pack("<I", 0) + _body[8:],
     "-> decodes anyway to 9, -9")

# 15. a chunk whose declared size runs past the buffer (the hang case)
show("chunkPastEnd (hand-built)",
     riff(fmt(1, 1, 8000, 16), struct.pack("<2h", 1, 2),
          extra=b"JUNK" + struct.pack("<I", 0xFFFFFFF0)),
     "-> InvalidDataException, chunk declares more than remains (used to hang)")

# 16. sample rate 0xFFFFFFFF: must be refused, not an OverflowException
show("hugeSampleRate (hand-built)", riff(fmt(1, 1, 0xFFFFFFFF, 16), struct.pack("<2h", 1, 2)),
     "-> InvalidDataException naming the rate")

# 17. round-to-nearest vs truncation. NOTE: away-from-zero and to-even cannot
#     be told apart by any fixture — a float32 is m*2^e, so 32767*value is an
#     exact midpoint only when value = +/-0.5, and 16383.5 goes to 16384 under
#     BOTH modes. What IS observable is nearest-vs-truncate, which this pins.
_disc = [0.75/32767.0, -0.75/32767.0, 1.75/32767.0, -1.75/32767.0]
show("roundToNearest (hand-built)", riff(fmt(3, 1, 8000, 32), struct.pack("<4f", *_disc)),
     "-> 1, -1, 2, -2 rounding to nearest; truncation would give 0, 0, 1, -1")
print("   exact products:", [struct.unpack('<f', struct.pack('<f', v))[0]*32767.0 for v in _disc])


# ---------------------------------------------------------------- part 2

def extract_alsoft_fixture(path: str, frames_wanted: int = 24) -> None:
    """Cuts the loudest `frames_wanted` frames out of an OpenAL Soft capture,
    keeping its 'fmt ' chunk byte-for-byte and rewriting only the two size
    fields, then prints the fixture and the expected 16-bit conversion."""
    raw = open(path, "rb").read()
    if raw[:4] != b"RIFF" or raw[8:12] != b"WAVE":
        raise SystemExit(f"{path} is not a RIFF/WAVE file")

    offset, fmt_chunk, data = 12, None, None
    while offset + 8 <= len(raw):
        cid = raw[offset:offset + 4]
        size = struct.unpack("<I", raw[offset + 4:offset + 8])[0]
        if cid == b"fmt ":
            fmt_chunk = (raw[offset:offset + 8 + size], raw[offset + 8:offset + 8 + size])
        if cid == b"data":
            data = (offset + 8, size)
            break
        offset += 8 + size + (size & 1)
    if fmt_chunk is None or data is None:
        raise SystemExit("capture has no fmt/data chunk")

    tag, channels, rate, _, align, bits = struct.unpack("<HHIIHH", fmt_chunk[1][:16])
    print(f"--- OpenAL Soft capture: tag=0x{tag:04X} ch={channels} rate={rate} bits={bits} "
          f"subformat=0x{int.from_bytes(fmt_chunk[1][24:26], 'little'):04X}")

    start, size = data
    values = struct.unpack(f"<{size // 4}f", raw[start:start + size])
    frames = size // align

    best, best_amplitude = 0, 0.0
    for frame in range(0, frames - frames_wanted, frames_wanted):
        window = values[frame * channels:(frame + frames_wanted) * channels]
        amplitude = max(abs(v) for v in window)
        if amplitude > best_amplitude:
            best_amplitude, best = amplitude, frame

    window = values[best * channels:(best + frames_wanted) * channels]
    payload = struct.pack(f"<{len(window)}f", *window)
    body = b"WAVE" + fmt_chunk[0] + b"data" + struct.pack("<I", len(payload)) + payload
    fixture = b"RIFF" + struct.pack("<I", len(body)) + body

    show("alsoftCapture (OpenAL Soft's own writer, data truncated)", fixture,
         f"-> from frame {best}, peak {best_amplitude:.4f}")
    print("expected shorts:")
    print(", ".join(str(to_short(v)) for v in window))


# ---------------------------------------------------------------- part 3

def verify_writer_output(path: str) -> None:
    """Cross-implementation check for acceptance (c): read a file produced by
    the demo-side WavWriter with Python's stdlib `wave` and report what a
    foreign decoder sees. The suite verifies the header field-by-field; this
    proves a second implementation agrees (the PngWriter/PIL pattern of §36)."""
    with wave.open(path, "rb") as w:
        channels, width, rate, frames = (
            w.getnchannels(), w.getsampwidth(), w.getframerate(), w.getnframes())
        raw = w.readframes(frames)
    samples = struct.unpack(f"<{len(raw)//2}h", raw)
    print(f"--- stdlib `wave` read {path}: channels={channels} sampwidth={width} "
          f"rate={rate} frames={frames} comptype=NONE")
    print(f"    first samples: {samples[:8]}")
    print(f"    peak={max(abs(s) for s in samples) if samples else 0}")


if len(sys.argv) > 2 and sys.argv[1] == "--verify":
    verify_writer_output(sys.argv[2])
elif len(sys.argv) > 1 and sys.argv[1] != "--verify":
    extract_alsoft_fixture(sys.argv[1])
else:
    print("(pass an OpenAL Soft capture path to also emit the EXTENSIBLE-float fixture,")
    print(" or '--verify <wav>' to read a WavWriter-produced file with stdlib `wave`)")
