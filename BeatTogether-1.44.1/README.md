# BeatTogether & MultiplayerCore for Beat Saber `1.44.1`

Unofficial `1.44.1` patches for [MultiplayerCore](https://github.com/Goobwabber/MultiplayerCore) and [BeatTogether](https://github.com/BeatTogether/BeatTogether) so you can play custom-song multiplayer on the public BeatTogether servers with PC Beat Saber `1.44.1`, plus an optional ARM64 native ENet shim for the **Steam Frame** (`bs-arm64`).

## What is patched

No official BeatTogether or MultiplayerCore release targets Beat Saber `1.44.1`. This folder carries minimal patches against pinned upstream commits:

- **`MultiplayerCore` `1.6.3`** (based on `Goobwabber/MultiplayerCore` `dev-1.42.0` @ `19fe842`):
  - Implements `INetworkPacketProcessor.PacketProcessedHandler` (added in `1.44`).
  - **Pre-1.42 public server dialect compatibility (`LegacyServerDialectPatch`)**: auto-detects BeatTogether dedicated servers that omit `compatibilityVersion` on `PlayerConnectedPacket`, switches `PlayerIdentityPacket` field order to `(state, avatar, random, key)`, and re-sends local player identity once so lobby state (`in_menu`) and start readiness work on the public server. Modern servers remain unaffected.
  - **1.44.1 intro/outro & player-count patches**: fixes `IReadOnlyList<IBeatSaberConnectedPlayer>` return types, uses `OpCodes.Call` for static patch helpers, and preserves IL labels to prevent native crashes at multiplayer song intro.
  - **Welcome-burst rejoin & clock-epoch guard**: automatically retries joining if the server's initial welcome burst (`PlayerSortOrderPacket`) is lost, and guards against `StartLevel` / `SyncTimePacket` clock epoch divergence.
  - **BeatSaver download fallback**: falls back to direct HTTP download if `BeatSaverSharp.DownloadZIP` returns an empty payload.
- **`BeatTogether` `2.2.1`** (based on `BeatTogether/BeatTogether` `master` @ `82fd4a4`):
  - Updates `manifest.json` for `1.44.1` and fixes `BeatTogether.csproj` reference paths (`BeatSaberDir`, `MultiplayerCorePath`).
- **Optional ARM64 native ENet (`native/`) — Steam Frame / `bs-arm64` only**:
  - `bs-arm64` only ships x86_64 builds of `enet.dll`, `libcrypto-1_1-x64.dll`, and `libssl-1_1-x64.dll`, so an ARM64 Beat Saber process cannot load them (`DllNotFoundException`).
  - `native/build.sh` cross-compiles upstream `ENet-CSharp` `v2.4.7` for `aarch64-w64-mingw32` with an `enet_host_create_ssl` shim (supports `SslMode.None` used by BeatTogether, and rejects SSL modes rather than silently falling back to plaintext) plus minimal OpenSSL init stubs.
  - **Limitation:** works for BeatTogether servers (`use_ssl: false`). Official Beat Games DTLS multiplayer is not supported by the ARM64 stub.

## Quick install (from release zip)

Requires PC Beat Saber **`1.44.1`** with `BSIPA`, `SiraUtil`, `BSML`, `SongCore`, and `BeatSaverSharp` installed.

1. Grab `BeatTogether-1.44.1.zip` from [Releases](https://github.com/Dri0m/beatframer/releases) (or build from source below).
2. Copy `Plugins/MultiplayerCore.dll` and `Plugins/BeatTogether.dll` into your Beat Saber `Plugins/` folder.
3. **Steam Frame (`bs-arm64`) only:** copy the 3 files from `ARM64-SteamFrame-Optional/Beat Saber_Data/Plugins/ARM64/` (`enet.dll`, `libcrypto-1_1-x64.dll`, `libssl-1_1-x64.dll`) into `<Beat Saber>/Beat Saber_Data/Plugins/ARM64/`. Ignore this folder on x86_64 Windows/Linux PCVR.

**Uninstall:** delete `Plugins/MultiplayerCore.dll`, `Plugins/BeatTogether.dll`, and (if installed on ARM64) the 3 files in `Beat Saber_Data/Plugins/ARM64/`.

## Building from source

Requires the [.NET SDK](https://dotnet.microsoft.com/), `git` (and `zip` when using `--package`), and a local Beat Saber `1.44.1` installation with `BSIPA`, `SiraUtil`, `BSML`, `SongCore`, and `BeatSaverSharp`.

```sh
# Managed mods only (works on x86_64 PCVR and Steam Frame)
./BeatTogether-1.44.1/build.sh "/path/to/Beat Saber"

# Managed mods + ARM64 native ENet/OpenSSL DLLs (requires clang, lld, mingw-w64 headers)
./BeatTogether-1.44.1/build.sh "/path/to/Beat Saber" --native

# Also create dist/BeatTogether-1.44.1.zip
./BeatTogether-1.44.1/build.sh "/path/to/Beat Saber" --native --package
```

On macOS, the native cross-compile dependencies can be installed via Homebrew:

```sh
brew install llvm lld mingw-w64
```

## Licensing & Attribution

The patches and native shims in this folder are licensed under the repository's MIT License. The upstream projects (`MultiplayerCore`, `BeatTogether`, and `ENet-CSharp`) are each licensed under the MIT License; see [`THIRD-PARTY-LICENSES.txt`](THIRD-PARTY-LICENSES.txt) for full license texts.
