using System;

internal sealed class S03QueryCapProtocol
{
    internal const int ReducedCap = 1280;
    internal const int MaximumQueries = 4096;
    internal const int MedianFrames = 15;
    internal const double FrameTriggerMs = 17.5;
    internal const double WorkWarningMs = 5.5;
    internal const double TriggerHoldSeconds = 0.25;
    internal const double FrameRecoveryMs = 17.0;
    internal const double RecoveryHoldSeconds = 0.5;

    private const int BaselineQueries = 1024;
    private const int ModerateQueries = 2048;

    internal enum Condition { Uncapped, FixedCap, Reactive }

    private static readonly Phase[] Schedule =
    {
        new Phase("baseline", 5, BaselineQueries, BaselineQueries),
        new Phase("ramp_2048", 5, BaselineQueries, ModerateQueries),
        new Phase("hold_2048", 4, ModerateQueries, ModerateQueries),
        new Phase("recover_ramp_2048", 5, BaselineQueries, BaselineQueries),
        new Phase("ramp_4096", 6, BaselineQueries, MaximumQueries),
        new Phase("hold_4096", 5, MaximumQueries, MaximumQueries),
        new Phase("recover_ramp_4096", 5, BaselineQueries, BaselineQueries),
        new Phase("burst_2048", 4, ModerateQueries, ModerateQueries),
        new Phase("recover_burst_2048", 5, BaselineQueries, BaselineQueries),
        new Phase("burst_4096", 5, MaximumQueries, MaximumQueries),
        new Phase("recover_burst_4096", 5, BaselineQueries, BaselineQueries)
    };

    private readonly Condition condition;
    private readonly RollingMedian intervals = new RollingMedian();
    private readonly RollingMedian work = new RollingMedian();
    private SustainedCondition overload;
    private SustainedCondition workWarning;
    private SustainedCondition recovery;
    private bool workWarningActive;
    private bool capped;

    internal S03QueryCapProtocol(Condition condition)
    {
        this.condition = condition;
        capped = condition == Condition.FixedCap;
    }

    internal static bool TryGetDemand(double elapsed, out Demand demand)
    {
        for (int i = 0; i < Schedule.Length; i++)
        {
            Phase phase = Schedule[i];
            if (elapsed < phase.Seconds)
            {
                int requested = phase.StartQueries + (int)Math.Round(
                    (phase.EndQueries - phase.StartQueries) * elapsed / phase.Seconds);
                demand = new Demand(i + 1, phase.Name, elapsed, requested);
                return true;
            }
            elapsed -= phase.Seconds;
        }
        demand = default;
        return false;
    }

    internal void ObserveFrame(double intervalMs, double workMs)
    {
        intervals.Add(intervalMs);
        work.Add(workMs);
    }

    internal Decision Decide(int requested, double now)
    {
        double intervalMedian = intervals.Value;
        double workMedian = work.Value;
        bool overloaded = overload.Observe(intervalMedian > FrameTriggerMs, now, TriggerHoldSeconds);
        bool warning = workWarning.Observe(workMedian > WorkWarningMs, now, TriggerHoldSeconds);
        bool warningRaised = warning && !workWarningActive;
        workWarningActive = warning;
        string change = "";

        if (condition == Condition.Reactive)
        {
            bool recovered = recovery.Observe(
                capped && requested <= ReducedCap && intervalMedian <= FrameRecoveryMs, now, RecoveryHoldSeconds);
            if (capped && recovered)
            {
                capped = false;
                change = "restore";
            }
            else if (!capped && requested > ReducedCap && overloaded)
            {
                capped = true;
                change = "reduce";
            }
        }

        int activeCap = capped ? ReducedCap : 0;
        int executed = capped ? Math.Min(requested, activeCap) : requested;
        return new Decision(activeCap, executed, change, intervalMedian, workMedian, overloaded, warningRaised);
    }

    internal readonly struct Demand
    {
        internal readonly int PhaseIndex;
        internal readonly string PhaseName;
        internal readonly double PhaseElapsed;
        internal readonly int Requested;

        internal Demand(int phaseIndex, string phaseName, double phaseElapsed, int requested)
        {
            PhaseIndex = phaseIndex;
            PhaseName = phaseName;
            PhaseElapsed = phaseElapsed;
            Requested = requested;
        }
    }

    internal readonly struct Decision
    {
        internal readonly int Cap;
        internal readonly int Executed;
        internal readonly string CapChange;
        internal readonly double IntervalMedian;
        internal readonly double WorkMedian;
        internal readonly bool FrameOverload;
        internal readonly bool WorkWarningRaised;

        internal Decision(int cap, int executed, string capChange, double intervalMedian, double workMedian,
            bool frameOverload, bool workWarningRaised)
        {
            Cap = cap;
            Executed = executed;
            CapChange = capChange;
            IntervalMedian = intervalMedian;
            WorkMedian = workMedian;
            FrameOverload = frameOverload;
            WorkWarningRaised = workWarningRaised;
        }
    }

    private readonly struct Phase
    {
        internal readonly string Name;
        internal readonly double Seconds;
        internal readonly int StartQueries;
        internal readonly int EndQueries;

        internal Phase(string name, double seconds, int startQueries, int endQueries)
        {
            Name = name;
            Seconds = seconds;
            StartQueries = startQueries;
            EndQueries = endQueries;
        }
    }

    private struct SustainedCondition
    {
        private double? since;

        internal bool Observe(bool active, double now, double holdSeconds)
        {
            if (!active)
            {
                since = null;
                return false;
            }
            if (!since.HasValue) since = now;
            return now - since.Value >= holdSeconds;
        }
    }

    private sealed class RollingMedian
    {
        private readonly double[] history = new double[MedianFrames];
        private readonly double[] sorted = new double[MedianFrames];
        private int next;
        private int count;

        internal double Value { get; private set; } = double.NaN;

        internal void Add(double value)
        {
            history[next] = value;
            next = (next + 1) % MedianFrames;
            if (count < MedianFrames) count++;
            if (count < MedianFrames) return;
            Array.Copy(history, sorted, MedianFrames);
            Array.Sort(sorted);
            Value = sorted[MedianFrames / 2];
        }
    }
}