// State machine and MonoBehaviour partial declaration are in this file.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using Microsoft.MixedReality.Toolkit.Input;
using UnityEngine;
using UnityEngine.SceneManagement;
using Stopwatch=System.Diagnostics.Stopwatch;

public sealed partial class S08IndependentUserTask : MonoBehaviour
{
    private enum StudyStage { Setup,Practice,Neutral,LiveReady,Live,Questionnaire,Rest,ReplayReady,Replay,Done,Stopped }
    [Serializable] public sealed class StudyPose
    {
        public float t,speed,headSpeed,headAngular;
        public Vector3 position,velocity;
        public Quaternion rotation;
    }
    [Serializable] private sealed class StudyTrace
    {
        public string id,status="pending";public int layout,shape;
        public List<StudyPose> poses=new List<StudyPose>();
    }
    [Serializable] private sealed class TracePack
    { public string protocol,sessionId,participant,modelSha;public List<StudyTrace> traces; }
    [Serializable] private sealed class StudyMetadata
    {
        public string apparatusVersion="s08_final_pilot_1_3",protocol,sessionId,participant,status,mode,modelSha,geometry0Sha,geometry1Sha,
            portalPreview,portalPreviewSource,applicationVersion,unityVersion,operatingSystem,deviceAlias,requiredInput,
            unityBuildGuid,runtimeSourceSha,buildIdentitySha,buildIdentityVersion,geometry0AssetSha,geometry1AssetSha;
        public int enrollmentSlot,allocationCell,allocationSeed,trialSeed,replayRepetitions,nativeBuildFlags,targetEnrolled;
        public bool unityDevelopmentBuild,debuggerAttached;
        public float tableOffset;public Vector3 tablePosition,controlsPosition;public Quaternion tableRotation;
    }
    [Serializable] private sealed class BuildIdentity
    {public string version,sourceSha,modelSha,geometry0AssetSha,geometry1AssetSha;public int targetEnrolled;}
    private BuildIdentity buildIdentity;private string buildIdentitySha;
    private sealed class ReplayItem { public StudyTrace trace;public int condition,repetition,position; }
    private const string StudyFrameHeader=",participant_code,study_stage,study_live_block,study_attempt,study_trace,study_repetition,study_pose_index,source_relative_s,next_source_delta_s,has_next_source_pose,study_geometry_sha256,technical_qualification";
    private const int AllocationSeed=20261125;
    // Short session (about 10 minutes): one block per condition on the participant's layout,
    // one recording per shape, full raw NASA-TLX plus two items per block. Original values are in S08_backup_before_10min_20261125.
    private const string StudyVersion="s08_user_study_short_v1";
    private const int LiveBlocks=3,NeutralTraces=3,QuestionCount=8,PracticeTarget=2,TargetEnrolled=12;
    private const int DiscomfortItem=7,UsefulnessItem=6;
    private static readonly int[][] StudyPermutations={new[]{0,2,4},new[]{0,4,2},new[]{2,0,4},new[]{2,4,0},new[]{4,0,2},new[]{4,2,0}};
    private readonly Dictionary<int,GameObject> studyButtons=new Dictionary<int,GameObject>();
    private readonly List<GameObject> turnButtons=new List<GameObject>();
    private readonly List<StudyTrace> studyTraces=new List<StudyTrace>();
    private readonly List<ReplayItem> replayItems=new List<ReplayItem>();
    private readonly string[] layoutHashes=new string[2];
    private readonly int[] practiceSuccess=new int[3];
    private readonly int[] blockAttempts=new int[6],blockSuccess=new int[6],blockFail=new int[6],blockTimeouts=new int[6];
    private StudyStage stage=StudyStage.Setup,pendingStudyStage;
    private Transform studyPanel,statusBackdrop,valueBackdrop;private Renderer roomTable;
    private StreamWriter studyAttempts,studyBlocks,questionnaires,replayRuns,studyTraceLog,studyActions;
    private TextMesh participantLabel,valueLabel;
    private int enrollmentSlot=1,allocationCell=1,liveIndex=-1,neutralIndex,cuedShape=-1,attemptSerial,questionIndex,questionValue;
    private bool technicalQualification=true,attemptActive,studyStarted,endingAttempt,studyWritersClosed,studyTablePositioned,baselineQuestion;
    [NonSerialized] private bool studyInitializationComplete;
    private bool idleSuspended;
    private bool editorRunSettingsChanged,savedEditorBackground;
    private int savedEditorVsync,savedEditorRate;
    private string requiredInput="auto";
    private bool inferPracticeInput=true,lastSetupCorrect;
    private readonly bool[] rejectedStudyGrabs=new bool[3];
    private readonly Vector3[] rejectedGrabPositions=new Vector3[3];
    private readonly Quaternion[] rejectedGrabRotations=new Quaternion[3];
    private string portalPreview="unknown",participantCode="P001",pendingStudySuffix="",currentInput="",terminalReason="incomplete";
    private double studyBegan,stageBegan,cueTime,cueAfter,grabAt=-1,practiceBegan,restBegan;
    private float tableOffset;
    private int[] trialList;
    private int liveTrialCursor,replayIndex=-1,replayPoseIndex=-1;
    private StudyTrace recordingTrace;
    private double replayWaitUntil,replayFineS,replaySourceS,replayIntervalSum,replayInferenceStart;
    private bool replayPrepared;
    private int replayIntervals,replayOver18,replayOver25,replayCallsStart;
    private bool pendingReplayHasNext,pendingFine;
    private double pendingSourceDelta;
    private string geometryDefinitions;
    private static readonly string[] Questions={"Mental demand (0-100)","Physical demand (0-100)","Time pressure (0-100)","Performance: 0 perfect / 100 failure","Effort (0-100)","Frustration (0-100)","Guidance helped me decide (1-7)","Current discomfort (0-10)"};
    private bool StudyNeutral=>stage==StudyStage.Neutral;
    private bool StudyReplaying=>stage==StudyStage.Replay;
    private bool ReplayPoseActive=>stage==StudyStage.Replay&&replayIndex>=0&&replayIndex<replayItems.Count&&replayPoseIndex>=0&&replayPoseIndex<replayItems[replayIndex].trace.poses.Count&&active>=0;
    private bool StudyWorkActive=>stage==StudyStage.Practice||stage==StudyStage.Neutral||stage==StudyStage.Live||ReplayPoseActive;
    private StudyPose CurrentReplayPose=>replayItems[replayIndex].trace.poses[replayPoseIndex];
    private double OpportunitySeconds=>Smoke?1.5:technicalQualification?10:75;
    private double AttemptSeconds=>Smoke?.8:technicalQualification?5:15;
    private double BlockSeconds=>OpportunitySeconds+AttemptSeconds;
    private double BreakSeconds=>Smoke?.10:technicalQualification?5:15;
    private double WarmupSeconds=>Smoke?.05:technicalQualification?15:30;
    public bool StudyComplete=>stage==StudyStage.Done;
    public string StudyStatus=>stage.ToString();
    private void Awake()
    {
        ready=false;studyInitializationComplete=false;
#if UNITY_EDITOR
        EditorSmoke=UnityEditor.SessionState.GetBool("S08UserStudySmoke",false);
        if(EditorSmoke)
        {
            savedEditorBackground=Application.runInBackground;savedEditorVsync=QualitySettings.vSyncCount;savedEditorRate=Application.targetFrameRate;
            Application.runInBackground=true;QualitySettings.vSyncCount=0;Application.targetFrameRate=-1;editorRunSettingsChanged=true;
        }
#endif
    }
    private void RestoreEditorRunSettings()
    {
#if UNITY_EDITOR
        if(editorRunSettingsChanged){Application.runInBackground=savedEditorBackground;QualitySettings.vSyncCount=savedEditorVsync;Application.targetFrameRate=savedEditorRate;editorRunSettingsChanged=false;}
#endif
    }

    private void PlaceStudyBoard(Camera viewer)
    {
        var room=GameObject.Find("RealisticTable");roomTable=room==null?null:room.GetComponent<Renderer>();
#if UNITY_EDITOR
        // The editor scene camera starts at floor height. Qualification uses a
        // standing-eye viewpoint; this never changes the tracked device camera.
        if(Smoke&&roomTable!=null){Vector3 eye=viewer.transform.position;eye.y=roomTable.bounds.max.y+.65f;viewer.transform.position=eye;}
#endif
        Vector3 forward=Vector3.ProjectOnPlane(viewer.transform.forward,Vector3.up).normalized;
        if(forward.sqrMagnitude<.1f)forward=Vector3.forward;
        if(roomTable!=null)
        {
            if(!studyTablePositioned)
            {
                Vector3 pivot=roomTable.bounds.center;
                Quaternion rotation=Quaternion.LookRotation(forward,Vector3.up)*Quaternion.Inverse(roomTable.transform.rotation);
                var parts=new List<Transform>{roomTable.transform};
                if(roomTable.transform.parent!=null)
                    foreach(Transform sibling in roomTable.transform.parent)
                        if(sibling.name.StartsWith("TableLeg_",StringComparison.Ordinal))parts.Add(sibling);
                foreach(Transform part in parts)
                {part.position=pivot+rotation*(part.position-pivot);part.rotation=rotation*part.rotation;}
                Vector3 shift=Vector3.ProjectOnPlane(viewer.transform.position+forward*.95f-roomTable.bounds.center,Vector3.up);
                foreach(Transform part in parts)part.position+=shift;
                studyTablePositioned=true;
            }
            Vector3 position=roomTable.bounds.center;position.y=roomTable.bounds.max.y+.012f+tableOffset;
            Vector3 direction=Vector3.ProjectOnPlane(roomTable.transform.forward,Vector3.up).normalized;
            board.SetPositionAndRotation(position,Quaternion.LookRotation(direction.sqrMagnitude>.1f?direction:forward,Vector3.up));
        }
        else board.SetPositionAndRotation(viewer.transform.position+forward*1.30f+Vector3.up*(-.22f+tableOffset),Quaternion.LookRotation(forward,Vector3.up));
    }
    private void PlaceStudyControls()
    {
        // Centre the controls above and beyond the work surface, inside the
        // normal table-facing view. They remain world-locked while grabbing.
        studyPanel.SetParent(transform,true);
        studyPanel.SetPositionAndRotation(board.TransformPoint(new Vector3(0,.58f,.50f)),board.rotation);
    }
    private GameObject StudyButton(string name,Vector3 local,Vector3 size,int action)
    {
        var item=GameObject.CreatePrimitive(PrimitiveType.Cube);item.name=name;item.transform.SetParent(studyPanel,false);
        item.transform.localPosition=local;item.transform.localScale=size;
        item.GetComponent<Renderer>().sharedMaterial=MakeMaterial(new Color(.06f,.19f,.29f));
        item.AddComponent<NearInteractionTouchableVolume>();
        item.AddComponent<S08StudyAction>().Configure(this,action);
        var label=new GameObject(name+" label");label.transform.SetParent(studyPanel,false);label.transform.localPosition=local-new Vector3(0,0,size.z*.55f);
        var tm=label.AddComponent<TextMesh>();tm.font=font;tm.fontSize=64;tm.characterSize=.0045f;
        tm.anchor=TextAnchor.MiddleCenter;tm.alignment=TextAlignment.Center;tm.text=name;tm.color=Color.white;
        label.GetComponent<MeshRenderer>().sharedMaterial=font.material;label.transform.SetParent(item.transform,true);
        studyButtons[action]=item;return item;
    }
    private Transform StudyBackdrop(string name,Vector3 local,Vector3 size)
    {
        var item=GameObject.CreatePrimitive(PrimitiveType.Cube);item.name=name;item.transform.SetParent(studyPanel,false);
        item.transform.localPosition=local;item.transform.localScale=size;item.GetComponent<Collider>().enabled=false;
        item.GetComponent<Renderer>().sharedMaterial=MakeMaterial(new Color(.018f,.035f,.05f));return item.transform;
    }
    private void CreateStudyControls()
    {
        studyPanel=new GameObject("S08 reachable study controls").transform;
        studyPanel.SetParent(Camera.main.transform,false);studyPanel.localPosition=new Vector3(0,0,.80f);
        instruction.transform.SetParent(studyPanel,false);instruction.transform.localPosition=new Vector3(0,.22f,0);instruction.characterSize=.0047f;
        feedback.transform.SetParent(studyPanel,false);feedback.transform.localPosition=new Vector3(0,.15f,0);feedback.characterSize=.0040f;
        startButton=StudyButton("START PRACTICE",new Vector3(0,-.025f,0),new Vector3(.30f,.06f,.025f),-1);
        startLabel=startButton.GetComponentInChildren<TextMesh>();
        StudyButton("-",new Vector3(-.23f,.065f,0),new Vector3(.09f,.06f,.025f),10);
        StudyButton("+",new Vector3(.23f,.065f,0),new Vector3(.09f,.06f,.025f),11);
        participantLabel=Label("Study participant",Vector3.zero,.0045f);participantLabel.transform.SetParent(studyPanel,false);participantLabel.transform.localPosition=new Vector3(0,.065f,0);
        valueLabel=participantLabel;
        statusBackdrop=StudyBackdrop("Readable study instructions",new Vector3(0,.195f,.035f),new Vector3(.78f,.15f,.012f));
        valueBackdrop=StudyBackdrop("Readable study value",new Vector3(0,.065f,.035f),new Vector3(.35f,.055f,.012f));
        StudyButton("TECHNICAL CHECK",new Vector3(-.17f,-.19f,0),new Vector3(.29f,.055f,.025f),12);
        StudyButton("PREVIEW: UNKNOWN",new Vector3(.17f,-.19f,0),new Vector3(.29f,.055f,.025f),13);
        StudyButton("STOP SESSION",new Vector3(0,-.35f,0),new Vector3(.30f,.06f,.025f),17);
        StudyButton("INPUT: AUTO",new Vector3(.17f,-.27f,0),new Vector3(.29f,.055f,.025f),22);
        StudyButton("RESET SHAPES",new Vector3(-.17f,-.27f,0),new Vector3(.29f,.055f,.025f),23);
        for(int id=0;id<3;id++)
        {
            var button=StudyButton("TURN "+(char)('A'+id)+"\n0 deg",new Vector3((id-1)*.19f,-.11f,0),new Vector3(.17f,.075f,.025f),id);
            turnButtons.Add(button);turnLabels[id]=button.GetComponentInChildren<TextMesh>();turnLabels[id].characterSize=.0040f;
        }
        orderButton=null;orderLabel=null;
    }
    private void InitializeStudy()
    {
        TextAsset identityAsset=Resources.Load<TextAsset>("s08_build_identity");
        if(identityAsset==null)throw new InvalidOperationException("Study build identity is missing. Re-export the qualified release.");
        buildIdentity=JsonUtility.FromJson<BuildIdentity>(identityAsset.text);buildIdentitySha=HashText(identityAsset.text);
        if(buildIdentity.version!=StudyVersion||buildIdentity.modelSha!=model.ModelSha||buildIdentity.targetEnrolled!=TargetEnrolled||string.IsNullOrEmpty(buildIdentity.sourceSha))throw new InvalidOperationException("Study identity/model/configuration mismatch.");
        if(HashText(Resources.Load<TextAsset>("s08_layout0").text)!=buildIdentity.geometry0AssetSha||HashText(Resources.Load<TextAsset>("s08_layout1").text)!=buildIdentity.geometry1AssetSha)throw new InvalidOperationException("Study geometry asset identity mismatch.");
        enrollmentSlot=Mathf.Max(1,PlayerPrefs.GetInt("S08EnrollmentSlot",1));
        technicalQualification=PlayerPrefs.GetInt("S08TechnicalMode",1)!=0;
        phase=0;practice=true;running=false;complete=false;
        studyAttempts=new StreamWriter(stem+"_attempts.csv");
        studyAttempts.WriteLine("participant_code,session_id,stage,live_block,layout,condition,attempt_id,shape,cue_s,grab_s,end_s,duration_s,outcome,position_error_m,orientation_error_deg,height_error_m,input,raw_goal_met,scored_goal_met,used_preview,raw_valid,raw_position_error_m,raw_orientation_error_deg,raw_height_error_m,validation_ms");
        studyBlocks=new StreamWriter(stem+"_blocks.csv");
        studyBlocks.WriteLine("participant_code,session_id,block_index,layout,condition,allocation_cell,opportunity_window_s,elapsed_s,attempts_initiated,successful_placements,failed_releases,timeouts,status");
        questionnaires=new StreamWriter(stem+"_questionnaire.csv");
        questionnaires.WriteLine("participant_code,session_id,block_index,layout,item_index,item,value,form_version");
        replayRuns=new StreamWriter(stem+"_replay_runs.csv");
        replayRuns.WriteLine("participant_code,session_id,trace_id,layout,condition,repetition,scheduled_position,pose_count,evaluated_interval_count,frames_over18,frames_over25,interval_sum_ms,fine_source_s,total_source_s,inference_calls,inference_total_ms,status");
        studyTraceLog=new StreamWriter(stem+"_trace_status.csv");
        studyTraceLog.WriteLine("participant_code,session_id,trace_id,layout,shape,pose_count,duration_s,status");
        studyActions=new StreamWriter(stem+"_actions.csv");
        studyActions.WriteLine("participant_code,session_id,realtime_s,frame,stage,live_block,attempt_id,cued_shape,action_id,source,debounced,held_shape,angle_a_deg,angle_b_deg,angle_c_deg,question_index,question_value,input_mode,technical_qualification");
        for(int i=0;i<NeutralTraces;i++)studyTraces.Add(new StudyTrace{id="N"+(i+1).ToString("D2"),layout=0,shape=i%3});
        ApplyStudyLayout(1);ApplyStudyLayout(0);
        // World-lock the ready panel: head-locked off-axis controls cannot be
        // brought into the HoloLens field of view by looking toward them.
        PlaceStudyControls();
        RefreshStudyIdentity();ApplyStudyLayout((allocationCell-1)/6);EnableSetupGrabs();RenderStudyStatus();
        studyInitializationComplete=true;
    }
    private void RefreshStudyIdentity()
    {
        participantCode=(technicalQualification||Smoke?"T":"P")+enrollmentSlot.ToString("D3");
        int cycle=(enrollmentSlot-1)/12,index=(enrollmentSlot-1)%12;
        int[] cells=new int[12];for(int i=0;i<12;i++)cells[i]=i+1;
        var rng=new System.Random(AllocationSeed+cycle);
        for(int i=cells.Length-1;i>0;i--){int j=rng.Next(i+1);int save=cells[i];cells[i]=cells[j];cells[j]=save;}
        allocationCell=cells[index];selectedOrder=allocationCell-1;
        if(ready&&stage==StudyStage.Setup&&layout!=(allocationCell-1)/6)
        {ResetStudyShapes();ApplyStudyLayout((allocationCell-1)/6);EnableSetupGrabs();}
    }
    private void ApplyStudyLayout(int next)
    {
        long began=Stopwatch.GetTimestamp();
        S08StudyLayout.Apply(geometry,next,geometrySeed);
        geometryBuildMs=(Stopwatch.GetTimestamp()-began)*TickMs;layout=next;
        string snapshot=geometry.CaptureSnapshot();
        string definition=S08StudyLayout.StableDefinition(snapshot,next);
        layoutHashes[next]=HashText(definition);
        geometryLog?.WriteLine(snapshot);geometryLog?.Flush();
        if(stem!=null)File.WriteAllText(stem+"_L"+next+"_geometry.json",definition);
        var list=new List<Bounds>();
        foreach(var c in geometry.Root.GetComponentsInChildren<Collider>())
            if(c.enabled && c.gameObject.activeInHierarchy && c.name.StartsWith("Clearance obstacle ",StringComparison.Ordinal))list.Add(c.bounds);
        obstacleBounds=list.ToArray();transitionFrames=2;
    }
    private static string HashText(string text)
    {using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();}
    public void RecordStudyAction(int action,string source,bool debounced)
    {
        if(studyActions==null||studyWritersClosed)return;
        studyActions.WriteLine(FormattableString.Invariant($"{participantCode},{session},{Time.realtimeSinceStartupAsDouble:F6},{Time.frameCount},{stage},{(stage==StudyStage.Live?liveIndex+1:0)},{attemptSerial},{(cuedShape>=0?((char)('A'+cuedShape)).ToString():"")},{action},{source},{(debounced?1:0)},{(active>=0?((char)('A'+active)).ToString():"")},{blocks[0].TurnSteps*45},{blocks[1].TurnSteps*45},{blocks[2].TurnSteps*45},{questionIndex},{questionValue},{requiredInput},{(technicalQualification||Smoke?1:0)}"));studyActions.Flush();
    }
    public void StudyAction(int action,string source="programmatic")
    {
        RecordStudyAction(action,source,false);
        if(action==17){FinishStudy("operator_stop");return;}
        if(action==16 || (complete && action==-1))
        {PlayerPrefs.SetInt("S08EnrollmentSlot",enrollmentSlot+(technicalQualification?0:1));PlayerPrefs.Save();SceneManager.LoadScene(SceneManager.GetActiveScene().name);return;}
        if(complete)return;
        if(action==-1){StudyPrimaryAction();return;}
        if(action>=0 && action<3){if(stage==StudyStage.Setup||stage==StudyStage.Practice||stage==StudyStage.Neutral||stage==StudyStage.Live)RotateBlock(action);return;}
        if(stage==StudyStage.Questionnaire)
        {
            int step=questionIndex<UsefulnessItem?5:1,lo=questionIndex==UsefulnessItem?1:0,hi=questionIndex<UsefulnessItem?100:questionIndex==UsefulnessItem?7:10;
            if(action==10||action==11)questionValue=Mathf.Clamp(questionValue+(action==10?-step:step),lo,hi);
            RenderStudyStatus();return;
        }
        if(stage!=StudyStage.Setup)return;
        if(action==10||action==11){enrollmentSlot=Mathf.Clamp(enrollmentSlot+(action==10?-1:1),1,9999);RefreshStudyIdentity();}
        if(action==12){technicalQualification=!technicalQualification;RefreshStudyIdentity();}
        if(action==13)portalPreview=portalPreview=="unknown"?"closed":portalPreview=="closed"?"open":"unknown";
        if(action==23){ResetStudyShapes();EnableSetupGrabs();}
        if(action==22){requiredInput=requiredInput=="auto"?"far":requiredInput=="far"?"near":"auto";inferPracticeInput=requiredInput=="auto";}
        if(action==14||action==15||action==21)
        {
            var localStarts=new Vector3[blocks.Length];var localTargets=new Vector3[blocks.Length];
            for(int i=0;i<blocks.Length;i++){localStarts[i]=board.InverseTransformPoint(blocks[i].Start);localTargets[i]=board.InverseTransformPoint(blocks[i].Target);}
            if(action==21)studyTablePositioned=false;
            else tableOffset=Mathf.Clamp(tableOffset+(action==14?-.10f:.10f),-1.5f,1.5f);
            PlaceStudyBoard(Camera.main);PlaceStudyControls();
            for(int i=0;i<blocks.Length;i++){blocks[i].Start=board.TransformPoint(localStarts[i]);blocks[i].Target=board.TransformPoint(localTargets[i]);blocks[i].TargetRotation=board.rotation*Quaternion.Euler(0,i*45,0);}
            ResetStudyShapes();ApplyStudyLayout(layout);EnableSetupGrabs();
        }
        RenderStudyStatus();
    }
    private void StudyPrimaryAction()
    {
        if(!ready)return;
        if(stage==StudyStage.Setup)
        {
            if(!technicalQualification&&enrollmentSlot>buildIdentity.targetEnrolled){Say("All "+TargetEnrolled+" enrollment slots are allocated. Stop this cohort.");return;}
            if(!S05BuildProbe.CanCollect||!modelReady){Say("Use the qualified Release ARM64 build.");return;}
            if(portalPreview!="closed"&&!Smoke){Say("Close Device Portal preview and set PREVIEW: CLOSED.");return;}
            studyStarted=true;running=true;practice=true;phase=0;condition=0;
            studyBegan=stageBegan=phaseStarted=Time.realtimeSinceStartupAsDouble;
            PlayerPrefs.SetInt("S08EnrollmentSlot",enrollmentSlot);PlayerPrefs.Save();
            PlayerPrefs.SetInt("S08TechnicalMode",technicalQualification?1:0);PlayerPrefs.Save();
            BuildTrialList();ResetStudyShapes();stage=StudyStage.Questionnaire;baselineQuestion=true;questionIndex=DiscomfortItem;questionValue=0;SaveStudyMetadata("baseline");Event("study_baseline_start");
        }
        else if(stage==StudyStage.Practice)
        {
            if(active>=0||!PracticeSatisfied||Time.realtimeSinceStartupAsDouble-practiceBegan<WarmupSeconds)return;
            EndActiveAttempt("practice_end");practice=false;neutralIndex=0;BeginNeutral();
        }
        else if(stage==StudyStage.LiveReady)BeginLiveBlock();
        else if(stage==StudyStage.Questionnaire)
        {
            questionnaires.WriteLine(FormattableString.Invariant($"{participantCode},{session},{liveIndex+1},L{layout},{questionIndex},{QuestionKey(questionIndex)},{questionValue},s08_short_rawtlx_v1"));questionnaires.Flush();
            if(questionIndex==DiscomfortItem&&questionValue==10){FinishStudy("participant_discomfort_stop");return;}
            if(baselineQuestion)
            {
                baselineQuestion=false;stage=StudyStage.Practice;practiceBegan=Time.realtimeSinceStartupAsDouble;
                ResetStudyShapes();StartCue(NextPracticeShape());SaveStudyMetadata("practice");Event("study_practice_start");RenderStudyStatus();return;
            }
            Event("questionnaire_answer_"+QuestionKey(questionIndex));questionIndex++;
            if(questionIndex==QuestionCount){stage=StudyStage.Rest;restBegan=Time.realtimeSinceStartupAsDouble;LockShapes();}
            else questionValue=questionIndex<UsefulnessItem?50:questionIndex==UsefulnessItem?4:0;
        }
        else if(stage==StudyStage.Rest && Time.realtimeSinceStartupAsDouble-restBegan>=BreakSeconds)
        {
            Event("rest_end");if(liveIndex==LiveBlocks-1){stage=StudyStage.ReplayReady;}else BeginLiveBlock();
        }
        else if(stage==StudyStage.ReplayReady)BeginStudyReplay();
        RenderStudyStatus();
    }
    private static string QuestionKey(int i)=>new[]{"mental_demand","physical_demand","temporal_demand","performance_higher_worse","effort","frustration","usefulness_1to7","discomfort_0to10"}[i];
    private bool PracticeSatisfied=>practiceSuccess[0]>=PracticeTarget&&practiceSuccess[1]>=PracticeTarget&&practiceSuccess[2]>=PracticeTarget;
    private int NextPracticeShape(){int m=Math.Min(practiceSuccess[0],Math.Min(practiceSuccess[1],practiceSuccess[2]));for(int i=0;i<3;i++)if(practiceSuccess[i]==m)return i;return 0;}
    private void BuildTrialList()
    {
        trialList=new int[300];var rng=new System.Random(AllocationSeed+enrollmentSlot*7919);
        for(int n=0;n<trialList.Length;n+=3)
        {int[] a={0,1,2};for(int i=2;i>0;i--){int j=rng.Next(i+1);int v=a[i];a[i]=a[j];a[j]=v;}for(int i=0;i<3;i++)trialList[n+i]=a[i];}
    }
    private void ResetStudyShapes()
    {
        if(active>=0){blocks[active].Held=false;blocks[active].Manipulator.ForceEndManipulation();active=-1;}
        foreach(Block b in blocks)
        {b.Held=false;b.ResetAt=double.PositiveInfinity;b.TurnSteps=0;b.PreparedRotation=board.rotation;b.Object.SetActive(true);b.Object.transform.SetPositionAndRotation(b.Start,b.PreparedRotation);int i=Array.IndexOf(blocks,b);if(turnLabels[i]!=null)turnLabels[i].text="TURN "+(char)('A'+i)+"\n0 deg";}
        policy.Reset();model?.Reset();fineAvailable=false;lastFineWork=0;motionHistory=false;filteredVelocity=Vector3.zero;scanning=false;
        ClearPreview();ClearRoute();LockShapes();
    }
    private void LockShapes()
    {
        foreach(Block b in blocks){if(b.Manipulator!=null)b.Manipulator.enabled=false;b.Collider.enabled=false;}
    }
    private void StartCue(int id)
    {
        ResetStudyShapes();cuedShape=id;attemptSerial++;attemptActive=true;cueTime=Time.realtimeSinceStartupAsDouble;grabAt=-1;currentInput="";
        blocks[id].Collider.enabled=true;blocks[id].Manipulator.enabled=true;UpdateStudyHighlights();
        if(stage==StudyStage.Live)blockAttempts[liveIndex]++;
        Event("study_cue",id);
    }
    private void EnableSetupGrabs()
    {
        if(stage!=StudyStage.Setup)return;
        foreach(Block b in blocks){b.Collider.enabled=true;b.Manipulator.enabled=true;}
        UpdateStudyHighlights();Physics.SyncTransforms();
    }
    private void UpdateStudyHighlights()
    {
        for(int i=0;i<blocks.Length;i++)
        {
            bool available=stage==StudyStage.Setup||i==cuedShape;
            blocks[i].Object.GetComponent<Renderer>().material.color=available?Colors[i]:Colors[i]*.30f;
        }
    }
    private bool StudyCanGrab(int id)=>active<0&&modelReady&&
        ((stage==StudyStage.Setup&&!studyStarted)||(StudyWorkActive&&!StudyReplaying&&attemptActive&&id==cuedShape&&S05BuildProbe.CanCollect));
    private bool StudyAcceptInput(bool near)=>Smoke||stage==StudyStage.Setup||
        (stage==StudyStage.Practice&&inferPracticeInput)||(near?requiredInput=="near":requiredInput=="far");
    private void RejectStudyGrab(int id,bool near,string reason)
    {
        // MRTK is still setting up its pointer list during OnManipulationStarted.
        // Ending it synchronously here clears that list underneath MRTK.
        rejectedGrabPositions[id]=blocks[id].Object.transform.position;rejectedGrabRotations[id]=blocks[id].Object.transform.rotation;
        rejectedStudyGrabs[id]=true;Event("grab_rejected_"+reason,id,near?"near":"far");
        Say(reason=="input_mode"?(requiredInput=="near"?"Use a close hand grab for this session.":"Use the hand ray and pinch for this session."):"Start practice, then grab the named bright shape.");
    }
    private void ProcessRejectedStudyGrabs()
    {
        for(int i=0;i<rejectedStudyGrabs.Length;i++)if(rejectedStudyGrabs[i])
        {rejectedStudyGrabs[i]=false;blocks[i].Manipulator.ForceEndManipulation();blocks[i].Object.transform.SetPositionAndRotation(rejectedGrabPositions[i],rejectedGrabRotations[i]);}
    }
    private bool ReleaseSetupGrab(int id)
    {
        if(stage!=StudyStage.Setup)return false;
        Block b=blocks[id];b.Held=false;active=-1;Physics.SyncTransforms();int queries=0;
        bool valid=geometry.TryLanding(b.Object.transform.position,Sizes[id],b.PreparedRotation,b.Collider,out Vector3 landing,ref queries);
        bool correct=GoalAt(b,b.Object.transform.position,landing,b.PreparedRotation,valid,out _,out _,out _);lastSetupCorrect=correct;
        if(correct)b.Object.transform.SetPositionAndRotation(landing,b.PreparedRotation);
        Event(correct?"setup_correct":"setup_incorrect",id,currentInput,valid,correct);
        feedback.color=correct?new Color(.3f,1,.4f):new Color(1,.72f,.25f);
        Say(correct?$"CORRECT {(char)('A'+id)}. Returning automatically.":$"{(char)('A'+id)} needs its matching goal and {id*45} deg. Returning automatically.");
        b.Collider.enabled=false;b.ResetAt=Time.realtimeSinceStartupAsDouble+.65;return true;
    }
    private void ProcessStudyAutoReturns(double now)
    {
        for(int id=0;id<blocks.Length;id++)
        {
            Block b=blocks[id];
            if(!b.Held&&now>=b.ResetAt)
            {
                b.ResetAt=double.PositiveInfinity;b.TurnSteps=0;b.PreparedRotation=board.rotation;
                b.Object.transform.SetPositionAndRotation(b.Start,b.PreparedRotation);
                if(turnLabels[id]!=null)turnLabels[id].text="TURN "+(char)('A'+id)+"\n0 deg";
                bool selectable=stage==StudyStage.Setup||(attemptActive&&id==cuedShape);
                b.Collider.enabled=selectable;b.Manipulator.enabled=selectable;Event("shape_auto_return",id);
            }
            if(b.Held)b.Object.transform.rotation=b.PreparedRotation;
        }
    }
    private void StudyOnGrab(int id,string input)
    {
        currentInput=input;
        if(stage==StudyStage.Setup){Say("Grab check: move your hand, then release. Start practice when ready.");return;}
        if(stage==StudyStage.Practice&&inferPracticeInput&&requiredInput!=input)
        {requiredInput=input;Event("practice_input_selected_"+input,id,input);SaveStudyMetadata("practice");}
        grabAt=Time.realtimeSinceStartupAsDouble;if(StudyNeutral)recordingTrace=studyTraces[neutralIndex];
    }
    private void StudyOnReleased(int id,bool goal,ReleaseRecord record)
    {
        if(endingAttempt)return;
        feedback.color=goal?new Color(.3f,1,.4f):new Color(1,.72f,.25f);
        if(stage==StudyStage.Practice){if(goal)practiceSuccess[id]++;attemptActive=false;cueAfter=Time.realtimeSinceStartupAsDouble+(Smoke?.02:.70);}
        else if(stage==StudyStage.Neutral||stage==StudyStage.Live)
        {
            bool late=Time.realtimeSinceStartupAsDouble-cueTime>=AttemptSeconds;
            CompleteStudyAttempt(late?"timeout":goal?"success":"fail_release",record);
        }
    }
    private void CompleteStudyAttempt(string outcome,ReleaseRecord record=null)
    {
        if(!attemptActive)return;
        double now=Time.realtimeSinceStartupAsDouble;int id=cuedShape;
        studyAttempts.WriteLine(FormattableString.Invariant($"{participantCode},{session},{stage},{(stage==StudyStage.Live?liveIndex+1:0)},L{layout},{Conditions[condition]},{attemptSerial},{(char)('A'+id)},{cueTime-studyBegan:F6},{(grabAt>=0?(grabAt-studyBegan).ToString("F6",Invariant):"")},{now-studyBegan:F6},{Math.Min(AttemptSeconds,now-cueTime):F6},{outcome},{(record!=null?record.PositionError.ToString("R",Invariant):"")},{(record!=null?record.OrientationError.ToString("R",Invariant):"")},{(record!=null?record.HeightError.ToString("R",Invariant):"")},{currentInput},{(record!=null?(record.RawGoal?"1":"0"):"")},{(record!=null?(record.ScoredGoal?"1":"0"):"")},{(record!=null?(record.UsedPreview?"1":"0"):"")},{(record!=null?(record.RawValid?"1":"0"):"")},{(record!=null?record.RawPositionError.ToString("R",Invariant):"")},{(record!=null?record.RawOrientationError.ToString("R",Invariant):"")},{(record!=null?record.RawHeightError.ToString("R",Invariant):"")},{(record!=null?record.ValidationMs.ToString("R",Invariant):"")}"));studyAttempts.Flush();
        if(stage==StudyStage.Live)
        {if(outcome=="success")blockSuccess[liveIndex]++;else if(outcome=="timeout")blockTimeouts[liveIndex]++;else if(outcome=="fail_release")blockFail[liveIndex]++;}
        if(stage==StudyStage.Neutral)
        {
            StudyTrace trace=studyTraces[neutralIndex];trace.status=outcome;
            if(trace.poses.Count>0){float first=trace.poses[0].t;foreach(StudyPose p in trace.poses)p.t-=first;}
            float duration=trace.poses.Count>1?trace.poses[trace.poses.Count-1].t:0;
            studyTraceLog.WriteLine(FormattableString.Invariant($"{participantCode},{session},{trace.id},L{trace.layout},{(char)('A'+trace.shape)},{trace.poses.Count},{duration:F6},{outcome}"));studyTraceLog.Flush();
            neutralIndex++;recordingTrace=null;SaveNeutralPack();
        }
        attemptActive=false;cueAfter=now+(Smoke?.02:.70);Event("study_attempt_"+outcome,id);
    }
    private void EndActiveAttempt(string reason)
    {
        if(!attemptActive)return;
        endingAttempt=true;
        if(active>=0){int id=active;blocks[id].Held=false;active=-1;blocks[id].Manipulator.ForceEndManipulation();}
        endingAttempt=false;
        if(stage==StudyStage.Neutral||stage==StudyStage.Live)CompleteStudyAttempt(reason);
        else attemptActive=false;
        ClearPreview();ClearRoute();LockShapes();
    }
    private void BeginNeutral()
    {
        inferPracticeInput=false;
        stage=StudyStage.Neutral;condition=0;practice=false;phase=0;stageBegan=Time.realtimeSinceStartupAsDouble;
        foreach(StudyTrace t in studyTraces)t.layout=(allocationCell-1)/6;
        ApplyStudyLayout(studyTraces[neutralIndex].layout);StartCue(studyTraces[neutralIndex].shape);Event("neutral_start");SaveStudyMetadata("neutral");
    }
    private void BeginLiveBlock()
    {
        liveIndex++;if(liveIndex>=LiveBlocks){stage=StudyStage.ReplayReady;return;}
        int first=(allocationCell-1)/6,perm=(allocationCell-1)%6;
        int nextLayout=first;
        condition=StudyPermutations[perm][liveIndex];
        ApplyStudyLayout(nextLayout);phase=liveIndex;practice=false;stage=StudyStage.Live;running=true;
        phaseStarted=stageBegan=Time.realtimeSinceStartupAsDouble;liveTrialCursor=0;
        StartCue(trialList[liveTrialCursor++]);Event("live_block_start");SaveStudyMetadata("live_block_"+(liveIndex+1));
    }
    private void EndLiveBlock(string status)
    {
        EndActiveAttempt(status=="complete"?"timeout":"cancel");LockShapes();
        double elapsed=Time.realtimeSinceStartupAsDouble-phaseStarted;
        studyBlocks.WriteLine(FormattableString.Invariant($"{participantCode},{session},{liveIndex+1},L{layout},{Conditions[condition]},{allocationCell},{OpportunitySeconds:F2},{elapsed:F6},{blockAttempts[liveIndex]},{blockSuccess[liveIndex]},{blockFail[liveIndex]},{blockTimeouts[liveIndex]},{status}"));studyBlocks.Flush();
        Event("live_block_end_"+status);stage=StudyStage.Questionnaire;questionIndex=0;questionValue=50;
    }
    private void StudyUpdate()
    {
        ProcessRejectedStudyGrabs();
        if(complete||idleSuspended)return;
        double now=Time.realtimeSinceStartupAsDouble;
        if(stage==StudyStage.Replay){AdvanceStudyReplay(now);RenderStudyStatusThrottled(now);return;}
        ProcessStudyAutoReturns(now);
        if(stage==StudyStage.Practice)
        {
            if(attemptActive&&now-cueTime>=AttemptSeconds)
            {EndActiveAttempt("practice_timeout");cueAfter=now+.70;Event("practice_attempt_timeout",cuedShape);Say("Try again. Use TURN before grabbing the bright shape.");}
            if(!attemptActive && now>=cueAfter)StartCue(NextPracticeShape());
            if(!Smoke&&now-practiceBegan>=300 && !PracticeSatisfied){FinishStudy("practice_incomplete");return;}
        }
        if(stage==StudyStage.Neutral||stage==StudyStage.Live)
        {
            if(attemptActive && now-cueTime>=AttemptSeconds)EndActiveAttempt("timeout");
            if(!attemptActive && now>=cueAfter)
            {
                if(stage==StudyStage.Neutral)
                {
                    if(neutralIndex==NeutralTraces){ResetStudyShapes();stage=StudyStage.LiveReady;Event("neutral_complete");}
                    else {int nl=studyTraces[neutralIndex].layout;if(nl!=layout)ApplyStudyLayout(nl);StartCue(studyTraces[neutralIndex].shape);}
                }
                else if(now-phaseStarted<OpportunitySeconds)StartCue(trialList[liveTrialCursor++%trialList.Length]);
            }
            if(stage==StudyStage.Live && now-phaseStarted>=BlockSeconds)EndLiveBlock("complete");
        }
        RenderStudyStatusThrottled(now);
    }
    private void RenderStudyStatusThrottled(double now){if(now>=nextStatus){nextStatus=now+.10;RenderStudyStatus();}}
    private void RenderStudyStatus()
    {
        if(instruction==null||startLabel==null)return;
        bool working=stage==StudyStage.Practice||stage==StudyStage.Neutral||stage==StudyStage.Live||stage==StudyStage.Replay;
        Transform parent=studyPanel;
        instruction.transform.SetParent(parent,false);instruction.transform.localPosition=new Vector3(0,.22f,0);
        feedback.transform.SetParent(parent,false);feedback.transform.localPosition=new Vector3(0,.15f,0);
        statusBackdrop.SetParent(parent,false);statusBackdrop.localPosition=new Vector3(0,.195f,.035f);
        valueBackdrop.gameObject.SetActive(stage==StudyStage.Setup||stage==StudyStage.Questionnaire);
        foreach(var pair in studyButtons)pair.Value.SetActive(false);
        foreach(var b in turnButtons)b.SetActive(stage==StudyStage.Setup||stage==StudyStage.Practice||stage==StudyStage.Neutral||stage==StudyStage.Live);
        valueLabel.gameObject.SetActive(stage==StudyStage.Setup||stage==StudyStage.Questionnaire);
        double now=Time.realtimeSinceStartupAsDouble;
        SetStudyButton(17,!complete,"STOP SESSION");
        if(stage==StudyStage.Setup)
        {
            instruction.text="OBJECT PLACEMENT STUDY\nTry grabbing and TURN, then start practice.";
            feedback.text="TURN cycles 0 / 45 / 90 deg. Goals: A 0, B 45, C 90.\nShapes return automatically after release.";
            valueLabel.text=participantCode+" | order "+allocationCell+"/12 | slot "+enrollmentSlot+"/"+TargetEnrolled;
            SetStudyButton(-1,technicalQualification||enrollmentSlot<=buildIdentity.targetEnrolled,"START PRACTICE");SetStudyButton(10,true,"-");SetStudyButton(11,true,"+");
            SetStudyButton(12,true,technicalQualification?"TECHNICAL CHECK":"USER SESSION");SetStudyButton(13,true,"PREVIEW: "+portalPreview.ToUpperInvariant());
            SetStudyButton(23,true,"RESET SHAPES");SetStudyButton(22,true,"INPUT: "+requiredInput.ToUpperInvariant());return;
        }
        if(stage==StudyStage.Practice)
        {
            instruction.text="PRACTICE - move "+(char)('A'+cuedShape)+" to its goal\nTURN first; wrist rotation stays fixed.";
            feedback.text=$"A {Math.Min(practiceSuccess[0],PracticeTarget)}/2 | B {Math.Min(practiceSuccess[1],PracticeTarget)}/2 | C {Math.Min(practiceSuccess[2],PracticeTarget)}/2 | {requiredInput}\nWarm-up {Math.Max(0,WarmupSeconds-(now-practiceBegan)):F0}s. Target {(char)('A'+cuedShape)}: {cuedShape*45} deg.";
            SetStudyButton(-1,PracticeSatisfied&&active<0&&now-practiceBegan>=WarmupSeconds,"RECORD MOTION");
        }
        else if(stage==StudyStage.Neutral)
        {instruction.text=$"MOVEMENT RECORDING {Math.Min(neutralIndex+1,NeutralTraces)}/{NeutralTraces}\nMove {(char)('A'+cuedShape)} to its goal. TURN first.";feedback.text="No route line in this recording. Continue after each release.";}
        else if(stage==StudyStage.LiveReady)
        {instruction.text="Movement recording saved.\nThree short task blocks follow.";feedback.text="Move each cued shape to its goal at a comfortable pace.";SetStudyButton(-1,true,"START TASK");}
        else if(stage==StudyStage.Live)
        {instruction.text=$"TASK {liveIndex+1}/{LiveBlocks} - {(attemptActive?"move "+(char)('A'+cuedShape):"wait")}\n{Math.Max(0,OpportunitySeconds-(now-phaseStarted)):F0}s remaining for new attempts";feedback.text="Follow the displayed guidance when useful. TURN before grab.";}
        else if(stage==StudyStage.Questionnaire)
        {instruction.text=baselineQuestion?"BEFORE PRACTICE\nCurrent discomfort (0-10)":$"TASK {liveIndex+1}/{LiveBlocks} - QUESTION {questionIndex+1}/{QuestionCount}\n{Questions[questionIndex]}";feedback.text=questionIndex==UsefulnessItem?"1 strongly disagree; 4 neither; 7 strongly agree":questionIndex==DiscomfortItem?"0 none; 10 too uncomfortable to continue":"0 low; 100 high (performance: 0 perfect, 100 failure)";valueLabel.text=questionValue.ToString(Invariant);SetStudyButton(10,true,"-");SetStudyButton(11,true,"+");SetStudyButton(-1,true,"CONFIRM ANSWER");}
        else if(stage==StudyStage.Rest)
        {instruction.text="SHORT REST\nYou can rest longer or stop the session.";feedback.text=$"Next available in {Math.Max(0,BreakSeconds-(now-restBegan)):F0}s";SetStudyButton(-1,now-restBegan>=BreakSeconds,liveIndex==LiveBlocks-1?"FINISH TASKS":"NEXT TASK");}
        else if(stage==StudyStage.ReplayReady)
        {instruction.text="Live tasks saved.\nAutomatic replay is ready.";feedback.text="No movement needed for replay. Keep the app open.";SetStudyButton(-1,true,"START REPLAY");}
        else if(stage==StudyStage.Replay)
        {instruction.text=$"AUTOMATIC REPLAY {Math.Max(1,replayIndex+1)}/{replayItems.Count}\nNo grabbing needed. Keep the app open.";feedback.text="Newly measured application timing; identical recorded motion.";}
        else
        {instruction.text=stage==StudyStage.Done?"SESSION SAVED":"SESSION STOPPED";feedback.text="Files are saved. Next participant can start without closing.";SetStudyButton(-1,true,"NEXT PARTICIPANT");}
        if(now<feedbackUntil && stage!=StudyStage.Questionnaire)feedback.text=feedbackMessage;
        else feedback.color=Color.white;
    }
    private void SetStudyButton(int id,bool visible,string label)
    {if(studyButtons.TryGetValue(id,out GameObject b)){b.SetActive(visible);b.GetComponentInChildren<TextMesh>(true).text=label;}}
    private void StudyFrameCaptured(Block block,int id,double now,float[] features,int mode,bool forecast,double infMs)
    {
        if(StudyNeutral&&block!=null&&recordingTrace!=null)
            recordingTrace.poses.Add(new StudyPose{t=(float)(now-block.GrabTime),position=board.InverseTransformPoint(block.Object.transform.position),rotation=Quaternion.Inverse(board.rotation)*block.PreparedRotation,velocity=new Vector3(features[10],0,features[11]),speed=features[14],headSpeed=features[15],headAngular=features[16]});
        pendingStudyStage=stage;pendingFine=mode==2;pendingReplayHasNext=false;pendingSourceDelta=0;
        string trace="",rep="",pose="",source="",delta="",has="0";
        if(StudyNeutral){trace=recordingTrace!=null?recordingTrace.id:"";}
        if(StudyReplaying&&replayIndex>=0&&replayPoseIndex>=0)
        {
            ReplayItem item=replayItems[replayIndex];StudyPose p=CurrentReplayPose;
            trace=item.trace.id;rep=item.repetition.ToString(Invariant);pose=replayPoseIndex.ToString(Invariant);source=p.t.ToString("R",Invariant);
            pendingReplayHasNext=replayPoseIndex+1<item.trace.poses.Count;
            pendingSourceDelta=pendingReplayHasNext?item.trace.poses[replayPoseIndex+1].t-p.t:0;
            delta=pendingSourceDelta.ToString("R",Invariant);has=pendingReplayHasNext?"1":"0";
        }
        pendingStudySuffix=FormattableString.Invariant($",{participantCode},{stage},{(stage==StudyStage.Live?liveIndex+1:0)},{attemptSerial},{trace},{rep},{pose},{source},{delta},{has},{layoutHashes[layout]},{(technicalQualification||Smoke?1:0)}");
    }
    private void StudyMeasuredInterval(double interval)
    {
        if(pendingStudyStage!=StudyStage.Replay||!pendingReplayHasNext)return;
        replayIntervals++;replayIntervalSum+=interval;if(interval>18)replayOver18++;if(interval>25)replayOver25++;
        replaySourceS+=pendingSourceDelta;if(pendingFine)replayFineS+=pendingSourceDelta;
    }
    private void SaveNeutralPack()
    {File.WriteAllText(stem+"_neutral_traces.json",JsonUtility.ToJson(new TracePack{protocol=Protocol,sessionId=session,participant=participantCode,modelSha=model!=null?model.ModelSha:"unavailable",traces=studyTraces},true));}
    private void BeginStudyReplay()
    {
        LockShapes();replayItems.Clear();var rng=new System.Random(AllocationSeed+enrollmentSlot*104729);
        for(int rep=0;rep<3;rep++)
        {
            var traces=new List<StudyTrace>(studyTraces);
            for(int i=traces.Count-1;i>0;i--){int j=rng.Next(i+1);StudyTrace v=traces[i];traces[i]=traces[j];traces[j]=v;}
            foreach(StudyTrace trace in traces)
            {
                if(trace.poses.Count<2 || trace.poses[trace.poses.Count-1].t<=0){Event("replay_trace_ineligible_"+trace.id);continue;}
                int offset=(rep+studyTraces.IndexOf(trace)+(allocationCell-1))%4;
                int[] order={0,1,3,2},codes={0,2,3,4};
                for(int p=0;p<4;p++)replayItems.Add(new ReplayItem{trace=trace,condition=codes[(order[p]+offset)%4],repetition=rep+1,position=p+1});
            }
        }
        using(var w=new StreamWriter(stem+"_replay_schedule.csv"))
        {w.WriteLine("trial_index,trace_id,condition,repetition,within_trace_position");for(int i=0;i<replayItems.Count;i++){var item=replayItems[i];w.WriteLine($"{i+1},{item.trace.id},{Conditions[item.condition]},{item.repetition},{item.position}");}}
        if(replayItems.Count==0){FinishStudy("replay_no_eligible_traces");return;}
        stage=StudyStage.Replay;practice=false;replayIndex=-1;replayPoseIndex=-1;replayPrepared=false;replayWaitUntil=Time.realtimeSinceStartupAsDouble;SaveStudyMetadata("replay");Event("replay_start");
    }
    private void AdvanceStudyReplay(double now)
    {
        if(replayPoseIndex>=0 && replayPoseIndex+1>=replayItems[replayIndex].trace.poses.Count)
        {
            SaveReplayTrial("complete");active=-1;foreach(Block b in blocks)b.Held=false;
            replayPoseIndex=-1;replayPrepared=false;replayWaitUntil=now+(Smoke?.01:.20);LockShapes();ClearRoute();ClearPreview();
        }
        if(replayPoseIndex<0)
        {
            if(now<replayWaitUntil)return;
            if(!replayPrepared)
            {
                replayIndex++;if(replayIndex==replayItems.Count){FinishStudy("complete");return;}
                ReplayItem next=replayItems[replayIndex];ApplyStudyLayout(next.trace.layout);ResetStudyShapes();
                condition=next.condition;phase=next.trace.layout;
                Event("replay_prepared",next.trace.shape);replayPrepared=true;
                // Setup, geometry serialization and hashing finish before the settling clock starts.
                // No measured source pose is active during this interval.
                replayWaitUntil=Time.realtimeSinceStartupAsDouble+(Smoke?.05:.25);return;
            }
            replayPrepared=false;ReplayItem item=replayItems[replayIndex];
            phaseStarted=now;active=item.trace.shape;transitionFrames=0;
            Block b=blocks[active];b.Held=true;b.Grab++;b.Collider.enabled=true;
            replayPoseIndex=0;replayIntervals=replayOver18=replayOver25=0;replayFineS=replaySourceS=replayIntervalSum=0;
            replayCallsStart=model.Calls;replayInferenceStart=model.TotalMs;Event("replay_trial_start",active);
        }
        else replayPoseIndex++;
        StudyPose pose=CurrentReplayPose;Block block=blocks[active];
        block.PreparedRotation=board.rotation*pose.rotation;block.GrabTime=now-pose.t;
        block.Object.transform.SetPositionAndRotation(board.TransformPoint(pose.position),block.PreparedRotation);
    }
    private void SaveReplayTrial(string status)
    {
        ReplayItem item=replayItems[replayIndex];
        replayRuns.WriteLine(FormattableString.Invariant($"{participantCode},{session},{item.trace.id},L{item.trace.layout},{Conditions[item.condition]},{item.repetition},{item.position},{item.trace.poses.Count},{replayIntervals},{replayOver18},{replayOver25},{replayIntervalSum:F6},{replayFineS:F9},{replaySourceS:F9},{model.Calls-replayCallsStart},{model.TotalMs-replayInferenceStart:F6},{status}"));replayRuns.Flush();Event("replay_trial_end_"+status);
    }
    private void SaveStudyMetadata(string status)
    {
        if(stem==null||model==null)return;
        var meta=new StudyMetadata{protocol=Protocol,sessionId=session,participant=participantCode,status=status,mode=technicalQualification||Smoke?"technical_qualification":"user_session",modelSha=model.ModelSha,geometry0Sha=layoutHashes[0],geometry1Sha=layoutHashes[1],portalPreview=portalPreview,portalPreviewSource=Smoke?"editor_automation":"operator_setup_selection",applicationVersion=Application.version,unityVersion=Application.unityVersion,operatingSystem=SystemInfo.operatingSystem,deviceAlias=Application.isEditor?"Editor_PC":"HL2_01",requiredInput=requiredInput,enrollmentSlot=enrollmentSlot,allocationCell=allocationCell,allocationSeed=AllocationSeed,trialSeed=AllocationSeed+enrollmentSlot*7919,replayRepetitions=3,nativeBuildFlags=S05BuildProbe.Flags,unityDevelopmentBuild=Debug.isDebugBuild,debuggerAttached=System.Diagnostics.Debugger.IsAttached,tableOffset=tableOffset,tablePosition=board.position,tableRotation=board.rotation,controlsPosition=studyPanel.position,unityBuildGuid=Application.isEditor?"Editor_not_a_deployed_build":Application.buildGUID,runtimeSourceSha=buildIdentity.sourceSha,buildIdentitySha=buildIdentitySha,buildIdentityVersion=buildIdentity.version,geometry0AssetSha=buildIdentity.geometry0AssetSha,geometry1AssetSha=buildIdentity.geometry1AssetSha,targetEnrolled=buildIdentity.targetEnrolled};
        File.WriteAllText(stem+"_session.json",JsonUtility.ToJson(meta,true));
    }
    private void StudyInterrupt(string reason)
    {if(studyStarted&&!complete)FinishStudy(reason);}
    private void StudyPauseChanged(bool paused)
    {
        if(!studyStarted||complete)return;
        bool idle=stage==StudyStage.Rest||stage==StudyStage.Questionnaire||stage==StudyStage.LiveReady||stage==StudyStage.ReplayReady;
        if(paused)
        {
            if(idle){idleSuspended=true;Event("idle_suspend");SaveStudyMetadata("idle_suspended_"+stage);}
            else FinishStudy("application_pause");
        }
        else if(idleSuspended){idleSuspended=false;Event("idle_resume");SaveStudyMetadata("idle_resumed_"+stage);}
    }
    private void FinishStudy(string reason)
    {
        if(complete)return;
        FlushPrevious();
        if(stage==StudyStage.Live)EndLiveBlock("interrupted");
        else if(stage==StudyStage.Replay && replayIndex>=0&&replayIndex<replayItems.Count&&replayPoseIndex>=0)SaveReplayTrial("interrupted");
        EndActiveAttempt("cancel");SaveNeutralPack();terminalReason=reason;
        Event("study_end_"+reason);stage=reason=="complete"?StudyStage.Done:StudyStage.Stopped;complete=true;running=false;
        LockShapes();ClearRoute();ClearPreview();SaveStudyMetadata(reason);
        File.WriteAllLines(stem+"_summary.txt",new[]{"protocol="+Protocol,"status="+reason,"participant="+participantCode,"technical_qualification="+(technicalQualification||Smoke),"allocation_cell="+allocationCell,"live_blocks_started="+(liveIndex+1),"neutral_traces="+studyTraces.Count,"replay_trials_scheduled="+replayItems.Count,"model_sha256="+model.ModelSha,"model_parity_cases="+model.ParityCases,"model_parity_max_error_ms="+model.ParityMaxErrorMs.ToString("R",Invariant),"native_build_flags="+S05BuildProbe.Flags,"model_changed=false","policy_reactive_threshold_ms=5","policy_predictive_h5_threshold_ms="+model.ThresholdH5.ToString("R",Invariant),"replay_is_one_pose_per_update=true","timing_is_application_interval_not_m2p=true","runtime_source_sha256="+buildIdentity.sourceSha,"build_identity_sha256="+buildIdentitySha,"unity_build_guid="+(Application.isEditor?"Editor":Application.buildGUID),"target_enrolled=12","apparatus_version=s08_final_pilot_1_3","practice_success_a="+practiceSuccess[0],"practice_success_b="+practiceSuccess[1],"practice_success_c="+practiceSuccess[2]});
        frames?.Flush();events?.Flush();geometryLog?.Flush();CloseStudyWriters();
        frames?.Dispose();events?.Dispose();geometryLog?.Dispose();frames=null;events=null;geometryLog=null;
        RenderStudyStatus();Debug.Log("[S08 user study] Saved "+reason+": "+stem);
    }
    private void CloseStudyWriters()
    {if(studyWritersClosed)return;studyAttempts?.Dispose();studyBlocks?.Dispose();questionnaires?.Dispose();replayRuns?.Dispose();studyTraceLog?.Dispose();studyActions?.Dispose();studyActions=null;studyWritersClosed=true;}
#if UNITY_EDITOR
    private double smokeGrabBegan;
    public bool EditorStudyReady=>ready&&studyInitializationComplete;
    public int EditorStudySlot=>enrollmentSlot;
    public void EditorNextParticipantCheck(){if(!StudyComplete||!Smoke)throw new InvalidOperationException("Next-person check requires completed technical flow.");technicalQualification=false;StudyAction(16);}
    public void EditorCaptureReviewImages(string folder)
    {
        if(UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline!=null)return;
        Directory.CreateDirectory(folder);
        CaptureEditorScene(Path.Combine(folder,"s08_setup.png"),studyPanel.position);
        StudyPrimaryAction();StudyPrimaryAction();
        CaptureEditorScene(Path.Combine(folder,"s08_task.png"),board.position+board.up*.10f,board.position-board.forward*.95f+Vector3.up*.65f);
    }
    private void CaptureEditorScene(string path,Vector3 target,Vector3? position=null)
    {
        var item=new GameObject("Temporary study review camera");var camera=item.AddComponent<Camera>();camera.CopyFrom(Camera.main);camera.enabled=false;
        camera.stereoTargetEye=StereoTargetEyeMask.None;camera.transform.position=position??Camera.main.transform.position;camera.transform.rotation=Quaternion.LookRotation(target-camera.transform.position,Vector3.up);
        camera.fieldOfView=65;camera.aspect=1.6f;camera.ResetProjectionMatrix();
        var rt=new RenderTexture(1280,800,24);var image=new Texture2D(1280,800,TextureFormat.RGB24,false);var old=RenderTexture.active;
        try{camera.targetTexture=rt;camera.Render();RenderTexture.active=rt;image.ReadPixels(new Rect(0,0,1280,800),0,0);image.Apply();File.WriteAllBytes(path,image.EncodeToPNG());}
        finally{RenderTexture.active=old;camera.targetTexture=null;rt.Release();DestroyImmediate(image);DestroyImmediate(rt);DestroyImmediate(item);}
    }
    public void VerifyStudyReadyControls()
    {
        if(!ready||stage!=StudyStage.Setup||studyPanel.IsChildOf(Camera.main.transform))throw new InvalidOperationException("Ready controls are not world-locked.");
        VerifyStudyTableFacing();VerifyStudyControlsOffTable();
        Physics.SyncTransforms();
        foreach(int id in new[]{-1,0,1,2,10,11,12,13,17,22,23})
        {
            GameObject button=studyButtons[id];Collider target=button.GetComponent<Collider>();
            if(!button.activeInHierarchy||target==null||button.GetComponent<S08StudyAction>()==null)throw new InvalidOperationException("Study control is unavailable.");
            Vector3 direction=target.bounds.center-Camera.main.transform.position;
            RaycastHit[] hits=Physics.RaycastAll(Camera.main.transform.position,direction.normalized,direction.magnitude+.02f,~0,QueryTriggerInteraction.Ignore);
            Array.Sort(hits,(a,b)=>a.distance.CompareTo(b.distance));
            if(hits.Length==0||hits[0].collider!=target)throw new InvalidOperationException("Another collider blocks study control "+id+": "+(hits.Length==0?"no hit":hits[0].collider.name));
        }
    }
    private void VerifyStudyTableFacing()
    {
        Vector3 forward=Vector3.ProjectOnPlane(Camera.main.transform.forward,Vector3.up).normalized;
        if(Vector3.Dot(board.forward,forward)<.999f)throw new InvalidOperationException("Table did not turn with the setup heading.");
    }
    private void VerifyStudyControlsOffTable()
    {
        if(studyPanel.IsChildOf(board))throw new InvalidOperationException("Study controls are still parented to the table.");
        foreach(var pair in studyButtons)
        {
            Vector3 local=board.InverseTransformPoint(pair.Value.transform.position);
            if(Mathf.Abs(local.x)<.68f&&Mathf.Abs(local.z)<.46f)throw new InvalidOperationException("Study button covers the tabletop: "+pair.Key);
        }
    }
    private bool editorFacingChecked;
    private void VerifyStudyTurnedRecenter()
    {
        if(editorFacingChecked)return;editorFacingChecked=true;
        var viewer=Camera.main.transform;Quaternion original=viewer.rotation;
        var starts=new Vector3[blocks.Length];var goals=new Vector3[blocks.Length];
        for(int i=0;i<blocks.Length;i++){starts[i]=board.InverseTransformPoint(blocks[i].Start);goals[i]=board.InverseTransformPoint(blocks[i].Target);}
        try
        {
            viewer.rotation=Quaternion.AngleAxis(37,Vector3.up)*original;StudyAction(21);VerifyStudyTableFacing();VerifyStudyControlsOffTable();
            for(int i=0;i<blocks.Length;i++)
                if(Vector3.Distance(starts[i],board.InverseTransformPoint(blocks[i].Start))>.00001f||Vector3.Distance(goals[i],board.InverseTransformPoint(blocks[i].Target))>.00001f)throw new InvalidOperationException("Recenter changed local pickup/goal geometry.");
        }
        finally{viewer.rotation=original;StudyAction(21);}
        string folder=Path.Combine(Application.dataPath,"../Temp/S08Qualification");Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"table_ui_checks.json"),"{\"heading_change_degrees\":37,\"table_facing_verified\":true,\"buttons_off_table\":true,\"local_pickup_goal_preserved\":true}");
    }
    private sealed class StudyPointerResult : IPointerResult
    {
        public GameObject Target;public Vector3 Hit,Origin;
        public Vector3 StartPoint=>Origin;
        public Microsoft.MixedReality.Toolkit.Physics.FocusDetails Details=>new Microsoft.MixedReality.Toolkit.Physics.FocusDetails{Object=Target,Point=Hit,Normal=Vector3.up,RayDistance=Vector3.Distance(Origin,Hit)};
        public GameObject CurrentPointerTarget=>Target;
        public GameObject PreviousPointerTarget=>null;
        public int RayStepIndex=>0;
    }
    private class StudyTestPointer : IMixedRealityPointer
    {
        private static uint nextId=10000;
        public IMixedRealityController Controller{get;set;}
        public uint PointerId{get;}=++nextId;
        public string PointerName{get;set;}="S08 editor integration pointer";
        public IMixedRealityInputSource InputSourceParent{get;set;}
        public IMixedRealityCursor BaseCursor{get;set;}
        public ICursorModifier CursorModifier{get;set;}
        public bool IsInteractionEnabled=>true;
        public bool IsActive{get;set;}=true;
        public bool IsFocusLocked{get;set;}
        public bool IsTargetPositionLockedOnFocusLock{get;set;}
        public Microsoft.MixedReality.Toolkit.Physics.RayStep[] Rays=>new[]{new Microsoft.MixedReality.Toolkit.Physics.RayStep(Position,Result.Details.Point)};
        public LayerMask[] PrioritizedLayerMasksOverride{get;set;}
        public IMixedRealityFocusHandler FocusTarget{get;set;}
        public IPointerResult Result{get;set;}
        public Microsoft.MixedReality.Toolkit.Physics.SceneQueryType SceneQueryType{get;set;}
        public float SphereCastRadius{get;set;}
        public Vector3 Position{get;set;}
        public Quaternion Rotation{get;set;}=Quaternion.identity;
        public void OnPreSceneQuery(){}
        public void OnPostSceneQuery(){}
        public void OnPreCurrentPointerTargetChange(){}
        public void Reset(){}
        public new bool Equals(object a,object b)=>ReferenceEquals(a,b);
        public int GetHashCode(object obj)=>obj==null?0:obj.GetHashCode();
    }
    private sealed class StudyTestNearPointer : StudyTestPointer,IMixedRealityNearPointer
    {
        public bool IsNearObject=>true;
        public bool TryGetNearGraspPoint(out Vector3 p){p=Position;return true;}
        public bool TryGetDistanceToNearestSurface(out float d){d=0;return true;}
        public bool TryGetNormalToNearestSurface(out Vector3 n){n=Vector3.up;return true;}
    }
    private MixedRealityPointerEventData StudyPointerEvent(StudyTestPointer pointer)
    {
        var data=new MixedRealityPointerEventData(UnityEngine.EventSystems.EventSystem.current);
        data.Initialize(pointer,Microsoft.MixedReality.Toolkit.Input.MixedRealityInputAction.None,
            Microsoft.MixedReality.Toolkit.Utilities.Handedness.Right,pointer.InputSourceParent);
        return data;
    }
    private StudyTestPointer MakeStudyTestPointer(Block block,bool near)
    {
        StudyTestPointer pointer=near?(StudyTestPointer)new StudyTestNearPointer():new StudyTestPointer();
        pointer.Position=near?block.Object.transform.position:Camera.main.transform.position;
        Vector3 direction=block.Object.transform.position-pointer.Position;
        pointer.Rotation=direction.sqrMagnitude>.0001f?Quaternion.LookRotation(direction):board.rotation;
        pointer.Result=new StudyPointerResult{Target=block.Object,Hit=block.Object.transform.position,Origin=pointer.Position};
        pointer.InputSourceParent=Microsoft.MixedReality.Toolkit.CoreServices.InputSystem.RequestNewGenericInputSource("S08 editor pointer regression",new IMixedRealityPointer[]{pointer},InputSourceType.Hand);
        return pointer;
    }
    private bool studyPointerChecked;
    private void VerifyStudyPointerInteraction()
    {
        if(studyPointerChecked)return;studyPointerChecked=true;
        float minimum=float.PositiveInfinity;
        for(int mode=0;mode<2;mode++)for(int id=0;id<3;id++)
        {
            ResetStudyShapes();EnableSetupGrabs();Block block=blocks[id];
            if(!block.Collider.enabled||!block.Manipulator.enabled||block.Object.GetComponent<Rigidbody>()!=null)throw new InvalidOperationException("Setup shape is not directly manipulable.");
            StudyTestPointer pointer=MakeStudyTestPointer(block,mode==1);
            block.Manipulator.OnPointerDown(StudyPointerEvent(pointer));
            if(active!=id||!block.Held)throw new InvalidOperationException("MRTK pointer down did not start shape grab.");
            Vector3 before=block.Object.transform.position;
            pointer.Position+=board.right*.04f+board.up*.025f;
            for(int step=0;step<5;step++)block.Manipulator.OnPointerDragged(StudyPointerEvent(pointer));
            float distance=Vector3.Distance(before,block.Object.transform.position);minimum=Mathf.Min(minimum,distance);
            if(distance<.005f)throw new InvalidOperationException("MRTK pointer drag did not move shape.");
            block.Manipulator.OnPointerUp(StudyPointerEvent(pointer));
            if(active!=-1||block.Held||double.IsPositiveInfinity(block.ResetAt))throw new InvalidOperationException("Setup release did not schedule automatic return.");
            ProcessStudyAutoReturns(block.ResetAt+.001);
            if(!block.Collider.enabled||Vector3.Distance(block.Object.transform.position,block.Start)>.00001f)throw new InvalidOperationException("Automatic return did not restore selectable setup shape.");
        }
        ResetStudyShapes();EnableSetupGrabs();studyStarted=true;
        try
        {
            var pointer=MakeStudyTestPointer(blocks[0],false);
            blocks[0].Manipulator.OnPointerDown(StudyPointerEvent(pointer));
            if(active!=-1||!rejectedStudyGrabs[0])throw new InvalidOperationException("Rejected grab was not queued.");
            ProcessRejectedStudyGrabs();
            if(rejectedStudyGrabs[0])throw new InvalidOperationException("Rejected grab was not ended safely.");
        }
        finally{studyStarted=false;ResetStudyShapes();EnableSetupGrabs();}
        Vector3 view=board.position+board.up*.35f-Camera.main.transform.position;
        Vector3 toStart=Quaternion.Inverse(Quaternion.LookRotation(view,Vector3.up))*(startButton.transform.position-Camera.main.transform.position);
        float horizontal=Mathf.Abs(Mathf.Atan2(toStart.x,toStart.z)*Mathf.Rad2Deg);
        float vertical=Mathf.Abs(Mathf.Atan2(toStart.y,toStart.z)*Mathf.Rad2Deg);
        if(horizontal>21.5f||vertical>14.5f)throw new InvalidOperationException("Start control is outside the normal table-facing field of view.");
        string folder=Path.Combine(Application.dataPath,"../Temp/S08Qualification");Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"pointer_interaction_checks.json"),
            FormattableString.Invariant($"{{\"mrtk_pointer_grab_drag_release_checks\":6,\"near_checks\":3,\"far_checks\":3,\"minimum_movement_m\":{minimum:R},\"deferred_rejection_passed\":true,\"start_horizontal_deg\":{horizontal:R},\"start_vertical_deg\":{vertical:R},\"table_controls_removed\":true,\"headset_hand_tracking_verified\":false}}"));
    }

    private bool finalPilotUsabilityChecked;
    private void VerifyStudyRotationAndReturn()
    {
        if(finalPilotUsabilityChecked)return;finalPilotUsabilityChecked=true;
        int oldPlaced=placed,oldMisses=misses;
        for(int id=0;id<3;id++)
        {
            ResetStudyShapes();EnableSetupGrabs();Block b=blocks[id];
            for(int press=0;press<id;press++)StudyAction(id,"editor_rotation_test");
            if(Quaternion.Angle(b.PreparedRotation,b.TargetRotation)>.01f)throw new InvalidOperationException("Required rotation is not reachable with TURN.");
            var pointer=MakeStudyTestPointer(b,true);
            b.Manipulator.OnPointerDown(StudyPointerEvent(pointer));
            b.Object.transform.SetPositionAndRotation(b.Target,b.PreparedRotation);
            b.Manipulator.OnPointerUp(StudyPointerEvent(pointer));
            if(!lastSetupCorrect||double.IsPositiveInfinity(b.ResetAt)||b.Collider.enabled)throw new InvalidOperationException("Correct setup placement did not validate and schedule return.");
            double due=b.ResetAt;
            ProcessStudyAutoReturns(due-.001);
            if(Vector3.Distance(b.Object.transform.position,b.Target)>.001f)throw new InvalidOperationException("Shape returned before feedback delay.");
            ProcessStudyAutoReturns(due+.001);
            if(Vector3.Distance(b.Object.transform.position,b.Start)>.00001f||b.TurnSteps!=0||!b.Collider.enabled||!b.Manipulator.enabled)throw new InvalidOperationException("Automatic return did not restore the original selectable pose.");
            for(int step=1;step<=3;step++)
            {
                StudyAction(id,"editor_rotation_test");
                if(b.TurnSteps!=step%3)throw new InvalidOperationException("TURN does not cycle 0/45/90 degrees.");
            }
        }
        if(placed!=oldPlaced||misses!=oldMisses)throw new InvalidOperationException("Unscored setup check polluted evaluation counts.");
        ResetStudyShapes();EnableSetupGrabs();
        string folder=Path.Combine(Application.dataPath,"../Temp/S08Qualification");Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,"final_pilot_usability_checks.json"),
            "{\"required_angles_deg\":[0,45,90],\"correct_setup_returns\":3,\"rotation_cycle_checks\":9,\"early_return_prevented\":true,\"manual_reset_used_for_return\":false,\"setup_results_unscored\":true,\"practice_success_target_per_shape\":2,\"clock\":\"explicit deadline checks in editor; native Update uses real time\",\"headset_verified\":false}");
    }

    public void DriveStudySmoke()
    {
        if(!ready||!studyInitializationComplete||complete)return;
        if(stage==StudyStage.Setup){VerifyStudyTurnedRecenter();VerifyStudyReadyControls();VerifyStudyPointerInteraction();VerifyStudyRotationAndReturn();technicalQualification=true;portalPreview="closed";StudyPrimaryAction();return;}
        if(stage==StudyStage.Rest)
        {
            StudyPauseChanged(true);if(complete||!idleSuspended)throw new InvalidOperationException("Rest suspension aborted the visit.");
            StudyPauseChanged(false);if(idleSuspended)throw new InvalidOperationException("Rest resume failed.");
            StudyPrimaryAction();return;
        }
        if(stage==StudyStage.Questionnaire||stage==StudyStage.LiveReady||stage==StudyStage.ReplayReady){StudyPrimaryAction();return;}
        if(stage==StudyStage.Practice&&PracticeSatisfied&&active<0&&Time.realtimeSinceStartupAsDouble-practiceBegan>=WarmupSeconds){StudyPrimaryAction();return;}
        if(!StudyWorkActive||StudyReplaying||!attemptActive)return;
        double now=Time.realtimeSinceStartupAsDouble;
        if(active<0)
        {
            Block b=blocks[cuedShape];b.PreparedRotation=b.TargetRotation;b.TurnSteps=cuedShape;
            b.Manipulator.OnManipulationStarted.Invoke(new Microsoft.MixedReality.Toolkit.UI.ManipulationEventData{ManipulationSource=b.Object});smokeGrabBegan=now;
        }
        if(active<0)return;
        Block block=blocks[active];float t=Mathf.Clamp01((float)((now-smokeGrabBegan)/.16));
        block.Object.transform.SetPositionAndRotation(Vector3.Lerp(block.Start,block.Target,t)+board.up*(.03f*Mathf.Sin(t*Mathf.PI)),block.PreparedRotation);
        if(t>=1)block.Manipulator.OnManipulationEnded.Invoke(new Microsoft.MixedReality.Toolkit.UI.ManipulationEventData{ManipulationSource=block.Object});
    }
#endif
}
