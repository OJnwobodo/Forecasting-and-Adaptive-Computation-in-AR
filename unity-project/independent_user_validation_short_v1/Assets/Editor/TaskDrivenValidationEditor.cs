using System;
using System.IO;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

[InitializeOnLoad]
public static class TaskDrivenValidationEditor
{
    private const string ScenePath = "Assets/Scenes/S03_TableTransferTaskDrivenValidation.unity";
    private const string ExportPath = "E:/TableTransferTaskDrivenValidationBuild";
    private const string SmokeKey = "TaskDrivenFrozenValidationSmoke";
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private static double nextTransfer;

    static TaskDrivenValidationEditor() => EditorApplication.update += TickSmoke;

    [MenuItem("Tools/Snap Budget/Validation/Open Frozen Comparison")]
    public static void Open()
    {
        if (EditorApplication.isPlaying) throw new InvalidOperationException("Stop Play Mode first.");
        if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().isDirty)
            throw new InvalidOperationException("Save the current scene before opening the validation scene.");
        EditorSceneManager.OpenScene(ScenePath);
        Debug.Log("[Task validation] Frozen four-order scene opened.");
    }

    [MenuItem("Tools/Snap Budget/Validation/Run Editor Smoke Test %#&v")]
    public static void Smoke()
    {
        Open();
        SessionState.SetBool(SmokeKey, true);
        SessionState.SetString(SmokeKey + "Session", "");
        SessionState.SetFloat(SmokeKey + "Start", (float)EditorApplication.timeSinceStartup);
        EditorApplication.isPlaying = true;
    }

    private static void TickSmoke()
    {
        if (!SessionState.GetBool(SmokeKey, false)) return;
        double elapsed = EditorApplication.timeSinceStartup - SessionState.GetFloat(SmokeKey + "Start", 0);
        if (elapsed > 180)
        {
            SessionState.SetBool(SmokeKey, false);
            if (EditorApplication.isPlaying) EditorApplication.isPlaying = false;
            Debug.LogError("[Task validation] Editor smoke timed out.");
            return;
        }
        if (!EditorApplication.isPlaying) return;
        S03TableTransferTask task = UnityEngine.Object.FindObjectOfType<S03TableTransferTask>();
        if (task == null) return;
        S03PlacementQueryBench bench = (S03PlacementQueryBench)typeof(S03TableTransferTask).GetField("placementBench", Private).GetValue(task);
        typeof(S03PlacementQueryBench).GetField("ValidationSmokeTest", Private).SetValue(bench, true);
        string session = (string)typeof(S03TableTransferTask).GetProperty("ValidationSessionId", Private).GetValue(task);
        if (!string.IsNullOrEmpty(session)) SessionState.SetString(SmokeKey + "Session", session);
        if (bench.IsComplete)
        {
            SessionState.SetBool(SmokeKey, false);
            try { VerifySmoke(session); }
            catch (Exception exception) { Debug.LogException(exception); }
            EditorApplication.isPlaying = false;
            return;
        }
        if ((bool)typeof(S03TableTransferTask).GetProperty("ValidationWaiting", Private).GetValue(task))
            typeof(S03TableTransferTask).GetMethod("TrySelectSnapOrder", Private).Invoke(task, new object[] { 0 });
        else if (EditorApplication.timeSinceStartup >= nextTransfer)
        {
            typeof(S03TableTransferTask).GetMethod("CheckOneTransfer", Private).Invoke(task, null);
            nextTransfer = EditorApplication.timeSinceStartup + .15;
        }
    }

    private static void VerifySmoke(string session)
    {
        string root = Application.persistentDataPath;
        for (int run = 1; run <= 4; run++)
        {
            string stem = $"S03_TaskDrivenValidation_Editor_PC_{session}_run{run:D2}";
            string summary = File.ReadAllText(Path.Combine(root, stem + "_summary.txt"));
            if (!summary.Contains("status=complete") || !summary.Contains($"order_index={run - 1};"))
                throw new InvalidOperationException("Run summary/order failed: " + stem);
            string[] lines = File.ReadAllLines(Path.Combine(root, stem + ".csv"));
            int columns = lines[0].Split(',').Length;
            if (lines.Length < 10 || lines.Skip(1).Any(line => line.Split(',').Length != columns))
                throw new InvalidOperationException("Frame CSV shape failed: " + stem);
            string[] labels = lines.Skip(1).Select(line => line.Split(',')[2]).Distinct().ToArray();
            if (labels.Length != 4) throw new InvalidOperationException("Expected four conditions: " + stem);
            string eventPath = Path.Combine(root, $"S03_TableTransfer_Editor_PC_{session}_run{run:D2}_events.csv");
            string[] events = File.ReadAllLines(eventPath);
            if (events.Count(line => line.Contains(",condition_start,")) != 4 || events.Count(line => line.Contains(",condition_end,")) != 4)
                throw new InvalidOperationException("Task boundary events failed: " + stem);
        }
        string manifest = File.ReadAllText(Path.Combine(root, $"S03_TaskDrivenValidation_Editor_PC_{session}_session.txt"));
        if (!manifest.Contains("completed_runs=4; status=complete"))
            throw new InvalidOperationException("Session completion failed.");
        Debug.Log($"[Task validation] SMOKE PASSED. Four orders, 16 blocks, frame/event schemas and saved summaries verified. Session {session}. Files: {root}");
    }

    [MenuItem("Tools/Snap Budget/Validation/Export HoloLens ARM64 %#&x")]
    public static void Export()
    {
        Open();
        if (Directory.Exists(ExportPath))
            throw new InvalidOperationException("Export folder already exists. Preserve the previous build and choose a fresh export folder in code.");
        var bench = UnityEngine.Object.FindObjectsOfType<S03PlacementQueryBench>(true).Single();
        var task = UnityEngine.Object.FindObjectsOfType<S03TableTransferTask>(true).Single();
        var config = new SerializedObject(bench);
        if (!config.FindProperty("runTaskDrivenValidation").boolValue ||
            !config.FindProperty("runTaskDrivenLoad").boolValue ||
            config.FindProperty("runSnapGbdtCollection").boolValue || bench.gameObject.activeSelf ||
            !task.isActiveAndEnabled || config.FindProperty("snapBudgetTask").objectReferenceValue != task)
            throw new InvalidOperationException("Validation scene wiring failed.");
        TextAsset model = AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Resources/task_gbdt.json");
        using (var hash = System.Security.Cryptography.SHA256.Create())
        {
            string actual = BitConverter.ToString(hash.ComputeHash(model.bytes)).Replace("-", "").ToLowerInvariant();
            if (actual != "1e9fd3d1d74ea583f1d17c7575a278acc09444307299add7a6154e1e703f8b63")
                throw new InvalidOperationException("The frozen model hash changed.");
        }
        PlayerSettings.enableFrameTimingStats = true;
        EditorUserBuildSettings.wsaArchitecture = "ARM64";
        EditorUserBuildSettings.wsaUWPBuildType = WSAUWPBuildType.D3D;
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(ScenePath, true) };
        AssetDatabase.SaveAssets();
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { ScenePath }, locationPathName = ExportPath,
            target = BuildTarget.WSAPlayer, options = BuildOptions.Development
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException($"Validation export failed: {report.summary.result}; {report.summary.totalErrors} errors.");
        Debug.Log($"[Task validation] EXPORT SUCCEEDED: {report.summary.outputPath}; {report.summary.totalTime.TotalSeconds:F1} s; {report.summary.totalErrors} errors.");
    }
}
