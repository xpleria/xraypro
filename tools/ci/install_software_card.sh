#!/usr/bin/env bash
# Installs a graphics card emulated in software (Mesa's lavapipe), the shader compiler and Vulkan's rule checker, all in
# the versions that Ubuntu had on a fixed day. For Ubuntu 24.04.
set -u
day=20261220T000000Z
mesa=25.2.8-0ubuntu0.24.04.5
service=https://snapshot.ubuntu.com/ubuntu/$day/dists/noble/InRelease

stop() { # title, text
  local text=${2//'%'/%25}
  echo "::error title=$1::${text//$'\n'/%0A}"
  exit 1
}

unreachable() {
  stop "Package archive not reachable" "Ubuntu's archive of old packages (snapshot.ubuntu.com) did not answer properly. This is no fault in our code; start the job again later.
$1"
}

answer=$(curl --silent --show-error --fail --location --retry 5 --retry-all-errors --max-time 60 --output /dev/null "$service" 2>&1) \
  || unreachable "$answer"

if ! sudo apt-get install -y --allow-downgrades --update --snapshot "$day" \
    "mesa-vulkan-drivers=$mesa" libvulkan1 vulkan-tools vulkan-validationlayers glslang-tools > apt.log 2>&1; then
  cat apt.log
  found=$(grep -E '^(E|W|Err):' apt.log | head -n 8)
  if grep -qE 'Failed to fetch|Unable to fetch|Could not (connect|resolve)|Temporary failure|Connection (failed|timed out)' apt.log; then
    unreachable "$found"
  fi
  stop "Packages not installed" "The pinned packages could not be installed.
$found"
fi

dpkg-query -W mesa-vulkan-drivers libvulkan1 vulkan-validationlayers glslang-tools
