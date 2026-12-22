#!/usr/bin/env python3
"""Sequential Release captures; never run competing scenes in parallel.

Full matrix: python3 tools/capture_phase13b.py --window
Quick functional check (not acceptance): add --seconds 2 --runs 1.
Each report records effective warp; a requested million does not bypass caps.
"""
import argparse
import json
from pathlib import Path
import subprocess

ROOT = Path(__file__).resolve().parents[1]
MATRIX = [("orbit", 1), ("orbit", 100), ("orbit", 1000000),
          ("ring", 1), ("ring", 100), ("ring", 1000000),
          ("disruption", 1), ("meteor", 100), ("terrain", 1),
          ("aftermath", 1000000), ("reload", 100)]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--window", action="store_true")
    parser.add_argument("--no-build", action="store_true", help="Use existing Release binaries")
    parser.add_argument("--resume", action="store_true", help="Keep completed reports with matching capture parameters")
    parser.add_argument("--seconds", type=float, default=60)
    parser.add_argument("--runs", type=int, default=3)
    parser.add_argument("--output", type=Path, default=ROOT / "docs/performance/final")
    parser.add_argument("--scene", choices=sorted({s for s, _ in MATRIX}))
    args = parser.parse_args()
    args.output.mkdir(parents=True, exist_ok=True)
    if not args.no_build:
        subprocess.run(["dotnet", "build", "demos/Demo.Phase13b", "-c", "Release", "--nologo", "--verbosity", "quiet",
                        "-m:1", "-nodeReuse:false", "-p:UseSharedCompilation=false"], cwd=ROOT, check=True)
    binary = ROOT / "demos/Demo.Phase13b/bin/Release/net10.0/Demo.Phase13b.dll"
    mode = "window" if args.window else "headless"
    for scene, warp in MATRIX:
        if args.scene and args.scene != scene:
            continue
        output = args.output.resolve() / f"{mode}-{scene}-{warp}.json"
        if args.resume and output.exists():
            previous = json.loads(output.read_text())
            if (previous.get("scene") == scene and previous.get("mode") == mode
                    and previous.get("seconds") == args.seconds and previous.get("runs") == args.runs
                    and previous.get("requestedWarp") == warp
                    and len(previous.get("results", [])) == args.runs):
                print(f"Keeping completed report: {output.name}", flush=True)
                continue
        print(f"Capturing {mode} {scene} requested warp {warp}", flush=True)
        subprocess.run(["dotnet", str(binary), "--benchmark-window" if args.window else "--benchmark",
                        scene, str(args.seconds), str(args.runs), str(warp), str(output)], cwd=ROOT, check=True)


if __name__ == "__main__":
    main()
