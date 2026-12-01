using System.Numerics;

namespace Vertex
{
    /// <summary>
    /// Unity's names on .NET's vectors and quaternions, so scripts written for Unity carry over with fewer changes:
    /// <c>Vector3.Forward</c>, <c>v.Normalized</c>, <c>Quaternion.Euler</c>, <c>rotation * vector</c> and the like.
    /// Angles are in degrees, as in Unity. .NET's own <see cref="Vector3.Lerp(Vector3, Vector3, float)"/> doesn't clamp
    /// its amount (Unity's <c>LerpUnclamped</c>); use <see cref="Mathf.Clamp01"/> on it for Unity's <c>Lerp</c>.
    /// </summary>
    public static class UnityStyle
    {
        extension(Vector3)
        {
            /// <summary>+Z: the way something with no rotation faces.</summary>
            public static Vector3 Forward => Vector3.UnitZ;

            /// <summary>-Z.</summary>
            public static Vector3 Back => -Vector3.UnitZ;

            /// <summary>+Y.</summary>
            public static Vector3 Up => Vector3.UnitY;

            /// <summary>-Y.</summary>
            public static Vector3 Down => -Vector3.UnitY;

            /// <summary>+X.</summary>
            public static Vector3 Right => Vector3.UnitX;

            /// <summary>-X.</summary>
            public static Vector3 Left => -Vector3.UnitX;

            /// <summary>The angle between two directions in degrees, from 0 to 180.</summary>
            public static float Angle(Vector3 from, Vector3 to)
            {
                float lengths = MathF.Sqrt(from.LengthSquared() * to.LengthSquared());
                if (lengths < 1e-15f) return 0f;
                return MathF.Acos(Math.Clamp(Vector3.Dot(from, to) / lengths, -1f, 1f)) * Mathf.Rad2Deg;
            }

            /// <summary>
            /// The angle from <paramref name="from"/> to <paramref name="to"/> in degrees, from -180 to 180: positive when
            /// it's a clockwise turn looking along <paramref name="axis"/> (so about +Y, positive turns right).
            /// </summary>
            public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis)
            {
                float angle = Vector3.Angle(from, to);
                return Vector3.Dot(axis, Vector3.Cross(from, to)) < 0f ? -angle : angle;
            }

            /// <summary><paramref name="current"/> moved towards <paramref name="target"/> by at most <paramref name="maxDistanceDelta"/>, without passing it.</summary>
            public static Vector3 MoveTowards(Vector3 current, Vector3 target, float maxDistanceDelta)
            {
                Vector3 way = target - current;
                float distance = way.Length();
                return distance <= maxDistanceDelta || distance == 0f ? target : current + way / distance * maxDistanceDelta;
            }

            /// <summary><paramref name="vector"/>, shortened to <paramref name="maxLength"/> if it's longer.</summary>
            public static Vector3 ClampMagnitude(Vector3 vector, float maxLength)
            {
                float lengthSquared = vector.LengthSquared();
                return lengthSquared > maxLength * maxLength ? vector * (maxLength / MathF.Sqrt(lengthSquared)) : vector;
            }

            /// <summary>The part of <paramref name="vector"/> along <paramref name="onNormal"/>.</summary>
            public static Vector3 Project(Vector3 vector, Vector3 onNormal)
            {
                float lengthSquared = onNormal.LengthSquared();
                return lengthSquared < 1e-15f ? Vector3.Zero : onNormal * (Vector3.Dot(vector, onNormal) / lengthSquared);
            }

            /// <summary><paramref name="vector"/> flattened onto the plane facing <paramref name="planeNormal"/>.</summary>
            public static Vector3 ProjectOnPlane(Vector3 vector, Vector3 planeNormal) => vector - Vector3.Project(vector, planeNormal);

            /// <summary>
            /// Eases <paramref name="current"/> towards <paramref name="target"/> like a damped spring, taking about
            /// <paramref name="smoothTime"/> seconds (see <see cref="Mathf.SmoothDamp"/>). Keep <paramref name="velocity"/> between calls.
            /// </summary>
            public static Vector3 SmoothDamp(Vector3 current, Vector3 target, ref Vector3 velocity, float smoothTime, float maxSpeed = float.PositiveInfinity, float deltaTime = -1f)
            {
                if (deltaTime < 0f) deltaTime = Time.DeltaTime;
                smoothTime = MathF.Max(0.0001f, smoothTime);
                float omega = 2f / smoothTime;
                float x = omega * deltaTime;
                float exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);

                Vector3 wanted = target;
                Vector3 change = Vector3.ClampMagnitude(current - target, maxSpeed * smoothTime);
                target = current - change;

                Vector3 temp = (velocity + omega * change) * deltaTime;
                velocity = (velocity - omega * temp) * exp;
                Vector3 result = target + (change + temp) * exp;

                // Don't overshoot.
                if (Vector3.Dot(wanted - current, result - wanted) > 0f)
                {
                    result = wanted;
                    velocity = Vector3.Zero;
                }

                return result;
            }
        }

        extension(Vector3 vector)
        {
            /// <summary>How long it is (<see cref="Vector3.Length"/>).</summary>
            public float Magnitude => vector.Length();

            /// <summary>Its length squared (<see cref="Vector3.LengthSquared"/>), quicker when only comparing.</summary>
            public float SqrMagnitude => vector.LengthSquared();

            /// <summary>The same direction, 1 long; zero if it's (nearly) zero.</summary>
            public Vector3 Normalized => vector.LengthSquared() > 1e-10f ? Vector3.Normalize(vector) : Vector3.Zero;
        }

        extension(Quaternion)
        {
            /// <summary>
            /// The turn of euler angles in degrees, as <see cref="Transform.EulerAngles"/> has them: <paramref name="z"/>
            /// (roll) first, then <paramref name="x"/> (pitch, positive tips down), then <paramref name="y"/> (yaw, positive turns right).
            /// </summary>
            public static Quaternion Euler(float x, float y, float z) => Transform.FromEuler(new Vector3(x, y, z));

            /// <summary>The turn of euler angles in degrees (see <see cref="Euler(float, float, float)"/>).</summary>
            public static Quaternion Euler(Vector3 euler) => Transform.FromEuler(euler);

            /// <summary>A turn of <paramref name="angle"/> degrees about <paramref name="axis"/>: clockwise looking along it.</summary>
            public static Quaternion AngleAxis(float angle, Vector3 axis) =>
                Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), angle * Mathf.Deg2Rad);

            /// <summary>The turn that faces +Z along <paramref name="forward"/>, with +Y up as near as it can be.</summary>
            public static Quaternion LookRotation(Vector3 forward) => MathHelper.LookRotation(forward, Vector3.UnitY);

            /// <summary>The turn that faces +Z along <paramref name="forward"/>, with +Y as near <paramref name="up"/> as it can be.</summary>
            public static Quaternion LookRotation(Vector3 forward, Vector3 up) => MathHelper.LookRotation(forward, up);

            /// <summary>The shortest turn that takes direction <paramref name="from"/> to direction <paramref name="to"/>.</summary>
            public static Quaternion FromToRotation(Vector3 from, Vector3 to)
            {
                from = Vector3.Normalize(from);
                to = Vector3.Normalize(to);
                float dot = Vector3.Dot(from, to);
                if (dot < -0.999999f)
                {
                    // Opposite ways: half a turn about anything square to them.
                    Vector3 axis = Vector3.Cross(Vector3.UnitX, from);
                    if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, from);
                    return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
                }

                Vector3 cross = Vector3.Cross(from, to);
                return Quaternion.Normalize(new Quaternion(cross, 1f + dot));
            }

            /// <summary>The angle between two turns in degrees, from 0 to 180.</summary>
            public static float Angle(Quaternion a, Quaternion b)
            {
                float dot = MathF.Min(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 1f);
                return dot > 0.999999f ? 0f : MathF.Acos(dot) * 2f * Mathf.Rad2Deg;
            }

            /// <summary><paramref name="from"/> turned towards <paramref name="to"/> by at most <paramref name="maxDegreesDelta"/> degrees.</summary>
            public static Quaternion RotateTowards(Quaternion from, Quaternion to, float maxDegreesDelta)
            {
                float angle = Quaternion.Angle(from, to);
                return angle <= maxDegreesDelta || angle == 0f ? to : Quaternion.Slerp(from, to, maxDegreesDelta / angle);
            }

            /// <summary><paramref name="vector"/> turned by <paramref name="rotation"/> (<see cref="Vector3.Transform(Vector3, Quaternion)"/>).</summary>
            public static Vector3 operator *(Quaternion rotation, Vector3 vector) => Vector3.Transform(vector, rotation);
        }

        extension(Quaternion rotation)
        {
            /// <summary>The turn as euler angles in degrees, as <see cref="Transform.EulerAngles"/> reads them.</summary>
            public Vector3 EulerAngles => Transform.ToEuler(rotation);
        }
    }

    /// <summary>Unity's names on .NET's <see cref="Vector2"/> (see <see cref="UnityStyle"/>).</summary>
    public static class UnityStyle2D
    {
        extension(Vector2)
        {
            /// <summary>+Y.</summary>
            public static Vector2 Up => Vector2.UnitY;

            /// <summary>-Y.</summary>
            public static Vector2 Down => -Vector2.UnitY;

            /// <summary>+X.</summary>
            public static Vector2 Right => Vector2.UnitX;

            /// <summary>-X.</summary>
            public static Vector2 Left => -Vector2.UnitX;
        }

        extension(Vector2 vector)
        {
            /// <summary>How long it is (<see cref="Vector2.Length"/>).</summary>
            public float Magnitude => vector.Length();

            /// <summary>Its length squared (<see cref="Vector2.LengthSquared"/>).</summary>
            public float SqrMagnitude => vector.LengthSquared();

            /// <summary>The same direction, 1 long; zero if it's (nearly) zero.</summary>
            public Vector2 Normalized => vector.LengthSquared() > 1e-10f ? Vector2.Normalize(vector) : Vector2.Zero;
        }
    }
}
