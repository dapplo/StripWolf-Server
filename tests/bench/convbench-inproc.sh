#!/bin/sh
# Runs every scenario of the in-process conversion benchmark (ConvBench) in a process of its own, so the peak RSS of one does not
# carry over into the next. Usage: convbench-inproc.sh <ConvBench.dll> <inputs> [scenario ...]
dll=$1; inputs=$2; shift 2
scenarios=${*:-cover png jpeg webp pdf-render pdf-text pdf-passthrough open-zip solid-7z}
for scenario in $scenarios; do
    dotnet "$dll" "$inputs" "$scenario" | grep '"scenario"'
done
