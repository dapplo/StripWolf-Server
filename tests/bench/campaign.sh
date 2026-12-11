#!/bin/sh
# The runs behind docs/benchmarks.md, one after the other; a run whose results/<label>.json exists is skipped, so the script can be
# started again after an interruption. BEFORE and AFTER are published StripWolf Server folders (before/after the optimisations).
#   BEFORE=/var/tmp/bench-bin/sw-before AFTER=/var/tmp/bench-bin/sw-after sh campaign.sh
set -u
cd "$(dirname "$0")"
LARGE=${LARGE:-/var/tmp/bench-lib-large}
SMALL=${SMALL:-/var/tmp/bench-lib-small}
JAR=${JAR:-/opt/komga/komga-1.30.2.jar}

run() {
    label=$1; shift
    if [ -f "results/$label.json" ]; then
        echo "skip $label"
        return
    fi
    python3 bench.py --label "$label" "$@" > "results/$label.out" 2>&1 || echo "FAILED $label (see results/$label.out)"
}

mkdir -p results
# small library: the iteration runs
run sw-before-small --server stripwolf --bin "$BEFORE/StripWolf.Server" --lib "$SMALL"
run sw-after-small --server stripwolf --bin "$AFTER/StripWolf.Server" --lib "$SMALL"
run komga-small --server komga --jar "$JAR" --lib "$SMALL"
# large library, defaults, every phase
run sw-before-large-1 --server stripwolf --bin "$BEFORE/StripWolf.Server" --lib "$LARGE"
run sw-after-large-1 --server stripwolf --bin "$AFTER/StripWolf.Server" --lib "$LARGE"
run komga-large-1 --server komga --jar "$JAR" --lib "$LARGE"
# second repetitions of the first scan
run sw-after-large-2 --server stripwolf --bin "$AFTER/StripWolf.Server" --lib "$LARGE" --phases first
run sw-before-large-2 --server stripwolf --bin "$BEFORE/StripWolf.Server" --lib "$LARGE" --phases first
run komga-large-2 --server komga --jar "$JAR" --lib "$LARGE" --phases first
# scan only (Komga does not convert), more image workers
run sw-after-large-noconvert --server stripwolf --bin "$AFTER/StripWolf.Server" --lib "$LARGE" --phases first --env StripWolf__ConvertOnScan=false
run sw-after-large-imageworkers4 --server stripwolf --bin "$AFTER/StripWolf.Server" --lib "$LARGE" --phases first --env StripWolf__ImageWorkers=4
# small NAS: two cores, a small Komga heap
run sw-after-large-2cores --server stripwolf --bin "$AFTER/StripWolf.Server" --lib "$LARGE" --phases first,rescan,mutate --taskset 0,1
run komga-large-2cores --server komga --jar "$JAR" --lib "$LARGE" --phases first,rescan,mutate --taskset 0,1
run komga-large-xmx512m --server komga --jar "$JAR" --lib "$LARGE" --phases first --xmx 512m
echo campaign done
