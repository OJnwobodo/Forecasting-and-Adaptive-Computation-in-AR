using System;

internal sealed class S03SnapSpikeSchedule
{
    internal const int EpisodeCount = 12;
    internal const int EpisodeSeconds = 12;
    internal const int MaximumEssential = 1152;

    internal enum EpisodeKind { QueueBuild, Sudden, QueueClears }

    private readonly Episode[] episodes = new Episode[EpisodeCount];

    private readonly struct Episode
    {
        internal readonly EpisodeKind Kind;
        internal readonly double Onset;
        internal readonly double Lead;
        internal readonly double Hold;
        internal readonly int Peak;

        internal Episode(EpisodeKind kind, Random random)
        {
            Kind = kind;
            Onset = 4 + 3 * random.NextDouble();
            Lead = .40 + .65 * random.NextDouble();
            Hold = .65 + 1.1 * random.NextDouble();
            Peak = random.Next(960, MaximumEssential + 1);
        }
    }

    internal S03SnapSpikeSchedule(int seed)
    {
        var random = new Random(seed);
        var kinds = new EpisodeKind[EpisodeCount];
        for (int i = 0; i < kinds.Length; i++) kinds[i] = (EpisodeKind)(i % 3);
        for (int i = kinds.Length - 1; i > 0; i--)
        {
            int j = random.Next(i + 1);
            (kinds[i], kinds[j]) = (kinds[j], kinds[i]);
        }
        for (int i = 0; i < episodes.Length; i++) episodes[i] = new Episode(kinds[i], random);
    }

    internal bool TryGetDemand(double elapsed, out int phase, out string name, out int essential, out int pending)
    {
        phase = (int)(elapsed / EpisodeSeconds);
        if (phase >= episodes.Length)
        {
            name = "";
            essential = pending = 0;
            return false;
        }

        Episode episode = episodes[phase];
        double offset = elapsed % EpisodeSeconds - episode.Onset;
        pending = 0;
        essential = S03SnapBudgetProtocol.QuietEssential;
        name = episode.Kind switch
        {
            EpisodeKind.QueueBuild => "queue_build",
            EpisodeKind.Sudden => "sudden",
            _ => "queue_clears"
        };
        // Pending jobs arrive before the execution window. Some queues clear without dispatch.
        if (episode.Kind != EpisodeKind.Sudden && offset < 0)
        {
            double progress = Math.Max(0, 1 + offset / episode.Lead);
            pending = (int)Math.Round(episode.Peak * progress);
        }
        if (episode.Kind != EpisodeKind.QueueClears && offset >= 0 && offset < episode.Hold)
            essential = episode.Peak;
        return true;
    }
}
