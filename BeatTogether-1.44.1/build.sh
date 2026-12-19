#!/usr/bin/env bash
# Builds MultiplayerCore and BeatTogether for Beat Saber 1.44.1, and optionally
# cross-compiles the ARM64 native ENet/OpenSSL DLLs for Steam Frame (bs-arm64).
#
# Usage:
#   ./build.sh [/path/to/Beat Saber] [--native] [--package]
#
# Environment variables:
#   BEAT_SABER_DIR   Path to Beat Saber 1.44.1 directory (default: ../refs)
#   DOTNET           Path to dotnet binary (default: dotnet or Homebrew dotnet)
#   MPCORE_SRC       Existing MultiplayerCore checkout (optional; cloned if absent)
#   BT_SRC           Existing BeatTogether checkout (optional; cloned if absent)
set -euo pipefail

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
ROOT="$(cd "$SCRIPT_DIR/.." && pwd)"

BS_DIR=""
BUILD_NATIVE=false
DO_PACKAGE=false

for arg in "$@"; do
  case "$arg" in
    --native) BUILD_NATIVE=true ;;
    --package) DO_PACKAGE=true ;;
    -h|--help)
      sed -n '2,12p' "$0" | sed 's/^# \{0,1\}//'
      exit 0
      ;;
    *)
      if [[ -z "$BS_DIR" ]]; then
        BS_DIR="$arg"
      else
        echo "Unexpected argument: $arg" >&2
        exit 1
      fi
      ;;
  esac
done

BS_DIR="${BS_DIR:-${BEAT_SABER_DIR:-$ROOT/refs}}"
if [[ ! -d "$BS_DIR/Beat Saber_Data/Managed" ]]; then
  echo "Beat Saber Managed folder not found under: $BS_DIR" >&2
  echo "Usage: $0 /path/to/Beat\\ Saber [--native] [--package]" >&2
  exit 1
fi
BS_DIR="$(cd "$BS_DIR" && pwd)"

if ! command -v git >/dev/null 2>&1; then
  echo "git not found in PATH" >&2
  exit 1
fi
if [[ "$DO_PACKAGE" == "true" ]] && ! command -v zip >/dev/null 2>&1; then
  echo "zip not found in PATH" >&2
  exit 1
fi

DOTNET="${DOTNET:-dotnet}"
if ! command -v "$DOTNET" >/dev/null 2>&1; then
  if [[ -x "/opt/homebrew/opt/dotnet/libexec/dotnet" ]]; then
    DOTNET="/opt/homebrew/opt/dotnet/libexec/dotnet"
    export DOTNET_ROOT="/opt/homebrew/opt/dotnet/libexec"
  else
    echo "dotnet SDK not found in PATH" >&2
    exit 1
  fi
fi

SRC_DIR="$SCRIPT_DIR/src"
MPCORE_DIR="${MPCORE_SRC:-$SRC_DIR/MultiplayerCore}"
BT_DIR="${BT_SRC:-$SRC_DIR/BeatTogether}"

mkdir -p "$SRC_DIR" "$SCRIPT_DIR/out"

if [[ ! -f "$MPCORE_DIR/.patched-1.44.1" ]]; then
  if [[ -z "${MPCORE_SRC:-}" ]]; then
    echo "Cloning Goobwabber/MultiplayerCore @ 19fe842..."
    rm -rf "$MPCORE_DIR"
    git clone https://github.com/Goobwabber/MultiplayerCore.git "$MPCORE_DIR"
    git -C "$MPCORE_DIR" checkout 19fe842
    git -C "$MPCORE_DIR" apply "$SCRIPT_DIR/patches/MultiplayerCore-dev-1.42.0-to-1.44.1.patch"
    touch "$MPCORE_DIR/.patched-1.44.1"
  fi
fi

if [[ ! -f "$BT_DIR/.patched-1.44.1" ]]; then
  if [[ -z "${BT_SRC:-}" ]]; then
    echo "Cloning BeatTogether/BeatTogether @ 82fd4a4..."
    rm -rf "$BT_DIR"
    git clone https://github.com/BeatTogether/BeatTogether.git "$BT_DIR"
    git -C "$BT_DIR" checkout 82fd4a4
    git -C "$BT_DIR" apply "$SCRIPT_DIR/patches/BeatTogether-master-to-1.44.1.patch"
    touch "$BT_DIR/.patched-1.44.1"
  fi
fi

restore_project() {
  local proj="$1"
  shift
  if ! "$DOTNET" restore "$proj" "$@"; then
    local cache="${NUGET_PACKAGES:-$HOME/.nuget/packages}"
    if [[ -d "$cache" ]]; then
      echo "Online restore failed; retrying from local NuGet cache ($cache)..."
      "$DOTNET" restore "$proj" --force --packages "$cache" --source "$cache" "$@"
    else
      return 1
    fi
  fi
}

echo "Building MultiplayerCore..."
restore_project "$MPCORE_DIR/MultiplayerCore/MultiplayerCore.csproj" -p:BeatSaberDir="$BS_DIR"
"$DOTNET" build "$MPCORE_DIR/MultiplayerCore/MultiplayerCore.csproj" --no-restore -c Release \
  -p:BeatSaberDir="$BS_DIR" \
  -p:DisableCopyToPlugins=true \
  -p:DisableZipRelease=true \
  -p:DebugSymbols=false \
  -p:DebugType=none \
  -p:PathMap="$ROOT=/src"

MPCORE_DLL="$MPCORE_DIR/MultiplayerCore/bin/Release/net472/MultiplayerCore.dll"
cp "$MPCORE_DLL" "$SCRIPT_DIR/out/MultiplayerCore.dll"

echo "Building BeatTogether..."
restore_project "$BT_DIR/BeatTogether/BeatTogether.csproj" \
  -p:BeatSaberDir="$BS_DIR" \
  -p:MultiplayerCorePath="$MPCORE_DLL"
"$DOTNET" build "$BT_DIR/BeatTogether/BeatTogether.csproj" --no-restore -c Release \
  -p:BeatSaberDir="$BS_DIR" \
  -p:MultiplayerCorePath="$MPCORE_DLL" \
  -p:DisableCopyToPlugins=true \
  -p:DisableZipRelease=true \
  -p:DebugSymbols=false \
  -p:DebugType=none \
  -p:PathMap="$ROOT=/src"

BT_DLL="$BT_DIR/BeatTogether/bin/Release/net472/BeatTogether.dll"
cp "$BT_DLL" "$SCRIPT_DIR/out/BeatTogether.dll"

if [[ "$BUILD_NATIVE" == "true" ]]; then
  echo "Building ARM64 native ENet/OpenSSL DLLs..."
  "$SCRIPT_DIR/native/build.sh"
fi

if [[ "$DO_PACKAGE" == "true" ]]; then
  OUT_ZIP="$ROOT/dist/BeatTogether-1.44.1.zip"
  STAGE="$ROOT/dist/stage-beattogether"
  rm -rf "$STAGE"
  mkdir -p "$ROOT/dist" "$STAGE/Plugins"
  cp "$SCRIPT_DIR/out/MultiplayerCore.dll" "$STAGE/Plugins/MultiplayerCore.dll"
  cp "$SCRIPT_DIR/out/BeatTogether.dll" "$STAGE/Plugins/BeatTogether.dll"
  cp "$ROOT/LICENSE" "$STAGE/LICENSE"
  cp "$SCRIPT_DIR/THIRD-PARTY-LICENSES.txt" "$STAGE/THIRD-PARTY-LICENSES.txt"
  cp "$SCRIPT_DIR/README.md" "$STAGE/README.md"

  if [[ "$BUILD_NATIVE" == "true" && -f "$SCRIPT_DIR/native/out/enet.dll" && -f "$SCRIPT_DIR/native/out/libcrypto-1_1-x64.dll" && -f "$SCRIPT_DIR/native/out/libssl-1_1-x64.dll" ]]; then
    mkdir -p "$STAGE/ARM64-SteamFrame-Optional/Beat Saber_Data/Plugins/ARM64"
    cp "$SCRIPT_DIR/native/out/enet.dll" "$STAGE/ARM64-SteamFrame-Optional/Beat Saber_Data/Plugins/ARM64/"
    cp "$SCRIPT_DIR/native/out/libcrypto-1_1-x64.dll" "$STAGE/ARM64-SteamFrame-Optional/Beat Saber_Data/Plugins/ARM64/"
    cp "$SCRIPT_DIR/native/out/libssl-1_1-x64.dll" "$STAGE/ARM64-SteamFrame-Optional/Beat Saber_Data/Plugins/ARM64/"
  fi

  rm -f "$OUT_ZIP"
  (cd "$STAGE" && zip -r "$OUT_ZIP" .)
  rm -rf "$STAGE"
  echo "Packaged: $OUT_ZIP"
fi

echo "Done. Managed DLLs in $SCRIPT_DIR/out/"
