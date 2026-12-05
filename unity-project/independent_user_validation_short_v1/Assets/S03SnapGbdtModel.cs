using System;

internal static class S03SnapGbdtModel
{
    internal const string ResourceName = "snap_gbdt_h1_h5";
    internal const int History = 32;
    private const int ChannelCount = 5;
    private const int FeatureCount = 46;
    private static readonly int[] Lags = { 1, 2, 5, 10, 20, History };
    private static readonly int[] Means = { 5, 15, History };
    private static readonly string[] Channels = { "work_ms", "essential_work_ms", "snap_work_ms", "frame_interval_ms", "essential_queries" };

    [Serializable]
    internal sealed class Bundle
    {
        public int schema;
        public int history;
        public string[] channels;
        public int[] lags;
        public int[] means;
        public double targetMs;
        public Ensemble[] models;

        internal bool IsCompatible()
        {
            return schema == 1 && history == History && targetMs == S03SnapBudgetProtocol.WorkTargetMs &&
                   Equal(channels, Channels) && Equal(lags, Lags) && Equal(means, Means) &&
                   models != null && models.Length == 2 && models[0] != null && models[1] != null &&
                   models[0].horizon == 1 && models[1].horizon == 5 && models[0].Valid() && models[1].Valid();
        }

        private static bool Equal<T>(T[] actual, T[] expected)
        {
            if (actual == null || actual.Length != expected.Length) return false;
            for (int i = 0; i < expected.Length; i++)
                if (!Equals(actual[i], expected[i])) return false;
            return true;
        }
    }

    [Serializable]
    internal sealed class Ensemble
    {
        public int horizon;
        public double initial;
        public double learningRate;
        public Tree[] trees;

        internal bool Valid()
        {
            if (trees == null || trees.Length != 55 || !Finite(initial) || !Finite(learningRate) || learningRate <= 0)
                return false;
            foreach (Tree tree in trees)
                if (tree == null || !tree.Valid()) return false;
            return true;
        }

        internal double Predict(float[] features)
        {
            double estimate = initial;
            foreach (Tree tree in trees) estimate += learningRate * tree.Predict(features);
            return estimate;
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
            int length = left?.Length ?? 0;
            if (length == 0 || right?.Length != length || feature?.Length != length ||
                threshold?.Length != length || value?.Length != length) return false;
            for (int i = 0; i < length; i++)
            {
                if (!Finite(value[i]) || !Finite(threshold[i])) return false;
                if (left[i] == -1 && right[i] == -1) continue;
                if (left[i] <= i || left[i] >= length || right[i] <= i || right[i] >= length ||
                    feature[i] < 0 || feature[i] >= FeatureCount) return false;
            }
            return true;
        }

        internal double Predict(float[] features)
        {
            int node = 0;
            while (left[node] != -1)
                node = features[feature[node]] <= threshold[node] ? left[node] : right[node];
            return value[node];
        }
    }

    private static bool Finite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

    internal sealed class Forecaster
    {
        private readonly Bundle model;
        private readonly float[,] history = new float[History, ChannelCount];
        private readonly float[] features = new float[FeatureCount];
        private int cursor;
        private int samples;

        internal Forecaster(Bundle model) => this.model = model;

        internal void Observe(double essentialMs, double snapMs, double intervalMs, int demand, int executed)
        {
            if (executed != S03SnapBudgetProtocol.FixedHigh)
            {
                samples = 0;
                return;
            }
            float essential = (float)essentialMs;
            float snap = (float)snapMs;
            history[cursor, 0] = essential + snap;
            history[cursor, 1] = essential;
            history[cursor, 2] = snap;
            history[cursor, 3] = (float)intervalMs;
            history[cursor, 4] = demand;
            cursor = (cursor + 1) % History;
            samples = Math.Min(samples + 1, History);
        }

        internal bool TryPredict(int currentDemand, out double h1, out double h5)
        {
            h1 = h5 = double.NaN;
            if (samples < History) return false;
            features[0] = currentDemand;
            int i = 1;
            foreach (int lag in Lags)
            {
                int row = (cursor + History - lag) % History;
                for (int c = 0; c < ChannelCount; c++) features[i++] = history[row, c];
            }
            foreach (int size in Means)
            {
                for (int c = 0; c < ChannelCount; c++)
                {
                    float sum = 0;
                    for (int lag = size; lag >= 1; lag--)
                        sum += history[(cursor + History - lag) % History, c];
                    features[i++] = sum / size;
                }
            }
            h1 = model.models[0].Predict(features);
            h5 = model.models[1].Predict(features);
            return Finite(h1) && Finite(h5);
        }
    }
}
