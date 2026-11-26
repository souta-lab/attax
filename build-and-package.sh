#!/usr/bin/env bash
# Build the adapter, run the Linux verification suite, and assemble the
# hand-over package in dist/attax-ppt/.
# pfserve.exe is copied from $PFSERVE_EXE when provided (MinGW build);
# without it the package carries a note instead (see package/README.txt
# and the design memo §8 — native MSYS2 build is the fallback route).
set -euo pipefail
cd "$(dirname "$0")"
export PATH="$HOME/.dotnet:/opt/hatch-image/bin:$HOME/.cargo/bin:$PATH"

echo "== tests (net10.0 harness, shared sources) =="
dotnet run -c Release --project tests/AttaxPpt.Tests.csproj

echo "== adapter (net48, x64) =="
dotnet build -c Release src/AttaxPpt.csproj

PKG=dist/attax-ppt
rm -rf "$PKG"
mkdir -p "$PKG"
cp src/bin/Release/net48/AttaxPpt.exe "$PKG/"
cp lib/ScpDriverInterface.dll "$PKG/"
cp package/README.txt package/attax-ppt.ini "$PKG/"
cp ../attax-hoiko-tbp/gpu/shaders/pfl_r15_serve.spv "$PKG/"
cp ../attax-hoiko-tbp/gpu/tables.bin "$PKG/"
if [ -n "${PFSERVE_EXE:-}" ] && [ -f "$PFSERVE_EXE" ]; then
  cp "$PFSERVE_EXE" "$PKG/pfserve.exe"
else
  echo "pfserve.exe: NOT INCLUDED (build via MinGW cross-build or MSYS2 Route A; see design memo §8)" > "$PKG/pfserve-MISSING.txt"
fi
echo "== package =="
ls -la "$PKG"
