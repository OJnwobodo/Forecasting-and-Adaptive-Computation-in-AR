using System;
using System.IO;
using System.Linq;
using System.Globalization;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class S07ClearanceReplayEditor
{
    private const string Scene="Assets/Scenes/S07_ClearanceMatchedReplay.unity",Key="S07ReplaySmoke",Next=Key+"Next";
    private static readonly string Project=Directory.GetParent(Application.dataPath).FullName;
    private static readonly string Request=Path.Combine(Project,"Temp/S07Replay.request"),Status=Path.Combine(Project,"Temp/S07Replay.status.json");
    private static double lastPoll,started;private static S07ReplayQuality quality;
    [Serializable] private sealed class Progress {public string stage,message,utc,artifact;}
    static S07ClearanceReplayEditor(){EditorApplication.update+=Tick;File.WriteAllText(Path.Combine(Project,"Temp/S07Replay.compiled_version"),"s07_ui_v4_room_table_controls");}
    private static void Report(string stage,string message,string artifact="")
    {Directory.CreateDirectory(Path.GetDirectoryName(Status));File.WriteAllText(Status,JsonUtility.ToJson(new Progress{stage=stage,message=message,artifact=artifact,utc=DateTime.UtcNow.ToString("o")},true));Debug.Log("[S07 editor] "+stage+": "+message);}
    [MenuItem("Tools/Final Replay/Create and Open Replay")]
    public static void Open()
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Stop Play before opening replay.");
        var active=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if(active.isDirty && !EditorSceneManager.SaveScene(active,"Assets/Scenes/S07_PreReplayUnsaved_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss")+".unity",true))
            throw new InvalidOperationException("Cannot preserve unsaved work.");
        if(AssetDatabase.LoadAssetAtPath<SceneAsset>(Scene)!=null){EditorSceneManager.OpenScene(Scene);return;}
        if(!AssetDatabase.CopyAsset("Assets/Scenes/S06_ClearanceTcnSelfTest.unity",Scene))throw new InvalidOperationException("Cannot clone S06 scene.");
        var scene=EditorSceneManager.OpenScene(Scene);var original=UnityEngine.Object.FindObjectsOfType<S06ClearanceTcnTask>(true).Single();
        Material basis=(Material)new SerializedObject(original).FindProperty("baseMaterial").objectReferenceValue;original.gameObject.SetActive(false);
        var item=new GameObject("FinalAutomaticReplay");var settings=new SerializedObject(item.AddComponent<S07ClearanceReplayTask>());
        settings.FindProperty("baseMaterial").objectReferenceValue=basis;settings.ApplyModifiedPropertiesWithoutUndo();
        if(!EditorSceneManager.SaveScene(scene,Scene))throw new InvalidOperationException("Cannot save replay scene.");
        AssetDatabase.SaveAssets();Selection.activeGameObject=item;Report("scene_ready","Separate replay scene saved.",Scene);
    }
    [MenuItem("Tools/Final Replay/Check Then Audit And Export ARM64")]
    public static void Pipeline(){SessionState.SetString(Next,"quality_export");Smoke();}
    [MenuItem("Tools/Final Replay/Run Editor Checks")]
    public static void Smoke()
    {
        Open();SessionState.SetBool(Key,true);SessionState.SetFloat(Key+"Started",(float)EditorApplication.timeSinceStartup);
        EditorApplication.isPaused=false;EditorApplication.isPlaying=true;Report("smoke_running","Checking all fixed replay trials in the editor.");
    }
    [MenuItem("Tools/Final Replay/Run Offline Quality Audit")]
    public static void Quality(){QualityFromRecords(SessionState.GetString(Key+"SmokeStem","")+"_frames.csv");}
    public static void QualityFromRecords(string recordedFrames)
    {
        Open();if(quality!=null)throw new InvalidOperationException("Quality pass already running.");
        var task=UnityEngine.Object.FindObjectsOfType<S07ClearanceReplayTask>(true).Single();
        var basis=(Material)new SerializedObject(task).FindProperty("baseMaterial").objectReferenceValue;
        var asset=Resources.Load<TextAsset>("s07_replay_pack");var pack=S07ReplayData.Load(asset);
        string folder=Application.persistentDataPath;Directory.CreateDirectory(folder);
        string stem=Path.Combine(folder,"S07_ClearanceReplayQuality_Editor_PC_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff"));
        quality=new S07ReplayQuality(pack,S07ReplayData.Sha(asset.bytes),basis,stem,File.Exists(recordedFrames)?recordedFrames:"");started=EditorApplication.timeSinceStartup;
        Report("quality_running","Offline route check: "+quality.Cases+" common poses.",stem);
    }
    private static void Tick()
    {
        try
        {
            if(EditorApplication.isCompiling || EditorApplication.isUpdating)return;
            if(EditorApplication.timeSinceStartup-lastPoll>1)
            {
                lastPoll=EditorApplication.timeSinceStartup;
                if(File.Exists(Request) && !EditorApplication.isPlayingOrWillChangePlaymode && quality==null)
                {
                    string command=File.ReadAllText(Request).Trim();File.Delete(Request);
                    if(command=="preview"){Open();SessionState.SetString(Next,"");SessionState.SetBool(Key,false);SessionState.SetBool(Key+"Preview",true);EditorApplication.isPlaying=true;Report("ui_preview_running","Checking forward controls without starting data collection.");}else if(command=="open")Open();else if(command=="pipeline")Pipeline();else if(command=="smoke")Smoke();else if(command=="quality")Quality();else if(command=="export")Export();
                    else if(command.StartsWith("quality_records:",StringComparison.Ordinal))QualityFromRecords(command.Substring("quality_records:".Length));
                    else throw new InvalidOperationException("Unknown S07 request.");
                    return;
                }
            }
            if(SessionState.GetBool(Key+"Preview",false) && EditorApplication.isPlaying)
            {
                var preview=UnityEngine.Object.FindObjectOfType<S07ClearanceReplayTask>();
                if(preview!=null && preview.HasFailed)throw new InvalidOperationException("Replay UI startup failed.");
                if(preview==null || !preview.IsReady)return;
                preview.VerifyReadyControls();SessionState.SetBool(Key+"Preview",false);
                Report("ui_preview_passed","Start button visible ahead; pointer ray unobstructed; no recording started.");return;
            }
            if(SessionState.GetBool(Key,false))
            {
                if(EditorApplication.timeSinceStartup-SessionState.GetFloat(Key+"Started",0)>900)throw new InvalidOperationException("Editor replay check timed out.");
                if(!EditorApplication.isPlaying)return;
                var task=UnityEngine.Object.FindObjectOfType<S07ClearanceReplayTask>();if(task==null)return;
                if(task.HasFailed)throw new InvalidOperationException("Replay runtime reported failure.");
                if(EditorApplication.isPaused)EditorApplication.isPaused=false;
                if(!task.IsComplete)return;
                Verify(task.LogStem);SessionState.SetString(Key+"SmokeStem",task.LogStem);SessionState.SetBool(Key,false);SessionState.SetString(Key+"LastCheckedPack",S07ReplayData.Sha(Resources.Load<TextAsset>("s07_replay_pack").bytes));
                EditorApplication.isPlaying=false;Report("smoke_passed","All 140 scheduled clips completed; causal timing and data schemas checked.",task.LogStem);return;
            }
            if(EditorApplication.isPlayingOrWillChangePlaymode)return;
            if(quality!=null)
            {
                quality.Step();
                if(quality.Complete)
                {
                    string stem=quality.LogStem;int n=quality.Cases;
                    string[] lines=File.ReadAllLines(stem+"_quality.csv");int width=lines[0].Split(',').Length;
                    if(lines.Length!=1+2*n || lines.Skip(1).Any(x=>x.Split(',').Length!=width))throw new InvalidOperationException("Quality schema/coverage failed.");
                    quality.Dispose();quality=null;SessionState.SetString(Key+"LastQualityPack",S07ReplayData.Sha(Resources.Load<TextAsset>("s07_replay_pack").bytes));
                    Report("quality_passed","Offline quality pass completed: "+n+" common poses, both service modes.",stem);
                    if(SessionState.GetString(Next,"")=="quality_export")SessionState.SetString(Next,"export");return;
                }
                if(EditorApplication.timeSinceStartup-started>10 && quality.Done%10==0)Report("quality_running",quality.Done+" / "+quality.Cases+" common poses checked.",quality.LogStem);
                return;
            }
            string next=SessionState.GetString(Next,"");
            if(next=="quality_export"){SessionState.SetString(Next,"quality_export");Quality();}
            else if(next=="export"){SessionState.SetString(Next,"");Export();}
        }
        catch(Exception error)
        {
            SessionState.SetBool(Key,false);SessionState.SetString(Next,"");if(EditorApplication.isPlaying)EditorApplication.isPlaying=false;
            quality?.Dispose();quality=null;Report("failed",error.ToString());Debug.LogException(error);
        }
    }
    private static void Verify(string stem)
    {
        var text=File.ReadAllText(stem+"_summary.txt");foreach(string value in new[]{"status=complete","schedule_entries_completed=140","evaluation_trials=135","calibration_traces=5","evaluation_traces=15","evaluation_repetitions=3","model_parity_cases=64"})
            if(!text.Contains(value))throw new InvalidOperationException("Missing replay check: "+value);
        string[] lines=File.ReadAllLines(stem+"_frames.csv"),header=lines[0].Split(',');var rows=lines.Skip(1).Select(l=>l.Split(',')).ToArray();
        if(rows.Length<1000 || rows.Any(r=>r.Length!=header.Length))throw new InvalidOperationException("Frame schema mismatch.");
        Func<string,int> col=name=>{int i=Array.IndexOf(header,name);if(i<0)throw new InvalidOperationException("Missing "+name);return i;};
        var eval=rows.Where(r=>r[col("stage")]=="evaluation").ToArray();
        if(eval.Select(r=>r[col("schedule_index")]).Distinct().Count()!=135 || eval.Any(r=>r[col("calibration_frozen")]!="1"))throw new InvalidOperationException("Evaluation coverage/freeze failed.");
        foreach(string condition in S07ReplayData.Conditions)
        {
            var arm=eval.Where(r=>r[col("condition")]==condition).ToArray();
            if(arm.Length==0 || arm.Select(r=>r[col("schedule_index")]).Distinct().Count()!=45)throw new InvalidOperationException("Condition missing repetitions.");
            if(condition=="matched_reactive" && arm.Any(r=>r[col("tcn_valid")]!="0"))throw new InvalidOperationException("Pure reactive ran inference.");
        }
        foreach(var row in rows.Where(r=>r[col("tcn_valid")]=="1"))
        {
            if(long.Parse(row[col("feature_cutoff_ticks")])>long.Parse(row[col("inference_started_ticks")]) || long.Parse(row[col("inference_started_ticks")])>long.Parse(row[col("inference_ended_ticks")]) ||
                long.Parse(row[col("inference_ended_ticks")])>long.Parse(row[col("job_started_ticks")]))throw new InvalidOperationException("Noncausal inference.");
            if(row[col("service_mode")]=="1" && row[col("cut_this_frame")]!="1")throw new InvalidOperationException("Inference after coarse cut.");
        }
        foreach(var row in eval)if(long.Parse(row[col("freeze_ticks")])>long.Parse(row[col("job_started_ticks")]))throw new InvalidOperationException("Evaluation before freeze.");
        string[] run=File.ReadAllLines(stem+"_runs.csv");int rw=run[0].Split(',').Length;if(run.Skip(1).Any(r=>r.Split(',').Length!=rw))throw new InvalidOperationException("Run schema mismatch.");
        Debug.Log("[S07 replay] EDITOR CHECKS PASSED: fixed 20-trace manifest; 140 scheduled clips; 135 evaluation clips; calibration freeze; causal input timing; pure reactive inference isolation; schemas. Synthetic editor timing is not headset evidence.");
    }
    [MenuItem("Tools/Final Replay/Export ARM64")]
    public static void Export()
    {
        Open();string hash=S07ReplayData.Sha(Resources.Load<TextAsset>("s07_replay_pack").bytes);
        if(SessionState.GetString(Key+"LastCheckedPack","")!=hash || SessionState.GetString(Key+"LastQualityPack","")!=hash)
            throw new InvalidOperationException("Run editor checks and offline quality for this exact pack before export.");
        string output="E:/ClearanceReplayFinalBuild/ReadyV4";
        if(Directory.Exists(output))throw new InvalidOperationException("Replay output exists; preserve it before another export.");
        PlayerSettings.enableFrameTimingStats=true;EditorUserBuildSettings.wsaArchitecture="ARM64";EditorUserBuildSettings.wsaUWPBuildType=WSAUWPBuildType.D3D;
        EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(Scene,true)};
        Report("export_started","Exporting separate ARM64 solution.",output);
        BuildReport report=BuildPipeline.BuildPlayer(new BuildPlayerOptions{scenes=new[]{Scene},locationPathName=output,target=BuildTarget.WSAPlayer,options=BuildOptions.Development});
        if(report.summary.result!=BuildResult.Succeeded)throw new InvalidOperationException("Replay export failed: "+report.summary.result+", errors "+report.summary.totalErrors);
        File.WriteAllText("E:/ClearanceReplayFinalBuild/OPEN_FINAL_BUILD.txt","Open ReadyV4/LatencyGym.sln for the corrected forward-control replay export. Ready is the older low-control layout; other folders contain internal exports. Deploy Release ARM64. Start the installed app without the debugger, close Device Portal live preview, press START REPLAY once, and keep the headset still until REPLAY COMPLETE. No grabbing is needed.\n");
        Report("export_succeeded","ARM64 export succeeded; "+report.summary.totalErrors+" errors; "+report.summary.totalTime.TotalSeconds.ToString("F1",CultureInfo.InvariantCulture)+" seconds.",output+"/LatencyGym.sln");
    }
}
