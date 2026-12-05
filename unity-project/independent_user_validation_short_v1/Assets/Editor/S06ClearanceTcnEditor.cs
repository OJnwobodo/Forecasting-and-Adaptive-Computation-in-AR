using System;
using System.IO;
using System.Linq;
using System.Globalization;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class S06ClearanceTcnEditor
{
    private const string Destination="Assets/Scenes/S06_ClearanceTcnSelfTest.unity";
    private const string Key="S06TcnSmoke",ExportKey=Key+"Export",Pending=Key+"Pending";
    static S06ClearanceTcnEditor()=>EditorApplication.update+=Tick;
    [MenuItem("Tools/Clearance TCN/Create and Open Self Test")]
    public static void Open()
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Stop Play first.");
        var current=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if(current.isDirty && !EditorSceneManager.SaveScene(current,"Assets/Scenes/S06_PreSelfTestUnsaved_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss")+".unity",true))
            throw new InvalidOperationException("Cannot preserve the unsaved scene.");
        if(AssetDatabase.LoadAssetAtPath<SceneAsset>(Destination)!=null){EditorSceneManager.OpenScene(Destination);return;}
        if(!AssetDatabase.CopyAsset("Assets/Scenes/S05_ClearanceDemandReference.unity",Destination))throw new InvalidOperationException("Cannot clone reference.");
        var scene=EditorSceneManager.OpenScene(Destination);
        var original=UnityEngine.Object.FindObjectsOfType<S05ClearanceDemandTask>(true).Single();
        Material material=(Material)new SerializedObject(original).FindProperty("baseMaterial").objectReferenceValue;
        original.gameObject.SetActive(false);
        var go=new GameObject("ClearanceTCNSelfTest");var settings=new SerializedObject(go.AddComponent<S06ClearanceTcnTask>());
        settings.FindProperty("baseMaterial").objectReferenceValue=material;
        settings.FindProperty("geometrySeed").intValue=20261120;
        settings.FindProperty("minimumHeldSeconds").floatValue=8;settings.FindProperty("minimumAttempts").intValue=3;
        settings.FindProperty("phaseTimeoutSeconds").floatValue=120;settings.ApplyModifiedPropertiesWithoutUndo();
        if(!EditorSceneManager.SaveScene(scene,Destination))throw new InvalidOperationException("Cannot save S06.");
        AssetDatabase.SaveAssets();Selection.activeGameObject=go;
        Debug.Log("[Clearance TCN] Scene saved: "+Destination);
    }
    [MenuItem("Tools/Clearance TCN/Check then Export ARM64 %#&t")]
    public static void CheckThenExport(){SessionState.SetBool(ExportKey,true);Smoke();}
    [MenuItem("Tools/Clearance TCN/Run Editor Checks")]
    public static void Smoke()
    {
        Open();S06TcnPolicy.Check();SessionState.SetBool(Key,true);
        SessionState.SetFloat(Key+"Start",(float)EditorApplication.timeSinceStartup);
        EditorApplication.isPaused=false;EditorApplication.isPlaying=true;
    }
    private static void Tick()
    {
        if(SessionState.GetBool(Pending,false) && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling)
        {SessionState.SetBool(Pending,false);try{Export();}catch(Exception error){Debug.LogException(error);}}
        if(!SessionState.GetBool(Key,false))return;
        if(EditorApplication.timeSinceStartup-SessionState.GetFloat(Key+"Start",0)>300)
        {SessionState.SetBool(Key,false);SessionState.SetBool(ExportKey,false);EditorApplication.isPlaying=false;Debug.LogError("[Clearance TCN] Editor checks timed out; export blocked.");return;}
        if(!EditorApplication.isPlaying || EditorApplication.isPaused || EditorApplication.isCompiling)return;
        var task=UnityEngine.Object.FindObjectOfType<S06ClearanceTcnTask>();if(task==null)return;
        task.EditorSmoke=true;
        try
        {
            task.EditorDriveSmoke();if(!task.IsComplete)return;
            Verify(task.LogStem);SessionState.SetBool(Pending,SessionState.GetBool(ExportKey,false));
        }
        catch(Exception error){Debug.LogException(error);SessionState.SetBool(Pending,false);}
        SessionState.SetBool(Key,false);SessionState.SetBool(ExportKey,false);EditorApplication.isPlaying=false;
    }
    private static void Verify(string stem)
    {
        var summary=File.ReadAllLines(stem+"_summary.txt").Where(x=>x.Contains("=")).ToDictionary(x=>x.Substring(0,x.IndexOf('=')),x=>x.Substring(x.IndexOf('=')+1));
        foreach(string required in new[]{"protocol=clearance_tcn_selftest_v2","status=complete","recording_coverage_complete=true","learned_model=TCN","model_parity_cases=64","route_emergency_jobs=0"})
            if(!File.ReadAllText(stem+"_summary.txt").Contains(required))throw new InvalidOperationException("Missing "+required);
        if(double.Parse(summary["model_parity_max_error_ms"],CultureInfo.InvariantCulture)>.001)throw new InvalidOperationException("Model parity failed.");
        string[] lines=File.ReadAllLines(stem+"_frames.csv"),header=lines[0].Split(',');
        var rows=lines.Skip(1).Select(x=>x.Split(',')).ToArray();
        if(rows.Length<100 || rows.Any(x=>x.Length!=header.Length))throw new InvalidOperationException("Frame schema mismatch.");
        Func<string,int> col=name=>{int i=Array.IndexOf(header,name);if(i<0)throw new InvalidOperationException("Missing "+name);return i;};
        int held=col("held"),practice=col("practice"),cond=col("condition"),valid=col("tcn_valid"),cut=col("feature_cutoff_ticks"),start=col("job_started_ticks"),
            infStart=col("inference_started_ticks"),infEnd=col("inference_ended_ticks"),service=col("service_mode"),phase=col("phase");
        var active=rows.Where(r=>r[held]=="1" && r[practice]=="0").ToArray();
        foreach(string name in new[]{"fixed_fine","fine_tcn_shadow","reactive","reactive_tcn_shadow","predictive_tcn"})
        {
            var conditionRows=active.Where(r=>r[cond]==name).ToArray();if(conditionRows.Length==0)throw new InvalidOperationException("Missing condition "+name);
            if((name=="fixed_fine" || name=="reactive") && conditionRows.Any(r=>r[valid]!="0"))throw new InvalidOperationException("Reference ran inference.");
            if(name!="fixed_fine" && name!="reactive" && !conditionRows.Any(r=>r[valid]=="1"))throw new InvalidOperationException("Missing learned inference.");
        }
        foreach(var row in active.Where(r=>r[valid]=="1"))
        {
            if(long.Parse(row[cut])>long.Parse(row[infStart]) || long.Parse(row[infStart])>long.Parse(row[infEnd]) || long.Parse(row[infEnd])>long.Parse(row[start]))
                throw new InvalidOperationException("Noncausal learned timing.");
            if(row[col("model_features")].Split(';').Length!=25)throw new InvalidOperationException("Feature schema mismatch.");
        }
        if(active.Any(r=>r[service]=="1" && r[valid]=="1" && r[col("cut_this_frame")]!="1"))throw new InvalidOperationException("Forecast used censored coarse history.");
        for(int part=0;part<15;part++)if(!active.Any(r=>r[phase]==part.ToString()))throw new InvalidOperationException("Missing part.");
        if(rows.Any(r=>int.Parse(r[col("physics_queries")])!=int.Parse(r[col("feature_queries")])+int.Parse(r[col("protected_queries")])+int.Parse(r[col("search_queries")])))
            throw new InvalidOperationException("Query accounting failed.");
        var events=File.ReadAllLines(stem+"_events.csv");int width=events[0].Split(',').Length;
        if(events.Skip(1).Any(r=>r.Split(',').Length!=width) || events.Count(r=>r.Contains(",phase_end,"))!=15 || events.Any(r=>r.Contains(",grab_cancelled_boundary,")))
            throw new InvalidOperationException("Event coverage failed.");
        if(File.ReadAllLines(stem+"_geometry.jsonl").Length!=3)throw new InvalidOperationException("Geometry coverage failed.");
        S06TcnPolicy.Check();
        Debug.Log("[Clearance TCN] EDITOR CHECKS PASSED: 64-window C# parity; causal timing; policy logic; five conditions; 15 parts; schemas; no censored-history forecasts. Device performance remains untested. Logs: "+stem);
    }
    [MenuItem("Tools/Clearance TCN/Export ARM64")]
    public static void Export()
    {
        Open();string path="E:/ClearanceTcnSelfTestBuild/Final";
        if(Directory.Exists(path))throw new InvalidOperationException("Output exists; preserve it before a new export.");
        PlayerSettings.enableFrameTimingStats=true;EditorUserBuildSettings.wsaArchitecture="ARM64";
        EditorUserBuildSettings.wsaUWPBuildType=WSAUWPBuildType.D3D;
        EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(Destination,true)};
        var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions{scenes=new[]{Destination},locationPathName=path,target=BuildTarget.WSAPlayer,options=BuildOptions.Development});
        if(report.summary.result!=BuildResult.Succeeded)throw new InvalidOperationException("TCN export failed: "+report.summary.result+"; "+report.summary.totalErrors+" errors.");
        File.WriteAllText("E:/ClearanceTcnSelfTestBuild/OPEN_FINAL_BUILD.txt","Open Final/LatencyGym.sln for the five-condition S06 self-test. The root solution is an earlier four-condition export.\n");
        Debug.Log("[Clearance TCN] EXPORT SUCCEEDED: "+report.summary.outputPath+"; "+report.summary.totalErrors+" errors; "+report.summary.totalTime.TotalSeconds.ToString("F1",CultureInfo.InvariantCulture)+" seconds.");
    }
}
