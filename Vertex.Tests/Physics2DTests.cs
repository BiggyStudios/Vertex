using System.Numerics;

using Vertex.Physics;

namespace Vertex.Tests
{
    /// <summary>2D physics: bodies kept to the X-Y plane, with flat colliders.</summary>
    public class Physics2DTests : EngineTest
    {
        private static GameObject Ground2D(float y = 0f, float tilt = 0f)
        {
            var ground = new GameObject("Ground");
            ground.Transform.Position = new Vector3(0f, y - 0.5f, 0f);
            ground.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, tilt);
            ground.AddComponent<BoxCollider2D>().Size = new Vector2(40f, 1f);
            return ground;
        }

        private static GameLoop Run(int frames)
        {
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, frames);
            return loop;
        }

        [Fact]
        public void A_2D_box_lands_on_the_ground_and_never_leaves_the_plane_or_tips_out_of_it()
        {
            Ground2D();
            var crate = new GameObject("Crate");
            crate.Transform.Position = new Vector3(0f, 3f, 0f);
            crate.AddComponent<BoxCollider2D>();
            Rigidbody2D body = crate.AddComponent<Rigidbody2D>();

            // Knocked sideways, off its middle and out of the picture: only what's in the picture counts.
            body.Velocity = new Vector3(2f, 0f, -5f);
            body.AngularVelocity = new Vector3(-4f, -4f, 1f);

            Run(240);

            Assert.Equal(0f, -crate.Transform.Position.Z, 0.001f);
            Assert.Equal(0.5f, crate.Transform.Position.Y, 0.05f);
            Vector3 forward = crate.Transform.Forward;
            Assert.True(MathF.Abs(forward.Z - 1f) < 1e-3f, $"It tipped out of the picture: forward is {forward}.");
        }

        [Fact]
        public void A_2D_ball_rolls_down_a_slope_turning_about_z()
        {
            Ground2D(tilt: -0.3f);
            var ball = new GameObject("Ball");
            ball.Transform.Position = new Vector3(0f, 1f, 0f);
            ball.AddComponent<CircleCollider2D>();
            Rigidbody2D body = ball.AddComponent<Rigidbody2D>();

            Run(120);

            Assert.True(ball.Transform.Position.X > 1f, "It should roll down the slope, to the right.");
            Assert.True(body.AngularVelocity2D < -0.5f, $"Rolling right, it turns clockwise: {body.AngularVelocity2D}.");
            Assert.Equal(0f, -body.AngularVelocity.X, 0.001f);
            Assert.Equal(0f, -ball.Transform.Position.Z, 0.001f);
        }

        [Fact]
        public void Two_2D_shapes_meet_even_a_little_apart_in_depth()
        {
            Ground2D();
            var ball = new GameObject("Ball");
            ball.Transform.Position = new Vector3(0f, 3f, -0.3f);
            ball.AddComponent<CircleCollider2D>();
            ball.AddComponent<Rigidbody2D>();

            Run(180);

            Assert.Equal(0.5f, ball.Transform.Position.Y, 0.05f);
        }

        [Fact]
        public void A_2D_capsule_stands_on_the_ground_by_its_rounded_end()
        {
            Ground2D();
            var player = new GameObject("Player");
            player.Transform.Position = new Vector3(0f, 3f, 0f);
            player.AddComponent<CapsuleCollider2D>();
            Rigidbody2D body = player.AddComponent<Rigidbody2D>();
            body.LockRotation = Axes.Z;

            Run(180);

            Assert.Equal(1f, player.Transform.Position.Y, 0.05f);
            Assert.Equal(Quaternion.Identity, player.Transform.Rotation);
        }

        [Fact]
        public void A_2D_raycast_finds_what_it_crosses_in_the_plane()
        {
            GameObject ground = Ground2D();
            Run(2);

            Assert.True(Scene.Active.Physics.Raycast(new Vector2(3f, 5f), -Vector2.UnitY, 20f, out RaycastHit hit));
            Assert.Same(ground, hit.GameObject);
            Assert.Equal(5f, hit.Distance, 0.01f);
            Assert.False(Scene.Active.Physics.Raycast(new Vector2(3f, 5f), Vector2.UnitY, 20f, out _));
        }

        private static OneWayPlatform Ledge(float y = 0f)
        {
            var ledge = new GameObject("Ledge");
            ledge.Transform.Position = new Vector3(0f, y, 0f);
            ledge.AddComponent<BoxCollider2D>().Size = new Vector2(6f, 0.5f);
            return ledge.AddComponent<OneWayPlatform>();
        }

        private static Rigidbody2D Ball(Vector3 at)
        {
            var ball = new GameObject("Ball");
            ball.Transform.Position = at;
            ball.AddComponent<CircleCollider2D>().Radius = 0.25f;
            Rigidbody2D body = ball.AddComponent<Rigidbody2D>();
            body.LockRotation = Axes.Z;
            return body;
        }

        [Fact]
        public void Things_land_on_a_one_way_platform_and_jump_up_through_it_from_below()
        {
            Ground2D(-4f);
            Ledge();
            Rigidbody2D dropped = Ball(new Vector3(-1f, 3f, 0f));
            Rigidbody2D thrown = Ball(new Vector3(1f, -2f, 0f));
            thrown.Velocity2D = new Vector2(0f, 9f);

            GameLoop loop = Run(240);

            // Both end up on top of it (its top is at 0.25; the balls' middles a radius above).
            Assert.Equal(0.5f, dropped.Transform.Position.Y, 0.05f);
            Assert.Equal(0.5f, thrown.Transform.Position.Y, 0.05f);

            // Let through, the dropped one falls to the ground below; the other stays.
            dropped.GameObject.Scene.FindComponent<OneWayPlatform>()!.LetThrough(dropped.GameObject);
            RunFrames(loop, 120);
            Assert.Equal(-3.75f, dropped.Transform.Position.Y, 0.05f);
            Assert.Equal(0.5f, thrown.Transform.Position.Y, 0.05f);
        }

        [Fact]
        public void A_one_way_platform_turned_upside_down_holds_things_up_from_below_only()
        {
            OneWayPlatform ledge = Ledge();
            ledge.Transform.Rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI);
            Rigidbody2D dropped = Ball(new Vector3(0f, 3f, 0f));

            Run(120);

            Assert.True(dropped.Transform.Position.Y < -2f, $"It should fall through what's now its underside: {dropped.Transform.Position.Y}");
        }

        [Fact]
        public void A_tilemap_collider_joins_solid_tiles_into_few_boxes_and_things_land_on_them_but_not_passable_ones()
        {
            var level = new GameObject("Level");
            Rendering.Tilemap tilemap = level.AddComponent<Rendering.Tilemap>();
            tilemap.Tiles = new Rendering.TileSet { Texture = new Rendering.Texture(32, 16, new byte[32 * 16 * 4]), TileSize = new Vector2(16f), PassableTiles = [1] };
            // A floor three high, a step on it, and grass (passable) on the far end.
            tilemap.Fill(-5, -3, 5, -1, 0);
            tilemap.Fill(-5, 0, -4, 0, 0);
            tilemap.Fill(3, 0, 5, 0, 1);
            TilemapCollider2D collider = level.AddComponent<TilemapCollider2D>();

            List<(int X, int Y, int Width, int Height)> boxes = collider.Boxes();
            Assert.Equal(2, boxes.Count);
            Assert.Contains((-5, -3, 11, 3), boxes);
            Assert.Contains((-5, 0, 2, 1), boxes);

            Rigidbody2D onFloor = Ball(new Vector3(0.5f, 3f, 0f));
            Rigidbody2D onGrass = Ball(new Vector3(4.5f, 3f, 0f));
            Rigidbody2D onStep = Ball(new Vector3(-4.5f, 3f, 0f));
            GameLoop loop = Run(150);

            Assert.Equal(0.25f, onFloor.Transform.Position.Y, 0.05f);
            Assert.Equal(0.25f, onGrass.Transform.Position.Y, 0.05f);
            Assert.Equal(1.25f, onStep.Transform.Position.Y, 0.05f);

            // Painted away under it, it falls.
            tilemap.Fill(0, -3, 1, -1, -1);
            RunFrames(loop, 120);
            Assert.True(onFloor.Transform.Position.Y < -5f, $"It should fall through the hole: {onFloor.Transform.Position.Y}");
        }

        /// <summary>A character that falls, jumps when told, and moves each physics step.</summary>
        private sealed class Jumper : Component
        {
            public bool Jump;

            protected internal override void FixedUpdate()
            {
                CharacterController controller = GetComponent<CharacterController>()!;
                Vector3 velocity = controller.Velocity;
                velocity.Y = controller.IsGrounded && !Jump ? -1f : velocity.Y - 20f * Time.FixedDeltaTime;
                if (Jump)
                {
                    velocity.Y = 12f;
                    Jump = false;
                }

                controller.Velocity = velocity;
                controller.Move(Time.FixedDeltaTime);
            }
        }

        [Fact]
        public void A_character_jumps_up_through_a_one_way_platform_and_stands_on_it()
        {
            Ground2D(-3f);
            Ledge();
            var player = new GameObject("Player");
            player.Transform.Position = new Vector3(0f, -3f, 0f);
            CharacterController controller = player.AddComponent<CharacterController>();
            controller.Radius = 0.3f;
            controller.Height = 1f;
            Jumper jumper = player.AddComponent<Jumper>();

            GameLoop loop = Run(30);
            Assert.True(controller.IsGrounded);
            jumper.Jump = true;
            RunFrames(loop, 120);

            // Its feet on the ledge's top.
            Assert.Equal(0.25f, player.Transform.Position.Y, 0.08f);
            Assert.True(controller.IsGrounded);

            player.Scene.FindComponent<OneWayPlatform>()!.LetThrough(player);
            RunFrames(loop, 90);
            Assert.Equal(-3f, player.Transform.Position.Y, 0.08f);
        }
    }
}
