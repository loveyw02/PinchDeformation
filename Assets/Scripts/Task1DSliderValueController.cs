using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

public sealed class Task1DSliderValueController : MonoBehaviour
{
    [Header("References")]
    [SerializeField] private Slider targetPointSlider;
    [SerializeField] private Slider userPointSlider;
    [SerializeField] private TMP_Text targetValueText;
    [SerializeField] private TMP_Text userValueText;

    [Header("Target Randomization")]
    [SerializeField] private bool randomizeTargetOnEnable = true;
    [SerializeField, Range(0f, 1f)] private float randomTargetMin = 0.5f;
    [SerializeField, Range(0f, 1f)] private float randomTargetMax = 0.8f;
    [SerializeField] private bool useDeterministicSeed = true;
    [SerializeField] private int randomSeed = 20260515;

    [Header("Formatting")]
    [SerializeField, Min(0)] private int decimalPlaces = 3;
    [SerializeField] private string targetValuePrefix = "Target";
    [SerializeField] private string userValuePrefix = "User";

    private System.Random deterministicRandom;
    private bool hasInitializedRandom;

    public float TargetValue => targetPointSlider != null ? targetPointSlider.value : 0f;
    public float UserValue => userPointSlider != null ? userPointSlider.value : 0f;

    private void Awake()
    {
        AutoAssignMissingReferences();
        ConfigureSliderInteractivity();
        InitializeRandomIfNeeded();
    }

    private void OnEnable()
    {
        AutoAssignMissingReferences();
        ConfigureSliderInteractivity();
        InitializeRandomIfNeeded();

        if (randomizeTargetOnEnable)
        {
            RandomizeTargetValue();
        }

        UpdateValueTexts();
    }

    private void OnValidate()
    {
        if (randomTargetMax < randomTargetMin)
        {
            randomTargetMax = randomTargetMin;
        }

        decimalPlaces = Mathf.Max(0, decimalPlaces);
    }

    private void LateUpdate()
    {
        ConfigureSliderInteractivity();
        UpdateValueTexts();
    }

    [ContextMenu("Randomize Target Value")]
    public void RandomizeTargetValue()
    {
        AutoAssignMissingReferences();
        InitializeRandomIfNeeded();

        if (targetPointSlider == null)
        {
            Debug.LogWarning("[Task1DSliderValueController] Cannot randomize target because targetPointSlider is missing.");
            return;
        }

        float normalizedRandom = useDeterministicSeed
            ? (float)deterministicRandom.NextDouble()
            : UnityEngine.Random.value;
        float nextTargetValue = Mathf.Lerp(randomTargetMin, randomTargetMax, normalizedRandom);
        nextTargetValue = Mathf.Clamp(nextTargetValue, targetPointSlider.minValue, targetPointSlider.maxValue);
        targetPointSlider.SetValueWithoutNotify(nextTargetValue);
        UpdateValueTexts();
    }

    private void ConfigureSliderInteractivity()
    {
        if (targetPointSlider != null && targetPointSlider.interactable)
        {
            targetPointSlider.interactable = false;
        }

        if (userPointSlider != null && !userPointSlider.interactable)
        {
            userPointSlider.interactable = true;
        }
    }

    private void UpdateValueTexts()
    {
        if (targetValueText != null && targetPointSlider != null)
        {
            targetValueText.text = FormatValue(targetValuePrefix, targetPointSlider.value);
        }

        if (userValueText != null && userPointSlider != null)
        {
            userValueText.text = FormatValue(userValuePrefix, userPointSlider.value);
        }
    }

    private string FormatValue(string prefix, float value)
    {
        string format = $"F{decimalPlaces}";
        return $"{prefix}: {value.ToString(format, CultureInfo.InvariantCulture)}";
    }

    private void AutoAssignMissingReferences()
    {
        if (targetPointSlider == null)
        {
            Transform targetPoint = transform.Find("TargetPoint");
            if (targetPoint != null)
            {
                targetPointSlider = targetPoint.GetComponent<Slider>();
            }
        }

        if (userPointSlider == null)
        {
            Transform userPoint = transform.Find("UserPoint");
            if (userPoint != null)
            {
                userPointSlider = userPoint.GetComponent<Slider>();
            }
        }

        if (targetValueText == null)
        {
            Transform targetValue = transform.Find("TargetValue");
            if (targetValue != null)
            {
                targetValueText = targetValue.GetComponent<TMP_Text>();
            }
        }

        if (userValueText == null)
        {
            Transform userValue = transform.Find("UserValue");
            if (userValue != null)
            {
                userValueText = userValue.GetComponent<TMP_Text>();
            }
        }
    }

    private void InitializeRandomIfNeeded()
    {
        if (hasInitializedRandom)
        {
            return;
        }

        deterministicRandom = new System.Random(randomSeed);
        hasInitializedRandom = true;
    }
}
