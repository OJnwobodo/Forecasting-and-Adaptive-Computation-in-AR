using System;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

/// <summary>
/// Essential placement workload driven by what the participant does, not by a clock.
/// Three components, each caused by observable behaviour a short time before it lands:
///  - support validation: dense surface checks while a held block is inside the approach zone of its pad
///    (precursor: block closing speed and distance to the pad);
///  - grab burst: anchor resolution for a fixed interval after a grab (precursor: hand speed toward a block);
///  - view refresh: target re-validation proportional to head angular speed (precursor: angular acceleration);
///  - walking (delivery task only): spatial-mesh style refresh proportional to smoothed walking speed.
/// </summary>
internal sealed class S03TaskDrivenDemand
{
    internal const int BaseEssential = 256;
    internal const int SupportEssential = 768;
    internal const int GrabBurstEssential = 512;
    internal const int HeadEssential = 384;
    internal const int MaximumEssential = 1536;
    internal const double ConditionSeconds = 75;
    internal const float ApproachRadius = .20f;
    internal const double GrabBurstSeconds = .35;
    internal const float HeadFullTurnDps = 90f;
    internal const int WalkEssential = 384;
    internal const float WalkFullSpeed = 1f;
    internal const float WalkSmoothing = .1f;

    internal struct Sample
    {
        public int Phase;
        public string PhaseName;
        public int Essential;
        public int LoadSupport;
        public int LoadGrab;
        public int LoadHead;
        public int LoadWalk;
        public float HeadLinSpeed;
        public float HeadAngSpeedDps;
        public float HandSpeed;
        public float HandTargetDist;
        public float BlockSpeed;
        public float BlockTargetDist;
        public float ClosingSpeed;
        public bool Held;
        public double SinceGrab;
    }

    private static readonly string[] PhaseNames = { "idle", "grab_burst", "lift", "approach" };

    private readonly S03TableTransferTask task;
    private readonly Transform head;
    private Vector3 lastHeadPosition;
    private Quaternion lastHeadRotation;
    private Vector3 lastHandPosition;
    private Vector3 lastBlockPosition;
    private float lastBlockTargetDist;
    private double lastTime;
    private bool hasHead;
    private bool hasHand;
    private bool hasBlock;
    private int lastBlockIndex = -1;
    private readonly bool walking;
    private float walkSpeed;

    internal S03TaskDrivenDemand(S03TableTransferTask task, Camera camera)
    {
        this.task = task;
        head = camera != null ? camera.transform : null;
        walking = task.UsesWalkingDelivery;
    }

    internal bool TryGetDemand(double elapsed, double now, out Sample sample)
    {
        sample = default;
        if (elapsed >= ConditionSeconds) return false;
        double dt = hasHead ? now - lastTime : 0;
        if (dt <= 0) dt = 1d / 60d;

        // Head kinematics.
        if (head != null)
        {
            if (hasHead)
            {
                sample.HeadLinSpeed = (float)(Vector3.Distance(head.position, lastHeadPosition) / dt);
                sample.HeadAngSpeedDps = (float)(Quaternion.Angle(head.rotation, lastHeadRotation) / dt);
            }
            lastHeadPosition = head.position;
            lastHeadRotation = head.rotation;
            hasHead = true;
        }
        lastTime = now;

        // Task state: held block, its pad, grab time.
        S03TableTransferTask.TaskState state = task.CaptureTaskState();
        sample.Held = state.Held;
        sample.SinceGrab = state.Held ? now - state.GrabTime : double.NaN;
        Vector3 reference = state.Held ? state.Target : state.NearestBlockStart;

        // Hand kinematics relative to the task reference point (pad when holding, nearest free block otherwise).
        if (HandJointUtils.TryGetJointPose(TrackedHandJoint.IndexTip, Handedness.Both, out MixedRealityPose pose))
        {
            if (hasHand) sample.HandSpeed = (float)(Vector3.Distance(pose.Position, lastHandPosition) / dt);
            sample.HandTargetDist = Vector3.Distance(pose.Position, reference);
            lastHandPosition = pose.Position;
            hasHand = true;
        }
        else
        {
            hasHand = false;
            sample.HandSpeed = float.NaN;
            sample.HandTargetDist = float.NaN;
        }

        // Held block kinematics.
        if (state.Held)
        {
            Vector3 offset = state.Position - state.Target;
            float distXZ = new Vector2(offset.x, offset.z).magnitude;
            sample.BlockTargetDist = distXZ;
            if (hasBlock && lastBlockIndex == state.BlockIndex)
            {
                sample.BlockSpeed = (float)(Vector3.Distance(state.Position, lastBlockPosition) / dt);
                sample.ClosingSpeed = (float)((lastBlockTargetDist - distXZ) / dt);
            }
            lastBlockPosition = state.Position;
            lastBlockTargetDist = distXZ;
            lastBlockIndex = state.BlockIndex;
            hasBlock = true;
        }
        else
        {
            hasBlock = false;
            lastBlockIndex = -1;
            sample.BlockSpeed = float.NaN;
            sample.BlockTargetDist = float.NaN;
            sample.ClosingSpeed = float.NaN;
        }

        // Load components.
        sample.LoadHead = Mathf.RoundToInt(HeadEssential * Mathf.Clamp01(sample.HeadAngSpeedDps / HeadFullTurnDps));
        if (state.Held)
        {
            if (sample.SinceGrab < GrabBurstSeconds) sample.LoadGrab = GrabBurstEssential;
            if (sample.BlockTargetDist <= ApproachRadius) sample.LoadSupport = SupportEssential;
        }
        if (walking)
        {
            walkSpeed += WalkSmoothing * (Mathf.Min(sample.HeadLinSpeed, 3f) - walkSpeed);
            sample.LoadWalk = Mathf.RoundToInt(WalkEssential * Mathf.Clamp01(walkSpeed / WalkFullSpeed));
        }
        sample.Essential = Math.Min(MaximumEssential, BaseEssential + sample.LoadSupport + sample.LoadGrab + sample.LoadHead + sample.LoadWalk);
        sample.Phase = !state.Held ? 0 : sample.LoadGrab > 0 ? 1 : sample.LoadSupport > 0 ? 3 : 2;
        sample.PhaseName = PhaseNames[sample.Phase];
        return true;
    }
}
