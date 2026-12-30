#!/bin/bash
# Builds, then runs the parts of the tests at the same time (from WSL).
cd "$(dirname "$0")" || exit 1
cmd.exe /c "build.bat test" 2>&1 | iconv -c -t utf-8 | tr -d '\r'
[ "${PIPESTATUS[0]}" = 0 ] || exit 1
for p in codec sharing files interface waiting export; do ./build/tests.exe build $p > build/$p.log 2>&1 & pids+=($!); done
code=0
for pid in "${pids[@]}"; do wait "$pid" || code=1; done
cat build/{codec,sharing,files,interface,waiting,export}.log | tr -d '\r'
exit $code
