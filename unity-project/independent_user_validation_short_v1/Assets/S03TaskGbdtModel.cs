using System;
using UnityEngine;

/// <summary>
/// GBDT that forecasts the essential placement work (ms) over the next 15 frames from what the participant is
/// doing (held block, distance and closing speed to its pad, hand and head motion) and from the essential query
/// count. None of its inputs depend on the optional budget, so its forecast does not change when the controller
/// acts on it. Feature order and fill rules mirror train_export.py exactly.
/// </summary>
internal static class S03TaskGbdtModel
{
    internal const string ResourceName = "task_gbdt";
    internal const string WalkingResourceName = "task_gbdt_walk";
    internal const int FeatureCount = 23;
    internal static string FeatureName(int index) => FeatureNames[index];
    private const int Ring = 16;

    private static readonly string[] FeatureNames =
    {
        "block_target_dist_m", "closing_speed_mps", "block_speed_mps", "held", "since_grab_s", "hand_speed_mps",
        "hand_target_dist_m", "head_lin_speed_mps", "head_ang_speed_dps",
        "block_target_dist_m_d3", "block_target_dist_m_d6", "block_target_dist_m_d12",
        "closing_speed_mps_d3", "closing_speed_mps_d6", "closing_speed_mps_d12",
        "hand_target_dist_m_d3", "hand_target_dist_m_d6", "hand_target_dist_m_d12",
        "essential_queries", "essential_queries_m5", "essential_queries_m15", "essential_queries_d3", "essential_queries_d12"
    };

    [Serializable]
    internal sealed class Bundle
    {
        public int schema;
        public int horizonFrames;
        public string[] features;
        public double offsetMs;
        public double initial;
        public double learningRate;
        public Tree[] trees;

        internal bool IsCompatible()
        {
            if (schema != 1 || horizonFrames != 15 || features == null || features.Length != FeatureCount ||
                trees == null || trees.Length == 0 || double.IsNaN(initial) || learningRate <= 0) return false;
            for (int i = 0; i < FeatureCount; i++)
                if (features[i] != FeatureNames[i]) return false;
            foreach (Tree tree in trees)
                if (tree == null || !tree.Valid()) return false;
            return true;
        }

        internal double Predict(float[] x)
        {
            double sum = initial;
            foreach (Tree tree in trees) sum += learningRate * tree.Predict(x);
            return sum;
        }
    }

    [Serializable]
    internal sealed class Tree
    {
        public int[] left;
        public int[] right;
        public int[] feature;
        public double[] threshold;
        public double[] value;

        internal bool Valid()
        {
            int n = left?.Length ?? 0;
            if (n == 0 || right?.Length != n || feature?.Length != n || threshold?.Length != n || value?.Length != n) return false;
            for (int i = 0; i < n; i++)
            {
                if (left[i] == -1) continue;
                if (left[i] <= i || left[i] >= n || right[i] <= i || right[i] >= n ||
                    feature[i] < 0 || feature[i] >= FeatureCount) return false;
            }
            return true;
        }

        internal double Predict(float[] x)
        {
            int node = 0;
            while (left[node] != -1)
                node = x[feature[node]] <= threshold[node] ? left[node] : right[node];
            return value[node];
        }
    }

    internal static Bundle Load(string resourceName, out string sha256)
    {
        sha256 = "";
        TextAsset asset = Resources.Load<TextAsset>(resourceName);
        if (asset == null) return null;
        using (var hash = System.Security.Cryptography.SHA256.Create())
            sha256 = BitConverter.ToString(hash.ComputeHash(asset.bytes)).Replace("-", "").ToLowerInvariant();
        Bundle bundle = JsonUtility.FromJson<Bundle>(asset.text);
        return bundle != null && bundle.IsCompatible() ? bundle : null;
    }

    /// <summary>Keeps the short history the features need. Create one per condition; call Step once per frame.</summary>
    internal sealed class Forecaster
    {
        private readonly Bundle model;
        private readonly float[] x = new float[FeatureCount];
        private readonly float[] dist = new float[Ring];
        private readonly float[] closing = new float[Ring];
        private readonly float[] hand = new float[Ring];
        private readonly float[] queries = new float[Ring];
        private int count;
        private float lastHandSpeed;
        private float lastHandDist;

        internal Forecaster(Bundle model) => this.model = model;

        /// <summary>Returns the forecast essential work (ms) over this frame and the next 14, before the offset.</summary>
        internal double Step(in S03TaskDrivenDemand.Sample s)
        {
            float d = float.IsNaN(s.BlockTargetDist) ? 1f : s.BlockTargetDist;
            float c = float.IsNaN(s.ClosingSpeed) ? 0f : s.ClosingSpeed;
            float b = float.IsNaN(s.BlockSpeed) ? 0f : s.BlockSpeed;
            float g = double.IsNaN(s.SinceGrab) ? -1f : Math.Min((float)s.SinceGrab, 5f);
            if (!float.IsNaN(s.HandSpeed)) lastHandSpeed = s.HandSpeed;
            if (!float.IsNaN(s.HandTargetDist)) lastHandDist = s.HandTargetDist;

            int slot = count % Ring;
            dist[slot] = d;
            closing[slot] = c;
            hand[slot] = lastHandDist;
            queries[slot] = s.Essential;
            count++;

            x[0] = d;
            x[1] = c;
            x[2] = b;
            x[3] = s.Held ? 1f : 0f;
            x[4] = g;
            x[5] = lastHandSpeed;
            x[6] = lastHandDist;
            x[7] = s.HeadLinSpeed;
            x[8] = s.HeadAngSpeedDps;
            int i = 9;
            i = Diffs(dist, i);
            i = Diffs(closing, i);
            i = Diffs(hand, i);
            x[i++] = s.Essential;
            x[i++] = Mean(queries, 5);
            x[i++] = Mean(queries, 15);
            x[i++] = Diff(queries, 3);
            x[i] = Diff(queries, 12);
            return model.Predict(x);
        }

        internal double OffsetMs => model.offsetMs;
        internal float FeatureValue(int index) => x[index];

        private int Diffs(float[] ring, int i)
        {
            x[i++] = Diff(ring, 3);
            x[i++] = Diff(ring, 6);
            x[i++] = Diff(ring, 12);
            return i;
        }

        private float Diff(float[] ring, int lag)
        {
            if (count <= lag) return 0f;
            return ring[(count - 1) % Ring] - ring[(count - 1 - lag) % Ring];
        }

        private float Mean(float[] ring, int size)
        {
            int n = Math.Min(size, count);
            float sum = 0f;
            for (int k = 1; k <= n; k++) sum += ring[(count - k) % Ring];
            return sum / n;
        }
    }
}
