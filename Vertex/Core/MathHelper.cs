using System.Numerics;

namespace Vertex
{
    /// <summary>
    /// Numbers and turns. Vertex's axes are Unity's: +X is right, +Y is up and +Z is forward, the way an object with no
    /// rotation (and a camera) faces. Positive turns about an axis go clockwise looking along it: a positive yaw (about
    /// Y) turns right, a positive pitch (about X) tips forward and down.
    /// </summary>
    public static class MathHelper
    {
        public static float ToRadians(float degrees) => degrees * (MathF.PI / 180f);
        public static float ToDegrees(float radians) => radians * (180f / MathF.PI);

        /// <summary>
        /// The rotation that faces +Z along <paramref name="forward"/>, with +Y as near <paramref name="up"/> as it can be
        /// (Unity's <c>Quaternion.LookRotation</c>). Identity if <paramref name="forward"/> is zero.
        /// </summary>
        public static Quaternion LookRotation(Vector3 forward, Vector3 up)
        {
            if (forward.LengthSquared() < 1e-12f) return Quaternion.Identity;
            Vector3 z = Vector3.Normalize(forward);
            Vector3 x = Vector3.Cross(up, z);
            if (x.LengthSquared() < 1e-12f)
            {
                // Looking straight along up: tipped down or up from facing +Z, as Unity does, so +X stays to the right.
                x = Vector3.Cross(z.Y < 0f ? Vector3.UnitZ : -Vector3.UnitZ, z);
                if (x.LengthSquared() < 1e-12f) x = Vector3.UnitX;
            }

            x = Vector3.Normalize(x);
            Vector3 y = Vector3.Cross(z, x);
            var basis = new Matrix4x4(
                x.X, x.Y, x.Z, 0f,
                y.X, y.Y, y.Z, 0f,
                z.X, z.Y, z.Z, 0f,
                0f, 0f, 0f, 1f);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(basis));
        }

        /// <summary>
        /// The view matrix of an eye at <paramref name="position"/> turned by <paramref name="rotation"/>, looking along its
        /// +Z with its +X to the right of the picture. What it sees ends up with -Z ahead, +X right and +Y up (as
        /// <see cref="Matrix4x4.CreatePerspectiveFieldOfView"/> wants), which mirrors it: drawing through it, triangles
        /// that wound anticlockwise wind clockwise.
        /// </summary>
        public static Matrix4x4 ViewMatrix(Vector3 position, Quaternion rotation)
        {
            Matrix4x4 world = Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);
            Matrix4x4.Invert(world, out Matrix4x4 view);
            return view * Matrix4x4.CreateScale(1f, 1f, -1f);
        }

        /// <summary>The view matrix of an eye at <paramref name="position"/> looking along <paramref name="forward"/>. See <see cref="ViewMatrix(Vector3, Quaternion)"/>.</summary>
        public static Matrix4x4 LookView(Vector3 position, Vector3 forward, Vector3 up) => ViewMatrix(position, LookRotation(forward, up));
    }
}
