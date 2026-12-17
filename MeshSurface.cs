using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PeakGraffiti;

// Visible prop meshes often have no collider, or a simplified collider on a sibling.
internal sealed partial class MeshSurface
{
    private sealed class Geometry
    {
        internal readonly Vector3[] Points;
        internal readonly int[] Indices;

        internal Geometry(Mesh source)
        {
            if (source.isReadable)
            {
                Points = source.vertices;
                Indices = source.triangles;
                return;
            }

            // PEAK discards the CPU copy for many props. Only read buffers after a bounds hit.
            const VertexAttribute position = VertexAttribute.Position;
            if (source.GetVertexAttributeFormat(position) != VertexAttributeFormat.Float32 ||
                source.GetVertexAttributeDimension(position) != 3)
                throw new NotSupportedException("Unsupported position format");
            int stream = source.GetVertexAttributeStream(position);
            int stride = source.GetVertexBufferStride(stream);
            int offset = source.GetVertexAttributeOffset(position);
            using var vertices = source.GetVertexBuffer(stream);
            using var indices = source.GetIndexBuffer();
            var bytes = new byte[checked(stride * source.vertexCount)];
            vertices.GetData(bytes);
            Points = new Vector3[source.vertexCount];
            for (int i = 0; i < Points.Length; i++, offset += stride)
                Points[i] = new Vector3(BitConverter.ToSingle(bytes, offset),
                    BitConverter.ToSingle(bytes, offset + 4), BitConverter.ToSingle(bytes, offset + 8));

            int count = 0;
            for (int i = 0; i < source.subMeshCount; ++i)
            {
                var sub = source.GetSubMesh(i);
                count = Math.Max(count, sub.indexStart + sub.indexCount);
            }
            var raw = new int[count];
            if (source.indexFormat == IndexFormat.UInt16)
            {
                var small = new ushort[count];
                indices.GetData(small);
                for (int i = 0; i < small.Length; ++i) raw[i] = small[i];
            }
            else indices.GetData(raw);
            var triangles = new List<int>(count);
            for (int i = 0; i < source.subMeshCount; ++i)
            {
                var sub = source.GetSubMesh(i);
                if (sub.topology != MeshTopology.Triangles) continue;
                for (int j = 0; j < sub.indexCount; ++j)
                    triangles.Add(raw[sub.indexStart + j] + sub.baseVertex);
            }
            Indices = triangles.ToArray();
        }

        // Keep the transformed direction unnormalized so distances stay in world metres.
        internal bool Intersect(Matrix4x4 inverse, Ray ray, ref float nearest, out Vector3 normal)
        {
            Vector3 origin = inverse.MultiplyPoint3x4(ray.origin);
            Vector3 direction = inverse.MultiplyVector(ray.direction);
            if (!IntersectTriangles(Points, Indices, origin, direction, ref nearest, out normal)) return false;
            normal = inverse.transpose.MultiplyVector(normal).normalized;
            if (Vector3.Dot(normal, ray.direction) > 0) normal = -normal;
            return true;
        }
    }

    internal static bool IntersectTriangles(Vector3[] points, int[] indices, Vector3 origin,
        Vector3 direction, ref float nearest, out Vector3 normal)
    {
        normal = Vector3.zero;
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            Vector3 a = points[indices[i]];
            Vector3 e1 = points[indices[i + 1]] - a, e2 = points[indices[i + 2]] - a;
            Vector3 p = Vector3.Cross(direction, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-10f) continue;
            Vector3 delta = origin - a;
            float u = Vector3.Dot(delta, p) / det;
            if (u < 0 || u > 1) continue;
            Vector3 q = Vector3.Cross(delta, e1);
            float v = Vector3.Dot(direction, q) / det;
            if (v < 0 || u + v > 1) continue;
            float t = Vector3.Dot(e2, q) / det;
            if (t <= .01f || t >= nearest) continue;
            nearest = t;
            normal = Vector3.Cross(e1, e2);
        }
        return normal.sqrMagnitude > 0;
    }

    private readonly Dictionary<Mesh, Geometry> cache = new();
    private readonly List<MeshRenderer> nearby = new();
    private readonly Action<string> warn;
    private float refresh;
    private Vector3 center;
    internal MeshSurface(Action<string> warn) => this.warn = warn;

    // CameraQuad follows the near plane in LateUpdate, even outside the camera hierarchy.
    internal static bool Excluded(Transform target)
    {
        if (target.gameObject.layer is 1 or 5 or 10 or 11 or 22 or 31 ||
            target.GetComponentInParent<CameraQuad>() || target.GetComponentInParent<Camera>() ||
            target.GetComponentInParent<Character>() || target.GetComponentInParent<Bodypart>()) return true;
        var item = target.GetComponentInParent<Item>();
        return item && (item.holderCharacter || item.trueHolderCharacter);
    }

    internal void Reset()
    {
        nearby.Clear();
        targets.Clear();
        Array.Clear(overlaps, 0, overlaps.Length);
        refresh = 0;
        if (cache.Count > 96) cache.Clear();
    }

    internal void Refresh(Vector3 position)
    {
        if (Time.unscaledTime >= refresh || (center - position).sqrMagnitude > 9)
        {
            center = position;
            refresh = Time.unscaledTime + 2;
            nearby.Clear();
            foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            {
                if (r.gameObject.layer is 5 or 10 or 11 or 20 or 22 ||
                    r.bounds.SqrDistance(center) > 25 * 25 ||
                    r.shadowCastingMode == ShadowCastingMode.ShadowsOnly || r.name == "Graffiti") continue;
                nearby.Add(r);
            }
        }
    }

    internal bool Find(Camera camera, Ray ray, ref float distance, out Transform parent, out Vector3 normal)
    {
        Refresh(ray.origin);
        parent = null;
        normal = Vector3.zero;
        foreach (var r in nearby)
        {
            if (!r || !r.bounds.IntersectRay(ray, out float start) || start > distance) continue;
            var geometry = GetGeometry(camera, r);
            if (geometry == null || !geometry.Intersect(r.transform.worldToLocalMatrix, ray, ref distance, out var n)) continue;
            parent = r.transform;
            normal = n;
        }
        return parent;
    }

    private Geometry GetGeometry(Camera camera, MeshRenderer r)
    {
        if (!r.enabled || !r.gameObject.activeInHierarchy ||
            (camera && (!r.isVisible || (camera.cullingMask & (1 << r.gameObject.layer)) == 0)) ||
            !r.TryGetComponent<MeshFilter>(out var filter) || Excluded(r.transform)) return null;
        var mesh = filter.sharedMesh;
        if (!mesh || mesh.vertexCount > 100000 || mesh.vertexCount < 3) return null;
        if (!cache.TryGetValue(mesh, out var geometry))
        {
            try { geometry = new Geometry(mesh); }
            catch (Exception e) { warn($"Graffiti mesh {mesh.name}: {e.Message}"); }
            cache[mesh] = geometry;
        }
        return geometry;
    }
}
