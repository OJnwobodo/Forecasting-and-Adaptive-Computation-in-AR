public enum ExperimentMode
{
    Baseline,        // no prediction, no adaptation
    PredictionOnly,  // prediction + log, no adaptation
    ClosedLoop       // prediction + adaptation + log
}
