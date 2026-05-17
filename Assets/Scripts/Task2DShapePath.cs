using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

public sealed class Task2DShapePath : MonoBehaviour
{
    public enum ShapeType
    {
        Circle,
        Square,
        Triangle,
        Spiral,
        Star
    }

    private const string GeneratedSegmentPrefix = "GeneratedPathSegment_";

    [Header("References")]
    [SerializeField] private RectTransform canvasRect;
    [SerializeField] private RectTransform targetPathRoot;

    [Header("Canvas")]
    [SerializeField, Min(0.001f)] private float canvasSizeMeters = 1f;
    [SerializeField, Range(0f, 0.45f)] private float paddingFraction = 0.1f;

    [Header("Shape")]
    [SerializeField] private ShapeType shape = ShapeType.Circle;
    [SerializeField, Min(0.01f)] private float shapeScale = 1f;
    [SerializeField, Min(8)] private int circleSampleCount = 128;
    [SerializeField, Min(16)] private int spiralSampleCount = 180;
    [SerializeField, Min(0.1f)] private float spiralTurns = 2.5f;

    [Header("Rendering")]
    [SerializeField, Min(0.1f)] private float lineThicknessPixels = 4f;
    [SerializeField] private Color targetPathColor = new Color(0f, 0.94f, 1f, 1f);

    private readonly List<Vector2> pathPointsMeters = new List<Vector2>(256);
    private readonly List<Vector2> pathPointsLocal = new List<Vector2>(256);

    public IReadOnlyList<Vector2> PathPointsMeters => pathPointsMeters;
    public IReadOnlyList<Vector2> PathPointsLocal => pathPointsLocal;
    public ShapeType CurrentShape => shape;
    public float CanvasSizeMeters => canvasSizeMeters;
    public float PaddingFraction => paddingFraction;
    public float ShapeScale => shapeScale;

    private void Awake()
    {
        AutoAssignMissingReferences();
    }

    private void Start()
    {
        RegeneratePath();
    }

    private void OnValidate()
    {
        canvasSizeMeters = Mathf.Max(0.001f, canvasSizeMeters);
        shapeScale = Mathf.Max(0.01f, shapeScale);
        circleSampleCount = Mathf.Max(8, circleSampleCount);
        spiralSampleCount = Mathf.Max(16, spiralSampleCount);
        spiralTurns = Mathf.Max(0.1f, spiralTurns);
    }

    [ContextMenu("Regenerate Path")]
    public void RegeneratePath()
    {
        AutoAssignMissingReferences();

        if (canvasRect == null || targetPathRoot == null)
        {
            Debug.LogWarning("[Task2DShapePath] Cannot regenerate path because canvasRect or targetPathRoot is missing.");
            return;
        }

        pathPointsMeters.Clear();
        pathPointsLocal.Clear();
        BuildPathPointsMeters();

        for (int i = 0; i < pathPointsMeters.Count; i++)
        {
            pathPointsLocal.Add(MetersToCanvasLocal(pathPointsMeters[i]));
        }

        ClearGeneratedSegments();
        for (int i = 0; i < pathPointsLocal.Count - 1; i++)
        {
            CreateSegment(i, pathPointsLocal[i], pathPointsLocal[i + 1], targetPathColor, lineThicknessPixels);
        }
    }

    public Vector2 MetersToCanvasLocal(Vector2 pointMeters)
    {
        if (canvasRect == null)
        {
            return Vector2.zero;
        }

        Rect rect = canvasRect.rect;
        return new Vector2(
            pointMeters.x / canvasSizeMeters * rect.width,
            pointMeters.y / canvasSizeMeters * rect.height);
    }

    public Vector2 CanvasLocalToMeters(Vector2 pointLocal)
    {
        if (canvasRect == null)
        {
            return Vector2.zero;
        }

        Rect rect = canvasRect.rect;
        if (Mathf.Abs(rect.width) <= Mathf.Epsilon || Mathf.Abs(rect.height) <= Mathf.Epsilon)
        {
            return Vector2.zero;
        }

        return new Vector2(
            pointLocal.x / rect.width * canvasSizeMeters,
            pointLocal.y / rect.height * canvasSizeMeters);
    }

    public bool TryGetStartPointMeters(out Vector2 startPointMeters)
    {
        if (pathPointsMeters.Count == 0)
        {
            startPointMeters = Vector2.zero;
            return false;
        }

        startPointMeters = pathPointsMeters[0];
        return true;
    }

    public bool TryComputeNearestPathErrorMeters(Vector2 pointMeters, out float errorMeters)
    {
        errorMeters = 0f;
        if (pathPointsMeters.Count < 2)
        {
            return false;
        }

        float minSqrDistance = float.PositiveInfinity;
        for (int i = 0; i < pathPointsMeters.Count - 1; i++)
        {
            Vector2 nearestPoint = GetNearestPointOnSegment(pointMeters, pathPointsMeters[i], pathPointsMeters[i + 1]);
            float sqrDistance = (pointMeters - nearestPoint).sqrMagnitude;
            if (sqrDistance < minSqrDistance)
            {
                minSqrDistance = sqrDistance;
            }
        }

        errorMeters = Mathf.Sqrt(minSqrDistance);
        return !float.IsNaN(errorMeters) && !float.IsInfinity(errorMeters);
    }

    private void BuildPathPointsMeters()
    {
        float halfUsableSize = canvasSizeMeters * (0.5f - paddingFraction) * shapeScale;

        switch (shape)
        {
            case ShapeType.Circle:
                BuildCircle(halfUsableSize);
                break;

            case ShapeType.Square:
                BuildSquare(halfUsableSize);
                break;

            case ShapeType.Triangle:
                BuildTriangle(halfUsableSize);
                break;

            case ShapeType.Spiral:
                BuildSpiral(halfUsableSize);
                break;

            case ShapeType.Star:
                BuildStar(halfUsableSize);
                break;

            default:
                Debug.LogWarning($"[Task2DShapePath] Unsupported shape: {shape}.");
                BuildCircle(halfUsableSize);
                break;
        }
    }

    private void BuildCircle(float radiusMeters)
    {
        for (int i = 0; i <= circleSampleCount; i++)
        {
            float angle = i / (float)circleSampleCount * Mathf.PI * 2f;
            pathPointsMeters.Add(new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radiusMeters);
        }
    }

    private void BuildSquare(float halfExtentMeters)
    {
        pathPointsMeters.Add(new Vector2(-halfExtentMeters, -halfExtentMeters));
        pathPointsMeters.Add(new Vector2(halfExtentMeters, -halfExtentMeters));
        pathPointsMeters.Add(new Vector2(halfExtentMeters, halfExtentMeters));
        pathPointsMeters.Add(new Vector2(-halfExtentMeters, halfExtentMeters));
        pathPointsMeters.Add(new Vector2(-halfExtentMeters, -halfExtentMeters));
    }

    private void BuildTriangle(float radiusMeters)
    {
        pathPointsMeters.Add(new Vector2(0f, radiusMeters));
        pathPointsMeters.Add(new Vector2(-radiusMeters * 0.8660254f, -radiusMeters * 0.5f));
        pathPointsMeters.Add(new Vector2(radiusMeters * 0.8660254f, -radiusMeters * 0.5f));
        pathPointsMeters.Add(new Vector2(0f, radiusMeters));
    }

    private void BuildSpiral(float maxRadiusMeters)
    {
        float minRadiusMeters = maxRadiusMeters * 0.08f;
        float maxAngle = Mathf.PI * 2f * spiralTurns;
        for (int i = 0; i < spiralSampleCount; i++)
        {
            float t = i / (float)(spiralSampleCount - 1);
            float angle = t * maxAngle;
            float radius = Mathf.Lerp(minRadiusMeters, maxRadiusMeters, t);
            pathPointsMeters.Add(new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
        }
    }

    private void BuildStar(float outerRadiusMeters)
    {
        float innerRadiusMeters = outerRadiusMeters * 0.45f;
        int vertexCount = 10;
        for (int i = 0; i <= vertexCount; i++)
        {
            float radius = i % 2 == 0 ? outerRadiusMeters : innerRadiusMeters;
            float angle = Mathf.PI * 0.5f + i / (float)vertexCount * Mathf.PI * 2f;
            pathPointsMeters.Add(new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius);
        }
    }

    private void CreateSegment(int index, Vector2 startLocal, Vector2 endLocal, Color color, float thicknessPixels)
    {
        Vector2 segment = endLocal - startLocal;
        float length = segment.magnitude;
        if (length <= Mathf.Epsilon)
        {
            return;
        }

        GameObject segmentObject = new GameObject($"{GeneratedSegmentPrefix}{index:000}");
        segmentObject.transform.SetParent(targetPathRoot, false);

        RectTransform segmentRect = segmentObject.AddComponent<RectTransform>();
        segmentRect.anchorMin = new Vector2(0.5f, 0.5f);
        segmentRect.anchorMax = new Vector2(0.5f, 0.5f);
        segmentRect.pivot = new Vector2(0.5f, 0.5f);
        segmentRect.anchoredPosition = (startLocal + endLocal) * 0.5f;
        segmentRect.sizeDelta = new Vector2(length, thicknessPixels);
        segmentRect.localRotation = Quaternion.Euler(0f, 0f, Mathf.Atan2(segment.y, segment.x) * Mathf.Rad2Deg);

        Image image = segmentObject.AddComponent<Image>();
        image.color = color;
        image.raycastTarget = false;
    }

    private void ClearGeneratedSegments()
    {
        for (int i = targetPathRoot.childCount - 1; i >= 0; i--)
        {
            Transform child = targetPathRoot.GetChild(i);
            if (!child.name.StartsWith(GeneratedSegmentPrefix))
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
    }

    private void AutoAssignMissingReferences()
    {
        if (canvasRect == null)
        {
            canvasRect = GetComponent<RectTransform>();
        }

        if (targetPathRoot == null)
        {
            Transform targetPathTransform = transform.Find("TargetPath");
            if (targetPathTransform != null)
            {
                targetPathRoot = targetPathTransform as RectTransform;
            }
        }
    }

    private static Vector2 GetNearestPointOnSegment(Vector2 point, Vector2 start, Vector2 end)
    {
        Vector2 segment = end - start;
        float segmentLengthSquared = segment.sqrMagnitude;
        if (segmentLengthSquared <= Mathf.Epsilon)
        {
            return start;
        }

        float t = Vector2.Dot(point - start, segment) / segmentLengthSquared;
        t = Mathf.Clamp01(t);
        return start + segment * t;
    }
}
