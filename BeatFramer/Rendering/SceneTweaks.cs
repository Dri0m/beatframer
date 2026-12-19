using System;
using System.Collections.Generic;
using BeatFramer.Configuration;
using BeatFramer.Patches;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace BeatFramer.Rendering
{
    // One-time tweaks on objects in freshly loaded scenes (environments load as additive scenes).
    internal static class SceneTweaks
    {
        private static readonly List<GameObject> Roots = new List<GameObject>();
        private static readonly List<ParticleSystem> Systems = new List<ParticleSystem>();

        public static void OnSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            WallMaterials.ResetSearch();
#if BEATFRAMER_UPSCALER
            BuiltInUpscaler.Preload();
#endif

            var cfg = PluginConfig.Instance;
            if (cfg == null || !cfg.IsOptimizedOrLite || !cfg.DisableDust || !scene.IsValid()) return;

            try
            {
                int count = 0;
                scene.GetRootGameObjects(Roots);
                foreach (var root in Roots)
                {
                    root.GetComponentsInChildren(true, Systems);
                    foreach (var ps in Systems)
                    {
                        // Ambient floating dust: a ~1000-particle alpha-blended system across the whole view.
                        if (ps == null || !ps.gameObject.name.StartsWith("DustPS", StringComparison.Ordinal)) continue;
                        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
                        ps.gameObject.SetActive(false);
                        count++;
                    }
                }
                if (count > 0)
                {
                    Plugin.Log?.Info($"[SceneTweaks] Disabled {count} dust particle system(s) in scene '{scene.name}'");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log?.Warn($"[SceneTweaks] Dust removal failed in '{scene.name}': {ex.Message}");
            }
            finally
            {
                Roots.Clear();
                Systems.Clear();
            }
        }
    }
}
