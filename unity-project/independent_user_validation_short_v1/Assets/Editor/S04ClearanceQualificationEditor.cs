using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class S04ClearanceQualificationEditor
{
    private const string Source="Assets/Scenes/S03_TableTransferTaskDrivenValidation.unity";
    private const string Destination="Assets/Scenes/S04_ClearancePlacementQualification.unity";
    private const string SmokeKey="S04ClearanceQualificationSmoke";
    private const string ExportKey="S04ClearanceQualificationExportAfterSmoke";
    private const string PendingExportKey="S04ClearanceQualificationPendingExport";
    static S04ClearanceQualificationEditor() => EditorApplication.update+=Tick;

    [MenuItem("Tools/Clearance Qualification/Create and Open Scene")]
    public static void CreateAndOpen()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode)
            throw new InvalidOperationException("Stop Play mode before creating or opening the qualification scene.");
        var current=UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (current.isDirty)
        {
            string backup="Assets/Scenes/S04_PreQualificationUnsaved_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss")+".unity";
            if (!EditorSceneManager.SaveScene(current,backup,true))
                throw new InvalidOperationException("Could not preserve the current unsaved scene as a copy.");
            Debug.Log("[Clearance qualification] Preserved the current unsaved scene in "+backup);
        }
        if (AssetDatabase.LoadAssetAtPath<SceneAsset>(Destination)!=null)
        {
            EditorSceneManager.OpenScene(Destination);
            return;
        }
        if (!AssetDatabase.CopyAsset(Source,Destination))
            throw new InvalidOperationException("Could not copy the existing MRTK scene.");
        var scene=EditorSceneManager.OpenScene(Destination);
        var oldTask=UnityEngine.Object.FindObjectsOfType<S03TableTransferTask>(true).Single();
        var oldConfiguration=new SerializedObject(oldTask);
        var table=(Collider)oldConfiguration.FindProperty("table").objectReferenceValue;
        Material basis=table.GetComponent<Renderer>().sharedMaterial;
        foreach (GameObject root in scene.GetRootGameObjects())
        {
            bool keep=root.name.StartsWith("MixedReality",StringComparison.Ordinal) ||
                      root.GetComponentInChildren<Camera>(true)!=null ||
                      root.GetComponentInChildren<Light>(true)!=null ||
                      root.GetComponentInChildren<UnityEngine.EventSystems.EventSystem>(true)!=null;
            root.SetActive(keep);
        }
        foreach (var task in UnityEngine.Object.FindObjectsOfType<S03TableTransferTask>(true)) task.gameObject.SetActive(false);
        foreach (var bench in UnityEngine.Object.FindObjectsOfType<S03PlacementQueryBench>(true)) bench.gameObject.SetActive(false);
        var taskObject=new GameObject("ClearancePlacementQualification");
        var qualification=taskObject.AddComponent<S04ClearancePlacementTask>();
        var settings=new SerializedObject(qualification);
        settings.FindProperty("baseMaterial").objectReferenceValue=basis;
        settings.FindProperty("geometrySeed").intValue=20261120;
        settings.FindProperty("minimumHeldSeconds").floatValue=12;
        settings.FindProperty("minimumAttempts").intValue=3;
        settings.FindProperty("phaseTimeoutSeconds").floatValue=120;
        settings.FindProperty("searchGrid").intValue=24;
        settings.ApplyModifiedPropertiesWithoutUndo();
        if (!EditorSceneManager.SaveScene(scene,Destination)) throw new InvalidOperationException("Could not save the new scene.");
        AssetDatabase.SaveAssets();
        Selection.activeGameObject=taskObject;
        Debug.Log("[Clearance qualification] New task scene saved: "+Destination);
    }

    [MenuItem("Tools/Clearance Qualification/Run Editor Checks %#&q")]
    public static void Smoke()
    {
        CreateAndOpen();
        SessionState.SetBool(SmokeKey,true);
        SessionState.SetFloat(SmokeKey+"Started",(float)EditorApplication.timeSinceStartup);
        SessionState.SetString(SmokeKey+"Stem","");
        EditorApplication.isPlaying=true;
    }

    [MenuItem("Tools/Clearance Qualification/Check then Export HoloLens %#&e")]
    public static void CheckThenExport()
    {
        SessionState.SetBool(ExportKey,true);
        Smoke();
    }

    private static void Tick()
    {
        if (SessionState.GetBool(PendingExportKey,false) && !EditorApplication.isPlayingOrWillChangePlaymode && !EditorApplication.isCompiling)
        {
            SessionState.SetBool(PendingExportKey,false);
            try { Export(); } catch (Exception exception) { Debug.LogException(exception); }
        }
        if (!SessionState.GetBool(SmokeKey,false)) return;
        if (EditorApplication.timeSinceStartup-SessionState.GetFloat(SmokeKey+"Started",0)>180)
        {
            SessionState.SetBool(SmokeKey,false);
            SessionState.SetBool(ExportKey,false);
            EditorApplication.isPlaying=false;
            Debug.LogError("[Clearance qualification] Editor checks timed out. No export was started.");
            return;
        }
        if (!EditorApplication.isPlaying || EditorApplication.isPaused || EditorApplication.isCompiling) return;
        var task=UnityEngine.Object.FindObjectOfType<S04ClearancePlacementTask>();
        if (task==null) return;
        task.EditorSmoke=true;
        if (!string.IsNullOrEmpty(task.LogStem)) SessionState.SetString(SmokeKey+"Stem",task.LogStem);
        try { task.EditorDriveSmoke(); }
        catch (Exception exception)
        {
            SessionState.SetBool(SmokeKey,false);
            SessionState.SetBool(ExportKey,false);
            SessionState.SetBool(PendingExportKey,false);
            Debug.LogException(exception);
            EditorApplication.isPlaying=false;
            return;
        }
        if (!task.IsComplete) return;
        SessionState.SetBool(SmokeKey,false);
        bool passed=false;
        try { Verify(task.LogStem); passed=true; }
        catch (Exception exception) { Debug.LogException(exception); }
        bool export=SessionState.GetBool(ExportKey,false);
        SessionState.SetBool(ExportKey,false);
        SessionState.SetBool(PendingExportKey,passed && export);
        EditorApplication.isPlaying=false;
    }

    private static void Verify(string stem)
    {
        string summary=File.ReadAllText(stem+"_summary.txt");
        if (!summary.Contains("protocol=clearance_qualification_v2") || !summary.Contains("status=complete") ||
            !summary.Contains("editor_smoke=1") || !summary.Contains("learned_model=none") ||
            !summary.Contains("recording_coverage_complete=true") || !summary.Contains("boundary_cancelled=0"))
            throw new InvalidOperationException("Summary metadata failed.");
        string[] lines=File.ReadAllLines(stem+"_frames.csv");
        string[] header=lines[0].Split(',');
        int phase=Array.IndexOf(header,"phase"), held=Array.IndexOf(header,"held");
        int requested=Array.IndexOf(header,"requested_candidates"), executed=Array.IndexOf(header,"executed_candidates");
        int visible=Array.IndexOf(header,"preview_visible");
        if (lines.Length<100 || lines.Skip(1).Any(line=>line.Split(',').Length!=header.Length))
            throw new InvalidOperationException("Frame CSV schema or coverage failed.");
        var records=lines.Skip(1).Select(line=>line.Split(',')).ToArray();
        if (records.Select(row=>row[phase]).Where(value=>value!="-1").Distinct().Count()!=9)
            throw new InvalidOperationException("Not all nine qualification phases were exercised.");
        if (records.Any(row=>int.Parse(row[executed])>int.Parse(row[requested]) ||
            (row[held]=="0" && row[executed]!="0")))
            throw new InvalidOperationException("Actual search work exceeded the declared budget or ran without a held object.");
        if (!records.Any(row=>row[visible]=="1")) throw new InvalidOperationException("No continuous preview was published.");
        for (int part=0;part<9;part++)
        {
            if (!records.Any(row=>row[phase]==part.ToString() && int.Parse(row[executed])>0))
                throw new InvalidOperationException("A phase had no actual held-object search work.");
        }
        string[] events=File.ReadAllLines(stem+"_events.csv");
        int columns=events[0].Split(',').Length;
        if (events.Skip(1).Any(line=>line.Split(',').Length!=columns) ||
            events.Count(line=>line.Contains(",phase_start,"))!=9 ||
            events.Count(line=>line.Contains(",phase_end,"))!=9 ||
            !events.Any(line=>line.Contains(",placed,")))
            throw new InvalidOperationException("Manipulation, placement or phase-event coverage failed.");
        string[] eventHeader=events[0].Split(',');
        var eventRows=events.Skip(1).Select(line=>line.Split(',')).ToArray();
        int kind=Array.IndexOf(eventHeader,"event"), stage=Array.IndexOf(eventHeader,"phase");
        int shape=Array.IndexOf(eventHeader,"block"), rawGoal=Array.IndexOf(eventHeader,"raw_goal_met");
        int goal=Array.IndexOf(eventHeader,"goal_met"), reason=Array.IndexOf(eventHeader,"rejection_reason");
        int heldSeconds=Array.IndexOf(eventHeader,"phase_held_s"), attempts=Array.IndexOf(eventHeader,"phase_attempts");
        int criteria=Array.IndexOf(eventHeader,"phase_criteria_met");
        if (rawGoal<0 || reason<0 || heldSeconds<0 || criteria<0)
            throw new InvalidOperationException("Release-pose or phase-coverage metadata is missing.");
        if (eventRows.Any(row=>row[kind]=="grab_cancelled_boundary" ||
            ((row[kind]=="placed" || row[kind]=="miss") && (row[reason]=="" || (row[rawGoal]=="1" && row[goal]!="1")))))
            throw new InvalidOperationException("Active grab cancellation, missing release reason, or degraded correct raw pose.");
        if (eventRows.Count(row=>row[kind]=="recording_start_requested")!=1)
            throw new InvalidOperationException("Recording did not begin through the explicit start action.");
        for (int part=0;part<9;part++)
        {
            var end=eventRows.Single(row=>row[kind]=="phase_end" && row[stage]==part.ToString());
            if (end[criteria]!="1" || double.Parse(end[heldSeconds],System.Globalization.CultureInfo.InvariantCulture)<1.2 ||
                int.Parse(end[attempts])<3)
                throw new InvalidOperationException("A phase ended without enough held time and attempts.");
            foreach (string id in new[]{"A","B","C"})
                if (!eventRows.Any(row=>row[stage]==part.ToString() && row[shape]==id &&
                    (row[kind]=="placed" || row[kind]=="miss")))
                    throw new InvalidOperationException("A phase omitted a shape attempt.");
        }
        if (File.ReadAllLines(stem+"_geometry.jsonl").Length!=3)
            throw new InvalidOperationException("Expected three actual geometry snapshots.");
        Debug.Log("[Clearance qualification] V2 EDITOR CHECKS PASSED. Self-paced practice and explicit recording start; idle-time and active-grab guards; stable TURN rotation; correct raw pose priority; all nine phases with held search time and A/B/C attempts; release poses and reasons; four saved file schemas. Synthetic editor input does not establish headset hand interaction or performance. Logs: "+stem);
    }

    [MenuItem("Tools/Clearance Qualification/Export HoloLens ARM64")]
    public static void Export()
    {
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Stop Play mode before exporting.");
        CreateAndOpen();
        string output="E:/ClearancePlacementQualificationV2Build";
        if (Directory.Exists(output)) output+="_"+DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        PlayerSettings.enableFrameTimingStats=true;
        EditorUserBuildSettings.wsaArchitecture="ARM64";
        EditorUserBuildSettings.wsaUWPBuildType=WSAUWPBuildType.D3D;
        EditorBuildSettings.scenes=new[] { new EditorBuildSettingsScene(Destination,true) };
        AssetDatabase.SaveAssets();
        var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions {
            scenes=new[] { Destination },locationPathName=output,target=BuildTarget.WSAPlayer,options=BuildOptions.Development });
        if (report.summary.result!=BuildResult.Succeeded)
            throw new InvalidOperationException("Qualification export failed: "+report.summary.result+"; "+report.summary.totalErrors+" errors.");
        Debug.Log("[Clearance qualification] EXPORT SUCCEEDED: "+report.summary.outputPath+"; "+report.summary.totalErrors+" errors; "+report.summary.totalTime.TotalSeconds.ToString("F1")+" seconds.");
    }
}
