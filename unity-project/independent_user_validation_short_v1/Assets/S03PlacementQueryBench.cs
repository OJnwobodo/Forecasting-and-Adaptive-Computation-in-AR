using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

public sealed partial class S03PlacementQueryBench : MonoBehaviour
{
    [SerializeField] private Transform roomRoot;
    [SerializeField, Tooltip("Replay demand with uncapped, fixed-cap, and reactive conditions.")] private bool runQueryCapComparison;
    [SerializeField] private int[] queriesPerFrame = { 32, 128, 512, 1024 };
    [SerializeField, Min(1)] private int repetitions = 2;
    [SerializeField, Tooltip("Run every second repeat in reverse load order.")] private bool reverseAlternateRepeats;
    [SerializeField, Min(2f)] private float phaseSeconds = 5f;
    [SerializeField, Min(.25f)] private float settleSeconds = 1.5f;
    [SerializeField] private int seed = 4103;

    private const float RayDistance = 20f;
    private const double SlowFrameMs = 25d;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly double TickToMs = 1000d / Stopwatch.Frequency;

    private readonly FrameTiming[] latestTimings = new FrameTiming[1];
    private readonly StringBuilder csvLine = new StringBuilder(160);
    private readonly StringBuilder summary = new StringBuilder(1800);
    private readonly List<double> workSamples = new List<double>();
    private readonly List<double> intervalSamples = new List<double>();
    private readonly List<double> waitSamples = new List<double>();
    private Collider[] surfaces;
    private Ray[] rays;
    private StreamWriter csv;
    private ulong lastTimingTimestamp;

    public bool IsComplete { get; private set; }

    private IEnumerator Start()
    {
        if (roomRoot == null || !roomRoot.gameObject.activeInHierarchy)
        {
            Debug.LogError("[Placement bench] Assign and enable RealisticEnvironment as Room Root.", this);
            yield break;
        }
        if (UsesSnapBudgetPilot && !UsesSnapGbdtCollection && snapBudgetTask.SelectedSnapOrder < 0)
        {
            Debug.LogError("[Placement bench] Choose a run order before starting the snap pilot.", this);
            yield break;
        }
        if (UsesSnapGbdtSelfTest && !LoadSnapGbdtModel()) yield break;
        if (!runQueryCapComparison && !UsesSnapBudgetPilot)
        {
            if (queriesPerFrame == null || queriesPerFrame.Length == 0 || repetitions < 1 || settleSeconds >= phaseSeconds)
            {
                Debug.LogError("[Placement bench] Set query levels, at least one repeat, and a phase longer than settling.", this);
                yield break;
            }
            foreach (int count in queriesPerFrame)
            {
                if (count > 0 && count <= 4096) continue;
                Debug.LogError("[Placement bench] Each high level must be between 1 and 4096 queries per frame.", this);
                yield break;
            }
        }

        yield return new WaitForSecondsRealtime(2f);
        var enabledSurfaces = new List<Collider>();
        foreach (Collider surface in roomRoot.GetComponentsInChildren<Collider>())
        {
            if (surface.enabled && !surface.isTrigger)
                enabledSurfaces.Add(surface);
        }
        if (enabledSurfaces.Count == 0)
        {
            Debug.LogError("[Placement bench] Room Root needs active, enabled, non-trigger colliders.", this);
            yield break;
        }
        surfaces = enabledSurfaces.ToArray();
        Physics.SyncTransforms();

        int maxQueries = UsesSnapBudgetPilot ? S03SnapBudgetProtocol.BusyEssential : S03QueryCapProtocol.MaximumQueries;
        if (UsesSnapGbdtCollection) maxQueries = S03SnapSpikeSchedule.MaximumEssential;
        if (UsesTaskDrivenLoad) maxQueries = S03TaskDrivenDemand.MaximumEssential;
        if (!runQueryCapComparison && !UsesSnapBudgetPilot)
        {
            maxQueries = 0;
            foreach (int count in queriesPerFrame) maxQueries = Math.Max(maxQueries, count);
        }
        rays = BuildRays(maxQueries);
        if (RunQueries(rays.Length) == 0)
        {
            Debug.LogError("[Placement bench] None of the seeded rays hit the room colliders. Check the Room Root binding.", this);
            yield break;
        }

        string device = Application.isEditor ? "Editor_PC" : Application.platform.ToString();
        string stamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", Invariant);
        string directory = Application.persistentDataPath;
        Directory.CreateDirectory(directory);
        if (UsesTaskValidation)
        {
            yield return RecordTaskValidationSession(directory, device);
            IsComplete = true;
            yield break;
        }
        if (UsesSnapGbdtCollection)
        {
            yield return RecordGbdtCollectionSession(directory, device);
            IsComplete = true;
            yield break;
        }

        string prefix = "S03_PlacementQueryBench";
        if (runQueryCapComparison) prefix = "S03_QueryCapComparison";
        if (UsesSnapGbdtSelfTest) prefix = "S03_SnapGbdtSelfTest";
        else if (UsesTaskDrivenLoad) prefix = "S03_TaskDrivenComparison";
        else if (UsesSnapBudgetComparison) prefix = "S03_SnapBudgetComparison";
        else if (UsesSnapBudgetPilot) prefix = runSnapForecastPilot ? "S03_SnapBudgetForecastPilot" : "S03_SnapBudgetPilot";
        string path = Path.Combine(directory, $"{prefix}_{device}_{stamp}");
        OpenRunCsv(path);
        if (UsesSnapBudgetPilot)
        {
            summary.AppendLine($"device={device}; scene={gameObject.scene.name}; seed={seed}; room_colliders={surfaces.Length}");
            yield return RecordSnapBudgetPilot();
        }
        else if (runQueryCapComparison)
        {
            summary.AppendLine($"device={device}; scene={gameObject.scene.name}; seed={seed}; room_colliders={surfaces.Length}");
            yield return RecordCapComparison();
        }
        else
        {
            yield return RecordSweep(device);
        }

        CompleteRunCsv(path);
        IsComplete = true;
    }

    private void OpenRunCsv(string path)
    {
        summary.Clear();
        csv = new StreamWriter(path + ".csv", false, new UTF8Encoding(false), 65536);
        Debug.Log($"[Placement bench] Logging {path}.csv", this);
    }

    private void CompleteRunCsv(string path)
    {
        CloseCsv();
        summary.AppendLine("status=complete");
        File.WriteAllText(path + "_summary.txt", summary.ToString());
        Debug.Log($"[Placement bench] Complete. Summary: {path}_summary.txt", this);
    }

    private IEnumerator RecordSweep(string device)
    {
        csv.WriteLine("repeat,phase_index,queries_per_frame,room_colliders,phase_elapsed_s,settled,query_hits,placement_work_ms,frame_interval_ms,latest_cpu_present_wait_ms,frame_timing_timestamp,batch_start_realtime_s,batch_frame_idx");
        summary.AppendLine($"device={device}; seed={seed}; room_colliders={surfaces.Length}; query_levels={string.Join("/", queriesPerFrame)}; repetitions={repetitions}");
        summary.AppendLine($"phase_seconds={Format(phaseSeconds)}; settle_seconds={Format(settleSeconds)}; slow_frame_above_ms={Format(SlowFrameMs)}");

        int phase = 1;
        yield return RecordPhase(1, phase, 0);
        for (int repeat = 1; repeat <= repetitions; repeat++)
        {
            bool reverse = reverseAlternateRepeats && repeat % 2 == 0;
            for (int i = 0; i < queriesPerFrame.Length; i++)
            {
                int loadIndex = reverse ? queriesPerFrame.Length - 1 - i : i;
                yield return RecordPhase(repeat, ++phase, queriesPerFrame[loadIndex]);
                yield return RecordPhase(repeat, ++phase, 0);
            }
        }
    }

    private Ray[] BuildRays(int count)
    {
        var result = new Ray[count];
        var random = new System.Random(seed);
        Vector3 origin = roomRoot.TransformPoint(new Vector3(0f, 0f, -3f));
        for (int i = 0; i < count; i++)
        {
            Bounds bounds = surfaces[i % surfaces.Length].bounds;
            Vector3 target = new Vector3(
                Mathf.Lerp(bounds.min.x, bounds.max.x, .25f + .5f * (float)random.NextDouble()),
                Mathf.Lerp(bounds.min.y, bounds.max.y, .25f + .5f * (float)random.NextDouble()),
                Mathf.Lerp(bounds.min.z, bounds.max.z, .25f + .5f * (float)random.NextDouble()));
            result[i] = new Ray(origin, (target - origin).normalized);
        }
        return result;
    }

    private int RunQueries(int count)
    {
        int hitCount = 0;
        for (int i = 0; i < count; i++)
        {
            float nearest = RayDistance;
            bool found = false;
            foreach (Collider surface in surfaces)
            {
                if (!surface.Raycast(rays[i], out RaycastHit hit, nearest)) continue;
                nearest = hit.distance;
                found = true;
            }
            if (found) hitCount++;
        }
        return hitCount;
    }

    private IEnumerator RecordPhase(int repeat, int phase, int count)
    {
        workSamples.Clear();
        intervalSamples.Clear();
        waitSamples.Clear();
        int slowFrames = 0;
        double start = Time.realtimeSinceStartupAsDouble;

        while (Time.realtimeSinceStartupAsDouble - start < phaseSeconds)
        {
            double batchStart = Time.realtimeSinceStartupAsDouble;
            int batchFrame = Time.frameCount;
            double elapsed = batchStart - start;
            long workStart = Stopwatch.GetTimestamp();
            int hits = RunQueries(count);
            double workMs = (Stopwatch.GetTimestamp() - workStart) * TickToMs;
            FrameTimingManager.CaptureFrameTimings();

            // The following frame's delta includes the query batch just measured.
            yield return null;
            double interval = Time.unscaledDeltaTime * 1000d;
            double presentWait = ReadLatestPresentWait(out ulong timingTimestamp);
            bool settled = elapsed >= settleSeconds;
            if (settled)
            {
                workSamples.Add(workMs);
                intervalSamples.Add(interval);
                if (interval > SlowFrameMs) slowFrames++;
                if (!double.IsNaN(presentWait)) waitSamples.Add(presentWait);
            }

            csvLine.Clear();
            csvLine.Append(repeat).Append(',').Append(phase).Append(',').Append(count).Append(',');
            csvLine.Append(surfaces.Length).Append(',').Append(Format(elapsed)).Append(',');
            csvLine.Append(settled ? 1 : 0).Append(',').Append(hits).Append(',');
            csvLine.Append(Format(workMs)).Append(',').Append(Format(interval)).Append(',');
            csvLine.Append(Format(presentWait)).Append(',').Append(timingTimestamp);
            csvLine.Append(',').Append(batchStart.ToString("F6", Invariant)).Append(',').Append(batchFrame);
            csv.WriteLine(csvLine.ToString());
        }

        csv.Flush();
        workSamples.Sort();
        intervalSamples.Sort();
        waitSamples.Sort();
        summary.AppendLine($"repeat={repeat}; phase={phase}; queries_per_frame={count}; settled_frames={intervalSamples.Count}; " +
                           $"median_placement_work_ms={Format(Percentile(workSamples, .5))}; " +
                           $"median_frame_interval_ms={Format(Percentile(intervalSamples, .5))}; " +
                           $"p99_frame_interval_ms={Format(Percentile(intervalSamples, .99))}; " +
                           $"slow_frames={slowFrames}; latest_present_wait_samples={waitSamples.Count}; " +
                           $"median_latest_present_wait_ms={Format(Percentile(waitSamples, .5))}");
    }

    private IEnumerator RecordCapComparison()
    {
        csv.WriteLine("condition_order,condition,phase_index,phase,condition_elapsed_s,phase_elapsed_s," +
                      "requested_queries,executed_queries,active_cap,cap_change,query_hits,placement_work_ms," +
                      "frame_interval_ms,decision_median_interval_ms,decision_median_work_ms,frame_overload_sustained," +
                      "work_warning_raised,latest_cpu_present_wait_ms,frame_timing_timestamp,batch_start_realtime_s,batch_frame_idx");
        summary.AppendLine(FormattableString.Invariant(
            $"reduced_cap={S03QueryCapProtocol.ReducedCap}; uncapped_value=0; median_frames={S03QueryCapProtocol.MedianFrames}; frame_trigger_ms={S03QueryCapProtocol.FrameTriggerMs}; work_warning_ms={S03QueryCapProtocol.WorkWarningMs}; trigger_hold_s={S03QueryCapProtocol.TriggerHoldSeconds}; frame_recovery_ms={S03QueryCapProtocol.FrameRecoveryMs}; recovery_hold_s={S03QueryCapProtocol.RecoveryHoldSeconds}"));
        yield return RecordCapCondition(1, "uncapped", S03QueryCapProtocol.Condition.Uncapped);
        yield return RecordCapCondition(2, "fixed_cap", S03QueryCapProtocol.Condition.FixedCap);
        yield return RecordCapCondition(3, "reactive", S03QueryCapProtocol.Condition.Reactive);
    }

    private IEnumerator RecordCapCondition(int order, string label, S03QueryCapProtocol.Condition condition)
    {
        var protocol = new S03QueryCapProtocol(condition);
        intervalSamples.Clear();
        int over18 = 0;
        int over25 = 0;
        int reductions = 0;
        int restorations = 0;
        int workWarnings = 0;
        long totalRequested = 0;
        long totalExecuted = 0;
        double slowSeconds = 0;
        double totalIntervalMs = 0;
        double started = Time.realtimeSinceStartupAsDouble;

        while (true)
        {
            double batchStart = Time.realtimeSinceStartupAsDouble;
            double elapsed = batchStart - started;
            if (!S03QueryCapProtocol.TryGetDemand(elapsed, out var demand)) break;
            int batchFrame = Time.frameCount;
            var decision = protocol.Decide(demand.Requested, batchStart);
            long workStart = Stopwatch.GetTimestamp();
            int hits = RunQueries(decision.Executed);
            double workMs = (Stopwatch.GetTimestamp() - workStart) * TickToMs;
            FrameTimingManager.CaptureFrameTimings();

            // The following frame interval includes this batch. Only later decisions use it.
            yield return null;
            double interval = Time.unscaledDeltaTime * 1000d;
            double presentWait = ReadLatestPresentWait(out ulong timingTimestamp);
            protocol.ObserveFrame(interval, workMs);
            intervalSamples.Add(interval);
            totalIntervalMs += interval;
            totalRequested += demand.Requested;
            totalExecuted += decision.Executed;
            if (decision.CapChange == "reduce") reductions++;
            if (decision.CapChange == "restore") restorations++;
            if (decision.WorkWarningRaised) workWarnings++;
            if (interval > 18d) over18++;
            if (interval > SlowFrameMs)
            {
                over25++;
                slowSeconds += interval / 1000d;
            }

            csvLine.Clear();
            csvLine.Append(order).Append(',').Append(label).Append(',').Append(demand.PhaseIndex).Append(',');
            csvLine.Append(demand.PhaseName).Append(',').Append(Format(elapsed)).Append(',').Append(Format(demand.PhaseElapsed)).Append(',');
            csvLine.Append(demand.Requested).Append(',').Append(decision.Executed).Append(',').Append(decision.Cap).Append(',');
            csvLine.Append(decision.CapChange).Append(',').Append(hits).Append(',').Append(Format(workMs)).Append(',').Append(Format(interval)).Append(',');
            csvLine.Append(Format(decision.IntervalMedian)).Append(',').Append(Format(decision.WorkMedian)).Append(',');
            csvLine.Append(decision.FrameOverload ? 1 : 0).Append(',').Append(decision.WorkWarningRaised ? 1 : 0).Append(',');
            csvLine.Append(Format(presentWait)).Append(',').Append(timingTimestamp).Append(',');
            csvLine.Append(batchStart.ToString("F6", Invariant)).Append(',').Append(batchFrame);
            csv.WriteLine(csvLine.ToString());
        }

        csv.Flush();
        intervalSamples.Sort();
        int count = intervalSamples.Count;
        double averageFps = totalIntervalMs > 0 ? 1000d * count / totalIntervalMs : double.NaN;
        summary.AppendLine($"condition_order={order}; condition={label}; frames={count}; average_fps={Format(averageFps)}; " +
                           $"median_frame_interval_ms={Format(Percentile(intervalSamples, .5))}; p99_frame_interval_ms={Format(Percentile(intervalSamples, .99))}; " +
                           $"frames_over_18_ms={over18}; frames_over_25_ms={over25}; seconds_in_frames_over_25_ms={Format(slowSeconds)}; " +
                           $"requested_queries={totalRequested}; executed_queries={totalExecuted}; cap_reductions={reductions}; cap_restorations={restorations}; work_warnings={workWarnings}");
    }

    private double ReadLatestPresentWait(out ulong timestamp)
    {
        timestamp = 0;
        if (FrameTimingManager.GetLatestTimings(1, latestTimings) == 0) return double.NaN;
        FrameTiming timing = latestTimings[0];
        if (timing.frameStartTimestamp == 0 || timing.frameStartTimestamp == lastTimingTimestamp)
            return double.NaN;

        timestamp = timing.frameStartTimestamp;
        lastTimingTimestamp = timestamp;
        double wait = timing.cpuMainThreadPresentWaitTime;
        return wait >= 0 && !double.IsInfinity(wait) ? wait : double.NaN;
    }

    private static double Percentile(List<double> sorted, double quantile)
    {
        if (sorted.Count == 0) return double.NaN;
        double index = (sorted.Count - 1) * quantile;
        int lower = (int)index;
        return sorted[lower] + (index - lower) * (sorted[(int)Math.Ceiling(index)] - sorted[lower]);
    }

    private static string Format(double value) => double.IsNaN(value) ? "" : value.ToString("F4", Invariant);

    private void CloseCsv()
    {
        csv?.Dispose();
        csv = null;
    }

    private void OnDestroy() => CloseCsv();
}
