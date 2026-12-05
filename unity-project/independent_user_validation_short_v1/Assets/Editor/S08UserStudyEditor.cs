using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class S08UserStudyEditor
{
    private const string Scene="Assets/Scenes/S08_IndependentUserStudy.unity",Key="S08UserStudy";
    private static readonly string Project=Directory.GetParent(Application.dataPath).FullName;
    private static readonly string Request=Path.Combine(Project,"Temp/S08Study.request"),Status=Path.Combine(Project,"Temp/S08Study.status.json");
    private static double nextPoll,nextHeartbeat;
    [Serializable] private sealed class ReportRow {public string stage,message,artifact,utc;public long freeC;}
    [Serializable] private sealed class Identity {public string version="s08_user_study_short_v1",sourceSha,modelSha,geometry0AssetSha,geometry1AssetSha;public int targetEnrolled=12;}
    [Serializable] private sealed class BuildReceipt {public string sourceSha,unityBuildGuid,solution,solutionSha,identitySha,utc,packageVersion;public int errors;}
    static S08UserStudyEditor(){EditorApplication.update+=Tick;Application.logMessageReceived+=CaptureRuntimeError;File.WriteAllText(Path.Combine(Project,"Temp/S08Study.compiled_version"),"s08_final_pilot_1_3_final_export");}
    private static void CaptureRuntimeError(string condition,string trace,LogType type)
    {
        if(!SessionState.GetBool(Key+"Smoke",false)||(type!=LogType.Error&&type!=LogType.Exception))return;
        SessionState.SetInt(Key+"RuntimeErrors",SessionState.GetInt(Key+"RuntimeErrors",0)+1);
        SessionState.SetString(Key+"LastRuntimeError",condition+"\n"+trace);
    }
    private static void Report(string stage,string message,string artifact="")
    {
        File.WriteAllText(Status,JsonUtility.ToJson(new ReportRow{stage=stage,message=message,artifact=artifact,utc=DateTime.UtcNow.ToString("o"),freeC=new DriveInfo("C").AvailableFreeSpace},true));
        Debug.Log("[S08 editor] "+stage+": "+message);
    }
    [MenuItem("Tools/User Study/Create and Open Study")]
    public static void Open()
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Stop Play before opening study.");
        var active=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if(active.isDirty&&!EditorSceneManager.SaveScene(active,"Assets/Scenes/S08_PreStudyUnsaved_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss")+".unity",true))throw new InvalidOperationException("Cannot preserve unsaved scene.");
        if(AssetDatabase.LoadAssetAtPath<SceneAsset>(Scene)==null)
        {
            if(!AssetDatabase.CopyAsset("Assets/Scenes/S07_ClearanceMatchedReplay.unity",Scene))throw new InvalidOperationException("Cannot clone room/input scene.");
            var created=EditorSceneManager.OpenScene(Scene);
            var previous=UnityEngine.Object.FindObjectsOfType<S07ClearanceReplayTask>(true).Single();
            var material=(Material)new SerializedObject(previous).FindProperty("baseMaterial").objectReferenceValue;previous.gameObject.SetActive(false);
            var root=new GameObject("IndependentUserStudy");var settings=new SerializedObject(root.AddComponent<S08IndependentUserTask>());
            settings.FindProperty("baseMaterial").objectReferenceValue=material;settings.FindProperty("geometrySeed").intValue=20261120;settings.ApplyModifiedPropertiesWithoutUndo();
            if(!EditorSceneManager.SaveScene(created,Scene))throw new InvalidOperationException("Cannot save new study scene.");
        }
        else EditorSceneManager.OpenScene(Scene);
        var task=UnityEngine.Object.FindObjectsOfType<S08IndependentUserTask>(true).Single();
        var basis=(Material)new SerializedObject(task).FindProperty("baseMaterial").objectReferenceValue;
        PrepareLayouts(basis);ConfigureReleaseVersion();AssetDatabase.SaveAssets();PrepareIdentity();Report("scene_ready","Separate study scene, frozen geometry and build identity prepared.",Scene);
    }
    private static void ConfigureReleaseVersion()
    {
        string selected=SessionState.GetString(Key+"PackageVersion","");
        string source=Fingerprint();
        if(string.IsNullOrEmpty(selected)||SessionState.GetString(Key+"PackageSource","")!=source)
        {
            Version current=PlayerSettings.WSA.packageVersion,floor=new Version(2,0,0,0);
            Version next=current.CompareTo(floor)<0?floor:new Version(current.Major,current.Minor,current.Build,Math.Max(0,current.Revision)+1);
            selected=next.ToString();SessionState.SetString(Key+"PackageVersion",selected);SessionState.SetString(Key+"PackageSource",source);
        }
        PlayerSettings.bundleVersion="2.0.0";PlayerSettings.WSA.packageVersion=Version.Parse(selected);
    }
    private static void PrepareIdentity()
    {
        var identity=new Identity{sourceSha=Fingerprint(),modelSha=HashFile("Assets/Resources/s06_tcn.json"),geometry0AssetSha=HashFile("Assets/Resources/s08_layout0.json"),geometry1AssetSha=HashFile("Assets/Resources/s08_layout1.json")};
        File.WriteAllText("Assets/Resources/s08_build_identity.json",JsonUtility.ToJson(identity,true));
        AssetDatabase.ImportAsset("Assets/Resources/s08_build_identity.json",ImportAssetOptions.ForceSynchronousImport);
    }
    private static void PrepareLayouts(Material basis)
    {
        var root=new GameObject("S08 offline geometry qualification");root.transform.position=new Vector3(0,-20,0);
        var geometry=new S04ClearanceGeometry(root.transform,basis);
        try
        {
            Directory.CreateDirectory("Assets/Resources");
            for(int layout=0;layout<2;layout++)
            {
                S08StudyLayout.Apply(geometry,layout,20261120,false);
                File.WriteAllText("Assets/Resources/s08_layout"+layout+".json",S08StudyLayout.StableDefinition(geometry.CaptureSnapshot(),layout));
                AssetDatabase.ImportAsset("Assets/Resources/s08_layout"+layout+".json",ImportAssetOptions.ForceSynchronousImport);
            }
            string folder=Path.Combine(Project,"Temp/S08Qualification");Directory.CreateDirectory(folder);
            using(var w=new StreamWriter(Path.Combine(folder,"geometry_checks.csv")))
            {
                w.WriteLine("layout,shape,goal_valid,start_valid,mode,route_complete,route_feasible,possible_candidates,evaluated_candidates,queries");
                Vector3[] sizes={new Vector3(.075f,.045f,.06f),new Vector3(.14f,.045f,.05f),new Vector3(.10f,.045f,.10f)};
                var planner=new S05ClearancePlanner();
                for(int layout=0;layout<2;layout++)
                {
                    S08StudyLayout.Apply(geometry,layout,20261120);
                    for(int shape=0;shape<3;shape++)
                    {
                        int q=0;Quaternion rotation=Quaternion.Euler(0,shape*45,0);
                        Vector3 target=root.transform.TransformPoint(S04ClearanceGeometry.TargetLocal(shape)+Vector3.up*.1f);
                        bool targetOK=geometry.TryLanding(target,sizes[shape],rotation,null,out _,ref q);
                        Vector3 start=root.transform.TransformPoint(new Vector3(-.38f,.1f,(shape-1)*.22f));
                        bool startOK=geometry.TryLanding(start,sizes[shape],rotation,null,out Vector3 landing,ref q);
                        if(!targetOK||!startOK)throw new InvalidOperationException("Study start/goal is unsupported: L"+layout+" shape "+shape);
                        foreach(int mode in new[]{1,2})
                        {
                            var result=planner.Plan(geometry,start,start+root.transform.right*.12f,sizes[shape],rotation,null,startOK,landing,mode,ref q);
                            if(!result.Complete||result.EmergencyCutoff)throw new InvalidOperationException("Geometry qualification hit emergency guard.");
                            w.WriteLine($"L{layout},{shape},{targetOK},{startOK},{mode},{result.Complete},{result.Feasible},{result.PossibleCandidates},{result.EvaluatedCandidates},{q}");
                        }
                    }
                }
            }
        }
        finally{geometry.Dispose();UnityEngine.Object.DestroyImmediate(root);}
    }
    [MenuItem("Tools/User Study/Run Full Editor Check")]
    public static void Smoke()
    {
        Open();SessionState.SetInt(Key+"SavedSlot",PlayerPrefs.GetInt("S08EnrollmentSlot",1));SessionState.SetInt(Key+"SavedMode",PlayerPrefs.GetInt("S08TechnicalMode",1));SessionState.SetBool(Key+"NextCheck",false);
        SessionState.SetInt(Key+"RuntimeErrors",0);SessionState.SetString(Key+"LastRuntimeError","");SessionState.SetBool(Key+"Smoke",true);SessionState.SetFloat(Key+"Start",(float)EditorApplication.timeSinceStartup);
        EditorApplication.isPaused=false;EditorApplication.isPlaying=true;Report("smoke_running","Checking practice, three traces, three blocks, questionnaire, rest and 36 replay trials.");
    }
    [MenuItem("Tools/User Study/Check and Export ARM64")]
    public static void Pipeline(){SessionState.SetBool(Key+"ThenExport",true);Smoke();}
    private static void Tick()
    {
        try
        {
            if(EditorApplication.isCompiling||EditorApplication.isUpdating)return;
            if(EditorApplication.timeSinceStartup>=nextPoll && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                nextPoll=EditorApplication.timeSinceStartup+1;
                if(File.Exists(Request))
                {
                    string command=File.ReadAllText(Request).Trim();File.Delete(Request);
                    if(command=="open")Open();else if(command=="smoke")Smoke();else if(command=="pipeline")Pipeline();else if(command=="export")Export();else if(command=="archive")Archive();else throw new InvalidOperationException("Unknown S08 request.");
                    return;
                }
            }
            if(SessionState.GetBool(Key+"Smoke",false))
            {
                if(EditorApplication.timeSinceStartup-SessionState.GetFloat(Key+"Start",0)>600)throw new InvalidOperationException("Full study editor check timed out.");
                if(!EditorApplication.isPlaying)return;
                EditorApplication.isPaused=false;
                var task=UnityEngine.Object.FindObjectOfType<S08IndependentUserTask>();if(task==null)return;
                task.EditorSmoke=true;
                if(SessionState.GetBool(Key+"NextCheck",false))
                {
                    if(!task.EditorStudyReady||task.LogStem==SessionState.GetString(Key+"SmokeStem",""))return;
                    task.VerifyStudyReadyControls();
                    int expected=SessionState.GetInt(Key+"NextSlot",0);
                    if(task.EditorStudySlot!=expected)throw new InvalidOperationException("NEXT PARTICIPANT did not advance the slot.");
                    string folder=Path.Combine(Project,"Temp/S08Qualification");
                    task.EditorCaptureReviewImages(folder);task.StudyAction(17);SessionState.SetString(Key+"PostStem",task.LogStem);
                    File.WriteAllText(Path.Combine(folder,"next_participant_check.json"),"{\"passed\":true,\"next_slot\":"+expected+",\"new_session_stem\":\""+Path.GetFileName(task.LogStem)+"\",\"independent_evaluation_participants\":0}");
                    if(SessionState.GetInt(Key+"RuntimeErrors",0)>0)throw new InvalidOperationException("Runtime error during NEXT PARTICIPANT check.");
                    PlayerPrefs.SetInt("S08EnrollmentSlot",SessionState.GetInt(Key+"SavedSlot",1));PlayerPrefs.SetInt("S08TechnicalMode",SessionState.GetInt(Key+"SavedMode",1));PlayerPrefs.Save();
                    SessionState.SetBool(Key+"NextCheck",false);SessionState.SetBool(Key+"Smoke",false);EditorApplication.isPlaying=false;
                    Report("smoke_passed","36 replay trials, zero runtime errors, rest resume, visible controls and NEXT PARTICIPANT checked.",SessionState.GetString(Key+"SmokeStem",""));return;
                }
                task.EditorSmoke=true;EditorApplication.isPaused=false;task.EditorDriveSmoke();
                if(EditorApplication.timeSinceStartup>nextHeartbeat){nextHeartbeat=EditorApplication.timeSinceStartup+5;Report("smoke_running","Stage: "+task.StudyStatus,task.LogStem);}
                if(!task.StudyComplete)return;
                Verify(task.LogStem);SessionState.SetString(Key+"SmokeStem",task.LogStem);SessionState.SetString(Key+"CheckedFingerprint",Fingerprint());
                SessionState.SetInt(Key+"NextSlot",task.EditorStudySlot+1);SessionState.SetBool(Key+"NextCheck",true);task.EditorNextParticipantCheck();
                Report("smoke_running","Checking NEXT PARTICIPANT after completed technical session.",SessionState.GetString(Key+"SmokeStem",""));return;
            }
            if(!EditorApplication.isPlayingOrWillChangePlaymode && SessionState.GetBool(Key+"ThenExport",false))
            {SessionState.SetBool(Key+"ThenExport",false);Export();}
        }
        catch(Exception error)
        {SessionState.SetBool(Key+"Smoke",false);SessionState.SetBool(Key+"ThenExport",false);if(EditorApplication.isPlaying)EditorApplication.isPlaying=false;Report("failed",error.ToString());Debug.LogException(error);}
    }
    private static string Fingerprint()
    {
        string[] files={Scene,"Assets/S08IndependentUserTask.cs","Assets/S08IndependentUserTask.Core.cs","Assets/S08StudyAction.cs","Assets/S08StudyLayout.cs","Assets/Editor/S08UserStudyEditor.cs","Assets/S04ClearanceGeometry.cs","Assets/S05ClearancePlanner.cs","Assets/S06TcnRuntime.cs","Assets/S05BuildProbe.cs","Assets/Plugins/WSA/S05BuildProbe.cpp","Assets/Resources/s06_tcn.json","Assets/Resources/s06_tcn_parity.json","Assets/Resources/s08_layout0.json","Assets/Resources/s08_layout1.json"};
        return HashText(string.Join("\n",files.Select(p=>p+":"+HashFile(p))));
    }
    private static void Verify(string stem)
    {
        if(SessionState.GetInt(Key+"RuntimeErrors",0)>0)throw new InvalidOperationException("Runtime errors occurred during qualification: "+SessionState.GetString(Key+"LastRuntimeError",""));
        string summary=File.ReadAllText(stem+"_summary.txt");
        foreach(string part in new[]{"status=complete","replay_trials_scheduled=36","model_parity_cases=64","live_blocks_started=3"})if(!summary.Contains(part))throw new InvalidOperationException("Missing summary coverage: "+part);
        foreach(string suffix in new[]{"_frames.csv","_events.csv","_attempts.csv","_blocks.csv","_questionnaire.csv","_replay_runs.csv","_trace_status.csv","_actions.csv"})
        {string[] lines=File.ReadAllLines(stem+suffix);int width=lines[0].Split(',').Length;if(lines.Skip(1).Any(x=>x.Split(',').Length!=width))throw new InvalidOperationException("CSV schema differs: "+suffix);}
        var blocks=ReadRows(stem+"_blocks.csv");if(blocks.Length!=3||blocks.Any(r=>r["status"]!="complete"))throw new InvalidOperationException("Three blocks incomplete.");
        if(blocks.Select(r=>r["layout"]).Distinct().Count()!=1||blocks.Select(r=>r["condition"]).Distinct().Count()!=3)throw new InvalidOperationException("Missing live layout/condition.");
        var questionnaires=ReadRows(stem+"_questionnaire.csv");if(questionnaires.Length!=25)throw new InvalidOperationException("Questionnaire coverage differs.");
        var runs=ReadRows(stem+"_replay_runs.csv");if(runs.Length!=36||runs.Any(r=>r["status"]!="complete"))throw new InvalidOperationException("Replay coverage differs.");
        foreach(var row in runs)if(int.Parse(row["evaluated_interval_count"])!=int.Parse(row["pose_count"])-1)throw new InvalidOperationException("Replay interval endpoint mismatch.");
        var rows=ReadRows(stem+"_frames.csv");
        var replayEvents=ReadRows(stem+"_events.csv").Where(r=>r["event"]=="replay_prepared"||r["event"]=="replay_trial_start").ToArray();
        if(replayEvents.Length!=72)throw new InvalidOperationException("Replay preparation coverage differs.");
        for(int i=0;i<replayEvents.Length;i+=2)
        {
            if(replayEvents[i]["event"]!="replay_prepared"||replayEvents[i+1]["event"]!="replay_trial_start"||double.Parse(replayEvents[i+1]["realtime_s"],CultureInfo.InvariantCulture)-double.Parse(replayEvents[i]["realtime_s"],CultureInfo.InvariantCulture)<.049)
                throw new InvalidOperationException("Replay began before setup settled.");
        }
        if(rows.Any(r=>r["study_stage"]=="Replay"&&r["study_pose_index"]=="0"&&r["geometry_transition"]!="0"))throw new InvalidOperationException("Replay first pose includes geometry transition.");
        foreach(var row in rows.Where(r=>r["tcn_valid"]=="1"))
        {
            long cutoff=long.Parse(row["feature_cutoff_ticks"]),began=long.Parse(row["inference_started_ticks"]),ended=long.Parse(row["inference_ended_ticks"]),job=long.Parse(row["job_started_ticks"]);
            if(cutoff>began||began>ended||ended>job)throw new InvalidOperationException("Noncausal prediction timing.");
            if(row["condition"]=="reactive"||row["condition"]=="fixed_fine")throw new InvalidOperationException("Reference policy ran inference.");
        }
        if(rows.Any(r=>r["study_stage"]=="Neutral" && r["route_visible"]!="0"))throw new InvalidOperationException("Neutral recording displayed route guidance.");
        if(rows.Any(r=>int.Parse(r["physics_queries"])!=int.Parse(r["feature_queries"])+int.Parse(r["protected_queries"])+int.Parse(r["search_queries"])))throw new InvalidOperationException("Query accounting differs.");
        if(rows.Any(r=>r["technical_qualification"]!="1"))throw new InvalidOperationException("Editor smoke misclassified as a participant.");
        S06TcnPolicy.Check();
    }
    private static Dictionary<string,string>[] ReadRows(string path)
    {var lines=File.ReadAllLines(path);var header=lines[0].Split(',');return lines.Skip(1).Select(line=>{var values=line.Split(',');return header.Select((h,i)=>new{h,i}).ToDictionary(a=>a.h,a=>values[a.i]);}).ToArray();}
    private static string HashText(string text){using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(System.Text.Encoding.UTF8.GetBytes(text))).Replace("-","").ToLowerInvariant();}
    private static string HashFile(string path){using(var input=File.OpenRead(path))using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(input)).Replace("-","").ToLowerInvariant();}
    [MenuItem("Tools/User Study/Export ARM64")]
    public static void Export()
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Stop Play first.");
        if(SessionState.GetString(Key+"CheckedFingerprint","")!=Fingerprint())throw new InvalidOperationException("Run the full editor check for these exact sources/assets first.");
        const string output="E:/IndependentUserStudyBuild/FinalPilot";
        if(Directory.Exists(output))
        {
            string receiptPath=output+"/BUILD_IDENTITY.json";
            if(!File.Exists(receiptPath))throw new InvalidOperationException("Existing build has no identity; preserve it manually.");
            var previous=JsonUtility.FromJson<BuildReceipt>(File.ReadAllText(receiptPath));
            if(previous.sourceSha==Fingerprint())throw new InvalidOperationException("These exact sources are already exported.");
            string parent=Path.GetFullPath("E:/IndependentUserStudyBuild")+Path.DirectorySeparatorChar;
            string source=Path.GetFullPath(output),archive=Path.GetFullPath("E:/IndependentUserStudyBuild/Engineering_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss"));
            if(!source.StartsWith(parent,StringComparison.OrdinalIgnoreCase)||!archive.StartsWith(parent,StringComparison.OrdinalIgnoreCase))throw new InvalidOperationException("Build archive escaped its parent.");
            Directory.Move(source,archive);
        }
        Open();PlayerSettings.enableFrameTimingStats=true;EditorUserBuildSettings.wsaArchitecture="ARM64";EditorUserBuildSettings.wsaUWPBuildType=WSAUWPBuildType.D3D;
        EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(Scene,true)};
        Report("export_running","Exporting the qualified participant study to ARM64.",output);
        var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions{scenes=new[]{Scene},locationPathName=output,target=BuildTarget.WSAPlayer,options=BuildOptions.Development});
        if(report.summary.result!=BuildResult.Succeeded)throw new InvalidOperationException("Study export failed: "+report.summary.result+" errors="+report.summary.totalErrors);
        string solution=output+"/LatencyGym.sln";if(!File.Exists(solution))throw new InvalidOperationException("Expected exported solution is missing.");
        var receipt=new BuildReceipt{sourceSha=Fingerprint(),unityBuildGuid=report.summary.guid.ToString(),solution=solution,solutionSha=HashFile(solution),identitySha=HashFile("Assets/Resources/s08_build_identity.json"),utc=DateTime.UtcNow.ToString("o"),packageVersion=PlayerSettings.WSA.packageVersion.ToString(),errors=(int)report.summary.totalErrors};
        File.WriteAllText(Path.Combine(Project,"Temp/S08Study.build_receipt.json"),JsonUtility.ToJson(receipt,true));File.WriteAllText(output+"/BUILD_IDENTITY.json",JsonUtility.ToJson(receipt,true));
        File.WriteAllText("E:/IndependentUserStudyBuild/OPEN_THIS_BUILD.txt","Open FinalPilot/LatencyGym.sln. Select Release | ARM64 in Visual Studio. This is the S08 participant-study release. ReadyV1/V2/V3/V4 were engineering exports.\n");
        Archive();Report("export_complete","Qualified study exported; source and editor qualification archived. Device interaction/performance still require a technical run.",output+"/LatencyGym.sln");
    }
    private static void Archive()
    {
        string destination="E:/SnapBudgetReproducibility/unity-source/independent_user_validation";
        var files=new List<string>{Scene,"Assets/S08IndependentUserTask.cs","Assets/S08IndependentUserTask.Core.cs","Assets/S08StudyAction.cs","Assets/S08StudyLayout.cs","Assets/Editor/S08UserStudyEditor.cs","Assets/S04ClearanceGeometry.cs","Assets/S05ClearancePlanner.cs","Assets/S06TcnRuntime.cs","Assets/S05BuildProbe.cs","Assets/Plugins/WSA/S05BuildProbe.cpp","Assets/Resources/s06_tcn.json","Assets/Resources/s06_tcn_parity.json","Assets/Resources/s08_layout0.json","Assets/Resources/s08_layout1.json","Assets/Resources/s08_build_identity.json","Packages/manifest.json","Packages/packages-lock.json","ProjectSettings/ProjectVersion.txt","ProjectSettings/ProjectSettings.asset"};
        foreach(string p in files.ToArray())if(File.Exists(p+".meta"))files.Add(p+".meta");
        Directory.CreateDirectory(destination);
        using(var manifest=new StreamWriter(Path.Combine(destination,"manifest.csv")))
        {
            manifest.WriteLine("path,bytes,sha256");
            foreach(string relative in files)
            {
                string path=Path.GetFullPath(relative),target=Path.Combine(destination,relative);Directory.CreateDirectory(Path.GetDirectoryName(target));File.Copy(path,target,true);
                string hash=HashFile(path);if(HashFile(target)!=hash)throw new InvalidOperationException("Archive checksum differs.");
                manifest.WriteLine($"{relative},{new FileInfo(path).Length},{hash}");
            }
        }
        string smoke=SessionState.GetString(Key+"SmokeStem","");
        if(!string.IsNullOrEmpty(smoke))
        {
            string folder="E:/SnapBudgetReproducibility/data/independent_user_validation/editor_qualification";Directory.CreateDirectory(folder);
            string mirror="C:/Users/Onyeka/Documents/Codex/2026-11-11/us/outputs/SnapBudgetReproducibility/data/independent_user_validation/editor_qualification";Directory.CreateDirectory(mirror);
            foreach(string path in Directory.GetFiles(Path.GetDirectoryName(smoke),Path.GetFileName(smoke)+"*"))
            {File.Copy(path,Path.Combine(folder,Path.GetFileName(path)),true);File.Copy(path,Path.Combine(mirror,Path.GetFileName(path)),true);}
            foreach(string path in Directory.GetFiles(Path.Combine(Project,"Temp/S08Qualification")))
            {File.Copy(path,Path.Combine(folder,Path.GetFileName(path)),true);File.Copy(path,Path.Combine(mirror,Path.GetFileName(path)),true);}
            string post=SessionState.GetString(Key+"PostStem","");
            if(!string.IsNullOrEmpty(post))foreach(string path in Directory.GetFiles(Path.GetDirectoryName(post),Path.GetFileName(post)+"*"))
            {string a=Path.Combine(folder,"post_workflow"),b=Path.Combine(mirror,"post_workflow");Directory.CreateDirectory(a);Directory.CreateDirectory(b);File.Copy(path,Path.Combine(a,Path.GetFileName(path)),true);File.Copy(path,Path.Combine(b,Path.GetFileName(path)),true);}
        }
        File.WriteAllText(Path.Combine(destination,"IMPLEMENTATION_STATUS.txt"),"Separate study runtime implemented. Full editor check completed. This is not participant evidence. Original S06 model and policies retained. Source fingerprint: "+Fingerprint()+"\n");
    }
}
