#!/usr/bin/env bash
# Puts a library into the program through the variables of the loader. The variables are set on the exec of the program
# itself, because the system's own programs, env and perl among them, remove them.
#   injection.sh <folder with the published product>
. "$(dirname "$0")/common.sh"
product="${1:-}"
marker="$WORK/marker"

# inject <name> <NAME=value> <program> <arguments...>
inject() {
  local name="$1" setting="$2" status
  shift 2
  rm -f "$marker"
  # exec with a variable in front keeps the variable for this one program.
  (export INJECT_MARKER="$marker" MACSPIKE_KEY=SAMPLE "$setting"; exec "$@") >"$WORK/injection.txt" 2>&1 </dev/null
  status=$?
  if [ -s "$marker" ]; then
    result injection "$name" "LOADED exit=$status $(cat "$marker")"
  elif grep -q "$WORK/fake/" "$WORK/injection.txt"; then
    result injection "$name" "TAKEN exit=$status $(first_lines "$WORK/injection.txt" 4)"
  else
    result injection "$name" "not-loaded exit=$status $(first_lines "$WORK/injection.txt" 1)"
  fi
}

mkdir -p "$WORK/fake" "$WORK/fakeframework/Security.framework/Versions/A"
cp "$TOOLS/libicucore.A.dylib" "$WORK/fake/"
for variant in linker plain runtime restrict library runtime-library segment segment-runtime segment-runtime-library; do
  [ -x "$TARGETS/$variant/macspike" ] || { result injection "$variant" "HARNESS-ERROR no such program"; continue; }
  program="$TARGETS/$variant/macspike"
  inject "DYLD_INSERT_LIBRARIES signature=$variant" "DYLD_INSERT_LIBRARIES=$TOOLS/inject.dylib" "$program" env-report --key-env=MACSPIKE_KEY
  inject "DYLD_LIBRARY_PATH signature=$variant" "DYLD_LIBRARY_PATH=$WORK/fake" "$program" env-report
done
inject "DYLD_INSERT_LIBRARIES into the daemon after fork, signature=plain" "DYLD_INSERT_LIBRARIES=$TOOLS/inject.dylib" "$TARGETS/plain/macspike" env-report --launch=fork
inject "DYLD_INSERT_LIBRARIES into the daemon after spawn, signature=plain" "DYLD_INSERT_LIBRARIES=$TOOLS/inject.dylib" "$TARGETS/plain/macspike" env-report --launch=spawn

# The programs of the product, signed by its own publish script, and a copy without the hardened runtime as the control.
for program in tdkd tdkd-broker; do
  [ -n "$product" ] || break
  inject "$program as published" "DYLD_INSERT_LIBRARIES=$TOOLS/inject.dylib" "$product/$program" --version
  inject "$program as published, DYLD_LIBRARY_PATH" "DYLD_LIBRARY_PATH=$WORK/fake" "$product/$program" --version
  cp "$product/$program" "$WORK/$program"
  codesign --force --sign - --options runtime,library "$WORK/$program" 2>/dev/null
  inject "$program signed with runtime,library" "DYLD_INSERT_LIBRARIES=$TOOLS/inject.dylib" "$WORK/$program" --version
  inject "$program signed with runtime,library, DYLD_LIBRARY_PATH" "DYLD_LIBRARY_PATH=$WORK/fake" "$WORK/$program" --version
  codesign --force --sign - "$WORK/$program" 2>/dev/null
  inject "$program signed again without hardened runtime" "DYLD_INSERT_LIBRARIES=$TOOLS/inject.dylib" "$WORK/$program" --version
done

# What the loader prints tells which constructor runs first.
for variant in plain runtime; do
  (export DYLD_PRINT_INITIALIZERS=1; exec "$TARGETS/$variant/macspike" env-report) >"$WORK/order.txt" 2>&1 </dev/null
  result injection "DYLD_PRINT_INITIALIZERS signature=$variant" "lines=$(grep -c 'running initializer' "$WORK/order.txt") of_the_program=$(grep 'running initializer' "$WORK/order.txt" | grep -n macspike | head -n 4 | tr '\n' ' ')"
done
result injection "constructors in the program" "$(xcrun dyld_info -inits "$TARGETS/plain/macspike" 2>&1 | tail -n +2 | head -n 12)"
result injection "libraries of the program" "$(otool -L "$TARGETS/plain/macspike" | tail -n +2 | awk '{print $1}')"

# Settings of the runtime that an inherited variable could change.
for options in "--no-sanitize" ""; do
  result injection "runtime settings from variables, ${options:-sanitized}" "$(DOTNET_GCHeapHardLimit=0x4000000 DOTNET_SYSTEM_NET_DISABLEIPV6=1 "$TARGETS/runtime/macspike" env-report $options 2>&1 | cut -c1-260)"
done
result injection "runtime settings without variables" "$("$TARGETS/runtime/macspike" env-report 2>&1 | cut -c1-260)"
