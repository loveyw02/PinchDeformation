using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

public sealed class PinchDeformationPinchDistanceInput : MonoBehaviour
{
    public enum JointDataSource
    {
        None,
        XrHandSubsystem
    }

    [Header("Pinch Detection")]
    [SerializeField] private float openDistanceMeters = 0.08f;
    [SerializeField] private float closedDistanceMeters = 0.02f;
    [SerializeField, Range(0f, 1f)] private float pinchEnterThreshold01 = 0.8f;
    [SerializeField, Range(0f, 1f)] private float pinchExitThreshold01 = 0.65f;
    [SerializeField, Min(0f)] private float minimumPinchHoldSeconds = 0.7f;

    public float CurrentDistanceMeters { get; private set; }
    public float CurrentNormalizedPinch01 { get; private set; }
    public float CurrentPdValue { get; private set; }
    public float InitialD { get; private set; }
    public float CurrentPinchD { get; private set; }
    public float PinchHeldSeconds { get; private set; }
    public bool IsPinching { get; private set; }
    public bool IsPinchDeformationActive { get; private set; }
    public JointDataSource LastJointDataSource { get; private set; } = JointDataSource.None;
    public string LastJointDataSourceName => LastJointDataSource.ToString();
    public string LastJointResolutionStatus { get; private set; } = "No hand sample has been requested.";
    public bool HasValidControlPosition { get; private set; }
    public Vector3 CurrentThumbTipPosition { get; private set; }
    public Vector3 CurrentIndexTipPosition { get; private set; }
    public Vector3 CurrentIndexDistalPosition { get; private set; }
    public Vector3 CurrentPinchMidpointPosition { get; private set; }

    public float IndexDistalThumbDistalDeltaMeters { get; private set; }
    public float IndexIntermediateThumbDistalDeltaMeters { get; private set; }
    public float IndexProximalThumbProximalDeltaMeters { get; private set; }

    private static readonly List<XRHandSubsystem> XrHandSubsystems = new List<XRHandSubsystem>();

    private XRHandSubsystem xrHandSubsystem;
    private float initialIndexDistalThumbDistalDistance;
    private float initialIndexIntermediateThumbDistalDistance;
    private float initialIndexProximalThumbProximalDistance;
    private float pinchStartTime;
    private bool hasInitialD;

    public bool TryGetPinchForceSample(out float forceSample)
    {
        forceSample = 0f;

        if (!TryResolveRightHandJointPositions(
                out Vector3 thumbTipPosition,
                out Vector3 indexTipPosition,
                out Vector3 thumbProximalPosition,
                out Vector3 thumbDistalPosition,
                out Vector3 indexProximalPosition,
                out Vector3 indexIntermediatePosition,
                out Vector3 indexDistalPosition))
        {
            ResetLiveSampleValues();
            return false;
        }

        return TryGetPinchForceSampleFromJointPositions(
            thumbTipPosition,
            indexTipPosition,
            thumbProximalPosition,
            thumbDistalPosition,
            indexProximalPosition,
            indexIntermediatePosition,
            indexDistalPosition,
            out forceSample);
    }

    private bool TryResolveRightHandJointPositions(
        out Vector3 thumbTipPosition,
        out Vector3 indexTipPosition,
        out Vector3 thumbProximalPosition,
        out Vector3 thumbDistalPosition,
        out Vector3 indexProximalPosition,
        out Vector3 indexIntermediatePosition,
        out Vector3 indexDistalPosition)
    {
        thumbTipPosition = Vector3.zero;
        indexTipPosition = Vector3.zero;
        thumbProximalPosition = Vector3.zero;
        thumbDistalPosition = Vector3.zero;
        indexProximalPosition = Vector3.zero;
        indexIntermediatePosition = Vector3.zero;
        indexDistalPosition = Vector3.zero;
        LastJointDataSource = JointDataSource.None;

        xrHandSubsystem = ResolveRunningXrHandSubsystem();
        if (xrHandSubsystem == null)
        {
            LastJointResolutionStatus = BuildXrHandSubsystemDiagnostic("No running XRHandSubsystem found.");
            return false;
        }

        XRHand rightHand = xrHandSubsystem.rightHand;
        if (!rightHand.isTracked)
        {
            LastJointResolutionStatus = BuildXrHandSubsystemDiagnostic("Right XR hand is not tracked.");
            return false;
        }

        if (!TryGetRequiredJointPosition(rightHand, XRHandJointID.ThumbTip, out thumbTipPosition)
            || !TryGetRequiredJointPosition(rightHand, XRHandJointID.IndexTip, out indexTipPosition)
            || !TryGetRequiredJointPosition(rightHand, XRHandJointID.ThumbProximal, out thumbProximalPosition)
            || !TryGetRequiredJointPosition(rightHand, XRHandJointID.ThumbDistal, out thumbDistalPosition)
            || !TryGetRequiredJointPosition(rightHand, XRHandJointID.IndexProximal, out indexProximalPosition)
            || !TryGetRequiredJointPosition(rightHand, XRHandJointID.IndexIntermediate, out indexIntermediatePosition)
            || !TryGetRequiredJointPosition(rightHand, XRHandJointID.IndexDistal, out indexDistalPosition))
        {
            return false;
        }

        LastJointDataSource = JointDataSource.XrHandSubsystem;
        LastJointResolutionStatus = BuildXrHandSubsystemDiagnostic(
            "Using right-hand XR joint poses: ThumbTip, IndexTip, ThumbProximal, ThumbDistal, IndexProximal, IndexIntermediate, IndexDistal.");
        return true;
    }

    private bool TryGetPinchForceSampleFromJointPositions(
        Vector3 thumbTipPosition,
        Vector3 indexTipPosition,
        Vector3 thumbProximalPosition,
        Vector3 thumbDistalPosition,
        Vector3 indexProximalPosition,
        Vector3 indexIntermediatePosition,
        Vector3 indexDistalPosition,
        out float forceSample)
    {
        forceSample = 0f;

        float distanceMeters = Vector3.Distance(thumbTipPosition, indexTipPosition);
        if (!TryValidateDistance(distanceMeters, "ThumbTip-IndexTip"))
        {
            ResetControlPositionState();
            return false;
        }

        float distanceRange = openDistanceMeters - closedDistanceMeters;
        if (distanceRange <= Mathf.Epsilon)
        {
            Debug.LogWarning(
                "[PinchDeformationPinchDistanceInput] Open distance must be greater than closed distance.");
            ResetControlPositionState();
            return false;
        }

        CurrentDistanceMeters = distanceMeters;
        CurrentNormalizedPinch01 = Mathf.Clamp01((openDistanceMeters - distanceMeters) / distanceRange);

        bool wasPinching = IsPinching;
        UpdatePinchState(CurrentNormalizedPinch01);

        float indexDistalThumbDistalDistance = Vector3.Distance(
            indexDistalPosition,
            thumbDistalPosition);
        float indexIntermediateThumbDistalDistance = Vector3.Distance(
            indexIntermediatePosition,
            thumbDistalPosition);
        float indexProximalThumbProximalDistance = Vector3.Distance(
            indexProximalPosition,
            thumbProximalPosition);

        if (!TryValidateDistance(indexDistalThumbDistalDistance, "IndexDistal-ThumbDistal")
            || !TryValidateDistance(indexIntermediateThumbDistalDistance, "IndexIntermediate-ThumbDistal")
            || !TryValidateDistance(indexProximalThumbProximalDistance, "IndexProximal-ThumbProximal"))
        {
            ResetControlPositionState();
            return false;
        }

        CurrentPdValue =
            indexDistalThumbDistalDistance
            + indexIntermediateThumbDistalDistance
            + indexProximalThumbProximalDistance;

        if (!TryValidateDistance(CurrentPdValue, "pdValue"))
        {
            ResetControlPositionState();
            return false;
        }

        SetCurrentControlPositions(thumbTipPosition, indexTipPosition, indexDistalPosition);

        if (!IsPinching)
        {
            ResetPinchDeformationState();
            forceSample = 0f;
            return true;
        }

        if (!wasPinching || !hasInitialD)
        {
            SetInitialPinchDeformation(
                indexDistalThumbDistalDistance,
                indexIntermediateThumbDistalDistance,
                indexProximalThumbProximalDistance,
                CurrentPdValue);
        }

        PinchHeldSeconds = Time.time - pinchStartTime;
        IndexDistalThumbDistalDeltaMeters = Mathf.Abs(
            indexDistalThumbDistalDistance - initialIndexDistalThumbDistalDistance);
        IndexIntermediateThumbDistalDeltaMeters = Mathf.Abs(
            indexIntermediateThumbDistalDistance - initialIndexIntermediateThumbDistalDistance);
        IndexProximalThumbProximalDeltaMeters = Mathf.Abs(
            indexProximalThumbProximalDistance - initialIndexProximalThumbProximalDistance);

        IsPinchDeformationActive = PinchHeldSeconds >= minimumPinchHoldSeconds;
        CurrentPinchD = IsPinchDeformationActive
            ? Mathf.Abs(CurrentPdValue - InitialD)
            : 0f;

        forceSample = CurrentPinchD;
        return true;
    }

    private XRHandSubsystem ResolveRunningXrHandSubsystem()
    {
        if (xrHandSubsystem != null && xrHandSubsystem.running)
        {
            return xrHandSubsystem;
        }

        XrHandSubsystems.Clear();
        SubsystemManager.GetSubsystems(XrHandSubsystems);

        for (int i = 0; i < XrHandSubsystems.Count; i++)
        {
            XRHandSubsystem subsystem = XrHandSubsystems[i];
            if (subsystem != null && subsystem.running)
            {
                return subsystem;
            }
        }

        return null;
    }

    private bool TryGetRequiredJointPosition(XRHand hand, XRHandJointID jointId, out Vector3 position)
    {
        position = Vector3.zero;

        XRHandJoint joint = hand.GetJoint(jointId);
        if (joint.TryGetPose(out Pose pose))
        {
            position = pose.position;
            return true;
        }

        LastJointResolutionStatus = BuildXrHandSubsystemDiagnostic(
            $"Required right-hand joint pose is unavailable: {jointId}.");
        return false;
    }

    private string BuildXrHandSubsystemDiagnostic(string message)
    {
        XrHandSubsystems.Clear();
        SubsystemManager.GetSubsystems(XrHandSubsystems);

        int runningCount = 0;
        bool rightHandTracked = false;
        for (int i = 0; i < XrHandSubsystems.Count; i++)
        {
            XRHandSubsystem subsystem = XrHandSubsystems[i];
            if (subsystem == null || !subsystem.running)
            {
                continue;
            }

            runningCount++;
            rightHandTracked |= subsystem.rightHand.isTracked;
        }

        return $"{message} XRHandSubsystems={XrHandSubsystems.Count}, running={runningCount}, rightTracked={rightHandTracked}.";
    }

    private void UpdatePinchState(float normalizedPinch)
    {
        if (IsPinching)
        {
            if (normalizedPinch <= pinchExitThreshold01)
            {
                IsPinching = false;
            }

            return;
        }

        if (normalizedPinch >= pinchEnterThreshold01)
        {
            IsPinching = true;
        }
    }

    private void SetInitialPinchDeformation(
        float indexDistalThumbDistalDistance,
        float indexIntermediateThumbDistalDistance,
        float indexProximalThumbProximalDistance,
        float pdValue)
    {
        initialIndexDistalThumbDistalDistance = indexDistalThumbDistalDistance;
        initialIndexIntermediateThumbDistalDistance = indexIntermediateThumbDistalDistance;
        initialIndexProximalThumbProximalDistance = indexProximalThumbProximalDistance;
        InitialD = pdValue;
        CurrentPinchD = 0f;
        PinchHeldSeconds = 0f;
        IsPinchDeformationActive = false;
        IndexDistalThumbDistalDeltaMeters = 0f;
        IndexIntermediateThumbDistalDeltaMeters = 0f;
        IndexProximalThumbProximalDeltaMeters = 0f;
        pinchStartTime = Time.time;
        hasInitialD = true;
    }

    private void ResetPinchDeformationState()
    {
        InitialD = 0f;
        CurrentPinchD = 0f;
        PinchHeldSeconds = 0f;
        IsPinchDeformationActive = false;
        IndexDistalThumbDistalDeltaMeters = 0f;
        IndexIntermediateThumbDistalDeltaMeters = 0f;
        IndexProximalThumbProximalDeltaMeters = 0f;
        pinchStartTime = 0f;
        hasInitialD = false;
    }

    private void ResetLiveSampleValues()
    {
        CurrentDistanceMeters = 0f;
        CurrentNormalizedPinch01 = 0f;
        CurrentPdValue = 0f;
        IsPinching = false;
        ResetControlPositionState();
        ResetPinchDeformationState();
    }

    private void SetCurrentControlPositions(
        Vector3 thumbTipPosition,
        Vector3 indexTipPosition,
        Vector3 indexDistalPosition)
    {
        CurrentThumbTipPosition = thumbTipPosition;
        CurrentIndexTipPosition = indexTipPosition;
        CurrentIndexDistalPosition = indexDistalPosition;
        CurrentPinchMidpointPosition = (thumbTipPosition + indexTipPosition) * 0.5f;
        HasValidControlPosition = true;
    }

    private void ResetControlPositionState()
    {
        HasValidControlPosition = false;
        CurrentThumbTipPosition = Vector3.zero;
        CurrentIndexTipPosition = Vector3.zero;
        CurrentIndexDistalPosition = Vector3.zero;
        CurrentPinchMidpointPosition = Vector3.zero;
    }

    private static bool TryValidateDistance(float distanceMeters, string label)
    {
        if (!float.IsNaN(distanceMeters) && !float.IsInfinity(distanceMeters))
        {
            return true;
        }

        Debug.LogWarning(
            $"[PinchDeformationPinchDistanceInput] Invalid deformation distance for {label}: {distanceMeters}.");
        return false;
    }
}
