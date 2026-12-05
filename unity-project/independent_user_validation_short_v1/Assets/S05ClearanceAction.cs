using Microsoft.MixedReality.Toolkit.Input;
using UnityEngine;

/// <summary>Far-ray click and near touch use the same action, with duplicate-event suppression.</summary>
public sealed class S05ClearanceAction : MonoBehaviour, IMixedRealityPointerHandler, IMixedRealityTouchHandler
{
    private S05ClearanceDemandTask owner;
    private int action;
    private double lastAction = double.NegativeInfinity;
    public void Configure(S05ClearanceDemandTask task, int command) { owner = task; action = command; }
    private void Invoke()
    {
        double now = Time.realtimeSinceStartupAsDouble;
        if (owner == null || now - lastAction < .35) return;
        lastAction = now;
        if (action < 0) owner.StartQualification();
        else owner.RotateBlock(action);
    }
    public void OnPointerClicked(MixedRealityPointerEventData eventData) { Invoke(); eventData.Use(); }
    public void OnPointerDown(MixedRealityPointerEventData eventData) { }
    public void OnPointerUp(MixedRealityPointerEventData eventData) { }
    public void OnPointerDragged(MixedRealityPointerEventData eventData) { }
    public void OnTouchStarted(HandTrackingInputEventData eventData) { Invoke(); eventData.Use(); }
    public void OnTouchCompleted(HandTrackingInputEventData eventData) { }
    public void OnTouchUpdated(HandTrackingInputEventData eventData) { }
}
