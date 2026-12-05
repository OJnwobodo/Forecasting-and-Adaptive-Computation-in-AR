using System;
using System.IO;
using System.Text;
using UnityEngine;

//public enum ExperimentMode
//{
  //  Baseline,        // no prediction, no adaptation
   // PredictionOnly,  // prediction + log, no adaptation
    //ClosedLoop       // prediction + adaptation + log
//}


public class LatencyClosedLoop : MonoBehaviour
{
    [Header("References (use the SAME objects as data collection)")]
    public LatencyDatasetLogger telemetry;
    public TCNPredictor predictor;
    public ScenarioRunner scenario;
    public HoloSpawner spawner;

    [Header("Experiment Mode")]
    public ExperimentMode mode = ExperimentMode.ClosedLoop;

    [Header("Control thresholds (ms)")]
    public float highMs = 18.0f;
    public float lowMs = 16.0f;

    [Header("Adaptation limits")]
    public int minQuality = 0;
    public int maxQuality = 3;

    [Header("Loop-closure handling")]
    public bool freezeOnLoopClosure = true;
    public float loopClosureHoldSeconds = 0.75f;
    private double lcHoldUntil = 0.0;

    [Header("Logging")]
    public bool enableLogging = true;

    private StreamWriter writer;
    private StringBuilder sb = new StringBuilder(512);
    private string filePath;

    public string CurrentFilePath => filePath;

    void Start()
    {
        if (telemetry == null) telemetry = FindObjectOfType<LatencyDatasetLogger>();
        if (scenario == null) scenario = FindObjectOfType<ScenarioRunner>();
        if (spawner == null) spawner = FindObjectOfType<HoloSpawner>();

        if (!enableLogging) return;

        filePath = Path.Combine(Application.persistentDataPath,
            $"closed_loop_{DateTime.Now:yyyyMMdd_HHmmss}.csv");

        writer = new StreamWriter(filePath, false, Encoding.UTF8);

        writer.WriteLine(
            "t_unity,frame_idx," +
            "cpu_frame_ms,smoothed_fps," +
            "scenario_mode,target_count,quality_level," +
            "active_objects,active_renderers,active_particles," +
            "head_lin_speed,head_ang_speed_deg," +
            "pred_ms,measured_latency_ms,pred_error_ms," +
            "loop_closure,lc_trans_jump,lc_rot_jump_deg,in_lc_hold," +
            "action"
        );

        writer.Flush();
        Debug.Log("Closed-loop logging: " + filePath);
    }

    void OnDestroy()
    {
        writer?.Flush();
        writer?.Close();
        writer = null;
    }

    void Update()
    {
        if (telemetry == null) return;

        // Use ONE consistent timebase
        double t = Time.unscaledTimeAsDouble;
        int frame = Time.frameCount;

        // --- 1) Read live features (same as training features) ---
        float cpuFrameMs = telemetry.CpuFrameMs;
        float smoothedFps = telemetry.SmoothedFps;
        float headLinSpeed = telemetry.HeadLinSpeed;
        float headAngSpeedDeg = telemetry.HeadAngSpeedDeg;
        int targetCount = telemetry.TargetCount;

        int ao = spawner != null ? spawner.ActiveCount : -1;
        int ar = spawner != null ? spawner.CountActiveRenderers() : -1;
        int ap = spawner != null ? spawner.CountActiveParticles() : -1;

        // --- 2) Measured latency proxy + loop closure from telemetry ---
        float measuredMs = telemetry.MeasuredLatencyMs; 
        int loopClosure = telemetry.LoopClosureFlag;
        float lcTrans = telemetry.LoopClosureTransJump;
        float lcRot = telemetry.LoopClosureRotJumpDeg;

        // --- 3) Prediction ---
        float predMs = -1f;
        if (mode == ExperimentMode.PredictionOnly || mode == ExperimentMode.ClosedLoop)
        {
            if (predictor == null) return;

            predictor.PushFrameFeatures(targetCount, smoothedFps, headLinSpeed, headAngSpeedDeg, cpuFrameMs);
            predMs = predictor.PredictedLatencyMs;
        }

        float predErr = (predMs >= 0f && measuredMs >= 0f) ? (measuredMs - predMs) : -1f;

        // --- 4) Loop-closure hold window  ---
        if (freezeOnLoopClosure && loopClosure == 1)
            lcHoldUntil = t + loopClosureHoldSeconds;

        bool inLcHold = freezeOnLoopClosure && (t < lcHoldUntil);

        // --- 5) Adaptation ---
        string action = "none";
        if (mode == ExperimentMode.ClosedLoop && predictor != null && predictor.Ready)
        {
            if (!inLcHold && scenario != null)
            {
                int q = scenario.QualityLevel;

                if (predMs > highMs && q > minQuality)
                {
                    scenario.SetQuality(q - 1);
                    action = "quality_down";
                }
                else if (predMs < lowMs && q < maxQuality)
                {
                    scenario.SetQuality(q + 1);
                    action = "quality_up";
                }
            }
            else if (inLcHold)
            {
                action = "hold_lc";
            }
        }

        // Refresh quality after adaptation
        int qNow = (scenario != null) ? scenario.QualityLevel : -1;

        // --- 6) Log ---
        if (enableLogging && writer != null)
        {
            sb.Clear();
            sb.Append(t.ToString("F6")).Append(',');
            sb.Append(frame).Append(',');

            sb.Append(cpuFrameMs.ToString("F3")).Append(',');
            sb.Append(smoothedFps.ToString("F2")).Append(',');

            sb.Append(scenario != null ? scenario.mode.ToString() : "NA").Append(',');
            sb.Append(targetCount).Append(',');
            sb.Append(qNow).Append(',');

            sb.Append(ao).Append(',');
            sb.Append(ar).Append(',');
            sb.Append(ap).Append(',');

            sb.Append(headLinSpeed.ToString("F3")).Append(',');
            sb.Append(headAngSpeedDeg.ToString("F2")).Append(',');

            sb.Append(predMs.ToString("F3")).Append(',');
            sb.Append(measuredMs.ToString("F3")).Append(',');
            sb.Append(predErr.ToString("F3")).Append(',');

            sb.Append(loopClosure).Append(',');
            sb.Append(lcTrans.ToString("F4")).Append(',');
            sb.Append(lcRot.ToString("F3")).Append(',');
            sb.Append(inLcHold ? 1 : 0).Append(',');

            sb.Append(action);

            writer.WriteLine(sb.ToString());
            if (frame % 60 == 0) writer.Flush();
        }
    }
}
