using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using UnityEngine;
using UnityEngine.Serialization;

public sealed class PinchDeformationForceData : MonoBehaviour
{
    private enum InputSource
    {
        PinchDistance,
        Esp32Udp,
        Manual
    }

    [Header("Input Source")]
    [SerializeField] private InputSource inputSource = InputSource.PinchDistance;
    [SerializeField] private PinchDeformationPinchDistanceInput pinchDistanceInput;

    [Header("ESP32 UDP Input")]
    [SerializeField] private int udpListenPort = 4210;
    [SerializeField] private int maxUdpPacketsPerFrame = 16;

    [Header("Manual Input Fallback")]
    [SerializeField] private float manualForce;

    [Header("Filtering")]
    [SerializeField, Range(0f, 1f)] private float smoothingAlpha = 0.25f;

    [Header("PinchD Calibration")]
    [SerializeField] private bool calibrateOnStart = false;
    [SerializeField] private bool calibrateAfterFirstPinch = false;
    [SerializeField] private float calibrationHoldSecondsPerLevel = 1f;
    [SerializeField] private int kMeansIterations = 32;
    [SerializeField] private int minimumSamplesPerCalibrationLevel = 10;
    [FormerlySerializedAs("minimumCalibrationForceRange")]
    [SerializeField] private float minimumCalibrationPinchDRange = 0.001f;

    [Header("PinchD-CD Gain Mapping")]
    [FormerlySerializedAs("baselineSpeedC")]
    [SerializeField, Min(0f)] private float uncalibratedCdGain = 1f;
    [SerializeField, Min(0f)] private float minimalPinchDCdGain = 4f;
    [SerializeField, Min(0f)] private float moderatePinchDCdGain = 1f;
    [SerializeField, Min(0f)] private float maximalPinchDCdGain = 0.25f;

    private readonly List<float> calibrationSamples = new List<float>(1024);
    private readonly float[] calibrationPhaseMeans =
    {
        float.NaN,
        float.NaN,
        float.NaN
    };

    private float[] forceAnchors = Array.Empty<float>();
    private float[] speedAnchors = Array.Empty<float>();
    private float[] speedTangents = Array.Empty<float>();

    private float rawForce;
    private float filteredForce;
    private float currentSpeed;
    private bool hasReceivedForce;
    private bool isCalibrating;
    private bool hasAutoStartedCalibrationAfterPinch;
    private float calibrationPhaseStartTime;
    private int calibrationPhaseStartSampleIndex;
    private bool hasCalibrationPhaseActiveSamples;
    private CalibrationPhase calibrationPhase = CalibrationPhase.None;
    private UdpClient udpClient;

    public event Action CalibrationCompleted;
    public event Action<string> CalibrationFailed;

    public enum CalibrationPhase
    {
        None,
        Minimal,
        Moderate,
        Maximal
    }

    public float CurrentRawForce => rawForce;
    public float CurrentForce => filteredForce;
    public float CurrentSpeed => currentSpeed;
    public float CurrentCdGain => currentSpeed;
    public float UncalibratedCdGain => uncalibratedCdGain;
    public float MinimalPinchDCdGain => minimalPinchDCdGain;
    public float ModeratePinchDCdGain => moderatePinchDCdGain;
    public float MaximalPinchDCdGain => maximalPinchDCdGain;
    public bool IsCalibrated { get; private set; }
    public bool IsCalibrating => isCalibrating;
    public bool HasAutoStartedCalibrationAfterPinch => hasAutoStartedCalibrationAfterPinch;
    public CalibrationPhase CurrentCalibrationPhase => calibrationPhase;
    public string CurrentCalibrationState
    {
        get
        {
            if (IsCalibrated)
            {
                return "Calibrated";
            }

            if (isCalibrating)
            {
                return $"Calibrating:{calibrationPhase}";
            }

            if (calibrateAfterFirstPinch && !hasAutoStartedCalibrationAfterPinch)
            {
                return "WaitingForFirstPinch";
            }

            return "NotCalibrated";
        }
    }
    public float CurrentPinchDistanceMeters =>
        pinchDistanceInput != null ? pinchDistanceInput.CurrentDistanceMeters : 0f;
    public float CurrentNormalizedPinch01 =>
        pinchDistanceInput != null ? pinchDistanceInput.CurrentNormalizedPinch01 : 0f;
    public float CurrentPinchD =>
        pinchDistanceInput != null ? pinchDistanceInput.CurrentPinchD : 0f;
    public float CurrentPdValue =>
        pinchDistanceInput != null ? pinchDistanceInput.CurrentPdValue : 0f;
    public float InitialD =>
        pinchDistanceInput != null ? pinchDistanceInput.InitialD : 0f;
    public float PinchHeldSeconds =>
        pinchDistanceInput != null ? pinchDistanceInput.PinchHeldSeconds : 0f;
    public string PinchJointDataSource =>
        pinchDistanceInput != null ? pinchDistanceInput.LastJointDataSourceName : "None";
    public string PinchJointResolutionStatus =>
        pinchDistanceInput != null ? pinchDistanceInput.LastJointResolutionStatus : "Pinch distance input is not assigned.";
    public bool IsPinchDeformationActive =>
        pinchDistanceInput != null && pinchDistanceInput.IsPinchDeformationActive;
    public bool IsPinching =>
        pinchDistanceInput != null && pinchDistanceInput.IsPinching;
    public string CurrentCalibrationInstruction => calibrationPhase switch
    {
        CalibrationPhase.Minimal => "Pinch, then hold minimal post-pinch deformation.",
        CalibrationPhase.Moderate => "Keep pinching, then hold moderate post-pinch deformation.",
        CalibrationPhase.Maximal => "Keep pinching, then hold maximal post-pinch deformation.",
        _ => string.Empty
    };
    public float MinCalibratedPinchD => IsCalibrated ? forceAnchors[0] : 0f;
    public float MidCalibratedPinchD => IsCalibrated ? forceAnchors[1] : 0f;
    public float MaxCalibratedPinchD => IsCalibrated ? forceAnchors[2] : 0f;
    public float MinCalibratedForce => MinCalibratedPinchD;
    public float MidCalibratedForce => MidCalibratedPinchD;
    public float MaxCalibratedForce => MaxCalibratedPinchD;

    public bool TryGetCalibrationResult(CalibrationPhase phase, out float pinchD)
    {
        pinchD = 0f;

        if (IsCalibrated)
        {
            switch (phase)
            {
                case CalibrationPhase.Minimal:
                    pinchD = forceAnchors[0];
                    return true;
                case CalibrationPhase.Moderate:
                    pinchD = forceAnchors[1];
                    return true;
                case CalibrationPhase.Maximal:
                    pinchD = forceAnchors[2];
                    return true;
                case CalibrationPhase.None:
                    return false;
                default:
                    throw new ArgumentOutOfRangeException(nameof(phase), phase, null);
            }
        }

        int phaseIndex = GetCalibrationPhaseIndex(phase);
        if (phaseIndex < 0 || float.IsNaN(calibrationPhaseMeans[phaseIndex]))
        {
            return false;
        }

        pinchD = calibrationPhaseMeans[phaseIndex];
        return true;
    }

    private void Awake()
    {
        currentSpeed = uncalibratedCdGain;
    }

    private void Start()
    {
        if (inputSource == InputSource.Esp32Udp)
        {
            OpenUdpReceiver();
        }

        if (calibrateOnStart)
        {
            BeginCalibration();
        }
    }

    private void Update()
    {
        ReadConfiguredInput();
        TryAutoStartCalibrationAfterFirstPinch();

        if (isCalibrating)
        {
            if (ShouldRecordCalibrationSample())
            {
                MarkCalibrationPhaseActiveIfNeeded();
                calibrationSamples.Add(filteredForce);
            }

            if (hasCalibrationPhaseActiveSamples
                && Time.time - calibrationPhaseStartTime >= calibrationHoldSecondsPerLevel)
            {
                AdvanceCalibrationPhase();
            }
        }

        currentSpeed = IsCalibrated
            ? EvaluateSpeedFromForce(filteredForce)
            : uncalibratedCdGain;
    }

    private void OnDestroy()
    {
        CloseUdpReceiver();
    }

    public void BeginCalibration()
    {
        calibrationSamples.Clear();
        ResetCalibrationPhaseMeans();
        isCalibrating = true;
        IsCalibrated = false;
        SetCalibrationPhase(CalibrationPhase.Minimal);
        Debug.Log("[PinchDeformationForceData] PinchD calibration started. Pinch, then hold minimal deformation.");
    }

    public void SetCalibrateAfterFirstPinch(bool isEnabled)
    {
        calibrateAfterFirstPinch = isEnabled;
    }

    private void TryAutoStartCalibrationAfterFirstPinch()
    {
        if (!calibrateAfterFirstPinch
            || hasAutoStartedCalibrationAfterPinch
            || isCalibrating
            || IsCalibrated
            || inputSource != InputSource.PinchDistance
            || pinchDistanceInput == null
            || !pinchDistanceInput.IsPinching)
        {
            return;
        }

        hasAutoStartedCalibrationAfterPinch = true;
        BeginCalibration();
        Debug.Log("[PinchDeformationForceData] Auto-started PinchD calibration after first pinch.");
    }

    public void EndCalibration()
    {
        isCalibrating = false;
        calibrationPhase = CalibrationPhase.None;
        hasCalibrationPhaseActiveSamples = false;

        int requiredSampleCount = minimumSamplesPerCalibrationLevel * 3;
        if (calibrationSamples.Count < requiredSampleCount)
        {
            Debug.LogError(
                $"[PinchDeformationForceData] Calibration failed. Need at least {requiredSampleCount} samples, " +
                $"but collected {calibrationSamples.Count}.");
            CalibrationFailed?.Invoke("Not enough calibration samples.");
            return;
        }

        if (!TryComputeKMeansAnchors(calibrationSamples, out float[] anchors))
        {
            Debug.LogError("[PinchDeformationForceData] Calibration failed. Could not compute stable k=3 anchors.");
            CalibrationFailed?.Invoke("Could not compute stable k=3 anchors.");
            return;
        }

        if (anchors[2] - anchors[0] < minimumCalibrationPinchDRange)
        {
            Debug.LogError(
                $"[PinchDeformationForceData] Calibration failed. PinchD range is too small: {anchors[2] - anchors[0]:G6}.");
            CalibrationFailed?.Invoke("Calibration PinchD range is too small.");
            return;
        }

        if (anchors[1] <= anchors[0] || anchors[2] <= anchors[1])
        {
            Debug.LogError(
                "[PinchDeformationForceData] Calibration failed. k-means produced non-increasing anchors. " +
                $"Anchors = [{anchors[0]:G6}, {anchors[1]:G6}, {anchors[2]:G6}].");
            CalibrationFailed?.Invoke("K-means produced non-increasing anchors.");
            return;
        }

        if (!TryBuildCdGainAnchors(out float[] cdGainAnchors))
        {
            CalibrationFailed?.Invoke("Invalid CD gain anchors.");
            return;
        }

        forceAnchors = anchors;
        speedAnchors = cdGainAnchors;
        speedTangents = ComputeMonotoneTangents(forceAnchors, speedAnchors);
        calibrationPhaseMeans[0] = forceAnchors[0];
        calibrationPhaseMeans[1] = forceAnchors[1];
        calibrationPhaseMeans[2] = forceAnchors[2];
        IsCalibrated = true;
        CalibrationCompleted?.Invoke();

        Debug.Log(
            "[PinchDeformationForceData] Calibration completed. " +
            $"PinchD anchors = [{forceAnchors[0]:G6}, {forceAnchors[1]:G6}, {forceAnchors[2]:G6}], " +
            $"CD gain anchors = [{speedAnchors[0]:G6}, {speedAnchors[1]:G6}, {speedAnchors[2]:G6}].");
    }

    public float GetNormalizedForce01()
    {
        if (!IsCalibrated)
        {
            return Mathf.Clamp01(filteredForce);
        }

        float clampedForce = Mathf.Clamp(filteredForce, forceAnchors[0], forceAnchors[2]);
        return Mathf.InverseLerp(forceAnchors[0], forceAnchors[2], clampedForce);
    }

    private void ReadConfiguredInput()
    {
        switch (inputSource)
        {
            case InputSource.PinchDistance:
                if (pinchDistanceInput == null)
                {
                    return;
                }

                if (pinchDistanceInput.TryGetPinchForceSample(out float pinchD))
                {
                    ApplyForceSample(pinchD);
                }
                break;

            case InputSource.Esp32Udp:
                ReadUdpInput();
                break;

            case InputSource.Manual:
                ApplyForceSample(manualForce);
                break;

            default:
                throw new ArgumentOutOfRangeException();
        }
    }

    private bool ShouldRecordCalibrationSample()
    {
        return inputSource != InputSource.PinchDistance
            || (pinchDistanceInput != null && pinchDistanceInput.IsPinchDeformationActive);
    }

    private void AdvanceCalibrationPhase()
    {
        switch (calibrationPhase)
        {
            case CalibrationPhase.Minimal:
                if (!HasEnoughSamplesForCurrentPhase())
                {
                    FailCalibration("minimal");
                    return;
                }

                StoreCurrentPhaseMean(CalibrationPhase.Minimal);
                SetCalibrationPhase(CalibrationPhase.Moderate);
                Debug.Log("[PinchDeformationForceData] Calibration phase changed. Hold moderate PinchD.");
                break;

            case CalibrationPhase.Moderate:
                if (!HasEnoughSamplesForCurrentPhase())
                {
                    FailCalibration("moderate");
                    return;
                }

                StoreCurrentPhaseMean(CalibrationPhase.Moderate);
                SetCalibrationPhase(CalibrationPhase.Maximal);
                Debug.Log("[PinchDeformationForceData] Calibration phase changed. Hold maximal PinchD.");
                break;

            case CalibrationPhase.Maximal:
                if (!HasEnoughSamplesForCurrentPhase())
                {
                    FailCalibration("maximal");
                    return;
                }

                StoreCurrentPhaseMean(CalibrationPhase.Maximal);
                EndCalibration();
                break;

            default:
                FailCalibration("unknown");
                break;
        }
    }

    private void SetCalibrationPhase(CalibrationPhase nextPhase)
    {
        calibrationPhase = nextPhase;
        calibrationPhaseStartTime = Time.time;
        calibrationPhaseStartSampleIndex = calibrationSamples.Count;
        hasCalibrationPhaseActiveSamples = false;
    }

    private void MarkCalibrationPhaseActiveIfNeeded()
    {
        if (hasCalibrationPhaseActiveSamples)
        {
            return;
        }

        calibrationPhaseStartTime = Time.time;
        calibrationPhaseStartSampleIndex = calibrationSamples.Count;
        hasCalibrationPhaseActiveSamples = true;
        filteredForce = rawForce;
        hasReceivedForce = true;
    }

    private bool HasEnoughSamplesForCurrentPhase()
    {
        int currentPhaseSampleCount = calibrationSamples.Count - calibrationPhaseStartSampleIndex;
        return currentPhaseSampleCount >= minimumSamplesPerCalibrationLevel;
    }

    private void StoreCurrentPhaseMean(CalibrationPhase phase)
    {
        int phaseIndex = GetCalibrationPhaseIndex(phase);
        if (phaseIndex < 0)
        {
            return;
        }

        int sampleCount = calibrationSamples.Count - calibrationPhaseStartSampleIndex;
        if (sampleCount <= 0)
        {
            calibrationPhaseMeans[phaseIndex] = float.NaN;
            return;
        }

        double sum = 0.0;
        for (int i = calibrationPhaseStartSampleIndex; i < calibrationSamples.Count; i++)
        {
            sum += calibrationSamples[i];
        }

        calibrationPhaseMeans[phaseIndex] = (float)(sum / sampleCount);
    }

    private void ResetCalibrationPhaseMeans()
    {
        for (int i = 0; i < calibrationPhaseMeans.Length; i++)
        {
            calibrationPhaseMeans[i] = float.NaN;
        }
    }

    private static int GetCalibrationPhaseIndex(CalibrationPhase phase)
    {
        switch (phase)
        {
            case CalibrationPhase.Minimal:
                return 0;
            case CalibrationPhase.Moderate:
                return 1;
            case CalibrationPhase.Maximal:
                return 2;
            case CalibrationPhase.None:
                return -1;
            default:
                throw new ArgumentOutOfRangeException(nameof(phase), phase, null);
        }
    }

    private void FailCalibration(string phaseName)
    {
        isCalibrating = false;
        calibrationPhase = CalibrationPhase.None;
        IsCalibrated = false;
        hasCalibrationPhaseActiveSamples = false;
        CalibrationFailed?.Invoke($"Calibration failed during {phaseName} phase.");
        Debug.LogError(
            $"[PinchDeformationForceData] Calibration failed during {phaseName} phase. " +
            $"Collected {calibrationSamples.Count} samples; need at least " +
            $"{minimumSamplesPerCalibrationLevel} samples per phase.");
    }

    private void ApplyForceSample(float force)
    {
        if (float.IsNaN(force) || float.IsInfinity(force))
        {
            Debug.LogWarning($"[PinchDeformationForceData] Ignored invalid force sample: {force}.");
            return;
        }

        rawForce = force;

        if (!hasReceivedForce)
        {
            filteredForce = force;
            hasReceivedForce = true;
            return;
        }

        filteredForce = Mathf.Lerp(filteredForce, force, smoothingAlpha);
    }

    private float EvaluateSpeedFromForce(float force)
    {
        float x = Mathf.Clamp(force, forceAnchors[0], forceAnchors[2]);

        if (x <= forceAnchors[1])
        {
            return EvaluateHermiteSegment(x, 0);
        }

        return EvaluateHermiteSegment(x, 1);
    }

    private float EvaluateHermiteSegment(float x, int segmentIndex)
    {
        float x0 = forceAnchors[segmentIndex];
        float x1 = forceAnchors[segmentIndex + 1];
        float y0 = speedAnchors[segmentIndex];
        float y1 = speedAnchors[segmentIndex + 1];
        float m0 = speedTangents[segmentIndex];
        float m1 = speedTangents[segmentIndex + 1];

        float h = x1 - x0;
        if (h <= Mathf.Epsilon)
        {
            return y0;
        }

        float t = Mathf.Clamp01((x - x0) / h);
        float t2 = t * t;
        float t3 = t2 * t;

        float h00 = 2f * t3 - 3f * t2 + 1f;
        float h10 = t3 - 2f * t2 + t;
        float h01 = -2f * t3 + 3f * t2;
        float h11 = t3 - t2;

        float speed = h00 * y0 + h10 * h * m0 + h01 * y1 + h11 * h * m1;
        float minSpeed = Mathf.Min(speedAnchors[0], speedAnchors[2]);
        float maxSpeed = Mathf.Max(speedAnchors[0], speedAnchors[2]);
        return Mathf.Clamp(speed, minSpeed, maxSpeed);
    }

    private bool TryBuildCdGainAnchors(out float[] cdGainAnchors)
    {
        cdGainAnchors = Array.Empty<float>();

        if (!TryValidateCdGainAnchor(minimalPinchDCdGain, nameof(minimalPinchDCdGain))
            || !TryValidateCdGainAnchor(moderatePinchDCdGain, nameof(moderatePinchDCdGain))
            || !TryValidateCdGainAnchor(maximalPinchDCdGain, nameof(maximalPinchDCdGain)))
        {
            return false;
        }

        if (minimalPinchDCdGain < moderatePinchDCdGain
            || moderatePinchDCdGain < maximalPinchDCdGain)
        {
            Debug.LogError(
                "[PinchDeformationForceData] Invalid CD gain anchors. " +
                "ForcePinch-style inverse mapping requires " +
                "minimalPinchDCdGain >= moderatePinchDCdGain >= maximalPinchDCdGain. " +
                $"Current values = [{minimalPinchDCdGain:G6}, {moderatePinchDCdGain:G6}, {maximalPinchDCdGain:G6}].");
            return false;
        }

        cdGainAnchors = new[]
        {
            minimalPinchDCdGain,
            moderatePinchDCdGain,
            maximalPinchDCdGain
        };
        return true;
    }

    private static bool TryValidateCdGainAnchor(float value, string name)
    {
        if (!float.IsNaN(value) && !float.IsInfinity(value) && value >= 0f)
        {
            return true;
        }

        Debug.LogError($"[PinchDeformationForceData] Invalid CD gain anchor {name}: {value}.");
        return false;
    }

    private float[] ComputeMonotoneTangents(float[] x, float[] y)
    {
        float h0 = x[1] - x[0];
        float h1 = x[2] - x[1];
        float d0 = (y[1] - y[0]) / h0;
        float d1 = (y[2] - y[1]) / h1;

        float[] m =
        {
            d0,
            (h0 * d1 + h1 * d0) / (h0 + h1),
            d1
        };

        LimitMonotoneEndpoint(ref m[0], d0);
        LimitMonotoneInterior(ref m[1], d0, d1);
        LimitMonotoneEndpoint(ref m[2], d1);

        return m;
    }

    private static void LimitMonotoneEndpoint(ref float tangent, float secant)
    {
        if (Mathf.Approximately(secant, 0f) || Mathf.Sign(tangent) != Mathf.Sign(secant))
        {
            tangent = 0f;
            return;
        }

        float maxMagnitude = 3f * Mathf.Abs(secant);
        tangent = Mathf.Sign(secant) * Mathf.Min(Mathf.Abs(tangent), maxMagnitude);
    }

    private static void LimitMonotoneInterior(ref float tangent, float previousSecant, float nextSecant)
    {
        if (Mathf.Sign(previousSecant) != Mathf.Sign(nextSecant))
        {
            tangent = 0f;
            return;
        }

        float maxMagnitude = 3f * Mathf.Min(Mathf.Abs(previousSecant), Mathf.Abs(nextSecant));
        tangent = Mathf.Sign(previousSecant) * Mathf.Min(Mathf.Abs(tangent), maxMagnitude);
    }

    private bool TryComputeKMeansAnchors(IReadOnlyList<float> samples, out float[] anchors)
    {
        anchors = Array.Empty<float>();

        float min = float.PositiveInfinity;
        float max = float.NegativeInfinity;
        List<float> sorted = new List<float>(samples.Count);

        for (int i = 0; i < samples.Count; i++)
        {
            float value = samples[i];
            if (float.IsNaN(value) || float.IsInfinity(value))
            {
                continue;
            }

            min = Mathf.Min(min, value);
            max = Mathf.Max(max, value);
            sorted.Add(value);
        }

        int requiredSampleCount = minimumSamplesPerCalibrationLevel * 3;
        if (sorted.Count < requiredSampleCount)
        {
            return false;
        }

        sorted.Sort();

        float[] centers =
        {
            min,
            sorted[sorted.Count / 2],
            max
        };

        int[] counts = new int[3];
        float[] sums = new float[3];

        for (int iteration = 0; iteration < kMeansIterations; iteration++)
        {
            Array.Clear(counts, 0, counts.Length);
            Array.Clear(sums, 0, sums.Length);

            for (int i = 0; i < sorted.Count; i++)
            {
                int nearest = FindNearestCenter(sorted[i], centers);
                counts[nearest]++;
                sums[nearest] += sorted[i];
            }

            for (int cluster = 0; cluster < 3; cluster++)
            {
                if (counts[cluster] > 0)
                {
                    centers[cluster] = sums[cluster] / counts[cluster];
                }
            }
        }

        Array.Sort(centers);
        anchors = centers;
        return true;
    }

    private static int FindNearestCenter(float value, float[] centers)
    {
        int nearestIndex = 0;
        float nearestDistance = Mathf.Abs(value - centers[0]);

        for (int i = 1; i < centers.Length; i++)
        {
            float distance = Mathf.Abs(value - centers[i]);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearestIndex = i;
            }
        }

        return nearestIndex;
    }

    private void OpenUdpReceiver()
    {
        try
        {
            udpClient = new UdpClient(udpListenPort);
            udpClient.Client.Blocking = false;
            Debug.Log($"[PinchDeformationForceData] Listening for UDP packets on port {udpListenPort}.");
        }
        catch (Exception exception)
        {
            Debug.LogError($"[PinchDeformationForceData] Failed to open UDP port {udpListenPort}: {exception.Message}");
        }
    }

    private void CloseUdpReceiver()
    {
        if (udpClient == null)
        {
            return;
        }

        try
        {
            udpClient.Close();
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[PinchDeformationForceData] Error while closing UDP receiver: {exception.Message}");
        }
        finally
        {
            udpClient.Dispose();
            udpClient = null;
        }
    }

    private void ReadUdpInput()
    {
        if (udpClient == null)
        {
            return;
        }

        for (int i = 0; i < maxUdpPacketsPerFrame; i++)
        {
            try
            {
                if (udpClient.Available <= 0)
                {
                    return;
                }

                IPEndPoint remoteEndPoint = null;
                byte[] bytes = udpClient.Receive(ref remoteEndPoint);
                string line = Encoding.UTF8.GetString(bytes);
                if (TryParseForceLine(line, out float force))
                {
                    ApplyForceSample(force);
                }
            }
            catch (Exception exception)
            {
                Debug.LogWarning($"[PinchDeformationForceData] UDP read failed: {exception.Message}");
                return;
            }
        }
    }

    private static bool TryParseForceLine(string line, out float force)
    {
        force = 0f;

        if (string.IsNullOrWhiteSpace(line))
        {
            return false;
        }

        string[] tokens = line.Trim().Split(',', ';', ' ', '\t');

        for (int i = tokens.Length - 1; i >= 0; i--)
        {
            if (float.TryParse(
                    tokens[i],
                    NumberStyles.Float,
                    CultureInfo.InvariantCulture,
                    out force))
            {
                return true;
            }
        }

        Debug.LogWarning($"[PinchDeformationForceData] Could not parse force line: {line}");
        return false;
    }
}
