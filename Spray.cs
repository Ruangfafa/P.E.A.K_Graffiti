using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace PeakGraffiti;

// Once fading starts, neither another eviction nor a config change restarts it.
internal sealed class SprayLifetime
{
    private readonly double placed;
    private double fadeStart = double.PositiveInfinity;
    internal SprayLifetime(double now) => placed = now;

    internal float Opacity(double now, float lifetime, bool overflow)
    {
        if (double.IsPositiveInfinity(fadeStart))
        {
            if (now >= placed + lifetime) fadeStart = placed + lifetime;
            else if (overflow) fadeStart = now;
            else return 1;
        }
        return (float)Math.Max(0, 1 - (now - fadeStart) / 5);
    }

    internal bool Fading => !double.IsPositiveInfinity(fadeStart);
    internal void Fade(double now) => fadeStart = Math.Min(fadeStart, now);
}

internal sealed class Spray : IDisposable
{
    private sealed class Part
    {
        internal readonly GameObject Root;
        internal readonly Mesh Mesh = new Mesh();
        internal readonly MeshRenderer Renderer;
        internal Item Item;

        internal Part(Material material)
        {
            Mesh.MarkDynamic();
            Root = new GameObject("Graffiti", typeof(MeshFilter), typeof(MeshRenderer));
            Root.GetComponent<MeshFilter>().sharedMesh = Mesh;
            Renderer = Root.GetComponent<MeshRenderer>();
            Renderer.sharedMaterial = material;
            Renderer.sortingOrder = short.MaxValue;
            Renderer.shadowCastingMode = ShadowCastingMode.Off;
            Renderer.receiveShadows = false;
        }

        internal void DestroyPart()
        {
            if (Root) Object.Destroy(Root);
            Object.Destroy(Mesh);
        }
    }

    private readonly List<Part> parts = new();
    private int used;
    private readonly Material material;
    internal readonly Media Media;
    internal bool Alive => Lifetime == null || parts.Exists(p => p.Root);
    internal SprayLifetime Lifetime { get; private set; }
    internal Placement Placement;
    internal int Actor, Sequence, Timestamp;
    internal float Duration;
    internal bool Remote;
    private int order = int.MinValue;
    private static readonly RaycastHit[] hits = new RaycastHit[96];

    internal Spray(Media media)
    {
        Media = media;
        var shader = Shader.Find("Sprites/Default") ?? Shader.Find("UI/Default");
        if (!shader) throw new InvalidOperationException("No tintable transparent shader available");
        material = new Material(shader) { mainTexture = media.Texture, color = new Color(.46f, .76f, 1f, .57f) };
        material.renderQueue = 3000;
    }

    internal void SetPart(Transform parent, List<Vector3> vertices, List<Vector2> uv, List<int> indices)
    {
        if (used == parts.Count) parts.Add(new Part(material));
        var part = parts[used];
        if (!part.Root)
        {
            part.DestroyPart();
            parts[used] = part = new Part(material);
        }
        used++;
        if (part.Root.transform.parent != parent) part.Root.transform.SetParent(parent, false);
        var mesh = part.Mesh;
        mesh.Clear();
        if (vertices.Count > 65535) mesh.indexFormat = IndexFormat.UInt32;
        mesh.SetVertices(vertices);
        mesh.SetUVs(0, uv);
        mesh.SetTriangles(indices, 0);
        part.Root.SetActive(true);
    }

    internal void Confirm(double now)
    {
        Lifetime = new SprayLifetime(now);
        for (int i = used; i < parts.Count; i++) parts[i].DestroyPart();
        parts.RemoveRange(used, parts.Count - used);
        foreach (var part in parts) part.Item = part.Root.GetComponentInParent<Item>();
        material.color = Color.white;
    }

    internal void UpdateDisplay(float alpha, int rank)
    {
        foreach (var part in parts)
        {
            if (!part.Root) continue;
            if (rank != order) part.Renderer.sortingOrder = Math.Min(rank + 1, short.MaxValue - 1);
            if (part.Item) part.Renderer.enabled = !part.Item.holderCharacter && !part.Item.trueHolderCharacter;
        }
        order = rank;
        if (Remote && Media.Texture && material.mainTexture != Media.Texture) material.mainTexture = Media.Texture;
        if (Lifetime.Fading) material.color = new Color(1, 1, 1, alpha);
    }

    internal bool Restore(Placement pose, MeshSurface surfaces)
    {
        pose.Resolve(out var point, out var up, out var normal);
        surfaces.Refresh(point);
        return surfaces.Project(this, null, null, null, point, Vector3.Cross(normal, up).normalized,
            up, normal, pose.Width, pose.Height);
    }

    internal bool Aim(float range, float size, MeshSurface surfaces)
    {
        var camera = Camera.main;
        if (!camera) return Hide();
        var ray = Cursor.lockState == CursorLockMode.Locked
            ? camera.ViewportPointToRay(new Vector3(.5f, .5f))
            : camera.ScreenPointToRay(Input.mousePosition);
        float distance = range;
        RaycastHit hit = default;
        int count = Physics.RaycastNonAlloc(ray, hits, range, Physics.AllLayers, QueryTriggerInteraction.Collide);
        for (int i = 0; i < count; ++i)
        {
            if (hits[i].distance > distance) continue;
            var collider = hits[i].collider;
            if (MeshSurface.Excluded(collider.transform)) continue;
            // Invisible interaction zones must not block a visible prop behind them.
            if (collider.isTrigger && (!(collider is MeshCollider) ||
                !collider.TryGetComponent<MeshRenderer>(out var renderer) ||
                !renderer.enabled)) continue;
            hit = hits[i];
            distance = hit.distance;
        }
        // A box or capsule can stand slightly proud of the actual surface.
        float visualDistance = hit.collider && hit.collider.gameObject.layer != 20
            ? Mathf.Min(range, distance + .35f) : distance;
        bool visual = surfaces.Find(camera, ray, ref visualDistance, out var parent, out var normal);
        if (visual && visualDistance > distance && hit.collider)
        {
            var physical = hit.collider.transform;
            visual = parent.IsChildOf(physical) || physical.IsChildOf(parent) ||
                     (physical.parent && physical.parent == parent.parent);
        }
        if (!visual)
        {
            if (!hit.collider) return Hide();
            parent = hit.collider.transform;
            normal = hit.normal;
        }

        // Reject the nearest surface instead of shooting through a wall at close range.
        var point = visual ? ray.GetPoint(visualDistance) : hit.point;
        if ((point - camera.transform.position).sqrMagnitude < .5f * .5f) return Hide();
        // Tilt the projector toward the viewer so both sides of a visible corner get UV area.
        normal = Vector3.Lerp(normal, -ray.direction, .45f).normalized;
        var up = Vector3.ProjectOnPlane(camera.transform.up, normal);
        if (up.sqrMagnitude < .01f) up = Vector3.ProjectOnPlane(Vector3.up, normal);
        up.Normalize();
        var right = Vector3.Cross(normal, up).normalized;
        float ratio = (float)Media.Texture.width / Media.Texture.height;
        float width = size * Mathf.Min(1, ratio), height = size * Mathf.Min(1, 1 / ratio);
        used = 0;
        bool projected = surfaces.Project(this, camera, parent, visual ? null : hit.collider,
            point, right, up, normal, width, height);
        if (projected) Placement = new Placement(point, up, normal, width, height, parent);
        HideUnused();
        return projected;
    }

    private void HideUnused()
    {
        for (int i = used; i < parts.Count; i++)
            if (parts[i].Root) parts[i].Root.SetActive(false);
    }

    private bool Hide()
    {
        used = 0;
        HideUnused();
        return false;
    }

    public void Dispose()
    {
        foreach (var part in parts) part.DestroyPart();
        Object.Destroy(material);
    }
}
