#!/usr/bin/env python3
"""Sequential final performance evidence, with binary hashes and failure logs.

Defaults: 60 seconds x 3 runs per matrix condition (33 minutes headless,
39 minutes windowed). Use --seconds 2 --runs 1 for a functional smoke check.
Headless samples are simulation timings; only --window measures frames/GPU.
"""
import argparse
import hashlib
import json
import math
from datetime import datetime, timezone
from pathlib import Path
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--window", action="store_true")
    parser.add_argument("--no-build", action="store_true")
    parser.add_argument("--seconds", type=float, default=60)
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--output", type=Path, default=ROOT / "docs/performance/final-validation")
    args = parser.parse_args()
    if not math.isfinite(args.seconds) or not 0 < args.seconds <= 3600 or not 1 <= args.runs <= 100:
        parser.error("seconds must be in (0, 3600], runs in [1, 100]")
    output = args.output.resolve()
    output.mkdir(parents=True, exist_ok=True)
    if any(output.iterdir()):
        parser.error("Use an empty output directory to preserve previous evidence.")

    manifest = {"startedAtUtc": datetime.now(timezone.utc).isoformat(),
                "mode": "window" if args.window else "headless", "seconds": args.seconds,
                "runs": args.runs, "complete": False, "commands": [], "assemblySha256": {},
                "note": "Sequential captures. No forced GC or discarded outliers. Headless timing is not frame-rate acceptance. Run without competing builds/tests."}
    manifest_path = output / "manifest.json"

    def record():
        manifest_path.write_text(json.dumps(manifest, indent=2) + "\n")

    def run(label, command):
        print(f"Capturing {label}", flush=True)
        entry = {"label": label, "command": command, "complete": False}
        manifest["commands"].append(entry)
        record()
        start = time.monotonic()
        with (output / f"{label}.log").open("w") as log:
            result = subprocess.run(command, cwd=ROOT, stdout=log, stderr=subprocess.STDOUT)
        entry.update(elapsedSeconds=time.monotonic() - start, exitCode=result.returncode,
                     complete=result.returncode == 0)
        record()
        if result.returncode:
            raise RuntimeError(f"{label} failed; see {output / (label + '.log')}")

    record()
    if not args.no_build:
        run("build", ["dotnet", "build", "SpaceProgram.slnx", "-c", "Release", "--no-restore",
                      "--nologo", "-m:1", "-nodeReuse:false", "-p:UseSharedCompilation=false"])
    binaries = {p: ROOT / f"demos/Demo.Phase{p}/bin/Release/net10.0/Demo.Phase{p}.dll"
                for p in ["13b", "13c", "13d"]}
    for phase, binary in binaries.items():
        for name in [binary.name, "Engine.Sim.dll", "Engine.Rendering.dll", "Engine.Platform.dll"]:
            path = binary.parent / name
            manifest["assemblySha256"][str(path.relative_to(ROOT))] = hashlib.sha256(path.read_bytes()).hexdigest()
    record()

    if not args.window:
        for phase in ["13c", "13d"]:
            run(f"verify-{phase}", ["dotnet", str(binaries[phase]), "--verify", str(output / f"verify-{phase}.json")])
        run("validation", ["dotnet", str(binaries["13d"]), "--profile-validation", str(output / "validation.json")])
        for i in range(1, 4):
            for label, flag in [("transactions", "--profile-transactions"), ("events", "--profile-events"),
                                ("reload-cold", "--profile-reload"), ("reload-prepared", "--profile-reload-prepared")]:
                name = f"{label}-{i}"
                run(name, ["dotnet", str(binaries["13d"]), flag, str(output / f"{name}.json")])

    command = [sys.executable, str(ROOT / "tools/capture_phase13b.py"), "--no-build",
               "--seconds", str(args.seconds), "--runs", str(args.runs), "--output", str(output / "matrix")]
    if args.window:
        command.append("--window")
    run("matrix", command)
    if args.window:
        for label, flag in [("authored-cold", "--benchmark-window-cold"), ("authored-prepared", "--benchmark-window")]:
            run(label, ["dotnet", str(binaries["13d"]), flag, str(args.seconds), str(args.runs), str(output / f"{label}.json")])
    manifest["complete"] = True
    manifest["finishedAtUtc"] = datetime.now(timezone.utc).isoformat()
    record()
    print(f"Final captures complete: {output}", flush=True)


if __name__ == "__main__":
    main()
