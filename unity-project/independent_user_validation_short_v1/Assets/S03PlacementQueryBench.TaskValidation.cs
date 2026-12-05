using System;
using System.Collections;
using System.IO;
using UnityEngine;

public sealed partial class S03PlacementQueryBench
{
    [SerializeField, Tooltip("Frozen calibrated comparison, four balanced orders in one launch, with a manual break between runs.")]
    private bool runTaskDrivenValidation;
    internal bool UsesTaskValidation => UsesTaskDrivenLoad && runTaskDrivenValidation;
    internal float ActiveTaskRuleRadius => UsesTaskValidation ? S03TaskValidationSettings.RuleRadiusM : TaskRuleRadius;
#if UNITY_EDITOR
    [NonSerialized] internal bool ValidationSmokeTest;
#endif
    private double ActiveTaskConditionSeconds
    {
        get
        {
#if UNITY_EDITOR
            if (UsesTaskValidation && ValidationSmokeTest) return 2;
#endif
            return S03TaskValidationSettings.ConditionSeconds;
        }
    }
    private double ActiveWarmupSeconds
    {
        get
        {
#if UNITY_EDITOR
            if (UsesTaskValidation && ValidationSmokeTest) return .5;
#endif
            return SnapComparisonWarmupSeconds;
        }
    }

    private double ValidationReserve(S03SnapBudgetProtocol.Condition condition)
    {
        if (!UsesTaskValidation) return 0;
        return condition == S03SnapBudgetProtocol.Condition.CurrentCount ? S03TaskValidationSettings.CountReserveMs
             : condition == S03SnapBudgetProtocol.Condition.TaskRule ? S03TaskValidationSettings.RuleReserveMs : 0;
    }

    private IEnumerator RecordTaskValidationSession(string directory, string device)
    {
        if (!LoadTaskGbdtModel())
        {
            snapBudgetTask.AbortValidationSession("Frozen model validation failed");
            yield break;
        }
        for (int run = 1; run <= S03TaskValidationSettings.Runs; run++)
        {
            if (run > 1)
            {
                snapBudgetTask.PauseValidationSession(run);
                while (snapBudgetTask.ValidationWaiting) yield return null;
                snapBudgetTask.PrepareValidationRun(run);
            }
            string stem = $"S03_TaskDrivenValidation_{device}_{snapBudgetTask.ValidationSessionId}_run{run:D2}";
            string path = Path.Combine(directory, stem);
            OpenRunCsv(path);
            summary.AppendLine($"device={device}; scene={gameObject.scene.name}; seed={seed}; room_colliders={surfaces.Length}");
            summary.AppendLine(FormattableString.Invariant(
                $"session_id={snapBudgetTask.ValidationSessionId}; session_run={run}; session_runs=4; protocol_version={S03TaskValidationSettings.Protocol}; actual_condition_seconds={ActiveTaskConditionSeconds}; actual_warmup_seconds={ActiveWarmupSeconds}"));
            summary.AppendLine(FormattableString.Invariant(
                $"count_reserve_ms={S03TaskValidationSettings.CountReserveMs}; rule_reserve_ms={S03TaskValidationSettings.RuleReserveMs}; frozen_rule_radius_m={S03TaskValidationSettings.RuleRadiusM}; frozen_gbdt_offset_ms={S03TaskValidationSettings.GbdtOffsetMs}; inference_in_all_conditions=1; forecast_target=current_plus_next_14_query_cost_proxy_max; proxy_intercept_ms={S03EssentialWorkForecast.InterceptMs}; proxy_ms_per_query={S03EssentialWorkForecast.MsPerQuery}"));
            summary.AppendLine($"unity_version={Application.unityVersion}; device_model={SystemInfo.deviceModel}; os={SystemInfo.operatingSystem}; display_hz={Screen.currentResolution.refreshRate}; preview_policy=close_device_portal_live_preview; timing=unscaled_frame_interval_and_stopwatch_query_work; display_latency_measured=0");
            yield return RecordSnapBudgetPilot();
            snapBudgetTask.FinishValidationRun();
            CompleteRunCsv(path);
            snapBudgetTask.RecordValidationFile(stem + ".csv", stem + "_summary.txt");
        }
        snapBudgetTask.CompleteValidationSession();
    }

    private void WriteTaskValidationHeader()
    {
        csv.Write(",session_id,session_run,protocol_version,previous_optional,budget_changed,budget_delta," +
                  "shadow_budget_updated,decision_realtime_s,decision_frame_idx,cost_per_check_ema_ms," +
                  "current_query_cost_proxy_ms,policy_reserve_ms,current_count_unreserved_optional,current_count_calibrated_optional," +
                  "rule_calibrated_optional,gbdt_shadow_optional,decision_forecast_raw_ms,decision_forecast_adjusted_ms," +
                  "below_calibrated_count_budget,support_onset,preview_visible,preview_input_frame_idx,preview_input_age_frames," +
                  "query_work_over_5_5_ms,frame_over_18_ms,frame_over_25_ms");
        for (int i = 0; i < S03TaskGbdtModel.FeatureCount; i++) csv.Write(",feature_" + S03TaskGbdtModel.FeatureName(i));
    }

    private sealed class TaskValidationAudit
    {
        internal int PreviousOptional = 256;
        internal int LastOptional = 256;
        internal bool Changed;
        internal bool Updated;
        internal int CountUnreserved = 256, CountCalibrated = 256, Rule = 256, Gbdt = 256;
        internal double Time = double.NaN, Cost = double.NaN, RawPrediction = double.NaN;
        internal int Frame = -1;
        internal int PreviousSupport;
        private int samples;
        private double nextShadowUpdate;

        internal void Decision(S03SnapBudgetProtocol protocol, int optional, int essential, double prediction,
                               bool rule, double now, int frame)
        {
            PreviousOptional = LastOptional;
            Changed = samples++ > 0 && optional != LastOptional;
            LastOptional = optional;
            Updated = protocol.Observations >= 8 && (protocol.BudgetUpdated || now >= nextShadowUpdate);
            if (!Updated) return;
            Time = now;
            Frame = frame;
            Cost = protocol.CostPerCheckMs;
            RawPrediction = prediction;
            double current = S03EssentialWorkForecast.Estimate(essential);
            CountUnreserved = S03SnapBudgetProtocol.SelectBudget(current, Cost);
            CountCalibrated = S03SnapBudgetProtocol.SelectBudget(current, Cost, S03TaskValidationSettings.CountReserveMs);
            double ruleEstimate = rule ? Math.Max(current, S03EssentialWorkForecast.Estimate(1024)) : current;
            Rule = S03SnapBudgetProtocol.SelectBudget(ruleEstimate, Cost, S03TaskValidationSettings.RuleReserveMs);
            Gbdt = S03SnapBudgetProtocol.SelectBudget(Math.Max(current, prediction - S03TaskValidationSettings.GbdtOffsetMs), Cost);
            nextShadowUpdate = now + .25;
        }
    }

    private void AppendTaskValidationRow(TaskValidationAudit audit, S03SnapBudgetProtocol protocol,
        S03TaskGbdtModel.Forecaster predictor, int optional, int essential, S03TaskDrivenDemand.Sample sample,
        S03TableTransferTask.SnapInput input, double start, int frame, double interval, double work, double previewAge)
    {
        int previewFrame = snapBudgetTask.ValidationPreviewFrame;
        bool visible = !double.IsNaN(previewAge);
        csvLine.Append(',').Append(snapBudgetTask.ValidationSessionId).Append(',').Append(snapBudgetTask.ValidationRun)
               .Append(',').Append(S03TaskValidationSettings.Protocol).Append(',').Append(audit.PreviousOptional)
               .Append(',').Append(audit.Changed ? 1 : 0).Append(',').Append(optional - audit.PreviousOptional)
               .Append(',').Append(audit.Updated ? 1 : 0).Append(',').Append(audit.Time.ToString("F6", Invariant))
               .Append(',').Append(audit.Frame).Append(',').Append(audit.Cost.ToString("R", Invariant))
               .Append(',').Append(S03EssentialWorkForecast.Estimate(essential).ToString("R", Invariant))
               .Append(',').Append(protocol.ReserveMs.ToString("R", Invariant))
               .Append(',').Append(audit.CountUnreserved).Append(',').Append(audit.CountCalibrated)
               .Append(',').Append(audit.Rule).Append(',').Append(audit.Gbdt)
               .Append(',').Append(Format(audit.RawPrediction))
               .Append(',').Append(Format(audit.RawPrediction - S03TaskValidationSettings.GbdtOffsetMs))
               .Append(',').Append(optional < audit.CountCalibrated ? 1 : 0)
               .Append(',').Append(sample.LoadSupport > 0 && audit.PreviousSupport == 0 ? 1 : 0)
               .Append(',').Append(visible ? 1 : 0).Append(',');
        if (visible) csvLine.Append(previewFrame);
        csvLine.Append(',');
        if (visible && previewFrame >= 0) csvLine.Append(frame - previewFrame);
        csvLine.Append(',').Append(work > 5.5 ? 1 : 0)
               .Append(',').Append(interval > 18 ? 1 : 0).Append(',').Append(interval > 25 ? 1 : 0);
        audit.PreviousSupport = sample.LoadSupport;
        for (int i = 0; i < S03TaskGbdtModel.FeatureCount; i++)
        {
            csvLine.Append(',');
            if (audit.Updated) csvLine.Append(predictor.FeatureValue(i).ToString("R", Invariant));
        }
    }
}
