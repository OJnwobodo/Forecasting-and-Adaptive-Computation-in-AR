using System;
using System.IO;
using UnityEngine;
using TMPro;

public class S03RegistrationTaskController : MonoBehaviour
{
    public enum ResponseInputMode
    {
        ButtonOnly,
        HandRayOrVoice,
        VoiceOnly,
        KeyboardOnly,
        All
    }

    public enum S03Condition
    {
        NativeBaseline,
        ReactiveFrameTime,
        GbdtClosedLoop,
        StaticReducedQuality
    }

    [Header("Study Metadata")]
    public string studyId = "HL2_FrameTime_V2";
    public string sceneId = "S03_ARRegistrationTask_v1";
    public string participantId = "P00_selftest_002";

    [Header("Participant Selector")]
    public bool useParticipantSelector = true;
    public string selfTestParticipantId = "P00_selftest_002";
    public int selectedParticipantNumber = 0;
    public int maxParticipantNumber = 30;

    [Header("Full Closed-Loop Blocks")]
    public bool runFullConditionSequence = true;
    public S03Condition[] defaultConditionOrder = new S03Condition[]
    {
        S03Condition.NativeBaseline,
        S03Condition.ReactiveFrameTime,
        S03Condition.GbdtClosedLoop,
        S03Condition.StaticReducedQuality
    };

    [Header("Closed-Loop System")]
    public bool autoEnableClosedLoopAndTelemetry = true;
    public GameObject closedLoopSystem;
    public bool configureControllerByReflection = true;

    [Header("Reactive Controller Thresholds")]
    public float reactiveTargetMs = 16.7f;
    public float reactiveEnterHighMs = 2.0f;
    public float reactiveExitLowMs = 0.5f;
    public float reactiveDeadbandMs = 1.0f;

    [Header("GBDT Controller Thresholds")]
    public float gbdtTargetMs = 1.6f;
    public float gbdtEnterHighMs = 0.20f;
    public float gbdtExitLowMs = 0.05f;
    public float gbdtDeadbandMs = 0.05f;

    [Header("Counterbalanced Study Design")]
    public bool useLatinSquareOrder = true;
    public bool hideConditionNamesFromParticipant = true;

    [Header("Static Reduced-Quality Control")]
    [Range(0, 5)]
    public int staticReducedQualityLevel = 3;
    public int staticReducedParticleBudget = 500;

    [Header("Input Mode")]
    public ResponseInputMode inputMode = ResponseInputMode.ButtonOnly;

    [Header("Task Objects")]
    public Transform alignmentSphere;
    public Transform alignmentBar;
    public TMP_Text instructionText;

    [Header("Timing")]
    public bool startOnPlay = true;
    public float trialDurationSeconds = 12f;
    public float interTrialSeconds = 1.5f;

    [Header("Practice Trials")]
    public bool enablePracticeTrials = true;
    public int practiceTrialCount = 4;
    private bool practiceActive = false;
    private int practiceTrialIndex = -1;

    [Header("Dynamic Movement Task")]
    public bool enableDynamicMotionTask = true;

    [Tooltip("Time before the ball starts moving so the participant can find it.")]
    public float preMotionHoldSeconds = 2.0f;

    [Tooltip("Longer duration gives a clearer real-world tracking task.")]
    public float motionDurationSeconds = 6.0f;

    [Tooltip("Left edge of the yellow board in local X.")]
    public float boardLeftEdgeX = -0.85f;

    [Tooltip("Right edge of the yellow board in local X.")]
    public float boardRightEdgeX = 0.85f;

    [Tooltip("If true, some trials sweep edge-to-edge and then return before freezing.")]
    public bool enableReturnMovement = true;

    [Tooltip("Every Nth trial uses return movement. 2 means trials 1,3,5... use return.")]
    public int returnEveryNTrials = 2;

    public float sphereY = 0.02f;
    public float objectZ = 2.0f;
    public float lineY = -0.17f;

    [Tooltip("The black reference line will move to these X positions across trials.")]
    public float[] referenceLineXs = new float[]
    {
        -0.36f, -0.12f, 0.12f, 0.36f
    };

    [Header("Final Ball Offsets Relative To Black Line")]
    public float[] xOffsets = new float[]
    {
        0.15f, 0f, -0.15f, 0f,
        0.08f, 0f, -0.08f, 0f,
        0.12f, 0f, -0.12f, 0f
    };

    [Header("Frame Telemetry Logging")]
    public LatencyDatasetLoggerV2 telemetryLogger;
    public bool logTelemetryPerBlock = true;
    public string telemetryFilePrefixRoot = "S03";

    [Header("Post-Block Questionnaire")]
    public bool enablePostBlockQuestionnaire = true;

    private bool questionnaireActive = false;
    private int questionnaireItemIndex = 0;
    private int questionnaireCurrentRating = 3;

    private string questionnaireCsvPath;
    private StreamWriter questionnaireWriter;

    private string[] questionnaireItems = new string[]
    {
    "The visual quality was acceptable.",
    "The scene felt stable.",
    "The task was difficult.",
    "I felt discomfort or fatigue.",
    "I was confident in my answers."
    };

    private int blockIndex = -1;
    private int blockTrialIndex = -1;
    private int globalTrialIndex = 0;

    private float trialStartTime;
    private bool waitingBetweenTrials;
    private bool trialActive;
    private bool selectorActive;
    private bool breakActive;
    private bool sessionStarted;

    private bool preMotionPhaseActive;
    private bool motionPhaseActive;
    private bool responseEnabled;

    private float currentReferenceLineX;
    private float currentFinalOffsetX;
    private float currentBallStartX;
    private float currentBallMidX;
    private float currentBallFinalX;
    private bool currentTrialUsesReturn;
    private string currentMotionPattern = "none";

    private S03Condition[] activeConditionOrder;
    private S03Condition currentCondition;

    private string csvPath;
    private StreamWriter writer;

    void Start()
    {
        if (!startOnPlay)
            return;

        if (autoEnableClosedLoopAndTelemetry)
            AutoEnableCoreSystems();

        AutoFindTaskObjects();

        if (useParticipantSelector)
            ShowParticipantSelector();
        else
            StartFullSession();
    }

    private void AutoEnableCoreSystems()
    {
        GameObject telemetry = FindSceneObjectByName("TelemetrySystem");
        if (telemetry != null)
            telemetry.SetActive(true);

        if (closedLoopSystem == null)
            closedLoopSystem = FindSceneObjectByName("ClosedLoopSystem");

        if (closedLoopSystem != null)
            closedLoopSystem.SetActive(true);

        GameObject gbdtPredictor = FindSceneObjectByName("GbdtPredictorSystem");
        if (gbdtPredictor != null)
            gbdtPredictor.SetActive(true);
    }

    private void AutoFindTaskObjects()
    {
        if (alignmentSphere == null)
        {
            GameObject sphereObject = FindSceneObjectByName("S03_AlignmentSphere");
            if (sphereObject != null)
                alignmentSphere = sphereObject.transform;
        }

        if (alignmentBar == null)
        {
            GameObject barObject = FindSceneObjectByName("S03_AlignmentBar_Center");
            if (barObject != null)
                alignmentBar = barObject.transform;
        }

        if (instructionText == null)
        {
            GameObject textObject = FindSceneObjectByName("S03_TaskInstructionText");
            if (textObject != null)
                instructionText = textObject.GetComponent<TMP_Text>();
        }
    }

    private GameObject FindSceneObjectByName(string objectName)
    {
        GameObject[] allObjects = Resources.FindObjectsOfTypeAll<GameObject>();

        foreach (GameObject obj in allObjects)
        {
            if (obj == null)
                continue;

            if (!obj.scene.IsValid())
                continue;

            if (obj.name == objectName)
                return obj;
        }

        return null;
    }

    private string GetSelectedParticipantId()
    {
        if (selectedParticipantNumber <= 0)
            return selfTestParticipantId;

        return "P" + selectedParticipantNumber.ToString("D2");
    }

    private void ShowParticipantSelector()
    {
        selectorActive = true;
        breakActive = false;
        trialActive = false;
        waitingBetweenTrials = false;
        sessionStarted = false;
        motionPhaseActive = false;
        responseEnabled = false;

        participantId = GetSelectedParticipantId();

        if (alignmentSphere != null)
            alignmentSphere.localPosition = new Vector3(0f, sphereY, objectZ);

        if (alignmentBar != null)
            alignmentBar.localPosition = new Vector3(0f, lineY, objectZ);

        if (instructionText != null)
        {
            instructionText.text =
            "S03 dynamic AR alignment task" +
            "\nSelected ID: " + participantId +
            "\n\nYES = start full experiment" +
            "\nNO = change participant ID";
        }

        Debug.Log("[S03] Participant selector active. Selected ID: " + participantId);
    }

    private void SelectNextParticipant()
    {
        selectedParticipantNumber++;

        if (selectedParticipantNumber > maxParticipantNumber)
            selectedParticipantNumber = 0;

        ShowParticipantSelector();
    }

    private void StartFullSession()
    {
        if (sessionStarted)
            return;

        sessionStarted = true;
        selectorActive = false;
        breakActive = false;
        trialActive = false;
        waitingBetweenTrials = false;
        motionPhaseActive = false;
        responseEnabled = false;

        participantId = GetSelectedParticipantId();

        activeConditionOrder = GetConditionOrderForParticipant();
        string conditionOrderLabel = GetConditionOrderLabel();

        Directory.CreateDirectory(Application.persistentDataPath);

        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        string fileName = studyId + "_" + sceneId + "_" + participantId + "_S03DynamicBlocks_" + timestamp + ".csv";
        csvPath = Path.Combine(Application.persistentDataPath, fileName);

        writer = new StreamWriter(csvPath, false);
        writer.WriteLine(
            "timestamp_utc,study_id,scene_id,participant_id,trial_phase,condition,condition_order,latin_square_group,condition_position,block_index,block_trial_index,global_trial_index,input_mode,response_source,total_trials_in_block,motion_enabled,motion_pattern,motion_duration_s,reference_line_x,final_offset_x,ball_start_x,ball_mid_x,ball_final_x,ground_truth,response,correct,response_time_s,static_quality_level,static_particle_budget,head_pos_x,head_pos_y,head_pos_z,head_rot_x,head_rot_y,head_rot_z,frame_dt_ms,fps"
        );
        writer.Flush();

        if (enablePostBlockQuestionnaire)
        {
            string questionnaireFileName =
                studyId + "_" +
                sceneId + "_" +
                participantId + "_S03PostBlockQuestionnaire_" +
                timestamp + ".csv";

            questionnaireCsvPath = Path.Combine(Application.persistentDataPath, questionnaireFileName);

            questionnaireWriter = new StreamWriter(questionnaireCsvPath, false);
            questionnaireWriter.WriteLine(
                "timestamp_utc,study_id,scene_id,participant_id,condition,condition_order,latin_square_group,condition_position,block_index,item_index,item_text,rating"
            );
            questionnaireWriter.Flush();

            Debug.Log("[S03] Questionnaire CSV path: " + questionnaireCsvPath);
        }

        Debug.Log("[S03] Full dynamic session started for participant: " + participantId);
        Debug.Log("[S03] Condition order: " + conditionOrderLabel);
        Debug.Log("[S03] CSV path: " + csvPath);

        blockIndex = -1;
        blockTrialIndex = -1;
        globalTrialIndex = 0;
        practiceTrialIndex = -1;

        if (enablePracticeTrials && practiceTrialCount > 0)
        {
            StartPracticeTrials();
        }
        else
        {
            PrepareNextBlock();
        }
    }

    private void StartPracticeTrials()
    {
        practiceActive = true;
        practiceTrialIndex = -1;

        breakActive = true;
        trialActive = false;
        waitingBetweenTrials = false;
        motionPhaseActive = false;
        responseEnabled = false;

        currentCondition = S03Condition.NativeBaseline;

        ConfigureClosedLoopForCondition(S03Condition.NativeBaseline);

        if (alignmentSphere != null)
            alignmentSphere.localPosition = new Vector3(0f, sphereY, objectZ);

        if (alignmentBar != null)
            alignmentBar.localPosition = new Vector3(0f, lineY, objectZ);

        if (instructionText != null)
        {
            instructionText.text =
                "Practice trials" +
                "\nParticipant: " + participantId +
                "\n\nPress/click YES when ready." +
                "\nThese practice trials are not recorded.";
        }

        Debug.Log("[S03] Practice trials ready. Count=" + practiceTrialCount);
    }

    private void StartNextPracticeTrial()
    {
        practiceTrialIndex++;

        if (practiceTrialIndex >= practiceTrialCount)
        {
            practiceActive = false;

            if (instructionText != null)
            {
                instructionText.text =
                    "Practice complete." +
                    "\n\nPress/click YES to start the measured session.";
            }

            breakActive = true;
            trialActive = false;
            waitingBetweenTrials = false;
            motionPhaseActive = false;
            responseEnabled = false;

            Debug.Log("[S03] Practice complete. Starting measured blocks next.");
            return;
        }

        int lineIndex = practiceTrialIndex % referenceLineXs.Length;

        currentReferenceLineX = referenceLineXs[lineIndex];

        // Alternate practice trials between aligned and not aligned.
        if (practiceTrialIndex % 2 == 0)
            currentFinalOffsetX = 0f;
        else
            currentFinalOffsetX = 0.15f;

        currentBallFinalX = currentReferenceLineX + currentFinalOffsetX;

        bool startFromLeft = (practiceTrialIndex % 2 == 0);
        currentBallStartX = startFromLeft ? boardLeftEdgeX : boardRightEdgeX;
        currentBallMidX = startFromLeft ? boardRightEdgeX : boardLeftEdgeX;

        currentTrialUsesReturn =
            enableReturnMovement &&
            returnEveryNTrials > 0 &&
            (practiceTrialIndex % returnEveryNTrials == 0);

        currentMotionPattern = currentTrialUsesReturn ? "practice_edge_to_edge_return_freeze" : "practice_edge_to_freeze";

        if (alignmentBar != null)
            alignmentBar.localPosition = new Vector3(currentReferenceLineX, lineY, objectZ);

        if (alignmentSphere != null)
            alignmentSphere.localPosition = new Vector3(currentBallStartX, sphereY, objectZ);

        trialStartTime = Time.time;
        trialActive = true;
        waitingBetweenTrials = false;

        if (enableDynamicMotionTask)
        {
            preMotionPhaseActive = true;
            motionPhaseActive = false;
            responseEnabled = false;

            if (instructionText != null)
            {
                instructionText.text =
                    "Practice " + (practiceTrialIndex + 1) + "/" + practiceTrialCount +
                    "\nGet ready. Find the purple sphere." +
                    "\nIt will start moving soon." +
                    "\nAnswer only after it freezes.";
            }
        }
        else
        {
            motionPhaseActive = false;
            responseEnabled = true;

            if (alignmentSphere != null)
                alignmentSphere.localPosition = new Vector3(currentBallFinalX, sphereY, objectZ);

            if (instructionText != null)
            {
                instructionText.text =
                    "Practice " + (practiceTrialIndex + 1) + "/" + practiceTrialCount +
                    "\nIs the purple sphere aligned with the black line?" +
                    "\nPress/click YES or NO.";
            }
        }

        Debug.Log("[S03] Practice trial " + practiceTrialIndex +
                  " started. pattern=" + currentMotionPattern +
                  " lineX=" + currentReferenceLineX.ToString("F3") +
                  " finalOffsetX=" + currentFinalOffsetX.ToString("F3"));
    }

    private S03Condition[] GetConditionOrderForParticipant()
    {
        if (!runFullConditionSequence)
        {
            return new S03Condition[]
            {
            S03Condition.NativeBaseline
            };
        }

        if (!useLatinSquareOrder)
        {
            return new S03Condition[]
            {
            S03Condition.NativeBaseline,
            S03Condition.ReactiveFrameTime,
            S03Condition.GbdtClosedLoop,
            S03Condition.StaticReducedQuality
            };
        }

        int participantNumber = selectedParticipantNumber;

        // Self-test participant uses the first order.
        if (participantNumber <= 0)
            participantNumber = 1;

        int orderIndex = (participantNumber - 1) % 4;

        switch (orderIndex)
        {
            case 0:
                return new S03Condition[]
                {
                S03Condition.NativeBaseline,
                S03Condition.ReactiveFrameTime,
                S03Condition.GbdtClosedLoop,
                S03Condition.StaticReducedQuality
                };

            case 1:
                return new S03Condition[]
                {
                S03Condition.ReactiveFrameTime,
                S03Condition.StaticReducedQuality,
                S03Condition.NativeBaseline,
                S03Condition.GbdtClosedLoop
                };

            case 2:
                return new S03Condition[]
                {
                S03Condition.GbdtClosedLoop,
                S03Condition.NativeBaseline,
                S03Condition.StaticReducedQuality,
                S03Condition.ReactiveFrameTime
                };

            default:
                return new S03Condition[]
                {
                S03Condition.StaticReducedQuality,
                S03Condition.GbdtClosedLoop,
                S03Condition.ReactiveFrameTime,
                S03Condition.NativeBaseline
                };
        }
    }

    private string GetConditionOrderLabel()
    {
        if (activeConditionOrder == null || activeConditionOrder.Length == 0)
            return "None";

        string label = "";

        for (int i = 0; i < activeConditionOrder.Length; i++)
        {
            if (i > 0)
                label += "-";

            label += activeConditionOrder[i].ToString();
        }

        return label;
    }
    private string GetParticipantBlockLabel()
    {
        if (hideConditionNamesFromParticipant)
            return "";

        return "\nCondition: " + currentCondition.ToString();
    }

    private string GetTrialPhaseLabel()
    {
        if (practiceActive)
            return "practice";

        return "measured";
    }

    private int GetLatinSquareGroup()
    {
        if (!useLatinSquareOrder)
            return -1;

        int participantNumber = selectedParticipantNumber;

        if (participantNumber <= 0)
            participantNumber = 1;

        return (participantNumber - 1) % 4;
    }

    private void PrepareNextBlock()
    {
        blockIndex++;

        if (activeConditionOrder == null || blockIndex >= activeConditionOrder.Length)
        {
            EndSession();
            return;
        }

        currentCondition = activeConditionOrder[blockIndex];
        blockTrialIndex = -1;

        ConfigureClosedLoopForCondition(currentCondition);

        breakActive = true;
        trialActive = false;
        waitingBetweenTrials = false;
        motionPhaseActive = false;
        responseEnabled = false;

        if (alignmentSphere != null)
            alignmentSphere.localPosition = new Vector3(0f, sphereY, objectZ);

        if (alignmentBar != null)
            alignmentBar.localPosition = new Vector3(0f, lineY, objectZ);

        if (instructionText != null)
        {
            instructionText.text =
                "Ready for block " + (blockIndex + 1) + "/" + activeConditionOrder.Length +
                GetParticipantBlockLabel() +
                "\nParticipant: " + participantId +
                "\n\nPress/click YES when ready." +
                "\nFollow the moving sphere, then answer after it freezes.";
        }

        Debug.Log("[S03] Ready for block " + blockIndex + ": " + currentCondition.ToString());
    }

    private void ConfigureClosedLoopForCondition(S03Condition condition)
    {
        if (!configureControllerByReflection)
            return;

        if (closedLoopSystem == null)
            closedLoopSystem = FindSceneObjectByName("ClosedLoopSystem");

        if (closedLoopSystem != null)
            closedLoopSystem.SetActive(true);

        LatencyClosedLoopControllerV2 controller =
            closedLoopSystem != null ? closedLoopSystem.GetComponent<LatencyClosedLoopControllerV2>() : null;

        if (controller == null)
        {
            Debug.LogWarning("[S03] Could not find LatencyClosedLoopControllerV2 on ClosedLoopSystem.");
            return;
        }

        controller.enabled = true;

        if (condition == S03Condition.NativeBaseline)
        {
            controller.mode = ExperimentMode.Baseline;
            controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.NoPrediction;
            controller.controlSignal = LatencyClosedLoopControllerV2.ControlSignal.MeasuredLatencyMs;
            controller.adaptationEnabled = false;

            controller.targetMs = gbdtTargetMs;
            controller.enterHighMs = gbdtEnterHighMs;
            controller.exitLowMs = gbdtExitLowMs;
            controller.deadbandMs = gbdtDeadbandMs;
        }
        else if (condition == S03Condition.ReactiveFrameTime)
        {
            controller.mode = ExperimentMode.ClosedLoop;
            controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.ReactiveFrameTime;
            controller.controlSignal = LatencyClosedLoopControllerV2.ControlSignal.MeasuredLatencyMs;
            controller.adaptationEnabled = true;

            controller.targetMs = gbdtTargetMs;
            controller.enterHighMs = gbdtEnterHighMs;
            controller.exitLowMs = gbdtExitLowMs;
            controller.deadbandMs = gbdtDeadbandMs;
        }
        else if (condition == S03Condition.GbdtClosedLoop)
        {
            controller.mode = ExperimentMode.ClosedLoop;
            controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.GbdtPrediction;
            controller.controlSignal = LatencyClosedLoopControllerV2.ControlSignal.MeasuredLatencyMs;
            controller.adaptationEnabled = true;

            controller.targetMs = gbdtTargetMs;
            controller.enterHighMs = gbdtEnterHighMs;
            controller.exitLowMs = gbdtExitLowMs;
            controller.deadbandMs = gbdtDeadbandMs;
        }
        else if (condition == S03Condition.StaticReducedQuality)
        {
            controller.mode = ExperimentMode.Baseline;
            controller.inputMode = LatencyClosedLoopControllerV2.ControllerInputMode.NoPrediction;
            controller.controlSignal = LatencyClosedLoopControllerV2.ControlSignal.MeasuredLatencyMs;
            controller.adaptationEnabled = false;

            controller.targetMs = gbdtTargetMs;
            controller.enterHighMs = gbdtEnterHighMs;
            controller.exitLowMs = gbdtExitLowMs;
            controller.deadbandMs = gbdtDeadbandMs;
        }

        controller.ResetRuntimeState();

        if (condition == S03Condition.StaticReducedQuality)
        {
            if (controller.scenario != null)
            {
                int q = Mathf.Clamp(staticReducedQualityLevel, controller.minQuality, controller.maxQuality);
                controller.scenario.SetQuality(q);
            }

            controller.enableParticleBudget = true;

            int p = Mathf.Clamp(staticReducedParticleBudget, controller.minParticles, controller.maxParticles);
            controller.particleBudget = p;

            if (controller.spawner != null)
            {
                controller.spawner.SetParticleBudget(p);
            }

            if (controller.telemetry != null)
            {
                controller.telemetry.ParticleBudget = p;
            }

            Debug.Log("[S03] StaticReducedQuality particle budget forced to: " + p);
        }

        Debug.Log("[S03] V2 controller configured for: " + condition.ToString() +
                  " | mode=" + controller.mode.ToString() +
                  " | inputMode=" + controller.inputMode.ToString() +
                  " | controlSignal=" + controller.controlSignal.ToString() +
                  " | adaptationEnabled=" + controller.adaptationEnabled +
                  " | targetMs=" + controller.targetMs.ToString("F3") +
                  " | enterHighMs=" + controller.enterHighMs.ToString("F3") +
                  " | exitLowMs=" + controller.exitLowMs.ToString("F3") +
                  " | deadbandMs=" + controller.deadbandMs.ToString("F3"));
    }

    private void BeginTelemetryForCurrentBlock()
    {
        ConfigureClosedLoopForCondition(currentCondition);

        if (!logTelemetryPerBlock)
            return;

        if (telemetryLogger == null)
        {
            GameObject telemetryObject = FindSceneObjectByName("TelemetrySystem");
            if (telemetryObject != null)
                telemetryLogger = telemetryObject.GetComponent<LatencyDatasetLoggerV2>();
        }

        if (telemetryLogger == null)
        {
            Debug.LogWarning("[S03] Telemetry logger not found. Frame telemetry will not be saved for this block.");
            return;
        }

        if (telemetryLogger.loggingEnabled)
            telemetryLogger.StopLogging();

        telemetryLogger.studyId = studyId;
        telemetryLogger.deviceId = "HL2";
        telemetryLogger.sceneId = sceneId;
        telemetryLogger.participantOrRunId = participantId;
        telemetryLogger.trialId = blockIndex;
        telemetryLogger.trialOrderIndex = blockIndex;
        telemetryLogger.condition = currentCondition.ToString();
        telemetryLogger.workloadSeed = 0;
        telemetryLogger.workloadProfile = "S03_dynamic_registration_task";

        telemetryLogger.filePrefix =
        telemetryFilePrefixRoot + "_" +
        participantId + "_" +
        "block" + (blockIndex + 1).ToString("D2") + "_" +
        currentCondition.ToString() +
        "_dynamic_telemetry";

        telemetryLogger.StartLogging();

        Debug.Log("[S03] Started frame telemetry for block: " + currentCondition.ToString());
    }

    private void EndTelemetryForCurrentBlock()
    {
        if (telemetryLogger != null && telemetryLogger.loggingEnabled)
        {
            telemetryLogger.StopLogging();
            Debug.Log("[S03] Stopped frame telemetry for block: " + currentCondition.ToString());
        }
    }

    void Update()
    {
        if (selectorActive)
            return;

        if (breakActive)
            return;

        if (!trialActive)
        {
            if (waitingBetweenTrials && Time.time - trialStartTime >= interTrialSeconds)
            {
                waitingBetweenTrials = false;

                if (practiceActive)
                    StartNextPracticeTrial();
                else
                    StartNextTrial();
            }

            return;
        }

        if (preMotionPhaseActive)
        {
            if (Time.time - trialStartTime >= preMotionHoldSeconds)
            {
                preMotionPhaseActive = false;
                motionPhaseActive = true;
                responseEnabled = false;
                trialStartTime = Time.time;

                if (instructionText != null)
                {
                    if (practiceActive)
                    {
                        instructionText.text =
                            "Practice " + (practiceTrialIndex + 1) + "/" + practiceTrialCount +
                            "\nFollow the moving purple sphere." +
                            "\nIt may pass the line before freezing." +
                            "\nAnswer only after it freezes.";
                    }
                    else
                    {
                        instructionText.text =
                            "Block " + (blockIndex + 1) + "/" + activeConditionOrder.Length +
                            GetParticipantBlockLabel() +
                            "\nTrial " + (blockTrialIndex + 1) + "/" + xOffsets.Length +
                            "\nFollow the moving purple sphere." +
                            "\nIt may pass the line before freezing." +
                            "\nAnswer only after it freezes.";
                    }
                }

                Debug.Log("[S03] Pre-motion hold ended. Motion started.");
            }

            return;
        }

        if (motionPhaseActive)
        {
            float elapsed = Time.time - trialStartTime;
            float u = motionDurationSeconds > 0f ? Mathf.Clamp01(elapsed / motionDurationSeconds) : 1f;

            float x;

            if (currentTrialUsesReturn)
            {
                if (u < 0.65f)
                {
                    float segmentU = Mathf.SmoothStep(0f, 1f, u / 0.65f);
                    x = Mathf.Lerp(currentBallStartX, currentBallMidX, segmentU);
                }
                else
                {
                    float segmentU = Mathf.SmoothStep(0f, 1f, (u - 0.65f) / 0.35f);
                    x = Mathf.Lerp(currentBallMidX, currentBallFinalX, segmentU);
                }
            }
            else
            {
                float segmentU = Mathf.SmoothStep(0f, 1f, u);
                x = Mathf.Lerp(currentBallStartX, currentBallFinalX, segmentU);
            }

            if (alignmentSphere != null)
                alignmentSphere.localPosition = new Vector3(x, sphereY, objectZ);

            if (elapsed >= motionDurationSeconds)
            {
                motionPhaseActive = false;
                responseEnabled = true;
                trialStartTime = Time.time;

                if (alignmentSphere != null)
                    alignmentSphere.localPosition = new Vector3(currentBallFinalX, sphereY, objectZ);

                if (instructionText != null)
                {
                    if (practiceActive)
                    {
                        instructionText.text =
                            "Practice " + (practiceTrialIndex + 1) + "/" + practiceTrialCount +
                            "\nThe sphere is now frozen." +
                            "\nIs it aligned with the black line?" +
                            "\nPress/click YES or NO.";
                    }
                    else
                    {
                        instructionText.text =
                            "Block " + (blockIndex + 1) + "/" + activeConditionOrder.Length +
                            GetParticipantBlockLabel() +
                            "\nTrial " + (blockTrialIndex + 1) + "/" + xOffsets.Length +
                            "\nThe sphere is now frozen." +
                            "\nIs it aligned with the black line?" +
                            "\nPress/click YES or NO.";
                    }
                }

                Debug.Log("[S03] Motion phase ended. Response enabled.");
            }

            return;
        }

        if (responseEnabled && Time.time - trialStartTime >= trialDurationSeconds)
        {
            RecordResponse("TIMEOUT", "Timeout");
        }
    }

    private void StartNextTrial()
    {
        blockTrialIndex++;

        if (blockTrialIndex >= xOffsets.Length)
        {
            EndTelemetryForCurrentBlock();

            if (enablePostBlockQuestionnaire)
            {
                StartPostBlockQuestionnaire();
            }
            else
            {
                PrepareNextBlock();
            }

            return;
        }


        int lineIndex = blockTrialIndex % referenceLineXs.Length;

        currentReferenceLineX = referenceLineXs[lineIndex];
        currentFinalOffsetX = xOffsets[blockTrialIndex];
        currentBallFinalX = currentReferenceLineX + currentFinalOffsetX;

        bool startFromLeft = (blockTrialIndex % 2 == 0);
        currentBallStartX = startFromLeft ? boardLeftEdgeX : boardRightEdgeX;
        currentBallMidX = startFromLeft ? boardRightEdgeX : boardLeftEdgeX;

        currentTrialUsesReturn =
            enableReturnMovement &&
            returnEveryNTrials > 0 &&
            (blockTrialIndex % returnEveryNTrials == 0);

        currentMotionPattern = currentTrialUsesReturn ? "edge_to_edge_return_freeze" : "edge_to_freeze";

        if (alignmentBar != null)
            alignmentBar.localPosition = new Vector3(currentReferenceLineX, lineY, objectZ);

        if (alignmentSphere != null)
            alignmentSphere.localPosition = new Vector3(currentBallStartX, sphereY, objectZ);

        trialStartTime = Time.time;
        trialActive = true;
        waitingBetweenTrials = false;

        if (enableDynamicMotionTask)
        {
            preMotionPhaseActive = true;
            motionPhaseActive = false;
            responseEnabled = false;

            if (instructionText != null)
            {
                instructionText.text =
                    "Block " + (blockIndex + 1) + "/" + activeConditionOrder.Length +
                    GetParticipantBlockLabel() +
                    "\nTrial " + (blockTrialIndex + 1) + "/" + xOffsets.Length +
                    "\nGet ready. Find the purple sphere." +
                    "\nIt will start moving soon." +
                    "\nAnswer only after it freezes.";
            }
        }
        else
        {
            motionPhaseActive = false;
            responseEnabled = true;

            if (alignmentSphere != null)
                alignmentSphere.localPosition = new Vector3(currentBallFinalX, sphereY, objectZ);

            if (instructionText != null)
            {
                instructionText.text =
                    "Block " + (blockIndex + 1) + "/" + activeConditionOrder.Length +
                    GetParticipantBlockLabel() +
                    "\nTrial " + (blockTrialIndex + 1) + "/" + xOffsets.Length +
                    "\nIs the purple sphere aligned with the black line?" +
                    "\nPress/click YES or NO.";
            }
        }

        Debug.Log("[S03] Block " + blockIndex + " trial " + blockTrialIndex +
                  " started. pattern=" + currentMotionPattern +
                  " lineX=" + currentReferenceLineX.ToString("F3") +
                  " finalOffsetX=" + currentFinalOffsetX.ToString("F3"));
    }
    private void StartPostBlockQuestionnaire()
    {
        questionnaireActive = true;
        questionnaireItemIndex = 0;
        questionnaireCurrentRating = 3;

        trialActive = false;
        waitingBetweenTrials = false;
        breakActive = false;
        preMotionPhaseActive = false;
        motionPhaseActive = false;
        responseEnabled = false;

        ShowCurrentQuestionnaireItem();
    }

    private void ShowCurrentQuestionnaireItem()
    {
        if (instructionText == null)
            return;

        instructionText.text =
        "Post-block questionnaire" +
        "\nBlock " + (blockIndex + 1) + "/" + activeConditionOrder.Length +
        "\n\n" + questionnaireItems[questionnaireItemIndex] +
        "\n\nRating: " + questionnaireCurrentRating + " / 5" +
        "\n1 = strongly disagree" +
        "\n2 = disagree" +
        "\n3 = neutral" +
        "\n4 = agree" +
        "\n5 = strongly agree" +
        "\n\nUse NO button to change rating" +
        "\nUse YES button to submit";
    }
    private void SubmitCurrentQuestionnaireRating()
    {
        if (!questionnaireActive)
            return;

        if (questionnaireWriter != null)
        {
            string itemText = questionnaireItems[questionnaireItemIndex].Replace(",", ";");

            string line =
                DateTime.UtcNow.ToString("o") + "," +
                studyId + "," +
                sceneId + "," +
                participantId + "," +
                currentCondition.ToString() + "," +
                GetConditionOrderLabel() + "," +
                GetLatinSquareGroup() + "," +
                blockIndex + "," +
                blockIndex + "," +
                questionnaireItemIndex + "," +
                itemText + "," +
                questionnaireCurrentRating;

            questionnaireWriter.WriteLine(line);
            questionnaireWriter.Flush();
        }

        questionnaireItemIndex++;
        questionnaireCurrentRating = 3;

        if (questionnaireItemIndex >= questionnaireItems.Length)
        {
            questionnaireActive = false;

            if (blockIndex >= activeConditionOrder.Length - 1)
            {
                PrepareNextBlock();
            }
            else
            {
                PrepareNextBlock();
            }

            return;
        }

        ShowCurrentQuestionnaireItem();
    }

    public void SubmitYesButton()
    {
        if (questionnaireActive)
        {
            SubmitCurrentQuestionnaireRating();
            return;
        }

        if (selectorActive)
        {
            StartFullSession();
            return;
        }

        if (breakActive)
        {
            breakActive = false;

            if (practiceActive)
            {
                StartNextPracticeTrial();
            }
            else if (enablePracticeTrials && practiceTrialIndex >= practiceTrialCount && blockIndex < 0)
            {
                PrepareNextBlock();
            }
            else
            {
                BeginTelemetryForCurrentBlock();
                StartNextTrial();
            }

            return;
        }

        if (motionPhaseActive || !responseEnabled)
        {
            Debug.Log("[S03] YES ignored because sphere has not frozen yet.");
            return;
        }

        if (inputMode == ResponseInputMode.ButtonOnly ||
            inputMode == ResponseInputMode.HandRayOrVoice ||
            inputMode == ResponseInputMode.All)
        {
            RecordResponse("YES", "MRTKButton");
        }
    }

    public void SubmitNoButton()
    {
        if (questionnaireActive)
        {
            questionnaireCurrentRating++;

            if (questionnaireCurrentRating > 5)
                questionnaireCurrentRating = 1;

            ShowCurrentQuestionnaireItem();
            return;
        }

        if (selectorActive)
        {
            SelectNextParticipant();
            return;
        }

        if (breakActive)
        {
            if (instructionText != null)
            {
                instructionText.text =
                    "Ready for block " + (blockIndex + 1) + "/" + activeConditionOrder.Length +
                    GetParticipantBlockLabel() +
                    "\nParticipant: " + participantId +
                    "\n\nPress/click YES when ready to start this block.";
            }

            return;
        }

        if (motionPhaseActive || !responseEnabled)
        {
            Debug.Log("[S03] NO ignored because sphere has not frozen yet.");
            return;
        }

        if (inputMode == ResponseInputMode.ButtonOnly ||
            inputMode == ResponseInputMode.HandRayOrVoice ||
            inputMode == ResponseInputMode.All)
        {
            RecordResponse("NO", "MRTKButton");
        }
    }

    private void RecordResponse(string response, string responseSource)
    {
        if (!trialActive)
            return;

        if (!responseEnabled && response != "TIMEOUT")
            return;

        float responseTime = Time.time - trialStartTime;

        if (practiceActive)
        {
            Debug.Log("[S03] Practice response=" + response + " source=" + responseSource);

            trialActive = false;
            responseEnabled = false;
            preMotionPhaseActive = false;
            motionPhaseActive = false;
            waitingBetweenTrials = true;
            trialStartTime = Time.time;

            return;
        }

        bool aligned = Mathf.Abs(currentFinalOffsetX) < 0.001f;
        string groundTruth = aligned ? "YES" : "NO";
        bool correct = response == groundTruth;

        int loggedStaticQualityLevel = currentCondition == S03Condition.StaticReducedQuality ? staticReducedQualityLevel : -1;
        int loggedStaticParticleBudget = currentCondition == S03Condition.StaticReducedQuality ? staticReducedParticleBudget : -1;

        Transform head = Camera.main != null ? Camera.main.transform : null;

        Vector3 headPos = head != null ? head.position : Vector3.zero;
        Vector3 headRot = head != null ? head.rotation.eulerAngles : Vector3.zero;

        float frameDtMs = Time.deltaTime * 1000f;
        float fps = Time.deltaTime > 0f ? 1f / Time.deltaTime : 0f;

        string line =           
            DateTime.UtcNow.ToString("o") + "," +
            studyId + "," +
            sceneId + "," +
            participantId + "," +
            GetTrialPhaseLabel() + "," +
            currentCondition.ToString() + "," +
            GetConditionOrderLabel() + "," +
            GetLatinSquareGroup() + "," +
            blockIndex + "," +
            blockIndex + "," +
            blockTrialIndex + "," +
            globalTrialIndex + "," +
            inputMode.ToString() + "," +
            responseSource + "," +
            xOffsets.Length + "," +
             enableDynamicMotionTask + "," +
            currentMotionPattern + "," +
            motionDurationSeconds.ToString("F3") + "," +
            currentReferenceLineX.ToString("F4") + "," +
            currentFinalOffsetX.ToString("F4") + "," +
            currentBallStartX.ToString("F4") + "," +
            currentBallMidX.ToString("F4") + "," +
            currentBallFinalX.ToString("F4") + "," +
            groundTruth + "," +
            response + "," +
            correct + "," +
            responseTime.ToString("F3") + "," +
            loggedStaticQualityLevel + "," +
            loggedStaticParticleBudget + "," +
            headPos.x.ToString("F4") + "," +
            headPos.y.ToString("F4") + "," +
            headPos.z.ToString("F4") + "," +
            headRot.x.ToString("F2") + "," +
            headRot.y.ToString("F2") + "," +
            headRot.z.ToString("F2") + "," +
            frameDtMs.ToString("F3") + "," +
            fps.ToString("F2");

        if (writer != null)
        {
            writer.WriteLine(line);
            writer.Flush();
        }

        Debug.Log("[S03] " + currentCondition.ToString() + " trial " + blockTrialIndex +
                  " response=" + response + " correct=" + correct);

        globalTrialIndex++;

        trialActive = false;
        responseEnabled = false;
        preMotionPhaseActive = false;
        motionPhaseActive = false;
        waitingBetweenTrials = true;
        trialStartTime = Time.time;
    }

    private void EndSession()
    {
        EndTelemetryForCurrentBlock();

        trialActive = false;
        waitingBetweenTrials = false;
        selectorActive = false;
        breakActive = false;
        preMotionPhaseActive = false;
        motionPhaseActive = false;
        responseEnabled = false;

        if (instructionText != null)
        {
            instructionText.text =
                "S03 dynamic test complete." +
                "\nParticipant ID: " + participantId +
                "\nRows expected: " + globalTrialIndex +
                "\nThank you.";
        }

        if (writer != null)
        {
            writer.Flush();
            writer.Close();
            writer = null;
        }

        Debug.Log("[S03] Full dynamic session complete. CSV saved: " + csvPath);
    }

    void OnDestroy()
    {
        if (writer != null)
        {
            writer.Flush();
            writer.Close();
            writer = null;
        }
        if (questionnaireWriter != null)
        {
            questionnaireWriter.Flush();
            questionnaireWriter.Close();
            questionnaireWriter = null;
        }

        EndTelemetryForCurrentBlock();
    }
}