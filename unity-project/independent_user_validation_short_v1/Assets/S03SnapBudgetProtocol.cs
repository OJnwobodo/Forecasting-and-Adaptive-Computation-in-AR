using System;
using System.Collections.Generic;

internal sealed class S03SnapBudgetProtocol
{
    internal const int QuietEssential = 256;
    internal const int BusyEssential = 1024;
    internal const int OptionalDemand = 1280;
    internal const int FixedLow = 256;
    internal const int FixedHigh = 1024;
    internal const int ScanSide = 32;
    internal const int CandidatesPerScan = ScanSide * ScanSide;
    internal const double WorkTargetMs = 5.0;
    internal const int ConditionCount = 4;
    internal const int HalfScanBudget = FixedHigh / 2;
    private const double EstimateWeight = .2;
    private const double UpdateSeconds = .25;

    internal enum Condition { Uncapped, Low, High, Adaptive, CurrentCount, Forecast, ForecastShadow, GbdtFixedShadow, GbdtCountShadow, GbdtActive, TaskRule, TaskGbdt }

    private static readonly int[] BaseOrder = { 0, 1, 3, 2 };
    private static readonly Condition[] ForecastOrder =
        { Condition.Adaptive, Condition.CurrentCount, Condition.Forecast, Condition.ForecastShadow };
    private static readonly Condition[] ComparisonOrder =
        { Condition.Low, Condition.High, Condition.Adaptive, Condition.CurrentCount };
    private static readonly Condition[] GbdtOrder =
        { Condition.GbdtFixedShadow, Condition.CurrentCount, Condition.GbdtCountShadow, Condition.GbdtActive };
    // Task-driven comparison: no control, best reactive, hand-written anticipation, learned anticipation.
    private static readonly Condition[] TaskOrder =
        { Condition.High, Condition.CurrentCount, Condition.TaskRule, Condition.TaskGbdt };
    private static readonly string[] PhaseNames =
    {
        "quiet", "essential_ramp", "essential_high", "recovery_ramp", "essential_burst", "recovery_burst"
    };
    private const double PhaseSeconds = 6;

    private readonly Condition condition;
    internal double ReserveMs { get; }
    internal double CostPerCheckMs => costPerCandidate;
    internal int Observations => observations;
    private readonly S03EssentialWorkForecast forecast;
    private double essentialEstimate;
    private double costPerCandidate;
    private int observations;
    private int budget = FixedLow;
    private double nextUpdate;

    internal double ForecastEssentialMs { get; private set; } = double.NaN;
    internal int ForecastBudget { get; private set; }
    internal bool BudgetUpdated { get; private set; }
    internal double DecisionEstimateMs { get; private set; } = double.NaN;

    internal S03SnapBudgetProtocol(Condition condition, double reserveMs = 0)
    {
        this.condition = condition;
        ReserveMs = reserveMs;
        if (condition == Condition.Forecast || condition == Condition.ForecastShadow)
            forecast = new S03EssentialWorkForecast();
    }

    internal static Condition ConditionAt(int order, int block) => (Condition)((BaseOrder[block] + order) % ConditionCount);

    internal static Condition ConditionAt(int order, int block, bool forecastPilot) => forecastPilot
        ? ForecastOrder[(BaseOrder[block] + order) % ConditionCount]
        : ConditionAt(order, block);

    internal static Condition ComparisonConditionAt(int order, int block) =>
        ComparisonOrder[(BaseOrder[block] + order) % ConditionCount];

    internal static Condition GbdtConditionAt(int order, int block) =>
        GbdtOrder[(BaseOrder[block] + order) % ConditionCount];

    internal static Condition TaskConditionAt(int order, int block) =>
        TaskOrder[(BaseOrder[block] + order) % ConditionCount];

    internal static string Label(Condition condition) => condition switch
    {
        Condition.Uncapped => "uncapped",
        Condition.Low => "fixed_low",
        Condition.High => "fixed_high",
        Condition.CurrentCount => "current_count",
        Condition.Forecast => "forecast",
        Condition.ForecastShadow => "forecast_shadow",
        Condition.GbdtFixedShadow => "gbdt_fixed_shadow",
        Condition.GbdtCountShadow => "gbdt_count_shadow",
        Condition.GbdtActive => "gbdt_active",
        Condition.TaskRule => "task_rule",
        Condition.TaskGbdt => "task_gbdt",
        _ => "adaptive"
    };

    internal static bool TryGetDemand(double elapsed, out int phase, out string name, out int essential)
    {
        phase = (int)(elapsed / PhaseSeconds);
        if (phase >= PhaseNames.Length)
        {
            name = "";
            essential = 0;
            return false;
        }
        name = PhaseNames[phase];
        essential = phase switch
        {
            1 => QuietEssential + (int)Math.Round((BusyEssential - QuietEssential) * (elapsed % PhaseSeconds) / PhaseSeconds),
            2 or 4 => BusyEssential,
            _ => QuietEssential
        };
        return true;
    }

    internal int GetBudget(double now, int essentialQueries = QuietEssential, double predictedEssentialMs = double.NaN)
    {
        BudgetUpdated = false;
        switch (condition)
        {
            case Condition.Uncapped: return OptionalDemand;
            case Condition.Low: return FixedLow;
            case Condition.High: return FixedHigh;
        }
        if (observations >= 8 && now >= nextUpdate)
        {
            double decisionEstimate = essentialEstimate;
            if (condition == Condition.CurrentCount || condition == Condition.TaskRule || condition == Condition.TaskGbdt)
                decisionEstimate = S03EssentialWorkForecast.Estimate(essentialQueries);
            // Anticipation can only add caution on top of the current count; it never raises the budget.
            if ((condition == Condition.TaskRule || condition == Condition.TaskGbdt) && !double.IsNaN(predictedEssentialMs))
                decisionEstimate = Math.Max(decisionEstimate, predictedEssentialMs);
            DecisionEstimateMs = decisionEstimate;
            if (forecast != null)
            {
                ForecastEssentialMs = forecast.Predict(now, essentialQueries);
                ForecastBudget = SelectBudget(ForecastEssentialMs, costPerCandidate);
            }
            budget = condition == Condition.Forecast ? ForecastBudget : SelectBudget(decisionEstimate, costPerCandidate, ReserveMs);
            nextUpdate = now + UpdateSeconds;
            BudgetUpdated = true;
        }
        forecast?.Observe(now, essentialQueries);
        return budget;
    }

    internal static int SelectBudget(double essentialMs, double costPerCheck, double reserveMs = 0)
    {
        double available = Math.Max(0, WorkTargetMs - essentialMs - reserveMs);
        double estimate = available / Math.Max(.0001, costPerCheck);
        if (estimate >= FixedHigh) return FixedHigh;
        if (estimate >= HalfScanBudget) return HalfScanBudget;
        return FixedLow;
    }

    internal void ObserveWork(double essentialMs, double optionalMs, int executed)
    {
        double perCandidate = optionalMs / executed;
        double weight = observations == 0 ? 1 : EstimateWeight;
        essentialEstimate += weight * (essentialMs - essentialEstimate);
        costPerCandidate += weight * (perCandidate - costPerCandidate);
        observations++;
    }
}

internal sealed class S03EssentialWorkForecast
{
    internal const double LookbackSeconds = .25;
    internal const double ProjectionSeconds = .125;
    internal const double MsPerQuery = .003765666;
    internal const double InterceptMs = .105594689;

    private readonly Queue<(double Time, int Count)> history = new Queue<(double, int)>(128);
    private (double Time, int Count) lastOutsideWindow;
    private bool hasOutsideWindow;

    internal static double Estimate(double queries) => InterceptMs + MsPerQuery * queries;

    internal double Predict(double now, int current)
    {
        while (history.Count > 0 && history.Peek().Time <= now - LookbackSeconds)
        {
            lastOutsideWindow = history.Dequeue();
            hasOutsideWindow = true;
        }
        var older = hasOutsideWindow ? lastOutsideWindow : history.Peek();
        double rate = (current - older.Count) / (now - older.Time);
        double projected = current + rate * ProjectionSeconds;
        return Estimate(Math.Max(S03SnapBudgetProtocol.QuietEssential,
                                 Math.Min(S03SnapBudgetProtocol.BusyEssential, projected)));
    }

    internal void Observe(double now, int count) => history.Enqueue((now, count));
}
