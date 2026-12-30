#!/bin/sh
# Gera farewell_native.dll (Windows x64) com mingw-w64, em Linux ou WSL.
# "./build.sh linux <pasta>" gera a versao Linux, usada so nos testes.
set -e
cd "$(dirname "$0")"
if [ "$1" = linux ]; then P=; OUT="$2/libfarewell_native.so"; FLAGS="-fPIC -fvisibility=hidden"; LINK=
else P=x86_64-w64-mingw32-; OUT=win-x64/farewell_native.dll; FLAGS=; LINK="-static -static-libgcc -static-libstdc++"; fi
T=$(mktemp -d)
T3=third_party
${P}gcc -O2 $FLAGS -c $T3/ufbx/ufbx.c -o $T/ufbx.o &
${P}gcc -O2 $FLAGS -c $T3/mikktspace/mikktspace.c -o $T/mikk.o &
${P}g++ -O2 $FLAGS -std=c++14 -c farewell_native.cpp -o $T/fw.o &
for f in allocator simplifier vcacheoptimizer vfetchoptimizer indexgenerator; do ${P}g++ -O2 $FLAGS -c $T3/meshoptimizer/$f.cpp -o $T/$f.o & done
wait
${P}g++ -shared -s $LINK -o "$OUT" $T/*.o
rm -r "$T"
ls -l "$OUT"
