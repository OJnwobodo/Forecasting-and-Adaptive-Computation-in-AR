using Microsoft.MixedReality.Toolkit.Input;
using UnityEngine;

public sealed class S03SnapOrderButton : MonoBehaviour, IMixedRealityPointerHandler
{
    private S03TableTransferTask task;
    private int order;

    internal void Configure(S03TableTransferTask owner, int index)
    {
        task = owner;
        order = index;
    }

    public void OnPointerClicked(MixedRealityPointerEventData eventData)
    {
        if (!eventData.used && task != null && task.TrySelectSnapOrder(order)) eventData.Use();
    }

    public void OnPointerDown(MixedRealityPointerEventData eventData) { }
    public void OnPointerDragged(MixedRealityPointerEventData eventData) { }
    public void OnPointerUp(MixedRealityPointerEventData eventData) { }

#if UNITY_EDITOR
    [ContextMenu("Check this order selection")]
    private void CheckOrderSelection()
    {
        if (Application.isPlaying && task != null) task.TrySelectSnapOrder(order);
    }
#endif
}