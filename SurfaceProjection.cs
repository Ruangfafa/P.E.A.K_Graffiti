using System;
using System.Collections.Generic;
using UnityEngine;

namespace PeakGraffiti;

internal sealed partial class MeshSurface
{
    private const int Steps = 16, Row = Steps + 1;
    private readonly Collider[] overlaps = new Collider[96];
    private readonly Vector3[] samples = new Vector3[Row * Row];
    private readonly bool[] sampled = new bool[Row * Row];
    private readonly Vector3[] edge = new Vector3[6];
    private readonly List<Transform> targets = new();
    private readonly DecalProjection projection = new();
    private readonly List<DecalProjection.Face> visible = new();
    private readonly List<Vector3> vertices = new();
    private readonly List<Vector2> uv = new();
    private readonly List<int> indices = new();
    private Vector3 origin, right, up, normal;
    private float width, height, depth;

    private Vector3 World(Vector3 p) => origin + right * (width * p.x) + up * (height * p.y) + normal * p.z;

    private Vector3 Projected(Vector3 point)
    {
        var d = point - origin;
        return new Vector3(Vector3.Dot(d, right) / width, Vector3.Dot(d, up) / height, Vector3.Dot(d, normal));
    }

    internal bool Project(Spray spray, Camera camera, Transform primary, Collider physical,
        Vector3 hit, Vector3 horizontal, Vector3 vertical, Vector3 facing, float w, float h)
    {
        origin = hit;
        right = horizontal;
        up = vertical;
        normal = facing;
        width = w;
        height = h;
        depth = Mathf.Min(Mathf.Max(w, h) * .32f, .55f);
        projection.Begin(depth);
        targets.Clear();
        var extent = new Vector3(w * .5f, h * .5f, depth);
        float radiusSq = extent.sqrMagnitude;

        // Add the center surface first so it wins coplanar ties.
        if (physical) AddCollider(physical);
        else if (primary && primary.TryGetComponent<MeshRenderer>(out var main)) AddRenderer(camera, main);
        foreach (var r in nearby)
        {
            if (!r || r.transform == primary || r.bounds.SqrDistance(origin) > radiusSq) continue;
            AddRenderer(camera, r);
        }

        int count = Physics.OverlapBoxNonAlloc(origin, extent, overlaps, Quaternion.LookRotation(-normal, up),
            Physics.AllLayers, QueryTriggerInteraction.Collide);
        for (int i = 0; i < count; i++)
        {
            var c = overlaps[i];
            if (!c || c == physical || Excluded(c.transform) || targets.Contains(c.transform)) continue;
            if (c.isTrigger && (!(c is MeshCollider) || !c.TryGetComponent<MeshRenderer>(out _))) continue;
            // Simplified interaction colliders must not cover the detailed mesh of a prop.
            if (c.gameObject.layer != 20 && !(c is TerrainCollider) && !(c is MeshCollider) &&
                !c.TryGetComponent<MeshRenderer>(out _)) continue;
            AddCollider(c);
        }

        projection.Visible(visible);
        // Faces are emitted in input order, grouped by object. Each piece keeps its own transform.
        for (int i = 0; i < visible.Count;)
        {
            int owner = visible[i].Owner;
            var parent = targets[owner];
            var local = parent.worldToLocalMatrix;
            vertices.Clear();
            indices.Clear();
            uv.Clear();
            while (i < visible.Count && visible[i].Owner == owner)
            {
                var face = visible[i++];
                Append(face.A, local);
                Append(face.B, local);
                Append(face.C, local);
            }
            spray.SetPart(parent, vertices, uv, indices);
        }
        return visible.Count > 0;
    }

    private void Append(Vector3 point, Matrix4x4 local)
    {
        indices.Add(vertices.Count);
        uv.Add(new Vector2(.5f + point.x, .5f + point.y));
        vertices.Add(local.MultiplyPoint3x4(World(point) + normal * .006f));
    }

    private void AddRenderer(Camera camera, MeshRenderer renderer)
    {
        var geometry = GetGeometry(camera, renderer);
        if (geometry == null) return;
        int owner = targets.Count;
        targets.Add(renderer.transform);
        var world = renderer.transform.localToWorldMatrix;
        var tris = geometry.Indices;
        var points = geometry.Points;
        for (int i = 0; i + 2 < tris.Length; i += 3)
        {
            var a = Projected(world.MultiplyPoint3x4(points[tris[i]]));
            var b = Projected(world.MultiplyPoint3x4(points[tris[i+1]]));
            var c = Projected(world.MultiplyPoint3x4(points[tris[i+2]]));
            projection.Add(owner, a, b, c);
        }
    }

    private bool Sample(Collider collider, ref Vector3 p)
    {
        p.z = depth;
        if (!collider.Raycast(new Ray(World(p), -normal), out var sample, depth * 2) ||
            Vector3.Dot(normal, sample.normal) < .12f) return false;
        p.z = depth - sample.distance;
        return true;
    }

    private void AddCollider(Collider collider)
    {
        int owner = targets.Count;
        targets.Add(collider.transform);
        for (int y = 0; y <= Steps; y++)
        for (int x = 0; x <= Steps; x++)
        {
            int i = y * Row + x;
            samples[i] = new Vector3((float)x / Steps - .5f, (float)y / Steps - .5f);
            sampled[i] = Sample(collider, ref samples[i]);
        }
        for (int y = 0; y < Steps; y++)
        for (int x = 0; x < Steps; x++)
        {
            int i = y * Row + x;
            Triangle(collider, owner, i, i + Row, i + 1);
            Triangle(collider, owner, i + Row, i + Row + 1, i + 1);
        }
    }

    // Refine the actual edge instead of discarding a whole grid cell at a seam.
    private void Triangle(Collider collider, int owner, int a, int b, int c)
    {
        if (!sampled[a] && !sampled[b] && !sampled[c]) return;
        if (sampled[a] && sampled[b] && sampled[c])
        {
            projection.Add(owner, samples[a], samples[b], samples[c]);
            return;
        }
        int count = 0;
        Edge(a,b);
        Edge(b,c);
        Edge(c,a);
        for (int i = 2; i < count; i++) projection.Add(owner, edge[0], edge[i-1], edge[i]);

        void Edge(int from, int to)
        {
            if (sampled[from]) edge[count++] = samples[from];
            if (sampled[from] == sampled[to]) return;
            Vector3 inside = samples[sampled[from] ? from : to];
            Vector3 outside = samples[sampled[from] ? to : from];
            for (int i = 0; i < 6; i++)
            {
                var mid = (inside + outside) * .5f;
                if (Sample(collider, ref mid)) inside = mid;
                else outside = mid;
            }
            edge[count++] = inside;
        }
    }
}
