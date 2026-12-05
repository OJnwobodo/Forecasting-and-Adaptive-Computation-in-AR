using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using Stopwatch = System.Diagnostics.Stopwatch;

public sealed partial class S03PlacementQueryBench
{
    [SerializeField] private S03TableTransferTask snapBudgetTask;
    [SerializeField] private bool runSnapForecastPilot;
    [SerializeField] private bool runSnapBudgetComparison;
    [SerializeField] private bool runSnapGbdtCollection;
    [SerializeField] private bool runSnapGbdtSelfTest;
    [SerializeField, Tooltip("Essential load caused by the task (approach, grab, head turn) instead of a clock schedule.")] private bool runTaskDrivenLoad;

    private const int SnapComparisonWarmupSeconds = 15;
    internal const int GbdtCollectionRuns = 4;

    private int snapOrder;
    private S03SnapGbdtModel.Bundle snapGbdtModel;
    private string snapGbdtHash;
    private S03TaskGbdtModel.Bundle taskGbdtModel;
    private string taskGbdtHash;
    private string taskGbdtResource = S03TaskGbdtModel.ResourceName;
    internal const float TaskRuleRadius = .35f;

    internal bool UsesSnapBudgetPilot => snapBudgetTask != null;
    internal bool UsesSnapBudgetComparison => UsesSnapBudgetPilot && runSnapBudgetComparison;
    internal bool UsesSnapGbdtCollection => UsesSnapBudgetPilot && runSnapGbdtCollection;
    internal bool UsesSnapGbdtSelfTest => UsesSnapBudgetPilot && runSnapGbdtSelfTest;
    internal bool UsesTaskDrivenLoad => UsesSnapBudgetPilot && runTaskDrivenLoad;
    internal bool MeasuresSnapGrabAnchor => UsesSnapGbdtCollection || UsesSnapGbdtSelfTest || UsesTaskDrivenLoad;
    internal bool UsesSnapPractice => UsesSnapBudgetComparison || UsesSnapGbdtCollection || UsesSnapGbdtSelfTest || UsesTaskDrivenLoad;

    internal bool LoadTaskGbdtModel()
    {
        taskGbdtResource = snapBudgetTask.UsesWalkingDelivery ? S03TaskGbdtModel.WalkingResourceName : S03TaskGbdtModel.ResourceName;
        taskGbdtModel = S03TaskGbdtModel.Load(taskGbdtResource, out taskGbdtHash);
        if (taskGbdtModel != null && (!UsesTaskValidation ||
            (taskGbdtHash == S03TaskValidationSettings.ModelSha256 && taskGbdtModel.offsetMs == S03TaskValidationSettings.GbdtOffsetMs))) return true;
        Debug.LogError($"[Task GBDT] Resources/{taskGbdtResource}.json is missing or does not match the 23-feature layout.", this);
        return false;
    }

    private bool LoadSnapGbdtModel()
    {
        TextAsset asset = Resources.Load<TextAsset>(S03SnapGbdtModel.ResourceName);
        if (asset != null)
        {
            snapGbdtModel = JsonUtility.FromJson<S03SnapGbdtModel.Bundle>(asset.text);
            using (var hash = System.Security.Cryptography.SHA256.Create())
                snapGbdtHash = BitConverter.ToString(hash.ComputeHash(asset.bytes)).Replace("-", "").ToLowerInvariant();
        }
        if (snapGbdtModel != null && snapGbdtModel.IsCompatible()) return true;
        Debug.LogError("[Snap GBDT] The H=1/H=5 model is missing or incompatible.", this);
        return false;
    }

    private IEnumerator RecordGbdtCollectionSession(string directory, string device)
    {
        var usedSeeds = new HashSet<int>();
        for (int run = 1; run <= GbdtCollectionRuns; run++)
        {
            int scheduleSeed;
            do { scheduleSeed = Guid.NewGuid().GetHashCode() & int.MaxValue; }
            while (!usedSeeds.Add(scheduleSeed));

            if (run > 1) snapBudgetTask.PrepareGbdtCollectionRun(run);
            string session = snapBudgetTask.GbdtCollectionSessionId;
            string collectionPrefix = !UsesTaskDrivenLoad ? "S03_SnapGbdtCollection"
                : snapBudgetTask.UsesWalkingDelivery ? "S03_WalkingCollection" : "S03_TaskDrivenCollection";
            string path = Path.Combine(directory, $"{collectionPrefix}_{device}_{session}_run{run:D2}");
            OpenRunCsv(path);
            summary.AppendLine($"device={device}; scene={gameObject.scene.name}; seed={seed}; room_colliders={surfaces.Length}");
            summary.AppendLine($"collection_session={session}; collection_run={run}; collection_runs={GbdtCollectionRuns}");
            yield return RecordSnapBudgetPilot(scheduleSeed);
            snapBudgetTask.FinishGbdtCollectionRun();
            CompleteRunCsv(path);
        }
    }

    private IEnumerator RecordSnapBudgetPilot(int? collectionSeed = null)
    {
        snapOrder = collectionSeed.HasValue ? 0 : snapBudgetTask.SelectedSnapOrder;
        csv.Write("order_index,block,condition,phase_index,phase,condition_elapsed_s," +
                  "essential_queries,optional_requested,optional_executed,essential_work_ms,snap_work_ms,frame_interval_ms," +
                  "valid_support_checks,scans_completed,held_block,grab_sequence,snap_eligible,preview_refreshed,preview_age_ms," +
                  "batch_start_realtime_s,batch_frame_idx,discarded_partial_checks");
        S03SnapSpikeSchedule spikeSchedule = null;
        S03TaskDrivenDemand taskDemand = UsesTaskDrivenLoad ? new S03TaskDrivenDemand(snapBudgetTask, Camera.main) : null;
        if (taskDemand != null && !collectionSeed.HasValue && taskGbdtModel == null && !LoadTaskGbdtModel())
        {
            csv.WriteLine();
            summary.AppendLine("status=task_gbdt_model_missing");
            yield break;
        }
        if (taskDemand != null)
        {
            csv.Write(",grab_anchor_error_mm,practice_grab,head_lin_speed_mps,head_ang_speed_dps,hand_speed_mps,hand_target_dist_m," +
                      "block_speed_mps,block_target_dist_m,closing_speed_mps,held,since_grab_s,load_support,load_grab,load_head,load_walk");
            string mode = UsesTaskValidation ? S03TaskValidationSettings.Protocol : collectionSeed.HasValue ? "task_driven_collection" : "task_driven_comparison";
            summary.AppendLine(FormattableString.Invariant(
                $"protocol={mode}; condition_seconds={S03TaskDrivenDemand.ConditionSeconds}; base_essential={S03TaskDrivenDemand.BaseEssential}; support_essential={S03TaskDrivenDemand.SupportEssential}; grab_burst_essential={S03TaskDrivenDemand.GrabBurstEssential}; head_essential={S03TaskDrivenDemand.HeadEssential}; max_essential={S03TaskDrivenDemand.MaximumEssential}; approach_radius_m={S03TaskDrivenDemand.ApproachRadius}; grab_burst_s={S03TaskDrivenDemand.GrabBurstSeconds}; head_full_turn_dps={S03TaskDrivenDemand.HeadFullTurnDps}; walking_delivery={(snapBudgetTask.UsesWalkingDelivery ? 1 : 0)}; walk_essential={S03TaskDrivenDemand.WalkEssential}; walk_full_speed_mps={S03TaskDrivenDemand.WalkFullSpeed}; walk_smoothing={S03TaskDrivenDemand.WalkSmoothing}; warmup_s={SnapComparisonWarmupSeconds}; collection_optional={S03SnapBudgetProtocol.FixedHigh}; event_log={snapBudgetTask.EventLogFileName}"));
            if (!collectionSeed.HasValue)
            {
                csv.Write(",budget_updated,budget_decision_ms,task_gbdt_pred_ms,task_gbdt_inference_ms,task_rule_flag,decision_estimate_ms,anticipation_applied");
                summary.AppendLine(FormattableString.Invariant(
                    $"task_gbdt_model={taskGbdtResource}; task_gbdt_sha256={taskGbdtHash}; task_gbdt_trees={taskGbdtModel.trees.Length}; task_gbdt_offset_ms={taskGbdtModel.offsetMs}; task_gbdt_horizon_frames={taskGbdtModel.horizonFrames}; task_rule_radius_m={ActiveTaskRuleRadius}; budget_update_s=0.25"));
            }
        }
        else if (collectionSeed.HasValue)
        {
            int scheduleSeed = collectionSeed.Value;
            spikeSchedule = new S03SnapSpikeSchedule(scheduleSeed);
            csv.Write(",pending_essential_jobs,grab_anchor_error_mm,practice_grab");
            summary.AppendLine(FormattableString.Invariant(
                $"protocol=gbdt_collection; schedule_seed={scheduleSeed}; episode_count={S03SnapSpikeSchedule.EpisodeCount}; episode_seconds={S03SnapSpikeSchedule.EpisodeSeconds}; max_essential_queries={S03SnapSpikeSchedule.MaximumEssential}; warmup_s={SnapComparisonWarmupSeconds}; collection_optional={S03SnapBudgetProtocol.FixedHigh}; event_log={snapBudgetTask.EventLogFileName}"));
        }
        else if (UsesSnapGbdtSelfTest)
        {
            csv.Write(",grab_anchor_error_mm,practice_grab,budget_updated,budget_decision_ms," +
                      "baseline_optional,gbdt_h1_ms,gbdt_h5_ms,gbdt_inference_ms,gbdt_suggested_optional,gbdt_applied");
            summary.AppendLine(FormattableString.Invariant(
                $"protocol=gbdt_self_test; model={S03SnapGbdtModel.ResourceName}; model_sha256={snapGbdtHash}; history_frames={S03SnapGbdtModel.History}; control_horizon_frames=5; warmup_s={SnapComparisonWarmupSeconds}; event_log={snapBudgetTask.EventLogFileName}"));
        }
        else if (runSnapForecastPilot)
        {
            csv.Write(",budget_updated,budget_decision_ms,forecast_essential_ms,forecast_optional_budget");
            summary.AppendLine(FormattableString.Invariant(
                $"protocol=forecast_pilot; model=current_count_trend; lookback_s={S03EssentialWorkForecast.LookbackSeconds}; projection_s={S03EssentialWorkForecast.ProjectionSeconds}; ms_per_query={S03EssentialWorkForecast.MsPerQuery}; intercept_ms={S03EssentialWorkForecast.InterceptMs}"));
        }
        else if (runSnapBudgetComparison)
        {
            csv.Write(",budget_updated,budget_decision_ms");
            summary.AppendLine(FormattableString.Invariant(
                $"protocol=budget_comparison; warmup_s={SnapComparisonWarmupSeconds}; warmup_essential={S03SnapBudgetProtocol.QuietEssential}; warmup_optional={S03SnapBudgetProtocol.FixedHigh}; current_count_ms_per_query={S03EssentialWorkForecast.MsPerQuery}; current_count_intercept_ms={S03EssentialWorkForecast.InterceptMs}; event_log={snapBudgetTask.EventLogFileName}"));
        }
        if (UsesTaskValidation) WriteTaskValidationHeader();
        csv.WriteLine();
        string orderSelection = UsesTaskValidation ? "session_sequence" : collectionSeed.HasValue ? "automatic" : "manual";
        summary.AppendLine(FormattableString.Invariant(
            $"order_index={snapOrder}; selected_order={snapOrder + 1}; order_selection={orderSelection}; essential_low={S03SnapBudgetProtocol.QuietEssential}; essential_high={S03SnapBudgetProtocol.BusyEssential}; optional_request={S03SnapBudgetProtocol.OptionalDemand}; fixed_low={S03SnapBudgetProtocol.FixedLow}; fixed_high={S03SnapBudgetProtocol.FixedHigh}; candidate_checks_per_scan={S03SnapBudgetProtocol.CandidatesPerScan}; adaptive_work_target_ms={S03SnapBudgetProtocol.WorkTargetMs}; adaptive_levels={S03SnapBudgetProtocol.FixedHigh}/{S03SnapBudgetProtocol.HalfScanBudget}/{S03SnapBudgetProtocol.FixedLow}"));
        if (UsesSnapPractice)
        {
            yield return WarmUpSnapComparison();
            snapBudgetTask.BeginSnapComparisonRecording();
        }
        if (spikeSchedule != null || (taskDemand != null && collectionSeed.HasValue))
        {
            yield return RecordSnapCondition(1, S03SnapBudgetProtocol.Condition.High, spikeSchedule, taskDemand);
            snapBudgetTask.ClearSnapPreview();
            yield break;
        }
        for (int block = 0; block < S03SnapBudgetProtocol.ConditionCount; block++)
        {
            var condition = taskDemand != null ? S03SnapBudgetProtocol.TaskConditionAt(snapOrder, block)
                : UsesSnapGbdtSelfTest ? S03SnapBudgetProtocol.GbdtConditionAt(snapOrder, block) : runSnapBudgetComparison
                ? S03SnapBudgetProtocol.ComparisonConditionAt(snapOrder, block)
                : S03SnapBudgetProtocol.ConditionAt(snapOrder, block, runSnapForecastPilot);
            yield return RecordSnapCondition(block + 1, condition, null, taskDemand);
        }
        snapBudgetTask.ClearSnapPreview();
    }

    private IEnumerator WarmUpSnapComparison()
    {
        var scanner = new SnapScanner(snapBudgetTask, surfaces);
        double end = Time.realtimeSinceStartupAsDouble + ActiveWarmupSeconds;
        while (Time.realtimeSinceStartupAsDouble < end)
        {
            RunQueries(S03SnapBudgetProtocol.QuietEssential);
            ScanResult scan = scanner.Advance(S03SnapBudgetProtocol.FixedHigh, out _, out _, out _);
            ShowCurrentSnap(scan, snapBudgetTask.CaptureSnapInput());
            yield return null;
        }
    }

    private bool ShowCurrentSnap(ScanResult scan, S03TableTransferTask.SnapInput current) =>
        scan.Valid && scan.Input.BlockIndex == current.BlockIndex && scan.Input.GrabSequence == current.GrabSequence &&
        snapBudgetTask.ShowSnapPreview(scan.Input, scan.Position, scan.SampleTime, scan.SampleFrame);

    private IEnumerator RecordSnapCondition(int block, S03SnapBudgetProtocol.Condition condition, S03SnapSpikeSchedule spikeSchedule = null, S03TaskDrivenDemand taskDemand = null)
    {
        string label = S03SnapBudgetProtocol.Label(condition);
        if (UsesTaskValidation)
        {
            snapBudgetTask.BeginValidationCondition(block, label);
            taskDemand = new S03TaskDrivenDemand(snapBudgetTask, Camera.main);
        }
        bool gbdtActive = condition == S03SnapBudgetProtocol.Condition.GbdtActive;
        bool gbdtCountShadow = condition == S03SnapBudgetProtocol.Condition.GbdtCountShadow;
        bool gbdtFixedShadow = condition == S03SnapBudgetProtocol.Condition.GbdtFixedShadow;
        var protocol = new S03SnapBudgetProtocol(taskDemand != null ? condition : gbdtFixedShadow ? S03SnapBudgetProtocol.Condition.High :
            gbdtActive || gbdtCountShadow ? S03SnapBudgetProtocol.Condition.CurrentCount : condition, ValidationReserve(condition));
        var gbdt = gbdtActive || gbdtCountShadow || gbdtFixedShadow ? new S03SnapGbdtModel.Forecaster(snapGbdtModel) : null;
        bool taskComparison = taskDemand != null && !UsesSnapGbdtCollection;
        var taskGbdt = taskComparison ? new S03TaskGbdtModel.Forecaster(taskGbdtModel) : null;
        bool taskRule = condition == S03SnapBudgetProtocol.Condition.TaskRule;
        bool taskGbdtActive = condition == S03SnapBudgetProtocol.Condition.TaskGbdt;
        var scanner = new SnapScanner(snapBudgetTask, surfaces);
        var previewAges = new List<double>();
        var decisionTimes = new List<double>();
        snapBudgetTask.ClearSnapPreview();
        intervalSamples.Clear();
        int slowFrames = 0;
        int over18 = 0;
        int eligibleFrames = 0;
        int refreshedFrames = 0;
        long totalOptional = 0;
        int discardedPartialChecks = 0;
        double totalInterval = 0;
        bool logDecisions = runSnapForecastPilot || runSnapBudgetComparison || UsesSnapGbdtSelfTest || (taskDemand != null && !UsesSnapGbdtCollection);
        var validationAudit = UsesTaskValidation ? new TaskValidationAudit() : null;
        double gbdtCutUntil = 0;
        double started = Time.realtimeSinceStartupAsDouble;

        while (true)
        {
            double batchStart = Time.realtimeSinceStartupAsDouble;
            double elapsed = batchStart - started;
            int pending = 0;
            int phase;
            string phaseName;
            int essential;
            S03TaskDrivenDemand.Sample taskSample = default;
            bool active;
            if (taskDemand != null)
            {
                active = taskDemand.TryGetDemand(elapsed, batchStart, out taskSample);
                phase = taskSample.Phase;
                phaseName = taskSample.PhaseName;
                essential = taskSample.Essential;
            }
            else
            {
                active = spikeSchedule == null
                    ? S03SnapBudgetProtocol.TryGetDemand(elapsed, out phase, out phaseName, out essential)
                    : spikeSchedule.TryGetDemand(elapsed, out phase, out phaseName, out essential, out pending);
            }
            if (UsesTaskValidation && elapsed >= ActiveTaskConditionSeconds) active = false;
            if (!active) break;
            int frame = Time.frameCount;
            long decisionStart = logDecisions ? Stopwatch.GetTimestamp() : 0;
            // Task-driven anticipation: the GBDT runs every frame in every condition (logged as a shadow) and is
            // applied only in task_gbdt; the rule is applied only in task_rule. Both feed the same 0.25 s update.
            double taskPred = double.NaN;
            double taskInferenceMs = double.NaN;
            bool ruleFlag = false;
            double anticipation = double.NaN;
            if (taskGbdt != null)
            {
                long inferenceStart = Stopwatch.GetTimestamp();
                taskPred = taskGbdt.Step(taskSample);
                taskInferenceMs = (Stopwatch.GetTimestamp() - inferenceStart) * TickToMs;
                ruleFlag = taskSample.Held && taskSample.BlockTargetDist < ActiveTaskRuleRadius;
                if (taskGbdtActive) anticipation = taskPred - taskGbdt.OffsetMs;
                else if (taskRule && ruleFlag)
                    anticipation = S03EssentialWorkForecast.Estimate(S03TaskDrivenDemand.BaseEssential + S03TaskDrivenDemand.SupportEssential);
            }
            int baselineOptional = protocol.GetBudget(batchStart, essential, anticipation);
            validationAudit?.Decision(protocol, baselineOptional, essential, taskPred, ruleFlag, batchStart, frame);
            int optional = baselineOptional;
            double h1 = double.NaN;
            double h5 = double.NaN;
            double inferenceMs = double.NaN;
            int suggestedOptional = 0;
            if (gbdt != null)
            {
                long inferenceStart = Stopwatch.GetTimestamp();
                if (gbdt.TryPredict(essential, out h1, out h5))
                {
                    inferenceMs = (Stopwatch.GetTimestamp() - inferenceStart) * TickToMs;
                    suggestedOptional = h5 > S03SnapBudgetProtocol.WorkTargetMs
                        ? S03SnapBudgetProtocol.HalfScanBudget : S03SnapBudgetProtocol.FixedHigh;
                    if (gbdtActive && suggestedOptional < baselineOptional)
                        gbdtCutUntil = batchStart + .10;
                }
                if (gbdtActive && batchStart < gbdtCutUntil)
                    optional = Math.Min(optional, S03SnapBudgetProtocol.HalfScanBudget);
            }
            double decisionMs = logDecisions ? (Stopwatch.GetTimestamp() - decisionStart) * TickToMs : 0;
            if (logDecisions && protocol.BudgetUpdated) decisionTimes.Add(decisionMs);
            long workStart = Stopwatch.GetTimestamp();
            RunQueries(essential);
            double essentialMs = (Stopwatch.GetTimestamp() - workStart) * TickToMs;
            workStart = Stopwatch.GetTimestamp();
            ScanResult scan = scanner.Advance(optional, out int scansCompleted, out int validSupportChecks, out int discarded);
            discardedPartialChecks += discarded;
            double snapMs = (Stopwatch.GetTimestamp() - workStart) * TickToMs;

            var current = snapBudgetTask.CaptureSnapInput();
            bool refreshed = ShowCurrentSnap(scan, current);
            double previewAge = snapBudgetTask.SnapPreviewAge(Time.realtimeSinceStartupAsDouble, current);
            double anchorError = double.NaN;
            bool practiceGrab = false;
            if (MeasuresSnapGrabAnchor)
                anchorError = snapBudgetTask.SnapGrabAnchorErrorMm(current, out practiceGrab);
            if (current.Eligible) eligibleFrames++;
            if (refreshed) refreshedFrames++;
            if (!double.IsNaN(previewAge)) previewAges.Add(previewAge);
            // The next interval includes both batches and the preview update.
            yield return null;
            double interval = Time.unscaledDeltaTime * 1000d;
            protocol.ObserveWork(essentialMs, snapMs, optional);
            gbdt?.Observe(essentialMs, snapMs, interval, essential, optional);
            totalOptional += optional;
            totalInterval += interval;
            intervalSamples.Add(interval);
            if (interval > SlowFrameMs) slowFrames++;
            if (interval > 18d) over18++;

            csvLine.Clear();
            csvLine.Append(snapOrder).Append(',').Append(block).Append(',').Append(label).Append(',');
            csvLine.Append(phase + 1).Append(',').Append(phaseName).Append(',').Append(Format(elapsed)).Append(',');
            csvLine.Append(essential).Append(',').Append(S03SnapBudgetProtocol.OptionalDemand).Append(',').Append(optional).Append(',');
            csvLine.Append(Format(essentialMs)).Append(',').Append(Format(snapMs)).Append(',').Append(Format(interval)).Append(',');
            csvLine.Append(validSupportChecks).Append(',').Append(scansCompleted).Append(',').Append(current.Label).Append(',').Append(current.GrabSequence).Append(',');
            csvLine.Append(current.Eligible ? 1 : 0).Append(',').Append(refreshed ? 1 : 0).Append(',').Append(Format(previewAge)).Append(',');
            csvLine.Append(batchStart.ToString("F6", Invariant)).Append(',').Append(frame).Append(',').Append(discarded);
            if (taskDemand != null)
            {
                csvLine.Append(',').Append(Format(anchorError)).Append(',').Append(practiceGrab ? 1 : 0).Append(',');
                csvLine.Append(Format(taskSample.HeadLinSpeed)).Append(',').Append(Format(taskSample.HeadAngSpeedDps)).Append(',');
                csvLine.Append(Format(taskSample.HandSpeed)).Append(',').Append(Format(taskSample.HandTargetDist)).Append(',');
                csvLine.Append(Format(taskSample.BlockSpeed)).Append(',').Append(Format(taskSample.BlockTargetDist)).Append(',');
                csvLine.Append(Format(taskSample.ClosingSpeed)).Append(',').Append(taskSample.Held ? 1 : 0).Append(',');
                csvLine.Append(Format(taskSample.SinceGrab)).Append(',').Append(taskSample.LoadSupport).Append(',');
                csvLine.Append(taskSample.LoadGrab).Append(',').Append(taskSample.LoadHead).Append(',').Append(taskSample.LoadWalk);
            }
            else if (spikeSchedule != null)
                csvLine.Append(',').Append(pending).Append(',').Append(Format(anchorError)).Append(',').Append(practiceGrab ? 1 : 0);
            else if (UsesSnapGbdtSelfTest)
                csvLine.Append(',').Append(Format(anchorError)).Append(',').Append(practiceGrab ? 1 : 0);
            if (logDecisions)
                csvLine.Append(',').Append(protocol.BudgetUpdated ? 1 : 0).Append(',').Append(Format(decisionMs));
            if (taskComparison)
            {
                double plain = S03EssentialWorkForecast.Estimate(essential);
                bool applied = protocol.BudgetUpdated && !double.IsNaN(anticipation) && anticipation > plain;
                csvLine.Append(',').Append(Format(taskPred)).Append(',').Append(Format(taskInferenceMs)).Append(',');
                csvLine.Append(ruleFlag ? 1 : 0).Append(',').Append(protocol.BudgetUpdated ? Format(protocol.DecisionEstimateMs) : "").Append(',');
                csvLine.Append(applied ? 1 : 0);
            }
            if (UsesSnapGbdtSelfTest)
            {
                csvLine.Append(',').Append(baselineOptional).Append(',').Append(Format(h1)).Append(',').Append(Format(h5));
                csvLine.Append(',').Append(Format(inferenceMs)).Append(',');
                if (suggestedOptional > 0) csvLine.Append(suggestedOptional);
                csvLine.Append(',').Append(optional < baselineOptional ? 1 : 0);
            }
            if (runSnapForecastPilot)
            {
                if (protocol.BudgetUpdated && protocol.ForecastBudget > 0)
                    csvLine.Append(',').Append(Format(protocol.ForecastEssentialMs)).Append(',').Append(protocol.ForecastBudget);
                else
                    csvLine.Append(",,");
            }
            if (UsesTaskValidation)
                AppendTaskValidationRow(validationAudit, protocol, taskGbdt, optional, essential, taskSample, current, batchStart, frame, interval, essentialMs + snapMs, previewAge);
            csv.WriteLine(csvLine.ToString());
        }

        if (UsesTaskValidation) snapBudgetTask.EndValidationCondition();
        csv.Flush();
        intervalSamples.Sort();
        previewAges.Sort();
        int count = intervalSamples.Count;
        double averageFps = totalInterval > 0 ? 1000d * count / totalInterval : double.NaN;
        double averageOptional = count > 0 ? (double)totalOptional / count : double.NaN;
        summary.AppendLine($"block={block}; condition={label}; frames={count}; average_fps={Format(averageFps)}; " +
                           $"median_frame_interval_ms={Format(Percentile(intervalSamples, .5))}; p99_frame_interval_ms={Format(Percentile(intervalSamples, .99))}; " +
                           $"frames_over_25_ms={slowFrames}; mean_optional_queries={Format(averageOptional)}; snap_eligible_frames={eligibleFrames}; " +
                           $"preview_visible_frames={previewAges.Count}; preview_refreshes={refreshedFrames}; discarded_partial_checks={discardedPartialChecks}; " +
                           $"median_preview_age_ms={Format(Percentile(previewAges, .5))}; p95_preview_age_ms={Format(Percentile(previewAges, .95))}");
        if (logDecisions)
        {
            decisionTimes.Sort();
            summary.AppendLine($"block={block}; frames_over_18_ms={over18}; budget_updates={decisionTimes.Count}; " +
                               $"median_update_decision_ms={Format(Percentile(decisionTimes, .5))}; p95_update_decision_ms={Format(Percentile(decisionTimes, .95))}");
        }
    }

    private readonly struct ScanResult
    {
        internal readonly bool Valid;
        internal readonly S03TableTransferTask.SnapInput Input;
        internal readonly Vector3 Position;
        internal readonly double SampleTime;
        internal readonly int SampleFrame;

        internal ScanResult(S03TableTransferTask.SnapInput input, Vector3 position, double sampleTime, int sampleFrame)
        {
            Valid = true;
            Input = input;
            Position = position;
            SampleTime = sampleTime;
            SampleFrame = sampleFrame;
        }
    }

    private sealed class SnapScanner
    {
        private readonly S03TableTransferTask task;
        private readonly Collider[] roomSurfaces;
        private readonly Collider table;
        private readonly Vector3[] offsets = new Vector3[S03SnapBudgetProtocol.CandidatesPerScan];
        private readonly Vector3 rayStartOffset = Vector3.up * .12f;
        private S03TableTransferTask.SnapInput input;
        private int next;
        private float bestScore;
        private Vector3 bestCandidate;
        private double sampleTime;
        private int sampleFrame;

        internal SnapScanner(S03TableTransferTask task, Collider[] roomSurfaces)
        {
            this.task = task;
            this.roomSurfaces = roomSurfaces;
            table = task.SnapTable;
            int side = S03SnapBudgetProtocol.ScanSide;
            float halfSpan = S03TableTransferTask.SnapHalfSpan;
            Vector3 right = task.SnapRight;
            Vector3 forward = task.SnapForward;
            for (int z = 0; z < side; z++)
            {
                float depth = Mathf.Lerp(-halfSpan, halfSpan, (float)z / (side - 1));
                for (int x = 0; x < side; x++)
                {
                    float horizontal = Mathf.Lerp(-halfSpan, halfSpan, (float)x / (side - 1));
                    offsets[z * side + x] = right * horizontal + forward * depth;
                }
            }
        }

        internal ScanResult Advance(int count, out int completed, out int validSupportChecks, out int discarded)
        {
            discarded = 0;
            if (count == offsets.Length)
            {
                // A one-scan budget can publish a pose sampled on this frame.
                discarded = next;
                next = 0;
            }
            ScanResult latest = default;
            completed = 0;
            validSupportChecks = 0;
            for (int i = 0; i < count; i++)
            {
                if (next == 0)
                {
                    input = task.CaptureSnapInput();
                    sampleTime = Time.realtimeSinceStartupAsDouble;
                    sampleFrame = Time.frameCount;
                    bestScore = float.PositiveInfinity;
                }
                Vector3 candidate = input.Target + offsets[next++];
                if (HasTableSupport(candidate))
                {
                    validSupportChecks++;
                    float dx = candidate.x - input.Position.x;
                    float dz = candidate.z - input.Position.z;
                    float score = dx * dx + dz * dz;
                    if (score < bestScore)
                    {
                        bestScore = score;
                        bestCandidate = candidate;
                    }
                }
                if (next == offsets.Length)
                {
                    completed++;
                    latest = float.IsPositiveInfinity(bestScore) ? default : new ScanResult(input, bestCandidate, sampleTime, sampleFrame);
                    next = 0;
                }
            }
            return latest;
        }

        private bool HasTableSupport(Vector3 candidate)
        {
            var ray = new Ray(candidate + rayStartOffset, Vector3.down);
            float nearest = .30f;
            Collider support = null;
            float upwardNormal = 0;
            foreach (Collider surface in roomSurfaces)
            {
                if (!surface.Raycast(ray, out RaycastHit hit, nearest)) continue;
                nearest = hit.distance;
                support = surface;
                upwardNormal = hit.normal.y;
            }
            return support == table && upwardNormal >= .8f;
        }
    }
}
