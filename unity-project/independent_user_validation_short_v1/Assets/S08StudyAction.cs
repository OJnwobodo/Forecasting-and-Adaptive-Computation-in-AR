using Microsoft.MixedReality.Toolkit.Input;
using UnityEngine;
public sealed class S08StudyAction : MonoBehaviour,IMixedRealityPointerHandler,IMixedRealityTouchHandler
{
    private S08IndependentUserTask owner;private int command;private double last=-100;
    public void Configure(S08IndependentUserTask task,int action){owner=task;command=action;}
    private void Invoke(string source){double now=Time.realtimeSinceStartupAsDouble;if(owner==null)return;if(now-last<.35){owner.RecordStudyAction(command,source,true);return;}last=now;owner.StudyAction(command,source);}
    public void OnPointerClicked(MixedRealityPointerEventData data){Invoke("pointer_click");data.Use();}
    public void OnPointerDown(MixedRealityPointerEventData data){}
    public void OnPointerUp(MixedRealityPointerEventData data){}
    public void OnPointerDragged(MixedRealityPointerEventData data){}
    public void OnTouchStarted(HandTrackingInputEventData data){Invoke("touch_start");data.Use();}
    public void OnTouchCompleted(HandTrackingInputEventData data){}
    public void OnTouchUpdated(HandTrackingInputEventData data){}
}
