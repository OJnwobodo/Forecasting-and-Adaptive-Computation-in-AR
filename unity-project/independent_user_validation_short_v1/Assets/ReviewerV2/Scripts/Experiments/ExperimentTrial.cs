using System;
using UnityEngine;

[Serializable]
public class ExperimentTrial
{
    [Header("Trial identity")]
    public string studyId = "HL2_FrameTime_V2";
    public string deviceId = "Editor_PC";
    public string sceneId = "S01_SyntheticBenchmark_v2";
    public string participantOrRunId = "pilot";
    public int trialId = 0;
    public int trialOrderIndex = 0;

    [Header("Condition")]
    public ExperimentCondition condition = ExperimentCondition.TcnClosedLoop;

    [Header("Workload")]
    public int workloadSeed = 0;
    public string workloadProfile = "manual";

    [Header("Timing")]
    public float warmupSeconds = 5f;
    public float trialSeconds = 30f;
    public float restSeconds = 5f;
}