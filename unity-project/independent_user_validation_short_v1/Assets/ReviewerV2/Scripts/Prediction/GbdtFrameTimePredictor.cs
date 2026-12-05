using System;
using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// Pure C# inference for a scikit-learn GradientBoostingRegressor exported by export_gbdt_to_json.py.
/// This class does not require Python, scikit-learn, ONNX, or Sentis at runtime.
///
/// Input feature order for the core model is:
/// target_count, smoothed_fps, head_lin_speed, head_ang_speed_deg, cpu_frame_ms
/// repeated for each frame from oldest to newest.
///
/// The predicted output is application_frame_processing_ms.
/// </summary>
public class GbdtFrameTimePredictor : MonoBehaviour
{
    [Header("Model JSON")]
    public TextAsset modelJson;

    [Header("Runtime State")]
    public bool modelLoaded;
    public bool isReady;
    public float predictedFrameTimeMs;
    public int framesInWindow;

    private GbdtModel model;
    private readonly Queue<float[]> window = new Queue<float[]>();

    void Awake()
    {
        LoadModel();
    }

    public void LoadModel()
    {
        if (modelJson == null)
        {
            Debug.LogWarning("[GBDT] No model JSON assigned.");
            modelLoaded = false;
            return;
        }

        model = JsonUtility.FromJson<GbdtModel>(modelJson.text);
        if (model == null || model.trees == null || model.trees.Length == 0)
        {
            Debug.LogError("[GBDT] Failed to parse model JSON or no trees found.");
            modelLoaded = false;
            return;
        }

        modelLoaded = true;
        isReady = false;
        predictedFrameTimeMs = 0f;
        framesInWindow = 0;
        window.Clear();

        Debug.Log("[GBDT] Loaded model: window=" + model.window +
                  " horizon=" + model.horizon +
                  " trees=" + model.trees.Length +
                  " features=" + model.features.Length);
    }

    /// <summary>
    /// Push one current telemetry frame using the core feature set.
    /// Returns true once the rolling window is full and prediction is available.
    /// </summary>
    public bool PushCoreFeaturesAndPredict(
        float targetCount,
        float smoothedFps,
        float headLinSpeed,
        float headAngSpeedDeg,
        float cpuFrameMs)
    {
        float[] features = new float[]
        {
            targetCount,
            smoothedFps,
            headLinSpeed,
            headAngSpeedDeg,
            cpuFrameMs
        };

        return PushFeatureVectorAndPredict(features);
    }

    /// <summary>
    /// Push a feature vector in the exact feature order used by the exported model.
    /// For the core model, length must be 5.
    /// </summary>
    public bool PushFeatureVectorAndPredict(float[] currentFeatures)
    {
        if (!modelLoaded || model == null)
            return false;

        if (currentFeatures == null || currentFeatures.Length != model.features.Length)
        {
            Debug.LogWarning("[GBDT] Feature length mismatch. Expected " + model.features.Length +
                             ", got " + (currentFeatures == null ? 0 : currentFeatures.Length));
            return false;
        }

        window.Enqueue((float[])currentFeatures.Clone());
        while (window.Count > model.window)
            window.Dequeue();

        framesInWindow = window.Count;
        isReady = window.Count == model.window;

        if (!isReady)
            return false;

        predictedFrameTimeMs = PredictFromCurrentWindow();
        return true;
    }

    private float PredictFromCurrentWindow()
    {
        int nFeatures = model.features.Length;
        int nFlat = model.window * nFeatures;
        float[] x = new float[nFlat];

        int idx = 0;
        foreach (float[] frame in window)
        {
            for (int j = 0; j < nFeatures; j++)
            {
                x[idx] = frame[j];
                idx++;
            }
        }

        for (int i = 0; i < nFlat; i++)
        {
            float scale = model.scaler_scale[i];
            if (Mathf.Abs(scale) < 1e-12f)
                scale = 1f;
            x[i] = (x[i] - model.scaler_mean[i]) / scale;
        }

        double pred = model.init_prediction;
        for (int i = 0; i < model.trees.Length; i++)
            pred += model.learning_rate * EvalTree(model.trees[i], x);

        return (float)pred;
    }

    private double EvalTree(GbdtTree tree, float[] x)
    {
        int node = 0;
        int guard = 0;

        while (tree.children_left[node] != -1 && tree.children_right[node] != -1)
        {
            int featureIndex = tree.feature[node];
            float threshold = tree.threshold[node];
            node = x[featureIndex] <= threshold ? tree.children_left[node] : tree.children_right[node];

            guard++;
            if (guard > 512)
            {
                Debug.LogError("[GBDT] Tree traversal guard exceeded.");
                break;
            }
        }

        return tree.value[node];
    }

    [Serializable]
    public class GbdtModel
    {
        public string model_type;
        public string target;
        public int horizon;
        public int window;
        public string feature_set;
        public string[] features;
        public string[] feature_order;
        public int n_flat_features;
        public float[] scaler_mean;
        public float[] scaler_scale;
        public float init_prediction;
        public float learning_rate;
        public int n_estimators;
        public GbdtTree[] trees;
    }

    [Serializable]
    public class GbdtTree
    {
        public int[] children_left;
        public int[] children_right;
        public int[] feature;
        public float[] threshold;
        public float[] value;
    }
}
