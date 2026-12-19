using System;
using System.IO;
using BeatFramer.Configuration;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR;

// In-game upscaler for Beat Saber 1.44.1 (Unity 6000.0 Built-in Render Pipeline, Single-Pass Instanced XR).
//
// Modes:
// - Off: no upscaling.
// - Bilinear: sets XRSettings.renderViewportScale to UpscaleRenderScale (zero extra render passes; SteamVR stretches).
// - Sgsr: keeps XRSettings.renderViewportScale at 1.0, renders MainCamera into a smaller 2-slice MSAA Texture2DArray
//   offscreen target, and presents it into the full-size XR eye texture using Hidden/BeatFramer/SGSR1_BuiltIn
//   (Qualcomm SGSR 1 VR target with centre-only sharpening) via a lightweight presenter camera + OnRenderImage
//   Graphics.Blit (the same Single-Pass Instanced XR blit path Beat Saber's own ImageEffectController uses).
//   Falls back cleanly to Bilinear if UserData/BeatFramer/upscaler.bundle is missing or unsupported.
namespace BeatFramer.Rendering
{
    internal static class BuiltInUpscaler
    {
        public const string SgsrShaderName = "Hidden/BeatFramer/SGSR1_BuiltIn";
        private const float RegionFeather = 0.05f;

        internal static readonly int ViewportInfoId = Shader.PropertyToID("_SgsrViewportInfo");
        internal static readonly int SharpnessId = Shader.PropertyToID("_SgsrEdgeSharpness");
        internal static readonly int Region0Id = Shader.PropertyToID("_SgsrRegion0");
        internal static readonly int Region1Id = Shader.PropertyToID("_SgsrRegion1");

        private static Material _sgsrMaterial;
        private static bool _searched;
        private static bool _inSong;
        private static string _lastLoggedState;
        private static int _loggedRegionKey = int.MinValue;

        public static bool InSong => _inSong;

        public static void OnSceneChanged(string sceneName)
        {
            _inSong = sceneName == "GameCore" || (sceneName != null && sceneName.Contains("Gameplay"));
            _loggedRegionKey = int.MinValue;
            BuiltInSgsrDriver.ResetLogKey();
            BuiltInSgsrPresenter.ResetLog();
        }

        public static void Preload()
        {
            var cfg = PluginConfig.Instance;
            if (cfg != null && cfg.IsOptimizedOrLite && cfg.GetUpscaleMode() == UpscaleMode.Sgsr)
            {
                LoadBundle();
            }
        }

        public static Material SgsrMaterial
        {
            get
            {
                LoadBundle();
                return _sgsrMaterial;
            }
        }

        public static float ActiveScale(out UpscaleMode effectiveMode)
        {
            effectiveMode = UpscaleMode.Off;
            var cfg = PluginConfig.Instance;
            if (cfg == null || !cfg.IsOptimizedOrLite) return 1f;

            var mode = cfg.GetUpscaleMode();
            if (mode == UpscaleMode.Off) return 1f;
            if (!XRSettings.enabled) return 1f;

            if (cfg.UpscaleOnlyInSongs && !_inSong)
            {
                LogState("Off in menus (UpscaleOnlyInSongs)");
                return 1f;
            }

            float s = Mathf.Clamp(cfg.UpscaleRenderScale, 0.5f, 1f);
            if (s >= 0.99f) return 1f;

            if (mode == UpscaleMode.Sgsr && SgsrMaterial == null)
            {
                effectiveMode = UpscaleMode.Bilinear;
                return s;
            }

            effectiveMode = mode;
            return s;
        }

        // Called by QualityOptimizer.ApplyRenderSettings to coordinate XRSettings.renderViewportScale.
        public static bool TryGetDesiredViewportScale(out float viewportScale)
        {
            float s = ActiveScale(out var mode);
            if (mode == UpscaleMode.Bilinear)
            {
                LogState($"Bilinear active (renderViewportScale={s:F2})");
                viewportScale = s;
                return true;
            }
            if (mode == UpscaleMode.Sgsr)
            {
                // Keep XR swapchain viewport at 1.0 so the SGSR1 presenter fills the full eye texture.
                viewportScale = 1.0f;
                return true;
            }
            viewportScale = 1.0f;
            return false;
        }

        public static void AttachToCamera(Camera cam)
        {
            if (cam == null) return;
            if (cam.GetComponent<BuiltInSgsrDriver>() == null)
            {
                cam.gameObject.AddComponent<BuiltInSgsrDriver>();
            }
        }

        public static void UpdateSgsrParams(Material mat, RenderTexture src, Camera cam)
        {
            float w = Mathf.Max(1, src.width);
            float h = Mathf.Max(1, src.height);
            mat.SetVector(ViewportInfoId, new Vector4(1f / w, 1f / h, w, h));
            mat.SetFloat(SharpnessId, Mathf.Clamp(PluginConfig.Instance?.UpscaleSharpness ?? 2f, 1f, 4f));

            float radius = Mathf.Clamp(PluginConfig.Instance?.UpscaleSharpenRadius ?? 0.5f, 0.1f, 2f) * 0.5f;
            if (radius >= 1f) radius = 4f;

            Vector2 c0 = LensCentreUv(cam, Camera.StereoscopicEye.Left);
            Vector2 c1 = LensCentreUv(cam, Camera.StereoscopicEye.Right);
            mat.SetVector(Region0Id, new Vector4(c0.x, c0.y, radius, RegionFeather));
            mat.SetVector(Region1Id, new Vector4(c1.x, c1.y, radius, RegionFeather));

            int key = Mathf.RoundToInt(radius * 1000f);
            if (key != _loggedRegionKey)
            {
                _loggedRegionKey = key;
                Plugin.Log?.Info($"[Upscale] Sgsr sharpen region: radius {(radius >= 1f ? "whole image" : radius.ToString("0.000") + " UV")}, lens centre left ({c0.x:0.000}, {c0.y:0.000}), right ({c1.x:0.000}, {c1.y:0.000})");
            }
        }

        private static Vector2 LensCentreUv(Camera cam, Camera.StereoscopicEye eye)
        {
            try
            {
                Matrix4x4 p = cam.GetStereoProjectionMatrix(eye);
                Vector4 clip = p * new Vector4(0f, 0f, -1f, 1f);
                if (Mathf.Abs(clip.w) > 1e-6f)
                {
                    // Unity Graphics.Blit UV convention: (0,0) bottom-left, (1,1) top-right.
                    float u = clip.x / clip.w * 0.5f + 0.5f;
                    float v = clip.y / clip.w * 0.5f + 0.5f;
                    return new Vector2(u, v);
                }
            }
            catch { }
            return new Vector2(0.5f, 0.5f);
        }

        private static void LoadBundle()
        {
            if (_searched) return;
            _searched = true;
            string path = Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BeatFramer", "upscaler.bundle");
            try
            {
                if (!File.Exists(path))
                {
                    Plugin.Log?.Warn($"[Upscale] {path} not found; Sgsr mode falls back to Bilinear.");
                    return;
                }
                var bundle = AssetBundle.LoadFromFile(path);
                if (bundle == null)
                {
                    Plugin.Log?.Warn($"[Upscale] Could not load {path}; Sgsr mode falls back to Bilinear.");
                    return;
                }
                var shaders = bundle.LoadAllAssets<Shader>();
                foreach (var s in shaders)
                {
                    if (s == null || s.name != SgsrShaderName) continue;
                    if (!s.isSupported)
                    {
                        Plugin.Log?.Warn($"[Upscale] Shader '{SgsrShaderName}' is not supported on this GPU/API; Sgsr falls back to Bilinear.");
                        bundle.Unload(true);
                        return;
                    }
                    _sgsrMaterial = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
                    bundle.Unload(false);
                    Plugin.Log?.Info($"[Upscale] Loaded '{SgsrShaderName}' from {path}");
                    return;
                }
                bundle.Unload(true);
                Plugin.Log?.Warn($"[Upscale] Shader '{SgsrShaderName}' not found in {path}; Sgsr falls back to Bilinear.");
            }
            catch (Exception ex)
            {
                Plugin.Log?.Warn($"[Upscale] Loading {path} failed: {ex.Message}");
                _sgsrMaterial = null;
            }
        }

        public static void LogState(string state)
        {
            if (state == _lastLoggedState) return;
            _lastLoggedState = state;
            Plugin.Log?.Info($"[Upscale] {state}");
        }
    }

    internal sealed class BuiltInSgsrPresenter : MonoBehaviour
    {
        private static bool _loggedBlit;

        public RenderTexture SourceRt;
        public Material Material;

        public static void ResetLog() => _loggedBlit = false;

        private void OnRenderImage(RenderTexture src, RenderTexture dest)
        {
            if (SourceRt != null && Material != null)
            {
                Graphics.Blit(SourceRt, dest, Material, 0);
                if (!_loggedBlit)
                {
                    _loggedBlit = true;
                    string dstDesc = dest != null
                        ? $"{dest.width}x{dest.height} (x{dest.volumeDepth} slices, {dest.graphicsFormat})"
                        : "null (XR eye target)";
                    Plugin.Log?.Info($"[Upscale] Sgsr presenter blitted {SourceRt.width}x{SourceRt.height} (x{SourceRt.volumeDepth}) -> {dstDesc}");
                }
            }
            else
            {
                Graphics.Blit(src, dest);
            }
        }
    }

    internal sealed class BuiltInSgsrDriver : MonoBehaviour
    {
        private static int _lastLoggedKey;

        private Camera _mainCam;
        private Camera _presenterCam;
        private BuiltInSgsrPresenter _presenter;
        private RenderTexture _smallRt;
        private bool _active;

        public static void ResetLogKey() => _lastLoggedKey = 0;

        private void Awake()
        {
            _mainCam = GetComponent<Camera>();
        }

        private void OnDisable()
        {
            Teardown();
        }

        private void OnDestroy()
        {
            Teardown();
            if (_presenterCam != null)
            {
                Destroy(_presenterCam.gameObject);
                _presenterCam = null;
                _presenter = null;
            }
        }

        private void OnPreCull()
        {
            if (_mainCam == null) return;

            float scale = BuiltInUpscaler.ActiveScale(out var mode);
            if (mode != UpscaleMode.Sgsr || scale >= 0.99f)
            {
                if (_active) Teardown();
                return;
            }

            var mat = BuiltInUpscaler.SgsrMaterial;
            if (mat == null)
            {
                if (_active) Teardown();
                return;
            }

            // Do not hijack a camera that already has a foreign targetTexture.
            if (_mainCam.targetTexture != null && _mainCam.targetTexture != _smallRt)
            {
                if (_active) Teardown();
                return;
            }

            var eyeDesc = XRSettings.eyeTextureDesc;
            if (eyeDesc.width <= 0 || eyeDesc.height <= 0)
            {
                if (_active) Teardown();
                return;
            }

            int targetW = Mathf.Max(64, Mathf.RoundToInt(eyeDesc.width * scale));
            int targetH = Mathf.Max(64, Mathf.RoundToInt(eyeDesc.height * scale));
            int msaa = Mathf.Max(1, Mathf.Max(QualitySettings.antiAliasing, eyeDesc.msaaSamples));
            int slices = Mathf.Max(1, eyeDesc.volumeDepth);

            if (!EnsureSmallRt(eyeDesc, targetW, targetH, msaa, slices))
            {
                if (_active) Teardown();
                return;
            }

            EnsurePresenterCamera();

            if (XRSettings.renderViewportScale < 0.995f)
            {
                XRSettings.renderViewportScale = 1.0f;
            }

            _mainCam.targetTexture = _smallRt;
            BuiltInUpscaler.UpdateSgsrParams(mat, _smallRt, _mainCam);

            _presenter.SourceRt = _smallRt;
            _presenter.Material = mat;
            _presenterCam.depth = _mainCam.depth + 1f;
            if (!_presenterCam.enabled) _presenterCam.enabled = true;
            _active = true;

            int logKey = (targetW << 16) ^ targetH ^ (msaa << 3) ^ (slices << 8);
            if (logKey != _lastLoggedKey)
            {
                _lastLoggedKey = logKey;
                Plugin.Log?.Info($"[Upscale] Sgsr active: rendering {targetW}x{targetH} (x{slices} slices, MSAA {msaa}, {_smallRt.graphicsFormat}) -> {eyeDesc.width}x{eyeDesc.height} eye texture");
            }
        }

        private bool EnsureSmallRt(RenderTextureDescriptor eyeDesc, int w, int h, int msaa, int slices)
        {
            if (_smallRt != null && _smallRt.width == w && _smallRt.height == h
                && _smallRt.antiAliasing == msaa && _smallRt.volumeDepth == slices)
            {
                return true;
            }

            ReleaseSmallRt();

            var desc = eyeDesc;
            desc.width = w;
            desc.height = h;
            desc.msaaSamples = msaa;
            desc.depthBufferBits = 24;
            desc.dimension = slices > 1 ? TextureDimension.Tex2DArray : TextureDimension.Tex2D;
            desc.volumeDepth = slices;
            desc.vrUsage = slices > 1 ? VRTextureUsage.TwoEyes : VRTextureUsage.OneEye;

            var rt = new RenderTexture(desc)
            {
                name = "BeatFramer_SgsrSrc",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave
            };
            if (!rt.Create())
            {
                Destroy(rt);
                Plugin.Log?.Warn($"[Upscale] Failed to create {w}x{h}x{slices} MSAA {msaa} RenderTexture for Sgsr");
                return false;
            }

            _smallRt = rt;
            return true;
        }

        private void EnsurePresenterCamera()
        {
            if (_presenterCam != null) return;
            var go = new GameObject("BeatFramerSgsrPresenter")
            {
                hideFlags = HideFlags.HideAndDontSave
            };
            go.transform.SetParent(transform, false);
            var cam = go.AddComponent<Camera>();
            cam.cullingMask = 0;
            cam.clearFlags = CameraClearFlags.Nothing;
            cam.stereoTargetEye = StereoTargetEyeMask.Both;
            cam.targetTexture = null;
            cam.allowHDR = false;
            cam.allowMSAA = false;
            cam.useOcclusionCulling = false;
            cam.depth = _mainCam.depth + 1f;
            cam.enabled = false;
            _presenter = go.AddComponent<BuiltInSgsrPresenter>();
            _presenterCam = cam;
        }

        private void Teardown()
        {
            _active = false;
            if (_mainCam != null && _mainCam.targetTexture == _smallRt)
            {
                _mainCam.targetTexture = null;
            }
            if (_presenter != null)
            {
                _presenter.SourceRt = null;
                _presenter.Material = null;
            }
            if (_presenterCam != null)
            {
                _presenterCam.enabled = false;
            }
            ReleaseSmallRt();
        }

        private void ReleaseSmallRt()
        {
            if (_smallRt != null)
            {
                _smallRt.Release();
                Destroy(_smallRt);
                _smallRt = null;
            }
        }
    }
}
