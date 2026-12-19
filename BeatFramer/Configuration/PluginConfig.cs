using System.Runtime.CompilerServices;
using IPA.Config.Stores;

[assembly: InternalsVisibleTo(GeneratedStore.AssemblyVisibilityTarget)]
namespace BeatFramer.Configuration
{
    public enum RenderMode
    {
        Stock = 0,
        Optimized = 1,
        LiteRenderer = 2
    }

    public enum WallMode
    {
        Stock = 0,
        Cheap = 1,
        Clean = 2
    }

    public enum UpscaleMode
    {
        Off = 0,
        Bilinear = 1,
        Sgsr = 2
    }

    internal class PluginConfig
    {
        public static PluginConfig Instance { get; set; }

        // "Stock", "Optimized", or "LiteRenderer"
        public virtual string Mode { get; set; } = nameof(RenderMode.Optimized);

        // --- Stock-renderer optimizations (active in Optimized mode; also enforced in LiteRenderer) ---
        public virtual bool DisableDesktopMirror { get; set; } = true;
        public virtual bool DisableFloorMirror { get; set; } = true;
        public virtual bool DisableMainEffectPostProcess { get; set; } = true;
        public virtual bool DisableBloomPrePass { get; set; } = false;
        public virtual bool DownscaleBloomPrePass { get; set; } = true;
        public virtual bool DisableScreenGrabPasses { get; set; } = true;
        public virtual bool DisableBurnMarks { get; set; } = true;
        public virtual bool DisableNoteDebris { get; set; } = true;
        public virtual bool DisableCutParticles { get; set; } = false;
        public virtual bool DisableShockwaves { get; set; } = true;
        public virtual bool OptimizeSaberTrails { get; set; } = true;
        public virtual bool DisableGameplayGC { get; set; } = true;
        public virtual bool OptimizeUnityQuality { get; set; } = true;
        public virtual float CameraFarClip { get; set; } = 220f;
        public virtual float RenderScale { get; set; } = 1.0f;

        // --- Additional optimizations (Optimized mode) ---
        // Wall interior: "Stock" = game setting, "Cheap" = ObstacleTexturedCheap (solo, Medium walls),
        // "Clean" = the game's Low wall materials (untextured tinted glass, plain glow; solo and multiplayer).
        public virtual string WallMode { get; set; } = nameof(Configuration.WallMode.Cheap);
        public virtual bool PlainWallGlow { get; set; } = false;
        // Multiplier for sparkle + explosion particles per note cut (the hit flash is always kept).
        public virtual float CutParticleScale { get; set; } = 0.5f;
        public virtual bool DisableDust { get; set; } = true;
        public virtual bool DisableTubeLightHalos { get; set; } = false;
        public virtual bool BloomBoxUpsample { get; set; } = true;
        public virtual bool DisableLiv { get; set; } = true;
        // QualitySettings.maxQueuedFrames = 1 (restores game's value when toggled off).
        public virtual bool LimitQueuedFrames { get; set; } = false;

        // --- In-game upscaler (Optimized mode, VR only) ---
        // "Off"; "Bilinear" = XRSettings.renderViewportScale (zero extra passes, SteamVR stretches);
        // "Sgsr" = Snapdragon GSR 1 (VR target, centre-only sharpening) via UserData/BeatFramer/upscaler.bundle.
        public virtual string UpscaleMode { get; set; } = nameof(Configuration.UpscaleMode.Off);
        public virtual float UpscaleRenderScale { get; set; } = 0.8f;
        // Keep menus at full resolution (text stays readable) and upscale only while a song is playing.
        public virtual bool UpscaleOnlyInSongs { get; set; } = true;
        // GSR "EdgeSharpness" (Qualcomm default 2.0); 1.0 = no extra sharpening. Sgsr only.
        public virtual float UpscaleSharpness { get; set; } = 2.0f;
        // Sgsr only: radius of the sharpened circle around each eye's lens centre, as a fraction of the eye image's
        // half-width; outside it the image is plain bilinear. 2 = whole image.
        public virtual float UpscaleSharpenRadius { get; set; } = 0.5f;

        // --- Custom Lightweight Renderer options (active when Mode == "LiteRenderer") ---
        public virtual bool LiteEnvironmentLights { get; set; } = true;
        public virtual bool LiteSaberTrails { get; set; } = true;
        public virtual float LiteAmbientGlow { get; set; } = 0.85f;

        // --- Telemetry ---
        public virtual bool EnablePerfLogger { get; set; } = false;
        // Per-frame capture-only CSV trace (UserData/BeatFramer/frames-*.csv), buffered in memory during songs and flushed on exit.
        public virtual bool CaptureFrameTrace { get; set; } = false;
        // In-song A/B bench (Telemetry/FrameBench.cs, config file only): comma list, e.g. "msaa1,nobloom,cullall,cull:Environment".
        public virtual string BenchExperiments { get; set; } = "";
        public virtual float BenchPhaseSeconds { get; set; } = 2.5f;

        public RenderMode GetRenderMode()
        {
            if (Mode == nameof(RenderMode.LiteRenderer)) return RenderMode.LiteRenderer;
            if (Mode == nameof(RenderMode.Stock)) return RenderMode.Stock;
            return RenderMode.Optimized;
        }

        public WallMode GetWallMode()
        {
            if (WallMode == nameof(Configuration.WallMode.Clean)) return Configuration.WallMode.Clean;
            if (WallMode == nameof(Configuration.WallMode.Stock)) return Configuration.WallMode.Stock;
            return Configuration.WallMode.Cheap;
        }

        public UpscaleMode GetUpscaleMode()
        {
            if (UpscaleMode == nameof(Configuration.UpscaleMode.Sgsr)) return Configuration.UpscaleMode.Sgsr;
            if (UpscaleMode == nameof(Configuration.UpscaleMode.Bilinear)) return Configuration.UpscaleMode.Bilinear;
            return Configuration.UpscaleMode.Off;
        }

        public bool IsOptimizedOrLite => GetRenderMode() != RenderMode.Stock;
        public bool IsLiteRenderer => GetRenderMode() == RenderMode.LiteRenderer;
        public bool DisablesScreenDisplacement => IsLiteRenderer || (IsOptimizedOrLite && DisableScreenGrabPasses);

        public virtual void Changed() { }
    }
}
