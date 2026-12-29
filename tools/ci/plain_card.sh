#!/usr/bin/env bash
# Throwaway: builds the plain card program outside the solution and proves it on the software card, with Vulkan's rule checker.
set -u
folder="${RUNNER_TEMP:?}/plain"
cp -r tools/ci/plain "$folder"
cd "$folder" || exit 1

note() { # level, title, text
  local text=${3:0:60000}
  text=${text//'%'/%25}
  echo "::$1 title=$2::${text//$'\n'/%0A}"
}

for shader in plain tree; do
  glslangValidator --target-env vulkan1.2 -g0 -V $shader.comp -o $shader.comp.spv > shader.log 2>&1 \
    || { note error "Shader $shader" "$(cat shader.log)"; exit 1; }
  note notice "Shader $shader, gzip and base64" "$(gzip -9n < $shader.comp.spv | base64 -w 0)"
done

dotnet build Plain.csproj -c Release -o out > build.log 2>&1 \
  || { note error "Build" "$(grep -E 'error|warn' build.log | sort -u | head -n 40)"; exit 1; }

export PLAIN_BATCHES=24
failed=0
run() { # title, expected exit code, arguments
  local title=$1 expected=$2 code level=notice
  shift 2
  timeout 300 ./out/Plain "$@" llvmpipe > run.log 2>&1
  code=$?
  local rules
  rules=$(grep -A 3 -E 'Validation (Error|Warning)|VUID-|UNASSIGNED-|SYNC-HAZARD' run.log | head -n 30)
  if [ $code -ne "$expected" ] || [ -n "$rules" ]; then
    level=error
    failed=1
  fi
  note $level "$title" "exit $code, expected $expected
$rules
$(grep -v 'LAYER:' run.log | cut -c1-600 | tail -n 25)"
}

run "plain" 0 plain 2 0.1 4 8
run "tree" 0 tree 2 0.1 4 8
PLAIN_SPOIL=30 run "plain with a wrong bit" 8 plain 2 0.1 4 8
PLAIN_SPOIL=30 run "tree with a wrong bit" 8 tree 2 0.1 4 8

export VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation VK_LOADER_DEBUG=layer
export VK_LAYER_ENABLES=VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT VK_LAYER_VALIDATE_SYNC=1
export VK_LAYER_DISABLES=VALIDATION_CHECK_DISABLE_SYNCHRONIZATION_VALIDATION_QUEUE_SUBMIT
run "tree, rule checker" 0 tree 2 0.1 4 8
grep -q 'Insert instance layer.*VK_LAYER_KHRONOS_validation' run.log || { note error "Rule checker missing" "$(tail -n 5 run.log)"; failed=1; }
run "plain, rule checker" 0 plain 2 0.1 4 8
exit $failed
