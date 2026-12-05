using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class ExportSnapBudgetForecast
{
    private const string ForecastScene = "Assets/Scenes/S03_TableTransferSnapBudgetForecast.unity";
    private const string ComparisonScene = "Assets/Scenes/S03_TableTransferSnapBudgetComparison.unity";
    private const string CollectionScene = "Assets/Scenes/S03_TableTransferSnapGbdtCollection.unity";
    private const string SelfTestScene = "Assets/Scenes/S03_TableTransferSnapGbdtSelfTest.unity";

    [MenuItem("Tools/Snap Budget/Export Forecast Pilot %#&b")]
    public static void ExportFromEditor()
    {
        string parent = EditorUtility.OpenFolderPanel("Choose the forecast build parent folder", "", "");
        if (string.IsNullOrEmpty(parent)) return;
        ExportTo(Path.Combine(parent, "TableTransferSnapBudgetForecastBuild"), ForecastScene, false);
    }

    public static void Export() => ExportTo(Environment.GetEnvironmentVariable("LATENCYGYM_FORECAST_EXPORT"), ForecastScene, false);

    [MenuItem("Tools/Snap Budget/Export Budget Comparison %#&m")]
    public static void ExportComparisonFromEditor()
    {
        string parent = EditorUtility.OpenFolderPanel("Choose the comparison build parent folder", "", "");
        if (string.IsNullOrEmpty(parent)) return;
        ExportTo(Path.Combine(parent, "TableTransferSnapBudgetComparisonBuild"), ComparisonScene, true);
    }

    public static void ExportComparison() =>
        ExportTo(Environment.GetEnvironmentVariable("LATENCYGYM_COMPARISON_EXPORT"), ComparisonScene, true);

    [MenuItem("Tools/Snap Budget/Export GBDT Collection %#&g")]
    public static void ExportCollectionFromEditor()
    {
        string parent = EditorUtility.OpenFolderPanel("Choose the GBDT collection build parent folder", "", "");
        if (string.IsNullOrEmpty(parent)) return;
        ExportCollectionTo(Path.Combine(parent, "TableTransferSnapGbdtCollectionContinuousBuild"));
    }

    public static void ExportCollection() => ExportCollectionTo(Environment.GetEnvironmentVariable("LATENCYGYM_GBDT_COLLECTION_EXPORT"));

    private static void ExportCollectionTo(string output) => ExportTo(output, CollectionScene, false);

    [MenuItem("Tools/Snap Budget/Export GBDT Self-Test %#&j")]
    public static void ExportGbdtSelfTestFromEditor()
    {
        string parent = EditorUtility.OpenFolderPanel("Choose the GBDT self-test build parent folder", "", "");
        if (string.IsNullOrEmpty(parent)) return;
        ExportTo(Path.Combine(parent, "TableTransferSnapGbdtSelfTestBuild"), SelfTestScene, false);
    }

    private static void ExportTo(string output, string scenePath, bool comparison)
    {
        if (string.IsNullOrWhiteSpace(output) || Directory.Exists(output))
            throw new InvalidOperationException("Choose a parent folder without an existing export for this scene.");

        var scene = EditorSceneManager.OpenScene(scenePath);
        var roots = scene.GetRootGameObjects();
        var bench = roots.Select(root => root.GetComponent<S03PlacementQueryBench>()).Single(component => component != null);
        var task = roots.Select(root => root.GetComponent<S03TableTransferTask>()).Single(component => component != null);
        var configuration = new SerializedObject(bench);
        if (configuration.FindProperty("runSnapForecastPilot").boolValue != (scenePath == ForecastScene) ||
            configuration.FindProperty("runSnapBudgetComparison").boolValue != comparison ||
            configuration.FindProperty("runSnapGbdtCollection").boolValue != (scenePath == CollectionScene) ||
            configuration.FindProperty("runSnapGbdtSelfTest").boolValue != (scenePath == SelfTestScene) ||
            configuration.FindProperty("snapBudgetTask").objectReferenceValue != task ||
            bench.gameObject.activeSelf || !task.isActiveAndEnabled ||
            new SerializedObject(task).FindProperty("placementBench").objectReferenceValue != bench)
            throw new InvalidOperationException($"The snap-budget scene is wired incorrectly: {scenePath}");
        if (scenePath == SelfTestScene && AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Resources/snap_gbdt_h1_h5.json") == null)
            throw new InvalidOperationException("The GBDT model asset is missing.");

        EditorUserBuildSettings.wsaArchitecture = "ARM64";
        EditorUserBuildSettings.wsaUWPBuildType = WSAUWPBuildType.D3D;
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
        {
            scenes = new[] { scenePath },
            locationPathName = output,
            target = BuildTarget.WSAPlayer,
            options = BuildOptions.Development
        });
        if (report.summary.result != BuildResult.Succeeded)
            throw new InvalidOperationException($"Snap-budget export {report.summary.result}: {report.summary.totalErrors} errors.");

        Debug.Log($"[Snap budget] Export succeeded in {report.summary.totalTime.TotalSeconds:F1} seconds: {report.summary.outputPath}");
    }
}
