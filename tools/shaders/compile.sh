#!/usr/bin/env bash
# Compiles the shader of Sar.Gpu into the file that the package ships.
# Usage: compile.sh           writes the file
#        compile.sh --check   fails if the file does not belong to the source, and shows the right one
# Another version of the compiler can give other bytes, so use the version that CI installs (tools/ci/install_software_card.sh).
set -eu
folder="$(cd "$(dirname "$0")/../../src/Xpleria.Xraypro.Sar.Gpu/Shaders" && pwd)"
kept="$folder/rays.comp.spv"
made="$(mktemp)"
trap 'rm -f "$made"' EXIT

glslangValidator --target-env vulkan1.2 -g0 -V "$folder/rays.comp" -o "$made"
if [ "${1:-}" != "--check" ]; then
  cp "$made" "$kept"
  exit 0
fi

if ! cmp -s "$made" "$kept"; then
  # Readable without a login, and enough to make the file on a machine without the compiler:
  # base64 -d | gunzip > rays.comp.spv
  echo "::error title=Shader not compiled again::rays.comp.spv does not belong to rays.comp. The right file, gzip and base64:%0A$(gzip -9n < "$made" | base64 -w 0)"
  exit 1
fi
