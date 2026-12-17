#nullable enable
using UnityEngine;

namespace PeakGraffiti.UI;

/// <summary>
/// 使用菜单的绘制通道，在原生体力条已消耗的屏幕区域绘制水印。
/// 不在原生嵌套的 Mask 中创建文字或附加 Canvas。
/// </summary>
internal static class StaminaWatermark
{
    private const float Angle = 25f;
    private const float FontSize = 6f;
    // 90% 透明，对应 10% 不透明度。
    private const float Opacity = 0.1f;

    private static readonly Vector3[] Corners = new Vector3[4];
    private static Texture2D? _tile;
    private static Font? _font;
    private static Font? _fallbackFont;
    private static int _fontSize;

    internal static bool IsEnabled { get; private set; }

    internal static void SetEnabled(bool enabled)
    {
        IsEnabled = enabled;
    }

    internal static void DisposeAll()
    {
        IsEnabled = false;
        if (_tile != null)
        {
            Object.Destroy(_tile);
            _tile = null;
        }

        _font = null;
        _fallbackFont = null;
        _fontSize = 0;
    }

    internal static void Draw()
    {
        if (!IsEnabled || Event.current.type != EventType.Repaint)
        {
            return;
        }

        GUIManager? manager = GUIManager.instance;
        Character? observed = Character.observedCharacter;

        if (manager == null || manager.bar == null || observed == null)
        {
            return;
        }

        StaminaBar bar = manager.bar;

        if (bar.backing == null || !bar.backing.isActiveAndEnabled ||
            !bar.backing.gameObject.activeInHierarchy || bar.staminaBar == null ||
            observed.data.currentStamina >= observed.GetMaxStamina() - 0.001f)
        {
            return;
        }

        Canvas? canvas = bar.backing.canvas;

        if (canvas == null || !canvas.isActiveAndEnabled)
        {
            return;
        }

        canvas = canvas.rootCanvas;
        Camera? camera = canvas.renderMode == RenderMode.ScreenSpaceOverlay
            ? null
            : canvas.worldCamera != null ? canvas.worldCamera : Camera.main;

        // Back 是真正的蓝色可用体力区域；Stamina 是控制绿色填充宽度的容器。
        Rect capacity = GetScreenRect(bar.backing.rectTransform, camera);
        Rect fill = GetScreenRect(bar.staminaBar, camera);

        if (capacity.width <= 0f || capacity.height <= 0f)
        {
            return;
        }

        float inheritedAlpha = bar.backing.canvasRenderer.GetInheritedAlpha();

        if (inheritedAlpha <= 0.001f)
        {
            return;
        }

        float scale = capacity.height / Mathf.Max(1f, bar.backing.rectTransform.rect.height);
        float inset = Mathf.Max(1f, scale * 2f);
        float fillEdge = bar.staminaBar.gameObject.activeInHierarchy
            ? fill.xMax
            : capacity.xMin;

        Rect reveal = Rect.MinMaxRect(
            Mathf.Max(capacity.xMin + inset, fillEdge),
            capacity.yMin + inset,
            capacity.xMax - inset,
            capacity.yMax - inset
        );

        if (reveal.width <= 0.5f || reveal.height <= 0f)
        {
            return;
        }

        if (!EnsureTile(Mathf.Max(5, Mathf.RoundToInt(FontSize * scale))))
        {
            return;
        }

        Texture2D tile = _tile!;
        float rowSpacing = tile.height + Mathf.Max(1f, scale);
        float columnSpacing = tile.width + Mathf.Max(2f, scale * 3f);
        int rowCount = Mathf.CeilToInt(capacity.height / rowSpacing) + 1;
        int columnCount = Mathf.CeilToInt(capacity.width / columnSpacing) + 1;
        float firstRow = capacity.yMin + inset;
        float firstColumn = capacity.xMin + inset;

        Matrix4x4 previousMatrix = GUI.matrix;
        Color previousColor = GUI.color;
        Color previousContentColor = GUI.contentColor;
        bool previousEnabled = GUI.enabled;

        GUI.matrix = Matrix4x4.identity;
        GUI.color = new Color(1f, 1f, 1f, Opacity * inheritedAlpha);
        GUI.contentColor = Color.white;
        GUI.enabled = true;

        try
        {
            // 倾斜只发生在单个名字的透明贴图中；整个图案和裁剪范围均不旋转。
            // 行列间距包含倾斜后的完整高度和宽度，避免相邻文字重叠。
            for (int row = 0; row < rowCount; row++)
            {
                float y = firstRow + row * rowSpacing;
                float offset = (row % 2) * columnSpacing * 0.5f;

                for (int column = -1; column < columnCount; column++)
                {
                    Rect destination = new(
                        firstColumn + offset + column * columnSpacing,
                        y,
                        tile.width,
                        tile.height
                    );
                    DrawClippedTile(tile, destination, reveal);
                }
            }
        }
        finally
        {
            GUI.matrix = previousMatrix;
            GUI.color = previousColor;
            GUI.contentColor = previousContentColor;
            GUI.enabled = previousEnabled;
        }
    }

    private static bool EnsureTile(int fontSize)
    {
        Font? font = GUI.skin.label.font != null ? GUI.skin.label.font : GUI.skin.font;

        if (font == null)
        {
            if (_fallbackFont == null)
            {
                _fallbackFont = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
            }

            font = _fallbackFont;
        }

        if (font == null)
        {
            return false;
        }

        if (_tile != null && _font == font && _fontSize == fontSize)
        {
            return true;
        }

        Texture2D? tile = StaminaWatermarkTexture.Create(font, "RF", fontSize, Angle);

        if (tile == null)
        {
            return false;
        }

        if (_tile != null)
        {
            Object.Destroy(_tile);
        }

        _tile = tile;
        _font = font;
        _fontSize = fontSize;
        return true;
    }

    private static void DrawClippedTile(Texture2D tile, Rect destination, Rect reveal)
    {
        Rect visible = Rect.MinMaxRect(
            Mathf.Max(destination.xMin, reveal.xMin),
            Mathf.Max(destination.yMin, reveal.yMin),
            Mathf.Min(destination.xMax, reveal.xMax),
            Mathf.Min(destination.yMax, reveal.yMax)
        );

        if (visible.width <= 0f || visible.height <= 0f)
        {
            return;
        }

        // 以当前体力填充边缘裁切贴图 UV，文字可以只露出任意一小部分。
        // GUI 的 Y 轴向下，贴图的 V 轴向上。
        Rect uv = new(
            (visible.xMin - destination.xMin) / destination.width,
            1f - (visible.yMax - destination.yMin) / destination.height,
            visible.width / destination.width,
            visible.height / destination.height
        );

        GUI.DrawTextureWithTexCoords(visible, tile, uv, true);
    }

    private static Rect GetScreenRect(RectTransform rect, Camera? camera)
    {
        rect.GetWorldCorners(Corners);
        Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 max = new(float.NegativeInfinity, float.NegativeInfinity);

        foreach (Vector3 corner in Corners)
        {
            Vector2 point = RectTransformUtility.WorldToScreenPoint(camera, corner);
            point.y = Screen.height - point.y;
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }

        return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
    }
}
