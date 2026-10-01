#!/usr/bin/env python3
"""Summarize complete graphical captures without hiding worst frames."""
import argparse
import json
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("directory", type=Path)
    parser.add_argument("--output", type=Path)
    args = parser.parse_args()
    lines = ["| Condition | Runs × seconds | Frame p95 range (ms) | Worst p99 (ms) | Worst frame (ms) | >50 ms frames | CPU sim p95 max (ms) | GPU p95 max (ms) |",
             "| --- | --- | --- | --- | --- | --- | --- | --- |"]
    failures = []
    for path in sorted(args.directory.glob("*.json")):
        data = json.loads(path.read_text())
        if "results" not in data or "seconds" not in data:
            continue
        results = data["results"]
        if len(results) != data["runs"] or not results:
            raise ValueError(f"Incomplete capture: {path}")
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
        raise ValueError("No graphical captures found.")
    lines += ["", "Steady-frame target failures: " + (", ".join(failures) or "none in these captures") + ".",
              "Hitches remain listed separately. Percentiles are histogram upper bounds (2% bins); development hardware is not a minimum-spec certification.", ""]
    result = "\n".join(lines)
    if args.output:
        args.output.write_text(result)
    print(result)


if __name__ == "__main__":
    main()
