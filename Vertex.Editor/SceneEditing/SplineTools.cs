using System.Numerics;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Input;
using Vertex.Splines;

namespace Vertex.Editor.SceneEditing
{
    /// <summary>
    /// Editing a selected spline in the scene view: its knots shown as dots, one picked by clicking it, then dragged (along
    /// the ground, or up and down with Shift; across the picture in the 2D view), with its handles to drag too. Ctrl-click
    /// adds a knot (on the curve, it goes between the knots there), Delete takes the picked one away, and Escape puts it
    /// down. Each drag is one undo.
    /// </summary>
    public sealed class SplineTools
    {
        /// <summary>How near the mouse must be to a knot or handle to take it, in UI units.</summary>
        private const float Reach = 9f;

        /// <summary>The spline whose knot is picked, and which knot; none while <see cref="Knot"/> is -1.</summary>
        public Spline? Spline { get; private set; }

        /// <summary>The picked knot's number, or -1.</summary>
        public int Knot { get; private set; } = -1;

        private enum Part { None, Knot, In, Out }

        private Part _dragging;
        private List<SplineKnot>? _before;
        private Vector3 _grabOffset;
        private Vector2 _pressedAt;
        private bool _moved;

        /// <summary>Whether a knot of <paramref name="selected"/>'s spline is picked: its handles show instead of the object's.</summary>
        public bool PickedOn(GameObject? selected) =>
            Knot >= 0 && Spline != null && selected != null && selected.GetComponent<Spline>() == Spline && Knot < Spline.Knots.Count;

        /// <summary>Whether a knot or handle is being dragged.</summary>
        public bool Dragging => _dragging != Part.None;

        /// <summary>Puts the picked knot down.</summary>
        public void Drop()
        {
            Spline = null;
            Knot = -1;
        }

        /// <summary>Picks knot <paramref name="index"/> of <paramref name="spline"/>.</summary>
        public void Pick(Spline spline, int index)
        {
            Spline = spline;
            Knot = index;
        }

        /// <summary>
        /// Draws the spline's knots (and the picked one's handles) and handles the mouse over them. Returns whether it took
        /// the mouse press, so the scene view doesn't pick something else with it.
        /// </summary>
        public bool Draw(Spline spline, in ViewProjection view, UndoHistory history, bool mouseFree)
        {
            if (Spline != spline) Drop();
            Matrix4x4 world = spline.Transform.WorldMatrix;
            bool picked = Knot >= 0 && Knot < spline.Knots.Count;
            if (!picked) Knot = -1;

            DrawCurve(spline, view, world);

            // What's under the mouse: the picked knot's handles first, then any knot.
            Part over = Part.None;
            int overKnot = -1;
            if (mouseFree && _dragging == Part.None)
            {
                if (picked && Handles(spline, Knot, world) is ({ } inHandle, { } outHandle))
                {
                    if (Near(view, outHandle)) over = Part.Out;
                    else if (Near(view, inHandle)) over = Part.In;
                    if (over != Part.None) overKnot = Knot;
                }

                for (int i = 0; i < spline.Knots.Count && over == Part.None; i++)
                {
                    if (!Near(view, Vector3.Transform(spline.Knots[i].Position, world))) continue;
                    over = Part.Knot;
                    overKnot = i;
                }
            }

            DrawKnots(spline, view, world, over == Part.Knot ? overKnot : -1, over is Part.In or Part.Out ? over : Part.None);

            bool ctrl = InputSystem.GetKey(Key.ControlLeft) || InputSystem.GetKey(Key.ControlRight);
            if (mouseFree && Ui.MousePressed())
            {
                if (ctrl)
                {
                    AddKnot(spline, view, history);
                    return true;
                }

                // Clicking away from a picked knot puts it down (the spline stays selected); otherwise it picks as usual.
                if (over == Part.None)
                {
                    if (Knot < 0) return false;
                    Drop();
                    return true;
                }

                Spline = spline;
                Knot = overKnot;
                _dragging = over;
                _before = Copy(spline.Knots);
                _pressedAt = Ui.Mouse;
                _moved = false;
                Vector3 grabbed = PartPosition(spline, world, over, overKnot);
                _grabOffset = PointOnPlane(view, grabbed, Ui.Mouse) is { } hit ? grabbed - hit : Vector3.Zero;
                return true;
            }

            if (_dragging != Part.None)
            {
                if (!Ui.MouseHeld() || Knot >= spline.Knots.Count)
                {
                    Finish(spline, history);
                    return true;
                }

                if (!_moved && Vector2.Distance(_pressedAt, Ui.Mouse) < 3f) return true;
                _moved = true;
                Vector3 current = PartPosition(spline, world, _dragging, Knot);
                if (PointOnPlane(view, current, Ui.Mouse) is { } at) MovePart(spline, world, _dragging, Knot, at + _grabOffset);
                return true;
            }

            return false;
        }

        private void Finish(Spline spline, UndoHistory history)
        {
            if (_moved && _before != null)
            {
                history.Record(new SplineChange(_dragging == Part.Knot ? "Move Spline Knot" : "Change Spline Handle", spline, _before, Copy(spline.Knots)));
            }

            _dragging = Part.None;
            _before = null;
        }

        /// <summary>Takes the picked knot away, if one of <paramref name="selected"/>'s is picked. Returns whether it did.</summary>
        public bool DeletePicked(GameObject? selected, UndoHistory history)
        {
            if (!PickedOn(selected)) return false;
            Spline spline = Spline!;
            List<SplineKnot> before = Copy(spline.Knots);
            spline.Knots.RemoveAt(Knot);
            history.Record(new SplineChange("Remove Spline Knot", spline, before, Copy(spline.Knots)));
            Knot = spline.Knots.Count == 0 ? -1 : Math.Min(Knot, spline.Knots.Count - 1);
            return true;
        }

        /// <summary>
        /// Ctrl-click: a new knot. Near the curve it goes between the knots there, on it; elsewhere it's added to the end
        /// nearer the mouse, on the plane knots are dragged on.
        /// </summary>
        private void AddKnot(Spline spline, in ViewProjection view, UndoHistory history)
        {
            Matrix4x4 world = spline.Transform.WorldMatrix;
            Matrix4x4.Invert(world, out Matrix4x4 toLocal);
            List<SplineKnot> before = Copy(spline.Knots);
            int index;
            Vector3 local;

            if (NearestOnCurve(spline, view) is { } onCurve)
            {
                // Between the knots either side of that point, so the curve keeps its shape.
                index = onCurve.Segment + 1;
                local = spline.EvaluateLocal(onCurve.T).Position;
            }
            else
            {
                Vector3 anchor = spline.Knots.Count > 0 ? Vector3.Transform(spline.Knots[^1].Position, world) : spline.Transform.WorldPosition;
                bool atStart = false;
                if (spline.Knots.Count > 1)
                {
                    Vector3 first = Vector3.Transform(spline.Knots[0].Position, world);
                    if (view.ToScreen(first) is { } a && view.ToScreen(anchor) is { } b && Vector2.Distance(a, Ui.Mouse) < Vector2.Distance(b, Ui.Mouse))
                    {
                        anchor = first;
                        atStart = true;
                    }
                }

                if (PointOnPlane(view, anchor, Ui.Mouse) is not { } point) return;
                index = atStart ? 0 : spline.Knots.Count;
                local = Vector3.Transform(point, toLocal);
            }

            spline.Knots.Insert(index, new SplineKnot(local));
            history.Record(new SplineChange("Add Spline Knot", spline, before, Copy(spline.Knots)));
            Pick(spline, index);
        }

        /// <summary>Where on the curve the mouse is near (within reach), as its t and stretch; null if it isn't near.</summary>
        private static (float T, int Segment)? NearestOnCurve(Spline spline, in ViewProjection view)
        {
            int segments = spline.SegmentCount;
            if (segments == 0) return null;
            Matrix4x4 world = spline.Transform.WorldMatrix;
            int steps = segments * 24;
            float best = Reach * Reach;
            (float, int)? found = null;
            for (int i = 0; i <= steps; i++)
            {
                float t = i / (float)steps;
                if (view.ToScreen(Vector3.Transform(spline.EvaluateLocal(t).Position, world)) is not { } at) continue;
                float distance = Vector2.DistanceSquared(at, Ui.Mouse);
                if (distance >= best) continue;
                best = distance;
                found = (t, SegmentAt(spline, t));
            }

            return found;
        }

        /// <summary>Which stretch <paramref name="t"/> is on: the last knot at or before it.</summary>
        private static int SegmentAt(Spline spline, float t)
        {
            Matrix4x4 world = spline.Transform.WorldMatrix;
            float target = Math.Clamp(t, 0f, 1f) * spline.LocalLength, along = 0f;
            for (int segment = 0; segment < spline.SegmentCount; segment++)
            {
                var p = spline.SegmentPoints(segment);
                float length = 0f;
                Vector3 previous = p.P0;
                for (int i = 1; i <= Spline.SamplesPerSegment; i++)
                {
                    float u = i / (float)Spline.SamplesPerSegment, v = 1f - u;
                    Vector3 at = v * v * v * p.P0 + 3f * v * v * u * p.P1 + 3f * v * u * u * p.P2 + u * u * u * p.P3;
                    length += Vector3.Distance(previous, at);
                    previous = at;
                }

                if (along + length >= target) return segment;
                along += length;
            }

            return spline.SegmentCount - 1;
        }

        /// <summary>
        /// Where the mouse points on the plane things are dragged on through <paramref name="through"/>: the picture's plane
        /// in the 2D view; the ground's, or with Shift an upright one facing the camera (only height changes), in 3D.
        /// </summary>
        private static Vector3? PointOnPlane(in ViewProjection view, Vector3 through, Vector2 mouse)
        {
            (Vector3 origin, Vector3 direction) = view.Ray(mouse);
            bool shift = InputSystem.GetKey(Key.ShiftLeft) || InputSystem.GetKey(Key.ShiftRight);
            Vector3 normal;
            if (view.Camera.Is2D) normal = Vector3.UnitZ;
            else if (shift)
            {
                Vector3 facing = view.CameraForward with { Y = 0f };
                normal = facing.LengthSquared() > 1e-6f ? Vector3.Normalize(facing) : Vector3.UnitZ;
            }
            else normal = Vector3.UnitY;

            float along = Vector3.Dot(direction, normal);
            if (MathF.Abs(along) < 1e-5f) return null;
            float distance = Vector3.Dot(through - origin, normal) / along;
            if (distance < 0f) return null;
            Vector3 hit = origin + direction * distance;
            // Up and down only, with Shift.
            if (shift && !view.Camera.Is2D) hit = through with { Y = hit.Y };
            return hit;
        }

        private static Vector3 PartPosition(Spline spline, Matrix4x4 world, Part part, int index)
        {
            (Vector3 tangentIn, Vector3 tangentOut) = spline.TangentsOf(index);
            Vector3 position = spline.Knots[index].Position;
            return Vector3.Transform(part switch { Part.In => position + tangentIn, Part.Out => position + tangentOut, _ => position }, world);
        }

        private static void MovePart(Spline spline, Matrix4x4 world, Part part, int index, Vector3 to)
        {
            Matrix4x4.Invert(world, out Matrix4x4 toLocal);
            Vector3 local = Vector3.Transform(to, toLocal);
            SplineKnot knot = spline.Knots[index];
            if (part == Part.Knot)
            {
                knot.Position = local;
                return;
            }

            // Taking hold of an Auto knot's handle makes it Smooth, starting from the handles it had.
            if (knot.Tangents == SplineTangents.Auto)
            {
                (knot.TangentIn, knot.TangentOut) = spline.TangentsOf(index);
                knot.Tangents = SplineTangents.Smooth;
            }

            Vector3 handle = local - knot.Position;
            if (part == Part.Out)
            {
                knot.TangentOut = handle;
                if (knot.Tangents == SplineTangents.Smooth) knot.TangentIn = Mirror(handle, knot.TangentIn);
            }
            else
            {
                knot.TangentIn = handle;
                if (knot.Tangents == SplineTangents.Smooth) knot.TangentOut = Mirror(handle, knot.TangentOut);
            }
        }

        /// <summary>The other handle of a Smooth knot: opposite the one moved, keeping its own length.</summary>
        private static Vector3 Mirror(Vector3 moved, Vector3 other) =>
            moved.LengthSquared() > 1e-12f ? -Vector3.Normalize(moved) * other.Length() : other;

        /// <summary>The picked knot's handle ends in the world, or none for a Linear knot.</summary>
        private static (Vector3? In, Vector3? Out) Handles(Spline spline, int index, Matrix4x4 world)
        {
            if (spline.Knots[index].Tangents == SplineTangents.Linear) return (null, null);
            (Vector3 tangentIn, Vector3 tangentOut) = spline.TangentsOf(index);
            Vector3 position = spline.Knots[index].Position;
            return (Vector3.Transform(position + tangentIn, world), Vector3.Transform(position + tangentOut, world));
        }

        private static bool Near(in ViewProjection view, Vector3 world) => view.ToScreen(world) is { } at && Vector2.Distance(at, Ui.Mouse) <= Reach;

        private static void DrawCurve(Spline spline, in ViewProjection view, Matrix4x4 world)
        {
            if (spline.SegmentCount == 0) return;
            int steps = Math.Clamp(spline.SegmentCount * 24, 24, 2000);
            Vector3 previous = Vector3.Transform(spline.EvaluateLocal(0f).Position, world);
            for (int i = 1; i <= steps; i++)
            {
                Vector3 at = Vector3.Transform(spline.EvaluateLocal(i / (float)steps).Position, world);
                view.Line(previous, at, Theme.Accent, 2.5f);
                previous = at;
            }
        }

        private void DrawKnots(Spline spline, in ViewProjection view, Matrix4x4 world, int hoveredKnot, Part hoveredHandle)
        {
            if (Knot >= 0 && Handles(spline, Knot, world) is ({ } inHandle, { } outHandle))
            {
                Vector3 knot = Vector3.Transform(spline.Knots[Knot].Position, world);
                Color handleColor = new(0.95f, 0.75f, 0.3f);
                view.Line(knot, inHandle, handleColor.WithAlpha(0.8f), 1.5f);
                view.Line(knot, outHandle, handleColor.WithAlpha(0.8f), 1.5f);
                Dot(view, inHandle, hoveredHandle == Part.In ? Color.White : handleColor, 4.5f);
                Dot(view, outHandle, hoveredHandle == Part.Out ? Color.White : handleColor, 4.5f);
            }

            for (int i = 0; i < spline.Knots.Count; i++)
            {
                Vector3 at = Vector3.Transform(spline.Knots[i].Position, world);
                bool picked = i == Knot;
                Dot(view, at, Theme.Background, picked ? 8f : 6.5f);
                Dot(view, at, picked ? Color.White : i == hoveredKnot ? Theme.Text : Theme.Accent, picked ? 6f : 4.5f);
            }
        }

        private static void Dot(in ViewProjection view, Vector3 world, Color color, float radius)
        {
            if (view.ToScreen(world) is { } at) Ui.Circle(at, radius, color);
        }

        private static List<SplineKnot> Copy(List<SplineKnot> knots) =>
            knots.Select(k => new SplineKnot(k.Position, k.Tangents) { TangentIn = k.TangentIn, TangentOut = k.TangentOut, Roll = k.Roll }).ToList();
    }

    /// <summary>A spline's knots before and after a change, as one change to undo.</summary>
    internal sealed class SplineChange(string name, Spline spline, List<SplineKnot> before, List<SplineKnot> after) : IUndoable
    {
        public string Name { get; } = name;

        public void Undo() => Put(before);
        public void Redo() => Put(after);

        // Copies, so the list kept here never changes as the spline's is edited.
        private void Put(List<SplineKnot> knots)
        {
            spline.Knots.Clear();
            foreach (SplineKnot k in knots) spline.Knots.Add(new SplineKnot(k.Position, k.Tangents) { TangentIn = k.TangentIn, TangentOut = k.TangentOut, Roll = k.Roll });
        }
    }
}
