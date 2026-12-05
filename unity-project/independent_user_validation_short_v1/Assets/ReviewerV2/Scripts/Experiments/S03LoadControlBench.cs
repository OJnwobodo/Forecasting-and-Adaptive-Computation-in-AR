using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;

public sealed class S03LoadControlBench : MonoBehaviour
{
    [Header("Workload")]
    [SerializeField] private GameObject hologramPrefab;
    [SerializeField] private Transform loadAnchor;
    [SerializeField, Min(0)] private int backgroundLow = 12;
    [SerializeField, Min(1)] private int backgroundHigh = 240;
    [SerializeField, Min(0)] private int controllableLow = 12;
    [SerializeField, Min(1)] private int controllableHigh = 240;

    [Header("Protocol")]
    [SerializeField] private int seed = 4103;
    [SerializeField, Range(2, 12)] private int sweepRepeats = 3;
    [SerializeField, Range(1, 8)] private int pulseRepeats = 2;
    [SerializeField, Min(3f)] private float phaseSeconds = 5f;
    [SerializeField, Min(.5f)] private float settleSeconds = 1.5f;
    [SerializeField, Min(.01f)] private float minimumEffectMs = .25f;
    [SerializeField, Min(.05f)] private float smoothingSeconds = .15f;
    [SerializeField, Min(.1f)] private float transitionHoldSeconds = .45f;
    [SerializeField, Min(.1f)] private float cooldownSeconds = .75f;

    private const int MaxObjectsPerGroup = 1024;
    private const int MinSamples = 30;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] MetricNames = { "frame_interval_ms", "gpu_ms", "cpu_main_ms", "cpu_render_ms" };

    private readonly FrameTiming[] latestTimings = new FrameTiming[1];
    private readonly StringBuilder csvLine = new StringBuilder(256);
    private readonly StringBuilder summary = new StringBuilder(2048);
    private GameObject[] backgroundPool;
    private GameObject[] controllablePool;
    private int backgroundCount, controllableCount, phaseIndex;
    private StreamWriter samplesFile;
    private string summaryPath;
    private ulong lastTimingTimestamp;
    private double runStart, nextActionAt;
    private double filtered = double.NaN;
    private double thresholdSince = double.NaN;
    private double lastSignalAt = double.NegativeInfinity;
    private int signal = -1;
    private double enterThreshold, restoreThreshold;
    private bool reduced;

    private sealed class PhaseResult
    {
        private readonly List<double>[] timings = { new List<double>(), new List<double>(), new List<double>(), new List<double>() };
        private readonly List<double>[] filteredTimings = { new List<double>(), new List<double>(), new List<double>(), new List<double>() };
        private readonly double[] smoothed = { double.NaN, double.NaN, double.NaN, double.NaN };
        public int SettledFrames { get; private set; }
        public int Reductions { get; set; }
        public int Restorations { get; set; }
        public int LowCountFrames { get; private set; }
        public bool EndedAtLowCount { get; set; }

        public void Add(FrameSample sample, bool settled, bool atLowCount, double alpha)
        {
            if (settled)
            {
                SettledFrames++;
                if (atLowCount) LowCountFrames++;
            }
            for (int i = 0; i < timings.Length; i++)
            {
                double value = sample.At(i);
                if (!ValidTime(value)) continue;
                smoothed[i] = Smooth(smoothed[i], value, alpha);
                if (!settled) continue;
                timings[i].Add(value);
                filteredTimings[i].Add(smoothed[i]);
            }
        }

        public double Median(int metric) => Percentile(timings[metric], .5);

        public double FilteredPercentile(int metric, double quantile) => Percentile(filteredTimings[metric], quantile);

        private double Percentile(List<double> values, double quantile)
        {
            if (values.Count < MinSamples || values.Count * 2 < SettledFrames) return double.NaN;
            values.Sort();
            double index = (values.Count - 1) * quantile;
            int lower = (int)index;
            int upper = (int)Math.Ceiling(index);
            return values[lower] + (index - lower) * (values[upper] - values[lower]);
        }
    }

    private readonly struct FrameSample
    {
        public readonly double Interval, Gpu, CpuMain, CpuRender;
        public readonly ulong TimingTimestamp;

        public FrameSample(double interval, double gpu, double cpuMain, double cpuRender, ulong timestamp)
        {
            Interval = interval;
            Gpu = gpu;
            CpuMain = cpuMain;
            CpuRender = cpuRender;
            TimingTimestamp = timestamp;
        }

        public double At(int metric)
        {
            switch (metric)
            {
                case 0: return Interval;
                case 1: return Gpu;
                case 2: return CpuMain;
                default: return CpuRender;
            }
        }
    }

    private IEnumerator Start()
    {
        if (hologramPrefab == null || loadAnchor == null || !loadAnchor.gameObject.activeInHierarchy ||
            backgroundLow >= backgroundHigh || controllableLow >= controllableHigh ||
            backgroundHigh > MaxObjectsPerGroup || controllableHigh > MaxObjectsPerGroup ||
            settleSeconds >= phaseSeconds || transitionHoldSeconds >= phaseSeconds)
        {
            Debug.LogError("[Load bench] Assign the prefab and anchor, use increasing load levels, and leave time after settling.", this);
            yield break;
        }

        string device = Application.isEditor ? "Editor_PC" : Application.platform.ToString();
        string name = "S03_LoadControlBench_" + device + "_" + DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", Invariant);
        string directory = Application.persistentDataPath;
        Directory.CreateDirectory(directory);
        summaryPath = Path.Combine(directory, name + "_summary.txt");
        string csvPath = Path.Combine(directory, name + ".csv");
        samplesFile = new StreamWriter(csvPath, false, new UTF8Encoding(false), 65536);
        samplesFile.WriteLine("device,seed,protocol,repeat,phase_index,phase,phase_elapsed_s,elapsed_s,frame_idx,settled,background_active,controllable_active,frame_interval_ms,gpu_ms,cpu_main_ms,cpu_render_ms,frame_timing_timestamp,control_signal,filtered_control_ms,enter_ms,restore_ms,action");
        AddSummary($"protocol_version=2; device={device}; seed={seed}; background={backgroundLow}/{backgroundHigh}; controllable={controllableLow}/{controllableHigh}");
        AddSummary($"phase_seconds={phaseSeconds.ToString(Invariant)}; settle_seconds={settleSeconds.ToString(Invariant)}; repeats={sweepRepeats}");
        AddSummary($"smoothing_seconds={Format(smoothingSeconds)}; transition_hold_seconds={Format(transitionHoldSeconds)}; cooldown_seconds={Format(cooldownSeconds)}");
        Debug.Log($"[Load bench] Logging {csvPath}", this);

        backgroundPool = MakePool("Background load", backgroundHigh, -.29f);
        controllablePool = MakePool("Controllable load", controllableHigh, .29f);
        SetCount(backgroundPool, ref backgroundCount, backgroundLow);
        SetCount(controllablePool, ref controllableCount, controllableHigh);
        yield return new WaitForSecondsRealtime(2f);
        runStart = Time.realtimeSinceStartupAsDouble;

        var random = new System.Random(seed);
        var fixedResults = new PhaseResult[sweepRepeats, 4];
        string[] labels = { "low_bg_low_control", "low_bg_high_control", "high_bg_low_control", "high_bg_high_control" };
        for (int rep = 0; rep < sweepRepeats; rep++)
        {
            var order = new[] { 0, 1, 2, 3 };
            for (int i = order.Length - 1; i > 0; i--)
            {
                int j = random.Next(i + 1);
                int previous = order[i];
                order[i] = order[j];
                order[j] = previous;
            }
            foreach (int cell in order)
            {
                var result = new PhaseResult();
                fixedResults[rep, cell] = result;
                SetCount(controllablePool, ref controllableCount, cell % 2 == 0 ? controllableLow : controllableHigh);
                yield return RecordPhase(device, "fixed_sweep", rep + 1, labels[cell], cell < 2 ? backgroundLow : backgroundHigh, false, result);
            }
        }

        var before = new PhaseResult();
        var reducedLoad = new PhaseResult();
        var restored = new PhaseResult();
        SetCount(controllablePool, ref controllableCount, controllableHigh);
        yield return RecordPhase(device, "fixed_recovery", 1, "before_reduction", backgroundHigh, false, before);
        SetCount(controllablePool, ref controllableCount, controllableLow);
        yield return RecordPhase(device, "fixed_recovery", 1, "reduced_load", backgroundHigh, false, reducedLoad);
        SetCount(controllablePool, ref controllableCount, controllableHigh);
        yield return RecordPhase(device, "fixed_recovery", 1, "restored_load", backgroundHigh, false, restored);

        SelectSignal(fixedResults, before, reducedLoad, restored);
        if (signal >= 0)
        {
            int successfulPulses = 0;
            for (int rep = 1; rep <= pulseRepeats; rep++)
            {
                bool reactiveFirst = random.Next(2) == 0;
                var fixedHigh = new PhaseResult();
                var reactiveBaseline = new PhaseResult();
                var reactiveHigh = new PhaseResult();
                var reactiveRecovery = new PhaseResult();
                if (reactiveFirst) yield return Pulse(device, rep, true, reactiveBaseline, reactiveHigh, reactiveRecovery);
                yield return Pulse(device, rep, false, new PhaseResult(), fixedHigh, new PhaseResult());
                if (!reactiveFirst) yield return Pulse(device, rep, true, reactiveBaseline, reactiveHigh, reactiveRecovery);
                double fixedMedian = fixedHigh.Median(signal);
                double reactiveMedian = reactiveHigh.Median(signal);
                bool passed = fixedMedian - reactiveMedian >= minimumEffectMs && reactiveBaseline.Reductions == 0 &&
                              reactiveHigh.Reductions == 1 && reactiveRecovery.Restorations == 1 && !reactiveRecovery.EndedAtLowCount &&
                              reactiveHigh.LowCountFrames > reactiveHigh.SettledFrames / 2;
                if (passed) successfulPulses++;
                AddSummary($"pulse {rep}: fixed_high={Format(fixedMedian)} ms, reactive_high={Format(reactiveMedian)} ms, " +
                           $"difference={Format(fixedMedian - reactiveMedian)} ms, early_reductions={reactiveBaseline.Reductions}, " +
                           $"reductions_in_high={reactiveHigh.Reductions}, restorations_in_recovery={reactiveRecovery.Restorations}, " +
                           $"high_frame_interval_ms_fixed/reactive={Format(fixedHigh.Median(0))}/{Format(reactiveHigh.Median(0))}, " +
                           $"reactive_high_low_count_frames={reactiveHigh.LowCountFrames}/{reactiveHigh.SettledFrames}, passed={passed}");
            }
            AddSummary($"reactive_result={(successfulPulses == pulseRepeats ? "pass" : "review")}; pulses_passed={successfulPulses}/{pulseRepeats}");
        }

        SetCount(backgroundPool, ref backgroundCount, 0);
        SetCount(controllablePool, ref controllableCount, 0);
        AddSummary("status=complete");
        File.WriteAllText(summaryPath, summary.ToString());
        CloseSamples();
        Debug.Log($"[Load bench] Complete. Summary: {summaryPath}", this);
    }

    private GameObject[] MakePool(string group, int count, float xCenter)
    {
        var parent = new GameObject(group);
        parent.transform.SetParent(loadAnchor, false);
        var pool = new GameObject[count];
        const int columns = 10, rows = 8;
        for (int i = 0; i < count; i++)
        {
            int layer = i / (columns * rows);
            var instance = Instantiate(hologramPrefab, parent.transform);
            float offset = (layer % 2) * .023f;
            instance.transform.localPosition = new Vector3(xCenter + (i % columns - 4.5f) * .055f + offset,
                (i / columns % rows - 3.5f) * .055f + offset, layer * .045f);
            foreach (Collider collider in instance.GetComponentsInChildren<Collider>(true)) collider.enabled = false;
            instance.SetActive(false);
            pool[i] = instance;
        }
        return pool;
    }

    private static void SetCount(GameObject[] pool, ref int current, int requested)
    {
        for (int i = current; i < requested; i++) pool[i].SetActive(true);
        for (int i = requested; i < current; i++) pool[i].SetActive(false);
        current = requested;
    }

    private IEnumerator Pulse(string device, int repeat, bool reactive, PhaseResult baseline, PhaseResult high, PhaseResult recovery)
    {
        string protocol = reactive ? "reactive_pulse" : "fixed_pulse";
        SetCount(controllablePool, ref controllableCount, controllableHigh);
        reduced = false;
        filtered = double.NaN;
        thresholdSince = double.NaN;
        lastSignalAt = double.NegativeInfinity;
        nextActionAt = 0;
        yield return RecordPhase(device, protocol, repeat, "low_before", backgroundLow, reactive, baseline);
        yield return RecordPhase(device, protocol, repeat, "high", backgroundHigh, reactive, high);
        yield return RecordPhase(device, protocol, repeat, "low_after", backgroundLow, reactive, recovery);
    }

    private IEnumerator RecordPhase(string device, string protocol, int repeat, string phase, int requestedBackground,
        bool reactive, PhaseResult result)
    {
        SetCount(backgroundPool, ref backgroundCount, requestedBackground);
        phaseIndex++;
        double start = Time.realtimeSinceStartupAsDouble;
        do
        {
            yield return null;
            double now = Time.realtimeSinceStartupAsDouble;
            double elapsed = now - start;
            if (elapsed >= phaseSeconds) break;
            bool settled = elapsed >= settleSeconds;
            FrameSample sample = ReadTiming();
            int observedControl = controllableCount;
            double alpha = 1d - Math.Exp(-Time.unscaledDeltaTime / smoothingSeconds);
            result.Add(sample, settled, observedControl == controllableLow, alpha);
            string action = reactive ? ApplyReactive(sample, now, alpha) : "none";
            if (action == "reduce") result.Reductions++;
            if (action == "restore") result.Restorations++;
            result.EndedAtLowCount = controllableCount == controllableLow;
            WriteSample(device, protocol, repeat, phase, elapsed, now, settled, observedControl, sample, reactive, action);
        } while (true);
        samplesFile.Flush();
        AddSummary($"{protocol}/{repeat}/{phase} bg={backgroundCount}, settled_frames={result.SettledFrames}, " +
                   $"median_ms(interval/gpu/cpu_main/cpu_render)={Format(result.Median(0))}/{Format(result.Median(1))}/{Format(result.Median(2))}/{Format(result.Median(3))}");
    }

    private FrameSample ReadTiming()
    {
        double interval = Time.unscaledDeltaTime * 1000d;
        FrameTimingManager.CaptureFrameTimings();
        if (FrameTimingManager.GetLatestTimings(1, latestTimings) != 0)
        {
            FrameTiming timing = latestTimings[0];
            if (timing.frameStartTimestamp != 0 && timing.frameStartTimestamp != lastTimingTimestamp)
            {
                lastTimingTimestamp = timing.frameStartTimestamp;
                return new FrameSample(interval, timing.gpuFrameTime, timing.cpuMainThreadFrameTime,
                    timing.cpuRenderThreadFrameTime, timing.frameStartTimestamp);
            }
        }
        return new FrameSample(interval, double.NaN, double.NaN, double.NaN, 0);
    }

    private void SelectSignal(PhaseResult[,] results, PhaseResult before, PhaseResult afterReduction, PhaseResult restored)
    {
        for (int metric = 0; metric < MetricNames.Length; metric++)
        {
            double bothLowUpper = double.NegativeInfinity;
            double oneHighUpper = double.NegativeInfinity;
            double backgroundHighLower = double.PositiveInfinity;
            double bothHighLower = double.PositiveInfinity;
            for (int r = 0; r < sweepRepeats; r++)
            {
                bothLowUpper = Math.Max(bothLowUpper, results[r, 0].FilteredPercentile(metric, .9));
                oneHighUpper = Math.Max(oneHighUpper, Math.Max(results[r, 1].FilteredPercentile(metric, .9),
                    results[r, 2].FilteredPercentile(metric, .9)));
                backgroundHighLower = Math.Min(backgroundHighLower, results[r, 2].FilteredPercentile(metric, .1));
                bothHighLower = Math.Min(bothHighLower, results[r, 3].FilteredPercentile(metric, .1));
            }
            double enterGap = bothHighLower - oneHighUpper;
            double restoreGap = backgroundHighLower - bothLowUpper;
            double downThenUp = Math.Min(before.Median(metric), restored.Median(metric)) - afterReduction.Median(metric);
            AddSummary($"gate {MetricNames[metric]}: enter_gap_ms={Format(enterGap)}; restore_gap_ms={Format(restoreGap)}; fixed_recovery_ms={Format(downThenUp)}");
            if (signal < 0 && enterGap >= minimumEffectMs && restoreGap >= minimumEffectMs && downThenUp >= minimumEffectMs)
            {
                signal = metric;
                enterThreshold = .5 * (oneHighUpper + bothHighLower);
                restoreThreshold = .5 * (bothLowUpper + backgroundHighLower);
            }
        }
        AddSummary(signal < 0 ? "reactive=skipped; no timing signal passed the fixed-load and recovery checks" :
            $"reactive=enabled; signal={MetricNames[signal]}; enter_ms={Format(enterThreshold)}; restore_ms={Format(restoreThreshold)}");
    }

    private string ApplyReactive(FrameSample sample, double now, double alpha)
    {
        if (now - lastSignalAt > smoothingSeconds)
        {
            filtered = double.NaN;
            thresholdSince = double.NaN;
        }
        double value = sample.At(signal);
        if (!ValidTime(value)) return "none";
        lastSignalAt = now;
        filtered = Smooth(filtered, value, alpha);
        bool crossed = reduced ? filtered < restoreThreshold : filtered > enterThreshold;
        if (!crossed || now < nextActionAt)
        {
            thresholdSince = double.NaN;
            return "none";
        }
        if (double.IsNaN(thresholdSince)) thresholdSince = now;
        if (now - thresholdSince < transitionHoldSeconds) return "none";

        reduced = !reduced;
        SetCount(controllablePool, ref controllableCount, reduced ? controllableLow : controllableHigh);
        nextActionAt = now + cooldownSeconds;
        thresholdSince = double.NaN;
        return reduced ? "reduce" : "restore";
    }

    private void WriteSample(string device, string protocol, int repeat, string phase, double elapsed, double now,
        bool settled, int observedControl, FrameSample sample, bool reactive, string action)
    {
        csvLine.Clear();
        csvLine.Append(device).Append(',').Append(seed).Append(',').Append(protocol).Append(',').Append(repeat).Append(',');
        csvLine.Append(phaseIndex).Append(',').Append(phase).Append(',').Append(Format(elapsed)).Append(',');
        csvLine.Append(Format(now - runStart)).Append(',').Append(Time.frameCount).Append(',').Append(settled ? '1' : '0').Append(',');
        csvLine.Append(backgroundCount).Append(',').Append(observedControl).Append(',').Append(Format(sample.Interval)).Append(',');
        csvLine.Append(Format(sample.Gpu)).Append(',').Append(Format(sample.CpuMain)).Append(',').Append(Format(sample.CpuRender)).Append(',');
        csvLine.Append(sample.TimingTimestamp).Append(',');
        if (reactive)
        {
            csvLine.Append(MetricNames[signal]).Append(',').Append(Format(filtered)).Append(',');
            csvLine.Append(Format(enterThreshold)).Append(',').Append(Format(restoreThreshold));
        }
        else csvLine.Append(",,,");
        samplesFile.WriteLine(csvLine.Append(',').Append(action).ToString());
    }

    private static double Smooth(double previous, double value, double alpha) =>
        ValidTime(previous) ? previous + alpha * (value - previous) : value;

    private static bool ValidTime(double value) => value > 0 && !double.IsInfinity(value) && !double.IsNaN(value);
    private static string Format(double value) => double.IsNaN(value) || double.IsInfinity(value) ? "" : value.ToString("F4", Invariant);
    private void AddSummary(string line) => summary.AppendLine(line);

    private void CloseSamples()
    {
        samplesFile?.Dispose();
        samplesFile = null;
    }

    private void OnDestroy() => CloseSamples();
}