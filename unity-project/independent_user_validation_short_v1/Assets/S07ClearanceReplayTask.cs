using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using UnityEngine;
using Microsoft.MixedReality.Toolkit.Input;
using Stopwatch=System.Diagnostics.Stopwatch;

/// <summary>Fixed, frame-indexed engineering replay. All control timings are measured anew.</summary>
public sealed class S07ClearanceReplayTask:MonoBehaviour
{
    [SerializeField] private Material baseMaterial;
    private S07ReplayData.Pack pack;private S06TcnRuntime model;private S04ClearanceGeometry geometry;
    private readonly S05ClearancePlanner planner=new S05ClearancePlanner();private readonly S07LandingSearch landing=new S07LandingSearch();
    private readonly List<Material> materials=new List<Material>();
    private readonly Transform[] blocks=new Transform[3];private readonly Collider[] colliders=new Collider[3];
    private readonly List<S07ReplayCalibration.Observation> calibration=new List<S07ReplayCalibration.Observation>();
    private S07ReplayCalibration.Frozen frozen;
    public const string UiVersion="s07_ui_v4_forward_controls";
    private Transform uiRoot;
    private Renderer roomTable;private float tableHeightOffset;
    private readonly List<GameObject> heightButtons=new List<GameObject>();
    private Transform board,marker;private LineRenderer line;private TextMesh status,startText;private GameObject startButton;
    private StreamWriter frames,runs,events;private string stem,session,packSha;
    private bool ready,running,complete,failed,needsNext,coarse,pastAvailable,havePreview;
    private int scheduleIndex=-1,poseIndex,serial=-1,warmupClips,totalRows,totalRuns,calibrationRows,evaluationRows,totalCuts;
    private int pendingPose,pendingSerial,pendingMode;private double pendingWork,lastWork,lastInterval;
    private string pending,pendingStage,cutCause="";private double settleUntil,warmupStarted,previousLogMs,nextStatus;
    private long freezeTicks;private S07ReplayData.Run current;private S07ReplayData.Trace trace;
    private readonly float[] currentFeatures=new float[25];private Bounds[] obstacleBounds=Array.Empty<Bounds>();
    private Vector3 previewPosition;private Quaternion previewRotation;
    private int runRows,runOver18,runOver25,runCoarse,runCuts,projectionMismatches;private double runInterval,runSource,runCoarseSource,runCoarseWall;
    private double runInference;private int runCalls;
    private static readonly double TickMs=1000d/Stopwatch.Frequency;
    private int savedVsync,savedTarget;private bool editorRateChanged,savedBackground;
    public int LoggedRows=>totalRows;
    public bool IsReady=>ready;public bool IsRunning=>running;
    public bool IsComplete=>complete;public bool HasFailed=>failed;public string LogStem=>stem;
    public static bool EditorSmoke
    {
        get
        {
#if UNITY_EDITOR
            return UnityEditor.SessionState.GetBool("S07ReplaySmoke",false);
#else
            return false;
#endif
        }
    }
    private void Awake()
    {
        if(EditorSmoke){savedVsync=QualitySettings.vSyncCount;savedTarget=Application.targetFrameRate;savedBackground=Application.runInBackground;Application.runInBackground=true;QualitySettings.vSyncCount=0;Application.targetFrameRate=-1;editorRateChanged=true;}
    }
    private IEnumerator Start()
    {
        // MRTK/XR can update the camera origin after Awake. Create the visible
        // controls first, then place the board from the tracked camera at Start.
        int waiting=0;while(Camera.main==null && waiting++<120)yield return null;
        if(Camera.main==null){StartupFailed(new InvalidOperationException("Main camera missing."));yield break;}
        try { BuildControls(Camera.main); }
        catch(Exception error){StartupFailed(error);}
        if(failed)yield break;
        yield return null;
        yield return null;
        InitializeReplay();
        if(ready && !failed && EditorSmoke)
        {
            VerifyReadyControls();
            startButton.GetComponent<S07ReplayAction>().OnPointerClicked(new MixedRealityPointerEventData(UnityEngine.EventSystems.EventSystem.current));
            if(!running)StartupFailed(new InvalidOperationException("Replay start pointer handler did not begin recording."));
        }
    }
    private void BuildControls(Camera viewer)
    {
        uiRoot=new GameObject("S07 forward replay controls").transform;
        uiRoot.SetParent(viewer.transform,false);uiRoot.localPosition=new Vector3(0,0,.80f);
        var panel=ControlCube("Replay control panel",new Vector3(0,.035f,.025f),new Vector3(.62f,.36f,.012f),new Color(.025f,.045f,.07f));
        panel.GetComponent<Collider>().enabled=false;
        panel.GetComponent<Renderer>().enabled=false;
        status=Label("Replay status",new Vector3(0,.12f,0),.0055f,uiRoot);
        status.text="S07 REPLAY v4\nINITIALISING - PLEASE WAIT";
        startButton=ControlCube("START REPLAY",new Vector3(0,.015f,-.01f),new Vector3(.30f,.075f,.025f),new Color(.07f,.25f,.42f));
        startButton.AddComponent<NearInteractionTouchableVolume>();startButton.AddComponent<S07ReplayAction>().owner=this;
        startText=Label("Start replay label",new Vector3(0,.015f,-.028f),.0065f,uiRoot);
        startText.text="START REPLAY";startText.transform.SetParent(startButton.transform,true);
        startButton.SetActive(false);
        for(int i=0;i<2;i++)
        {
            float x=i==0?-.15f:.15f;string title=i==0?"TABLE DOWN":"TABLE UP";
            var button=ControlCube(title,new Vector3(x,-.085f,-.01f),new Vector3(.24f,.065f,.025f),new Color(.10f,.20f,.28f));
            button.AddComponent<NearInteractionTouchableVolume>();var action=button.AddComponent<S07ReplayAction>();action.owner=this;action.heightStep=i==0?-.10f:.10f;
            var label=Label(title+" label",new Vector3(x,-.085f,-.028f),.0055f,uiRoot);label.text=title;label.transform.SetParent(button.transform,true);
            heightButtons.Add(button);button.SetActive(false);
        }
    }
    private GameObject ControlCube(string name,Vector3 local,Vector3 size,Color color)
    {
        var item=GameObject.CreatePrimitive(PrimitiveType.Cube);item.name=name;item.transform.SetParent(uiRoot,false);
        item.transform.localPosition=local;item.transform.localScale=size;item.GetComponent<Renderer>().sharedMaterial=Material(color);return item;
    }
    private void PlaceBoard(Camera viewer)
    {
        Vector3 forward=Vector3.ProjectOnPlane(viewer.transform.forward,Vector3.up).normalized;
        if(forward.sqrMagnitude<.1f)forward=Vector3.forward;
        if(roomTable!=null)
        {
            Vector3 position=roomTable.bounds.center;position.y=roomTable.bounds.max.y+.012f+tableHeightOffset;
            Vector3 direction=Vector3.ProjectOnPlane(roomTable.transform.forward,Vector3.up).normalized;
            board.SetPositionAndRotation(position,Quaternion.LookRotation(direction.sqrMagnitude>.1f?direction:forward,Vector3.up));
        }
        else board.SetPositionAndRotation(viewer.transform.position+forward*1.30f+Vector3.up*(-.22f+tableHeightOffset),Quaternion.LookRotation(forward,Vector3.up));
    }
    public void AdjustTableHeight(float step)
    {
        if(!ready || running || complete || failed)return;
        tableHeightOffset=Mathf.Clamp(tableHeightOffset+step,-1.5f,1.5f);PlaceBoard(Camera.main);Physics.SyncTransforms();
        status.text="S07 REPLAY v4 - READY\nTable offset: "+(tableHeightOffset*100).ToString("+0;-0;0",CultureInfo.InvariantCulture)+" cm. Press START when ready.";
    }
    public void VerifyReadyControls()
    {
        Physics.SyncTransforms();
        Camera viewer=Camera.main;
        if(!ready || failed || running || viewer==null || !uiRoot.IsChildOf(viewer.transform) || !startButton.activeInHierarchy)
            throw new InvalidOperationException("Replay ready controls are not active in front of the viewer.");
        Vector3 local=viewer.transform.InverseTransformPoint(startButton.transform.position);
        if(Mathf.Abs(local.x)>.01f || local.y<-.06f || local.y>.05f || local.z<.70f || local.z>.85f)
            throw new InvalidOperationException("Replay start button is outside its forward-view bounds.");
        Vector3 direction=(startButton.transform.position-viewer.transform.position).normalized;
        if(!Physics.Raycast(viewer.transform.position,direction,out RaycastHit hit,1.0f,~0,QueryTriggerInteraction.Ignore) || hit.collider!=startButton.GetComponent<Collider>())
            throw new InvalidOperationException("Another collider blocks the replay start button.");
        foreach(var button in heightButtons)
        {
            direction=(button.transform.position-viewer.transform.position).normalized;
            if(!Physics.Raycast(viewer.transform.position,direction,out hit,1.0f,~0,QueryTriggerInteraction.Ignore) || hit.collider!=button.GetComponent<Collider>())
                throw new InvalidOperationException("Another collider blocks a table-height button.");
        }
        float initial=board.position.y;
        var e=new MixedRealityPointerEventData(UnityEngine.EventSystems.EventSystem.current);
        heightButtons[1].GetComponent<S07ReplayAction>().OnPointerClicked(e);
        if(Mathf.Abs(board.position.y-initial-.10f)>.001f)throw new InvalidOperationException("TABLE UP did not move the table by 10 cm.");
        heightButtons[0].GetComponent<S07ReplayAction>().OnPointerClicked(e);
        if(Mathf.Abs(board.position.y-initial)>.001f)throw new InvalidOperationException("TABLE DOWN did not restore the table height.");
        if(roomTable!=null && Mathf.Abs(initial-roomTable.bounds.max.y-.012f)>.001f)
            throw new InvalidOperationException("Replay table is not aligned to the room's tabletop.");
        status.text="S07 REPLAY v4 - READY\nPoint at START REPLAY and pinch.";
    }
    private void InitializeReplay()
    {
        try
        {
            var asset=Resources.Load<TextAsset>("s07_replay_pack");pack=S07ReplayData.Load(asset);packSha=S07ReplayData.Sha(asset.bytes);
            model=new S06TcnRuntime(Resources.Load<TextAsset>("s06_tcn"),Resources.Load<TextAsset>("s06_tcn_parity"));
            if(model.ModelSha!=pack.modelSha || Math.Abs(model.ThresholdH5-pack.thresholdH5)>1e-5)throw new InvalidOperationException("Frozen model differs.");
            S05BuildProbe.Initialize();S07ReplayCalibration.Check(pack);
            var roomObject=GameObject.Find("RealisticTable");roomTable=roomObject==null?null:roomObject.GetComponent<Renderer>();
            board=new GameObject("S07 recorded geometry").transform;board.SetParent(transform,false);PlaceBoard(Camera.main);
            geometry=new S04ClearanceGeometry(board,baseMaterial);
            Color[] colors={new Color(.1f,.6f,1),new Color(1,.65f,.08f),new Color(.65f,.3f,1)};
            for(int i=0;i<3;i++)
            {var item=Cube("Recorded shape "+(char)('A'+i),Vector3.zero,S07ReplayData.Sizes[i],colors[i]);blocks[i]=item.transform;colliders[i]=item.GetComponent<Collider>();geometry.RegisterBlock(colliders[i]);}
            line=new GameObject("Replayed sampled route").AddComponent<LineRenderer>();line.transform.SetParent(board,false);
            line.useWorldSpace=true;line.widthMultiplier=.004f;line.sharedMaterial=Material(new Color(.1f,.95f,.7f));line.enabled=false;
            marker=Cube("Exact landing marker",Vector3.zero,new Vector3(.1f,.003f,.1f),new Color(.15f,1,.25f)).transform;
            marker.GetComponent<Collider>().enabled=false;marker.gameObject.SetActive(false);
            S07ReplayData.RestoreGeometry(geometry,pack.geometries[0]);S07ReplayData.ApplyPose(pack.traces[0].poses[0],blocks,colliders);
            foreach(var t in pack.traces)foreach(var pose in t.poses)poseText[pose]=Features(pose.features);
            ready=true;
            bool canStart=S05BuildProbe.CanCollect && (Application.isEditor || S05BuildProbe.Flags==6);
            startButton.SetActive(canStart);
            foreach(var button in heightButtons)button.SetActive(canStart);
            status.text=canStart?"S07 REPLAY v4 - READY\nPoint at START REPLAY and pinch.":"BUILD CHECK FAILED\nUse Release ARM64 before recording.";
            Debug.Log("[S07 replay] READY "+UiVersion+": 20 fixed traces, five calibration, 135 evaluation trials. Pack "+packSha);
        }
        catch(Exception error){StartupFailed(error);}
    }
    private void StartupFailed(Exception error)
    {
        failed=true;if(startButton!=null)startButton.SetActive(false);
        if(status!=null)status.text="S07 STARTUP FAILED\n"+error.Message;
        try{Directory.CreateDirectory(Application.persistentDataPath);File.WriteAllText(Path.Combine(Application.persistentDataPath,"S07_startup_failure_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss")+".txt"),error.ToString());}
        catch(Exception logError){Debug.LogException(logError);}
        Debug.LogException(error);
    }
    private readonly Dictionary<S07ReplayData.Pose,string> poseText=new Dictionary<S07ReplayData.Pose,string>();
    private static string Features(float[] values)
    {var text=new System.Text.StringBuilder(300);for(int i=0;i<values.Length;i++){if(i>0)text.Append(';');text.Append(values[i].ToString("R",CultureInfo.InvariantCulture));}return text.ToString();}
    private Material Material(Color color){var m=new Material(baseMaterial){color=color};materials.Add(m);return m;}
    private GameObject Cube(string name,Vector3 local,Vector3 size,Color color)
    {var item=GameObject.CreatePrimitive(PrimitiveType.Cube);item.name=name;item.transform.SetParent(board,false);item.transform.localPosition=local;item.transform.localScale=size;item.GetComponent<Renderer>().sharedMaterial=Material(color);return item;}
    private TextMesh Label(string name,Vector3 local,float size,Transform parent=null)
    {
        var item=new GameObject(name);item.transform.SetParent(parent==null?board:parent,false);item.transform.localPosition=local;
        var text=item.AddComponent<TextMesh>();var font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.font=font;text.fontSize=64;text.characterSize=size;text.anchor=TextAnchor.MiddleCenter;text.alignment=TextAlignment.Center;text.color=Color.white;
        item.GetComponent<MeshRenderer>().sharedMaterial=font.material;return text;
    }
    public void Begin()
    {
        if(!ready || running || complete || failed)return;
        if(!S05BuildProbe.CanCollect || !Application.isEditor && S05BuildProbe.Flags!=6){Debug.LogError("[S07 replay] Release ARM64 required.");return;}
        try
        {
            PlaceBoard(Camera.main);Physics.SyncTransforms();uiRoot.SetParent(transform,true);
            foreach(var button in heightButtons)button.SetActive(false);
            var panel=uiRoot.Find("Replay control panel");panel.localPosition=new Vector3(0,.12f,.025f);panel.localScale=new Vector3(.62f,.14f,.012f);
            session=DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff",CultureInfo.InvariantCulture);
            string device=Application.isEditor?"Editor_PC":Application.platform.ToString();
            stem=Path.Combine(Application.persistentDataPath,"S07_ClearanceReplay_"+device+"_"+session);
            Directory.CreateDirectory(Application.persistentDataPath);
            frames=new StreamWriter(stem+"_frames.csv");runs=new StreamWriter(stem+"_runs.csv");events=new StreamWriter(stem+"_events.csv");
            frames.WriteLine("session,protocol,editor_smoke,stage,trial_serial,schedule_index,trace_id,source_session,layout,block,pose_index,source_frame,source_time_s,source_weight_ms,condition,repetition,position,reactive_threshold_ms,calibration_frozen,freeze_ticks,service_mode,cut_this_frame,cut_cause,past_available,past_work_ms,past_interval_ms,feature_cutoff_ticks,inference_started_ticks,inference_ended_ticks,job_started_ticks,job_ended_ticks,tcn_valid,pred_h1_ms,pred_h5_ms,inference_ms,decision_ms,protected_ms,landing_ms,route_ms,search_work_ms,projection_valid,source_projection_valid,protected_queries,landing_queries,route_queries,landing_candidates,route_candidates,route_unique_samples,route_cache_hits,route_complete,route_feasible,model_features,source_features,feature_ms,feature_queries,route_end_x,route_end_y,route_end_z,route_margin_m,route_score,route_path_count,route_path_local,gc0_count,batch_frame,following_interval_ms,previous_logging_ms");
            runs.WriteLine("session,stage,trial_serial,schedule_index,trace_id,condition,repetition,position,frames,seconds,fps,over18,over25,coarse_frames,source_weight_ms,coarse_source_ms,coarse_wall_ms,cuts,inference_calls,inference_total_ms,projection_mismatches");
            events.WriteLine("session,event,realtime_s,frame,schedule_index,trial_serial,trace_id,pose_index");
            startButton.SetActive(false);running=true;warmupStarted=Time.realtimeSinceStartupAsDouble;needsNext=true;Event("start");
        }
        catch(Exception error){Abort(error);}
    }
    private void Update()
    {
        if(ready && !running && !complete && !failed && board!=null && Camera.main!=null)
        {
            Camera viewer=Camera.main;
            if(uiRoot.parent!=viewer.transform){uiRoot.SetParent(viewer.transform,false);uiRoot.localPosition=new Vector3(0,0,.80f);uiRoot.localRotation=Quaternion.identity;}
            PlaceBoard(viewer);
        }
        if(!running || complete || failed)return;
        try
        {
            FlushPrevious();if(complete || failed)return;
            if(needsNext)NextRun();
            if(complete || failed)return;
            double now=Time.realtimeSinceStartupAsDouble;
            if(now>=nextStatus)
            {nextStatus=now+.25;status.text=current.stage=="warmup"?"WARMING UP\nKeep the headset still.":current.stage=="calibration"?"CALIBRATION "+(scheduleIndex+1)+" / 5\nAutomatic recorded motion.":"AUTOMATIC REPLAY "+(scheduleIndex-4)+" / 135\nKeep the headset still; do not grab the shapes.";}
        }
        catch(Exception error){Abort(error);}
    }
    private void NextRun()
    {
        needsNext=false;
        if(scheduleIndex<0)
        {
            if(warmupClips>0 && Time.realtimeSinceStartupAsDouble-warmupStarted>=(EditorSmoke ? .05 : pack.warmupSeconds))scheduleIndex=0;
            else {current=new S07ReplayData.Run{trace=0,condition=-1,repetition=warmupClips++,position=0,stage="warmup"};}
        }
        if(scheduleIndex>=0)
        {
            if(scheduleIndex==5 && frozen==null)FreezeCalibration();
            if(scheduleIndex>=pack.schedule.Length){Finish();return;}
            current=pack.schedule[scheduleIndex];
            if(current.stage=="evaluation" && frozen==null)throw new InvalidOperationException("Evaluation before calibration freeze.");
        }
        trace=pack.traces[current.trace];serial++;poseIndex=0;coarse=false;cutCause="";pastAvailable=false;lastWork=lastInterval=0;
        havePreview=false;model.Reset();line.enabled=false;marker.gameObject.SetActive(false);
        S07ReplayData.RestoreGeometry(geometry,pack.geometries[trace.layout]);S07ReplayData.ApplyPose(trace.poses[0],blocks,colliders);Physics.SyncTransforms();
        obstacleBounds=new Bounds[geometry.ObstacleCount];for(int i=0;i<obstacleBounds.Length;i++)obstacleBounds[i]=board.Find("Clearance obstacle "+i).GetComponent<Collider>().bounds;
        runRows=runOver18=runOver25=runCoarse=runCuts=projectionMismatches=runCalls=0;
        runInterval=runSource=runCoarseSource=runCoarseWall=runInference=0;
        settleUntil=Time.realtimeSinceStartupAsDouble+(EditorSmoke ? .01 : pack.settleSeconds);Event("trace_start");
    }
    private void LateUpdate()
    {
        if(!running || complete || failed || needsNext || current==null || pending!=null || Time.realtimeSinceStartupAsDouble<settleUntil)return;
        try{ProcessPose();}catch(Exception error){Abort(error);}
    }
    private void ProcessPose()
    {
        S07ReplayData.Pose pose=trace.poses[poseIndex];S07ReplayData.ApplyPose(pose,blocks,colliders);
        Transform held=blocks[trace.block];Collider collider=colliders[trace.block];Vector3 size=S07ReplayData.Sizes[trace.block];
        Vector3 desired=board.TransformPoint(pose.position),predicted=board.TransformPoint(pose.predicted);Quaternion rotation=board.rotation*Quaternion.Euler(0,pose.yaw,0);
        long featureStart=Stopwatch.GetTimestamp();Physics.SyncTransforms();Array.Copy(pose.features,currentFeatures,25);int featureQueries=0;
        currentFeatures[17]=geometry.NearbyObstacles(desired,collider,ref featureQueries);currentFeatures[18]=geometry.TriangleCount;currentFeatures[19]=geometry.ObstacleCount;
        float nearest=1,ahead=1;int aheadCount=0;
        foreach(Bounds bounds in obstacleBounds)
        {Vector3 a=desired,b=predicted;a.y=b.y=bounds.center.y;nearest=Mathf.Min(nearest,Vector3.Distance(a,bounds.ClosestPoint(a)));float distance=Vector3.Distance(b,bounds.ClosestPoint(b));ahead=Mathf.Min(ahead,distance);if(distance<.22f)aheadCount++;}
        currentFeatures[20]=nearest;currentFeatures[21]=ahead;currentFeatures[22]=aheadCount;
        double featureMs=(Stopwatch.GetTimestamp()-featureStart)*TickMs;
        long timer=Stopwatch.GetTimestamp();int protectedQueries=0;
        bool valid=geometry.TryLanding(desired,size,rotation,collider,out Vector3 supported,ref protectedQueries);
        currentFeatures[23]=valid?1:0;
        if(havePreview && !geometry.TryLanding(previewPosition,size,previewRotation,collider,out _,ref protectedQueries))havePreview=false;
        double protectedMs=(Stopwatch.GetTimestamp()-timer)*TickMs;long cutoff=Stopwatch.GetTimestamp();
        bool inputAvailable=pastAvailable,forecast=false,cut=false;double inputWork=inputAvailable?lastWork:0,inputInterval=inputAvailable?lastInterval:0;
        double h1=double.NaN,h5=double.NaN,inference=0;long infStart=0,infEnd=0,decide=Stopwatch.GetTimestamp();
        if(!coarse && (current.condition!=0 || current.stage!="evaluation"))
        {infStart=Stopwatch.GetTimestamp();model.Predict(currentFeatures,(float)inputWork,(float)inputInterval,inputAvailable,out h1,out h5);infEnd=Stopwatch.GetTimestamp();inference=(infEnd-infStart)*TickMs;forecast=true;}
        if(current.stage=="evaluation" && !coarse)
        {
            double threshold=current.condition==2?pack.reactiveFallbackMs:frozen.reactiveThresholdMs;
            if(inputAvailable && inputWork>threshold){coarse=cut=true;cutCause=current.condition==2?"reactive_fallback":"reactive";}
            else if(current.condition==2 && forecast && h5>=pack.thresholdH5){coarse=cut=true;cutCause="predictive";}
        }
        double decisionMs=(Stopwatch.GetTimestamp()-decide)*TickMs;int mode=coarse?1:2;
        long jobStart=Stopwatch.GetTimestamp();var exact=landing.Search(geometry,desired,size,rotation,collider);
        double landingMs=(Stopwatch.GetTimestamp()-jobStart)*TickMs;int routeQueries=0;long routeStart=Stopwatch.GetTimestamp();
        var route=planner.Plan(geometry,desired,predicted,size,rotation,collider,valid,supported,mode,ref routeQueries);
        long jobEnd=Stopwatch.GetTimestamp();double routeMs=(jobEnd-routeStart)*TickMs,searchMs=(jobEnd-jobStart)*TickMs;
        if(!route.Complete || route.EmergencyCutoff || geometry.SaturatedQueries!=0)throw new InvalidOperationException("Incomplete/saturated replay search.");
        if(exact.feasible){havePreview=true;previewPosition=exact.position;previewRotation=exact.rotation;}
        else havePreview=false;
        marker.gameObject.SetActive(havePreview);
        if(havePreview){marker.SetPositionAndRotation(previewPosition-board.up*(size.y*.5f-.002f),previewRotation);marker.localScale=new Vector3(size.x,.003f,size.z);}
        line.enabled=route.Feasible;if(route.Feasible){line.positionCount=route.PathCount;for(int i=0;i<route.PathCount;i++)line.SetPosition(i,route.Path[i]+board.up*.008f);}
        if(cut){runCuts++;totalCuts++;Event("cut_"+cutCause);}
        if(forecast){runCalls++;runInference+=inference;}
        if(valid!=(pose.features[23]>0.5f))projectionMismatches++;
        if(current.stage=="calibration")
        {calibration.Add(new S07ReplayCalibration.Observation{trace=current.trace,pose=poseIndex,weight=pose.sourceIntervalMs,available=inputAvailable,pastWork=inputWork,h5=h5});calibrationRows++;}
        if(current.stage=="evaluation")evaluationRows++;
        pendingStage=current.stage;pendingPose=poseIndex;pendingSerial=serial;pendingMode=mode;pendingWork=searchMs;
        Vector3 endpoint=board.InverseTransformPoint(route.End);string path=PathText(route.Path,route.PathCount);
        pending=FormattableString.Invariant($"{session},{S07ReplayData.Protocol},{(EditorSmoke?1:0)},{current.stage},{serial},{scheduleIndex},{trace.id},{trace.session},{trace.layout},{trace.block},{poseIndex},{pose.sourceFrame},{pose.sourceTime:R},{pose.sourceIntervalMs:R},{ConditionName},{current.repetition},{current.position},{(frozen==null?double.NaN:frozen.reactiveThresholdMs):R},{(frozen==null?0:1)},{freezeTicks},{mode},{(cut?1:0)},{cutCause},{(inputAvailable?1:0)},{inputWork:R},{inputInterval:R},{cutoff},{infStart},{infEnd},{jobStart},{jobEnd},{(forecast?1:0)},{h1:R},{h5:R},{inference:R},{decisionMs:R},{protectedMs:R},{landingMs:R},{routeMs:R},{searchMs:R},{(valid?1:0)},{(pose.features[23]>.5f?1:0)},{protectedQueries},{exact.queries},{routeQueries},{exact.executed},{route.EvaluatedCandidates},{route.UniqueSamples},{route.CacheHits},{(route.Complete?1:0)},{(route.Feasible?1:0)},{Features(currentFeatures)},{poseText[pose]},{featureMs:R},{featureQueries},{endpoint.x:R},{endpoint.y:R},{endpoint.z:R},{route.Margin:R},{route.Score:R},{route.PathCount},{path},{GC.CollectionCount(0)},{Time.frameCount}");
    }
    private string PathText(Vector3[] path,int count)
    {var text=new System.Text.StringBuilder(300);for(int i=0;i<count;i++){Vector3 p=board.InverseTransformPoint(path[i]);if(i>0)text.Append(';');text.Append(p.x.ToString("R",CultureInfo.InvariantCulture)).Append('|').Append(p.y.ToString("R",CultureInfo.InvariantCulture)).Append('|').Append(p.z.ToString("R",CultureInfo.InvariantCulture));}return text.ToString();}
    private string ConditionName=>current.stage=="evaluation"?S07ReplayData.Conditions[current.condition]:"fine_tcn_shadow";
    private void FlushPrevious()
    {
        if(pending==null)return;long logging=Stopwatch.GetTimestamp();double interval=Time.unscaledDeltaTime*1000d;
        if(pendingSerial!=serial || pendingPose!=poseIndex)throw new InvalidOperationException("Pending row crossed a replay boundary.");
        frames.WriteLine(pending+","+interval.ToString("R",CultureInfo.InvariantCulture)+","+previousLogMs.ToString("R",CultureInfo.InvariantCulture));pending=null;
        runRows++;totalRows++;runInterval+=interval;double weight=trace.poses[poseIndex].sourceIntervalMs;runSource+=weight;
        if(interval>18)runOver18++;if(interval>25)runOver25++;if(pendingMode==1){runCoarse++;runCoarseSource+=weight;runCoarseWall+=interval;}
        pastAvailable=pendingMode==2;if(pastAvailable){lastWork=pendingWork;lastInterval=interval;}
        poseIndex++;
        if(poseIndex==trace.poses.Length)
        {
            runs.WriteLine(FormattableString.Invariant($"{session},{current.stage},{serial},{scheduleIndex},{trace.id},{ConditionName},{current.repetition},{current.position},{runRows},{runInterval/1000:R},{1000*runRows/runInterval:R},{runOver18},{runOver25},{runCoarse},{runSource:R},{runCoarseSource:R},{runCoarseWall:R},{runCuts},{runCalls},{runInference:R},{projectionMismatches}"));
            totalRuns++;Event("trace_end");frames.Flush();runs.Flush();events.Flush();
            if(scheduleIndex>=0)scheduleIndex++;needsNext=true;
        }
        previousLogMs=(Stopwatch.GetTimestamp()-logging)*TickMs;
    }
    private void FreezeCalibration()
    {
        freezeTicks=Stopwatch.GetTimestamp();frozen=S07ReplayCalibration.Select(calibration,pack,packSha,session,EditorSmoke,S05BuildProbe.Flags,freezeTicks);
        File.WriteAllText(stem+"_calibration.json",JsonUtility.ToJson(frozen,true));Event("calibration_frozen");events.Flush();
        Debug.Log("[S07 replay] Calibration FROZEN before evaluation: reactive threshold "+frozen.reactiveThresholdMs.ToString("R",CultureInfo.InvariantCulture)+" ms; target coarse "+frozen.targetCoarseFraction.ToString("F4",CultureInfo.InvariantCulture));
    }
    private void Event(string name)
    {events?.WriteLine(FormattableString.Invariant($"{session},{name},{Time.realtimeSinceStartupAsDouble:R},{Time.frameCount},{scheduleIndex},{serial},{(trace==null?"":trace.id)},{poseIndex}"));}
    private void Finish()
    {
        if(scheduleIndex!=140 || frozen==null)throw new InvalidOperationException("Replay coverage incomplete.");
        complete=true;running=false;Event("complete");line.enabled=false;marker.gameObject.SetActive(false);
        status.text="REPLAY COMPLETE - FILES SAVED\nYou can close the app.";
        File.WriteAllLines(stem+"_summary.txt",new[]{"protocol="+S07ReplayData.Protocol,"status=complete","session="+session,"editor_smoke="+(EditorSmoke?1:0),
            "ui_version="+UiVersion,"ui_start_distance_m=0.80","board_anchor="+(roomTable==null?"viewer_fallback":"virtual_room_tabletop"),"table_height_offset_m="+tableHeightOffset.ToString("R",CultureInfo.InvariantCulture),"pack_sha256="+packSha,"protocol_sha256="+pack.protocolSha,"manifest_sha256="+pack.manifestSha,"model_sha256="+model.ModelSha,
            "model_parity_cases="+model.ParityCases,"model_parity_max_error_ms="+model.ParityMaxErrorMs.ToString("R",CultureInfo.InvariantCulture),
            "native_build_flags="+S05BuildProbe.Flags,"unity_development_build="+Debug.isDebugBuild.ToString().ToLowerInvariant(),
            "stopwatch_frequency_hz="+Stopwatch.Frequency,"calibration_traces=5","evaluation_traces=15","evaluation_repetitions=3","evaluation_trials=135",
            "schedule_entries_completed="+scheduleIndex,"warmup_clips="+warmupClips,"all_completed_clips="+totalRuns,"frames="+totalRows,
            "calibration_frames="+calibrationRows,"evaluation_frames="+evaluationRows,"reactive_threshold_ms="+frozen.reactiveThresholdMs.ToString("R",CultureInfo.InvariantCulture),
            "freeze_ticks="+freezeTicks,"inference_calls="+model.Calls,"inference_total_ms="+model.TotalMs.ToString("R",CultureInfo.InvariantCulture),"cuts="+totalCuts,
            "replay=frame_indexed_recorded_motion_with_recomputed_geometry_and_new_past_measurements","frame_interval=following_Unity_unscaled_delta_not_motion_to_photon",
            "recomputed_feature_indices=17;18;19;20;21;22;23","replay_root_position="+JsonUtility.ToJson(board.position),"replay_root_rotation="+JsonUtility.ToJson(board.rotation),"actual_route_endpoints_and_paths_logged=true",
            "source_weights=recorded_intervals_used_for_budget_reporting_not_forecast_input","live_hand_input=false","route_quality=separate_offline_pass",
            "device_portal_preview=not_automatically_observable","stopping_rule=fixed_135_evaluation_trials_no_outcome_based_extension"});
        Close();Debug.Log("[S07 replay] COMPLETE: "+stem);
    }
    private void Abort(Exception error)
    {
        failed=true;running=false;pending=null;Event("aborted");if(status!=null)status.text="REPLAY STOPPED - CHECK LOG\nNo completed dataset was saved.";
        if(!string.IsNullOrEmpty(stem))File.WriteAllText(stem+"_failure.txt",error.ToString());Close();Debug.LogException(error);
    }
    private void Close(){frames?.Dispose();runs?.Dispose();events?.Dispose();frames=runs=events=null;}
    private void OnApplicationPause(bool paused){if(running && paused)Abort(new InvalidOperationException("Application paused during fixed replay."));}
    private void OnDestroy(){Close();if(uiRoot!=null)Destroy(uiRoot.gameObject);geometry?.Dispose();foreach(Material m in materials)if(m!=null)Destroy(m);if(editorRateChanged){QualitySettings.vSyncCount=savedVsync;Application.targetFrameRate=savedTarget;Application.runInBackground=savedBackground;}}
}

public sealed class S07ReplayAction:MonoBehaviour,IMixedRealityPointerHandler,IMixedRealityTouchHandler
{
    public S07ClearanceReplayTask owner;public float heightStep;
    private void Invoke(){if(heightStep!=0)owner.AdjustTableHeight(heightStep);else owner.Begin();}
    public void OnPointerClicked(MixedRealityPointerEventData e){if(!(e.Pointer is IMixedRealityNearPointer))Invoke();e.Use();}
    public void OnTouchStarted(HandTrackingInputEventData e){Invoke();e.Use();}
    public void OnPointerDown(MixedRealityPointerEventData e){} public void OnPointerUp(MixedRealityPointerEventData e){} public void OnPointerDragged(MixedRealityPointerEventData e){}
    public void OnTouchCompleted(HandTrackingInputEventData e){} public void OnTouchUpdated(HandTrackingInputEventData e){}
}
