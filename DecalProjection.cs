using System;
using System.Collections.Generic;
using UnityEngine;

namespace PeakGraffiti;

// All surfaces share the same projector. X/Y are centered UVs, positive Z faces the player.
internal sealed class DecalProjection
{
    internal readonly struct Face
    {
        internal readonly Vector3 A, B, C;
        internal readonly int Owner;
        internal Face(int owner, Vector3 a, Vector3 b, Vector3 c)
        {
            Owner = owner;
            A = a;
            B = b;
            C = c;
        }
    }

    private const int Grid = 16;
    private readonly List<Face> faces = new();
    private readonly List<int>[] cells = new List<int>[Grid * Grid];
    private readonly List<int> visited = new();
    private List<Face> pieces = new(), next = new();
    private Vector3[] polygon = new Vector3[16], scratch = new Vector3[16];
    private readonly Vector3[] outside = new Vector3[16];
    private readonly Plane[] cuts = new Plane[4];
    private float depth;

    internal void Begin(float halfDepth)
    {
        depth = halfDepth;
        faces.Clear();
        visited.Clear();
        foreach (var cell in cells) cell?.Clear();
    }

    private static float Area(Vector3 a, Vector3 b, Vector3 c) =>
        (b.x - a.x) * (c.y - a.y) - (b.y - a.y) * (c.x - a.x);

    private static int Cell(float v) => Math.Min(Grid - 1, Math.Max(0, (int)((v + .5f) * Grid)));

    private static void Bounds(Face face, out int x0, out int x1, out int y0, out int y1)
    {
        x0 = Cell(Math.Min(face.A.x, Math.Min(face.B.x, face.C.x)));
        x1 = Cell(Math.Max(face.A.x, Math.Max(face.B.x, face.C.x)));
        y0 = Cell(Math.Min(face.A.y, Math.Min(face.B.y, face.C.y)));
        y1 = Cell(Math.Max(face.A.y, Math.Max(face.B.y, face.C.y)));
    }

    internal void Add(int owner, Vector3 a, Vector3 b, Vector3 c)
    {
        if (Math.Abs(Area(a,b,c)) < 1e-9f) return;
        polygon[0] = a;
        polygon[1] = b;
        polygon[2] = c;
        int count = 3;
        for (int axis = 0; axis < 3; axis++)
        {
            float limit = axis == 2 ? depth : .5f;
            float min = Math.Min(a[axis], Math.Min(b[axis], c[axis]));
            float max = Math.Max(a[axis], Math.Max(b[axis], c[axis]));
            if (min > limit || max < -limit) return;
            if (min >= -limit && max <= limit) continue;
            Vector3 n = Vector3.zero;
            n[axis] = 1;
            if (min < -limit) count = Split(count, new Plane(n, limit), out _);
            if (count < 3) return;
            if (max > limit) count = Split(count, new Plane(-n, limit), out _);
            if (count < 3) return;
        }
        for (int i = 2; i < count; ++i)
        {
            Index(new Face(owner, polygon[0], polygon[i-1], polygon[i]));
        }
    }

    // A large flat panel can overlap hundreds of terrain triangles. Localize the
    // subtraction work so those cuts don't fragment the entire panel.
    private void Index(Face f)
    {
        if (Math.Abs(Area(f.A, f.B, f.C)) < 1e-9f) return;
        Bounds(f, out int x0, out int x1, out int y0, out int y1);
        if ((x1 - x0 + 1) * (y1 - y0 + 1) > 25)
        {
            var ab = (f.A + f.B) * .5f;
            var bc = (f.B + f.C) * .5f;
            var ca = (f.C + f.A) * .5f;
            Index(new Face(f.Owner, f.A, ab, ca));
            Index(new Face(f.Owner, ab, f.B, bc));
            Index(new Face(f.Owner, ca, bc, f.C));
            Index(new Face(f.Owner, ab, bc, ca));
            return;
        }
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++)
            (cells[y * Grid + x] ??= new List<int>()).Add(faces.Count);
        faces.Add(f);
        visited.Add(-1);
    }

    // Clip against the three projected edges and the depth plane of a nearer triangle.
    // The outside fragments are still visible and can be tested against the next object.
    private static Plane Edge(Vector3 a, Vector3 b, float sign)
    {
        var n = new Vector3(a.y - b.y, b.x - a.x, 0) * sign;
        return new Plane(n, a);
    }

    private int Split(int count, Plane plane, out int discarded)
    {
        int written = 0;
        discarded = 0;
        Vector3 last = polygon[count - 1];
        float a = plane.GetDistanceToPoint(last);
        for (int i = 0; i < count; i++)
        {
            var point = polygon[i];
            float b = plane.GetDistanceToPoint(point);
            if ((a < 0) != (b < 0))
            {
                var cross = Vector3.LerpUnclamped(last, point, a / (a - b));
                scratch[written++] = cross;
                outside[discarded++] = cross;
            }
            if (b >= 0) scratch[written++] = point;
            else outside[discarded++] = point;
            last = point;
            a = b;
        }
        (polygon, scratch) = (scratch, polygon);
        return written;
    }

    private void Subtract(Face piece)
    {
        foreach (var plane in cuts)
        {
            if (plane.GetDistanceToPoint(piece.A) <= 0 && plane.GetDistanceToPoint(piece.B) <= 0 &&
                plane.GetDistanceToPoint(piece.C) <= 0)
            {
                next.Add(piece);
                return;
            }
        }
        int before = next.Count;
        polygon[0] = piece.A;
        polygon[1] = piece.B;
        polygon[2] = piece.C;
        int count = 3;
        foreach (var plane in cuts)
        {
            count = Split(count, plane, out int remaining);
            if (count < 3)
            {
                next.RemoveRange(before, next.Count - before);
                next.Add(piece);
                return;
            }
            for (int i = 2; i < remaining; ++i)
                if (Math.Abs(Area(outside[0],outside[i-1],outside[i])) > 1e-9f)
                    next.Add(new Face(piece.Owner, outside[0], outside[i-1], outside[i]));
        }
    }

    internal void Visible(List<Face> output)
    {
        output.Clear();
        if (faces.Count == 0) return;
        if (faces[0].Owner == faces[faces.Count - 1].Owner)
        {
            output.AddRange(faces);
            return;
        }
        for (int i = 0; i < faces.Count; ++i)
        {
            var face = faces[i];
            Bounds(face, out int x0, out int x1, out int y0, out int y1);
            pieces.Clear();
            pieces.Add(face);
            for (int y = y0; y <= y1 && pieces.Count > 0; y++)
            for (int x = x0; x <= x1 && pieces.Count > 0; x++)
            foreach (int j in cells[y * Grid + x])
            {
                var other = faces[j];
                if (face.Owner == other.Owner || visited[j] == i) continue;
                visited[j] = i;
                float sign = Area(other.A, other.B, other.C) > 0 ? 1 : -1;
                var n = Vector3.Cross(other.C - other.A, other.B - other.A) * sign;
                n /= Math.Max(n.magnitude, 1e-12f);
                // Give exactly coplanar overlaps to just one owner.
                cuts[0] = new Plane(n, other.A + Vector3.forward * (other.Owner < face.Owner ? .0001f : -.0001f));
                cuts[1] = Edge(other.A, other.B, sign);
                cuts[2] = Edge(other.B, other.C, sign);
                cuts[3] = Edge(other.C, other.A, sign);
                next.Clear();
                foreach (var piece in pieces) Subtract(piece);
                (pieces, next) = (next, pieces);
                if (pieces.Count == 0) break;
            }
            output.AddRange(pieces);
        }
    }
}
