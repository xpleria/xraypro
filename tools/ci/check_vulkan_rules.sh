#!/usr/bin/env bash
# Runs the tests on the software card under Vulkan's rule checker and fails if it reports anything, or was not there.
# Usage: check_vulkan_rules.sh <test program>
set -u
program="${1:?test program}"
export XRAYPRO_TEST_CARD=software
export VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation
export VK_LOADER_DEBUG=layer
# Missing barriers are looked for only on request; older and newer versions of the layer have different names for it.
# The pinned version does not follow the semaphores between queues. The tests with the simulated driver look at those.
export VK_LAYER_ENABLES=VK_VALIDATION_FEATURE_ENABLE_SYNCHRONIZATION_VALIDATION_EXT
export VK_LAYER_VALIDATE_SYNC=1
# The pinned version reports false hazards between two submissions if one thread waits for its fence while another hands
# work over: https://github.com/KhronosGroup/Vulkan-ValidationLayers/issues/7250, corrected in March 2024. So only the
# comparison between submissions is off. Barriers within one are still checked, and everything else as well.
# Take this line out with a newer version.
export VK_LAYER_DISABLES=VALIDATION_CHECK_DISABLE_SYNCHRONIZATION_VALIDATION_QUEUE_SUBMIT
"$program" > rules.log 2>&1
code=$?

stop() { # title, text
  local text=${2:0:3500}
  text=${text//'%'/%25}
  echo "::error title=$1::${text//$'\n'/%0A}"
  exit 1
}

grep -q 'Insert instance layer.*VK_LAYER_KHRONOS_validation' rules.log || stop "Rule checker missing" "$(tail -n 20 rules.log)"
found=$(grep -A 3 -E 'Validation (Error|Warning)|VUID-|UNASSIGNED-|SYNC-HAZARD' rules.log | head -n 40)
[ -z "$found" ] || stop "Vulkan's rules broken" "$found"
[ "$code" -eq 0 ] || stop "Tests failed under the rule checker" "$(grep -v 'LAYER:' rules.log | tail -n 40)"
echo "The rule checker reported nothing."
