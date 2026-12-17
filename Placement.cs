using System;
using System.IO;
using Photon.Pun;
using UnityEngine;

namespace PeakGraffiti;

// A single projector reproduces the whole decal, including seams, on the recipient.
internal readonly struct Placement
{
    private readonly Vector3 world, up, normal, local, localUp, localNormal;
    private readonly int view;
    internal readonly float Width, Height;

    internal Placement(Vector3 point, Vector3 vertical, Vector3 facing, float w, float h, Transform target)
    {
        world = point;
        up = vertical;
        normal = facing;
        Width = w;
        Height = h;
        var anchor = target.GetComponentInParent<PhotonView>();
        view = anchor ? anchor.ViewID : 0;
        local = anchor ? anchor.transform.InverseTransformPoint(point) : point;
        localUp = anchor ? anchor.transform.InverseTransformDirection(up) : up;
        localNormal = anchor ? anchor.transform.InverseTransformDirection(normal) : normal;
    }

    internal void Resolve(out Vector3 point, out Vector3 vertical, out Vector3 facing)
    {
        point = world;
        vertical = up;
        facing = normal;
        var anchor = view > 0 ? PhotonView.Find(view) : null;
        if (!anchor || MeshSurface.Excluded(anchor.transform)) return;
        var adjusted = anchor.transform.TransformPoint(local);
        if ((adjusted - world).sqrMagnitude > 400) return;
        point = adjusted;
        vertical = anchor.transform.TransformDirection(localUp);
        facing = anchor.transform.TransformDirection(localNormal);
    }

    internal void Write(BinaryWriter writer)
    {
        void Vector(Vector3 v) { writer.Write(v.x); writer.Write(v.y); writer.Write(v.z); }
        Vector(world); Vector(up); Vector(normal);
        writer.Write(Width); writer.Write(Height);
        writer.Write(view);
        Vector(local); Vector(localUp); Vector(localNormal);
    }

    internal Placement(BinaryReader reader)
    {
        Vector3 Vector() => new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        world = Vector(); up = Vector(); normal = Vector();
        Width = reader.ReadSingle(); Height = reader.ReadSingle();
        view = reader.ReadInt32();
        local = Vector(); localUp = Vector(); localNormal = Vector();
        if (!(world.sqrMagnitude < 1e12f && local.sqrMagnitude < 1e12f &&
              Width > 0 && Width <= 4.001f && Height > 0 && Height <= 4.001f &&
              ValidAxes(up, normal) && ValidAxes(localUp, localNormal)))
            throw new InvalidDataException("Invalid decal transform");
    }

    private static bool ValidAxes(Vector3 a, Vector3 b) =>
        Math.Abs(a.sqrMagnitude - 1) < .01f && Math.Abs(b.sqrMagnitude - 1) < .01f &&
        Math.Abs(Vector3.Dot(a, b)) < .01f;
}

internal static class StickerOrder
{
    // Photon's signed millisecond clock wraps. Active placements use relative differences.
    internal static int Compare(int aTime, int aActor, int aSeq, int bTime, int bActor, int bSeq)
    {
        int delta = unchecked(aTime - bTime);
        if (delta != 0) return delta.CompareTo(0);
        int actor = aActor.CompareTo(bActor);
        return actor != 0 ? actor : aSeq.CompareTo(bSeq);
    }
}
