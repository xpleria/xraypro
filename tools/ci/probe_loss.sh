#!/usr/bin/env bash
# Throwaway: runs all tests several times as the build does, and shows what the failed wait saw as a notice of the run.
set -u
export XRAYPRO_PROBE="$PWD/probe-out"
mkdir -p "$XRAYPRO_PROBE"
bad=0
for i in $(seq 1 "$1"); do
  dotnet test --solution Xpleria.Xraypro.slnx -c Release --no-build > "run$i.log" 2>&1 && continue
  bad=$((bad + 1))
  names=$(grep -E '^ *failed [A-Za-z_]+\.' "run$i.log" | sed -E 's/^ *failed ([A-Za-z_]+\.)*([A-Za-z_]+\.[A-Za-z_]+)/\2/' | tr -d '\r' | tr '\n' ';')
  echo "::warning title=Run $i::${names:0:1500}"
done
for file in "$XRAYPRO_PROBE"/*.txt; do
  [ -f "$file" ] && echo "::error title=Failed wait::$(tr -d '\r' < "$file" | tr '\n' ' ' | cut -c1-3500)"
done
echo "::notice title=Runs::$1 runs, $bad with a failure"
