using UnityEngine;

public sealed class PinchDeformationCdGainTransformDriver : MonoBehaviour
{
    private enum ControlPositionSource
    {
        PinchMidpoint,
        IndexTip,
        IndexDistal,
        SceneTransform
    }

    [Header("References")]
    [SerializeField] private PinchDeformationForceData forceData;
    [SerializeField] private PinchDeformationPinchDistanceInput pinchDistanceInput;
    [SerializeField] private Transform controlTransform;
    [SerializeField] private Transform drivenTransform;

    [Header("Interaction")]
    [SerializeField] private ControlPositionSource controlPositionSource = ControlPositionSource.PinchMidpoint;
    [SerializeField] private bool requirePinch = true;
    [SerializeField] private bool useUncalibratedBaselineGain = true;

    [Header("Release Rollback Stabilization")]
    [SerializeField] private bool enableReleaseRollback = true;
    [SerializeField, Min(0f)] private float releaseRollbackWindowSeconds = 0.2f;

    private readonly System.Collections.Generic.List<RollbackSample> rollbackSamples =
        new System.Collections.Generic.List<RollbackSample>(64);

    private Vector3 previousControlPosition;
    private bool hasPreviousControlPosition;
    private bool hasLoggedMissingReference;
    private bool wasRollbackInteractionActive;

    public float CurrentAppliedCdGain { get; private set; }
    public Vector3 LastControlDelta { get; private set; }
    public Vector3 LastDrivenDelta { get; private set; }
    public Vector3 LastControlPosition { get; private set; }
    public string CurrentControlSourceName => controlPositionSource.ToString();
    public string LastControlPositionStatus { get; private set; } = "No control sample has been requested.";

    private struct RollbackSample
    {
        public float TimeSeconds;
        public float Force;
        public Vector3 Position;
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

        if (requirePinch && !forceData.IsPinching)
        {
            TryApplyReleaseRollback();
            ResetControlReference();
            LastControlDelta = Vector3.zero;
            LastDrivenDelta = Vector3.zero;
            LastControlPositionStatus = "Waiting for pinch.";
            return;
        }

        if (!TryGetCurrentControlPosition(out Vector3 currentControlPosition))
        {
            ResetControlReference();
            LastControlDelta = Vector3.zero;
            LastDrivenDelta = Vector3.zero;
            return;
        }

        LastControlPosition = currentControlPosition;
        if (!hasPreviousControlPosition)
        {
            previousControlPosition = currentControlPosition;
            hasPreviousControlPosition = true;
            LastControlDelta = Vector3.zero;
            LastDrivenDelta = Vector3.zero;
            return;
        }

        Vector3 controlDelta = currentControlPosition - previousControlPosition;
        previousControlPosition = currentControlPosition;

        if (!TryValidateVector(controlDelta, "control delta"))
        {
            LastControlDelta = Vector3.zero;
            LastDrivenDelta = Vector3.zero;
            return;
        }

        float cdGain = ResolveCdGain();
        Vector3 drivenDelta = controlDelta * cdGain;

        if (!TryValidateVector(drivenDelta, "driven delta"))
        {
            LastControlDelta = controlDelta;
            LastDrivenDelta = Vector3.zero;
            return;
        }

        drivenTransform.position += drivenDelta;
        CurrentAppliedCdGain = cdGain;
        LastControlDelta = controlDelta;
        LastDrivenDelta = drivenDelta;
        RecordRollbackSample(drivenTransform.position);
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

        bool hasRequiredReferences = forceData != null && drivenTransform != null;
        if (controlPositionSource == ControlPositionSource.SceneTransform)
        {
            hasRequiredReferences &= controlTransform != null;
        }
        else
        {
            hasRequiredReferences &= pinchDistanceInput != null;
        }

        if (hasRequiredReferences)
        {
            return true;
        }

        if (!hasLoggedMissingReference)
        {
            Debug.LogWarning(
                "[PinchDeformationCdGainTransformDriver] Missing reference. " +
                "Assign forceData, pinchDistanceInput or controlTransform, and drivenTransform.");
            hasLoggedMissingReference = true;
        }

        return false;
    }

    private bool TryGetCurrentControlPosition(out Vector3 controlPosition)
    {
        controlPosition = Vector3.zero;

        switch (controlPositionSource)
        {
            case ControlPositionSource.PinchMidpoint:
                if (!TryGetPinchInputControlPosition(
                        pinchDistanceInput.CurrentPinchMidpointPosition,
                        out controlPosition))
                {
                    return false;
                }
                break;

            case ControlPositionSource.IndexTip:
                if (!TryGetPinchInputControlPosition(
                        pinchDistanceInput.CurrentIndexTipPosition,
                        out controlPosition))
                {
                    return false;
                }
                break;

            case ControlPositionSource.IndexDistal:
                if (!TryGetPinchInputControlPosition(
                        pinchDistanceInput.CurrentIndexDistalPosition,
                        out controlPosition))
                {
                    return false;
                }
                break;

            case ControlPositionSource.SceneTransform:
                controlPosition = controlTransform.position;
                LastControlPositionStatus = "Using scene Transform control position.";
                break;

            default:
                Debug.LogWarning(
                    $"[PinchDeformationCdGainTransformDriver] Unsupported control source: {controlPositionSource}.");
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

    private bool TryGetPinchInputControlPosition(Vector3 controlPosition, out Vector3 validControlPosition)
    {
        validControlPosition = Vector3.zero;

        if (pinchDistanceInput == null || !pinchDistanceInput.HasValidControlPosition)
        {
            LastControlPositionStatus = "Waiting for a valid XR hand control position.";
            return false;
        }

        validControlPosition = controlPosition;
        LastControlPositionStatus = $"Using XR hand {controlPositionSource} control position.";
        return true;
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
    }

    private void ResetControlReference()
    {
        hasPreviousControlPosition = false;
    }

    private void RecordRollbackSample(Vector3 position)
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
            Position = position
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

        drivenTransform.position = rollbackSamples[peakIndex].Position;
        LastDrivenDelta = Vector3.zero;
        wasRollbackInteractionActive = false;
        rollbackSamples.Clear();
    }

    private static bool TryValidateVector(Vector3 value, string label)
    {
        if (float.IsNaN(value.x) || float.IsInfinity(value.x)
            || float.IsNaN(value.y) || float.IsInfinity(value.y)
            || float.IsNaN(value.z) || float.IsInfinity(value.z))
        {
            Debug.LogWarning($"[PinchDeformationCdGainTransformDriver] Invalid {label}: {value}.");
            return false;
        }

        return true;
    }
}
