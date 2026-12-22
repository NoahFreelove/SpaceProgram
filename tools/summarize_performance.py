#!/usr/bin/env python3
"""Summarize complete captures without hiding maxima or confusing CPU with frames."""
import argparse
import json
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--output", type=Path)
    parser.add_argument("--headless", action="store_true", help="Summarize CPU Advance timings instead of graphical frames")
    args = parser.parse_args()
    lines = ["| Condition | Runs × seconds | Frame p95 range (ms) | Worst p99 (ms) | Worst frame (ms) | >50 ms frames | CPU sim p95 max (ms) | GPU p95 max (ms) |",
             "| --- | --- | --- | --- | --- | --- | --- | --- |"]
    failures = []
    if args.headless:
        lines = ["| Condition | Runs × seconds | CPU sim p95 range (ms) | Worst p99 (ms) | Worst call (ms) | >50 ms calls | Effective ticks/call range |",
                 "| --- | --- | --- | --- | --- | --- | --- |"]
    for path in sorted(args.directory.glob("*.json")):
        data = json.loads(path.read_text())
        if "results" not in data or "seconds" not in data:
            continue
        if (data.get("mode") == "headless") != args.headless:
            continue
        results = data["results"]
        if len(results) != data["runs"] or not results:
            raise ValueError(f"Incomplete capture: {path}")
        if any(r["elapsedSeconds"] < data["seconds"] for r in results):
            raise ValueError(f"Short capture: {path}")
        if args.headless:
            cpu = [r["simulationCallMs"]["p95"] for r in results]
            p99 = max(r["simulationCallMs"]["p99"] for r in results)
            maximum = max(r["simulationCallMs"]["max"] for r in results)
            hitches = (sum(r["simulationCallsOver50Ms"] for r in results)
                       if all("simulationCallsOver50Ms" in r for r in results) else "unrecorded")
            low = min(r["effectiveWarpMin"] for r in results)
            high = max(r["effectiveWarpMax"] for r in results)
            lines.append(f"| {path.stem} | {data['runs']} × {data['seconds']} | {min(cpu):.3f}–{max(cpu):.3f} | {p99:.3f} | {maximum:.3f} | {hitches} | {low}–{high} |")
            continue
        p95 = [r["frameMs"]["p95"] for r in results]
        p99 = max(r["frameMs"]["p99"] for r in results)
        maximum = max(r["frameMs"]["max"] for r in results)
        hitches = sum(r.get("framesOver50Ms", r["frameMs"].get("over50Ms", 0)) for r in results)
        cpu = max(r["simulationCallMs"]["p95"] for r in results)
        gpu = max(r["gpuMs"]["p95"] for r in results)
        lines.append(f"| {path.stem} | {data['runs']} × {data['seconds']} | {min(p95):.2f}–{max(p95):.2f} | {p99:.2f} | {maximum:.2f} | {hitches} | {cpu:.3f} | {gpu:.3f} |")
        if max(p95) > 16.7 or p99 > 33.3:
            failures.append(path.stem)
    if len(lines) == 2:
        raise ValueError("No matching captures found.")
    if args.headless:
        lines += ["", "Headless simulation-call timings exclude rendering, GPU and presentation. They do not establish frame-rate acceptance.", ""]
    else:
        lines += ["", "Steady-frame target failures: " + (", ".join(failures) or "none in these captures") + ".",
                  "Hitches remain listed separately. Percentiles are histogram upper bounds (2% bins); development hardware is not a minimum-spec certification.", ""]
    result = "\n".join(lines)
    if args.output:
        args.output.write_text(result)
    print(result)


if __name__ == "__main__":
    main()
