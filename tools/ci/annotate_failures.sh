#!/usr/bin/env bash
# Shows the failed tests of a log, or the errors of a build, as an annotation of the GitHub run, readable without a login.
# Usage: annotate_failures.sh <log of dotnet build or dotnet test>
set -u
log="${1:?log file}"
[ -f "$log" ] || exit 0
clean=$(sed -e 's/\x1b\[[0-9;]*m//g' -e 's/\r$//' "$log")
found=$(grep -A 14 -E '^ *failed [A-Za-z_]+\.' <<<"$clean" | grep -vE '^ *at (Xunit|System)\.')
title="Failed tests"
if [ -z "$found" ]; then
  # Each error once, without the folder of the machine and the project at the end.
  found=$(grep -E '(: | )error [A-Za-z]+[0-9]+: ' <<<"$clean" | sed -E -e 's/ \[[^]]*\]$//' -e 's#^[^ ]*[/\\](src|tests|benchmarks)[/\\]#\1/#' | sort -u)
  [ -z "$found" ] || title="Build errors"
fi
[ -n "$found" ] || found=$(tail -n 30 <<<"$clean")
# All names first, because the text is cut below.
names=$(grep -E '^ *failed [A-Za-z_]+\.' <<<"$clean" | sed -E 's/^ *failed ([A-Za-z_]+\.)*([A-Za-z_]+\.[A-Za-z_]+)/\2/')
found="$names"$'\n'"$found"
found=${found:0:3500}
found=${found//'%'/%25}
found=${found//$'\n'/%0A}
echo "::error title=$title::$found"
