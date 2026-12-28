#!/usr/bin/env bash
# Runs the tests under the rule checker: as they are, several times, and with deliberate faults that it must find.
set -u
os=$1
program=tests/Xpleria.Xraypro.Sar.Gpu.Tests/bin/Release/net10.0/Xpleria.Xraypro.Sar.Gpu.Tests
export XRAYPRO_TEST_CARD=software VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation VK_LOADER_DEBUG=layer
export VK_LAYER_ENABLES=VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT
export VK_LAYER_VALIDATE_SYNC=1 VK_VALIDATION_VALIDATE_SYNC=1
# Newer versions leave what shaders read and write out of the comparison unless told otherwise.
export VK_LAYER_SYNCVAL_SHADER_ACCESSES_HEURISTIC=1 VK_LAYER_SYNCVAL_SUBMIT_TIME_VALIDATION=1
off=VALIDATION_CHECK_DISABLE_SYNCHRONIZATION_VALIDATION_QUEUE_SUBMIT
results="$(dpkg-query -W mesa-vulkan-drivers vulkan-validationlayers)"$'\n'
sample=""

run() { # name, extra arguments of the tests
  local name=$1
  shift
  timeout 600 "$program" "$@" > run.log 2>&1
  local code=$?
  local loaded=no
  grep -q 'Insert instance layer.*VK_LAYER_KHRONOS_validation' run.log && loaded=yes
  local hazards submit rules
  hazards=$(grep -cE 'SYNC-HAZARD' run.log)
  submit=$(grep -E 'vkQueueSubmit' run.log | grep -cE 'SYNC-HAZARD|hazard')
  rules=$(grep -cE 'VUID-|UNASSIGNED-' run.log)
  results+="$name: exit $code, checker loaded $loaded, hazards $hazards (when handing over $submit), other rules $rules"$'\n'
  results+="    $(grep -E 'total|Total' run.log | tail -n 1 | cut -c1-200)"$'\n'
  if [ "$hazards" -gt 0 ] || [ "$rules" -gt 0 ] || [ "$code" -ne 0 ]; then
    sample+="== $name"$'\n'"$(grep -E 'SYNC-HAZARD|hazard detected|VUID-|UNASSIGNED-|FAIL|failed' run.log | cut -c1-420 | awk '!seen[substr($0,1,60)]++' | head -n 3)"$'\n'
  fi
}

for i in 1 2 3 4 5 6; do run "as it is, everything compared, $i"; done
VK_LAYER_DISABLES=$off VK_LAYER_SYNCVAL_SUBMIT_TIME_VALIDATION=0 run "as it is, submissions not compared"
only=(-class Xpleria.Xraypro.Sar.Gpu.Tests.CardTests)
XRAYPRO_CONTROL=wait run "control without waiting, everything compared" "${only[@]}"
XRAYPRO_CONTROL=barrier run "control without barrier, everything compared" "${only[@]}"
XRAYPRO_CONTROL=barrier VK_LAYER_DISABLES=$off VK_LAYER_SYNCVAL_SUBMIT_TIME_VALIDATION=0 run "control without barrier, submissions not compared" "${only[@]}"

note() { # title, text
  local text=${2:0:3800}
  text=${text//'%'/%25}
  echo "::notice title=$1::${text//$'\n'/%0A}"
}
note "Results $os" "$results"
note "Reports $os" "$sample"
