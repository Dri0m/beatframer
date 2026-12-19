#!/usr/bin/env bash
# Builds and packages BeatFramer into dist/BeatFramer-v<VERSION>.zip.
#
# Usage:
#   ./scripts/package-release.sh [/path/to/Beat Saber] [--with-upscaler] [--upscaler-bundle /path/to/upscaler.bundle]
#
# By default, builds BeatFramer WITHOUT the optional SGSR1 upscaler (no Unity required).
# With --with-upscaler, compiles BeatFramer with -p:EnableUpscaler=true and includes
# UserData/BeatFramer/upscaler.bundle (either from --upscaler-bundle, an existing
# UpscalerShaders/Build/upscaler.bundle, or by invoking Unity batchmode via UNITY_BIN).
set -euo pipefail

ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
VERSION="${VERSION:-0.3.0}"

BS_DIR=""
WITH_UPSCALER=false
UPSCALER_BUNDLE=""

while [[ $# -gt 0 ]]; do
  case "$1" in
    --with-upscaler)
      WITH_UPSCALER=true
      shift
      ;;
    --upscaler-bundle)
      if [[ $# -lt 2 ]]; then
        echo "--upscaler-bundle requires a file path" >&2
        exit 1
      fi
      WITH_UPSCALER=true
      UPSCALER_BUNDLE="$2"
      shift 2
      ;;
    -h|--help)
      sed -n '2,10p' "$0" | sed 's/^# \{0,1\}//'
      exit 0
      ;;
    *)
      if [[ -z "$BS_DIR" ]]; then
        BS_DIR="$1"
        shift
      else
        echo "Unexpected argument: $1" >&2
        exit 1
      fi
      ;;
  esac
done

BS_DIR="${BS_DIR:-${BEAT_SABER_DIR:-$ROOT/refs}}"

if [[ ! -d "$BS_DIR/Beat Saber_Data/Managed" ]]; then
  echo "Usage: $0 /path/to/Beat\\ Saber [--with-upscaler] [--upscaler-bundle /path/to/upscaler.bundle]" >&2
  echo "  (or set BEAT_SABER_DIR, or place Beat Saber refs at $ROOT/refs)" >&2
  exit 1
fi
BS_DIR="$(cd "$BS_DIR" && pwd)"

if ! command -v zip >/dev/null 2>&1; then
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

"$DOTNET" build "$ROOT/BeatFramer/BeatFramer.csproj" -c Release \
  -p:BeatSaberDir="$BS_DIR" \
  -p:EnableUpscaler="$WITH_UPSCALER"

STAGE="$ROOT/dist/stage"
OUT_ZIP="$ROOT/dist/BeatFramer-v${VERSION}.zip"
rm -rf "$STAGE"
mkdir -p "$ROOT/dist" "$STAGE/Plugins"

cp "$ROOT/BeatFramer/bin/Release/net472/BeatFramer.dll" "$STAGE/Plugins/BeatFramer.dll"
cp "$ROOT/dxvk.conf" "$STAGE/dxvk.conf.proton-optional"
cp "$ROOT/LICENSE" "$STAGE/LICENSE"

if [[ "$WITH_UPSCALER" == "true" ]]; then
  if [[ -z "$UPSCALER_BUNDLE" ]]; then
    DEFAULT_BUNDLE="$ROOT/UpscalerShaders/Build/upscaler.bundle"
    if [[ ! -f "$DEFAULT_BUNDLE" ]]; then
      UNITY_BIN="${UNITY_BIN:-/Applications/Unity/Hub/Editor/6000.0.40f1/Unity.app/Contents/MacOS/Unity}"
      if [[ ! -x "$UNITY_BIN" ]]; then
        echo "upscaler.bundle not found and Unity Editor not found at $UNITY_BIN." >&2
        echo "Set UNITY_BIN to Unity 6000.0.40f1, pass --upscaler-bundle <path>, or omit --with-upscaler." >&2
        exit 1
      fi
      echo "Building upscaler.bundle with Unity ($UNITY_BIN)..."
      "$UNITY_BIN" -batchmode -quit -nographics \
        -projectPath "$ROOT/UpscalerShaders" \
        -executeMethod BuildUpscalerBundle.BuildBuiltIn \
        -logFile "$ROOT/UpscalerShaders/build.log"
    fi
    UPSCALER_BUNDLE="$DEFAULT_BUNDLE"
  fi

  if [[ ! -f "$UPSCALER_BUNDLE" ]]; then
    echo "Upscaler bundle not found: $UPSCALER_BUNDLE" >&2
    exit 1
  fi

  mkdir -p "$STAGE/UserData/BeatFramer"
  cp "$UPSCALER_BUNDLE" "$STAGE/UserData/BeatFramer/upscaler.bundle"
  cp "$ROOT/UpscalerShaders/Assets/BeatFramer/LICENSE-SGSR.txt" "$STAGE/UserData/BeatFramer/LICENSE-SGSR.txt"
fi

rm -f "$OUT_ZIP"
(cd "$STAGE" && zip -r "$OUT_ZIP" .)
rm -rf "$STAGE"

echo "Packaged: $OUT_ZIP (EnableUpscaler=$WITH_UPSCALER)"
