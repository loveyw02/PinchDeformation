using UnityEngine;
using UnityEngine.UI;

public sealed class PinchDeformationCdGainSliderDriver : MonoBehaviour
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
    [SerializeField] private Slider drivenSlider;
    [SerializeField] private RectTransform sliderAxisRect;
    [SerializeField] private PinchDeformationSliderHandleGrabInput handleGrabInput;

    [Header("Interaction")]
    [SerializeField] private ControlPositionSource controlPositionSource = ControlPositionSource.PinchMidpoint;
    [SerializeField] private bool requirePinch = true;
    [SerializeField] private bool requireHandleGrab = true;
    [SerializeField] private bool useUncalibratedBaselineGain = true;
    [SerializeField] private bool invertAxis;
    [SerializeField, Min(0.0001f)] private float minimumSliderWorldLength = 0.001f;

    [Header("Release Rollback Stabilization")]
    [SerializeField] private bool enableReleaseRollback = true;
    [SerializeField, Min(0f)] private float releaseRollbackWindowSeconds = 0.2f;

    private readonly Vector3[] worldCorners = new Vector3[4];
    private readonly System.Collections.Generic.List<RollbackSample> rollbackSamples =
        new System.Collections.Generic.List<RollbackSample>(64);

    private Vector3 previousControlPosition;
    private bool hasPreviousControlPosition;
    private bool hasLoggedMissingReference;
    private bool wasHandleGrabbed;
    private bool hasAuthoritativeSliderValue;
    private bool wasRollbackInteractionActive;
    private float authoritativeSliderValue;

    public float CurrentAppliedCdGain { get; private set; }
    public Vector3 LastControlDelta { get; private set; }
    public float LastProjectedControlDeltaMeters { get; private set; }
    public float LastSliderValueDelta { get; private set; }
    public float LastSliderValue { get; private set; }
    public Vector3 LastControlPosition { get; private set; }
    public bool IsHandleGrabbed => handleGrabInput != null && handleGrabInput.IsGrabbed;
    public string CurrentControlSourceName => controlPositionSource.ToString();
    public string LastControlPositionStatus { get; private set; } = "No slider control sample has been requested.";

    private struct RollbackSample
    {
        public float TimeSeconds;
        public float Force;
        public float SliderValue;
    }

    private void Awake()
    {
        AutoAssignMissingReferences();
    }

    private void OnEnable()
    {
        AutoAssignMissingReferences();
        ResetControlReference();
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

        LastSliderValue = drivenSlider.value;
        InitializeAuthoritativeSliderValueIfNeeded();

        bool isHandleGrabbed = !requireHandleGrab || IsHandleGrabbed;
        if (isHandleGrabbed && !wasHandleGrabbed)
        {
            authoritativeSliderValue = drivenSlider.value;
            ResetControlReference();
        }

        wasHandleGrabbed = isHandleGrabbed;

        if (requirePinch && !forceData.IsPinching)
        {
            TryApplyReleaseRollback();
            RestoreAuthoritativeSliderValueIfNeeded();
            ResetControlReference();
            LastControlDelta = Vector3.zero;
            LastProjectedControlDeltaMeters = 0f;
            LastSliderValueDelta = 0f;
            LastControlPositionStatus = "Waiting for pinch.";
            return;
        }

        if (!isHandleGrabbed)
        {
            RestoreAuthoritativeSliderValueIfNeeded();
            ResetControlReference();
            LastControlDelta = Vector3.zero;
            LastProjectedControlDeltaMeters = 0f;
            LastSliderValueDelta = 0f;
            LastControlPositionStatus = "Waiting for slider handle grab.";
            return;
        }

        if (!TryGetCurrentControlPosition(out Vector3 currentControlPosition))
        {
            RestoreAuthoritativeSliderValueIfNeeded();
            ResetControlReference();
            LastControlDelta = Vector3.zero;
            LastProjectedControlDeltaMeters = 0f;
            LastSliderValueDelta = 0f;
            return;
        }

        LastControlPosition = currentControlPosition;

        if (!hasPreviousControlPosition)
        {
            previousControlPosition = currentControlPosition;
            hasPreviousControlPosition = true;
            LastControlDelta = Vector3.zero;
            LastProjectedControlDeltaMeters = 0f;
            LastSliderValueDelta = 0f;
            return;
        }

        Vector3 controlDelta = currentControlPosition - previousControlPosition;
        previousControlPosition = currentControlPosition;

        if (!TryValidateVector(controlDelta, "control delta"))
        {
            LastControlDelta = Vector3.zero;
            LastProjectedControlDeltaMeters = 0f;
            LastSliderValueDelta = 0f;
            return;
        }

        if (!TryGetSliderAxis(out Vector3 sliderAxis, out float sliderWorldLength))
        {
            LastControlDelta = controlDelta;
            LastProjectedControlDeltaMeters = 0f;
            LastSliderValueDelta = 0f;
            return;
        }

        float cdGain = ResolveCdGain();
        float projectedControlDeltaMeters = Vector3.Dot(controlDelta, sliderAxis);
        float sliderValueDelta = projectedControlDeltaMeters / sliderWorldLength * cdGain;
        float nextValue = Mathf.Clamp(
            authoritativeSliderValue + sliderValueDelta,
            drivenSlider.minValue,
            drivenSlider.maxValue);

        if (float.IsNaN(nextValue) || float.IsInfinity(nextValue))
        {
            Debug.LogWarning($"[PinchDeformationCdGainSliderDriver] Invalid slider value: {nextValue}.");
            LastControlDelta = controlDelta;
            LastProjectedControlDeltaMeters = projectedControlDeltaMeters;
            LastSliderValueDelta = 0f;
            return;
        }

        float appliedSliderValueDelta = nextValue - authoritativeSliderValue;
        authoritativeSliderValue = nextValue;
        drivenSlider.value = nextValue;

        CurrentAppliedCdGain = cdGain;
        LastControlDelta = controlDelta;
        LastProjectedControlDeltaMeters = projectedControlDeltaMeters;
        LastSliderValueDelta = appliedSliderValueDelta;
        LastSliderValue = drivenSlider.value;
        RecordRollbackSample(authoritativeSliderValue);
    }

    private float ResolveCdGain()
    {
        if (forceData.IsCalibrated || useUncalibratedBaselineGain)
        {
            return forceData.CurrentCdGain;
        }

        return 1f;
    }

    private bool TryValidateReferences()
    {
        AutoAssignMissingReferences();

        bool hasHandleReference = !requireHandleGrab || handleGrabInput != null;
        if (forceData != null && pinchDistanceInput != null && drivenSlider != null && hasHandleReference)
        {
            return true;
        }

        if (!hasLoggedMissingReference)
        {
            Debug.LogWarning(
                "[PinchDeformationCdGainSliderDriver] Missing reference. " +
                "Assign forceData, pinchDistanceInput, drivenSlider, and handleGrabInput.");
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
                Debug.LogWarning(
                    $"[PinchDeformationCdGainSliderDriver] Unsupported control source: {controlPositionSource}.");
                LastControlPositionStatus = $"Unsupported source: {controlPositionSource}.";
                return false;
        }

        if (!TryValidateVector(controlPosition, "control position"))
        {
            LastControlPositionStatus = $"Invalid control position from {controlPositionSource}.";
            return false;
        }

        LastControlPositionStatus = $"Using XR hand {controlPositionSource} to drive slider value.";
        return true;
    }

    private bool TryGetSliderAxis(out Vector3 axis, out float worldLength)
    {
        RectTransform axisRect = ResolveSliderAxisRect();
        axis = Vector3.zero;
        worldLength = 0f;

        if (axisRect == null)
        {
            LastControlPositionStatus = "Slider axis RectTransform is unavailable.";
            return false;
        }

        axisRect.GetWorldCorners(worldCorners);

        bool isHorizontal = drivenSlider.direction == Slider.Direction.LeftToRight
            || drivenSlider.direction == Slider.Direction.RightToLeft;
        if (isHorizontal)
        {
            axis = axisRect.right;
            worldLength = Vector3.Distance(worldCorners[0], worldCorners[3]);
        }
        else
        {
            axis = axisRect.up;
            worldLength = Vector3.Distance(worldCorners[0], worldCorners[1]);
        }

        if (drivenSlider.direction == Slider.Direction.RightToLeft
            || drivenSlider.direction == Slider.Direction.TopToBottom)
        {
            axis = -axis;
        }

        if (invertAxis)
        {
            axis = -axis;
        }

        if (!TryValidateVector(axis, "slider axis") || worldLength < minimumSliderWorldLength)
        {
            LastControlPositionStatus =
                $"Invalid slider axis. worldLength={worldLength:G6}, minimum={minimumSliderWorldLength:G6}.";
            return false;
        }

        axis.Normalize();
        return true;
    }

    private RectTransform ResolveSliderAxisRect()
    {
        if (sliderAxisRect != null)
        {
            return sliderAxisRect;
        }

        if (drivenSlider != null
            && drivenSlider.handleRect != null
            && drivenSlider.handleRect.parent is RectTransform handleSlideArea)
        {
            return handleSlideArea;
        }

        return drivenSlider != null ? drivenSlider.GetComponent<RectTransform>() : null;
    }

    private void AutoAssignMissingReferences()
    {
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

        if (drivenSlider == null)
        {
            drivenSlider = FindFirstObjectByType<Slider>();
        }

        if (handleGrabInput == null && drivenSlider != null && drivenSlider.handleRect != null)
        {
            handleGrabInput = drivenSlider.handleRect.GetComponent<PinchDeformationSliderHandleGrabInput>();
        }
    }

    private void ResetControlReference()
    {
        hasPreviousControlPosition = false;
    }

    private void RecordRollbackSample(float sliderValue)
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
            SliderValue = sliderValue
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

        authoritativeSliderValue = Mathf.Clamp(
            rollbackSamples[peakIndex].SliderValue,
            drivenSlider.minValue,
            drivenSlider.maxValue);
        drivenSlider.SetValueWithoutNotify(authoritativeSliderValue);
        LastSliderValue = authoritativeSliderValue;
        LastSliderValueDelta = 0f;
        wasRollbackInteractionActive = false;
        rollbackSamples.Clear();
    }

    private void InitializeAuthoritativeSliderValueIfNeeded()
    {
        if (hasAuthoritativeSliderValue)
        {
            return;
        }

        authoritativeSliderValue = drivenSlider.value;
        hasAuthoritativeSliderValue = true;
    }

    private void RestoreAuthoritativeSliderValueIfNeeded()
    {
        if (!hasAuthoritativeSliderValue)
        {
            return;
        }

        if (!Mathf.Approximately(drivenSlider.value, authoritativeSliderValue))
        {
            drivenSlider.SetValueWithoutNotify(authoritativeSliderValue);
            LastSliderValue = authoritativeSliderValue;
        }
    }

    private static bool TryValidateVector(Vector3 value, string label)
    {
        if (float.IsNaN(value.x) || float.IsInfinity(value.x)
            || float.IsNaN(value.y) || float.IsInfinity(value.y)
            || float.IsNaN(value.z) || float.IsInfinity(value.z))
        {
            Debug.LogWarning($"[PinchDeformationCdGainSliderDriver] Invalid {label}: {value}.");
            return false;
        }

        return true;
    }
}
