using System.Numerics;

namespace Vertex.Tests
{
    public class UnityStyleTests : EngineTest
    {
        private static void Near(Vector3 expected, Vector3 actual, float within = 1e-4f) =>
            Assert.True(Vector3.Distance(expected, actual) < within, $"Expected {expected}, got {actual}");

        [Fact]
        public void Directions_are_named_as_in_Unity_and_forward_is_where_things_face()
        {
            Assert.Equal(Vector3.UnitZ, Vector3.Forward);
            Assert.Equal(-Vector3.UnitZ, Vector3.Back);
            Assert.Equal(Vector3.UnitY, Vector3.Up);
            Assert.Equal(-Vector3.UnitX, Vector3.Left);
            Assert.Equal(Vector2.UnitY, Vector2.Up);

            var thing = new GameObject("Thing");
            Assert.Equal(Vector3.Forward, thing.Transform.Forward);
            Assert.Equal(Vector3.Right, thing.Transform.Right);
        }

        [Fact]
        public void Euler_turns_as_a_transforms_euler_angles_do_and_turns_vectors_with_a_star()
        {
            Near(Vector3.Right, Quaternion.Euler(0f, 90f, 0f) * Vector3.Forward);
            Near(Vector3.Down, Quaternion.Euler(90f, 0f, 0f) * Vector3.Forward);

            var thing = new GameObject("Thing");
            thing.Transform.EulerAngles = new Vector3(30f, 40f, 50f);
            Quaternion euler = Quaternion.Euler(30f, 40f, 50f);
            Assert.True(Quaternion.Angle(thing.Transform.Rotation, euler) < 0.01f);
            Near(new Vector3(30f, 40f, 50f), euler.EulerAngles, 0.01f);
            Near(Vector3.Right, Quaternion.AngleAxis(90f, Vector3.Up) * Vector3.Forward);
        }

        [Fact]
        public void Look_and_from_to_rotations_point_forward_where_asked()
        {
            Vector3 way = Vector3.Normalize(new Vector3(1f, 2f, -3f));
            Near(way, Quaternion.LookRotation(way) * Vector3.Forward);
            Near(Vector3.Up, Quaternion.FromToRotation(Vector3.Forward, Vector3.Up) * Vector3.Forward);
            Near(Vector3.Back, Quaternion.FromToRotation(Vector3.Forward, Vector3.Back) * Vector3.Forward);

            Quaternion halfway = Quaternion.RotateTowards(Quaternion.Identity, Quaternion.Euler(0f, 90f, 0f), 45f);
            Assert.Equal(45f, Quaternion.Angle(Quaternion.Identity, halfway), 0.01f);
        }

        [Fact]
        public void Vector_helpers_measure_move_and_flatten()
        {
            Assert.Equal(90f, Vector3.Angle(Vector3.Forward, Vector3.Right), 0.001f);
            Assert.Equal(90f, Vector3.SignedAngle(Vector3.Forward, Vector3.Right, Vector3.Up), 0.001f);
            Assert.Equal(-90f, Vector3.SignedAngle(Vector3.Forward, Vector3.Left, Vector3.Up), 0.001f);
            Assert.Equal(new Vector3(0f, 0f, 2f), Vector3.MoveTowards(Vector3.Zero, new Vector3(0f, 0f, 5f), 2f));
            Assert.Equal(new Vector3(0f, 0f, 5f), Vector3.MoveTowards(Vector3.Zero, new Vector3(0f, 0f, 5f), 9f));
            Assert.Equal(new Vector3(3f, 0f, 0f), Vector3.ClampMagnitude(new Vector3(6f, 0f, 0f), 3f));
            Assert.Equal(new Vector3(1f, 0f, 3f), Vector3.ProjectOnPlane(new Vector3(1f, 2f, 3f), Vector3.Up));
            Assert.Equal(5f, new Vector3(3f, 4f, 0f).Magnitude);
            Assert.Equal(Vector3.Zero, Vector3.Zero.Normalized);
            Assert.Equal(Vector2.UnitX, new Vector2(4f, 0f).Normalized);
        }

        [Fact]
        public void SmoothDamp_eases_in_without_overshooting()
        {
            float value = 0f, speed = 0f;
            Vector3 point = Vector3.Zero, velocity = Vector3.Zero;
            for (int i = 0; i < 120; i++)
            {
                value = Mathf.SmoothDamp(value, 10f, ref speed, 0.3f, deltaTime: 1f / 60f);
                point = Vector3.SmoothDamp(point, new Vector3(0f, 0f, 10f), ref velocity, 0.3f, deltaTime: 1f / 60f);
                Assert.True(value <= 10f && point.Z <= 10f);
            }

            Assert.Equal(10f, value, 0.05f);
            Assert.Equal(10f, point.Z, 0.05f);
        }

        [Fact]
        public void Mathf_does_what_Unitys_does()
        {
            Assert.Equal(1f, Mathf.Clamp01(3f));
            Assert.Equal(10f, Mathf.Lerp(0f, 10f, 2f));
            Assert.Equal(20f, Mathf.LerpUnclamped(0f, 10f, 2f));
            Assert.Equal(0.25f, Mathf.InverseLerp(10f, 20f, 12.5f));
            Assert.Equal(20f, Mathf.DeltaAngle(350f, 10f), 0.001f);
            Assert.Equal(-20f, Mathf.DeltaAngle(10f, 350f), 0.001f);
            Assert.Equal(360f, Mathf.MoveTowardsAngle(350f, 10f, 10f), 0.001f);
            Assert.Equal(2f, Mathf.Repeat(-1f, 3f), 0.001f);
            Assert.Equal(2f, Mathf.PingPong(4f, 3f), 0.001f);
            Assert.Equal(1f, Mathf.Sign(0f));
            Assert.Equal(2, Mathf.RoundToInt(2.5f));
            Assert.Equal(-3, Mathf.FloorToInt(-2.5f));
            Assert.Equal(8, Mathf.NextPowerOfTwo(5));
            Assert.Equal(4, Mathf.ClosestPowerOfTwo(5));
            Assert.True(Mathf.IsPowerOfTwo(64));
            Assert.True(Mathf.Approximately(1f, 1f + 1e-7f));
            Assert.Equal(180f, Mathf.PI * Mathf.Rad2Deg, 0.001f);

            float noise = Mathf.PerlinNoise(3.7f, 1.2f);
            Assert.InRange(noise, 0f, 1f);
            Assert.Equal(noise, Mathf.PerlinNoise(3.7f, 1.2f));
            Assert.NotEqual(noise, Mathf.PerlinNoise(3.9f, 1.2f));
        }
    }
}
