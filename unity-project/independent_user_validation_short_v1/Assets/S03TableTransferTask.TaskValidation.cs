using System;
using System.IO;
using UnityEngine;

public sealed partial class S03TableTransferTask
{
    private int validationRun;
    private int validationBlock;
    private string validationCondition = "practice";
    private bool validationWaiting;
    private int validationPreviewSampleFrame = -1;
    private GameObject validationContinue;
    internal string ValidationSessionId { get; private set; }
    internal int ValidationRun => validationRun;
    internal bool ValidationWaiting => validationWaiting;
    internal int ValidationPreviewFrame => validationPreviewSampleFrame;
    private string validationSessionPath;

    private void ValidationSessionEntry(string text)
    {
        if (!string.IsNullOrEmpty(validationSessionPath))
            File.AppendAllText(validationSessionPath, FormattableString.Invariant($"realtime_s={Time.realtimeSinceStartupAsDouble:F6}; {text}\n"));
    }

    private void BeginValidationSession(Material buttonMaterial)
    {
        ValidationSessionId = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", Invariant);
        string device = Application.isEditor ? "Editor_PC" : Application.platform.ToString();
        validationSessionPath = Path.Combine(Application.persistentDataPath,
            $"S03_TaskDrivenValidation_{device}_{ValidationSessionId}_session.txt");
        ValidationSessionEntry($"protocol={S03TaskValidationSettings.Protocol}; session_id={ValidationSessionId}; expected_runs=4; model_sha256={S03TaskValidationSettings.ModelSha256}; status=started");
        Vector3 position = TablePoint(0f, .32f) + Vector3.up * .08f;
        validationContinue = CreatePart("Continue validation", position, new Vector3(.24f, .065f, .022f), buttonMaterial);
        validationContinue.AddComponent<S03SnapOrderButton>().Configure(this, 0);
        TextMesh label = CreateLabel("Continue validation label", position - roomRoot.forward * .014f, .008f);
        label.text = "CONTINUE";
        label.transform.SetParent(validationContinue.transform, true);
        validationContinue.SetActive(false);
        PrepareValidationRun(1);
        SetStatus("Four runs. Pinch a block to start.");
    }

    private void ResetValidationBlocks(bool show)
    {
        ClearSnapPreview();
        foreach (TransferBlock block in blocks)
        {
            if (block.Held) WriteEvent("grab_cancelled_boundary", Array.IndexOf(blocks, block), "", block.Object.transform.position);
            // Clear Held before ending manipulation so a boundary cancellation cannot become a placement/miss.
            block.Held = false;
            block.GrabPointer = null;
            block.Manipulator.ForceEndManipulation();
            block.Object.transform.SetPositionAndRotation(block.StartPosition, roomRoot.rotation);
            block.ResetAt = double.PositiveInfinity;
            block.RelocateOnReset = false;
            block.PracticeGrab = false;
            block.GrabCollider.enabled = true;
            block.Object.SetActive(show);
        }
        Physics.SyncTransforms();
    }

    internal void PrepareValidationRun(int run)
    {
        validationRun = run;
        SelectedSnapOrder = run - 1;
        validationBlock = 0;
        validationCondition = "practice";
        placements = misses = 0;
        snapComparisonRecording = false;
        validationWaiting = false;
        ResetValidationBlocks(true);
        OpenEventLog($"{ValidationSessionId}_run{run:D2}");
        WriteEvent("ready", -1, "", Vector3.zero);
        events.Flush();
        ValidationSessionEntry($"run={run}; order_index={SelectedSnapOrder}; event_log={EventLogFileName}; status=run_ready");
        SetStatus("Practice. Match blocks to letters.");
    }

    internal void PauseValidationSession(int nextRun)
    {
        ResetValidationBlocks(false);
        validationWaiting = true;
        validationContinue.SetActive(true);
        SetStatus($"Run {nextRun - 1} saved. Rest.\nPinch CONTINUE for run {nextRun}.");
        ValidationSessionEntry($"next_run={nextRun}; status=break_started");
    }

    private bool TryContinueValidation()
    {
        if (!validationWaiting || finished) return false;
        validationWaiting = false;
        validationContinue.SetActive(false);
        ValidationSessionEntry("status=break_ended");
        return true;
    }

    internal void BeginValidationCondition(int block, string condition)
    {
        ResetValidationBlocks(true);
        validationBlock = block;
        validationCondition = condition;
        snapComparisonRecording = true;
        WriteEvent("condition_start", -1, "", Vector3.zero);
        events.Flush();
        SetStatus("Recording. Match blocks to letters.");
    }

    internal void EndValidationCondition()
    {
        ResetValidationBlocks(true);
        WriteEvent("condition_end", -1, "", Vector3.zero);
        events.Flush();
    }

    internal void FinishValidationRun()
    {
        ResetValidationBlocks(false);
        WriteEvent("complete", -1, "", Vector3.zero);
        CloseEventLog();
    }

    internal void RecordValidationFile(string csvName, string summaryName) =>
        ValidationSessionEntry($"run={validationRun}; order_index={SelectedSnapOrder}; frame_log={csvName}; summary={summaryName}; event_log={EventLogFileName}; status=run_complete");

    internal void CompleteValidationSession()
    {
        ResetValidationBlocks(false);
        ValidationSessionEntry("completed_runs=4; status=complete");
        SetStatus("All four runs saved.\nYou can close the app.");
    }

    internal void AbortValidationSession(string reason)
    {
        ResetValidationBlocks(false);
        ValidationSessionEntry($"status=aborted; reason={reason}");
        SetStatus("Validation stopped.\nCheck the Unity log.");
        finished = true;
    }

    private void OnApplicationFocus(bool focused)
    {
        if (placementBench == null || !placementBench.UsesTaskValidation) return;
        WriteEvent(focused ? "application_focus_gained" : "application_focus_lost", -1, "", Vector3.zero);
        events?.Flush();
    }
}
