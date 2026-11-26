#!/usr/bin/env bash
# Cross-build pfserve.exe (the Attax GPU brain) for Windows from Linux.
# Route B of attax-s2/WINDOWS-BUILD-SCOPE-2026-11-24.md §2.3/§4, with the
# Vulkan import library generated from vulkan-1.def (the 37 vk* functions
# pfserve.c actually calls, listed in vulkan-functions.txt).
#
# Status 2026-11-25 (evening): RUN TO COMPLETION on this VM. The apt
# stall from earlier in the day was transient — `apt-get update` and
# `apt-get install -y g++-mingw-w64-x86-64` in the SAME exec call work
# (the package lists do not survive across separate calls here). Two
# fixes were needed against the prepared recipe, both found by running
# it: the import library must be named libvulkan.dll.a for -lvulkan to
# find it, and -lpthread must not be linked (it binds the
# libwinpthread-1.dll import; winpthreads is linked statically
# instead). The resulting exe imports only vulkan-1.dll, KERNEL32.dll
# and msvcrt.dll. The shipped package uses the GitHub Actions build of
# the same recipe (native Windows, launch-verified); this script is
# the local cross-build route to the same result.
set -euo pipefail
cd "$(dirname "$0")"
ATTAX=${ATTAX:-$HOME/workspace/attax-hoiko-tbp}
WORK=$(mktemp -d)
trap 'rm -rf "$WORK"' EXIT

command -v x86_64-w64-mingw32-gcc >/dev/null || {
  echo "need the MinGW toolchain: apt install g++-mingw-w64-x86-64" >&2; exit 1; }

echo "== Vulkan headers (Khronos, pinned v1.3.290) =="
curl -sL -o "$WORK/vk.zip" https://github.com/KhronosGroup/Vulkan-Headers/archive/refs/tags/v1.3.290.zip
unzip -q "$WORK/vk.zip" -d "$WORK"

echo "== import library for vulkan-1.dll =="
x86_64-w64-mingw32-dlltool -d vulkan-1.def -l "$WORK/libvulkan.dll.a" -D vulkan-1.dll

echo "== pfserve.exe =="
# pfserve.c's POSIX surface is clock_gettime + sched_yield only; MinGW
# winpthreads provides both (scope memo §2.1). Static winpthread/libgcc
# so the exe needs no extra DLLs beyond vulkan-1.dll (from the GPU driver).
# NOTE: do not add -lpthread — it binds the libwinpthread-1.dll import
# library first and the exe then needs that DLL at runtime (found
# 2026-11-25 by import-table inspection of the first builds).
x86_64-w64-mingw32-gcc -O3 -o "$WORK/pfserve.exe" "$ATTAX/persistent/pfserve.c" \
  -I"$WORK/Vulkan-Headers-1.3.290/include" \
  -L"$WORK" -lvulkan -lm -static-libgcc -Wl,-Bstatic -lwinpthread -Wl,-Bdynamic

cp "$WORK/pfserve.exe" ../pfserve.exe
echo "built: ../pfserve.exe"
