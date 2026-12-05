using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;
using UnityEngine.Serialization;
using Stopwatch = System.Diagnostics.Stopwatch;

/// <summary>Frozen TCN parity, overhead and bounded fine/coarse control self-test.</summary>
[DefaultExecutionOrder(2000)]
public sealed class S06ClearanceTcnTask : MonoBehaviour
{
    public const string Protocol = "clearance_tcn_selftest_v2";
    [SerializeField] private Material baseMaterial;
    [SerializeField] private int geometrySeed = 20261120;
    [FormerlySerializedAs("phaseSeconds")]
    [SerializeField, Min(3)] private float minimumHeldSeconds = 8;
    [SerializeField, Min(3)] private int minimumAttempts = 3;
    [SerializeField, Min(30)] private float phaseTimeoutSeconds = 120;
    [SerializeField, Range(8, 32)] private int searchGrid = 24;
    [SerializeField, Min(.4f)] private float boardDistance = .85f;
    private static readonly string[] Services = { "landing_uncapped", "route_coarse_uncapped", "route_fine_uncapped" };
    private const int Parts=15;
    [SerializeField,Range(0,9)] private int selectedOrder;
    private static readonly int[,] Orders={{0,1,4,2,3},{1,2,0,3,4},{2,3,1,4,0},{3,4,2,0,1},{4,0,3,1,2},{3,2,4,1,0},{4,3,0,2,1},{0,4,1,3,2},{1,0,2,4,3},{2,1,3,0,4}};
    private static readonly string[] Conditions={"fixed_fine","fine_tcn_shadow","reactive","reactive_tcn_shadow","predictive_tcn"};
    private int serviceMode=2,condition;
    private S06TcnRuntime model;
    private readonly S06TcnPolicy policy=new S06TcnPolicy();
    private readonly float[] modelFeatures=new float[25];
    private bool modelReady,fineAvailable;
    private string modelError="";
    private float lastFineWork,lastObservedInterval;
    private GameObject orderButton;
    private TextMesh orderLabel;
    private int reactiveCuts,predictiveCuts;
    private const string OrderKey="S06TCNSelfTestNextOrder";
    private S05ClearancePlanner planner;
    private LineRenderer routeLine;
    private S05ClearancePlanner.Result routeResult;
    private Bounds[] obstacleBounds=Array.Empty<Bounds>();
    private Vector3 filteredVelocity;
    private long jobId;
    private int routeJobs,routeFeasibleJobs,emergencyJobs;
    private const float LookAheadSeconds=.25f,MaximumLookAheadDistance=.12f;
    private Vector3 predictedPosition;
    private int aheadObstacles;
    private float nearestCurrent,nearestAhead;
    private bool routeVisible;
    private static readonly Vector3[] Sizes = {
        new Vector3(.075f,.045f,.06f), new Vector3(.14f,.045f,.05f), new Vector3(.10f,.045f,.10f) };
    private static readonly Color[] Colors = { new Color(.1f,.6f,1), new Color(1,.65f,.08f), new Color(.65f,.3f,1) };
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly double TickMs = 1000d / Stopwatch.Frequency;
    private sealed class Block
    {
        internal GameObject Object;
        internal ObjectManipulator Manipulator;
        internal Collider Collider;
        internal Vector3 Start;
        internal Quaternion TargetRotation, PreparedRotation;
        internal int TurnSteps;
        internal Vector3 Target;
        internal bool Held;
        internal int Grab;
        internal double GrabTime, ResetAt = double.PositiveInfinity;
    }
    private struct Candidate
    {
        internal Vector2 Offset;
        internal int QuarterTurn;
        internal float LowerScore;
    }
    private readonly Block[] blocks = new Block[3];
    private readonly List<Material> materials = new List<Material>();
    private S04ClearanceGeometry geometry;
    private Transform board;
    private Font font;
    private TextMesh instruction, feedback, startLabel;
    private readonly TextMesh[] turnLabels = new TextMesh[3];
    private readonly bool[] practicePlaced = new bool[3];
    private string feedbackMessage = "";
    private double feedbackUntil;
    private readonly double[] phaseHeldSeconds = new double[Parts];
    private readonly int[] phaseAttempts = new int[Parts];
    private readonly int[,] phaseShapeAttempts = new int[Parts,3];
    private readonly int[] phaseSearchFrames = new int[Parts];
    private readonly string[] phaseEndReasons = new string[Parts];
    private bool phaseTimeoutNoted;
    private int pendingPhase = -1;
    private bool pendingHeld, pendingPractice;
    private bool practiceReady => practicePlaced[0] && practicePlaced[1] && practicePlaced[2];
    private GameObject startButton, marker;
    private Material markerMaterial;
    private StreamWriter frames, events, geometryLog;
    private string stem, session;
    private bool ready, running, complete, practice;
    private int active = -1, phase = -1, layout, budget = 128, placed, misses, boundaryCancelled;
    private int[] phaseFrames = new int[Parts];
    private int[] phaseCandidates = new int[Parts];
    private double phaseStarted, nextStatus, previousLogMs, geometryBuildMs;
    private int transitionFrames;
    private string pendingRow;
    private int frameRows;
    private double sumIntervals;
    private int over18, over25;
    private Candidate[] candidates;
    private int cursor;
    private bool scanning, haveBest, preview;
    private Vector3 scanDesired, bestPosition, previewPosition;
    private Quaternion scanRotation, bestRotation, previewRotation;
    private float bestScore, bestMargin, previewMargin;
    private double scanTime, previewTime;
    private int scanFrame, scanGrab, previewFrame, previewGrab;
    private Vector3 lastPosition, lastHead;
    private Quaternion lastHeadRotation;
    private bool motionHistory;
    private double lastSampleTime;
    public bool IsComplete => complete;
    public string LogStem => stem;
#if UNITY_EDITOR
    [NonSerialized] public bool EditorSmoke;
    private double editorGrabStarted;
    private int editorNextBlock;
#endif

    private double RequiredHeldSeconds => Smoke ? 1.2 : minimumHeldSeconds;
    private double PhaseTimeout => Smoke ? 30 : phaseTimeoutSeconds;
    private bool AllShapesAttempted(int part) => phaseShapeAttempts[part,0] > 0 &&
        phaseShapeAttempts[part,1] > 0 && phaseShapeAttempts[part,2] > 0;
    private bool PhaseSatisfied(int part) => phaseHeldSeconds[part] >= RequiredHeldSeconds &&
        phaseAttempts[part] >= minimumAttempts && AllShapesAttempted(part) && phaseSearchFrames[part] > 0;
    private bool Smoke {
        get {
#if UNITY_EDITOR
            return EditorSmoke;
#else
            return false;
#endif
        }
    }

    private IEnumerator Start()
    {
        yield return new WaitForSecondsRealtime(.5f);
        Camera viewer = Camera.main;
        if (viewer == null || baseMaterial == null)
        {
            Debug.LogError("[Clearance TCN] Main camera and base material are required.", this);
            enabled = false;
            yield break;
        }
        Vector3 forward = Vector3.ProjectOnPlane(viewer.transform.forward, Vector3.up).normalized;
        if (forward.sqrMagnitude < .5f) forward = Vector3.forward;
        board = new GameObject("Qualification workspace - authored geometry").transform;
        board.SetParent(transform, false);
        board.SetPositionAndRotation(viewer.transform.position + forward * boardDistance - Vector3.up * .30f,
            Quaternion.LookRotation(forward, Vector3.up));
        font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        geometry = new S04ClearanceGeometry(board, baseMaterial);
        for (int id = 0; id < 3; id++) CreateBlock(id);
        BuildCandidates();
        planner=new S05ClearancePlanner();
        S05BuildProbe.Initialize();
        S06TcnPolicy.Check();
        try { model=new S06TcnRuntime(Resources.Load<TextAsset>("s06_tcn"),Resources.Load<TextAsset>("s06_tcn_parity"));modelReady=true; }
        catch(Exception error) { modelError=error.Message;Debug.LogError("[Clearance TCN] Model blocked: "+modelError); }
        selectedOrder=Mathf.Clamp(PlayerPrefs.GetInt(OrderKey,selectedOrder),0,9);
        routeLine=new GameObject("Sampled look-ahead route").AddComponent<LineRenderer>();
        routeLine.transform.SetParent(board,false);
        routeLine.useWorldSpace=true;
        routeLine.widthMultiplier=.004f;
        routeLine.sharedMaterial=MakeMaterial(new Color(.1f,.95f,.7f));
        routeLine.positionCount=0;routeLine.enabled=false;
        markerMaterial = MakeMaterial(new Color(.15f,1,.25f));
        marker = new GameObject("Landing outline");
        marker.transform.SetParent(board,false);
        for (int side=0;side<4;side++)
        {
            GameObject edge=GameObject.CreatePrimitive(PrimitiveType.Cube);
            edge.name="Outline edge";
            edge.transform.SetParent(marker.transform,false);
            edge.GetComponent<Collider>().enabled=false;
            edge.GetComponent<Renderer>().sharedMaterial=markerMaterial;
            edge.transform.localPosition=side<2 ? new Vector3(0,0,side==0?-.5f:.5f) : new Vector3(side==2?-.5f:.5f,0,0);
            edge.transform.localScale=side<2 ? new Vector3(1,1,.035f) : new Vector3(.035f,1,1);
        }
        marker.SetActive(false);
        instruction = Label("Task instructions", new Vector3(0,.23f,.46f), .0058f);
        feedback = Label("Placement feedback", new Vector3(0,.17f,.46f), .0048f);
        startButton = Button("PRACTICE", new Vector3(0,-.16f,-.47f), -1);
        startLabel = startButton.GetComponentInChildren<TextMesh>();
        for (int id = 0; id < 3; id++) Button("TURN " + (char)('A'+id), new Vector3((id-1)*.23f,-.075f,-.47f), id);
        orderButton=Button("ORDER "+(selectedOrder+1)+" / 10",new Vector3(0,-.235f,-.47f),3);
        orderLabel=orderButton.GetComponentInChildren<TextMesh>();
        session = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", Invariant);
        string device = Application.isEditor ? "Editor_PC" : Application.platform.ToString();
        stem = Path.Combine(Application.persistentDataPath, $"S06_ClearanceTcn_{device}_{session}");
        Directory.CreateDirectory(Application.persistentDataPath);
        frames = new StreamWriter(stem + "_frames.csv");
        events = new StreamWriter(stem + "_events.csv");
        geometryLog = new StreamWriter(stem + "_geometry.jsonl");
        frames.WriteLine("session_id,protocol,editor_smoke,phase,practice,layout,budget_candidates,elapsed_phase_s,batch_realtime_s,batch_frame," +
            "held_block,grab,held,desired_x,desired_y,desired_z,yaw_deg,target_x,target_y,target_z," +
            "object_size_x,object_size_y,object_size_z,block_speed_mps,head_speed_mps,head_angular_dps," +
            "nearby_blockers,geometry_triangles,active_obstacles,geometry_transition,geometry_build_ms," +
            "feature_work_ms,protected_work_ms,search_work_ms,requested_candidates,executed_candidates,physics_queries," +
            "scan_completed,scan_cursor,scan_candidate_total,preview_visible,preview_input_age_ms,preview_input_age_frames," +
            "preview_to_desired_mm,preview_clearance_mm,preview_invalidated,buffer_saturations," +
            "current_projection_valid,feature_queries,protected_queries,search_queries,since_grab_s," +
            "preview_x,preview_y,preview_z,preview_yaw_deg,target_yaw_deg,"+
            "service_mode,service_name,native_build_flags,unity_development_build,reference_job_id,feature_started_ticks,feature_cutoff_ticks,job_started_ticks,job_ended_ticks,"+
            "landing_executed_candidates,landing_work_ms,route_executed_candidates,route_queries,route_work_ms,reference_job_complete,emergency_cutoff,"+
            "route_samples,route_possible_candidates,route_unique_samples,route_cache_hits,route_pruned_candidates,route_feasible,route_visible,route_path_count,"+
            "filtered_velocity_x,filtered_velocity_y,filtered_velocity_z,predicted_pose_x,predicted_pose_y,predicted_pose_z,nearest_obstacle_m,ahead_obstacle_m,ahead_obstacles,lookahead_s,max_lookahead_m,"+
            "local_pose_x,local_pose_y,local_pose_z,local_velocity_x,local_velocity_z,local_predicted_x,local_predicted_z,condition,order_index,tcn_valid,pred_h1_ms,pred_h5_ms,inference_ms,decision_ms,inference_started_ticks,inference_ended_ticks,cut_this_frame,cut_cause,coarse_latched,model_past_available,model_past_work_ms,model_past_interval_ms,model_features,frame_interval_ms,previous_logging_ms");
        events.WriteLine("session_id,realtime_s,frame,event,phase,practice,layout,budget_candidates,block,grab,input," +
            "world_x,world_y,world_z,yaw_deg,release_valid,goal_met,used_preview,validation_ms,placed,misses,boundary_cancelled," +
            "raw_x,raw_y,raw_z,raw_yaw_deg,raw_qx,raw_qy,raw_qz,raw_qw,raw_landing_x,raw_landing_y,raw_landing_z,raw_valid,raw_goal_met," +
            "scored_x,scored_y,scored_z,scored_yaw_deg,scored_qx,scored_qy,scored_qz,scored_qw," +
            "position_error_mm,orientation_error_deg,release_height_mm,position_ok,orientation_ok,height_ok,rejection_reason," +
            "phase_attempts,phase_held_s,phase_criteria_met,condition,order_index,actual_service_mode,coarse_latched");
#if UNITY_EDITOR
        if (EditorSmoke) geometry.CheckGeometry();
#endif
        SetLayout(0);
#if UNITY_EDITOR
        if (EditorSmoke) planner.Check(geometry);
#endif
        ready = true;
        instruction.text = "Practice: match A, B and C to their outlines and arrows.\nTURN before grabbing; wrist rotation is locked.";
        feedback.text = "Place each shape once, then press START RECORDING.";
        if (!S05BuildProbe.CanCollect || !modelReady)
        {
            instruction.text="BUILD CHECK FAILED - use Release ARM64.\nRebuild and deploy before collecting data.";
            feedback.text="Native build flags: "+S05BuildProbe.Flags;
        }
        if(!modelReady) { instruction.text="MODEL CHECK FAILED - collection blocked.";feedback.text=modelError; }
        Event("ready");
        Debug.Log("[Clearance TCN] Ready. Log files: " + stem, this);
    }

    private Material MakeMaterial(Color color)
    {
        var result = new Material(baseMaterial) { color = color };
        materials.Add(result);
        return result;
    }

    private GameObject Part(string name, Vector3 local, Vector3 size, Material material, bool collider)
    {
        GameObject item = GameObject.CreatePrimitive(PrimitiveType.Cube);
        item.name = name;
        item.transform.SetParent(board, false);
        item.transform.localPosition = local;
        item.transform.localScale = size;
        item.GetComponent<Renderer>().sharedMaterial = material;
        if (!collider) item.GetComponent<Collider>().enabled = false;
        return item;
    }

    private TextMesh Label(string name, Vector3 local, float size)
    {
        var item = new GameObject(name);
        item.transform.SetParent(board, false);
        item.transform.localPosition = local;
        var text = item.AddComponent<TextMesh>();
        text.font = font;
        text.fontSize = 64;
        text.characterSize = size;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = Color.white;
        item.GetComponent<MeshRenderer>().sharedMaterial = font.material;
        return text;
    }

    private GameObject Button(string label, Vector3 local, int action)
    {
        var item = Part(label, local, new Vector3(.20f,.055f,.025f), MakeMaterial(new Color(.07f,.17f,.28f)), true);
        item.AddComponent<NearInteractionTouchableVolume>();
        item.AddComponent<S06ClearanceTcnAction>().Configure(this, action);
        TextMesh text = Label(label + " label", local - Vector3.forward*.016f, .007f);
        text.text = label;
        text.transform.SetParent(item.transform, true);
        if (action >= 0 && action < turnLabels.Length) turnLabels[action] = text;
        return item;
    }

    private void CreateBlock(int id)
    {
        Vector3 size = Sizes[id];
        var block = blocks[id] = new Block();
        block.Start = board.TransformPoint(new Vector3(-.38f,size.y*.5f+.003f,(id-1)*.22f));
        block.Target = board.TransformPoint(S04ClearanceGeometry.TargetLocal(id) + Vector3.up*(size.y*.5f+.003f));
        block.TargetRotation = board.rotation * Quaternion.Euler(0,id*45,0);
        block.PreparedRotation = board.rotation;
        block.Object = Part("Shape " + (char)('A'+id), board.InverseTransformPoint(block.Start), size, MakeMaterial(Colors[id]), true);
        block.Collider = block.Object.GetComponent<Collider>();
        geometry.RegisterBlock(block.Collider);
        var body = block.Object.AddComponent<Rigidbody>();
        body.isKinematic = true;
        body.useGravity = false;
        block.Object.AddComponent<NearInteractionGrabbable>();
        block.Manipulator = block.Object.AddComponent<ObjectManipulator>();
        block.Manipulator.ManipulationType = ManipulationHandFlags.OneHanded;
        block.Manipulator.AllowFarManipulation = true;
        block.Object.AddComponent<FixedRotationToWorldConstraint>();
        block.Manipulator.OnManipulationStarted.AddListener(data => Grab(id, data));
        block.Manipulator.OnManipulationEnded.AddListener(data => Release(id, data));
        AddArrow(block.Object.transform);
        var label = Label("Shape label " + id, board.InverseTransformPoint(block.Start + board.up*.055f), .006f);
        label.text = ((char)('A'+id)).ToString();
        label.transform.SetParent(block.Object.transform, true);
        var pad = Part("Goal " + (char)('A'+id), S04ClearanceGeometry.TargetLocal(id) + Vector3.up*.002f,
            new Vector3(size.x+.025f,.003f,size.z+.025f), MakeMaterial(Colors[id]*.65f), false);
        pad.transform.rotation = block.TargetRotation;
        AddArrow(pad.transform);
        var goalLabel = Label("Goal label " + id, S04ClearanceGeometry.TargetLocal(id)+new Vector3(.11f,.035f,0), .006f);
        goalLabel.text = ((char)('A'+id)).ToString();
    }

    private void AddArrow(Transform parent)
    {
        Material dark=MakeMaterial(new Color(.015f,.025f,.04f));
        for (int part=0;part<3;part++)
        {
            var mark=GameObject.CreatePrimitive(PrimitiveType.Cube);
            mark.name="Orientation arrow";
            mark.GetComponent<Collider>().enabled=false;
            mark.GetComponent<Renderer>().sharedMaterial=dark;
            mark.transform.SetParent(parent,false);
            mark.transform.localPosition=part==0 ? new Vector3(0,.54f,0) : new Vector3(part==1?-.065f:.065f,.54f,.13f);
            mark.transform.localScale=part==0 ? new Vector3(.04f,.025f,.36f) : new Vector3(.04f,.025f,.20f);
            mark.transform.localRotation=Quaternion.Euler(0,part==1?45:part==2?-45:0,0);
        }
    }

    private void BuildCandidates()
    {
        var result = new List<Candidate>(searchGrid*searchGrid*4+4);
        for (int turn = 0; turn < 4; turn++)
        {
            result.Add(new Candidate { Offset=Vector2.zero, QuarterTurn=turn, LowerScore=turn==0 ? 0 : .0006f*turn });
            for (int z = 0; z < searchGrid; z++)
                for (int x = 0; x < searchGrid; x++)
                {
                    Vector2 offset = new Vector2(Mathf.Lerp(-.16f,.16f,x/(float)(searchGrid-1)),
                        Mathf.Lerp(-.16f,.16f,z/(float)(searchGrid-1)));
                    result.Add(new Candidate { Offset=offset, QuarterTurn=turn,
                        LowerScore=offset.sqrMagnitude + (turn==0 ? 0 : .0006f*turn) });
                }
        }
        result.Sort((a,b) => a.LowerScore.CompareTo(b.LowerScore));
        candidates = result.ToArray();
    }

    public void StartQualification()
    {
        if (!ready || complete) return;
        if (!S05BuildProbe.CanCollect || !modelReady) { Say("Recording blocked: rebuild as Release ARM64."); Event("recording_blocked_build"); return; }
        if (!running)
        {
            orderButton.SetActive(false);
            running = true;
            practice = true;
            phaseStarted = Time.realtimeSinceStartupAsDouble;
            startButton.SetActive(false);
            Event("practice_start");
            return;
        }
        if (!practice) return;
        if (!practiceReady) { Say("Practice: place A, B and C successfully before recording."); return; }
        if (active >= 0) { Say("Release the shape before starting recording."); return; }
        for (int id=0;id<blocks.Length;id++)
            if (!double.IsPositiveInfinity(blocks[id].ResetAt)) return;
        startButton.SetActive(false);
        Event("recording_start_requested");
        NextPhase("practice_completed");
    }

    private void Say(string message)
    {
        feedbackMessage = message;
        feedbackUntil = Time.realtimeSinceStartupAsDouble + 2.5;
        if (feedback != null) feedback.text = message;
    }

    public void RotateBlock(int id)
    {
        if (!ready || complete || id < 0 || id >= blocks.Length) return;
        if (active >= 0) { Say("Release first, then use TURN. Orientation stays fixed while moving."); return; }
        Block block = blocks[id];
        block.TurnSteps = (block.TurnSteps + 1) % 8;
        block.PreparedRotation = board.rotation * Quaternion.Euler(0,45*block.TurnSteps,0);
        block.Object.transform.rotation = block.PreparedRotation;
        if (turnLabels[id] != null) turnLabels[id].text = $"TURN {(char)('A'+id)} {45*block.TurnSteps} deg";
        scanning = false;
        ClearPreview();
        Say($"Shape {(char)('A'+id)}: {45*block.TurnSteps} deg; target {id*45} deg.");
        Event("rotate", id);
    }

    private void Grab(int id, ManipulationEventData data)
    {
        if (!ready || complete || blocks[id].Held || !double.IsPositiveInfinity(blocks[id].ResetAt)) return;
        if (!S05BuildProbe.CanCollect || !modelReady)
        {
            blocks[id].Manipulator.ForceEndManipulation();
            Say("Build check failed: use Release ARM64 before collecting.");
            Event("grab_blocked_build",id);
            return;
        }
        if (active >= 0 && active != id) { blocks[id].Manipulator.ForceEndManipulation(); return; }
        if (running && !practice && (PhaseSatisfied(phase) || phaseTimeoutNoted))
        {
            blocks[id].Manipulator.ForceEndManipulation();
            Say("Part complete. Please wait for the next part.");
            return;
        }
        if (!running) StartQualification();
        Block block = blocks[id];
        block.Object.transform.rotation = block.PreparedRotation;
        active = id;
        policy.Reset();model.Reset();fineAvailable=false;lastFineWork=0;serviceMode=2;
        block.Held = true;
        block.Grab++;
        block.GrabTime = Time.realtimeSinceStartupAsDouble;
        scanning = false;
        motionHistory = false;
        filteredVelocity=Vector3.zero;
        ClearRoute();
        ClearPreview();
        Event("grab", id, data.IsNearInteraction ? "near" : "far");
    }

    private Quaternion Upright(Quaternion rotation)
    {
        Vector3 forward = Vector3.ProjectOnPlane(rotation * Vector3.forward, board.up);
        return forward.sqrMagnitude < .001f ? board.rotation : Quaternion.LookRotation(forward, board.up);
    }

    private sealed class ReleaseRecord
    {
        internal Vector3 Raw, RawLanding, Scored;
        internal Quaternion RawRotation, ScoredRotation;
        internal bool RawValid, RawGoal, PositionOK, OrientationOK, HeightOK;
        internal float PositionError, OrientationError, HeightError;
        internal string Reason;
    }

    private bool GoalAt(Block block, Vector3 raw, Vector3 landing, Quaternion rotation, bool valid,
        out float positionError, out float orientationError, out float heightError)
    {
        Vector3 error = board.InverseTransformDirection(landing-block.Target);
        positionError = new Vector2(error.x,error.z).magnitude;
        orientationError = Quaternion.Angle(rotation,block.TargetRotation);
        heightError = Mathf.Abs(Vector3.Dot(raw-landing,board.up));
        return valid && positionError <= .065f && orientationError <= 20 && heightError <= .18f;
    }

    // A cached recommendation may assist a miss, but must never replace an already-correct raw landing.
    private static bool UseCachedLanding(bool rawGoal, bool rawValid, bool cachedValid,
        float distance, float angle, double age) => !rawGoal && rawValid && cachedValid &&
            distance <= .045f && angle <= 15 && age <= .10;

    private void Release(int id, ManipulationEventData data)
    {
        Block block = blocks[id];
        if (!block.Held) return;
        block.Held = false;
        active = -1;
        long started = Stopwatch.GetTimestamp();
        block.Object.transform.rotation = block.PreparedRotation;
        var result = new ReleaseRecord { Raw=block.Object.transform.position, RawRotation=block.PreparedRotation };
        Physics.SyncTransforms();
        int queries = 0;
        Quaternion rotation = block.PreparedRotation;
        bool valid = geometry.TryLanding(result.Raw,Sizes[id],rotation,block.Collider,out Vector3 landing,ref queries);
        result.RawLanding = landing;
        result.RawValid = valid;
        result.RawGoal = GoalAt(block,result.Raw,landing,rotation,valid,out _,out _,out _);
        bool used = false;
        if (!result.RawGoal && valid && preview && previewGrab == block.Grab)
        {
            float distance = Vector3.Distance(landing,previewPosition);
            float angle = Quaternion.Angle(rotation,previewRotation);
            double age = Time.realtimeSinceStartupAsDouble-previewTime;
            if (distance <= .045f && angle <= 15 && age <= .10 &&
                geometry.TryLanding(previewPosition,Sizes[id],previewRotation,block.Collider,out Vector3 cached,ref queries) &&
                UseCachedLanding(result.RawGoal,valid,true,distance,angle,age))
            {
                landing = cached;
                rotation = previewRotation;
                used = true;
            }
        }
        bool goal = GoalAt(block,result.Raw,landing,rotation,valid,
            out result.PositionError,out result.OrientationError,out result.HeightError);
        result.Scored = landing;
        result.ScoredRotation = rotation;
        result.PositionOK = result.PositionError <= .065f;
        result.OrientationOK = result.OrientationError <= 20;
        result.HeightOK = result.HeightError <= .18f;
        var reasons = new List<string>();
        if (!valid) reasons.Add("unsupported_or_collision");
        if (!result.PositionOK) reasons.Add("position");
        if (!result.OrientationOK) reasons.Add("orientation");
        if (!result.HeightOK) reasons.Add("release_height");
        result.Reason = goal ? "accepted" : string.Join("+",reasons);
        double validationMs = (Stopwatch.GetTimestamp()-started)*TickMs;
        if (!practice) { phaseAttempts[phase]++; phaseShapeAttempts[phase,id]++; }
        if (goal)
        {
            if (practice) practicePlaced[id] = true; else placed++;
            block.Object.transform.SetPositionAndRotation(landing,rotation);
            Say($"{(char)('A'+id)} placed. " + (practice && practiceReady ? "Practice complete. Press START RECORDING." : "Good placement."));
        }
        else
        {
            if (!practice) misses++;
            Say($"{(char)('A'+id)}: " + (!valid ? "move to a supported clear area." :
                !result.OrientationOK ? $"use TURN before grabbing; arrow error {result.OrientationError:F0} deg (limit 20)." :
                !result.PositionOK ? $"move closer to outline; error {result.PositionError*1000:F0} mm (limit 65)." : "lower the shape before releasing."));
        }
        Event(goal ? "placed" : "miss",id,data.IsNearInteraction ? "near" : "far",valid,goal,used,validationMs,result);
        block.Collider.enabled = false;
        block.ResetAt = Time.realtimeSinceStartupAsDouble + .65;
        ClearRoute();
        ClearPreview();
        scanning = false;
    }

    private void ResetBetweenPhases()
    {
        if (active >= 0) throw new InvalidOperationException("A phase cannot end during an active manipulation.");
        foreach (Block block in blocks)
        {
            block.Object.transform.SetPositionAndRotation(block.Start,block.PreparedRotation);
            block.Collider.enabled = true;
            block.ResetAt = double.PositiveInfinity;
        }
        scanning = false;
        motionHistory = false;
        ClearRoute();
        ClearPreview();
    }

    private void SetLayout(int next)
    {
        long started = Stopwatch.GetTimestamp();
        geometry.Build(next,geometrySeed);
        geometryBuildMs = (Stopwatch.GetTimestamp()-started)*TickMs;
        geometryLog?.WriteLine(geometry.CaptureSnapshot());
        geometryLog?.Flush();
        layout = next;
        var shapes=geometry.Root.GetComponentsInChildren<Collider>();
        var bounds=new List<Bounds>();
        foreach(var shape in shapes)
            if(shape.enabled && shape.gameObject.activeInHierarchy && shape.name.StartsWith("Clearance obstacle ",StringComparison.Ordinal))
                bounds.Add(shape.bounds);
        obstacleBounds=bounds.ToArray();
        transitionFrames = 2;
    }

    private void NextPhase(string reason)
    {
        if (active >= 0) throw new InvalidOperationException("Refusing to interrupt a held shape.");
        if (phase >= 0) { phaseEndReasons[phase]=reason; Event("phase_end"); }
        else Event("practice_end");
        ResetBetweenPhases();
        phase++;
        practice = false;
        if (phase == Parts) { Finish(); return; }
        int nextLayout = phase / 5;
        condition=Orders[(selectedOrder+nextLayout)%10,phase%5];
        serviceMode=2;policy.Reset();model.Reset();fineAvailable=false;lastFineWork=0;
        budget=candidates.Length+S05ClearancePlanner.CandidateCount(serviceMode);
        if (nextLayout != layout) SetLayout(nextLayout);
        phaseTimeoutNoted = false;
        phaseStarted = Time.realtimeSinceStartupAsDouble;
        feedbackUntil = 0;
        Event("phase_start");
    }

    private void FlushPrevious()
    {
        if (pendingRow == null || frames == null) return;
        double interval = Time.unscaledDeltaTime*1000d;
        lastObservedInterval=(float)interval;
        long logging = Stopwatch.GetTimestamp();
        frames.WriteLine(pendingRow + "," + interval.ToString("F5",Invariant) + "," + previousLogMs.ToString("F5",Invariant));
        pendingRow = null;
        if (pendingHeld && !pendingPractice && pendingPhase >= 0 && pendingPhase < Parts)
            phaseHeldSeconds[pendingPhase] += interval/1000d;
        frameRows++;
        sumIntervals += interval;
        if (interval > 18) over18++;
        if (interval > 25) over25++;
        if (frameRows%60 == 0) { frames.Flush(); events.Flush(); }
        previousLogMs = (Stopwatch.GetTimestamp()-logging)*TickMs;
    }

    private void Update()
    {
        if (!ready) return;
        FlushPrevious();
        if (!running || complete) return;
        double now = Time.realtimeSinceStartupAsDouble;
        bool resetting = false;
        foreach (Block block in blocks)
        {
            if (now >= block.ResetAt)
            {
                block.Object.transform.SetPositionAndRotation(block.Start,block.PreparedRotation);
                block.ResetAt = double.PositiveInfinity;
                block.Collider.enabled = true;
                Event("reset",Array.IndexOf(blocks,block));
            }
            if (!double.IsPositiveInfinity(block.ResetAt)) resetting=true;
            if (block.Held) block.Object.transform.rotation=block.PreparedRotation;
        }
        if (practice)
        {
            startButton.SetActive(practiceReady && active < 0 && !resetting);
            startLabel.text = "START\nRECORDING";
        }
        else
        {
            bool timedOut = now-phaseStarted >= PhaseTimeout;
            if (timedOut && !phaseTimeoutNoted) { phaseTimeoutNoted=true; Event("phase_timeout_pending"); }
            if (active < 0 && !resetting && (PhaseSatisfied(phase) || timedOut))
                NextPhase(PhaseSatisfied(phase) ? "criteria_met" : "timeout_incomplete");
        }
        if (!complete && now >= nextStatus)
        {
            nextStatus = now+.20;
            instruction.text = practice ? "PRACTICE - place A, B and C once.\nTURN before grab; wrist rotation is locked." :
                $"Part {phase+1}/15 - move each shape; follow the sampled route when shown.\nHeld time {phaseHeldSeconds[phase]:F1}/{RequiredHeldSeconds:F0} s; attempts {phaseAttempts[phase]}/{minimumAttempts}.";
            if (now < feedbackUntil) feedback.text=feedbackMessage;
            else if (active >= 0)
            {
                Block held=blocks[active];
                Vector3 error=board.InverseTransformDirection(held.Object.transform.position-held.Target);
                float mm=new Vector2(error.x,error.z).magnitude*1000;
                float angle=Quaternion.Angle(held.PreparedRotation,held.TargetRotation);
                feedback.text=$"{(char)('A'+active)}: position {mm:F0}/65 mm; arrow {angle:F0}/20 deg.\n" +
                    (angle>20 ? "Release, use TURN, then grab again." : "Follow the outline and lower the shape to place.");
            }
            else if (practice) feedback.text=practiceReady ? "Practice complete. Press START RECORDING." :
                $"Placed: A {(practicePlaced[0]?"yes":"no")}, B {(practicePlaced[1]?"yes":"no")}, C {(practicePlaced[2]?"yes":"no")}. B needs 45 deg; C needs 90 deg.";
            else feedback.text=$"Shapes attempted: A {(phaseShapeAttempts[phase,0]>0?"yes":"no")}, B {(phaseShapeAttempts[phase,1]>0?"yes":"no")}, C {(phaseShapeAttempts[phase,2]>0?"yes":"no")}.\nKeep moving held shapes until the progress completes.";
        }
    }

    private void BeginScan(Vector3 desired, Quaternion rotation, Block block, double now)
    {
        scanDesired = desired;
        scanRotation = rotation;
        scanTime = now;
        scanFrame = Time.frameCount;
        scanGrab = block.Grab;
        cursor = 0;
        haveBest = false;
        bestScore = float.PositiveInfinity;
        scanning = true;
    }

    private int Search(Block block, int id, Vector3 desired, Quaternion rotation, double now,
        out int queries, out bool completed)
    {
        if (!scanning) BeginScan(desired,rotation,block,now);
        queries = 0;
        completed = false;
        int executed = 0;
        while (executed < budget && cursor < candidates.Length)
        {
            Candidate candidate = candidates[cursor];
            // Exact lower-bound pruning for the declared distance/rotation/margin objective.
            if (haveBest && candidate.LowerScore > bestScore) break;
            cursor++;
            executed++;
            Vector3 position = scanDesired + board.right*candidate.Offset.x + board.forward*candidate.Offset.y;
            Quaternion orientation = Quaternion.AngleAxis(candidate.QuarterTurn*45,board.up)*scanRotation;
            if (!geometry.TryLanding(position,Sizes[id],orientation,block.Collider,out Vector3 landing,ref queries)) continue;
            float margin = geometry.InflationClearance(landing,Sizes[id],orientation,block.Collider,ref queries);
            float score = candidate.LowerScore + 3f*Mathf.Pow(S04ClearanceGeometry.DesiredMargin-margin,2);
            if (score < bestScore)
            {
                bestScore = score;
                bestPosition = landing;
                bestRotation = orientation;
                bestMargin = margin;
                haveBest = true;
            }
        }
        if (cursor == candidates.Length || (haveBest && candidates[cursor].LowerScore > bestScore))
        {
            completed = true;
            scanning = false;
            if (haveBest && scanGrab == block.Grab)
            {
                preview = true;
                previewPosition = bestPosition;
                previewRotation = bestRotation;
                previewMargin = bestMargin;
                previewTime = scanTime;
                previewFrame = scanFrame;
                previewGrab = scanGrab;
            }
            else ClearPreview();
        }
        return executed;
    }

    private void LateUpdate()
    {
        if (!ready || !running || complete) return;
        double now = Time.realtimeSinceStartupAsDouble;
        int id = active;
        long featureStartedTicks=Stopwatch.GetTimestamp();
        Block block = id >= 0 ? blocks[id] : null;
        if (block != null) block.Object.transform.rotation=block.PreparedRotation;
        Vector3 desired = block != null ? block.Object.transform.position : Vector3.zero;
        Quaternion rotation = block != null ? block.PreparedRotation : board.rotation;
        int featureQueries = 0, protectedQueries = 0, searchQueries = 0, executed = 0;
        bool completed = false, invalidated = false, projectionValid = false;
        long timer = Stopwatch.GetTimestamp();
        int nearby = block != null ? geometry.NearbyObstacles(desired,block.Collider,ref featureQueries) : 0;
        double dt = now-lastSampleTime;
        Camera viewer = Camera.main;
        float speed = motionHistory && dt > 0 && block != null ? Vector3.Distance(desired,lastPosition)/(float)dt : 0;
        float headSpeed = motionHistory && dt > 0 ? Vector3.Distance(viewer.transform.position,lastHead)/(float)dt : 0;
        float headAngular = motionHistory && dt > 0 ? Quaternion.Angle(viewer.transform.rotation,lastHeadRotation)/(float)dt : 0;
        Vector3 velocity=motionHistory && dt>0 && block!=null ? Vector3.ProjectOnPlane((desired-lastPosition)/(float)dt,board.up) : Vector3.zero;
        if(block!=null) filteredVelocity=Vector3.Lerp(filteredVelocity,velocity,.25f); else filteredVelocity=Vector3.zero;
        Vector3 ahead=Vector3.ClampMagnitude(filteredVelocity*LookAheadSeconds,MaximumLookAheadDistance);
        predictedPosition=desired+ahead;
        nearestCurrent=nearestAhead=1;
        aheadObstacles=0;
        foreach(Bounds bounds in obstacleBounds)
        {
            Vector3 here=desired,next=predictedPosition;
            here.y=next.y=bounds.center.y;
            nearestCurrent=Mathf.Min(nearestCurrent,Vector3.Distance(here,bounds.ClosestPoint(here)));
            nearestAhead=Mathf.Min(nearestAhead,Vector3.Distance(next,bounds.ClosestPoint(next)));
            if(Vector3.Distance(next,bounds.ClosestPoint(next))<.22f) aheadObstacles++;
        }
        Vector3 localPose=board.InverseTransformPoint(desired),localVelocity=board.InverseTransformDirection(filteredVelocity),localPredicted=board.InverseTransformPoint(predictedPosition);
        lastPosition=desired; lastHead=viewer.transform.position; lastHeadRotation=viewer.transform.rotation;
        lastSampleTime=now; motionHistory=true;
        double featureMs = (Stopwatch.GetTimestamp()-timer)*TickMs;
        timer=Stopwatch.GetTimestamp();
        Physics.SyncTransforms();
        // A cached recommendation is revalidated, even when the optional search is capped.
        Vector3 currentLanding=desired;
        if (block != null)
        {
            projectionValid=geometry.TryLanding(desired,Sizes[id],rotation,block.Collider,out currentLanding,ref protectedQueries);
            if (preview && (previewGrab != block.Grab || !geometry.TryLanding(previewPosition,Sizes[id],previewRotation,
                block.Collider,out _,ref protectedQueries))) { ClearPreview(); invalidated=true; }
        }
        double protectedMs=(Stopwatch.GetTimestamp()-timer)*TickMs;
        long featureCutoffTicks=Stopwatch.GetTimestamp();
        bool forecastValid=false,cutThisFrame=false,inputPastAvailable=fineAvailable;
        float inputPastWork=fineAvailable?lastFineWork:0,inputPastInterval=fineAvailable?lastObservedInterval:0;
        double forecastH1=double.NaN,forecastH5=double.NaN,inferenceMs=0;
        long inferenceStart=0,inferenceEnd=0,decisionStart=Stopwatch.GetTimestamp();
        if(block!=null)
        {
            Vector3 inputSize=Sizes[id];float inputYaw=(Quaternion.Inverse(board.rotation)*rotation).eulerAngles.y;
            float[] values={2,8,577,inputSize.x,inputSize.y,inputSize.z,localPose.x,localPose.y,localPose.z,inputYaw,
                localVelocity.x,localVelocity.z,localPredicted.x,localPredicted.z,speed,headSpeed,headAngular,
                nearby,geometry.TriangleCount,geometry.ObstacleCount,nearestCurrent,nearestAhead,aheadObstacles,
                projectionValid?1:0,(float)(now-block.GrabTime)};
            Array.Copy(values,modelFeatures,25);
            // Forecast only clean fine-service histories. After a cut, retain coarse service until release.
            if(!practice && condition!=0 && condition!=2 && !policy.Coarse)
            {
                inferenceStart=Stopwatch.GetTimestamp();
                model.Predict(modelFeatures,inputPastWork,inputPastInterval,inputPastAvailable,out forecastH1,out forecastH5);
                inferenceEnd=Stopwatch.GetTimestamp();inferenceMs=(inferenceEnd-inferenceStart)*TickMs;forecastValid=true;
            }
            if(!practice && policy.Decide(condition,inputPastAvailable,inputPastWork,forecastValid,forecastH5,model.ThresholdH5))
            {
                cutThisFrame=true;if(policy.Cause=="predictive")predictiveCuts++;else reactiveCuts++;
                Event("service_cut_"+policy.Cause,id);
            }
            serviceMode=policy.Coarse?1:2;
        }
        double decisionMs=(Stopwatch.GetTimestamp()-decisionStart)*TickMs;
        timer=Stopwatch.GetTimestamp();
        long thisJob=block!=null ? ++jobId : 0;
        int landingExecuted=0,routeQueries=0;
        double landingMs=0,routeMs=0;
        routeResult=default;
        if (block != null)
        {
            // Finish the exact landing search in this frame; no candidate quota.
            budget=candidates.Length+S05ClearancePlanner.CandidateCount(serviceMode);
            landingExecuted=Search(block,id,desired,rotation,now,out searchQueries,out completed);
            landingMs=(Stopwatch.GetTimestamp()-timer)*TickMs;
            executed=landingExecuted;
            if(serviceMode>0)
            {
                long routeStart=Stopwatch.GetTimestamp();
                routeResult=planner.Plan(geometry,desired,predictedPosition,Sizes[id],rotation,block.Collider,
                    projectionValid,currentLanding,serviceMode,ref routeQueries);
                routeMs=(Stopwatch.GetTimestamp()-routeStart)*TickMs;
                routeJobs++;if(routeResult.Feasible)routeFeasibleJobs++;if(routeResult.EmergencyCutoff)emergencyJobs++;
                executed+=routeResult.EvaluatedCandidates;
                searchQueries+=routeQueries;
            }
        }
        else { scanning=false;ClearPreview(); }
        long jobEndTicks=Stopwatch.GetTimestamp();
        double searchMs=(jobEndTicks-timer)*TickMs;
        fineAvailable=block!=null && serviceMode==2;
        if(fineAvailable)lastFineWork=(float)searchMs;
        double displayedAt=Time.realtimeSinceStartupAsDouble;
        // Only complete, physically valid recommendations are shown. Old feasible
        // recommendations retain their input timestamp; age is not reset by redraw.
        if (preview && block != null)
        {
            marker.transform.SetPositionAndRotation(previewPosition-board.up*(Sizes[id].y*.5f-.002f),previewRotation);
            marker.transform.localScale=new Vector3(Sizes[id].x,.003f,Sizes[id].z);
            markerMaterial.color=displayedAt-previewTime<=.15 ? new Color(.15f,1,.25f) : new Color(1,.65f,.1f);
            marker.SetActive(true);
        }
        else marker.SetActive(false);
        routeVisible=block!=null && serviceMode>0 && routeResult.Feasible && routeResult.Complete;
        if(routeVisible)
        {
            routeLine.positionCount=routeResult.PathCount;
            for(int step=0;step<routeResult.PathCount;step++) routeLine.SetPosition(step,routeResult.Path[step]+board.up*.008f);
            routeLine.enabled=true;
        }
        else ClearRoute();
        if (!practice)
        {
            phaseFrames[phase]++; phaseCandidates[phase]+=executed;
            if (executed>0) phaseSearchFrames[phase]++;
        }
        pendingPhase=phase; pendingPractice=practice; pendingHeld=block!=null;
        Vector3 size=block!=null ? Sizes[id] : Vector3.zero;
        Vector3 target=block!=null ? block.Target : Vector3.zero;
        float yaw=(Quaternion.Inverse(board.rotation)*rotation).eulerAngles.y;
        string age=preview ? ((displayedAt-previewTime)*1000).ToString("F4",Invariant) : "";
        string ageFrames=preview ? (Time.frameCount-previewFrame).ToString(Invariant) : "";
        string distance=preview ? (Vector3.Distance(previewPosition,desired)*1000).ToString("F4",Invariant) : "";
        float previewYaw=preview ? (Quaternion.Inverse(board.rotation)*previewRotation).eulerAngles.y : 0;
        pendingRow=FormattableString.Invariant($"{session},{Protocol},{(Smoke?1:0)},{phase},{(practice?1:0)},{layout},{budget},{now-phaseStarted:F6},{now:F6},{Time.frameCount},{(block!=null ? ((char)('A'+id)).ToString() : "")},{(block!=null ? block.Grab : 0)},{(block!=null?1:0)},{desired.x:F5},{desired.y:F5},{desired.z:F5},{yaw:F3},{target.x:F5},{target.y:F5},{target.z:F5},{size.x:F4},{size.y:F4},{size.z:F4},{speed:F4},{headSpeed:F4},{headAngular:F4},{nearby},{geometry.TriangleCount},{geometry.ObstacleCount},{(transitionFrames>0?1:0)},{geometryBuildMs:F4},{featureMs:F5},{protectedMs:F5},{searchMs:F5},{(block!=null?budget:0)},{executed},{featureQueries+protectedQueries+searchQueries},{(completed?1:0)},{cursor},{candidates.Length},{(preview?1:0)},{age},{ageFrames},{distance},{(preview ? previewMargin*1000 : 0):F3},{(invalidated?1:0)},{geometry.SaturatedQueries},{(projectionValid?1:0)},{featureQueries},{protectedQueries},{searchQueries},{(block!=null ? now-block.GrabTime : 0):F5},{(preview ? previewPosition.x : 0):F5},{(preview ? previewPosition.y : 0):F5},{(preview ? previewPosition.z : 0):F5},{previewYaw:F3},{(block!=null?id*45:0)}");
        bool referenceComplete=block!=null && completed && (serviceMode==0 || routeResult.Complete);
        pendingRow+=FormattableString.Invariant($",{serviceMode},{Services[serviceMode]},{S05BuildProbe.Flags},{(Debug.isDebugBuild?1:0)},{thisJob},{featureStartedTicks},{featureCutoffTicks},{timer},{jobEndTicks},{landingExecuted},{landingMs:F6},{routeResult.EvaluatedCandidates},{routeQueries},{routeMs:F6},{(referenceComplete?1:0)},{(routeResult.EmergencyCutoff?1:0)},{S05ClearancePlanner.Samples(serviceMode)},{S05ClearancePlanner.CandidateCount(serviceMode)},{routeResult.UniqueSamples},{routeResult.CacheHits},{routeResult.PrunedCandidates},{(routeResult.Feasible?1:0)},{(routeVisible?1:0)},{routeResult.PathCount},{filteredVelocity.x:F6},{filteredVelocity.y:F6},{filteredVelocity.z:F6},{predictedPosition.x:F6},{predictedPosition.y:F6},{predictedPosition.z:F6},{nearestCurrent:F6},{nearestAhead:F6},{aheadObstacles},{LookAheadSeconds:F3},{MaximumLookAheadDistance:F3}");
        pendingRow+=FormattableString.Invariant($",{localPose.x:F6},{localPose.y:F6},{localPose.z:F6},{localVelocity.x:F6},{localVelocity.z:F6},{localPredicted.x:F6},{localPredicted.z:F6}");
        string featureText=block!=null?FeatureText(modelFeatures):"";
        pendingRow+=FormattableString.Invariant($",{Conditions[condition]},{selectedOrder},{(forecastValid?1:0)},{forecastH1:F6},{forecastH5:F6},{inferenceMs:F6},{decisionMs:F6},{inferenceStart},{inferenceEnd},{(cutThisFrame?1:0)},{policy.Cause},{(policy.Coarse?1:0)},{(inputPastAvailable?1:0)},{inputPastWork:R},{inputPastInterval:R},{featureText}");
        transitionFrames=Math.Max(0,transitionFrames-1);
    }

    private static string FeatureText(float[] values)
    {
        var text=new System.Text.StringBuilder(250);
        for(int i=0;i<values.Length;i++){if(i>0)text.Append(';');text.Append(values[i].ToString("R",Invariant));}
        return text.ToString();
    }
    public void CycleOrder()
    {
        if(running)return;selectedOrder=(selectedOrder+1)%10;
        if(orderLabel!=null)orderLabel.text="ORDER "+(selectedOrder+1)+" / 10";
        Event("order_selected");
    }
    private void ClearRoute() { routeVisible=false; if(routeLine!=null)routeLine.enabled=false; }

    private void ClearPreview() { preview=false; if (marker!=null) marker.SetActive(false); }

    private void Event(string name,int id=-1,string input="",bool valid=false,bool goal=false,bool used=false,double validationMs=0,ReleaseRecord release=null)
    {
        if (events==null) return;
        Block block=id>=0 ? blocks[id] : null;
        Vector3 position=block!=null ? block.Object.transform.position : Vector3.zero;
        float yaw=block!=null ? (Quaternion.Inverse(board.rotation)*Upright(block.Object.transform.rotation)).eulerAngles.y : 0;
        string detail = new string(',',27);
        if (release != null)
        {
            float rawYaw=(Quaternion.Inverse(board.rotation)*release.RawRotation).eulerAngles.y;
            float scoredYaw=(Quaternion.Inverse(board.rotation)*release.ScoredRotation).eulerAngles.y;
            Vector3 raw=release.Raw, rawLanding=release.RawLanding, scored=release.Scored;
            Quaternion rq=release.RawRotation,sq=release.ScoredRotation;
            detail=FormattableString.Invariant($"{raw.x:F6},{raw.y:F6},{raw.z:F6},{rawYaw:F4},{rq.x:F6},{rq.y:F6},{rq.z:F6},{rq.w:F6},{rawLanding.x:F6},{rawLanding.y:F6},{rawLanding.z:F6},{(release.RawValid?1:0)},{(release.RawGoal?1:0)},{scored.x:F6},{scored.y:F6},{scored.z:F6},{scoredYaw:F4},{sq.x:F6},{sq.y:F6},{sq.z:F6},{sq.w:F6},{release.PositionError*1000:F4},{release.OrientationError:F4},{release.HeightError*1000:F4},{(release.PositionOK?1:0)},{(release.OrientationOK?1:0)},{(release.HeightOK?1:0)},{release.Reason}");
        }
        bool recordingPhase=phase>=0 && phase<Parts;
        string progress=recordingPhase ? FormattableString.Invariant($"{phaseAttempts[phase]},{phaseHeldSeconds[phase]:F6},{(PhaseSatisfied(phase)?1:0)}") : ",,";
        events.WriteLine(FormattableString.Invariant($"{session},{Time.realtimeSinceStartupAsDouble:F6},{Time.frameCount},{name},{phase},{(practice?1:0)},{layout},{budget},{(block!=null ? ((char)('A'+id)).ToString() : "")},{(block!=null ? block.Grab : 0)},{input},{position.x:F5},{position.y:F5},{position.z:F5},{yaw:F3},{(valid?1:0)},{(goal?1:0)},{(used?1:0)},{validationMs:F5},{placed},{misses},{boundaryCancelled},{detail},{progress},{Conditions[condition]},{selectedOrder},{serviceMode},{(policy.Coarse?1:0)}"));
    }

    private void Finish()
    {
        Event("complete");
        complete=true;
        instruction.text="Qualification saved.\nYou can close the app.";
        ClearRoute();
        feedback.text="Saved frames, events, geometry and summary.";
        foreach (Block block in blocks) block.Object.SetActive(false);
        bool covered=true;
        for (int part=0;part<Parts;part++) covered &= phaseEndReasons[part]=="criteria_met";
        string[] heldText=new string[Parts];
        for (int part=0;part<Parts;part++) heldText[part]=phaseHeldSeconds[part].ToString("F6",Invariant);
        string[] descriptions={
            "protocol="+Protocol,"session_id="+session,"status=complete","geometry_source=authored_mesh_and_collider_proxies",
            "live_spatial_mapping=false","learned_model=TCN","editor_smoke="+(Smoke?1:0),"geometry_seed="+geometrySeed,
            "grid="+searchGrid,"candidate_total="+candidates.Length,"candidate_budgets=uncapped_reference",
            "stopwatch_frequency_hz="+Stopwatch.Frequency,
            "native_build_flags="+S05BuildProbe.Flags,"native_debug_macro="+S05BuildProbe.DebugMacro.ToString().ToLowerInvariant(),
            "native_ndebug_macro="+S05BuildProbe.NDebugMacro.ToString().ToLowerInvariant(),"native_arm64_macro="+S05BuildProbe.Arm64Macro.ToString().ToLowerInvariant(),
            "unity_development_build="+Debug.isDebugBuild.ToString().ToLowerInvariant(),
            "services=route_fine_uncapped;route_coarse_uncapped",
            "conditions="+string.Join(";",Conditions),"selected_order="+selectedOrder,
            "control_policy=one_fine_to_coarse_cut_per_grab_until_release_then_reset",
            "model_history=clean_fine_prefix_only_no_forecast_after_coarse_cut",
            "forecast_accuracy_reference=fixed_fine_shadow_only_coarse_targets_are_censored",
            "model_sha256="+model.ModelSha,"source_candidate_sha256="+model.SourceCandidateSha,
            "model_parity_cases="+model.ParityCases,"model_parity_max_error_ms="+model.ParityMaxErrorMs.ToString("R",Invariant),
            "model_startup_ms="+model.StartupMs.ToString("R",Invariant),"inference_calls="+model.Calls,
            "inference_total_ms="+model.TotalMs.ToString("R",Invariant),"predictive_threshold_h5_ms="+model.ThresholdH5.ToString("R",Invariant),
            "reactive_threshold_ms=5","reactive_cuts="+reactiveCuts,"predictive_cuts="+predictiveCuts,
            "route_endpoint_grids=12;24","route_path_samples=4;8","route_horizon_s=0.25","route_max_horizon_m=0.12",
            "route_jobs="+routeJobs,"route_feasible_jobs="+routeFeasibleJobs,"route_emergency_jobs="+emergencyJobs,
            "route_emergency_wall_ms="+S05ClearancePlanner.EmergencyWallMs,"route_sampling_not_continuous_collision_guarantee=true",
            "forecast_targets_frames=1;5","feature_cutoff=after_causal_features_and_protected_validation_before_reference_job",
            "predictor_features_exclude=phase;elapsed_phase_s;future_labels;target_work;job_end_timing;scan_result",
            "job_reference=exact_landing_plus_optional_sampled_route_search_with_exact_pruning_and_per_job_sample_cache",
            "control_layout=turn_buttons_75mm_below_table_start_button_160mm_below_table_in_front_of_edge",
            "phases=15","phase_policy=minimum_held_time_and_attempts_and_each_shape_between_attempts",
            "minimum_held_seconds="+RequiredHeldSeconds.ToString(Invariant),"minimum_attempts="+minimumAttempts,
            "phase_timeout_seconds="+PhaseTimeout.ToString(Invariant),"practice_policy=self_paced_each_shape_success_then_explicit_start",
            "recording_coverage_complete="+covered.ToString().ToLowerInvariant(),"phase_end_reasons="+string.Join(";",phaseEndReasons),
            "phase_held_seconds="+string.Join(";",heldText),"phase_attempt_counts="+string.Join(";",phaseAttempts),
            "phase_search_frame_counts="+string.Join(";",phaseSearchFrames),"rotation_policy=TURN_before_grab_fixed_during_translation",
            "raw_correct_landing_has_priority_over_cached_preview=true","release_scoring_pose_and_reason_logged=true",
            "frames="+frameRows,"average_fps="+(1000*frameRows/Math.Max(1,sumIntervals)).ToString("F3",Invariant),
            "frames_over18_ms="+over18,"frames_over25_ms="+over25,"placed="+placed,"misses="+misses,
            "boundary_cancelled="+boundaryCancelled,"buffer_saturations="+geometry.SaturatedQueries,
            "phase_frame_counts="+string.Join(";",phaseFrames),"phase_candidate_counts="+string.Join(";",phaseCandidates),
            "search_objective=horizontal_position_error_squared_plus_rotation_penalty_plus_3_times_clearance_deficit_squared",
            "clearance=conservative_horizontal_box_inflation_4_steps_to_40mm",
            "support=nine_footprint_samples_normal_dot_at_least_0.97_height_spread_at_most_3.5mm",
            "frame_interval=following_Unity_unscaled_delta_not_motion_to_photon",
            "preview_age=age_of_pose_sample_used_for_recommendation_not_display_latency",
            "preview_to_desired_mm=assistance_displacement_in_3D_not_ground_truth_solution_error",
            "all_transition_frames_retained=true","device_portal_preview=not_automatically_observable"
        };
        PlayerPrefs.SetInt(OrderKey,(selectedOrder+1)%10);PlayerPrefs.Save();
        File.WriteAllLines(stem+"_summary.txt",descriptions);
        frames.Flush(); events.Flush(); geometryLog.Flush();
        frames.Dispose(); events.Dispose(); geometryLog.Dispose(); frames=null; events=null; geometryLog=null;
        Debug.Log("[Clearance TCN] COMPLETE. Four files: "+stem,this);
    }

    private void OnApplicationPause(bool paused) { Event(paused?"application_pause":"application_resume"); frames?.Flush(); events?.Flush(); geometryLog?.Flush(); }
    private void OnApplicationFocus(bool focused) { Event(focused?"focus_gained":"focus_lost"); }
    private void OnDestroy()
    {
        frames?.Dispose(); events?.Dispose(); geometryLog?.Dispose();
        geometry?.Dispose();
        foreach (Material material in materials) if (material!=null) Destroy(material);
    }

#if UNITY_EDITOR
    private bool editorRegressionChecked;
    public void EditorDriveSmoke()
    {
        if (!ready || complete) return;
        if (!editorRegressionChecked)
        {
            StartQualification();
            double saved=phaseStarted;
            phaseStarted=Time.realtimeSinceStartupAsDouble-1000;
            Update();
            if (!practice || phase!=-1) throw new InvalidOperationException("Practice advanced without explicit recording start.");
            phaseStarted=saved;
            if (UseCachedLanding(true,true,true,0,0,0)) throw new InvalidOperationException("Cached preview replaced a correct raw landing.");
            if (!UseCachedLanding(false,true,true,.01f,0,.02)) throw new InvalidOperationException("Valid nearby cached assistance was lost.");
            if (UseCachedLanding(false,true,true,.01f,0,.20)) throw new InvalidOperationException("Stale cached assistance was accepted.");
            // Wrong angular and positional poses must be rejected independently.
            Block probe=blocks[1];
            if (GoalAt(probe,probe.Target,probe.Target,board.rotation,true,out _,out _,out _) ||
                GoalAt(probe,probe.Target+board.right*.10f,probe.Target+board.right*.10f,probe.TargetRotation,true,out _,out _,out _))
                throw new InvalidOperationException("Release error criteria failed.");
            editorRegressionChecked=true;
        }
        double now=Time.realtimeSinceStartupAsDouble;
        if (active<0)
        {
            if (practiceReady && practice)
            {
                StartQualification();
                if (practice) return;
                // Idle wall time must not satisfy a recording phase.
                double saved=phaseStarted;
                phaseStarted=now-RequiredHeldSeconds-1;
                Update();
                if (phase!=0 || PhaseSatisfied(0)) throw new InvalidOperationException("Idle time advanced a recording phase.");
                phaseStarted=saved;
            }
            if (!practice && (PhaseSatisfied(phase) || phaseTimeoutNoted)) return;
            int id=editorNextBlock%3;
            if (!double.IsPositiveInfinity(blocks[id].ResetAt)) return;
            while (blocks[id].TurnSteps != id) RotateBlock(id);
            blocks[id].Manipulator.OnManipulationStarted.Invoke(new ManipulationEventData { ManipulationSource=blocks[id].Object });
            editorGrabStarted=now;
        }
        if (active<0) return;
        Block block=blocks[active];
        int partBefore=phase;
        double savedStart=phaseStarted;
        bool savedTimeoutNoted=phaseTimeoutNoted;
        phaseTimeoutNoted=true;
        phaseStarted=now-PhaseTimeout-1;
        Update();
        phaseStarted=savedStart;
        phaseTimeoutNoted=savedTimeoutNoted;
        if (phase!=partBefore || !block.Held) throw new InvalidOperationException("Timed phase interrupted an active grab.");
        // Simulate unwanted wrist yaw; the task must restore the prepared orientation.
        block.Object.transform.rotation=block.PreparedRotation*Quaternion.Euler(0,17,0);
        Update();
        if (Quaternion.Angle(block.Object.transform.rotation,block.PreparedRotation)>.01f)
            throw new InvalidOperationException("Prepared orientation was not retained during movement.");
        float t=Mathf.Clamp01((float)((now-editorGrabStarted)/.60));
        block.Object.transform.SetPositionAndRotation(Vector3.Lerp(block.Start,block.Target,t)+board.up*(.07f*Mathf.Sin(t*Mathf.PI)),block.PreparedRotation);
        if (t>=1)
        {
            block.Manipulator.OnManipulationEnded.Invoke(new ManipulationEventData { ManipulationSource=block.Object });
            editorNextBlock++;
        }
    }


#endif
}
