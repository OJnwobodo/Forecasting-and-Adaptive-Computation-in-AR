using System.Collections;
using UnityEngine;

public class ExperimentSessionController : MonoBehaviour
{
    [Header("References")]
    public LatencyDatasetLoggerV2 logger;
    public LatencyClosedLoopControllerV2 controller;
    public ScenarioRunner scenario;
    public SyntheticWorkloadScheduler workloadScheduler;

    [Header("Session")]
    public bool startOnPlay = false;
    public ExperimentTrial[] trials;

    private Coroutine sessionRoutine;

    public void StartSession()
    {
        if (sessionRoutine != null)
            StopCoroutine(sessionRoutine);

        sessionRoutine = StartCoroutine(RunSession());
    }

    private void Start()
    {
        if (startOnPlay)
            StartSession();
    }

    private IEnumerator RunSession()
    {
        if (logger == null)
        {
            Debug.LogError("ExperimentSessionController: Logger is not assigned.");
            yield break;
        }

        if (controller == null)
        {
            Debug.LogError("ExperimentSessionController: Controller is not assigned.");
            yield break;
        }

        if (trials == null || trials.Length == 0)
        {
            Debug.LogError("ExperimentSessionController: No trials configured.");
            yield break;
        }

        for (int i = 0; i < trials.Length; i++)
        {
            ExperimentTrial trial = trials[i];

            ApplyTrialMetadata(trial, i);
            ApplyCondition(trial.condition);

            Debug.Log($"Starting trial {trial.trialId}: {trial.condition}, seed={trial.workloadSeed}");

            // Keep workload clean during warm-up
            if (workloadScheduler != null)
                workloadScheduler.ResetComplexity();

            // Warm-up period: no logging
            yield return new WaitForSeconds(trial.warmupSeconds);

            // Start repeatable workload profile exactly when logging starts
            if (workloadScheduler != null)
                workloadScheduler.StartProfile();

            logger.StartLogging();

            // Recorded trial period
            yield return new WaitForSeconds(trial.trialSeconds);

            logger.StopLogging();

            // Reset workload after trial
            if (workloadScheduler != null)
                workloadScheduler.StopProfile();

            Debug.Log($"Finished trial {trial.trialId}: {trial.condition}");

            // Rest period between trials
            yield return new WaitForSeconds(trial.restSeconds);
        }

        sessionRoutine = null;
        Debug.Log("Experiment session complete.");
    }

    private void ApplyTrialMetadata(ExperimentTrial trial, int orderIndex)
    {
        logger.studyId = trial.studyId;
        logger.deviceId = trial.deviceId;
        logger.sceneId = trial.sceneId;
        logger.participantOrRunId = trial.participantOrRunId;
        logger.trialId = trial.trialId;
        logger.trialOrderIndex = orderIndex;
        logger.condition = trial.condition.ToString();
        logger.workloadSeed = trial.workloadSeed;
        logger.workloadProfile = trial.workloadProfile;

        logger.filePrefix =
            $"{trial.studyId}_{trial.sceneId}_{trial.participantOrRunId}_trial{trial.trialId}_{trial.condition}";
    }

    private void ApplyCondition(ExperimentCondition condition)
    {
        switch (condition)
        {
            case ExperimentCondition.NativeBaseline:
                controller.mode = ExperimentMode.Baseline;
                controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.TcnPrediction;
                controller.adaptationEnabled = false;
                break;

            case ExperimentCondition.TcnPredictionOnly:
                controller.mode = ExperimentMode.PredictionOnly;
                controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.TcnPrediction;
                controller.adaptationEnabled = false;
                break;

            case ExperimentCondition.ReactiveFrameTime:
                controller.mode = ExperimentMode.ClosedLoop;
                controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.ReactiveFrameTime;
                controller.adaptationEnabled = true;
                break;

            case ExperimentCondition.TcnClosedLoop:
                controller.mode = ExperimentMode.ClosedLoop;
                controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.TcnPrediction;
                controller.adaptationEnabled = true;
                break;

            // Placeholders for later implementation.
            case ExperimentCondition.PersistenceClosedLoop:
                controller.mode = ExperimentMode.ClosedLoop;
                controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.ReactiveFrameTime;
                controller.adaptationEnabled = true;
                Debug.LogWarning("PersistenceClosedLoop is not fully implemented yet; currently mapped to ReactiveFrameTime.");
                break;

            case ExperimentCondition.GbdtClosedLoop:
                controller.mode = ExperimentMode.ClosedLoop;
                controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.TcnPrediction;
                controller.adaptationEnabled = true;
                Debug.LogWarning("GbdtClosedLoop is not fully implemented yet; currently mapped to TcnPrediction.");
                break;
        }
    }
}