#!/usr/bin/env bash
# Cross-compiles ARM64 Windows enet.dll + OpenSSL init stubs for bs-arm64 Beat Saber instances.
# Requires: clang (with aarch64-w64-mingw32 target), lld, llvm-dlltool, and mingw-w64 headers.
# On macOS: brew install llvm lld mingw-w64
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
cd "$SCRIPT_DIR"

LLVM_BIN="${LLVM_BIN:-/opt/homebrew/opt/llvm/bin}"
LLD_BIN="${LLD_BIN:-/opt/homebrew/opt/lld/bin}"
MINGW_INC="${MINGW_INC:-/opt/homebrew/opt/mingw-w64/toolchain-x86_64/x86_64-w64-mingw32/include}"
ENET_DIR="${ENET_DIR:-$SCRIPT_DIR/../src/ENet-CSharp}"

if [[ ! -d "$ENET_DIR/Source/Native" ]]; then
  echo "Cloning SoftwareGuy/ENet-CSharp v2.4.7 into $ENET_DIR..."
  mkdir -p "$(dirname "$ENET_DIR")"
  git clone --depth 1 --branch v2.4.7 https://github.com/SoftwareGuy/ENet-CSharp.git "$ENET_DIR"
fi

if [[ ! -x "$LLVM_BIN/clang" ]]; then
  echo "clang not found at $LLVM_BIN/clang (set LLVM_BIN or install llvm)" >&2
  exit 1
fi
if [[ ! -d "$MINGW_INC" ]]; then
  echo "mingw-w64 headers not found at $MINGW_INC (set MINGW_INC or install mingw-w64)" >&2
  exit 1
fi

ENET="$ENET_DIR/Source/Native"
TARGET="--target=aarch64-w64-mingw32"
CC=("$LLVM_BIN/clang" "$TARGET" -isystem "$MINGW_INC" -O2 -fno-stack-protector -DIN_WINPTHREAD -DCLOCK_MONOTONIC=1)
LD=("$LLVM_BIN/clang" "$TARGET" -fuse-ld=lld -B"$LLD_BIN" -nostdlib -shared -Wl,--entry,DllMainCRTStartup)

mkdir -p build out
for d in ws2_32 kernel32 winmm msvcrt; do
  "$LLVM_BIN/llvm-dlltool" -m arm64 -d "$d.def" -l "build/lib$d.a"
done

"${CC[@]}" -DENET_DLL -c "$ENET/enet.c" -o build/enet.o
"${CC[@]}" -I"$ENET" -c enet_ssl_shim.c -o build/enet_ssl_shim.o
"${LD[@]}" build/enet.o build/enet_ssl_shim.o build/libws2_32.a build/libkernel32.a build/libwinmm.a build/libmsvcrt.a -o out/enet.dll

"${CC[@]}" -DSTUB_CRYPTO -c openssl_stub.c -o build/crypto.o
"${CC[@]}" -c openssl_stub.c -o build/ssl.o
"${LD[@]}" build/crypto.o -o out/libcrypto-1_1-x64.dll
"${LD[@]}" build/ssl.o -o out/libssl-1_1-x64.dll

echo "Built ARM64 native DLLs in $SCRIPT_DIR/out/"
