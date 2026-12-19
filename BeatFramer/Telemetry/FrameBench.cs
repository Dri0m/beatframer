using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BeatFramer.Configuration;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace BeatFramer.Telemetry
{
    /// <summary>
    /// In-song A/B bench. Reads the OpenXR runtime's per-frame app GPU time (XR_META_performance_metrics, exposed by
    /// Unity's OpenXR plugin as the XRStats tag "perfmetrics.appgputime") and, while a song plays, alternates the
    /// baseline with one experiment at a time (base, e1, base, e2, ...; BenchPhaseSeconds each). Each experiment's
    /// cost is the difference to the mean of the baseline phases on either side, so song sections that are heavier
    /// or lighter cancel out. Results go to the log and UserData/BeatFramer/bench.log when the song ends.
    /// Config: BenchExperiments = comma list of msaa1, nobloom, cullall, cull:LayerName (empty = off).
    /// Nothing is allocated per frame (BeatFramer pauses the GC in songs).
    /// </summary>
    internal class FrameBench : MonoBehaviour
    {
        // Read by BloomPrePassPatch (Patches/RenderOptimizationPatches.cs).
        internal static bool SkipBloomPrePass;

        private const string GpuTag = "perfmetrics.appgputime";
        private const string CpuTag = "perfmetrics.appcputime";
        private const int WarmupFrames = 40;
        private const int MaxPhases = 4096;
        private const int MaxSamplesPerExp = 60000;

        private abstract class Experiment
        {
            public string Name;
            public bool Logged;
            public abstract void Apply();
            public abstract void Revert();
        }

        private sealed class Baseline : Experiment
        {
            public Baseline() { Name = "base"; }
            public override void Apply() { }
            public override void Revert() { }
        }

        private sealed class Msaa1 : Experiment
        {
            private int _old = -1;
            public Msaa1() { Name = "msaa1"; }
            public override void Apply()
            {
                _old = QualitySettings.antiAliasing; QualitySettings.antiAliasing = 1;
                if (!Logged) { Logged = true; Plugin.Log?.Info($"[Bench] {Name}: QualitySettings AA {_old} -> 1"); }
            }
            public override void Revert() { if (_old >= 0) QualitySettings.antiAliasing = _old; _old = -1; }
        }

        private sealed class NoBloom : Experiment
        {
            public NoBloom() { Name = "nobloom"; }
            public override void Apply() { SkipBloomPrePass = true; }
            public override void Revert() { SkipBloomPrePass = false; }
        }

        private sealed class Cull : Experiment
        {
            private readonly int _removeMask;   // -1 = everything
            private Camera _cam;
            private int _oldMask;
            public Cull(string name, int removeMask) { Name = name; _removeMask = removeMask; }
            public override void Apply()
            {
                _cam = Camera.main;
                if (_cam == null)
                {
                    if (!Logged) { Logged = true; Plugin.Log?.Warn($"[Bench] {Name}: no main camera, experiment does nothing"); }
                    return;
                }
                _oldMask = _cam.cullingMask;
                _cam.cullingMask = _removeMask == -1 ? 0 : (_oldMask & ~_removeMask);
                if (!Logged) { Logged = true; Plugin.Log?.Info($"[Bench] {Name}: camera '{_cam.name}' mask 0x{_oldMask:X8} -> 0x{_cam.cullingMask:X8}"); }
            }
            public override void Revert()
            {
                if (_cam != null) _cam.cullingMask = _oldMask;
                _cam = null;
            }
        }

        private struct Phase
        {
            public int Exp;
            public int N;
            public double GpuSum;
            public int NCpu;
            public double CpuSum;
            public double DtSum;
            public int Over;
            public int NFtm;
            public double MainSum, WaitSum, RenderSum, FtmGpuSum;
        }

        private readonly List<XRDisplaySubsystem> _displays = new List<XRDisplaySubsystem>();
        private XRDisplaySubsystem _display;
        private readonly List<Experiment> _exps = new List<Experiment>();
        private float[][] _gpu;
        private int[] _gpuCount;
        private bool[] _dumped;
        private readonly Phase[] _phases = new Phase[MaxPhases];
        private int _phaseCount;
        private int _cycle;              // index into the base/exp sequence
        private int _frameInPhase;
        private int _phaseFrames;
        private bool _inSong;
        private bool _active;
        private string _configured;
        private string _scene = "";
        private int _sceneFrames;
        private float _budgetMs = 1000f / 144f;
        private bool _loggedUnits;
        private string _gpuSource = "";
        private string _logPath;
        private readonly FrameTiming[] _ftm = new FrameTiming[1];
        private bool _ftmEnabled;

        private void Awake()
        {
            _logPath = Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BeatFramer", "bench.log");
            SceneManager.activeSceneChanged += OnSceneChanged;
        }

        private void OnDestroy()
        {
            SceneManager.activeSceneChanged -= OnSceneChanged;
            EndSong();
        }

        private void OnSceneChanged(Scene prev, Scene next)
        {
            EndSong();
            _scene = next.name ?? "";
            _sceneFrames = 0;
            if (_scene == "GameCore" || _scene.Contains("Gameplay")) BeginSong();
        }

        private void BeginSong()
        {
            var cfg = PluginConfig.Instance;
            string list = cfg?.BenchExperiments ?? "";
            if (list != _configured) Build(list);
            _active = _exps.Count > 1;
            _inSong = true;
            if (!_active) return;

            float hz = 144f;
            var disp = Display();
            if (disp != null && disp.TryGetDisplayRefreshRate(out float rate) && rate > 1f) hz = rate;
            _budgetMs = 1000f / hz;
            _phaseFrames = Mathf.Max(WarmupFrames + 30, Mathf.RoundToInt(Mathf.Clamp(cfg.BenchPhaseSeconds, 0.5f, 30f) * hz));
            _phaseCount = 0;
            _cycle = 0;
            _frameInPhase = 0;
            for (int i = 0; i < _exps.Count; i++) { _gpuCount[i] = 0; _dumped[i] = false; }
            _loggedUnits = false;
            _gpuSource = "";
            _phases[0] = new Phase { Exp = 0 };
            _ftmEnabled = FrameTimingManager.IsFeatureEnabled();
            Plugin.Log?.Info($"[Bench] Song started: {_exps.Count - 1} experiments, {_phaseFrames} frames per phase at {hz:F0} Hz, FrameTimingManager {(_ftmEnabled ? "on" : "off")}");
            LogEnvironment();
        }

        private void Build(string list)
        {
            _configured = list;
            foreach (var e in _exps) e.Revert();
            _exps.Clear();
            _exps.Add(new Baseline());
            foreach (string raw in list.Split(new[] { ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries))
            {
                string s = raw.Trim();
                if (s == "msaa1") _exps.Add(new Msaa1());
                else if (s == "nobloom") _exps.Add(new NoBloom());
                else if (s == "cullall") _exps.Add(new Cull("cullall", -1));
                else if (s.StartsWith("cull:"))
                {
                    int mask = 0;
                    foreach (string ln in s.Substring(5).Split('+'))
                    {
                        int layer = LayerMask.NameToLayer(ln);
                        if (layer < 0 && int.TryParse(ln, out int n) && n >= 0 && n < 32) layer = n;
                        if (layer >= 0) mask |= 1 << layer;
                        else Plugin.Log?.Warn($"[Bench] Unknown layer '{ln}' in {s}");
                    }
                    if (mask != 0) _exps.Add(new Cull(s, mask));
                }
                else Plugin.Log?.Warn($"[Bench] Unknown experiment '{s}'");
            }
            _gpu = new float[_exps.Count][];
            _gpuCount = new int[_exps.Count];
            _dumped = new bool[_exps.Count];
            for (int i = 0; i < _exps.Count; i++) _gpu[i] = new float[MaxSamplesPerExp];
        }

        private void LogEnvironment()
        {
            try
            {
                var sb = new StringBuilder("[Bench] Layers:");
                for (int i = 0; i < 32; i++)
                {
                    string n = LayerMask.LayerToName(i);
                    if (!string.IsNullOrEmpty(n)) sb.Append($" {i}={n}");
                }
                var cam = Camera.main;
                if (cam != null) sb.Append($" | main camera '{cam.name}' mask 0x{cam.cullingMask:X8}");
                Plugin.Log?.Info(sb.ToString());
            }
            catch (Exception ex) { Plugin.Log?.Warn($"[Bench] Layer dump failed: {ex.Message}"); }
        }

        private XRDisplaySubsystem Display()
        {
            if (_display != null && _display.running) return _display;
            _display = null;
            SubsystemManager.GetSubsystems(_displays);
            foreach (var d in _displays)
            {
                if (d.running) { _display = d; break; }
            }
            return _display;
        }

        private void Update()
        {
            _sceneFrames++;

            if (!_inSong || !_active) return;
            var display = Display();
            if (display == null) return;

            bool haveGpu = UnityEngine.XR.Provider.XRStats.TryGetStat(display, GpuTag, out float gpu);
            bool haveCpu = UnityEngine.XR.Provider.XRStats.TryGetStat(display, CpuTag, out float cpu);
            if (!_loggedUnits && _sceneFrames == 300)
            {
                _loggedUnits = true;
                UnityEngine.XR.Provider.XRStats.TryGetStat(display, "GPUAppLastFrameTime", out float legacy);
                Plugin.Log?.Info($"[Bench] Stats: {GpuTag}={(haveGpu ? gpu.ToString("F3") : "n/a")}, {CpuTag}={(haveCpu ? cpu.ToString("F3") : "n/a")}, GPUAppLastFrameTime={legacy:F4}");
            }
            bool haveFtm = false;
            if (_ftmEnabled)
            {
                FrameTimingManager.CaptureFrameTimings();
                haveFtm = FrameTimingManager.GetLatestTimings(1, _ftm) == 1;
            }
            // Seconds -> ms if a runtime reports seconds; fall back to Unity's own GPU timer when the runtime has none.
            if (haveGpu && gpu > 0f && gpu < 0.05f) gpu *= 1000f;
            if (haveGpu) _gpuSource = GpuTag;
            else if (haveFtm && _ftm[0].gpuFrameTime > 0.0) { gpu = (float)_ftm[0].gpuFrameTime; haveGpu = true; _gpuSource = "FrameTimingManager.gpuFrameTime"; }
            if (!haveGpu) return;

            int exp = _phases[_phaseCount].Exp;
            _frameInPhase++;
            // Once per experiment, inside its warm-up (not measured): log the XR target.
            // The baseline is logged in its second phase, after the song intro.
            if (_frameInPhase == 10 && !_dumped[exp] && (exp != 0 || _cycle >= 2))
            {
                _dumped[exp] = true;
                LogXrTarget();
            }
            if (_frameInPhase > WarmupFrames && gpu > 0f && gpu < 100f)
            {
                ref Phase p = ref _phases[_phaseCount];
                p.N++;
                p.GpuSum += gpu;
                p.DtSum += Time.unscaledDeltaTime * 1000.0;
                if (haveCpu && cpu > 0f && cpu < 100f) { p.NCpu++; p.CpuSum += cpu; }
                if (gpu > _budgetMs) p.Over++;
                if (haveFtm)
                {
                    p.NFtm++;
                    p.MainSum += _ftm[0].cpuMainThreadFrameTime;
                    p.WaitSum += _ftm[0].cpuMainThreadPresentWaitTime;
                    p.RenderSum += _ftm[0].cpuRenderThreadFrameTime;
                    p.FtmGpuSum += _ftm[0].gpuFrameTime;
                }
                if (_gpuCount[exp] < MaxSamplesPerExp) _gpu[exp][_gpuCount[exp]++] = gpu;
            }

            if (_frameInPhase >= _phaseFrames && _phaseCount + 1 < MaxPhases)
            {
                _exps[exp].Revert();
                _cycle++;
                int nextExp = (_cycle & 1) == 0 ? 0 : 1 + ((_cycle >> 1) % (_exps.Count - 1));
                _phaseCount++;
                _phases[_phaseCount] = new Phase { Exp = nextExp };
                _frameInPhase = 0;
                _exps[nextExp].Apply();
                // After each full round (every experiment once), append a partial report to bench.log so a crash
                // or force-quit mid-song still leaves data. A few KB per round.
                if (nextExp == 0 && _cycle > 0 && (_cycle % (2 * (_exps.Count - 1))) == 0)
                {
                    try { Report(true); } catch { }
                }
            }
        }

        private static int _preRenderLogs;
        private static void OnPreRenderProbe(Camera cam)
        {
            if (cam == null || cam != Camera.main || _preRenderLogs <= 0) return;
            _preRenderLogs--;
            var t = cam.activeTexture;
            Plugin.Log?.Info($"[Bench] Rendering into: {(t != null ? $"{t.name} {t.width}x{t.height}x{t.volumeDepth} AA {t.antiAliasing} bindMS {t.bindTextureMS} {t.graphicsFormat}" : "null (back buffer)")} | QualitySettings AA {QualitySettings.antiAliasing}");
            if (_preRenderLogs == 0) Camera.onPreRender -= OnPreRenderProbe;
        }

        private void LogXrTarget()
        {
            if (_preRenderLogs == 0) { _preRenderLogs = 1; Camera.onPreRender += OnPreRenderProbe; }
            try
            {
                var d = Display();
                string rt = "n/a";
                if (d != null)
                {
                    var tex = d.GetRenderTextureForRenderPass(0);
                    if (tex != null)
                        rt = $"{tex.width}x{tex.height}x{tex.volumeDepth} {tex.graphicsFormat} AA {tex.antiAliasing} bindMS {tex.bindTextureMS} depth {tex.depthStencilFormat} dim {tex.dimension}";
                }
                Plugin.Log?.Info($"[Bench] XR eye texture: {rt} | XRSettings eye texture {XRSettings.eyeTextureWidth}x{XRSettings.eyeTextureHeight} desc MSAA {XRSettings.eyeTextureDesc.msaaSamples} mode {XRSettings.stereoRenderingMode} | camera '{(Camera.main != null ? Camera.main.name : "n/a")}' allowMSAA {(Camera.main != null && Camera.main.allowMSAA)} target {(Camera.main != null && Camera.main.targetTexture != null ? Camera.main.targetTexture.antiAliasing.ToString() : "none")} active RT AA {(RenderTexture.active != null ? RenderTexture.active.antiAliasing.ToString() : "none")} | QualitySettings AA {QualitySettings.antiAliasing} maxQueued {QualitySettings.maxQueuedFrames}");
            }
            catch (Exception ex) { Plugin.Log?.Warn($"[Bench] XR target log failed: {ex.Message}"); }
        }

        private void EndSong()
        {
            if (!_inSong) return;
            _inSong = false;
            if (!_active) return;
            _active = false;
            int last = _phases[_phaseCount].Exp;
            _exps[last].Revert();
            SkipBloomPrePass = false;
                        try { Report(false); }
            catch (Exception ex) { Plugin.Log?.Warn($"[Bench] Report failed: {ex}"); }
        }

        private static double PhaseMean(in Phase p) => p.N > 0 ? p.GpuSum / p.N : double.NaN;
        private double PhaseMeanIfFull(in Phase p) => p.N >= (_phaseFrames - WarmupFrames) / 2 ? p.GpuSum / p.N : double.NaN;

        private void Report(bool partial)
        {
            var sb = new StringBuilder();
            sb.AppendLine($"{DateTime.Now:yyyy-MM-dd HH:mm:ss} bench | phases {_phaseCount + 1} x {_phaseFrames} frames (first {WarmupFrames} skipped) | budget {_budgetMs:F2} ms | GPU = {_gpuSource}{(partial ? " | PARTIAL (song still running)" : "")}");
            sb.AppendLine("exp | frames | GPU p50 / p90 / mean | over-budget % | runtime CPU mean | Unity main / present-wait / render thread / Unity GPU mean | mean frame interval ms | paired dGPU vs neighbouring base (mean +- s.e., n phases)");
            for (int e = 0; e < _exps.Count; e++)
            {
                int n = _gpuCount[e];
                if (n == 0) { sb.AppendLine($"{_exps[e].Name} | 0"); continue; }
                Array.Sort(_gpu[e], 0, n);
                double sum = 0; for (int i = 0; i < n; i++) sum += _gpu[e][i];
                float p50 = _gpu[e][n / 2], p90 = _gpu[e][Math.Min(n - 1, (int)(n * 0.9))];
                int over = 0, frames = 0, nCpu = 0, nFtm = 0; double dtSum = 0, cpuSum = 0, mainSum = 0, waitSum = 0, renderSum = 0, ftmGpuSum = 0;
                double dSum = 0, dSq = 0; int dN = 0;
                for (int k = 0; k <= _phaseCount; k++)
                {
                    ref Phase p = ref _phases[k];
                    if (p.Exp != e) continue;
                    over += p.Over; frames += p.N; nCpu += p.NCpu; cpuSum += p.CpuSum;
                    nFtm += p.NFtm; mainSum += p.MainSum; waitSum += p.WaitSum; renderSum += p.RenderSum; ftmGpuSum += p.FtmGpuSum;
                    dtSum += p.DtSum;
                    if (e == 0 || p.N < (_phaseFrames - WarmupFrames) / 2) continue;   // partial / interrupted phase
                    double before = k > 0 ? PhaseMeanIfFull(_phases[k - 1]) : double.NaN;
                    double after = k < _phaseCount ? PhaseMeanIfFull(_phases[k + 1]) : double.NaN;
                    double baseMean = double.IsNaN(before) ? after : double.IsNaN(after) ? before : 0.5 * (before + after);
                    if (double.IsNaN(baseMean)) continue;
                    double d = PhaseMean(p) - baseMean;
                    dSum += d; dSq += d * d; dN++;
                }
                string paired = "";
                if (dN > 0)
                {
                    double m = dSum / dN;
                    double se = dN > 1 ? Math.Sqrt(Math.Max(0, (dSq - dN * m * m) / (dN - 1)) / dN) : double.NaN;
                    paired = $" | {m:+0.00;-0.00} +- {se:F2} ms (n {dN})";
                }
                string cpuStr = nCpu > 0 ? $"{cpuSum / nCpu:F2}" : "n/a";
                cpuStr += nFtm > 0 ? $" | {mainSum / nFtm:F2} / {waitSum / nFtm:F2} / {renderSum / nFtm:F2} / {ftmGpuSum / nFtm:F2}" : " | n/a";
                sb.AppendLine($"{_exps[e].Name} | {n} | {p50:F2} / {p90:F2} / {sum / n:F2} | {100.0 * over / Math.Max(1, frames):F1} | {cpuStr} | interval {dtSum / Math.Max(1, frames):F2}{paired}");
            }
            string text = sb.ToString();
            if (!partial)
                foreach (string line in text.Split('\n'))
                    if (line.Length > 0) Plugin.Log?.Info("[Bench] " + line.TrimEnd('\r'));
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(_logPath));
                File.AppendAllText(_logPath, text + Environment.NewLine);
            }
            catch { }
        }
    }
}
