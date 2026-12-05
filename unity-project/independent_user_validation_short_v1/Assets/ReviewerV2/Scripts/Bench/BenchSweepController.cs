using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.XR;
using Debug = UnityEngine.Debug;

/// <summary>
/// Bench sweep (no participants): shows a fixed number of holograms for a fixed time,
/// for several load levels in seeded random order, and logs every candidate timing
/// signal per frame. Purpose: find out which signal responds to scene load on the headset.
///
/// Setup: add this component to an empty GameObject in a COPY of the S03 scene.
/// It starts by itself. Output: BENCH_sweep_*.csv in Application.persistentDataPath.
/// </summary>
[DefaultExecutionOrder(-10000)]
public class BenchSweepController : MonoBehaviour
{
    [Header("Sweep design")]
    public int[] loadLevels = new int[] { 0, 100, 200, 400, 600, 800, 1000, 1200 };
    public int repetitions = 3;
    public float secondsPerStep = 10f;
    public float warmupSeconds = 8f;
    public int randomSeed = 12345;

    [Header("Hologram grid (kept inside the HoloLens 2 field of view)")]
    public GameObject holoPrefab;          // left empty: taken from the scene's HoloSpawner
    public int columns = 14;
    public int rows = 9;
    public float spacing = 0.08f;
    public float layerDepthStep = 0.12f;
    public float distanceFromHead = 1.8f;

    [Header("Scene objects switched off during the sweep")]
    public string[] deactivateByName = new string[]
    {
        "ClosedLoopSystem", "ScenarioSystem", "TelemetrySystem", "GbdtPredictorSystem",
        "ExperimentManager", "SyntheticWorkloadSchedulerSystem",
        "S03TaskRoot", "S03_MRTK_ResponseButtons", "HoloSystem"
    };

    [Header("Label written into the file name, e.g. capture_off or capture_on")]
    public string runLabel = "capture_off";

    // ---- runtime ----
    private readonly List<GameObject> pool = new List<GameObject>();
    private readonly List<int> schedule = new List<int>();
    private readonly List<int> scheduleRep = new List<int>();
    private Transform gridRoot;
    private TextMesh status;
    private StreamWriter writer;
    private readonly StringBuilder sb = new StringBuilder(1 << 16);
    private static readonly double TickToMs = 1000.0 / Stopwatch.Frequency;
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    private enum Phase { Init, Warmup, Running, Done }
    private Phase phase = Phase.Init;
    private double phaseStart;
    private int stepIndex = -1;
    private int activeCount = 0;
    private long frameIdx = 0;
    private long updateTick;

    private readonly FrameTiming[] frameTimings = new FrameTiming[1];
    private readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();

    void Start()
    {
        // marker that stamps the end of the frame's script work
        var marker = gameObject.GetComponent<BenchFrameEndMarker>();
        if (marker == null) marker = gameObject.AddComponent<BenchFrameEndMarker>();
        marker.owner = this;

        if (holoPrefab == null)
        {
            foreach (var sp in Resources.FindObjectsOfTypeAll<HoloSpawner>())
            {
                if (sp != null && sp.gameObject.scene.IsValid() && sp.holoPrefab != null)
                {
                    holoPrefab = sp.holoPrefab;
                    break;
                }
            }
        }

        if (holoPrefab == null)
        {
            Debug.LogError("[Bench] No hologram prefab found. Assign holoPrefab in the Inspector.");
            enabled = false;
            return;
        }

        Transform head = Camera.main != null ? Camera.main.transform : null;
        if (head == null)
        {
            Debug.LogError("[Bench] No main camera found.");
            enabled = false;
            return;
        }

        gridRoot = new GameObject("BenchGridRoot").transform;
        gridRoot.SetParent(head, false);
        gridRoot.localPosition = new Vector3(0f, 0f, distanceFromHead);

        BuildStatusText(head);
        BuildSchedule();
        BuildPool();
        OpenFile();

        phase = Phase.Warmup;
        phaseStart = Time.unscaledTimeAsDouble;
        SetStatus("Bench warm-up...\nKeep your head still.");
    }

    private void BuildSchedule()
    {
        var rng = new System.Random(randomSeed);
        for (int r = 0; r < repetitions; r++)
        {
            var order = new List<int>(loadLevels);
            for (int i = order.Count - 1; i > 0; i--)      // Fisher-Yates
            {
                int j = rng.Next(i + 1);
                int tmp = order[i]; order[i] = order[j]; order[j] = tmp;
            }
            foreach (int c in order) { schedule.Add(c); scheduleRep.Add(r + 1); }
        }
    }

    private void BuildPool()
    {
        int maxCount = 0;
        foreach (int c in loadLevels) maxCount = Mathf.Max(maxCount, c);

        int perLayer = columns * rows;
        for (int i = 0; i < maxCount; i++)
        {
            var go = Instantiate(holoPrefab, gridRoot);
            int layer = i / perLayer;
            int inLayer = i % perLayer;
            int row = inLayer / columns;
            int col = inLayer % columns;
            float x = (col - (columns - 1) * 0.5f) * spacing;
            float y = ((rows - 1) * 0.5f - row) * spacing;
            float z = layer * layerDepthStep;
            go.transform.localPosition = new Vector3(x, y, z);
            go.SetActive(false);
            pool.Add(go);
        }
    }

    private void SetActiveCount(int count)
    {
        count = Mathf.Clamp(count, 0, pool.Count);
        for (int i = 0; i < pool.Count; i++)
        {
            bool on = i < count;
            if (pool[i].activeSelf != on) pool[i].SetActive(on);
        }
        activeCount = count;
    }

    private void DeactivateOtherSystems()
    {
        foreach (var go in Resources.FindObjectsOfTypeAll<GameObject>())
        {
            if (go == null || !go.scene.IsValid()) continue;
            for (int i = 0; i < deactivateByName.Length; i++)
            {
                if (go.name == deactivateByName[i] && go.activeSelf)
                {
                    go.SetActive(false);
                    break;
                }
            }
        }
    }

    private void OpenFile()
    {
        Directory.CreateDirectory(Application.persistentDataPath);
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string path = Path.Combine(Application.persistentDataPath, "BENCH_sweep_" + runLabel + "_" + stamp + ".csv");
        writer = new StreamWriter(path, false, Encoding.UTF8, 1 << 16);
        writer.WriteLine(
            "frame_idx,t_unity,phase,step_index,repetition,requested_count,active_count,step_elapsed_s," +
            "frame_interval_ms,script_update_to_lateupdate_end_ms," +
            "ft_cpu_frame_ms,ft_cpu_main_thread_ms,ft_cpu_render_thread_ms,ft_cpu_present_wait_ms,ft_gpu_frame_ms," +
            "xr_dropped_frames,xr_present_count,xr_refresh_rate_hz,xr_app_gpu_ms,xr_compositor_gpu_ms," +
            "vsync_count,target_frame_rate,development_build");
        Debug.Log("[Bench] Writing " + path);
    }

    void Update()
    {
        updateTick = Stopwatch.GetTimestamp();
        if (phase == Phase.Init || phase == Phase.Done) return;

        double t = Time.unscaledTimeAsDouble;

        if (phase == Phase.Warmup)
        {
            // the S03 controller switches some systems on in its own Start; switch them off after it
            if (t - phaseStart > 1.0) DeactivateOtherSystems();
            if (t - phaseStart >= warmupSeconds) NextStep(t);
            return;
        }

        if (t - phaseStart >= secondsPerStep) NextStep(t);
    }

    private void NextStep(double t)
    {
        Flush();
        stepIndex++;

        if (stepIndex >= schedule.Count)
        {
            phase = Phase.Done;
            SetActiveCount(0);
            if (writer != null) { writer.Flush(); writer.Close(); writer = null; }
            SetStatus("BENCH DONE\nYou can close the app.");
            Debug.Log("[Bench] Sweep complete.");
            return;
        }

        phase = Phase.Running;
        phaseStart = t;
        SetActiveCount(schedule[stepIndex]);
        SetStatus("Bench step " + (stepIndex + 1) + "/" + schedule.Count + "\nKeep your head still.");
    }

    /// <summary>Called by BenchFrameEndMarker at the end of LateUpdate.</summary>
    public void OnFrameEnd(long endTick)
    {
        if (writer == null || phase == Phase.Init || phase == Phase.Done) return;

        double scriptMs = (endTick - updateTick) * TickToMs;

        double ftCpu = -1, ftMain = -1, ftRender = -1, ftWait = -1, ftGpu = -1;
        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, frameTimings) > 0)
        {
            ftCpu = frameTimings[0].cpuFrameTime;
            ftMain = frameTimings[0].cpuMainThreadFrameTime;
            ftRender = frameTimings[0].cpuRenderThreadFrameTime;
            ftWait = frameTimings[0].cpuMainThreadPresentWaitTime;
            ftGpu = frameTimings[0].gpuFrameTime;
        }

        int dropped = -1, presented = -1;
        float refresh = -1f, appGpu = -1f, compGpu = -1f;
        SubsystemManager.GetSubsystems(displays);
        if (displays.Count > 0 && displays[0] != null)
        {
            var d = displays[0];
            int di; float df;
            if (d.TryGetDroppedFrameCount(out di)) dropped = di;
            if (d.TryGetFramePresentCount(out di)) presented = di;
            if (d.TryGetDisplayRefreshRate(out df)) refresh = df;
            if (d.TryGetAppGPUTimeLastFrame(out df)) appGpu = df * 1000f;
            if (d.TryGetCompositorGPUTimeLastFrame(out df)) compGpu = df * 1000f;
        }

        double t = Time.unscaledTimeAsDouble;
        int requested = (phase == Phase.Running && stepIndex >= 0) ? schedule[stepIndex] : 0;
        int rep = (phase == Phase.Running && stepIndex >= 0) ? scheduleRep[stepIndex] : 0;

        sb.Append(frameIdx++).Append(',')
          .Append(t.ToString("F6", Inv)).Append(',')
          .Append(phase.ToString()).Append(',')
          .Append(stepIndex).Append(',')
          .Append(rep).Append(',')
          .Append(requested).Append(',')
          .Append(activeCount).Append(',')
          .Append((t - phaseStart).ToString("F4", Inv)).Append(',')
          .Append((Time.unscaledDeltaTime * 1000f).ToString("F4", Inv)).Append(',')
          .Append(scriptMs.ToString("F4", Inv)).Append(',')
          .Append(ftCpu.ToString("F4", Inv)).Append(',')
          .Append(ftMain.ToString("F4", Inv)).Append(',')
          .Append(ftRender.ToString("F4", Inv)).Append(',')
          .Append(ftWait.ToString("F4", Inv)).Append(',')
          .Append(ftGpu.ToString("F4", Inv)).Append(',')
          .Append(dropped).Append(',')
          .Append(presented).Append(',')
          .Append(refresh.ToString("F2", Inv)).Append(',')
          .Append(appGpu.ToString("F4", Inv)).Append(',')
          .Append(compGpu.ToString("F4", Inv)).Append(',')
          .Append(QualitySettings.vSyncCount).Append(',')
          .Append(Application.targetFrameRate).Append(',')
          .Append(Debug.isDebugBuild ? 1 : 0).Append('\n');
    }

    private void Flush()
    {
        if (writer == null || sb.Length == 0) return;
        writer.Write(sb.ToString());
        writer.Flush();
        sb.Length = 0;
    }

    private void BuildStatusText(Transform head)
    {
        Font font = null;
        try { font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); } catch (Exception) { }
        if (font == null)
        {
            try { font = Resources.GetBuiltinResource<Font>("Arial.ttf"); } catch (Exception) { }
        }
        if (font == null) return;

        var go = new GameObject("BenchStatusText");
        go.transform.SetParent(head, false);
        go.transform.localPosition = new Vector3(0f, 0.42f, distanceFromHead);
        status = go.AddComponent<TextMesh>();
        status.font = font;
        status.fontSize = 64;
        status.characterSize = 0.006f;
        status.anchor = TextAnchor.MiddleCenter;
        status.alignment = TextAlignment.Center;
        status.color = Color.white;
        go.GetComponent<MeshRenderer>().sharedMaterial = font.material;
    }

    private void SetStatus(string text)
    {
        if (status != null) status.text = text;
        Debug.Log("[Bench] " + text.Replace("\n", " | "));
    }

    void OnApplicationPause(bool paused)
    {
        if (paused) Flush();
    }

    void OnDestroy()
    {
        Flush();
        if (writer != null) { writer.Close(); writer = null; }
    }
}
