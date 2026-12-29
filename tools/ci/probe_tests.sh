#!/usr/bin/env bash
# Throwaway: repeats all card tests among all others, as the build runs them, for so many minutes, and shows every failure.
set -u
stop=$((SECONDS + 60 * $1))
leave=()
[ "$2" = without ] && leave=(--filter-not-class Xpleria.Xraypro.Sar.Gpu.Tests.DriverHangTests)
export PROBE_LATE_LOG="$PWD/late.log"
rounds=0; good=0; bad=0; missing=0
# The log has colours between the name and the result.
results() { sed 's/\x1b\[[0-9;]*m//g' "$log" | grep -oE "Sar\.Gpu\.Tests\.dll \(net[0-9.]+\|x64\) ($1)" | sort -u | wc -l; }
while [ "$SECONDS" -lt "$stop" ]; do
  rounds=$((rounds + 1))
  log="run$rounds.log"
  start=$SECONDS
  dotnet test --solution Xpleria.Xraypro.slnx -c Release --no-build "${leave[@]}" > "$log" 2>&1 &
  while true; do
    sleep 2
    ends=$(results 'passed|failed')
    [ "$ends" -ge 2 ] && break
    [ $((SECONDS - start)) -gt 600 ] && break
    kill -0 $! 2> /dev/null || break
  done
  passed=$(results passed)
  failed=$(results failed)
  good=$((good + passed)); bad=$((bad + failed)); missing=$((missing + 2 - passed - failed))
  if [ $((passed + failed)) -lt 2 ] || [ "$failed" -gt 0 ]; then
    echo "round $rounds, after $((SECONDS - start)) s:"
    bash tools/ci/annotate_failures.sh "$log"
  fi
  echo "round $rounds: $passed passed, $failed failed after $((SECONDS - start)) s"
  taskkill //F //FI "IMAGENAME eq Xpleria.Xraypro*" > /dev/null 2>&1
  taskkill //F //IM dotnet.exe > /dev/null 2>&1
  wait
done
echo "::notice title=Repeats::$2, $rounds rounds: $good good, $bad failed, $missing without a result"
cat late.log.* > all.log 2> /dev/null
echo "::notice title=Images::$(wc -l < all.log) images, over 2 s: $(awk '$5 > 2' all.log | wc -l), over 5 s: $(awk '$5 > 5' all.log | wc -l), over 10 s: $(awk '$5 > 10' all.log | wc -l)"
# A note holds a few thousand characters, so the slowest ones each get their own.
awk '$5 > 5' all.log | sort -k5,5 -rn | head -8 | while IFS= read -r one; do echo "::notice title=Late::$one"; done
[ "$good" -gt 0 ] && [ $((bad + missing)) -eq 0 ]
