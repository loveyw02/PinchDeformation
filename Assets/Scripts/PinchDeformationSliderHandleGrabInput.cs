using System.Collections.Generic;
using UnityEngine;
using UnityEngine.EventSystems;

public sealed class PinchDeformationSliderHandleGrabInput : MonoBehaviour,
    IPointerDownHandler,
    IPointerUpHandler,
    IBeginDragHandler,
    IEndDragHandler,
    IDragHandler,
    IInitializePotentialDragHandler
{
    private readonly HashSet<int> activePointerIds = new HashSet<int>();

    public bool IsGrabbed => activePointerIds.Count > 0;
    public int ActivePointerCount => activePointerIds.Count;

    private void OnDisable()
    {
        activePointerIds.Clear();
    }

    public void OnPointerDown(PointerEventData eventData)
    {
        TrackPointer(eventData);
    }

    public void OnPointerUp(PointerEventData eventData)
    {
        ReleasePointer(eventData);
    }

    public void OnInitializePotentialDrag(PointerEventData eventData)
    {
        TrackPointer(eventData);
        eventData.useDragThreshold = false;
    }

    public void OnBeginDrag(PointerEventData eventData)
    {
        TrackPointer(eventData);
    }

    public void OnDrag(PointerEventData eventData)
    {
        TrackPointer(eventData);
    }

    public void OnEndDrag(PointerEventData eventData)
    {
        ReleasePointer(eventData);
    }

    public void ForceRelease()
    {
        activePointerIds.Clear();
    }

    private void TrackPointer(PointerEventData eventData)
    {
        if (eventData == null)
        {
            return;
        }

        activePointerIds.Add(eventData.pointerId);
    }

    private void ReleasePointer(PointerEventData eventData)
    {
        if (eventData == null)
        {
            activePointerIds.Clear();
            return;
        }

        activePointerIds.Remove(eventData.pointerId);
    }
}
