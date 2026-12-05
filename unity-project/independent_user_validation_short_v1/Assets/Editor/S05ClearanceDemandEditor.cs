using System;
using System.IO;
using System.Linq;
using System.Globalization;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class S05ClearanceDemandEditor
{
    private const string Source="Assets/Scenes/S04_ClearancePlacementQualification.unity";
    private const string Destination="Assets/Scenes/S05_ClearanceDemandReference.unity";
    private const string PluginPath="Assets/Plugins/WSA/S05BuildProbe.cpp";
    private const string Key="S05ClearanceDemandSmoke", ExportKey=Key+"Export", PendingKey=Key+"Pending";
    static S05ClearanceDemandEditor() => EditorApplication.update+=Tick;

    private static void ConfigureNativeProbe()
    {
        var plugin=AssetImporter.GetAtPath(PluginPath) as PluginImporter;
        if(plugin==null) throw new InvalidOperationException("Build probe is not imported as a C++ plugin.");
        if(plugin.GetCompatibleWithAnyPlatform() || plugin.GetCompatibleWithEditor() || !plugin.GetCompatibleWithPlatform(BuildTarget.WSAPlayer))
        {
            plugin.SetCompatibleWithAnyPlatform(false);plugin.SetCompatibleWithEditor(false);
            plugin.SetCompatibleWithPlatform(BuildTarget.WSAPlayer,true);
            plugin.SetPlatformData(BuildTarget.WSAPlayer,"CPU","AnyCPU");plugin.SaveAndReimport();
        }
    }

    [MenuItem("Tools/Clearance Demand/Create and Open Reference")]
    public static void CreateAndOpen()
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode first.");
        ConfigureNativeProbe();
        var current=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if(current.isDirty && !EditorSceneManager.SaveScene(current,"Assets/Scenes/S05_PreReferenceUnsaved_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss")+".unity",true))
            throw new InvalidOperationException("Cannot preserve the unsaved scene.");
        if(AssetDatabase.LoadAssetAtPath<SceneAsset>(Destination)!=null) { EditorSceneManager.OpenScene(Destination);return; }
        if(!AssetDatabase.CopyAsset(Source,Destination)) throw new InvalidOperationException("Cannot copy the verified S04 scene.");
        var scene=EditorSceneManager.OpenScene(Destination);
        var original=UnityEngine.Object.FindObjectsOfType<S04ClearancePlacementTask>(true).Single();
        Material material=(Material)new SerializedObject(original).FindProperty("baseMaterial").objectReferenceValue;
        original.gameObject.SetActive(false);
        var item=new GameObject("ClearanceDemandReference");
        var settings=new SerializedObject(item.AddComponent<S05ClearanceDemandTask>());
        settings.FindProperty("baseMaterial").objectReferenceValue=material;
        settings.FindProperty("geometrySeed").intValue=20261120;
        settings.FindProperty("minimumHeldSeconds").floatValue=8;
        settings.FindProperty("minimumAttempts").intValue=3;
        settings.FindProperty("phaseTimeoutSeconds").floatValue=120;
        settings.FindProperty("searchGrid").intValue=24;settings.ApplyModifiedPropertiesWithoutUndo();
        if(!EditorSceneManager.SaveScene(scene,Destination)) throw new InvalidOperationException("Cannot save the reference scene.");
        AssetDatabase.SaveAssets();Selection.activeGameObject=item;
        Debug.Log("[Clearance demand] Reference scene saved: "+Destination);
    }

    [MenuItem("Tools/Clearance Demand/Run Editor Checks %#&d")]
    public static void Smoke()
    {
        CreateAndOpen();SessionState.SetBool(Key,true);
        SessionState.SetFloat(Key+"Start",(float)EditorApplication.timeSinceStartup);
        EditorApplication.isPaused=false;EditorApplication.isPlaying=true;
    }
    [MenuItem("Tools/Clearance Demand/Check then Export ARM64 %#&r")]
    public static void CheckThenExport() { SessionState.SetBool(ExportKey,true);Smoke(); }

    private static void Tick()
    {
        if(SessionState.GetBool(PendingKey,false) && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling)
        {
            SessionState.SetBool(PendingKey,false);try { Export(); } catch(Exception error) { Debug.LogException(error); }
        }
        if(!SessionState.GetBool(Key,false))return;
        if(EditorApplication.timeSinceStartup-SessionState.GetFloat(Key+"Start",0)>180)
        {
            SessionState.SetBool(Key,false);SessionState.SetBool(ExportKey,false);EditorApplication.isPlaying=false;
            Debug.LogError("[Clearance demand] Checks timed out; export blocked.");return;
        }
        if(!EditorApplication.isPlaying || EditorApplication.isPaused || EditorApplication.isCompiling)return;
        var task=UnityEngine.Object.FindObjectOfType<S05ClearanceDemandTask>();if(task==null)return;
        task.EditorSmoke=true;
        try
        {
            task.EditorDriveSmoke();if(!task.IsComplete)return;
            Verify(task.LogStem);SessionState.SetBool(PendingKey,SessionState.GetBool(ExportKey,false));
        }
        catch(Exception error) { Debug.LogException(error);SessionState.SetBool(PendingKey,false); }
        SessionState.SetBool(Key,false);SessionState.SetBool(ExportKey,false);EditorApplication.isPlaying=false;
    }

    private static void Verify(string stem)
    {
        if(S05BuildProbe.CanCollectConfiguration(5,false) || !S05BuildProbe.CanCollectConfiguration(6,false) || S05BuildProbe.CanCollectConfiguration(-1,false))
            throw new InvalidOperationException("Native build guard regression.");
        string summary=File.ReadAllText(stem+"_summary.txt");
        foreach(string required in new[]{"protocol=clearance_demand_reference_v1","editor_smoke=1","status=complete","recording_coverage_complete=true","learned_model=none","route_emergency_jobs=0"})
            if(!summary.Contains(required))throw new InvalidOperationException("Missing summary requirement "+required);
        string[] lines=File.ReadAllLines(stem+"_frames.csv"),header=lines[0].Split(',');
        var rows=lines.Skip(1).Select(line=>line.Split(',')).ToArray();
        if(rows.Length<100 || rows.Any(row=>row.Length!=header.Length))throw new InvalidOperationException("Frame CSV schema failed.");
        Func<string,int> col=name=> { int n=Array.IndexOf(header,name);if(n<0)throw new InvalidOperationException("Missing "+name);return n; };
        int held=col("held"),phase=col("phase"),service=col("service_mode"),completed=col("reference_job_complete"),executed=col("executed_candidates"),requested=col("requested_candidates");
        int cutoff=col("feature_cutoff_ticks"),start=col("job_started_ticks"),end=col("job_ended_ticks"),route=col("route_visible");
        var active=rows.Where(row=>row[held]=="1").ToArray();
        if(active.Any(row=>row[completed]!="1" || long.Parse(row[cutoff])>long.Parse(row[start]) || long.Parse(row[start])>long.Parse(row[end])))
            throw new InvalidOperationException("Incomplete job or noncausal timestamps.");
        if(rows.Any(row=>int.Parse(row[executed])>int.Parse(row[requested]) || (row[held]=="0" && row[executed]!="0")))throw new InvalidOperationException("Candidate accounting failed.");
        int q=col("physics_queries"),f=col("feature_queries"),p=col("protected_queries"),s=col("search_queries");
        if(rows.Any(row=>int.Parse(row[q])!=int.Parse(row[f])+int.Parse(row[p])+int.Parse(row[s])))throw new InvalidOperationException("Physics accounting failed.");
        foreach(string mode in new[]{"0","1","2"})if(!active.Any(row=>row[service]==mode))throw new InvalidOperationException("Missing service mode.");
        foreach(string mode in new[]{"1","2"})if(!active.Any(row=>row[service]==mode && row[route]=="1"))throw new InvalidOperationException("No displayed feasible route.");
        for(int part=0;part<9;part++)if(!active.Any(row=>row[phase]==part.ToString()))throw new InvalidOperationException("Missing held phase.");
        var events=File.ReadAllLines(stem+"_events.csv");int columns=events[0].Split(',').Length;
        if(events.Skip(1).Any(row=>row.Split(',').Length!=columns) || events.Count(row=>row.Contains(",phase_end,"))!=9 || events.Any(row=>row.Contains(",grab_cancelled_boundary,")) || !events.Any(row=>row.Contains(",recording_start_requested,")))
            throw new InvalidOperationException("Task event coverage failed.");
        if(File.ReadAllLines(stem+"_geometry.jsonl").Length!=3)throw new InvalidOperationException("Geometry snapshot coverage failed.");
        Debug.Log("[Clearance demand] EDITOR CHECKS PASSED: native build guard; causal feature timestamps; completed uncapped jobs; query accounting; displayed coarse/fine routes; nine phases; four schemas. Synthetic input does not establish headset demand or prediction benefit. Logs: "+stem);
    }

    [MenuItem("Tools/Clearance Demand/Export ARM64")]
    public static void Export()
    {
        if(EditorApplication.isPlayingOrWillChangePlaymode)throw new InvalidOperationException("Stop Play mode first.");
        CreateAndOpen();string output="E:/ClearanceDemandReferenceBuild";
        if(Directory.Exists(output))output+="_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        PlayerSettings.enableFrameTimingStats=true;EditorUserBuildSettings.wsaArchitecture="ARM64";
        EditorUserBuildSettings.wsaUWPBuildType=WSAUWPBuildType.D3D;
        EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(Destination,true)};AssetDatabase.SaveAssets();
        var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes=new[]{Destination},locationPathName=output,target=BuildTarget.WSAPlayer,options=BuildOptions.Development });
        if(report.summary.result!=BuildResult.Succeeded)throw new InvalidOperationException("Demand export failed: "+report.summary.result+"; "+report.summary.totalErrors+" errors.");
        Debug.Log("[Clearance demand] EXPORT SUCCEEDED: "+report.summary.outputPath+"; "+report.summary.totalErrors+" errors; "+report.summary.totalTime.TotalSeconds.ToString("F1",CultureInfo.InvariantCulture)+" seconds.");
    }
}
