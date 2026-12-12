using System.Numerics;

using Vertex.Physics;
using Vertex.Rendering;
using Vertex.Serialization;
using Vertex.Splines;

namespace Vertex.Tests
{
    /// <summary>Splines: their shape and measurements, things following them, and meshes made along them.</summary>
    public class SplineTests : EngineTest
    {
        private static Spline Make(params Vector3[] knots)
        {
            Spline spline = new GameObject("Spline").AddComponent<Spline>();
            foreach (Vector3 knot in knots) spline.Knots.Add(new SplineKnot(knot));
            return spline;
        }

        private static void Near(Vector3 expected, Vector3 actual, float within = 1e-3f) =>
            Assert.True(Vector3.Distance(expected, actual) < within, $"Expected {expected}, got {actual}.");

        [Fact]
        public void A_spline_passes_through_its_knots_and_t_goes_evenly_by_distance()
        {
            // An L: 10 along x, then 10 up z, its corner rounded.
            Spline spline = Make(Vector3.Zero, new Vector3(10f, 0f, 0f), new Vector3(10f, 0f, 10f));
            spline.Transform.Position = new Vector3(0f, 2f, 0f);

            Near(new Vector3(0f, 2f, 0f), spline.PositionAt(0f));
            Near(new Vector3(10f, 2f, 10f), spline.PositionAt(1f));
            Assert.True(spline.Length is > 20f and < 22f, $"Length {spline.Length}");

            // Equal steps of t are equal distances along it.
            float step = Vector3.Distance(spline.PositionAt(0.1f), spline.PositionAt(0.12f));
            float later = Vector3.Distance(spline.PositionAt(0.6f), spline.PositionAt(0.62f));
            Assert.Equal(step, later, 0.02f);

            // Halfway is the corner knot (the curve's the same either side), heading diagonally across it.
            Near(new Vector3(10f, 2f, 0f), spline.PositionAt(0.5f), 0.05f);
            Near(Vector3.Normalize(new Vector3(1f, 0f, 1f)), spline.DirectionAt(0.5f), 0.02f);
            // Lying flat on the ground, its up is the world's.
            Near(Vector3.UnitY, spline.UpAt(0.3f));
            // Nearest to a point a little out to the side of somewhere on it: that somewhere.
            Vector3 beside = spline.PositionAt(0.3f) + Vector3.Cross(spline.DirectionAt(0.3f), Vector3.UnitY) * 0.5f;
            Assert.Equal(0.3f, spline.NearestT(beside), 0.005f);
        }

        [Fact]
        public void Linear_knots_make_straight_lines_and_roll_banks_the_up()
        {
            Spline spline = Make(Vector3.Zero, new Vector3(0f, 0f, 10f), new Vector3(10f, 0f, 10f));
            foreach (SplineKnot knot in spline.Knots) knot.Tangents = SplineTangents.Linear;
            Assert.Equal(20f, spline.Length, 0.001f);
            Near(new Vector3(0f, 0f, 5f), spline.PositionAt(0.25f));
            Near(Vector3.UnitZ, spline.DirectionAt(0.25f));

            // Rolled 90 degrees at the start, fading to none at the corner: its up starts pointing right (+x).
            spline.Knots[0].Roll = 90f;
            Near(Vector3.UnitX, spline.UpAt(0f));
            Near(Vector3.UnitY, spline.UpAt(0.5f));
            Quaternion facing = spline.RotationAt(0.75f);
            Near(Vector3.UnitX, Vector3.Transform(Vector3.UnitZ, facing));
        }

        [Fact]
        public void Upright_splines_keep_their_up_level_and_ones_following_the_curve_turn_upside_down_round_a_loop()
        {
            // A loop standing up: along the bottom heading +z, up the front, back along the top, down the back.
            Spline loop = Make(Vector3.Zero, new Vector3(0f, 5f, 5f), new Vector3(0f, 10f, 0f), new Vector3(0f, 5f, -5f));
            loop.Closed = true;

            Near(Vector3.UnitY, loop.UpAt(0f));
            Near(Vector3.UnitY, loop.UpAt(0.5f));

            loop.UpMode = SplineUp.FollowCurve;
            Near(Vector3.UnitY, loop.UpAt(0f), 0.02f);
            Near(-Vector3.UnitY, loop.UpAt(0.5f), 0.02f);
            // Facing back the way it came along the top, upside down.
            Near(-Vector3.UnitZ, loop.DirectionAt(0.5f), 0.02f);
        }

        [Fact]
        public void A_closed_spline_comes_back_round_smoothly_and_t_wraps()
        {
            Spline spline = Make(new Vector3(-5f, 0f, 0f), new Vector3(0f, 0f, 5f), new Vector3(5f, 0f, 0f), new Vector3(0f, 0f, -5f));
            spline.Closed = true;

            Assert.Equal(4, spline.SegmentCount);
            Near(spline.PositionAt(0f), spline.PositionAt(1f));
            Near(spline.PositionAt(0.25f), spline.PositionAt(1.25f));
            // Round, not a diamond: the way it heads changes smoothly through the first knot.
            Near(spline.DirectionAt(0.999f), spline.DirectionAt(0.001f), 0.05f);
            Assert.True(spline.Length is > 28f and < 33f, $"Length {spline.Length}");
        }

        [Fact]
        public void A_follower_goes_along_once_round_and_round_or_back_and_forth()
        {
            Spline track = Make(Vector3.Zero, new Vector3(10f, 0f, 0f));
            var cart = new GameObject("Cart");
            SplineFollower follower = cart.AddComponent<SplineFollower>();
            follower.Spline = track;
            follower.Speed = 4f;
            follower.Loop = SplineLoop.PingPong;
            int ends = 0;
            follower.ReachedEnd += () => ends++;

            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 60);
            Near(new Vector3(4f, 0f, 0f), cart.Transform.Position, 0.1f);
            Near(Vector3.UnitX, cart.Transform.Forward);

            // 3 seconds on: out to 10 and back 2.
            RunFrames(loop, 120);
            Near(new Vector3(8f, 0f, 0f), cart.Transform.Position, 0.1f);
            Near(-Vector3.UnitX, cart.Transform.Forward);
            Assert.Equal(1, ends);

            follower.Loop = SplineLoop.Once;
            RunFrames(loop, 180);
            Near(Vector3.Zero, cart.Transform.Position, 0.1f);
            Assert.False(follower.IsPlaying);
        }

        [Fact]
        public void A_platform_on_a_spline_carries_what_rests_on_it()
        {
            Spline route = Make(Vector3.Zero, new Vector3(8f, 0f, 0f));
            var platform = new GameObject("Platform");
            platform.AddComponent<BoxCollider>().Size = new Vector3(3f, 0.5f, 3f);
            platform.AddComponent<Rigidbody>().IsKinematic = true;
            SplineFollower follower = platform.AddComponent<SplineFollower>();
            follower.Spline = route;
            follower.Speed = 2f;
            follower.Loop = SplineLoop.Once;
            follower.PlayOnStart = false;

            var crate = new GameObject("Crate");
            crate.Transform.Position = new Vector3(0f, 1f, 0f);
            BoxCollider box = crate.AddComponent<BoxCollider>();
            box.Size = new Vector3(0.5f);
            box.Friction = 1f;
            crate.AddComponent<Rigidbody>();

            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 60);
            follower.Play();
            RunFrames(loop, 120);

            Near(new Vector3(4f, 0f, 0f), platform.Transform.Position, 0.1f);
            Assert.True(crate.Transform.Position.X > 3f, $"The crate should ride along: it's at {crate.Transform.Position}");
        }

        [Fact]
        public void An_extrude_makes_a_road_along_its_spline_facing_up_and_is_made_again_rather_than_saved()
        {
            Spline spline = Make(Vector3.Zero, new Vector3(0f, 0f, 10f), new Vector3(10f, 0f, 20f));
            GameObject road = spline.GameObject;
            MeshRenderer renderer = road.AddComponent<MeshRenderer>();
            MeshCollider collider = road.AddComponent<MeshCollider>();
            SplineExtrude extrude = road.AddComponent<SplineExtrude>();
            extrude.Width = 4f;
            extrude.UpdateMesh();

            Mesh mesh = Assert.IsType<Mesh>(renderer.Mesh);
            Assert.Same(mesh, collider.Mesh);
            Assert.True(mesh.Generated);
            // Two units either side of the spline, flat on the ground, facing up, each triangle wound to face its normal.
            Assert.All(mesh.Vertices, v => Assert.Equal(0f, v.Position.Y, 4));
            Assert.All(mesh.Vertices, v => Near(Vector3.UnitY, v.Normal));
            Near(new Vector3(2f, 0f, 0f), mesh.Vertices[1].Position);
            Near(new Vector3(-2f, 0f, 0f), mesh.Vertices[0].Position);
            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                Vector3 a = mesh.Vertices[mesh.Indices[i]].Position, b = mesh.Vertices[mesh.Indices[i + 1]].Position, c = mesh.Vertices[mesh.Indices[i + 2]].Position;
                Assert.True(Vector3.Cross(b - a, c - a).Y > 0f, $"Triangle {i / 3} faces down.");
            }

            // Its picture repeats every 4 units along it (as wide as it is).
            Assert.Equal(spline.Length / 4f, mesh.Vertices.Max(v => v.UV.Y), 0.01f);

            // Changing the spline makes it again; the old one is let go.
            spline.Knots[1].Position = new Vector3(0f, 0f, 12f);
            extrude.UpdateMesh();
            Assert.NotSame(mesh, renderer.Mesh);

            // Scene files leave the mesh out, and it's made again on loading.
            string saved = SceneFile.SaveObjects([road]);
            Assert.DoesNotContain("\"resource:", saved);
            Scene.Active.Unload();
            GameObject loaded = SceneFile.LoadJson(saved, Scene.Active).Single();
            Scene.Active.Update();
            Assert.NotNull(loaded.GetComponent<MeshRenderer>()!.Mesh);
            Assert.NotNull(loaded.GetComponent<MeshCollider>()!.Mesh);
        }

        [Fact]
        public void A_tube_extrude_is_round_and_capped_and_its_sides_face_out()
        {
            Spline spline = Make(Vector3.Zero, new Vector3(0f, 0f, 6f));
            spline.GameObject.AddComponent<MeshRenderer>();
            SplineExtrude pipe = spline.GameObject.AddComponent<SplineExtrude>();
            pipe.Profile = SplineProfile.Tube;
            pipe.Radius = 0.5f;
            pipe.Sides = 8;
            pipe.UpdateMesh();

            Mesh mesh = pipe.Mesh!;
            foreach (MeshVertex vertex in mesh.Vertices)
            {
                var across = new Vector2(vertex.Position.X, vertex.Position.Y);
                // On the tube's surface, or a cap's middle.
                Assert.True(MathF.Abs(across.Length() - 0.5f) < 1e-3f || across.Length() < 1e-3f, $"{vertex.Position} isn't on the tube.");
            }

            for (int i = 0; i < mesh.Indices.Length; i += 3)
            {
                MeshVertex a = mesh.Vertices[mesh.Indices[i]], b = mesh.Vertices[mesh.Indices[i + 1]], c = mesh.Vertices[mesh.Indices[i + 2]];
                Assert.True(Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), a.Normal + b.Normal + c.Normal) > 0f);
            }

            // Both ends capped: corners facing straight back and straight ahead.
            Assert.Contains(mesh.Vertices, v => v.Normal == -Vector3.UnitZ);
            Assert.Contains(mesh.Vertices, v => v.Normal == Vector3.UnitZ);
        }
    }
}
