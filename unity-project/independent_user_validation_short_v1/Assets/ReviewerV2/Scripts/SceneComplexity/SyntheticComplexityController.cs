using System.Diagnostics;
using UnityEngine;

public class SyntheticComplexityController : MonoBehaviour
{
    [Header("Complexity tiers to log")]
    [Range(0, 5)] public int lightingTier = 0;
    [Range(0, 5)] public int shaderTier = 0;
    [Range(0, 5)] public int overdrawTier = 0;
    [Range(0, 5)] public int animationTier = 0;
    [Range(0, 5)] public int cpuStressTier = 0;

    [Header("Lighting workload")]
    public Light[] dynamicLights;
    public bool enableShadowsAtHighTiers = true;

    [Header("Shader/material workload")]
    public Renderer[] shaderTargetRenderers;
    public Material[] shaderTierMaterials;

    [Header("Transparency / overdraw workload")]
    public GameObject[] transparentPanels;

    [Header("Animation workload")]
    public Transform[] animatedObjects;
    public float baseRotationSpeedDeg = 30f;

    [Header("CPU workload")]
    public bool enableCpuStress = true;
    public int cpuIterationsPerTier = 5000;
    public float LastCpuStressMs { get; private set; }

    private int lastLightingTier = -1;
    private int lastShaderTier = -1;
    private int lastOverdrawTier = -1;

    private readonly Stopwatch cpuWatch = new Stopwatch();

    void Start()
    {
        ApplyAll();
        ApplyAnimationWorkload();
        ApplyCpuWorkload();
    }

    private void OnValidate()
    {
        ApplyAll();
        ApplyAnimationWorkload();
    }

    void Update()
    {
        if (lightingTier != lastLightingTier ||
            shaderTier != lastShaderTier ||
            overdrawTier != lastOverdrawTier)
        {
            ApplyAll();
        }

        ApplyAnimationWorkload();
        ApplyCpuWorkload();
    }

    private void ApplyAll()
    {
        ApplyLightingTier();
        ApplyShaderTier();
        ApplyOverdrawTier();

        lastLightingTier = lightingTier;
        lastShaderTier = shaderTier;
        lastOverdrawTier = overdrawTier;
    }

    private void ApplyLightingTier()
    {
        if (dynamicLights == null)
            return;

        int activeLightCount = Mathf.Clamp(lightingTier, 0, dynamicLights.Length);

        for (int i = 0; i < dynamicLights.Length; i++)
        {
            if (dynamicLights[i] == null)
                continue;

            bool active = i < activeLightCount;
            dynamicLights[i].enabled = active;

            if (active)
            {
                dynamicLights[i].intensity = 0.6f + 0.2f * lightingTier;

                if (enableShadowsAtHighTiers && lightingTier >= 4)
                    dynamicLights[i].shadows = LightShadows.Soft;
                else
                    dynamicLights[i].shadows = LightShadows.None;
            }
        }
    }

    private void ApplyShaderTier()
    {
        if (shaderTargetRenderers == null || shaderTierMaterials == null || shaderTierMaterials.Length == 0)
            return;

        int materialIndex = Mathf.Clamp(shaderTier, 0, shaderTierMaterials.Length - 1);
        Material selectedMaterial = shaderTierMaterials[materialIndex];

        if (selectedMaterial == null)
            return;

        foreach (Renderer r in shaderTargetRenderers)
        {
            if (r != null)
                r.sharedMaterial = selectedMaterial;
        }
    }

    private void ApplyOverdrawTier()
    {
        if (transparentPanels == null)
            return;

        int activePanelCount = Mathf.Clamp(overdrawTier, 0, transparentPanels.Length);

        for (int i = 0; i < transparentPanels.Length; i++)
        {
            if (transparentPanels[i] != null)
                transparentPanels[i].SetActive(i < activePanelCount);
        }
    }

    private void ApplyAnimationWorkload()
    {
        if (animatedObjects == null)
            return;

        bool animationActive = animationTier > 0;
        float speed = baseRotationSpeedDeg * animationTier;

        foreach (Transform t in animatedObjects)
        {
            if (t == null)
                continue;

            if (t.gameObject.activeSelf != animationActive)
                t.gameObject.SetActive(animationActive);

            if (animationActive)
            {
                t.Rotate(Vector3.up, speed * Time.deltaTime, Space.World);
            }
        }
    }

    private void ApplyCpuWorkload()
    {
        LastCpuStressMs = 0f;

        if (!enableCpuStress || cpuStressTier <= 0)
            return;

        int iterations = cpuStressTier * cpuIterationsPerTier;

        cpuWatch.Reset();
        cpuWatch.Start();

        float dummy = 0f;

        for (int i = 0; i < iterations; i++)
        {
            dummy += Mathf.Sqrt(i + 1f) * Mathf.Sin(i * 0.001f);
        }

        cpuWatch.Stop();

        LastCpuStressMs = (float)cpuWatch.Elapsed.TotalMilliseconds;

        // Prevent compiler from optimizing the loop away.
        if (dummy < -999999f)
            UnityEngine.Debug.Log(dummy);
    }
}