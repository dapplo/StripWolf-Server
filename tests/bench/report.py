#!/usr/bin/env python3
"""Prints Markdown tables from results/*.json and draws the first-scan chart.

    python3 report.py                       # tables of every result
    python3 report.py --chart out.png --chart-runs komga-large-1,sw-after-large-1
"""

import argparse
import glob
import json
import os

HERE = os.path.dirname(os.path.abspath(__file__))


def load():
    runs = {}
    for path in sorted(glob.glob(os.path.join(HERE, "results", "*.json"))):
        with open(path) as f:
            run = json.load(f)
        runs[run["label"]] = run
    return runs


def value(phase, key, unit=""):
    v = phase.get(key) if phase else None
    return "" if v is None else f"{v}{unit}"


def tables(runs):
    print("| Run | Startup (s) | Idle RSS (MiB) | First scan wall (s) | CPU (s) | Peak RSS (MiB) | RSS settled (MiB) | Read (MiB) | Data dir (MiB) |")
    print("|---|---|---|---|---|---|---|---|---|")
    for label, run in runs.items():
        p = run["phases"]
        first = p.get("first_scan", {})
        print(f"| {label} | {value(p.get('startup'), 'wall_s')} | {value(p.get('startup'), 'idle_rss_mib')} | {value(first, 'wall_s')} | "
              f"{value(first, 'cpu_s')} | {value(first, 'vmhwm_mib')} | {value(first, 'rss_settled_mib')} | {value(first, 'read_mib')} | "
              f"{run.get('data_after_first_scan', {}).get('total_mib', '')} |")
    print()
    print("| Run | Rescan unchanged wall (s) | CPU (s) | Rescan 1 % changed wall (s) | CPU (s) | Peak RSS (MiB) |")
    print("|---|---|---|---|---|---|")
    for label, run in runs.items():
        p = run["phases"]
        print(f"| {label} | {value(p.get('rescan_unchanged'), 'wall_s')} | {value(p.get('rescan_unchanged'), 'cpu_s')} | "
              f"{value(p.get('rescan_changed'), 'wall_s')} | {value(p.get('rescan_changed'), 'cpu_s')} | {value(p.get('rescan_changed'), 'peak_rss_mib')} |")
    print()
    print("| Run | Series page p50/p95 (ms) | Page image p50/p95 (ms) | Thumbnail p50/p95 (ms) |")
    print("|---|---|---|---|")
    for label, run in runs.items():
        lat = run.get("latency")
        if not lat:
            continue
        cells = [f"{lat[k]['p50_ms']} / {lat[k]['p95_ms']}" for k in ("series_list_page", "book_page_image", "book_thumbnail")]
        print(f"| {label} | " + " | ".join(cells) + " |")


def chart(runs, labels, names, path):
    import matplotlib

    matplotlib.use("Agg")
    import matplotlib.pyplot as plt

    selected = [runs[label] for label in labels]
    metrics = [
        ("Wall time (s)", lambda r: r["phases"]["first_scan"]["wall_s"]),
        ("CPU time (s)", lambda r: r["phases"]["first_scan"]["cpu_s"]),
        ("Peak memory, RSS (MiB)", lambda r: r["phases"]["first_scan"]["vmhwm_mib"]),
    ]
    books = selected[0]["libinfo"]
    total = books["cbz"] + books["pdf"] + books["epub_comic"] + books["epub_text"]
    fig, axes = plt.subplots(1, 3, figsize=(11, 4.4))
    colors = ["#8c8c8c", "#2a6fb0", "#6aa84f", "#c27c0e"]
    for ax, (title, get) in zip(axes, metrics):
        values = [get(r) for r in selected]
        bars = ax.bar(range(len(values)), values, color=colors[: len(values)])
        ax.set_title(title, fontsize=11)
        ax.set_xticks([])
        ax.spines[["top", "right"]].set_visible(False)
        top = max(values)
        for bar, v in zip(bars, values):
            ax.text(bar.get_x() + bar.get_width() / 2, bar.get_height() + top * 0.01, f"{v:,.0f}", ha="center", va="bottom", fontsize=9)
        ax.set_ylim(0, top * 1.15)
    fig.suptitle(f"First full scan of {total:,} books (~15 GB): Komga 1.30.2 vs StripWolf Server, 4 cores (lower is better)", fontsize=11)
    # the run names go into one legend under the panels: as tick labels they overlap
    handles = [plt.Rectangle((0, 0), 1, 1, color=c) for c in colors[: len(names)]]
    fig.legend(handles, names, loc="lower center", ncol=min(len(names), 2), fontsize=9, frameon=False)
    fig.tight_layout(rect=(0, 0.14, 1, 1))
    fig.savefig(path, dpi=150)
    print(f"chart written to {path}")


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--chart")
    parser.add_argument("--chart-runs", help="comma-separated labels")
    parser.add_argument("--chart-names", help="comma-separated bar names")
    args = parser.parse_args()
    runs = load()
    tables(runs)
    if args.chart:
        labels = args.chart_runs.split(",")
        chart(runs, labels, args.chart_names.split(",") if args.chart_names else labels, args.chart)


if __name__ == "__main__":
    main()
