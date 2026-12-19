using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using BeatFramer.Configuration;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR;

namespace BeatFramer.Telemetry
{
    /// <summary>
    /// Per-scene frame-time logger (perf.log) plus zero-allocation per-frame capture-only CSV trace
    /// (UserData/BeatFramer/frames-*.csv) buffered in memory during songs and flushed after returning to menu.
    /// </summary>
    internal class PerfMonitor : MonoBehaviour
    {
        private const int MaxSamples = 18000;
        private const int MaxTraceFrames = 50000; // ~5.7 minutes at 144 Hz

        private struct TraceFrame
        {
            public long UtcMs;
            public float MonoMs;
            public float DtMs;
            public float MainMs;
            public float RenderMs;
            public float WaitPresentMs;
            public float WaitFpsMs;
            public float XrGpuMs;
            public float XrCpuMs;
            public float BloomUpdateMs;
            public float BloomRenderMs;
            public int DrawCalls;
            public int SetPass;
            public int Tris;
            public short Gc0Delta;
            public short Gc1Delta;
            public short Gc2Delta;
        }

        // Read by BloomPrePassLightsUpdateTimingPatch / BloomPrePassRenderLightsTimingPatch
        // (zero alloc, only active during gameplay when CaptureFrameTrace is on).
        internal static volatile bool TraceActive;
        private static long _frameBloomUpdateTicks;
        private static long _frameBloomRenderTicks;
        private static readonly double TicksToMs = 1000.0 / Stopwatch.Frequency;

        internal static void AddBloomUpdateTicks(long ticks) => _frameBloomUpdateTicks += ticks;
        internal static void AddBloomRenderTicks(long ticks) => _frameBloomRenderTicks += ticks;

        private readonly float[] _frameMs = new float[MaxSamples];
        private TraceFrame[] _trace;
        private int _traceCount;
        private long _sceneStartTicks;
        private bool _isGameplayScene;

        private int _sampleCount;
        private int _totalFrames;
        private double _sumMs;
        private string _sceneName = "";
        private int _gc0Start, _gc1Start, _gc2Start;
        private int _prevGc0, _prevGc1, _prevGc2;
        private string _dataDir;
        private string _logPath;

        private ProfilerRecorder _mainThreadRec;
        private ProfilerRecorder _renderThreadRec;
        private ProfilerRecorder _waitPresentRec;
        private ProfilerRecorder _waitFpsRec;
        private ProfilerRecorder _drawCallsRec;
        private ProfilerRecorder _setPassRec;
        private ProfilerRecorder _trisRec;
        private bool _recordersStarted;

        private readonly List<XRDisplaySubsystem> _xrDisplays = new List<XRDisplaySubsystem>();
        private XRDisplaySubsystem _xrDisplay;

        private double _sumMainMs, _sumRenderMs, _sumDrawCalls, _sumSetPass, _sumTris;
        private int _profSamples;

        private void Awake()
        {
            _dataDir = Path.Combine(IPA.Utilities.UnityGame.UserDataPath, "BeatFramer");
            try
            {
                Directory.CreateDirectory(_dataDir);
                _logPath = Path.Combine(_dataDir, "perf.log");
            }
            catch
            {
                _dataDir = null;
                _logPath = null;
            }

            SceneManager.activeSceneChanged += OnSceneChanged;
            ResetStats(SceneManager.GetActiveScene().name);
        }

        private void EnsureRecordersStarted()
        {
            if (_recordersStarted) return;
            _recordersStarted = true;
            _mainThreadRec = TryStartRecorder(ProfilerCategory.Internal, "Main Thread");
            _renderThreadRec = TryStartRecorder(ProfilerCategory.Internal, "Render Thread");
            _waitPresentRec = TryStartRecorder(ProfilerCategory.Internal, "Gfx.WaitForPresentOnGfxThread");
            if (!_waitPresentRec.Valid)
                _waitPresentRec = TryStartRecorder(ProfilerCategory.Render, "Gfx.WaitForPresentOnGfxThread");
            _waitFpsRec = TryStartRecorder(ProfilerCategory.Internal, "WaitForTargetFPS");
            if (!_waitFpsRec.Valid)
                _waitFpsRec = TryStartRecorder(ProfilerCategory.Render, "WaitForTargetFPS");
            _drawCallsRec = TryStartRecorder(ProfilerCategory.Render, "Draw Calls Count");
            _setPassRec = TryStartRecorder(ProfilerCategory.Render, "SetPass Calls Count");
            _trisRec = TryStartRecorder(ProfilerCategory.Render, "Triangles Count");

            Plugin.Log?.Info(
                $"[Perf] Recorders: Main={_mainThreadRec.Valid} Render={_renderThreadRec.Valid} " +
                $"WaitPresent={_waitPresentRec.Valid} WaitFPS={_waitFpsRec.Valid} " +
                $"DrawCalls={_drawCallsRec.Valid} SetPass={_setPassRec.Valid} Tris={_trisRec.Valid}");
        }

        private static ProfilerRecorder TryStartRecorder(ProfilerCategory category, string name)
        {
            try
            {
                return ProfilerRecorder.StartNew(category, name, 1);
            }
            catch
            {
                return default;
            }
        }

        private void OnDestroy()
        {
            TraceActive = false;
            FlushStats();
            SceneManager.activeSceneChanged -= OnSceneChanged;
            DisposeRecorder(ref _mainThreadRec);
            DisposeRecorder(ref _renderThreadRec);
            DisposeRecorder(ref _waitPresentRec);
            DisposeRecorder(ref _waitFpsRec);
            DisposeRecorder(ref _drawCallsRec);
            DisposeRecorder(ref _setPassRec);
            DisposeRecorder(ref _trisRec);
        }

        private static void DisposeRecorder(ref ProfilerRecorder rec)
        {
            if (rec.Valid) rec.Dispose();
        }

        private void OnSceneChanged(Scene prev, Scene next)
        {
            TraceActive = false;
            FlushStats();
            ResetStats(next.name);
        }

        private void ResetStats(string sceneName)
        {
            _sceneName = sceneName ?? "Unknown";
            _isGameplayScene = _sceneName == "GameCore" || _sceneName.Contains("Gameplay");
            _sampleCount = 0;
            _totalFrames = 0;
            _traceCount = 0;
            _sumMs = 0.0;
            _sumMainMs = _sumRenderMs = _sumDrawCalls = _sumSetPass = _sumTris = 0.0;
            _profSamples = 0;
            _gc0Start = _prevGc0 = GC.CollectionCount(0);
            _gc1Start = _prevGc1 = GC.CollectionCount(1);
            _gc2Start = _prevGc2 = GC.CollectionCount(2);
            _sceneStartTicks = Stopwatch.GetTimestamp();
            _frameBloomUpdateTicks = 0;
            _frameBloomRenderTicks = 0;

            RefreshXrDisplay();

            var cfg = PluginConfig.Instance;
            bool wantTrace = cfg != null && cfg.CaptureFrameTrace && _isGameplayScene;
            if (wantTrace && _trace == null)
            {
                _trace = new TraceFrame[MaxTraceFrames];
            }
            TraceActive = wantTrace;
        }

        private void RefreshXrDisplay()
        {
            _xrDisplay = null;
            try
            {
                _xrDisplays.Clear();
                SubsystemManager.GetSubsystems(_xrDisplays);
                for (int i = 0; i < _xrDisplays.Count; i++)
                {
                    if (_xrDisplays[i] != null && _xrDisplays[i].running)
                    {
                        _xrDisplay = _xrDisplays[i];
                        break;
                    }
                }
            }
            catch { }
        }

        private void Update()
        {
            var cfg = PluginConfig.Instance;
            if (cfg == null) return;
            bool doLog = cfg.EnablePerfLogger;
            bool doTrace = cfg.CaptureFrameTrace && _isGameplayScene && _trace != null;
            TraceActive = doTrace;
            if (!doLog && !doTrace) return;
            EnsureRecordersStarted();

            float dtMs = Time.unscaledDeltaTime * 1000f;
            if (dtMs <= 0.1f || dtMs > 2000f)
            {
                _frameBloomUpdateTicks = 0;
                _frameBloomRenderTicks = 0;
                return;
            }

            if (doLog && dtMs <= 500f)
            {
                _totalFrames++;
                _sumMs += dtMs;
                if (_sampleCount < MaxSamples)
                {
                    _frameMs[_sampleCount++] = dtMs;
                }

                if ((_totalFrames & 3) == 0)
                {
                    _profSamples++;
                    if (_mainThreadRec.Valid) _sumMainMs += _mainThreadRec.LastValue * 1e-6;
                    if (_renderThreadRec.Valid) _sumRenderMs += _renderThreadRec.LastValue * 1e-6;
                    if (_drawCallsRec.Valid) _sumDrawCalls += _drawCallsRec.LastValue;
                    if (_setPassRec.Valid) _sumSetPass += _setPassRec.LastValue;
                    if (_trisRec.Valid) _sumTris += _trisRec.LastValue;
                }
            }

            if (doTrace && _traceCount < MaxTraceFrames)
            {
                int gc0 = GC.CollectionCount(0);
                int gc1 = GC.CollectionCount(1);
                int gc2 = GC.CollectionCount(2);

                float xrGpuMs = -1f;
                float xrCpuMs = -1f;
                if (_xrDisplay != null)
                {
                    if (UnityEngine.XR.Provider.XRStats.TryGetStat(_xrDisplay, "perfmetrics.appgputime", out float g))
                    {
                        if (g > 0f && g < 0.05f) g *= 1000f;
                        xrGpuMs = g;
                    }
                    if (UnityEngine.XR.Provider.XRStats.TryGetStat(_xrDisplay, "perfmetrics.appcputime", out float c))
                    {
                        if (c > 0f && c < 0.05f) c *= 1000f;
                        xrCpuMs = c;
                    }
                }

                long bUp = _frameBloomUpdateTicks;
                long bRen = _frameBloomRenderTicks;
                _frameBloomUpdateTicks = 0;
                _frameBloomRenderTicks = 0;

                _trace[_traceCount++] = new TraceFrame
                {
                    UtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    MonoMs = (float)((Stopwatch.GetTimestamp() - _sceneStartTicks) * TicksToMs),
                    DtMs = dtMs,
                    MainMs = _mainThreadRec.Valid ? (float)(_mainThreadRec.LastValue * 1e-6) : -1f,
                    RenderMs = _renderThreadRec.Valid ? (float)(_renderThreadRec.LastValue * 1e-6) : -1f,
                    WaitPresentMs = _waitPresentRec.Valid ? (float)(_waitPresentRec.LastValue * 1e-6) : -1f,
                    WaitFpsMs = _waitFpsRec.Valid ? (float)(_waitFpsRec.LastValue * 1e-6) : -1f,
                    XrGpuMs = xrGpuMs,
                    XrCpuMs = xrCpuMs,
                    BloomUpdateMs = (float)(bUp * TicksToMs),
                    BloomRenderMs = (float)(bRen * TicksToMs),
                    DrawCalls = _drawCallsRec.Valid ? (int)_drawCallsRec.LastValue : -1,
                    SetPass = _setPassRec.Valid ? (int)_setPassRec.LastValue : -1,
                    Tris = _trisRec.Valid ? (int)_trisRec.LastValue : -1,
                    Gc0Delta = (short)(gc0 - _prevGc0),
                    Gc1Delta = (short)(gc1 - _prevGc1),
                    Gc2Delta = (short)(gc2 - _prevGc2),
                };

                _prevGc0 = gc0;
                _prevGc1 = gc1;
                _prevGc2 = gc2;
            }
        }

        private void FlushStats()
        {
            var cfg = PluginConfig.Instance;
            if (cfg == null) return;

            if (cfg.EnablePerfLogger && _sampleCount >= 60)
            {
                Array.Sort(_frameMs, 0, _sampleCount);
                double avgMs = _sumMs / _totalFrames;
                double avgFps = 1000.0 / avgMs;
                float p50 = _frameMs[(int)(_sampleCount * 0.50f)];
                float p95 = _frameMs[Mathf.Min(_sampleCount - 1, (int)(_sampleCount * 0.95f))];
                float p99 = _frameMs[Mathf.Min(_sampleCount - 1, (int)(_sampleCount * 0.99f))];
                double low1Fps = p99 > 0.01f ? 1000.0 / p99 : 0.0;

                int gc0 = GC.CollectionCount(0) - _gc0Start;
                int gc1 = GC.CollectionCount(1) - _gc1Start;
                int gc2 = GC.CollectionCount(2) - _gc2Start;

                string prof = "";
                if (_profSamples > 0)
                {
                    double mMs = _sumMainMs / _profSamples;
                    double rMs = _sumRenderMs / _profSamples;
                    double dc = _sumDrawCalls / _profSamples;
                    double sp = _sumSetPass / _profSamples;
                    double tr = _sumTris / _profSamples;
                    prof = $" | MainMs={mMs:F2} | RenderMs={rMs:F2} | DrawCalls={dc:F0} | SetPass={sp:F0} | Tris={tr:F0}";
                }

                string line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} | Scene={_sceneName} | Mode={cfg.Mode} | Scale={XRSettings.renderViewportScale:F2} | Frames={_totalFrames} | AvgFPS={avgFps:F1} | 1%LowFPS={low1Fps:F1} | AvgMs={avgMs:F2} | P50={p50:F2} | P95={p95:F2} | P99={p99:F2} | GC={gc0}/{gc1}/{gc2}{prof}";
                Plugin.Log?.Info($"[Perf] {line}");

                if (!string.IsNullOrEmpty(_logPath))
                {
                    try { File.AppendAllText(_logPath, line + Environment.NewLine); } catch { }
                }
            }

            if (_traceCount >= 60 && !string.IsNullOrEmpty(_dataDir))
            {
                FlushTraceCsv();
            }
        }

        private void FlushTraceCsv()
        {
            try
            {
                string fileName = $"frames-{DateTime.Now:yyyyMMdd-HHmmss}.csv";
                string path = Path.Combine(_dataDir, fileName);
                var ci = CultureInfo.InvariantCulture;

                int nzMain = 0, nzRender = 0, nzWaitP = 0, nzWaitF = 0, nzXrGpu = 0, nzXrCpu = 0, nzBloomUp = 0, nzBloomRen = 0;
                int over8 = 0, over10 = 0;

                using (var sw = new StreamWriter(path, false, Encoding.UTF8, 65536))
                {
                    sw.WriteLine("utcMs,monoMs,dtMs,mainMs,renderMs,waitPresentMs,waitFpsMs,xrGpuMs,xrCpuMs,bloomUpdateMs,bloomRenderMs,drawCalls,setPass,tris,gc0,gc1,gc2");
                    for (int i = 0; i < _traceCount; i++)
                    {
                        ref readonly var f = ref _trace[i];
                        if (f.MainMs > 0f) nzMain++;
                        if (f.RenderMs > 0f) nzRender++;
                        if (f.WaitPresentMs > 0f) nzWaitP++;
                        if (f.WaitFpsMs > 0f) nzWaitF++;
                        if (f.XrGpuMs > 0f) nzXrGpu++;
                        if (f.XrCpuMs > 0f) nzXrCpu++;
                        if (f.BloomUpdateMs > 0f) nzBloomUp++;
                        if (f.BloomRenderMs > 0f) nzBloomRen++;
                        if (f.DtMs > 8.0f) over8++;
                        if (f.DtMs > 10.0f) over10++;

                        sw.Write(f.UtcMs.ToString(ci)); sw.Write(',');
                        sw.Write(f.MonoMs.ToString("F2", ci)); sw.Write(',');
                        sw.Write(f.DtMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.MainMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.RenderMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.WaitPresentMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.WaitFpsMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.XrGpuMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.XrCpuMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.BloomUpdateMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.BloomRenderMs.ToString("F3", ci)); sw.Write(',');
                        sw.Write(f.DrawCalls.ToString(ci)); sw.Write(',');
                        sw.Write(f.SetPass.ToString(ci)); sw.Write(',');
                        sw.Write(f.Tris.ToString(ci)); sw.Write(',');
                        sw.Write(f.Gc0Delta.ToString(ci)); sw.Write(',');
                        sw.Write(f.Gc1Delta.ToString(ci)); sw.Write(',');
                        sw.WriteLine(f.Gc2Delta.ToString(ci));
                    }
                }

                Plugin.Log?.Info(
                    $"[PerfTrace] Wrote {_traceCount} frames to {fileName} (dt>8ms: {over8}, dt>10ms: {over10}) | " +
                    $"non-zero samples: Main={nzMain} Render={nzRender} WaitP={nzWaitP} WaitF={nzWaitF} " +
                    $"XrGpu={nzXrGpu} XrCpu={nzXrCpu} BloomUp={nzBloomUp} BloomRen={nzBloomRen}");
            }
            catch (Exception ex)
            {
                Plugin.Log?.Warn($"[PerfTrace] Failed to write trace CSV: {ex.Message}");
            }
        }
    }
}
