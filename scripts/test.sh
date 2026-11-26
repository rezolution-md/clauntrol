#!/bin/sh
# Runs the tests. With full Xcode selected this is a plain `swift test`. With only the
# Command Line Tools, Swift Testing is installed but not on the default search path, and
# its Foundation overlay ships without module files, so both are worked around here.
cd "$(dirname "$0")/.." || exit 1
case "$(xcode-select -p 2>/dev/null)" in
  */CommandLineTools)
    F=/Library/Developer/CommandLineTools/Library/Developer/Frameworks
    L=/Library/Developer/CommandLineTools/Library/Developer/usr/lib
    exec swift test \
      -Xswiftc -F -Xswiftc "$F" -Xlinker -F -Xlinker "$F" -Xlinker -rpath -Xlinker "$F" \
      -Xlinker -rpath -Xlinker "$L" \
      -Xswiftc -Xfrontend -Xswiftc -disable-cross-import-overlays "$@"
    ;;
  *)
    exec swift test "$@"
    ;;
esac
