using System.Numerics;

namespace Vertex.Splines
{
    /// <summary>How a <see cref="SplineKnot"/>'s handles are set, and so how the curve bends through it.</summary>
    public enum SplineTangents
    {
        /// <summary>Worked out from the knots either side, so the curve passes smoothly through: move knots and it follows.</summary>
        Auto,

        /// <summary>Set by hand, the two handles kept in a line, so the curve stays smooth through the knot.</summary>
        Smooth,

        /// <summary>Set by hand, each handle on its own, for a sharp turn at the knot.</summary>
        Broken,

        /// <summary>No handles: straight lines to the knots either side (where they're Linear too).</summary>
        Linear
    }

    /// <summary>Which way a <see cref="Spline"/>'s up points along it (what a road is laid flat on, which way a follower stands).</summary>
    public enum SplineUp
    {
        /// <summary>As near its object's up as it can, turned only by the knots' roll: roads, rails, paths.</summary>
        Upright,

        /// <summary>Turning with the curve, so it's upside down at the top of a loop: coasters, flight paths, pipes.</summary>
        FollowCurve
    }

    /// <summary>
    /// One point a <see cref="Spline"/> passes through, in the spline object's own space, with the handles that say how
    /// it bends there and how far it's twisted.
    /// </summary>
    public sealed class SplineKnot
    {
        [Tooltip("Where it is, in the spline object's own space")]
        public Vector3 Position { get; set; }

        [Tooltip("Its handle on the way in, from the knot: Smooth and Broken knots only")]
        public Vector3 TangentIn { get; set; }

        [Tooltip("Its handle on the way out, from the knot: Smooth and Broken knots only")]
        public Vector3 TangentOut { get; set; }

        [Tooltip("Auto bends smoothly through it by itself; Smooth and Broken use its handles (kept in line, or not); Linear runs straight")]
        public SplineTangents Tangents { get; set; }

        [Tooltip("How far the curve's up is turned about it here, in degrees: banking a road or a rail into a turn")]
        public float Roll { get; set; }

        public SplineKnot()
        {
        }

        public SplineKnot(Vector3 position, SplineTangents tangents = SplineTangents.Auto)
        {
            Position = position;
            Tangents = tangents;
        }
    }

    /// <summary>
    /// A smooth curve through its <see cref="Knots"/>, edited in the scene view (select it: drag knots and their handles,
    /// Ctrl-click to add one, Delete to take the selected one away): a path for something to follow
    /// (<see cref="SplineFollower"/>), the line of a road, river or rail (<see cref="SplineExtrude"/>), a moving
    /// platform's route. Places along it are given as <c>t</c>, from 0 at the first knot to 1 at the last (or back at the
    /// first, if it's <see cref="Closed"/>), spread evenly by distance, so equal steps of t are equal distances. Positions
    /// and directions are in the world.
    /// </summary>
    public sealed class Spline : Component
    {
        /// <summary>How many points along each stretch between knots its length and turning are measured at.</summary>
        internal const int SamplesPerSegment = 32;

        [Tooltip("The points it passes through, in order, in its object's own space")]
        public List<SplineKnot> Knots { get; set; } = new();

        [Tooltip("Joins the last knot back to the first: a loop")]
        public bool Closed { get; set; }

        [Tooltip("Upright keeps its up as near its object's up as it can (roads, paths); Follow Curve turns it with the curve, upside down round a loop")]
        public SplineUp UpMode { get; set; }

        /// <summary>How many stretches of curve it has, knot to knot.</summary>
        public int SegmentCount => Knots.Count < 2 ? 0 : Closed ? Knots.Count : Knots.Count - 1;

        // ---- Its shape ---------------------------------------------------------------------------------------------

        /// <summary>The handles knot <paramref name="index"/> is drawn with, in the spline's own space: its own, or worked out (Auto, Linear).</summary>
        public (Vector3 In, Vector3 Out) TangentsOf(int index)
        {
            SplineKnot knot = Knots[index];
            switch (knot.Tangents)
            {
                case SplineTangents.Linear:
                    return (Vector3.Zero, Vector3.Zero);
                case SplineTangents.Smooth or SplineTangents.Broken:
                    return (knot.TangentIn, knot.TangentOut);
            }

            // Auto: along the line from the knot before to the one after, each handle a third of the way to its neighbour.
            int count = Knots.Count;
            Vector3? before = index > 0 ? Knots[index - 1].Position : Closed && count > 2 ? Knots[count - 1].Position : null;
            Vector3? after = index < count - 1 ? Knots[index + 1].Position : Closed && count > 2 ? Knots[0].Position : null;
            Vector3 at = knot.Position;
            if (before is { } b && after is { } a)
            {
                Vector3 along = a - b;
                if (along.LengthSquared() < 1e-12f) return (Vector3.Zero, Vector3.Zero);
                along = Vector3.Normalize(along);
                return (-along * Vector3.Distance(at, b) / 3f, along * Vector3.Distance(at, a) / 3f);
            }

            if (after is { } next) return (-(next - at) / 3f, (next - at) / 3f);
            if (before is { } previous) return ((previous - at) / 3f, -(previous - at) / 3f);
            return (Vector3.Zero, Vector3.Zero);
        }

        /// <summary>Stretch <paramref name="segment"/>'s four Bézier points, in the spline's own space.</summary>
        public (Vector3 P0, Vector3 P1, Vector3 P2, Vector3 P3) SegmentPoints(int segment)
        {
            int from = segment, to = (segment + 1) % Knots.Count;
            Vector3 start = Knots[from].Position, end = Knots[to].Position;
            return (start, start + TangentsOf(from).Out, end + TangentsOf(to).In, end);
        }

        private static Vector3 Bezier(in (Vector3 P0, Vector3 P1, Vector3 P2, Vector3 P3) p, float u)
        {
            float v = 1f - u;
            return v * v * v * p.P0 + 3f * v * v * u * p.P1 + 3f * v * u * u * p.P2 + u * u * u * p.P3;
        }

        private static Vector3 BezierSlope(in (Vector3 P0, Vector3 P1, Vector3 P2, Vector3 P3) p, float u)
        {
            float v = 1f - u;
            return 3f * v * v * (p.P1 - p.P0) + 6f * v * u * (p.P2 - p.P1) + 3f * u * u * (p.P3 - p.P2);
        }

        /// <summary>The way the stretch <paramref name="p"/> heads at <paramref name="u"/>, even where its handles are zero (a Linear knot).</summary>
        private Vector3 SlopeAt(in (Vector3 P0, Vector3 P1, Vector3 P2, Vector3 P3) p, float u)
        {
            Vector3 slope = BezierSlope(p, u);
            if (slope.LengthSquared() > 1e-10f) return slope;
            // At a knot with no handle the curve's slope is zero for an instant: look a little way along instead.
            slope = BezierSlope(p, Math.Clamp(u + (u < 0.5f ? 1e-3f : -1e-3f), 0f, 1f));
            return slope.LengthSquared() > 1e-14f ? slope : p.P3 - p.P0;
        }

        // ---- Measured along it -------------------------------------------------------------------------------------

        private int _measuredFor;
        private bool _measured;
        private float[] _distances = [];
        private Vector3[] _ups = [];
        private float _length;

        /// <summary>Changes whenever its knots or <see cref="Closed"/> do: what things made from it (a road's mesh) check.</summary>
        public int ShapeVersion
        {
            get
            {
                var hash = new HashCode();
                hash.Add(Closed);
                hash.Add(UpMode);
                foreach (SplineKnot knot in Knots)
                {
                    hash.Add(knot.Position);
                    hash.Add(knot.TangentIn);
                    hash.Add(knot.TangentOut);
                    hash.Add(knot.Tangents);
                    hash.Add(knot.Roll);
                }

                return hash.ToHashCode();
            }
        }

        /// <summary>
        /// Measures it again if it's changed: the distance along it at each sample, and its up at each, carried along the
        /// curve so it turns no more than the curve does (then twisted by the knots' roll).
        /// </summary>
        private void Measure()
        {
            int version = ShapeVersion;
            if (_measured && version == _measuredFor) return;
            _measured = true;
            _measuredFor = version;

            int segments = SegmentCount;
            int samples = segments * SamplesPerSegment + 1;
            _distances = new float[Math.Max(samples, 1)];
            _ups = new Vector3[Math.Max(samples, 1)];
            _length = 0f;
            if (segments == 0)
            {
                _ups[0] = Vector3.UnitY;
                return;
            }

            Vector3 previous = Knots[0].Position;
            Vector3 previousTangent = Vector3.Normalize(SlopeAt(SegmentPoints(0), 0f));
            // Starting upright (the object's up), or as near as the curve's first direction allows.
            Vector3 up = Vector3.UnitY - previousTangent * Vector3.Dot(Vector3.UnitY, previousTangent);
            if (up.LengthSquared() < 1e-6f) up = Vector3.UnitZ - previousTangent * Vector3.Dot(Vector3.UnitZ, previousTangent);
            up = Vector3.Normalize(up);
            _ups[0] = up;

            for (int i = 1; i < samples; i++)
            {
                int segment = Math.Min((i - 1) / SamplesPerSegment, segments - 1);
                float u = (i - segment * SamplesPerSegment) / (float)SamplesPerSegment;
                var points = SegmentPoints(segment);
                Vector3 position = Bezier(points, u);
                Vector3 tangent = Vector3.Normalize(SlopeAt(points, u));

                // Double reflection (Wang et al.): carries the up along with as little twist as the curve allows.
                Vector3 step = position - previous;
                float stepSquared = step.LengthSquared();
                if (stepSquared > 1e-12f)
                {
                    Vector3 reflectedUp = up - 2f / stepSquared * Vector3.Dot(step, up) * step;
                    Vector3 reflectedTangent = previousTangent - 2f / stepSquared * Vector3.Dot(step, previousTangent) * step;
                    Vector3 second = tangent - reflectedTangent;
                    float secondSquared = second.LengthSquared();
                    up = secondSquared > 1e-12f ? reflectedUp - 2f / secondSquared * Vector3.Dot(second, reflectedUp) * second : reflectedUp;
                }

                up = Vector3.Normalize(up - tangent * Vector3.Dot(up, tangent));
                _length += MathF.Sqrt(stepSquared);
                _distances[i] = _length;
                _ups[i] = up;
                previous = position;
                previousTangent = tangent;
            }
        }

        /// <summary>How long it is in its own space (before its object's scale).</summary>
        public float LocalLength
        {
            get
            {
                Measure();
                return _length;
            }
        }

        /// <summary>Where <paramref name="t"/> (0 to 1, by distance) falls: which stretch, and how far along it its curve is.</summary>
        private (int Segment, float U, int Sample, float Between) Locate(float t)
        {
            Measure();
            int last = _distances.Length - 1;
            if (last <= 0) return (0, 0f, 0, 0f);

            float distance = Math.Clamp(t, 0f, 1f) * _length;
            int low = 0, high = last;
            while (high - low > 1)
            {
                int middle = (low + high) / 2;
                if (_distances[middle] <= distance) low = middle;
                else high = middle;
            }

            float span = _distances[high] - _distances[low];
            float between = span > 1e-9f ? Math.Clamp((distance - _distances[low]) / span, 0f, 1f) : 0f;
            float sample = low + between;
            int segment = Math.Min((int)(sample / SamplesPerSegment), SegmentCount - 1);
            return (segment, Math.Clamp(sample / SamplesPerSegment - segment, 0f, 1f), low, between);
        }

        /// <summary>Wraps a closed spline's t round to 0 to 1 (a loop goes on for ever); an open one's is kept to it.</summary>
        private float Wrap(float t) => Closed ? t - MathF.Floor(t) : Math.Clamp(t, 0f, 1f);

        /// <summary>Where <paramref name="t"/> is, its direction and up, in the spline's own space.</summary>
        public (Vector3 Position, Vector3 Direction, Vector3 Up) EvaluateLocal(float t)
        {
            if (Knots.Count == 0) return (Vector3.Zero, Vector3.UnitZ, Vector3.UnitY);
            if (SegmentCount == 0) return (Knots[0].Position, Vector3.UnitZ, Vector3.UnitY);

            (int segment, float u, int sample, float between) = Locate(Wrap(t));
            var points = SegmentPoints(segment);
            Vector3 position = Bezier(points, u);
            Vector3 direction = Vector3.Normalize(SlopeAt(points, u));

            // Carried along the curve; or, upright, the object's up square to the way it heads (carried only where it heads straight up).
            Vector3 carried = Vector3.Lerp(_ups[sample], _ups[Math.Min(sample + 1, _ups.Length - 1)], between);
            Vector3 up = UpMode == SplineUp.Upright ? Vector3.UnitY - direction * direction.Y : carried;
            if (up.LengthSquared() < 0.01f) up = carried;
            up -= direction * Vector3.Dot(up, direction);
            up = up.LengthSquared() > 1e-10f ? Vector3.Normalize(up) : _ups[sample];

            // The knots' roll, eased from one to the next.
            float rollFrom = Knots[segment].Roll, rollTo = Knots[(segment + 1) % Knots.Count].Roll;
            float roll = rollFrom + (rollTo - rollFrom) * u * u * (3f - 2f * u);
            if (MathF.Abs(roll) > 1e-4f) up = Vector3.Transform(up, Quaternion.CreateFromAxisAngle(direction, -roll * MathF.PI / 180f));
            return (position, direction, up);
        }

        // ---- In the world ------------------------------------------------------------------------------------------

        private int _lengthFor = -1, _lengthShape;
        private float _worldLength;

        /// <summary>How long it is in the world, end to end (or round, if it's closed).</summary>
        public float Length
        {
            get
            {
                Measure();
                int version = Transform.Version;
                if (version == _lengthFor && _lengthShape == _measuredFor) return _worldLength;

                Matrix4x4 world = Transform.WorldMatrix;
                float total = 0f;
                Vector3 previous = Vector3.Transform(Position(0), world);
                for (int i = 1; i < _distances.Length; i++)
                {
                    Vector3 at = Vector3.Transform(Position(i), world);
                    total += Vector3.Distance(previous, at);
                    previous = at;
                }

                (_worldLength, _lengthFor, _lengthShape) = (total, version, _measuredFor);
                return total;

                Vector3 Position(int sample)
                {
                    int segment = Math.Min(sample / SamplesPerSegment, SegmentCount - 1);
                    return Bezier(SegmentPoints(Math.Max(segment, 0)), (sample - segment * SamplesPerSegment) / (float)SamplesPerSegment);
                }
            }
        }

        /// <summary>Where along it <paramref name="t"/> is, in the world.</summary>
        public Vector3 PositionAt(float t) => Vector3.Transform(EvaluateLocal(t).Position, Transform.WorldMatrix);

        /// <summary>The way it heads at <paramref name="t"/>, in the world (from the first knot towards the last).</summary>
        public Vector3 DirectionAt(float t) => SafeNormal(Vector3.TransformNormal(EvaluateLocal(t).Direction, Transform.WorldMatrix), Vector3.UnitZ);

        /// <summary>Its up at <paramref name="t"/>, square to its direction, in the world: the way a road's surface faces.</summary>
        public Vector3 UpAt(float t) => SafeNormal(Vector3.TransformNormal(EvaluateLocal(t).Up, Transform.WorldMatrix), Vector3.UnitY);

        /// <summary>The way something travelling along it at <paramref name="t"/> faces: forward along it, up as its up.</summary>
        public Quaternion RotationAt(float t) => MathHelper.LookRotation(DirectionAt(t), UpAt(t));

        /// <summary>The t that's <paramref name="distance"/> along it in the world.</summary>
        public float TAtDistance(float distance)
        {
            float length = Length;
            return length > 1e-6f ? distance / length : 0f;
        }

        /// <summary>The t of the place on it nearest <paramref name="point"/> (in the world).</summary>
        public float NearestT(Vector3 point)
        {
            Measure();
            if (SegmentCount == 0) return 0f;

            Matrix4x4.Invert(Transform.WorldMatrix, out Matrix4x4 toLocal);
            Vector3 local = Vector3.Transform(point, toLocal);

            // The nearest sample, then closer by halving the steps either side.
            int samples = _distances.Length, best = 0;
            float bestDistance = float.MaxValue;
            for (int i = 0; i < samples; i += 1)
            {
                float d = Vector3.DistanceSquared(EvaluateLocal(_distances[i] / MathF.Max(_length, 1e-9f)).Position, local);
                if (d < bestDistance)
                {
                    bestDistance = d;
                    best = i;
                }
            }

            float t = _distances[best] / MathF.Max(_length, 1e-9f), step = 1f / MathF.Max(samples - 1, 1);
            for (int i = 0; i < 12; i++)
            {
                step *= 0.5f;
                float before = Wrap(t - step), after = Wrap(t + step);
                float here = Vector3.DistanceSquared(EvaluateLocal(t).Position, local);
                float back = Vector3.DistanceSquared(EvaluateLocal(before).Position, local);
                float on = Vector3.DistanceSquared(EvaluateLocal(after).Position, local);
                if (back < here && back <= on) t = before;
                else if (on < here) t = after;
            }

            return t;
        }

        private static Vector3 SafeNormal(Vector3 v, Vector3 fallback) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : fallback;

        // ---- Changing it from code ---------------------------------------------------------------------------------

        /// <summary>Adds a knot at the end, at <paramref name="worldPosition"/>, bending through it by itself.</summary>
        public SplineKnot AddKnot(Vector3 worldPosition) => InsertKnot(Knots.Count, worldPosition);

        /// <summary>Puts a new knot at <paramref name="worldPosition"/> before knot <paramref name="index"/>.</summary>
        public SplineKnot InsertKnot(int index, Vector3 worldPosition)
        {
            Matrix4x4.Invert(Transform.WorldMatrix, out Matrix4x4 toLocal);
            var knot = new SplineKnot(Vector3.Transform(worldPosition, toLocal));
            Knots.Insert(Math.Clamp(index, 0, Knots.Count), knot);
            return knot;
        }

        // ---- In the editor -----------------------------------------------------------------------------------------

        /// <summary>The curve, always, so splines can be seen and picked out in the scene view.</summary>
        protected internal override void OnDrawGizmos()
        {
            if (SegmentCount == 0) return;
            Gizmos.Color = new Color(0.45f, 0.85f, 1f, 0.8f);
            Gizmos.Matrix = Transform.WorldMatrix;
            int steps = Math.Clamp(SegmentCount * 24, 24, 2000);
            Vector3 previous = EvaluateLocal(0f).Position;
            for (int i = 1; i <= steps; i++)
            {
                Vector3 at = EvaluateLocal(i / (float)steps).Position;
                Gizmos.DrawLine(previous, at);
                previous = at;
            }
        }
    }
}
