using UnityEngine;

public sealed class Task2DCdGainCursorDriver : MonoBehaviour
{
    private enum ControlPositionSource
    {
        PinchMidpoint,
        IndexTip,
        IndexDistal
    }

    [Header("References")]
    [SerializeField] private PinchDeformationForceData forceData;
    [SerializeField] private PinchDeformationPinchDistanceInput pinchDistanceInput;
    [SerializeField] private Task2DShapePath shapePath;
    [SerializeField] private RectTransform canvasRect;
    [SerializeField] private RectTransform cursorRect;
    [SerializeField] private RectTransform cursorBoundsRect;

    [Header("Interaction")]
    [SerializeField] private ControlPositionSource controlPositionSource = ControlPositionSource.PinchMidpoint;
    [SerializeField] private bool requirePinch = true;
    [SerializeField] private bool startAtPathStart = true;
    [SerializeField] private bool clampCursorToCanvas = true;
    [SerializeField, Min(0.01f)] private float cursorBoundsScale = 1f;
    [SerializeField, Range(0f, 0.45f)] private float clampPaddingFraction = 0f;

    [Header("Release Rollback Stabilization")]
    [SerializeField] private bool enableReleaseRollback = true;
    [SerializeField, Min(0f)] private float releaseRollbackWindowSeconds = 0.2f;

    private Vector3 previousControlPosition;
    private readonly Vector3[] boundsWorldCorners = new Vector3[4];
    private readonly System.Collections.Generic.List<RollbackSample> rollbackSamples =
        new System.Collections.Generic.List<RollbackSample>(64);
    private Vector2 cursorPositionMeters;
    private bool hasPreviousControlPosition;
    private bool hasLoggedMissingReference;
    private bool wasRollbackInteractionActive;

    public Vector2 CurrentCursorPositionMeters => cursorPositionMeters;
    public Vector2 CurrentCursorPositionLocal { get; private set; }
    public Vector3 LastControlDeltaWorld { get; private set; }
    public Vector2 LastControlDeltaCanvasMeters { get; private set; }
    public Vector2 LastCursorDeltaMeters { get; private set; }
    public float CurrentAppliedCdGain { get; private set; }
    public string LastControlPositionStatus { get; private set; } = "No Task2D cursor sample has been requested.";

    private struct RollbackSample
    {
        public float TimeSeconds;
        public float Force;
        public Vector2 CursorPositionMeters;
    }

    private void Awake()
    {
        AutoAssignMissingReferences();
    }

    private void OnEnable()
    {
        AutoAssignMissingReferences();
        ResetControlReference();
        ResetCursorPosition();
    }

    private void Reset()
    {
        AutoAssignMissingReferences();
    }

    private void LateUpdate()
    {
        if (!TryValidateReferences())
        {
            ResetControlReference();
            return;
        }

        if (requirePinch && !forceData.IsPinching)
        {
            TryApplyReleaseRollback();
            ResetControlReference();
            LastControlDeltaWorld = Vector3.zero;
            LastControlDeltaCanvasMeters = Vector2.zero;
            LastCursorDeltaMeters = Vector2.zero;
            LastControlPositionStatus = "Waiting for pinch.";
            ApplyCursorPosition();
            return;
        }

        if (!TryGetCurrentControlPosition(out Vector3 currentControlPosition))
        {
            ResetControlReference();
            LastControlDeltaWorld = Vector3.zero;
            LastControlDeltaCanvasMeters = Vector2.zero;
            LastCursorDeltaMeters = Vector2.zero;
            ApplyCursorPosition();
            return;
        }

        if (!hasPreviousControlPosition)
        {
            previousControlPosition = currentControlPosition;
            hasPreviousControlPosition = true;
            LastControlDeltaWorld = Vector3.zero;
            LastControlDeltaCanvasMeters = Vector2.zero;
            LastCursorDeltaMeters = Vector2.zero;
            ApplyCursorPosition();
            return;
        }

        Vector3 controlDeltaWorld = currentControlPosition - previousControlPosition;
        previousControlPosition = currentControlPosition;

        if (!TryValidateVector(controlDeltaWorld, "control delta"))
        {
            LastControlDeltaWorld = Vector3.zero;
            LastControlDeltaCanvasMeters = Vector2.zero;
            LastCursorDeltaMeters = Vector2.zero;
            ApplyCursorPosition();
            return;
        }

        float cdGain = forceData.CurrentCdGain;
        Vector2 controlDeltaCanvasMeters = ProjectWorldDeltaToCanvasMeters(controlDeltaWorld);
        Vector2 cursorDeltaMeters = controlDeltaCanvasMeters * cdGain;

        if (!TryValidateVector2(cursorDeltaMeters, "cursor delta"))
        {
            LastControlDeltaWorld = controlDeltaWorld;
            LastControlDeltaCanvasMeters = controlDeltaCanvasMeters;
            LastCursorDeltaMeters = Vector2.zero;
            ApplyCursorPosition();
            return;
        }

        cursorPositionMeters += cursorDeltaMeters;
        if (clampCursorToCanvas)
        {
            cursorPositionMeters = ClampToCanvas(cursorPositionMeters);
        }

        CurrentAppliedCdGain = cdGain;
        LastControlDeltaWorld = controlDeltaWorld;
        LastControlDeltaCanvasMeters = controlDeltaCanvasMeters;
        LastCursorDeltaMeters = cursorDeltaMeters;
        LastControlPositionStatus = $"Using XR hand {controlPositionSource} to drive Task2D cursor.";
        ApplyCursorPosition();
        RecordRollbackSample(cursorPositionMeters);
    }

    [ContextMenu("Reset Cursor Position")]
    public void ResetCursorPosition()
    {
        AutoAssignMissingReferences();

        if (startAtPathStart && shapePath != null && shapePath.TryGetStartPointMeters(out Vector2 startPointMeters))
        {
            cursorPositionMeters = startPointMeters;
        }
        else
        {
            cursorPositionMeters = Vector2.zero;
        }

        if (clampCursorToCanvas)
        {
            cursorPositionMeters = ClampToCanvas(cursorPositionMeters);
        }

        ApplyCursorPosition();
    }

    private Vector2 ProjectWorldDeltaToCanvasMeters(Vector3 worldDelta)
    {
        Vector3 canvasRight = canvasRect.right.normalized;
        Vector3 canvasUp = canvasRect.up.normalized;
        return new Vector2(Vector3.Dot(worldDelta, canvasRight), Vector3.Dot(worldDelta, canvasUp));
    }

    private Vector2 ClampToCanvas(Vector2 positionMeters)
    {
        if (shapePath == null || canvasRect == null || cursorBoundsRect == null)
        {
            float canvasSize = shapePath != null ? shapePath.CanvasSizeMeters : 1f;
            float halfSize = canvasSize * 0.5f * cursorBoundsScale;
            float padding = canvasSize * clampPaddingFraction;
            float limit = Mathf.Max(0f, halfSize - padding);
            return new Vector2(
                Mathf.Clamp(positionMeters.x, -limit, limit),
                Mathf.Clamp(positionMeters.y, -limit, limit));
        }

        Vector2 positionLocal = shapePath.MetersToCanvasLocal(positionMeters);
        Rect boundsRect = GetBoundsRectInCanvasLocal();
        Vector2 paddingLocal = new Vector2(
            boundsRect.width * clampPaddingFraction,
            boundsRect.height * clampPaddingFraction);

        Vector2 clampedLocal = new Vector2(
            Mathf.Clamp(positionLocal.x, boundsRect.xMin + paddingLocal.x, boundsRect.xMax - paddingLocal.x),
            Mathf.Clamp(positionLocal.y, boundsRect.yMin + paddingLocal.y, boundsRect.yMax - paddingLocal.y));

        Vector2 boundsCenter = boundsRect.center;
        clampedLocal = boundsCenter + (clampedLocal - boundsCenter) * cursorBoundsScale;
        return shapePath.CanvasLocalToMeters(clampedLocal);
    }

    private Rect GetBoundsRectInCanvasLocal()
    {
        cursorBoundsRect.GetWorldCorners(boundsWorldCorners);

        Vector2 min = canvasRect.InverseTransformPoint(boundsWorldCorners[0]);
        Vector2 max = min;
        for (int i = 1; i < boundsWorldCorners.Length; i++)
        {
            Vector2 localCorner = canvasRect.InverseTransformPoint(boundsWorldCorners[i]);
            min = Vector2.Min(min, localCorner);
            max = Vector2.Max(max, localCorner);
        }

        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }

    private void ApplyCursorPosition()
    {
        if (shapePath == null || cursorRect == null)
        {
            return;
        }

        CurrentCursorPositionLocal = shapePath.MetersToCanvasLocal(cursorPositionMeters);
        cursorRect.anchoredPosition = CurrentCursorPositionLocal;
    }

    private bool TryValidateReferences()
    {
        AutoAssignMissingReferences();

        if (forceData != null
            && pinchDistanceInput != null
            && shapePath != null
            && canvasRect != null
            && cursorRect != null
            && cursorBoundsRect != null)
        {
            return true;
        }

        if (!hasLoggedMissingReference)
        {
            Debug.LogWarning(
                "[Task2DCdGainCursorDriver] Missing reference. Assign forceData, pinchDistanceInput, shapePath, canvasRect, cursorRect, and cursorBoundsRect.");
            hasLoggedMissingReference = true;
        }

        return false;
    }

    private bool TryGetCurrentControlPosition(out Vector3 controlPosition)
    {
        controlPosition = Vector3.zero;

        if (pinchDistanceInput == null || !pinchDistanceInput.HasValidControlPosition)
        {
            LastControlPositionStatus = "Waiting for a valid XR hand control position.";
            return false;
        }

        switch (controlPositionSource)
        {
            case ControlPositionSource.PinchMidpoint:
                controlPosition = pinchDistanceInput.CurrentPinchMidpointPosition;
                break;

            case ControlPositionSource.IndexTip:
                controlPosition = pinchDistanceInput.CurrentIndexTipPosition;
                break;

            case ControlPositionSource.IndexDistal:
                controlPosition = pinchDistanceInput.CurrentIndexDistalPosition;
                break;

            default:
                Debug.LogWarning($"[Task2DCdGainCursorDriver] Unsupported control source: {controlPositionSource}.");
                LastControlPositionStatus = $"Unsupported source: {controlPositionSource}.";
                return false;
        }

        if (!TryValidateVector(controlPosition, "control position"))
        {
            LastControlPositionStatus = $"Invalid control position from {controlPositionSource}.";
            return false;
        }

        return true;
    }

    private void AutoAssignMissingReferences()
    {
        if (shapePath == null)
        {
            shapePath = GetComponent<Task2DShapePath>();
        }

        if (canvasRect == null)
        {
            canvasRect = GetComponent<RectTransform>();
        }

        if (cursorRect == null)
        {
            Transform cursorTransform = transform.Find("Task2D_Cursor");
            if (cursorTransform != null)
            {
                cursorRect = cursorTransform as RectTransform;
            }
        }

        if (cursorBoundsRect == null)
        {
            Transform panelTransform = transform.Find("Panel");
            if (panelTransform != null)
            {
                cursorBoundsRect = panelTransform as RectTransform;
            }
        }

        if (forceData == null)
        {
            forceData = FindFirstObjectByType<PinchDeformationForceData>();
        }

        if (pinchDistanceInput == null && forceData != null)
        {
            pinchDistanceInput = forceData.GetComponent<PinchDeformationPinchDistanceInput>();
        }

        if (pinchDistanceInput == null)
        {
            pinchDistanceInput = FindFirstObjectByType<PinchDeformationPinchDistanceInput>();
        }
    }

    private void ResetControlReference()
    {
        hasPreviousControlPosition = false;
    }

    private void RecordRollbackSample(Vector2 positionMeters)
    {
        if (!enableReleaseRollback)
        {
            return;
        }

        float force = forceData != null ? forceData.CurrentForce : 0f;
        if (float.IsNaN(force) || float.IsInfinity(force))
        {
            return;
        }

        rollbackSamples.Add(new RollbackSample
        {
            TimeSeconds = Time.time,
            Force = force,
            CursorPositionMeters = positionMeters
        });

        TrimRollbackSamples(Time.time);
        wasRollbackInteractionActive = true;
    }

    private void TrimRollbackSamples(float nowSeconds)
    {
        float oldestAllowedTime = nowSeconds - releaseRollbackWindowSeconds;
        int removeCount = 0;
        while (removeCount < rollbackSamples.Count
            && rollbackSamples[removeCount].TimeSeconds < oldestAllowedTime)
        {
            removeCount++;
        }

        if (removeCount > 0)
        {
            rollbackSamples.RemoveRange(0, removeCount);
        }
    }

    private void TryApplyReleaseRollback()
    {
        if (!enableReleaseRollback || !wasRollbackInteractionActive)
        {
            wasRollbackInteractionActive = false;
            rollbackSamples.Clear();
            return;
        }

        TrimRollbackSamples(Time.time);
        if (rollbackSamples.Count == 0)
        {
            wasRollbackInteractionActive = false;
            return;
        }

        int peakIndex = 0;
        float peakForce = rollbackSamples[0].Force;
        for (int i = 1; i < rollbackSamples.Count; i++)
        {
            if (rollbackSamples[i].Force > peakForce)
            {
                peakForce = rollbackSamples[i].Force;
                peakIndex = i;
            }
        }

        cursorPositionMeters = rollbackSamples[peakIndex].CursorPositionMeters;
        if (clampCursorToCanvas)
        {
            cursorPositionMeters = ClampToCanvas(cursorPositionMeters);
        }

        LastCursorDeltaMeters = Vector2.zero;
        ApplyCursorPosition();
        wasRollbackInteractionActive = false;
        rollbackSamples.Clear();
    }

    private static bool TryValidateVector(Vector3 value, string label)
    {
        if (float.IsNaN(value.x) || float.IsInfinity(value.x)
            || float.IsNaN(value.y) || float.IsInfinity(value.y)
            || float.IsNaN(value.z) || float.IsInfinity(value.z))
        {
            Debug.LogWarning($"[Task2DCdGainCursorDriver] Invalid {label}: {value}.");
            return false;
        }

        return true;
    }

    private static bool TryValidateVector2(Vector2 value, string label)
    {
        if (float.IsNaN(value.x) || float.IsInfinity(value.x)
            || float.IsNaN(value.y) || float.IsInfinity(value.y))
        {
            Debug.LogWarning($"[Task2DCdGainCursorDriver] Invalid {label}: {value}.");
            return false;
        }

        return true;
    }
}
