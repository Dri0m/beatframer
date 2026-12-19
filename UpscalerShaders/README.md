# BeatFramer Optional Upscaler Shader Bundle (1.44.1)

**This directory is completely optional.** The default BeatFramer build does not include the SGSR1 upscaler and does **not** require Unity.

If you build BeatFramer with `-p:EnableUpscaler=true` and want to use `UpscaleMode = Sgsr`, BeatFramer loads `Hidden/BeatFramer/SGSR1_BuiltIn` from `<Beat Saber>/UserData/BeatFramer/upscaler.bundle` (without the file, `Sgsr` falls back to `Bilinear` automatically). Because Unity shaders ship as compiled D3D11 bytecode and Beat Saber cannot compile shader source at runtime, the AssetBundle must be built with the Unity Editor.

## License

`Assets/BeatFramer/BeatFramerSGSR1BuiltIn.shader` is a port of the VR target (`SGSR_TARGET_VR`) of Qualcomm's Snapdragon Game Super Resolution 1 (`Shaders/v1/sgsr.hlsl`), licensed under **BSD-3-Clause** (see [`Assets/BeatFramer/LICENSE-SGSR.txt`](Assets/BeatFramer/LICENSE-SGSR.txt)).

## Building `upscaler.bundle`

Requires **Unity `6000.0.40f1`** (Beat Saber `1.44.1`'s exact Unity version) with **Windows Build Support (Mono)** installed.

```sh
/path/to/Unity -batchmode -quit -nographics \
  -projectPath "$PWD/UpscalerShaders" \
  -executeMethod BuildUpscalerBundle.BuildBuiltIn \
  -logFile UpscalerShaders/build.log
```

Output: `UpscalerShaders/Build/upscaler.bundle`.

Or open `UpscalerShaders/` in Unity `6000.0.40f1` and run **BeatFramer → Build upscaler bundle (1.44.1)**.

## Installing

Copy `UpscalerShaders/Build/upscaler.bundle` to `<Beat Saber>/UserData/BeatFramer/upscaler.bundle`, then set **Upscaler** to `Sgsr` under **Mod Settings → BeatFramer**.
