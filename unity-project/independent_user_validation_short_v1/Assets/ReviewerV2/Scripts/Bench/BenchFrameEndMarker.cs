using System.Diagnostics;
using UnityEngine;

/// <summary>
/// Runs after every other script's LateUpdate and reports the time stamp to the bench controller.
/// Added automatically by BenchSweepController; do not add it by hand.
/// </summary>
[DefaultExecutionOrder(10000)]
public class BenchFrameEndMarker : MonoBehaviour
{
    [HideInInspector] public BenchSweepController owner;

    void LateUpdate()
    {
        if (owner != null) owner.OnFrameEnd(Stopwatch.GetTimestamp());
    }
}
