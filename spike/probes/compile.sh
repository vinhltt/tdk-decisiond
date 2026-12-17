#!/usr/bin/env bash
# Compiles the probes and publishes the experiment program, then signs one copy of it for each kind of signature.
#   compile.sh tools | program <osx-arm64|osx-x64> <folder for the copies> [segment]
set -euo pipefail
cd "$(dirname "$0")/.."

sign_copy() {
  local source="$1" target="$2"
  shift 2
  mkdir -p "$(dirname "$target")"
  cp "$source" "$target"
  codesign --force --sign - "$@" "$target"
}

case "$1" in
  tools)
    mkdir -p "$TOOLS"
    build() { local output="$1"; shift; clang -arch arm64 -arch x86_64 -mmacosx-version-min=12.0 -O2 -Wall -Wextra -Werror -o "$TOOLS/$output" "$@"; }
    build memread native/memread.c
    build window native/window.c
    build layout native/layout.c
    build random-fork native/random-fork.c
    build helper-exec native/helper-exec.c
    build inject.dylib -dynamiclib native/inject.c
    # Has the file name of a library that every Native AOT program needs, but none of its functions. A loader that takes it
    # ends the program with a message that names this file.
    build libicucore.A.dylib -dynamiclib -install_name /sample/libicucore.A.dylib -compatibility_version 1.0.0 \
      -current_version 100.0.0 native/inject.c
    sign_copy "$TOOLS/memread" "$TOOLS/memread-debugger" --entitlements native/debugger.entitlements
    codesign --force --sign - "$TOOLS/memread" "$TOOLS/window" "$TOOLS/inject.dylib" "$TOOLS/libicucore.A.dylib"
    ls -l "$TOOLS"
    ;;
  program)
    platform="$2"
    copies="$3"
    output="$PWD/../artifacts/spike-$platform"
    properties=()
    prefix=""
    if [ "${4:-}" = "segment" ]; then
      # Nothing tells the build that a linker option changed.
      rm -rf MacSpike/obj MacSpike/bin
      properties=(-p:RestrictSegment=true)
      output="$output-segment"
    fi
    publish() { dotnet publish MacSpike -c Release -r "$platform" ${properties[@]+"${properties[@]}"} -o "$output"; }
    # The package feed is sometimes out of reach on these machines.
    publish || publish
    program="$output/macspike"
    if [ "${4:-}" = "segment" ]; then
      otool -l "$program" | grep -A 2 __RESTRICT | head -n 3
      sign_copy "$program" "$copies/segment/macspike"
      sign_copy "$program" "$copies/segment-runtime/macspike" --options runtime
      sign_copy "$program" "$copies/segment-runtime-library/macspike" --options runtime,library
    else
      mkdir -p "$copies/linker"
      cp "$program" "$copies/linker/macspike"
      sign_copy "$program" "$copies/plain/macspike"
      sign_copy "$program" "$copies/runtime/macspike" --options runtime
      sign_copy "$program" "$copies/restrict/macspike" --options restrict
      sign_copy "$program" "$copies/library/macspike" --options library
      sign_copy "$program" "$copies/runtime-restrict/macspike" --options runtime,restrict
      sign_copy "$program" "$copies/runtime-library/macspike" --options runtime,library
      sign_copy "$program" "$copies/get-task-allow/macspike" --entitlements native/get-task-allow.entitlements
      for copy in "$copies"/*/macspike; do echo "$copy: $(codesign --display --verbose "$copy" 2>&1 | grep -E 'flags|not signed')"; done
    fi
    ;;
  *) exit 64 ;;
esac
