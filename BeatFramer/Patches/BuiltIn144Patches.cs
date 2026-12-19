using System;
using System.Diagnostics;
using System.Reflection;
using BeatFramer.Configuration;
using BeatFramer.Rendering;
using BeatFramer.Telemetry;
using HarmonyLib;
using UnityEngine;
using Zenject;
using ObstacleQuality = BeatSaber.Settings.QualitySettings.ObstacleQuality;

// Additional BeatFramer 0.3.0 patches for Beat Saber 1.44.1 (Built-in RP).
// Each patch is guarded by Prepare() so a missing target never aborts Harmony.PatchAll.
namespace BeatFramer.Patches
{
    internal static class Cfg
    {
        public static PluginConfig Optimized
        {
            get
            {
                var cfg = PluginConfig.Instance;
                return cfg != null && cfg.IsOptimizedOrLite ? cfg : null;
            }
        }
    }

    // The game resets maxQueuedFrames, vSync, and renderViewportScale here on every scene transition,
    // after our activeSceneChanged handler ran. Re-apply ours afterwards.
    [HarmonyPatch]
    internal static class SettingsApplicatorPatch
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(SettingsApplicatorSO), "ApplyGraphicSettings");
        static bool Prepare() => TargetMethod() != null;

        static void Postfix() => QualityOptimizer.ReapplyAfterGameSettings();
    }

    // Camera.main is still inactive when activeSceneChanged fires, so camera tweaks never landed on scene change.
    // When built with EnableUpscaler=true, also attaches the Built-in RP SGSR1 upscaler driver to MainCamera.
    [HarmonyPatch]
    internal static class MainCameraAwakePatch
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(MainCamera), "Awake");
        static bool Prepare() => TargetMethod() != null;

        static void Postfix(MainCamera __instance)
        {
            if (__instance == null || __instance.camera == null) return;
            QualityOptimizer.ApplyCameraSettings(__instance.camera);
#if BEATFRAMER_UPSCALER
            BuiltInUpscaler.AttachToCamera(__instance.camera);
#endif
        }
    }

    // LIV mixed-reality capture: skip init when DisableLiv is enabled.
    [HarmonyPatch]
    internal static class LivInitPatch
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(LivStaticWrapper), "Init");
        static bool Prepare() => TargetMethod() != null;

        static bool Prefix() => !(Cfg.Optimized?.DisableLiv ?? false);
    }

    // Same path as the game's own burn_mark_trails=false: deactivate the object, so the floor quad and its
    // two RenderTextures are never created (skipping LateUpdate alone still draws an empty quad every frame).
    [HarmonyPatch]
    internal static class SaberBurnMarkAreaInitPatch
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(SaberBurnMarkArea), "Initialize");
        static bool Prepare() => TargetMethod() != null;

        static bool Prefix(SaberBurnMarkArea __instance)
        {
            var cfg = Cfg.Optimized;
            if (cfg == null || !(cfg.IsLiteRenderer || cfg.DisableBurnMarks)) return true;
            __instance.gameObject.SetActive(false);
            return false;
        }
    }

    [HarmonyPatch]
    internal static class SaberBurnMarkSparklesStartPatch
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(SaberBurnMarkSparkles), "Start");
        static bool Prepare() => TargetMethod() != null;

        static bool Prefix(SaberBurnMarkSparkles __instance)
        {
            var cfg = Cfg.Optimized;
            if (cfg == null || !(cfg.IsLiteRenderer || cfg.DisableBurnMarks)) return true;
            __instance.gameObject.SetActive(false);
            return false;
        }
    }

    // mirror=low makes the game spawn upside-down copies of every note and wall under the floor.
    // DisableFloorMirror already skips the mirror render; make the fake mirror follow it.
    [HarmonyPatch]
    internal static class FakeMirrorObjectsInstallerPatch
    {
        private static readonly PropertyInfo ContainerProp = AccessTools.Property(typeof(MonoInstaller), "Container");

        static MethodBase TargetMethod() => AccessTools.Method(typeof(FakeMirrorObjectsInstaller), "InstallBindings");
        static bool Prepare() => TargetMethod() != null && ContainerProp != null;

        static bool Prefix(FakeMirrorObjectsInstaller __instance)
        {
            var cfg = Cfg.Optimized;
            if (cfg == null || !(cfg.IsLiteRenderer || cfg.DisableFloorMirror)) return true;
            var container = ContainerProp.GetValue(__instance) as DiContainer;
            if (container == null) return true;
            container.Bind<FakeReflectionDynamicObjectsState>().FromInstance(FakeReflectionDynamicObjectsState.Disabled).AsSingle();
            return false;
        }
    }

    // Walls. Medium = ObstacleTextured core (5 textures, flow-map distortion) + noise-cutout glow.
    [HarmonyPatch]
    internal static class ObstacleMaterialSetterPatch
    {
        private static readonly AccessTools.FieldRef<ObstacleMaterialSetter, Renderer> CoreRenderer =
            AccessTools.FieldRefAccess<ObstacleMaterialSetter, Renderer>("_obstacleCoreRenderer");
        private static readonly AccessTools.FieldRef<ObstacleMaterialSetter, Renderer> GlowRenderer =
            AccessTools.FieldRefAccess<ObstacleMaterialSetter, Renderer>("_obstacleFakeGlowRenderer");
        private static readonly AccessTools.FieldRef<ObstacleMaterialSetter, Material> TexturedCore =
            AccessTools.FieldRefAccess<ObstacleMaterialSetter, Material>("_texturedCoreMaterial");
        private static readonly AccessTools.FieldRef<ObstacleMaterialSetter, Material> FakeGlowLW =
            AccessTools.FieldRefAccess<ObstacleMaterialSetter, Material>("_fakeGlowLWMaterial");

        static MethodBase TargetMethod() => AccessTools.Method(typeof(ObstacleMaterialSetter), "Init");
        static bool Prepare() => TargetMethod() != null;

        static void Prefix(ref ObstacleQuality obstacleQuality, ref bool screenDisplacementEffects)
        {
            var cfg = Cfg.Optimized;
            if (cfg == null) return;

            if (cfg.DisablesScreenDisplacement)
            {
                screenDisplacementEffects = false;
            }
            if (cfg.GetWallMode() == WallMode.Clean)
            {
                obstacleQuality = ObstacleQuality.Low;
            }
        }

        static void Postfix(ObstacleMaterialSetter __instance, ObstacleQuality obstacleQuality)
        {
            var cfg = Cfg.Optimized;
            if (cfg == null) return;

            try
            {
                if (obstacleQuality == ObstacleQuality.Medium && cfg.GetWallMode() == WallMode.Cheap)
                {
                    var core = CoreRenderer(__instance);
                    if (core != null && core.sharedMaterial != null && core.sharedMaterial == TexturedCore(__instance)
                        && core.sharedMaterial.name == "ObstacleTextured")
                    {
                        var cheap = WallMaterials.Cheap;
                        if (cheap != null) core.sharedMaterial = cheap;
                    }
                }

                if (cfg.PlainWallGlow && obstacleQuality != ObstacleQuality.Low)
                {
                    var glow = GlowRenderer(__instance);
                    var plain = FakeGlowLW(__instance);
                    if (glow != null && plain != null) glow.sharedMaterial = plain;
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.Warn($"[Walls] Material swap failed: {ex.Message}");
            }
        }
    }

    internal static class WallMaterials
    {
        private const string CheapPath = "Assets/Visuals/Materials/Obstacles/ObstacleTexturedCheap.mat";
        private static Material _cheap;
        private static bool _searched;

        public static void ResetSearch()
        {
            if (_cheap == null) _searched = false;
        }

        public static Material Cheap
        {
            get
            {
                if (_cheap != null) return _cheap;
                if (_searched) return null;
                _searched = true;
                try
                {
                    foreach (var bundle in AssetBundle.GetAllLoadedAssetBundles())
                    {
                        if (bundle == null || bundle.isStreamedSceneAssetBundle || !bundle.Contains(CheapPath)) continue;
                        _cheap = bundle.LoadAsset<Material>(CheapPath);
                        if (_cheap != null) break;
                    }
                    Plugin.Log?.Info(_cheap != null
                        ? "[Walls] Using ObstacleTexturedCheap for wall interiors"
                        : "[Walls] ObstacleTexturedCheap not found in loaded bundles; keeping stock walls");
                }
                catch (Exception ex)
                {
                    Plugin.Log?.Warn($"[Walls] Loading ObstacleTexturedCheap failed: {ex.Message}");
                }
                return _cheap;
            }
        }
    }

    // When the main bloom post-process is off, every TubeBloomPrePassLight turns on a sprite "baked glow" halo
    // as a stand-in. Hiding it removes a transparent draw per tube light; the tubes look less glowy.
    [HarmonyPatch]
    internal static class TubeLightHaloPatch
    {
        private static readonly AccessTools.FieldRef<TubeBloomPrePassLight, Parametric3SliceSpriteController> Sprite =
            AccessTools.FieldRefAccess<TubeBloomPrePassLight, Parametric3SliceSpriteController>("_dynamic3SliceSprite");

        static MethodBase TargetMethod() => AccessTools.Method(typeof(TubeBloomPrePassLight), "Refresh");
        static bool Prepare() => TargetMethod() != null;

        static void Postfix(TubeBloomPrePassLight __instance)
        {
            var cfg = Cfg.Optimized;
            if (cfg == null || !cfg.DisableTubeLightHalos) return;
            var sprite = Sprite(__instance);
            if (sprite != null && sprite.enabled) sprite.enabled = false;
        }
    }

    // Bloom pre-pass (fog/glow lookup texture): 4-tap box instead of 9-tap tent for the intermediate upsamples,
    // as the game's own LD bloom preset does. Explicitly selects the 18-parameter overload.
    [HarmonyPatch]
    internal static class BloomBoxUpsamplePatch
    {
        static MethodBase TargetMethod()
        {
            foreach (var m in typeof(PyramidBloomRendererSO).GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
            {
                if (m.Name != "RenderBloom") continue;
                var ps = m.GetParameters();
                if (ps.Length >= 17 && ps[ps.Length - 1].Name == "isScreenspaceEffect")
                {
                    return m;
                }
            }
            return null;
        }

        static bool Prepare() => TargetMethod() != null;

        static void Prefix(ref PyramidBloomRendererSO.Pass upsamplePass, bool isScreenspaceEffect)
        {
            var cfg = Cfg.Optimized;
            if (cfg == null || !cfg.BloomBoxUpsample || isScreenspaceEffect) return;
            if (upsamplePass == PyramidBloomRendererSO.Pass.UpsampleTent) upsamplePass = PyramidBloomRendererSO.Pass.UpsampleBox;
            else if (upsamplePass == PyramidBloomRendererSO.Pass.UpsampleTentGamma) upsamplePass = PyramidBloomRendererSO.Pass.UpsampleBoxGamma;
        }
    }

    // Zero-alloc Stopwatch timing for BloomPrePass lighting (only active when CaptureFrameTrace is on).
    [HarmonyPatch]
    internal static class BloomPrePassLightsUpdateTimingPatch
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(BloomPrePassLightsUpdateSystem), "LateUpdate");
        static bool Prepare() => TargetMethod() != null;

        static void Prefix(out long __state)
        {
            __state = PerfMonitor.TraceActive ? Stopwatch.GetTimestamp() : 0L;
        }

        static void Postfix(long __state)
        {
            if (__state != 0L) PerfMonitor.AddBloomUpdateTicks(Stopwatch.GetTimestamp() - __state);
        }
    }

    [HarmonyPatch]
    internal static class BloomPrePassRenderLightsTimingPatch
    {
        static MethodBase TargetMethod() => AccessTools.Method(typeof(BloomPrePassRendererSO), "RenderAllLights");
        static bool Prepare() => TargetMethod() != null;

        static void Prefix(out long __state)
        {
            __state = PerfMonitor.TraceActive ? Stopwatch.GetTimestamp() : 0L;
        }

        static void Postfix(long __state)
        {
            if (__state != 0L) PerfMonitor.AddBloomRenderTicks(Stopwatch.GetTimestamp() - __state);
        }
    }
}
