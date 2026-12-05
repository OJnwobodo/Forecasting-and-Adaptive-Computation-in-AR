using UnityEngine;

public class SyntheticWorkloadScheduler : MonoBehaviour
{
    [Header("References")]
    public SyntheticComplexityController complexity;

    [Header("Scheduler")]
    public bool runOnPlay = true;
    public bool loopProfile = false;

    [Tooltip("Total profile length in seconds before holding or looping.")]
    public float profileDurationSeconds = 120f;

    [Header("Current phase read-only")]
    public string currentPhase = "Idle";
    public float elapsedSeconds = 0f;

    private bool running = false;
    private float startTime = 0f;

    void Start()
    {
        if (complexity == null)
            complexity = FindObjectOfType<SyntheticComplexityController>();

        if (runOnPlay)
            StartProfile();
    }

    void Update()
    {
        if (!running || complexity == null)
            return;

        elapsedSeconds = Time.unscaledTime - startTime;

        float t = elapsedSeconds;

        if (loopProfile && profileDurationSeconds > 0f)
            t = t % profileDurationSeconds;

        ApplyProfile(t);
    }

    public void StartProfile()
    {
        if (complexity == null)
            complexity = FindObjectOfType<SyntheticComplexityController>();

        startTime = Time.unscaledTime;
        elapsedSeconds = 0f;
        running = true;

        ApplyProfile(0f);
    }

    public void StopProfile()
    {
        running = false;
        ResetComplexity();
    }

    public void ResetComplexity()
    {
        if (complexity == null)
            return;

        complexity.lightingTier = 0;
        complexity.shaderTier = 0;
        complexity.overdrawTier = 0;
        complexity.animationTier = 0;
        complexity.cpuStressTier = 0;

        currentPhase = "Reset";
    }

    private void ApplyProfile(float t)
    {
        float phaseLength = Mathf.Max(1f, profileDurationSeconds / 6f);

        // Phase 0: clean baseline
        if (t < phaseLength)
        {
            currentPhase = "baseline_clean";
            complexity.lightingTier = 0;
            complexity.shaderTier = 0;
            complexity.overdrawTier = 0;
            complexity.animationTier = 0;
            complexity.cpuStressTier = 0;
        }
        // Phase 1: lighting only
        else if (t < phaseLength * 2f)
        {
            currentPhase = "lighting_only";
            complexity.lightingTier = 3;
            complexity.shaderTier = 0;
            complexity.overdrawTier = 0;
            complexity.animationTier = 0;
            complexity.cpuStressTier = 0;
        }
        // Phase 2: transparent AR overlays / overdraw
        else if (t < phaseLength * 3f)
        {
            currentPhase = "overdraw_only";
            complexity.lightingTier = 0;
            complexity.shaderTier = 0;
            complexity.overdrawTier = 5;
            complexity.animationTier = 0;
            complexity.cpuStressTier = 0;
        }
        // Phase 3: animation only
        else if (t < phaseLength * 4f)
        {
            currentPhase = "animation_only";
            complexity.lightingTier = 0;
            complexity.shaderTier = 0;
            complexity.overdrawTier = 0;
            complexity.animationTier = 3;
            complexity.cpuStressTier = 0;
        }
        // Phase 4: CPU stress only
        else if (t < phaseLength * 5f)
        {
            currentPhase = "cpu_only";
            complexity.lightingTier = 0;
            complexity.shaderTier = 0;
            complexity.overdrawTier = 0;
            complexity.animationTier = 0;
            complexity.cpuStressTier = 3;
        }
        // Phase 5: combined workload burst
        else if (t < phaseLength * 6f)
        {
            currentPhase = "combined_burst";
            complexity.lightingTier = 3;
            complexity.shaderTier = 0;
            complexity.overdrawTier = 5;
            complexity.animationTier = 3;
            complexity.cpuStressTier = 3;
        }
        // Hold clean state after profile ends
        else
        {
            currentPhase = "profile_complete";
            complexity.lightingTier = 0;
            complexity.shaderTier = 0;
            complexity.overdrawTier = 0;
            complexity.animationTier = 0;
            complexity.cpuStressTier = 0;
        }
    }
}