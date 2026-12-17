#nullable enable
using System.Collections.Generic;
using UnityEngine;

namespace PeakGraffiti.UI;

/// <summary>
/// 缓存一个预先倾斜的透明名字贴图，让屏幕空间的裁切不受旋转矩阵影响。
/// 只在字体或字号改变时生成，不逐帧读取字体图集。
/// </summary>
internal static class StaminaWatermarkTexture
{
    internal static Texture2D? Create(Font font, string text, int fontSize, float angle)
    {
        int atlasFontSize = font.dynamic ? fontSize : 0;
        float glyphScale = font.dynamic ? 1f : fontSize / (float)Mathf.Max(1, font.fontSize);

        if (font.dynamic)
        {
            font.RequestCharactersInTexture(text, fontSize, FontStyle.Normal);
        }

        var glyphs = new List<Glyph>(text.Length);
        Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity);
        Vector2 max = new(float.NegativeInfinity, float.NegativeInfinity);
        float pen = 0f;

        foreach (char character in text)
        {
            if (!font.GetCharacterInfo(character, out CharacterInfo info, atlasFontSize, FontStyle.Normal))
            {
                return null;
            }

            Rect bounds = Rect.MinMaxRect(
                pen + info.minX * glyphScale,
                info.minY * glyphScale,
                pen + info.maxX * glyphScale,
                info.maxY * glyphScale
            );

            if (bounds.width > 0f && bounds.height > 0f)
            {
                glyphs.Add(new Glyph(bounds, info));
                min = Vector2.Min(min, bounds.min);
                max = Vector2.Max(max, bounds.max);
            }

            pen += info.advance * glyphScale;
        }

        if (glyphs.Count == 0 || font.material == null || font.material.mainTexture == null)
        {
            return null;
        }

        Texture atlas = font.material.mainTexture;
        Color32[] atlasPixels = ReadAtlas(atlas);
        Vector2 size = max - min;
        Vector2 center = (min + max) * 0.5f;
        float radians = angle * Mathf.Deg2Rad;
        float cosine = Mathf.Cos(radians);
        float sine = Mathf.Sin(radians);
        int width = Mathf.CeilToInt(size.x * cosine + size.y * sine) + 2;
        int height = Mathf.CeilToInt(size.x * sine + size.y * cosine) + 2;
        var pixels = new Color32[width * height];

        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                float offsetX = x + 0.5f - width * 0.5f;
                float offsetY = y + 0.5f - height * 0.5f;

                // 反向映射到未旋转的字形坐标；贴图 Y 轴向上。
                Vector2 point = center + new Vector2(
                    offsetX * cosine + offsetY * sine,
                    -offsetX * sine + offsetY * cosine
                );
                float alpha = 0f;

                foreach (Glyph glyph in glyphs)
                {
                    if (!glyph.Bounds.Contains(point))
                    {
                        continue;
                    }

                    float u = (point.x - glyph.Bounds.xMin) / glyph.Bounds.width;
                    float v = (point.y - glyph.Bounds.yMin) / glyph.Bounds.height;
                    Vector2 bottom = Vector2.Lerp(glyph.BottomLeft, glyph.BottomRight, u);
                    Vector2 top = Vector2.Lerp(glyph.TopLeft, glyph.TopRight, u);
                    Vector2 uv = Vector2.Lerp(bottom, top, v);
                    float glyphAlpha = SampleAlpha(atlasPixels, atlas.width, atlas.height, uv);
                    alpha += glyphAlpha * (1f - alpha);
                }

                pixels[y * width + x] = new Color32(
                    255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f)
                );
            }
        }

        var texture = new Texture2D(width, height, TextureFormat.RGBA32, false)
        {
            name = "PeakMenuStaminaWatermark",
            hideFlags = HideFlags.HideAndDontSave,
            filterMode = FilterMode.Bilinear,
            wrapMode = TextureWrapMode.Clamp
        };

        texture.SetPixels32(pixels);
        texture.Apply(false, true);
        return texture;
    }

    private static Color32[] ReadAtlas(Texture atlas)
    {
        RenderTexture? previous = RenderTexture.active;
        RenderTexture temporary = RenderTexture.GetTemporary(
            atlas.width, atlas.height, 0,
            RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear
        );
        Texture2D? readable = null;

        try
        {
            Graphics.Blit(atlas, temporary);
            RenderTexture.active = temporary;
            readable = new Texture2D(atlas.width, atlas.height, TextureFormat.RGBA32, false, true);
            readable.ReadPixels(new Rect(0f, 0f, atlas.width, atlas.height), 0, 0, false);
            return readable.GetPixels32();
        }
        finally
        {
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(temporary);

            if (readable != null)
            {
                Object.Destroy(readable);
            }
        }
    }

    private static float SampleAlpha(Color32[] pixels, int width, int height, Vector2 uv)
    {
        float x = Mathf.Clamp(uv.x * width - 0.5f, 0f, width - 1f);
        float y = Mathf.Clamp(uv.y * height - 0.5f, 0f, height - 1f);
        int x0 = Mathf.FloorToInt(x);
        int y0 = Mathf.FloorToInt(y);
        int x1 = Mathf.Min(x0 + 1, width - 1);
        int y1 = Mathf.Min(y0 + 1, height - 1);
        float bottom = Mathf.Lerp(pixels[y0 * width + x0].a, pixels[y0 * width + x1].a, x - x0);
        float top = Mathf.Lerp(pixels[y1 * width + x0].a, pixels[y1 * width + x1].a, x - x0);
        return Mathf.Lerp(bottom, top, y - y0) / 255f;
    }

    private readonly struct Glyph
    {
        internal readonly Rect Bounds;
        internal readonly Vector2 BottomLeft;
        internal readonly Vector2 BottomRight;
        internal readonly Vector2 TopLeft;
        internal readonly Vector2 TopRight;

        internal Glyph(Rect bounds, CharacterInfo info)
        {
            Bounds = bounds;
            BottomLeft = info.uvBottomLeft;
            BottomRight = info.uvBottomRight;
            TopLeft = info.uvTopLeft;
            TopRight = info.uvTopRight;
        }
    }
}
