using System;
using BeatFramer.Configuration;
using UnityEngine;
using UnityEngine.Scripting;
using UnityEngine.XR;

namespace BeatFramer.Rendering
{
    internal static class QualityOptimizer
    {
        private static bool _gcDisabledByUs;
        private static bool _savedAutoSyncTransforms = true;
        private static bool _queuedFramesSetByUs;
        private static int _gameMaxQueuedFrames = -1;
        private static bool _physicsTunedByUs;
        private static bool _viewportScaleSetByUs;
        private static float _gameViewportScale = 1.0f;

        // Scene change or UI: render settings plus the gameplay-only CPU tweaks.
        public static void ApplyGlobalSettings(string reason)
        {
            var cfg = PluginConfig.Instance;
            if (cfg == null) return;

            try
            {
                ApplyRenderSettings(cfg);
                ApplyGameplayCpuSettings(cfg, reason);
                ApplyCameraSettings(Camera.main);

                Plugin.Log?.Info($"[QualityOptimizer] Applied ({reason}): Mode={cfg.Mode}, GameView={XRSettings.gameViewRenderMode}, ViewportScale={XRSettings.renderViewportScale:F2}, MaxQueued={QualitySettings.maxQueuedFrames}, GC={GarbageCollector.GCMode}, AutoSync={Physics.autoSyncTransforms}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.Warn($"[QualityOptimizer] Error applying settings ({reason}): {ex.Message}");
            }
        }

        // Called after SettingsApplicatorSO.ApplyGraphicSettings, which resets maxQueuedFrames, vSync,
        // and renderViewportScale on every scene transition.
        // Must not touch GC/physics: the game calls it while a song is loading.
        public static void ReapplyAfterGameSettings()
        {
            var cfg = PluginConfig.Instance;
            if (cfg == null) return;
            try
            {
                _gameViewportScale = XRSettings.renderViewportScale;
                _viewportScaleSetByUs = false;
                ApplyRenderSettings(cfg);
            }
            catch (Exception ex)
            {
                Plugin.Log?.Warn($"[QualityOptimizer] Error re-applying after game settings: {ex.Message}");
            }
        }

        private static void ApplyRenderSettings(PluginConfig cfg)
        {
            bool optimized = cfg.IsOptimizedOrLite;

            // Desktop mirror window presentation: stop blitting VR eyes to the desktop window
            XRSettings.gameViewRenderMode = optimized && cfg.DisableDesktopMirror
                ? GameViewRenderMode.None
                : GameViewRenderMode.LeftEye;

            float desiredViewportScale = 1.0f;
            bool overrideViewport = false;
#if BEATFRAMER_UPSCALER
            // Coordinate XRSettings.renderViewportScale with BuiltInUpscaler:
            // - If upscaler is active in Bilinear mode (or Sgsr fallback), use UpscaleRenderScale.
            // - If upscaler is active in Sgsr mode, force renderViewportScale = 1.0 so OpenXR submits the full
            //   upscaled eye texture while BuiltInSgsrDriver renders MainCamera into a smaller offscreen target.
            overrideViewport = BuiltInUpscaler.TryGetDesiredViewportScale(out desiredViewportScale);
#endif
            if (!overrideViewport && optimized && Mathf.Abs(cfg.RenderScale - 1f) > 0.005f)
            {
                desiredViewportScale = Mathf.Clamp(cfg.RenderScale, 0.5f, 1.4f);
                overrideViewport = true;
            }

            if (overrideViewport)
            {
                if (!_viewportScaleSetByUs)
                {
                    _gameViewportScale = XRSettings.renderViewportScale;
                    _viewportScaleSetByUs = true;
                }
                if (Mathf.Abs(XRSettings.renderViewportScale - desiredViewportScale) > 0.005f)
                {
                    XRSettings.renderViewportScale = desiredViewportScale;
                }
            }
            else if (_viewportScaleSetByUs)
            {
                XRSettings.renderViewportScale = _gameViewportScale;
                _viewportScaleSetByUs = false;
            }

            if (optimized && cfg.OptimizeUnityQuality)
            {
                QualitySettings.shadows = ShadowQuality.Disable;
                QualitySettings.pixelLightCount = 0;
                QualitySettings.softParticles = false;
                QualitySettings.realtimeReflectionProbes = false;
                QualitySettings.anisotropicFiltering = AnisotropicFiltering.Disable;
                QualitySettings.vSyncCount = 0;
                QualitySettings.skinWeights = SkinWeights.TwoBones;
            }

            // Frame pacing change, not a pure GPU saving: caps CPU run-ahead. Off by default; A/B it on its own.
            // Turning the option off restores the game's value instead of leaving 1 until the game re-applies its settings.
            if (optimized && cfg.LimitQueuedFrames)
            {
                if (QualitySettings.maxQueuedFrames != 1)
                {
                    _gameMaxQueuedFrames = QualitySettings.maxQueuedFrames;
                    _queuedFramesSetByUs = true;
                    QualitySettings.maxQueuedFrames = 1;
                }
            }
            else if (_queuedFramesSetByUs)
            {
                QualitySettings.maxQueuedFrames = _gameMaxQueuedFrames;
                _queuedFramesSetByUs = false;
            }
        }

        private static void ApplyGameplayCpuSettings(PluginConfig cfg, string reason)
        {
            bool optimized = cfg.IsOptimizedOrLite;
            bool isGameplay = reason == "GameCore" || (reason != null && reason.Contains("Gameplay"));

            // Gameplay-only physics tweak (restored on menu return)
            if (optimized && isGameplay && cfg.OptimizeUnityQuality)
            {
                if (!_physicsTunedByUs)
                {
                    _savedAutoSyncTransforms = Physics.autoSyncTransforms;
                    _physicsTunedByUs = true;
                }
                Physics.autoSyncTransforms = false;
            }
            else if (_physicsTunedByUs)
            {
                Physics.autoSyncTransforms = _savedAutoSyncTransforms;
                _physicsTunedByUs = false;
            }

            // Pause GC during gameplay to eliminate mid-song frame spikes; collect cleanly on exit
            if (optimized && isGameplay && cfg.DisableGameplayGC)
            {
                if (!_gcDisabledByUs && GarbageCollector.GCMode != GarbageCollector.Mode.Disabled)
                {
                    GarbageCollector.GCMode = GarbageCollector.Mode.Disabled;
                    _gcDisabledByUs = true;
                }
            }
            else if (_gcDisabledByUs)
            {
                GarbageCollector.GCMode = GarbageCollector.Mode.Enabled;
                _gcDisabledByUs = false;
                GC.Collect(0, GCCollectionMode.Optimized, false);
            }
        }

        // Main camera tweaks. Also called from MainCamera.Awake, because on scene change the camera
        // is not active yet when activeSceneChanged fires (Camera.main is null then).
        public static void ApplyCameraSettings(Camera cam)
        {
            var cfg = PluginConfig.Instance;
            if (cam == null || cfg == null || !cfg.IsOptimizedOrLite || !cfg.OptimizeUnityQuality) return;

            if (cfg.IsLiteRenderer)
            {
                cam.allowHDR = false;
            }
            cam.depthTextureMode = DepthTextureMode.None;
            float clip = Mathf.Clamp(cfg.CameraFarClip, 60f, 5000f);
            if (cam.farClipPlane > clip)
            {
                cam.farClipPlane = clip;
            }
        }
    }
}
