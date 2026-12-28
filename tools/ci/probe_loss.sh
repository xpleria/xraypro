#!/usr/bin/env bash
# Throwaway: repeats one test among all others, as the build runs it, for so many minutes, and shows every result at once.
set -u
shopt -s nullglob
stop=$((SECONDS + 60 * $1))
rounds=0; good=0; bad=0; missing=0
while [ "$SECONDS" -lt "$stop" ]; do
  rounds=$((rounds + 1))
  folder="$PWD/probe-out/$rounds"
  mkdir -p "$folder"
  start=$SECONDS
  XRAYPRO_PROBE="$folder" dotnet test --solution Xpleria.Xraypro.slnx -c Release --no-build > "run$rounds.log" 2>&1 &
  while true; do
    sleep 2
    ends=("$folder"/end-*.txt)
    [ "${#ends[@]}" -ge 2 ] && break
    [ $((SECONDS - start)) -gt 600 ] && break
    kill -0 $! 2> /dev/null || break
  done
  ends=("$folder"/end-*.txt)
  missing=$((missing + 2 - ${#ends[@]}))
  for file in "${ends[@]}"; do
    if [ "$(cat "$file")" = ok ]; then
      good=$((good + 1))
    else
      bad=$((bad + 1))
      echo "::error title=Round $rounds, $(basename "$file" | cut -c1-6), after $((SECONDS - start)) s::$(tr -d '\r' < "$file" | tr '\n' ' ' | cut -c1-3500)"
    fi
  done
  echo "round $rounds: ${#ends[@]} ends after $((SECONDS - start)) s"
  taskkill //F //FI "IMAGENAME eq Xpleria.Xraypro*" > /dev/null 2>&1
  taskkill //F //IM dotnet.exe > /dev/null 2>&1
  wait
done
echo "::notice title=Repeats::$rounds rounds: $good good, $bad failed, $missing without a result"
exit 0
