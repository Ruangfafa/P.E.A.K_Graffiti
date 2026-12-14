using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PeakGraffiti;

internal sealed class Spray : IDisposable
{
    private readonly GameObject root;
    private readonly Mesh mesh;
    private readonly Material material;
    internal readonly Media Media;
    internal bool Alive => root;

    private Spray(Media media, Mesh surface, Transform parent, Shader shader)
    {
        Media = media;
        mesh = surface;
        material = new Material(shader) { mainTexture = media.Texture };
        root = new GameObject("Graffiti", typeof(MeshFilter), typeof(MeshRenderer));
        root.transform.SetParent(parent, false);
        root.GetComponent<MeshFilter>().sharedMesh = mesh;
        var renderer = root.GetComponent<MeshRenderer>();
        renderer.sharedMaterial = material;
        renderer.shadowCastingMode = ShadowCastingMode.Off;
        renderer.receiveShadows = false;
    }

    internal static Spray Place(Media media, float range, float size)
    {
        var camera = Camera.main;
        if (!camera) return null;
        var ray = camera.ViewportPointToRay(new Vector3(.5f, .5f));
        if (!Physics.Raycast(ray, out var hit, range, Physics.DefaultRaycastLayers,
                QueryTriggerInteraction.Ignore) || hit.collider.GetComponentInParent<Character>()) return null;

        // Sample the hit collider so the edges follow rock faces and stop at gaps.
        var normal = hit.normal;
        var up = Vector3.ProjectOnPlane(camera.transform.up, normal);
        if (up.sqrMagnitude < .01f) up = Vector3.ProjectOnPlane(Vector3.up, normal);
        up.Normalize();
        var right = Vector3.Cross(normal, up).normalized;
        float ratio = (float)media.Texture.width / media.Texture.height;
        float width = size * Mathf.Min(1, ratio), height = size * Mathf.Min(1, 1 / ratio);
        const int steps = 20, row = steps + 1;
        var vertices = new Vector3[row * row];
        var uv = new Vector2[vertices.Length];
        var valid = new bool[vertices.Length];
        var indices = new List<int>(steps * steps * 6);
        var parent = hit.collider.transform;
        float depth = size * .2f;
        for (int y = 0; y <= steps; y++)
        for (int x = 0; x <= steps; x++)
        {
            int i = y * row + x;
            uv[i] = new Vector2((float)x / steps, (float)y / steps);
            Vector3 origin = hit.point + normal * depth +
                right * ((uv[i].x - .5f) * width) + up * ((uv[i].y - .5f) * height);
            if (!hit.collider.Raycast(new Ray(origin, -normal), out var sample, 2 * depth) ||
                Vector3.Dot(sample.normal, normal) < .5f) continue;
            valid[i] = true;
            vertices[i] = parent.InverseTransformPoint(sample.point + sample.normal * .006f);
        }

        void Triangle(int a, int b, int c)
        {
            if (!valid[a] || !valid[b] || !valid[c]) return;
            indices.Add(a); indices.Add(c); indices.Add(b);
        }
        for (int y = 0; y < steps; y++)
        for (int x = 0; x < steps; x++)
        {
            int i = y * row + x;
            Triangle(i, i + 1, i + row);
            Triangle(i + row, i + 1, i + row + 1);
        }
        if (indices.Count == 0) return null;
        var shader = Shader.Find("Sprites/Default") ?? Shader.Find("Unlit/Transparent") ?? Shader.Find("UI/Default");
        if (!shader) throw new InvalidOperationException("No transparent shader available");
        var mesh = new Mesh { vertices = vertices, uv = uv, triangles = indices.ToArray() };
        mesh.RecalculateBounds();
        return new Spray(media, mesh, parent, shader);
    }

    public void Dispose()
    {
        if (root) Object.Destroy(root);
        Object.Destroy(mesh);
        Object.Destroy(material);
    }
}
