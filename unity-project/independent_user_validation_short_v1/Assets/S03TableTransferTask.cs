using System;
using System.Collections;
using System.Globalization;
using System.IO;
using Microsoft.MixedReality.Toolkit.Input;
using Microsoft.MixedReality.Toolkit.UI;
using Microsoft.MixedReality.Toolkit.Utilities;
using UnityEngine;

public sealed partial class S03TableTransferTask : MonoBehaviour
{
    [SerializeField] private Transform roomRoot;
    [SerializeField] private BoxCollider table;
    [SerializeField] private S03PlacementQueryBench placementBench;
    [SerializeField, Min(.5f)] private float tableDistance = .85f;
    [SerializeField, Min(.1f)] private float tableBelowEye = .28f;
    [SerializeField, Tooltip("Pads sit on a second table across the room and move to a new spot after every placement, so each carry is a walk.")]
    private bool walkingDelivery;
    [SerializeField, Tooltip("Delivery table centre in RealisticEnvironment local space.")]
    private Vector3 deliveryTableLocal = new Vector3(.8f, -.25f, 2.65f);
    [SerializeField] private Vector3 deliveryTableSize = new Vector3(1f, .12f, .6f);

    private const float BlockSize = .085f;
    private const float PadSize = .125f;
    private const float PadHeight = .006f;
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;
    private static readonly string[] BlockLabels = { "A", "B", "C" };
    private static readonly Color[] BlockColors =
    {
        new Color(.15f, .67f, 1f),
        new Color(1f, .52f, .09f),
        new Color(.62f, .24f, .88f)
    };

    private sealed class TransferBlock
    {
        public GameObject Object;
        public ObjectManipulator Manipulator;
        public Collider GrabCollider;
        public Vector3 StartPosition;
        public Vector3 TargetPosition;
        public double ResetAt = double.PositiveInfinity;
        public bool Held;
        public bool PracticeGrab;
        public IMixedRealityPointer GrabPointer;
        public Vector3 LocalGrabPoint;
        public Vector3 PointerGrabOffset;
        public int GrabSequence;
        public double GrabTime;
        public Transform Pad;
        public Transform PadLabel;
        public bool RelocateOnReset;
    }

    private readonly TransferBlock[] blocks = new TransferBlock[3];
    private readonly Material[] materials = new Material[8];
    private Transform taskObjects;
    private Font labelFont;
    private TextMesh statusText;
    private GameObject previewMarker;
    private GameObject snapOrderPicker;
    internal int SelectedSnapOrder { get; private set; } = -1;
    internal string EventLogFileName { get; private set; }
    internal string GbdtCollectionSessionId { get; private set; }
    private int previewBlockIndex = -1;
    private int previewGrabSequence;
    private Vector3 previewSnapPosition;
    private double previewSampleTime;
    private StreamWriter events;
    private int placements;
    private int misses;
    private bool started;
    private bool finished;
    private bool snapComparisonRecording;
    private int gbdtCollectionRun;
    private BoxCollider deliveryTable;
    private readonly System.Random padRandom = new System.Random(Environment.TickCount);
    internal bool UsesWalkingDelivery => walkingDelivery;

    private IEnumerator Start()
    {
        yield return new WaitForSecondsRealtime(.5f);
        Camera camera = Camera.main;
        if (camera == null || roomRoot == null || table == null || placementBench == null ||
            !roomRoot.gameObject.activeInHierarchy || !table.gameObject.activeInHierarchy || !table.enabled ||
            !table.transform.IsChildOf(roomRoot) || placementBench.gameObject.activeSelf)
        {
            Debug.LogError("[Table transfer] Assign the active room, its table collider, and an inactive PlacementQueryBench object.", this);
            enabled = false;
            yield break;
        }

        Renderer tabletop = table.GetComponent<Renderer>();
        if (tabletop == null || tabletop.sharedMaterial == null)
        {
            Debug.LogError("[Table transfer] The table needs a renderer and a material.", this);
            enabled = false;
            yield break;
        }

        PositionRoom(camera.transform);
        taskObjects = new GameObject("Transfer blocks and pads").transform;
        taskObjects.SetParent(transform, false);
        labelFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (walkingDelivery) CreateDeliveryTable(tabletop.sharedMaterial);
        for (int i = 0; i < blocks.Length; i++)
            CreateBlockAndPad(i, tabletop.sharedMaterial);
        if (walkingDelivery)
        {
            for (int i = 0; i < blocks.Length; i++) RelocatePad(i, false);
            Physics.SyncTransforms();
        }

        Vector3 statusPosition = TablePoint(0f, .43f) + Vector3.up * .17f;
        var signMaterial = new Material(tabletop.sharedMaterial) { color = new Color(.06f, .15f, .27f) };
        materials[6] = signMaterial;
        GameObject sign = CreatePart("Instruction sign", statusPosition + roomRoot.forward * .008f,
            new Vector3(.62f, .115f, .012f), signMaterial);
        sign.GetComponent<Collider>().enabled = false;
        statusText = CreateLabel("Transfer instructions", statusPosition, .0065f);
        if (placementBench.UsesSnapBudgetPilot)
        {
            materials[7] = new Material(tabletop.sharedMaterial) { color = new Color(.42f, 1f, .18f) };
            previewMarker = CreatePart("Snap preview", blocks[0].TargetPosition, new Vector3(.025f, .007f, .025f), materials[7]);
            previewMarker.GetComponent<Collider>().enabled = false;
            previewMarker.SetActive(false);
            if (placementBench.UsesTaskValidation)
            {
                BeginValidationSession(signMaterial);
                yield break;
            }
            if (placementBench.UsesSnapGbdtCollection)
            {
                GbdtCollectionSessionId = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", Invariant);
                PrepareGbdtCollectionRun(1);
                SetStatus("Pinch a block to start.");
                yield break;
            }
            CreateSnapOrderPicker(signMaterial);
            SetStatus("Choose run order 1 to 4.");
        }
        else
        {
            SetStatus(walkingDelivery ? "Carry each block to its letter\non the far table. Pinch to start." : "Match blocks to letters.\nPinch to start.");
        }
        OpenEventLog();
        WriteEvent("ready", -1, "", Vector3.zero);
        events.Flush();
    }

    private void PositionRoom(Transform viewer)
    {
        Vector3 forward = Vector3.ProjectOnPlane(viewer.forward, Vector3.up).normalized;
        if (forward.sqrMagnitude < .5f) forward = Vector3.forward;
        roomRoot.rotation = Quaternion.LookRotation(forward, Vector3.up);
        Vector3 desiredTop = viewer.position + forward * tableDistance - Vector3.up * tableBelowEye;
        roomRoot.position += desiredTop - TablePoint(0f, 0f);
        Physics.SyncTransforms();
    }

    private Vector3 TablePoint(float horizontal, float depth)
    {
        return table.transform.TransformPoint(table.center + Vector3.Scale(table.size, new Vector3(horizontal, .5f, depth)));
    }

    private void CreateBlockAndPad(int id, Material tabletop)
    {
        float depth = (id - 1) * .25f;
        Vector3 start = TablePoint(-.16f, depth) + Vector3.up * (BlockSize / 2f);
        Vector3 padPosition = TablePoint(.16f, depth) + Vector3.up * (PadHeight / 2f);
        Vector3 target = padPosition + Vector3.up * ((PadHeight + BlockSize) / 2f);
        var padMaterial = new Material(tabletop) { color = BlockColors[id] };
        var blockMaterial = new Material(tabletop) { color = BlockColors[id] };
        materials[id * 2] = padMaterial;
        materials[id * 2 + 1] = blockMaterial;

        string label = BlockLabels[id];
        GameObject pad = CreatePart($"Pad {label}", padPosition, new Vector3(PadSize, PadHeight, PadSize), padMaterial);
        pad.GetComponent<Collider>().enabled = false;
        GameObject block = CreatePart($"Block {label}", start, Vector3.one * BlockSize, blockMaterial);
        TextMesh padLabel = CreateLabel($"Pad {label} label", padPosition + Vector3.up * .035f + roomRoot.right * .085f, .007f);
        TextMesh blockLabel = CreateLabel($"Block {label} label", start + Vector3.up * .055f, .006f);
        if (padLabel != null) padLabel.text = label;
        if (blockLabel != null)
        {
            blockLabel.text = label;
            blockLabel.transform.SetParent(block.transform, true);
        }
        blocks[id] = new TransferBlock
        {
            Pad = pad.transform,
            PadLabel = padLabel != null ? padLabel.transform : null,
            Object = block,
            GrabCollider = block.GetComponent<Collider>(),
            StartPosition = start,
            TargetPosition = target
        };

        block.AddComponent<NearInteractionGrabbable>();
        var manipulator = blocks[id].Manipulator = block.AddComponent<ObjectManipulator>();
        manipulator.ManipulationType = ManipulationHandFlags.OneHanded;
        manipulator.AllowFarManipulation = true;
        manipulator.OnManipulationStarted.AddListener(data => OnGrab(id, data));
        manipulator.OnManipulationEnded.AddListener(data => OnRelease(id, data));
    }

    private void CreateDeliveryTable(Material tabletop)
    {
        GameObject top = GameObject.CreatePrimitive(PrimitiveType.Cube);
        top.name = "DeliveryTable";
        top.transform.SetParent(roomRoot, false);
        top.transform.localPosition = deliveryTableLocal;
        top.transform.localRotation = Quaternion.identity;
        top.transform.localScale = deliveryTableSize;
        top.GetComponent<Renderer>().sharedMaterial = tabletop;
        deliveryTable = top.GetComponent<BoxCollider>();
        float legHeight = .45f;
        for (int i = 0; i < 4; i++)
        {
            GameObject leg = GameObject.CreatePrimitive(PrimitiveType.Cube);
            leg.name = $"DeliveryTableLeg_{i}";
            Destroy(leg.GetComponent<Collider>());
            leg.transform.SetParent(roomRoot, false);
            float x = (i % 2 == 0 ? -1 : 1) * (deliveryTableSize.x * .5f - .06f);
            float z = (i < 2 ? -1 : 1) * (deliveryTableSize.z * .5f - .06f);
            leg.transform.localPosition = deliveryTableLocal + new Vector3(x, -(deliveryTableSize.y + legHeight) * .5f, z);
            leg.transform.localRotation = Quaternion.identity;
            leg.transform.localScale = new Vector3(.06f, legHeight, .06f);
            leg.GetComponent<Renderer>().sharedMaterial = tabletop;
        }
    }

    private Vector3 DeliveryPoint(float horizontal, float depth)
    {
        return deliveryTable.transform.TransformPoint(deliveryTable.center + Vector3.Scale(deliveryTable.size, new Vector3(horizontal, .5f, depth)));
    }

    /// <summary>Moves a pad to a random free spot on the delivery table so the next carry has a new path and length.</summary>
    private void RelocatePad(int id, bool log)
    {
        TransferBlock block = blocks[id];
        float marginX = (PadSize * .5f + .05f) / deliveryTableSize.x;
        float marginZ = (PadSize * .5f + .05f) / deliveryTableSize.z;
        Vector3 position = block.Pad.position;
        for (int attempt = 0; attempt < 60; attempt++)
        {
            float h = Mathf.Lerp(-.5f + marginX, .5f - marginX, (float)padRandom.NextDouble());
            float d = Mathf.Lerp(-.5f + marginZ, .5f - marginZ, (float)padRandom.NextDouble());
            Vector3 candidate = DeliveryPoint(h, d) + Vector3.up * (PadHeight / 2f);
            bool clear = true;
            for (int other = 0; other < blocks.Length; other++)
            {
                if (other == id || blocks[other] == null) continue;
                Vector3 offset = candidate - blocks[other].Pad.position;
                if (new Vector2(offset.x, offset.z).magnitude < PadSize + .05f) { clear = false; break; }
            }
            position = candidate;
            if (clear) break;
        }
        block.Pad.position = position;
        if (block.PadLabel != null)
            block.PadLabel.position = position + Vector3.up * .035f + roomRoot.right * .085f;
        block.TargetPosition = position + Vector3.up * ((PadHeight + BlockSize) / 2f);
        if (log) WriteEvent("pad_moved", id, "", position);
    }

    private GameObject CreatePart(string name, Vector3 position, Vector3 size, Material material)
    {
        GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
        part.name = name;
        part.transform.SetParent(taskObjects, false);
        part.transform.SetPositionAndRotation(position, roomRoot.rotation);
        part.transform.localScale = size;
        part.GetComponent<Renderer>().sharedMaterial = material;
        return part;
    }

    private void CreateSnapOrderPicker(Material buttonMaterial)
    {
        snapOrderPicker = new GameObject("Run Order Selector");
        snapOrderPicker.transform.SetParent(taskObjects, false);
        foreach (TransferBlock block in blocks) block.Object.SetActive(false);

        Vector3 center = TablePoint(0f, .32f) + Vector3.up * .082f;
        for (int i = 0; i < S03SnapBudgetProtocol.ConditionCount; i++)
        {
            string number = (i + 1).ToString(Invariant);
            Vector3 position = center + roomRoot.right * ((i - 1.5f) * .136f);
            GameObject button = CreatePart($"Run order {number}", position, new Vector3(.118f, .066f, .022f), buttonMaterial);
            button.transform.SetParent(snapOrderPicker.transform, true);
            button.AddComponent<S03SnapOrderButton>().Configure(this, i);
            TextMesh label = CreateLabel($"Order {number} label", position - roomRoot.forward * .012f, .009f);
            if (label == null) continue;
            label.text = number;
            label.transform.SetParent(snapOrderPicker.transform, true);
        }
    }

    internal bool TrySelectSnapOrder(int order)
    {
        if (placementBench.UsesTaskValidation) return TryContinueValidation();
        if (snapOrderPicker == null || SelectedSnapOrder >= 0 || started ||
            order < 0 || order >= S03SnapBudgetProtocol.ConditionCount) return false;

        SelectedSnapOrder = order;
        snapOrderPicker.SetActive(false);
        foreach (TransferBlock block in blocks) block.Object.SetActive(true);
        SetStatus(placementBench.UsesSnapPractice
            ? $"Order {order + 1} selected.\nPinch a block to practise."
            : $"Order {order + 1} selected.\nPinch a block to start.");
        Debug.Log($"[Table transfer] Selected order {order + 1} (index {order}).", this);
        return true;
    }

    private void OnGrab(int id, ManipulationEventData data)
    {
        TransferBlock block = blocks[id];
        if (validationWaiting || finished || block.Held || !double.IsPositiveInfinity(block.ResetAt) ||
            (snapOrderPicker != null && SelectedSnapOrder < 0)) return;
        if (!started)
        {
            started = true;
            placementBench.gameObject.SetActive(true);
            if (placementBench.UsesSnapPractice)
                SetStatus("Practice. Match blocks to letters.");
            else
                SetStatus(walkingDelivery ? "Carry it to its letter\non the far table." :
                    previewMarker != null ? "Green marker shows the snap." : "Lift to the matching letter.");
        }
        block.Held = true;
        block.PracticeGrab = placementBench.UsesSnapPractice && !snapComparisonRecording;
        if (placementBench.MeasuresSnapGrabAnchor && data.Pointer != null && !data.IsNearInteraction)
        {
            block.GrabPointer = data.Pointer;
            block.LocalGrabPoint = block.Object.transform.InverseTransformPoint(data.PointerCentroid);
            block.PointerGrabOffset = Quaternion.Inverse(data.Pointer.Rotation) * (data.PointerCentroid - data.Pointer.Position);
        }
        block.GrabSequence++;
        block.GrabTime = Time.realtimeSinceStartupAsDouble;
        WriteEvent(block.PracticeGrab ? "practice_grab" : "grab", id,
            data.IsNearInteraction ? "near" : "far", block.Object.transform.position);
    }

    internal void BeginSnapComparisonRecording()
    {
        snapComparisonRecording = true;
        SetStatus("Recording. Match blocks to letters.");
        WriteEvent("recording_start", -1, "", Vector3.zero);
    }

    internal void PrepareGbdtCollectionRun(int run)
    {
        gbdtCollectionRun = run;
        placements = 0;
        misses = 0;
        snapComparisonRecording = false;
        foreach (TransferBlock block in blocks)
        {
            block.Object.transform.SetPositionAndRotation(block.StartPosition, roomRoot.rotation);
            block.ResetAt = double.PositiveInfinity;
            block.GrabSequence = 0;
            block.PracticeGrab = false;
            block.GrabCollider.enabled = true;
        }
        Physics.SyncTransforms();
        OpenEventLog($"{GbdtCollectionSessionId}_run{run:D2}");
        WriteEvent("ready", -1, "", Vector3.zero);
        events.Flush();
        SetStatus("Practice. Match blocks to letters.");
    }

    internal void FinishGbdtCollectionRun()
    {
        WriteEvent("complete", -1, "", Vector3.zero);
        CloseEventLog();
        foreach (TransferBlock block in blocks)
        {
            block.Held = false;
            block.GrabPointer = null;
            block.Manipulator.ForceEndManipulation();
        }
    }

    private void OnRelease(int id, ManipulationEventData data)
    {
        TransferBlock block = blocks[id];
        if (!block.Held) return;
        block.Held = false;
        block.GrabPointer = null;
        Vector3 snap = block.TargetPosition;
        if (previewBlockIndex == id)
        {
            snap = previewSnapPosition;
            ClearSnapPreview();
        }
        if (finished) return;

        Vector3 position = block.Object.transform.position;
        Vector3 error = roomRoot.InverseTransformDirection(position - block.TargetPosition);
        bool placed = Mathf.Abs(error.x) <= PadSize * .5f &&
                      Mathf.Abs(error.z) <= PadSize * .5f &&
                      Mathf.Abs(error.y) <= .12f;
        if (placed)
        {
            if (!block.PracticeGrab) placements++;
            block.Object.transform.SetPositionAndRotation(snap, roomRoot.rotation);
            block.RelocateOnReset = walkingDelivery;
        }
        else
        {
            if (!block.PracticeGrab) misses++;
        }
        string outcome = placed ? "placed" : "miss";
        WriteEvent(block.PracticeGrab ? "practice_" + outcome : outcome, id,
            data.IsNearInteraction ? "near" : "far", position);
        block.GrabCollider.enabled = false;
        block.ResetAt = Time.realtimeSinceStartupAsDouble + (placed ? .6d : .2d);
        if (!block.PracticeGrab)
            SetStatus(placed ? $"Placed {placements}. Keep going." : "Try the matching pad.");
    }

    private void Update()
    {
        if (finished) return;
        if (started && placementBench.IsComplete)
        {
            finished = true;
            ClearSnapPreview();
            if (placementBench.UsesSnapGbdtCollection || placementBench.UsesTaskValidation)
            {
                SetStatus("All four runs saved.\nYou can close the app.");
                return;
            }
            SetStatus($"Run complete. Placed {placements}.\nYou can close the app.");
            WriteEvent("complete", -1, "", Vector3.zero);
            CloseEventLog();
            return;
        }

        if (previewBlockIndex >= 0 && !CanPreview(previewBlockIndex, previewGrabSequence)) ClearSnapPreview();

        double now = Time.realtimeSinceStartupAsDouble;
        foreach (TransferBlock block in blocks)
        {
            if (block == null || now < block.ResetAt) continue;
            block.Object.transform.SetPositionAndRotation(block.StartPosition, roomRoot.rotation);
            block.ResetAt = double.PositiveInfinity;
            block.GrabCollider.enabled = true;
            if (walkingDelivery && block.RelocateOnReset)
            {
                block.RelocateOnReset = false;
                RelocatePad(System.Array.IndexOf(blocks, block), true);
                Physics.SyncTransforms();
            }
        }
    }

    internal Collider SnapTable => walkingDelivery && deliveryTable != null ? deliveryTable : table;
    internal Vector3 SnapRight => roomRoot.right;
    internal Vector3 SnapForward => roomRoot.forward;
    internal const float SnapHalfSpan = (PadSize - BlockSize) * .5f;

    internal readonly struct SnapInput
    {
        internal readonly int BlockIndex;
        internal readonly int GrabSequence;
        internal readonly string Label;
        internal readonly Vector3 Position;
        internal readonly Vector3 Target;
        internal readonly bool Eligible;

        internal SnapInput(int blockIndex, int grabSequence, string label, Vector3 position, Vector3 target, bool eligible)
        {
            BlockIndex = blockIndex;
            GrabSequence = grabSequence;
            Label = label;
            Position = position;
            Target = target;
            Eligible = eligible;
        }
    }

    internal readonly struct TaskState
    {
        internal readonly bool Held;
        internal readonly int BlockIndex;
        internal readonly Vector3 Position;
        internal readonly Vector3 Target;
        internal readonly double GrabTime;
        internal readonly Vector3 NearestBlockStart;

        internal TaskState(bool held, int blockIndex, Vector3 position, Vector3 target, double grabTime, Vector3 nearestBlockStart)
        {
            Held = held;
            BlockIndex = blockIndex;
            Position = position;
            Target = target;
            GrabTime = grabTime;
            NearestBlockStart = nearestBlockStart;
        }
    }

    /// <summary>Held block, its pad and grab time; when nothing is held, the start pad of the first free block.</summary>
    internal TaskState CaptureTaskState()
    {
        for (int i = 0; i < blocks.Length; i++)
        {
            TransferBlock block = blocks[i];
            if (block != null && block.Held)
                return new TaskState(true, i, block.Object.transform.position, block.TargetPosition, block.GrabTime, block.StartPosition);
        }
        Vector3 nearest = blocks[1] != null ? blocks[1].StartPosition : Vector3.zero;
        return new TaskState(false, -1, nearest, nearest, double.NaN, nearest);
    }

    internal SnapInput CaptureSnapInput()
    {
        SnapInput input = new SnapInput(-1, 0, "", blocks[0].TargetPosition, blocks[0].TargetPosition, false);
        for (int i = 0; i < blocks.Length; i++)
        {
            TransferBlock block = blocks[i];
            if (!block.Held) continue;
            Vector3 position = block.Object.transform.position;
            bool eligible = IsPreviewEligible(block, position);
            var candidate = new SnapInput(i, block.GrabSequence, BlockLabels[i], position, block.TargetPosition, eligible);
            if (eligible) return candidate;
            if (input.BlockIndex < 0) input = candidate;
        }
        return input;
    }

    internal bool ShowSnapPreview(SnapInput input, Vector3 candidate, double sampleTime, int sampleFrame = -1)
    {
        if (!input.Eligible || !CanPreview(input.BlockIndex, input.GrabSequence)) return false;
        previewBlockIndex = input.BlockIndex;
        previewGrabSequence = input.GrabSequence;
        previewSnapPosition = candidate;
        previewSampleTime = sampleTime;
        validationPreviewSampleFrame = sampleFrame;
        previewMarker.transform.position = candidate - Vector3.up * (BlockSize * .5f - .005f);
        if (!previewMarker.activeSelf) previewMarker.SetActive(true);
        return true;
    }

    internal double SnapPreviewAge(double now, SnapInput input)
    {
        return input.Eligible && input.BlockIndex == previewBlockIndex && input.GrabSequence == previewGrabSequence
            ? (now - previewSampleTime) * 1000d
            : double.NaN;
    }

    internal double SnapGrabAnchorErrorMm(SnapInput input, out bool practiceGrab)
    {
        practiceGrab = false;
        if (input.BlockIndex < 0) return double.NaN;
        TransferBlock block = blocks[input.BlockIndex];
        practiceGrab = block.PracticeGrab;
        IMixedRealityPointer pointer = block.GrabPointer;
        if (pointer == null || !pointer.IsInteractionEnabled) return double.NaN;
        Vector3 rayAnchor = pointer.Position + pointer.Rotation * block.PointerGrabOffset;
        Vector3 objectAnchor = block.Object.transform.TransformPoint(block.LocalGrabPoint);
        return Vector3.Distance(rayAnchor, objectAnchor) * 1000d;
    }

    internal void ClearSnapPreview()
    {
        if (previewMarker != null && previewMarker.activeSelf) previewMarker.SetActive(false);
        previewBlockIndex = -1;
        validationPreviewSampleFrame = -1;
    }

    private bool CanPreview(int id, int sequence)
    {
        TransferBlock block = blocks[id];
        return block.Held && block.GrabSequence == sequence && IsPreviewEligible(block, block.Object.transform.position);
    }

    private bool IsPreviewEligible(TransferBlock block, Vector3 position)
    {
        Vector3 offset = roomRoot.InverseTransformDirection(position - block.TargetPosition);
        return Mathf.Abs(offset.x) <= .16f && Mathf.Abs(offset.z) <= .16f && Mathf.Abs(offset.y) <= .18f;
    }

    private TextMesh CreateLabel(string name, Vector3 position, float characterSize)
    {
        if (labelFont == null) return null;
        var label = new GameObject(name);
        label.transform.SetParent(taskObjects, false);
        label.transform.SetPositionAndRotation(position, roomRoot.rotation);
        var text = label.AddComponent<TextMesh>();
        text.font = labelFont;
        text.fontSize = 64;
        text.characterSize = characterSize;
        text.anchor = TextAnchor.MiddleCenter;
        text.alignment = TextAlignment.Center;
        text.color = Color.white;
        label.GetComponent<MeshRenderer>().sharedMaterial = labelFont.material;
        return text;
    }

    private void SetStatus(string text)
    {
        if (validationRun > 0 && !finished)
            text = $"Run {validationRun}/4 - order {SelectedSnapOrder + 1}\n{text}";
        if (gbdtCollectionRun > 0 && !finished)
            text = $"Run {gbdtCollectionRun}/{S03PlacementQueryBench.GbdtCollectionRuns}\n{text}";
        if (statusText != null) statusText.text = text;
    }

    private void OpenEventLog(string stamp = null)
    {
        string device = Application.isEditor ? "Editor_PC" : Application.platform.ToString();
        stamp = stamp ?? DateTime.UtcNow.ToString("yyyyMMdd_HHmmss_fff", Invariant);
        EventLogFileName = $"S03_TableTransfer_{device}_{stamp}_events.csv";
        string path = Path.Combine(Application.persistentDataPath, EventLogFileName);
        CloseEventLog();
        events = new StreamWriter(path);
        events.Write("realtime_s,frame_idx,event,block_label,input,world_x,world_y,world_z,placements,misses");
        if (placementBench.UsesTaskValidation) events.Write(",session_id,run_index,order_index,condition_block,condition");
        events.WriteLine();
        Debug.Log($"[Table transfer] Logging {path}", this);
    }

    private void WriteEvent(string name, int id, string input, Vector3 position)
    {
        if (events == null) return;
        string label = id >= 0 ? BlockLabels[id] : "";
        events.Write(FormattableString.Invariant(
            $"{Time.realtimeSinceStartupAsDouble:F6},{Time.frameCount},{name},{label},{input},{position.x:F4},{position.y:F4},{position.z:F4},{placements},{misses}"));
        if (placementBench.UsesTaskValidation)
            events.Write($",{ValidationSessionId},{validationRun},{SelectedSnapOrder},{validationBlock},{validationCondition}");
        events.WriteLine();
    }

    private void OnApplicationPause(bool paused)
    {
        if (placementBench != null && placementBench.UsesTaskValidation)
            WriteEvent(paused ? "application_pause" : "application_resume", -1, "", Vector3.zero);
        if (paused) events?.Flush();
    }

    private void CloseEventLog()
    {
        events?.Dispose();
        events = null;
    }

    private void OnDestroy()
    {
        CloseEventLog();
        if (taskObjects != null) Destroy(taskObjects.gameObject);
        foreach (Material material in materials)
            if (material != null) Destroy(material);
    }

#if UNITY_EDITOR
    [ContextMenu("Check one grab and matching drop")]
    private void CheckOneTransfer()
    {
        TransferBlock block = blocks[0];
        if (!Application.isPlaying || block == null || block.Held || finished ||
            !double.IsPositiveInfinity(block.ResetAt) || (snapOrderPicker != null && SelectedSnapOrder < 0)) return;

        var data = new ManipulationEventData { ManipulationSource = block.Object };
        var manipulator = block.Object.GetComponent<ObjectManipulator>();
        WriteEvent("editor_test", 0, "", block.Object.transform.position);
        manipulator.OnManipulationStarted.Invoke(data);
        block.Object.transform.position = block.TargetPosition;
        if (previewMarker != null)
        {
            StartCoroutine(CheckPreviewThenDrop(manipulator, data));
            return;
        }
        manipulator.OnManipulationEnded.Invoke(data);
    }

    private IEnumerator CheckPreviewThenDrop(ObjectManipulator manipulator, ManipulationEventData data)
    {
        double deadline = Time.realtimeSinceStartupAsDouble + 5;
        while (!previewMarker.activeSelf && Time.realtimeSinceStartupAsDouble < deadline) yield return null;
        if (previewMarker.activeSelf)
            Debug.Log("[Table transfer] Editor check validated a snap position and displayed the preview.", this);
        else
            Debug.LogError("[Table transfer] Editor check did not receive a snap preview.", this);
        manipulator.OnManipulationEnded.Invoke(data);
    }
#endif
}
