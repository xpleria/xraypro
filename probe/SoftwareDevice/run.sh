#!/usr/bin/env bash
# Runs every variant in a process of its own and shows the result as an annotation, readable without a login.
set -u
here="$(cd "$(dirname "$0")" && pwd)"
probe="dotnet $here/bin/Release/net10.0/Probe.dll"

note() { # title, file
  local text
  text=$(head -c 3500 "$2")
  text=${text//'%'/%25}; text=${text//$'\r'/}; text=${text//$'\n'/%0A}
  echo "::notice title=$1::$text"
}

{
  . /etc/os-release; echo "$PRETTY_NAME, $(nproc) cores"
  dpkg-query -W mesa-vulkan-drivers libvulkan1 vulkan-validationlayers glslang-tools
  cat pinned.txt
  vulkaninfo --summary 2>&1 | grep -E 'deviceName|driverInfo|apiVersion|deviceType'
  vulkaninfo 2>/dev/null | grep -E 'VK_KHR_(ray_query|acceleration_structure|deferred_host_operations)|VK_EXT_memory_budget' | sort -u
} > system.txt 2>&1
note "system" system.txt

glslangValidator --target-env vulkan1.2 -V "$here/rays.comp" -o outer.spv
glslangValidator --target-env vulkan1.2 -V -DINNER "$here/rays.comp" -o inner.spv
glslangValidator --target-env vulkan1.2 -V -DBOUND "$here/rays.comp" -o bound.spv

one() { # title, shader, way, side, threads
  timeout 240 $probe "$2" "$3" "$4" "$5" > one.txt 2>&1
  echo "exit code $?" >> one.txt
  cat one.txt
  note "$1" one.txt
}

HOLES=cell one "cells collapsed" outer.spv address 40 1
HOLES=cell one "cells collapsed - query inside" inner.spv address 40 1
HOLES=cell one "cells collapsed - tree bound" bound.spv bound 40 1
HOLES=cell one "cells collapsed - 2 million triangles - 4 threads" outer.spv address 1000 4
HOLES=cellnan one "cells as NaN" outer.spv address 40 1
export VK_INSTANCE_LAYERS=VK_LAYER_KHRONOS_validation
HOLES=cell one "cells collapsed - rule checker" outer.spv address 40 4
VK_LOADER_DEBUG=layer HOLES=cell $probe outer.spv address 40 1 2>&1 | grep -i validation | sort -u | tail -n 6 > layer.txt
note "rule checker loaded" layer.txt
