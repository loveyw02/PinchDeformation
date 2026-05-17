using System;
using System.Globalization;
using System.IO;
using System.Text;
using UnityEngine;
using UnityEngine.UI;

public sealed class Task2DTrialLogger : MonoBehaviour
{
    private const string GeneratedStrokeSegmentPrefix = "GeneratedStrokeSegment_";

    [Header("References")]
    [SerializeField] private PinchDeformationForceData forceData;
    [SerializeField] private PinchDeformationPinchDistanceInput pinchDistanceInput;
    [SerializeField] private Task2DShapePath shapePath;
    [SerializeField] private Task2DCdGainCursorDriver cursorDriver;
    [SerializeField] private RectTransform drawnStrokeRoot;

    [Header("Trial Metadata")]
    [SerializeField] private string participantId = "P00";
    [SerializeField] private string conditionId = "ForcePinch_PinchD";
    [SerializeField] private string trialId = "T2D_001";

    [Header("Recording")]
    [SerializeField] private bool autoStartOnFirstPinch = true;
    [SerializeField] private bool clearStrokeOnBeginRecording = true;
    [SerializeField, Min(1f)] private float sampleFrequencyHz = 100f;

    [Header("Stroke Rendering")]
    [SerializeField, Min(0.0001f)] private float minimumStrokeSegmentMeters = 0.002f;
    [SerializeField, Min(0.1f)] private float strokeThicknessPixels = 3f;
    [SerializeField] private Color strokeColor = new Color(1f, 0.82f, 0f, 1f);

    private StreamWriter writer;
    private float nextSampleTime;
    private Vector2 previousStrokePointMeters;
    private bool hasPreviousStrokePoint;
    private bool hasLoggedMissingReference;
    private int strokeSegmentIndex;
    private int sampleIndex;
    private string currentLogPath;

    public bool IsRecording => writer != null;
    public string CurrentLogPath => currentLogPath;
    public int SampleCount => sampleIndex;

    private void Awake()
    {
        AutoAssignMissingReferences();
    }

    private void Reset()
    {
        AutoAssignMissingReferences();
    }

    private void Update()
    {
        if (!TryValidateReferences())
        {
            return;
        }

        if (autoStartOnFirstPinch && !IsRecording && forceData.IsPinching)
        {
            BeginRecording();
        }

        if (!IsRecording)
        {
            return;
        }

        if (Time.time >= nextSampleTime)
        {
            WriteSample();
            nextSampleTime = Time.time + 1f / sampleFrequencyHz;
        }
    }

    private void LateUpdate()
    {
        if (!TryValidateReferences())
        {
            return;
        }

        UpdateStrokeRendering();
    }

    private void OnDisable()
    {
        EndRecording();
        hasPreviousStrokePoint = false;
    }

    private void OnDestroy()
    {
        EndRecording();
    }

    [ContextMenu("Begin Recording")]
    public void BeginRecording()
    {
        if (IsRecording)
        {
            return;
        }

        if (!TryValidateReferences())
        {
            return;
        }

        if (clearStrokeOnBeginRecording)
        {
            ClearGeneratedStroke();
        }

        DirectoryInfo logDirectory = Directory.CreateDirectory(
            Path.Combine(Application.persistentDataPath, "Task2DTracingLogs"));
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        string shapeName = shapePath.CurrentShape.ToString();
        string fileName =
            $"{SanitizeFileName(participantId)}_{SanitizeFileName(conditionId)}_{SanitizeFileName(trialId)}_{shapeName}_{timestamp}.csv";
        currentLogPath = Path.Combine(logDirectory.FullName, fileName);

        writer = new StreamWriter(currentLogPath, false, Encoding.UTF8);
        writer.WriteLine(
            "sample_index,time_seconds,participant_id,condition_id,trial_id,shape,is_pinching,is_pinch_deformation_active," +
            "cursor_x_m,cursor_y_m,hand_x_m,hand_y_m,hand_z_m,pinch_d,pd_value,cd_gain,nearest_path_error_m");
        sampleIndex = 0;
        nextSampleTime = Time.time;
        hasPreviousStrokePoint = false;

        Debug.Log($"[Task2DTrialLogger] Started Task2D recording: {currentLogPath}");
    }

    [ContextMenu("End Recording")]
    public void EndRecording()
    {
        if (writer == null)
        {
            return;
        }

        try
        {
            writer.Flush();
            writer.Dispose();
            Debug.Log($"[Task2DTrialLogger] Ended Task2D recording: {currentLogPath}");
        }
        catch (Exception exception)
        {
            Debug.LogWarning($"[Task2DTrialLogger] Failed to close Task2D recording cleanly: {exception.Message}");
        }
        finally
        {
            writer = null;
        }
    }

    [ContextMenu("Clear Stroke")]
    public void ClearGeneratedStroke()
    {
        AutoAssignMissingReferences();
        if (drawnStrokeRoot == null)
        {
            return;
        }

        for (int i = drawnStrokeRoot.childCount - 1; i >= 0; i--)
        {
            Transform child = drawnStrokeRoot.GetChild(i);
            if (!child.name.StartsWith(GeneratedStrokeSegmentPrefix))
            {
                continue;
            }

            if (Application.isPlaying)
            {
                Destroy(child.gameObject);
            }
            else
            {
                DestroyImmediate(child.gameObject);
            }
        }

        strokeSegmentIndex = 0;
        hasPreviousStrokePoint = false;
    }

    private void WriteSample()
    {
        Vector2 cursorMeters = cursorDriver.CurrentCursorPositionMeters;
        Vector3 handPosition = pinchDistanceInput.HasValidControlPosition
            ? pinchDistanceInput.CurrentPinchMidpointPosition
            : Vector3.zero;

        float errorMeters = float.NaN;
        shapePath.TryComputeNearestPathErrorMeters(cursorMeters, out errorMeters);

        writer.Write(sampleIndex.ToString(CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(Time.time.ToString("F6", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(EscapeCsv(participantId));
        writer.Write(',');
        writer.Write(EscapeCsv(conditionId));
        writer.Write(',');
        writer.Write(EscapeCsv(trialId));
        writer.Write(',');
        writer.Write(shapePath.CurrentShape);
        writer.Write(',');
        writer.Write(forceData.IsPinching ? "1" : "0");
        writer.Write(',');
        writer.Write(forceData.IsPinchDeformationActive ? "1" : "0");
        writer.Write(',');
        writer.Write(cursorMeters.x.ToString("G9", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(cursorMeters.y.ToString("G9", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(handPosition.x.ToString("G9", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(handPosition.y.ToString("G9", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(handPosition.z.ToString("G9", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(forceData.CurrentPinchD.ToString("G9", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(forceData.CurrentPdValue.ToString("G9", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(forceData.CurrentCdGain.ToString("G9", CultureInfo.InvariantCulture));
        writer.Write(',');
        writer.Write(errorMeters.ToString("G9", CultureInfo.InvariantCulture));
        writer.WriteLine();

        sampleIndex++;
    }

    private void UpdateStrokeRendering()
    {
        if (!forceData.IsPinching)
        {
            hasPreviousStrokePoint = false;
            return;
        }

        Vector2 currentPointMeters = cursorDriver.CurrentCursorPositionMeters;
        if (!hasPreviousStrokePoint)
        {
            previousStrokePointMeters = currentPointMeters;
            hasPreviousStrokePoint = true;
            return;
        }

        if ((currentPointMeters - previousStrokePointMeters).magnitude < minimumStrokeSegmentMeters)
        {
            return;
        }

        CreateStrokeSegment(previousStrokePointMeters, currentPointMeters);
        previousStrokePointMeters = currentPointMeters;
    }

    private void CreateStrokeSegment(Vector2 startMeters, Vector2 endMeters)
    {
        Vector2 startLocal = shapePath.MetersToCanvasLocal(startMeters);
        Vector2 endLocal = shapePath.MetersToCanvasLocal(endMeters);
        Vector2 segment = endLocal - startLocal;
        float length = segment.magnitude;
        if (length <= Mathf.Epsilon)
        {
            return;
        }

        GameObject segmentObject = new GameObject($"{GeneratedStrokeSegmentPrefix}{strokeSegmentIndex:00000}");
        strokeSegmentIndex++;
        segmentObject.transform.SetParent(drawnStrokeRoot, false);

        RectTransform segmentRect = segmentObject.AddComponent<RectTransform>();
        segmentRect.anchorMin = new Vector2(0.5f, 0.5f);
        segmentRect.anchorMax = new Vector2(0.5f, 0.5f);
        segmentRect.pivot = new Vector2(0.5f, 0.5f);
        segmentRect.anchoredPosition = (startLocal + endLocal) * 0.5f;
        segmentRect.sizeDelta = new Vector2(length, strokeThicknessPixels);
        segmentRect.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(segment.y, segment.x) * Mathf.Rad2Deg);

        Image image = segmentObject.AddComponent<Image>();
        image.color = strokeColor;
        image.raycastTarget = false;
    }

    private bool TryValidateReferences()
    {
        AutoAssignMissingReferences();

        if (forceData != null
            && pinchDistanceInput != null
            && shapePath != null
            && cursorDriver != null
            && drawnStrokeRoot != null)
        {
            return true;
        }

        if (!hasLoggedMissingReference)
        {
            Debug.LogWarning(
                "[Task2DTrialLogger] Missing reference. Assign forceData, pinchDistanceInput, shapePath, cursorDriver, and drawnStrokeRoot.");
            hasLoggedMissingReference = true;
        }

        return false;
    }

    private void AutoAssignMissingReferences()
    {
        if (shapePath == null)
        {
            shapePath = GetComponent<Task2DShapePath>();
        }

        if (cursorDriver == null)
        {
            cursorDriver = GetComponent<Task2DCdGainCursorDriver>();
        }

        if (drawnStrokeRoot == null)
        {
            Transform drawnStrokeTransform = transform.Find("DrawnStroke");
            if (drawnStrokeTransform != null)
            {
                drawnStrokeRoot = drawnStrokeTransform as RectTransform;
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

    private static string SanitizeFileName(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "NA";
        }

        char[] invalidChars = Path.GetInvalidFileNameChars();
        string sanitized = value;
        for (int i = 0; i < invalidChars.Length; i++)
        {
            sanitized = sanitized.Replace(invalidChars[i], '_');
        }

        return sanitized.Trim();
    }

    private static string EscapeCsv(string value)
    {
        if (value == null)
        {
            return string.Empty;
        }

        if (!value.Contains(",") && !value.Contains("\"") && !value.Contains("\n") && !value.Contains("\r"))
        {
            return value;
        }

        return $"\"{value.Replace("\"", "\"\"")}\"";
    }
}
