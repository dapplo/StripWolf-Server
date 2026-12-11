#!/usr/bin/env python3
"""Breaks a process's memory down by mapping (from /proc/<pid>/smaps): binary, GC heap, native heap, stacks, libraries.

    python3 memmap.py <pid>            # table
    python3 memmap.py <pid> --json     # one JSON object (used by bench.py)

Groups (Linux, a Native AOT StripWolf Server; heuristics, see classify()):
- binary code (file), binary data (file): the executable's own pages; code and read-only data are clean and shared with the
  page cache (the kernel can drop them and read them again)
- binary .bss/.hydrated: the anonymous pages right after the executable: .bss and Native AOT's .hydrated section (runtime data
  structures such as method tables, expanded from a compressed form at startup)
- libpdfium, libe_sqlite3, system .so: shared libraries
- files: other file-backed mappings
- GC heap: anonymous mappings inside the .NET GC's reservation (one contiguous range of gigabytes; only touched pages count)
- native heap: [heap] and glibc malloc arenas (64 MiB aligned, the unused rest reserved)
- stacks: [stack] and thread stacks (anonymous mappings right above a guard page)
- anon other: everything else that is anonymous
"""
import json
import os
import re
import sys

FIELDS = ("Rss", "Pss", "Private_Dirty", "Private_Clean", "Shared_Clean", "Shared_Dirty", "Anonymous", "Swap")


def read_smaps(pid):
    maps, current = [], None
    header = re.compile(r"^([0-9a-f]+)-([0-9a-f]+) (\S+) (\S+) (\S+) (\d+)\s*(.*)$")
    with open(f"/proc/{pid}/smaps") as f:
        for line in f:
            m = header.match(line)
            if m:
                current = {"start": int(m.group(1), 16), "end": int(m.group(2), 16), "perms": m.group(3),
                           "inode": int(m.group(6)), "path": m.group(7).strip()}
                for key in FIELDS:
                    current[key] = 0
                maps.append(current)
                continue
            key, _, rest = line.partition(":")
            if key in FIELDS and current is not None:
                current[key] = int(rest.split()[0])
    return maps


def classify(maps, exe):
    """Assigns a group to every mapping (heuristics for Linux/glibc and the .NET GC with regions)"""
    for m in maps:
        path = m["path"]
        if exe and path == exe:
            m["group"] = "binary data (file)" if "w" in m["perms"] else "binary code (file)"
        elif "libpdfium" in path:
            m["group"] = "libpdfium"
        elif "libe_sqlite3" in path:
            m["group"] = "libe_sqlite3"
        elif ".so" in path:
            m["group"] = "system .so"
        elif path == "[heap]":
            m["group"] = "native heap"
        elif path.startswith("[stack"):
            m["group"] = "stacks"
        elif path.startswith("["):
            m["group"] = "kernel"
        elif path:
            m["group"] = "files"
        elif m["perms"].startswith("---"):
            m["group"] = "reserved"
        else:
            m["group"] = None
    # the GC heap: every anonymous mapping of a contiguous anonymous run of at least 1 GiB (its region reservation)
    run = []
    for m in maps + [{"path": "x", "start": -1, "end": -1}]:
        if m["path"] == "" and run and run[-1]["end"] == m["start"]:
            run.append(m)
            continue
        if run and run[-1]["end"] - run[0]["start"] >= 2**30:
            for r in run:
                if r["group"] is None:
                    r["group"] = "GC heap"
        run = [m] if m["path"] == "" else []
    for i, m in enumerate(maps):
        if m["group"] is not None:
            continue
        size = m["end"] - m["start"]
        prev = maps[i - 1] if i > 0 else None
        nxt = maps[i + 1] if i + 1 < len(maps) else None
        if prev is not None and prev["end"] == m["start"] and prev["group"] == "binary data (file)":
            # .bss and Native AOT's .hydrated section (runtime data structures written at startup)
            m["group"] = "binary .bss/.hydrated"
        elif prev is not None and prev["group"] == "reserved" and prev["end"] == m["start"] and prev["end"] - prev["start"] in (4096, 65536) \
                and 64 * 1024 <= size <= 32 * 2**20:
            m["group"] = "stacks"
        elif nxt is not None and nxt["group"] == "reserved" and nxt["start"] == m["end"] and m["start"] % (64 * 2**20) == 0 \
                and size + nxt["end"] - nxt["start"] == 64 * 2**20:
            m["group"] = "native heap"
        else:
            m["group"] = "anon other"
    return maps


def summarize(pid):
    try:
        exe = os.readlink(f"/proc/{pid}/exe")
    except OSError:
        exe = ""
    maps = classify(read_smaps(pid), exe)
    groups = {}
    for m in maps:
        g = groups.setdefault(m["group"], {key: 0 for key in FIELDS} | {"mappings": 0})
        g["mappings"] += 1
        for key in FIELDS:
            g[key] += m[key]
    groups.pop("reserved", None)
    total = {key: sum(g[key] for g in groups.values()) for key in FIELDS}
    threads = None
    with open(f"/proc/{pid}/status") as f:
        for line in f:
            if line.startswith("Threads:"):
                threads = int(line.split()[1])
    return {"groups": groups, "total": total, "threads": threads}


def main():
    pid = int(sys.argv[1])
    summary = summarize(pid)
    if "--json" in sys.argv:
        print(json.dumps({k: ({g: {f: round(v / 1024, 1) if f != "mappings" else v for f, v in d.items()} for g, d in summary["groups"].items()}
                              if k == "groups" else summary[k]) for k in summary}))
        return
    print(f"{'group':22} {'RSS':>8} {'PSS':>8} {'PrivDirty':>9} {'PrivClean':>9} {'ShClean':>8} {'maps':>5}   (MiB), threads {summary['threads']}")
    for name, g in sorted(summary["groups"].items(), key=lambda kv: -kv[1]["Rss"]):
        print(f"{name:22} {g['Rss']/1024:8.1f} {g['Pss']/1024:8.1f} {g['Private_Dirty']/1024:9.1f} {g['Private_Clean']/1024:9.1f} {g['Shared_Clean']/1024:8.1f} {g['mappings']:5}")
    t = summary["total"]
    print(f"{'total':22} {t['Rss']/1024:8.1f} {t['Pss']/1024:8.1f} {t['Private_Dirty']/1024:9.1f} {t['Private_Clean']/1024:9.1f} {t['Shared_Clean']/1024:8.1f}")


if __name__ == "__main__":
    main()
