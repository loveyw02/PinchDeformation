using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

[ExecuteAlways]
public sealed class TaskSelection : MonoBehaviour
{
    public enum TaskKind
    {
        Task1DSlider,
        Task2DTracing
    }

    [Header("Selected Task")]
    [SerializeField] private TaskKind selectedTask = TaskKind.Task1DSlider;

    [Header("Task Roots")]
    [SerializeField] private GameObject task1DSliderRoot;
    [SerializeField] private GameObject task2DTracingRoot;

    [Header("Calibration Gate")]
    [SerializeField] private bool showCalibrationBeforeTask = true;
    [SerializeField] private PinchDeformationForceData forceData;
    [SerializeField] private GameObject calibrationRoot;
    [SerializeField] private GameObject startButtonRoot;
    [SerializeField] private Button startButton;
    [SerializeField] private GameObject minimalButtonRoot;
    [SerializeField] private GameObject moderateButtonRoot;
    [SerializeField] private GameObject maximalButtonRoot;
    [SerializeField] private TMP_Text minimalValueText;
    [SerializeField] private TMP_Text moderateValueText;
    [SerializeField] private TMP_Text maximalValueText;

    [Header("Behavior")]
    [SerializeField] private bool applySelectionOnEnable = true;
    [SerializeField] private bool autoFindTaskRoots = true;

    private bool isCalibrationGateActive;
    private bool hasCalibrationStartedFromButton;

    public TaskKind SelectedTask => selectedTask;
    public GameObject CurrentTaskRoot => selectedTask switch
    {
        TaskKind.Task1DSlider => task1DSliderRoot,
        TaskKind.Task2DTracing => task2DTracingRoot,
        _ => null
    };

    private void Awake()
    {
        AutoAssignMissingReferences();
    }

    private void OnEnable()
    {
        AutoAssignMissingReferences();

        if (Application.isPlaying && showCalibrationBeforeTask)
        {
            RegisterRuntimeCallbacks();
            ShowCalibrationGate();
            return;
        }

        if (!Application.isPlaying && applySelectionOnEnable)
        {
            ApplySelection();
        }
    }

    private void Start()
    {
        if (!Application.isPlaying || !showCalibrationBeforeTask)
        {
            return;
        }

        AutoAssignMissingReferences();
        RegisterRuntimeCallbacks();
        ShowCalibrationGate();
    }

    private void Update()
    {
        if (!Application.isPlaying || !showCalibrationBeforeTask || !isCalibrationGateActive)
        {
            return;
        }

        UpdateCalibrationUi();
    }

    private void OnDisable()
    {
        UnregisterRuntimeCallbacks();
    }

    private void OnValidate()
    {
        AutoAssignMissingReferences();

        if (!Application.isPlaying)
        {
            ApplySelection();
        }
    }

    public void SelectTask(TaskKind taskKind)
    {
        selectedTask = taskKind;
        ApplySelection();
    }

    [ContextMenu("Show Task 1D Slider")]
    public void ShowTask1DSlider()
    {
        SelectTask(TaskKind.Task1DSlider);
    }

    [ContextMenu("Show Task 2D Tracing")]
    public void ShowTask2DTracing()
    {
        SelectTask(TaskKind.Task2DTracing);
    }

    [ContextMenu("Apply Selection")]
    public void ApplySelection()
    {
        AutoAssignMissingReferences();

        if (Application.isPlaying && showCalibrationBeforeTask && isCalibrationGateActive)
        {
            SetTaskVisible(task1DSliderRoot, false);
            SetTaskVisible(task2DTracingRoot, false);
            return;
        }

        SetTaskVisible(task1DSliderRoot, selectedTask == TaskKind.Task1DSlider);
        SetTaskVisible(task2DTracingRoot, selectedTask == TaskKind.Task2DTracing);
    }

    public void StartCalibrationFromButton()
    {
        if (!Application.isPlaying)
        {
            return;
        }

        AutoAssignMissingReferences();

        if (forceData == null)
        {
            Debug.LogError("[TaskSelection] Cannot start calibration because forceData is not assigned.");
            return;
        }

        hasCalibrationStartedFromButton = true;
        SetTaskVisible(startButtonRoot, false);
        forceData.SetCalibrateAfterFirstPinch(false);
        forceData.BeginCalibration();
        UpdateCalibrationUi();
    }

    private void ShowCalibrationGate()
    {
        isCalibrationGateActive = true;
        hasCalibrationStartedFromButton = false;

        if (forceData != null)
        {
            forceData.SetCalibrateAfterFirstPinch(false);
        }

        SetTaskVisible(calibrationRoot, true);
        SetTaskVisible(task1DSliderRoot, false);
        SetTaskVisible(task2DTracingRoot, false);
        SetTaskVisible(startButtonRoot, true);
        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Minimal, false);
        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Moderate, false);
        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Maximal, false);
        SetCalibrationValue(minimalValueText, string.Empty);
        SetCalibrationValue(moderateValueText, string.Empty);
        SetCalibrationValue(maximalValueText, string.Empty);
    }

    private void CompleteCalibrationGate()
    {
        UpdateCalibrationUi();
        isCalibrationGateActive = false;
        SetTaskVisible(calibrationRoot, false);
        ApplySelection();
    }

    private void HandleCalibrationFailed(string reason)
    {
        Debug.LogWarning($"[TaskSelection] Calibration failed: {reason}");
        hasCalibrationStartedFromButton = false;
        SetTaskVisible(startButtonRoot, true);
        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Minimal, false);
        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Moderate, false);
        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Maximal, false);
    }

    private void UpdateCalibrationUi()
    {
        if (forceData == null)
        {
            return;
        }

        bool isStartedOrFinished = hasCalibrationStartedFromButton || forceData.IsCalibrating || forceData.IsCalibrated;
        SetTaskVisible(startButtonRoot, !isStartedOrFinished);

        PinchDeformationForceData.CalibrationPhase phase = forceData.CurrentCalibrationPhase;
        bool showMinimal = isStartedOrFinished
            && (phase == PinchDeformationForceData.CalibrationPhase.Minimal
                || phase == PinchDeformationForceData.CalibrationPhase.Moderate
                || phase == PinchDeformationForceData.CalibrationPhase.Maximal
                || forceData.TryGetCalibrationResult(PinchDeformationForceData.CalibrationPhase.Minimal, out _));
        bool showModerate = isStartedOrFinished
            && (phase == PinchDeformationForceData.CalibrationPhase.Moderate
                || phase == PinchDeformationForceData.CalibrationPhase.Maximal
                || forceData.TryGetCalibrationResult(PinchDeformationForceData.CalibrationPhase.Moderate, out _));
        bool showMaximal = isStartedOrFinished
            && (phase == PinchDeformationForceData.CalibrationPhase.Maximal
                || forceData.TryGetCalibrationResult(PinchDeformationForceData.CalibrationPhase.Maximal, out _));

        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Minimal, showMinimal);
        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Moderate, showModerate);
        SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase.Maximal, showMaximal);
        UpdateCalibrationValue(PinchDeformationForceData.CalibrationPhase.Minimal, minimalValueText);
        UpdateCalibrationValue(PinchDeformationForceData.CalibrationPhase.Moderate, moderateValueText);
        UpdateCalibrationValue(PinchDeformationForceData.CalibrationPhase.Maximal, maximalValueText);
    }

    private void UpdateCalibrationValue(PinchDeformationForceData.CalibrationPhase phase, TMP_Text valueText)
    {
        if (valueText == null || forceData == null)
        {
            return;
        }

        if (forceData.TryGetCalibrationResult(phase, out float calibratedPinchD))
        {
            SetCalibrationValue(valueText, calibratedPinchD.ToString("G6", CultureInfo.InvariantCulture));
            return;
        }

        SetCalibrationValue(
            valueText,
            forceData.CurrentCalibrationPhase == phase ? "Collecting..." : string.Empty);
    }

    private void SetCalibrationLevelVisible(PinchDeformationForceData.CalibrationPhase phase, bool isVisible)
    {
        switch (phase)
        {
            case PinchDeformationForceData.CalibrationPhase.Minimal:
                SetTaskVisible(minimalButtonRoot, isVisible);
                SetTaskVisible(minimalValueText != null ? minimalValueText.gameObject : null, isVisible);
                break;
            case PinchDeformationForceData.CalibrationPhase.Moderate:
                SetTaskVisible(moderateButtonRoot, isVisible);
                SetTaskVisible(moderateValueText != null ? moderateValueText.gameObject : null, isVisible);
                break;
            case PinchDeformationForceData.CalibrationPhase.Maximal:
                SetTaskVisible(maximalButtonRoot, isVisible);
                SetTaskVisible(maximalValueText != null ? maximalValueText.gameObject : null, isVisible);
                break;
            case PinchDeformationForceData.CalibrationPhase.None:
                break;
            default:
                throw new System.ArgumentOutOfRangeException(nameof(phase), phase, null);
        }
    }

    private static void SetCalibrationValue(TMP_Text text, string value)
    {
        if (text == null || text.text == value)
        {
            return;
        }

        text.text = value;
    }

    private void RegisterRuntimeCallbacks()
    {
        if (forceData != null)
        {
            forceData.CalibrationCompleted -= CompleteCalibrationGate;
            forceData.CalibrationCompleted += CompleteCalibrationGate;
            forceData.CalibrationFailed -= HandleCalibrationFailed;
            forceData.CalibrationFailed += HandleCalibrationFailed;
        }

        if (startButton == null && startButtonRoot != null)
        {
            startButton = startButtonRoot.GetComponent<Button>();
            if (startButton == null)
            {
                startButton = startButtonRoot.AddComponent<Button>();
                startButton.targetGraphic = startButtonRoot.GetComponent<Graphic>();
            }
        }

        if (startButton != null)
        {
            startButton.onClick.RemoveListener(StartCalibrationFromButton);
            startButton.onClick.AddListener(StartCalibrationFromButton);
        }
    }

    private void UnregisterRuntimeCallbacks()
    {
        if (forceData != null)
        {
            forceData.CalibrationCompleted -= CompleteCalibrationGate;
            forceData.CalibrationFailed -= HandleCalibrationFailed;
        }

        if (startButton != null)
        {
            startButton.onClick.RemoveListener(StartCalibrationFromButton);
        }
    }

    private void AutoAssignMissingReferences()
    {
        if (!autoFindTaskRoots)
        {
            return;
        }

        if (task1DSliderRoot == null)
        {
            task1DSliderRoot = GameObject.Find("Task1D");
        }

        if (task2DTracingRoot == null)
        {
            task2DTracingRoot = GameObject.Find("Task2D");
        }

        if (forceData == null)
        {
            forceData = FindFirstObjectByType<PinchDeformationForceData>();
        }

        if (calibrationRoot == null)
        {
            calibrationRoot = GameObject.Find("Calibration");
        }

        if (startButtonRoot == null)
        {
            startButtonRoot = FindNamedChild(calibrationRoot, "StartButton");
        }

        if (startButton == null && startButtonRoot != null)
        {
            startButton = startButtonRoot.GetComponent<Button>();
        }

        if (minimalButtonRoot == null)
        {
            minimalButtonRoot = FindNamedChild(calibrationRoot, "MinimalButton");
        }

        if (moderateButtonRoot == null)
        {
            moderateButtonRoot = FindNamedChild(calibrationRoot, "ModerateButton");
        }

        if (maximalButtonRoot == null)
        {
            maximalButtonRoot = FindNamedChild(calibrationRoot, "MaximalButton");
        }

        if (minimalValueText == null)
        {
            minimalValueText = FindNamedChildComponent<TMP_Text>(calibrationRoot, "MinimalValue");
        }

        if (moderateValueText == null)
        {
            moderateValueText = FindNamedChildComponent<TMP_Text>(calibrationRoot, "ModerateValue");
        }

        if (maximalValueText == null)
        {
            maximalValueText = FindNamedChildComponent<TMP_Text>(calibrationRoot, "MaximalValue");
        }
    }

    private static void SetTaskVisible(GameObject taskRoot, bool isVisible)
    {
        if (taskRoot == null || taskRoot.activeSelf == isVisible)
        {
            return;
        }

        taskRoot.SetActive(isVisible);
    }

    private static GameObject FindNamedChild(GameObject root, string childName)
    {
        if (root == null)
        {
            return GameObject.Find(childName);
        }

        Transform[] children = root.GetComponentsInChildren<Transform>(true);
        for (int i = 0; i < children.Length; i++)
        {
            if (children[i].name == childName)
            {
                return children[i].gameObject;
            }
        }

        return null;
    }

    private static T FindNamedChildComponent<T>(GameObject root, string childName)
        where T : Component
    {
        GameObject child = FindNamedChild(root, childName);
        return child != null ? child.GetComponent<T>() : null;
    }
}
