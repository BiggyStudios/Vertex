using System.Buffers.Binary;
using System.Numerics;

using Vertex.Networking;

namespace Vertex.Tests
{
    /// <summary>
    /// Another player's copy of something moving: it plays the owner's updates back a moment behind, so it glides
    /// steadily however unevenly they arrive, and the owner sends its things' moves together, a few times a second.
    /// </summary>
    public class NetworkTransformTests : EngineTest
    {
        private static readonly PeerId Them = new(2);
        private const double Frame = 1.0 / 60.0;

        private readonly FakeTransport _transport = new();
        private readonly GameLoop _loop;

        public NetworkTransformTests()
        {
            Network.Start(_transport);
            NetworkScene.Listen();
            _transport.Start();
            _transport.Join(Them);
            _loop = new GameLoop(new EmptyGame());
            _loop.Load();
        }

        /// <summary>A copy of an object of theirs, numbered <paramref name="id"/>.</summary>
        private NetworkTransform Copy(uint id, float sendRate = 20f)
        {
            var gameObject = new GameObject("Copy");
            NetworkObject networked = gameObject.AddComponent<NetworkObject>();
            networked.NetworkId = id;
            networked.Owner = Them;
            NetworkTransform copy = gameObject.AddComponent<NetworkTransform>();
            copy.SendRate = sendRate;
            RunFrames(_loop, 1);
            return copy;
        }

        /// <summary>Their message saying where object <paramref name="id"/> was at <paramref name="time"/> on their clock.</summary>
        private static byte[] Moves(double time, uint id, Vector3 position)
        {
            var message = new byte[11 + 32];
            message[0] = 0xE8;
            BinaryPrimitives.WriteDoubleLittleEndian(message.AsSpan(1), time);
            BinaryPrimitives.WriteUInt16LittleEndian(message.AsSpan(9), 1);
            BinaryPrimitives.WriteUInt32LittleEndian(message.AsSpan(11), id);
            BinaryPrimitives.WriteSingleLittleEndian(message.AsSpan(15), position.X);
            BinaryPrimitives.WriteSingleLittleEndian(message.AsSpan(19), position.Y);
            BinaryPrimitives.WriteSingleLittleEndian(message.AsSpan(23), position.Z);
            BinaryPrimitives.WriteSingleLittleEndian(message.AsSpan(39), 1f);
            return message;
        }

        /// <summary>
        /// Plays <paramref name="frames"/> frames of their object moving along <paramref name="path"/> (seconds to where),
        /// sent 20 times a second, each message taking a base trip plus <paramref name="lateness"/> to arrive. Returns
        /// where the copy was each frame.
        /// </summary>
        private List<Vector3> Play(NetworkTransform copy, uint id, int frames, Func<double, Vector3> path, Func<int, double> lateness,
            Func<double, bool>? sends = null)
        {
            // Their clock reads 1000 s ahead of ours; messages take 80 ms at best.
            const double ahead = 1000, trip = 0.08;
            var inFlight = new List<(double Arrives, byte[] Data)>();
            var shown = new List<Vector3>();
            double start = NetworkScene.Now;
            int sent = 0;
            for (int frame = 0; frame < frames; frame++)
            {
                double now = NetworkScene.Now - start;

                // Their sends due by now, on their 1/20 s steps.
                while (sent * 0.05 <= now)
                {
                    double at = sent * 0.05;
                    if (sends?.Invoke(at) ?? true) inFlight.Add((at + trip + lateness(sent), Moves(at + ahead, id, path(at))));
                    sent++;
                }

                foreach ((double arrives, byte[] data) in inFlight.Where(m => m.Arrives <= now).ToList())
                {
                    _transport.Receive(Them, data);
                    inFlight.Remove((arrives, data));
                }

                RunFrames(_loop, 1, Frame);
                shown.Add(copy.Transform.WorldPosition);
            }

            return shown;
        }

        [Fact]
        public void A_copy_of_something_moving_steadily_moves_steadily_however_unevenly_its_updates_arrive()
        {
            NetworkTransform copy = Copy(7);
            var random = new Random(3);
            const float speed = 10f;
            List<Vector3> shown = Play(copy, 7, 300, t => new Vector3(speed * (float)t, 0f, 0f), _ => random.NextDouble() * 0.04);

            // Gliding at its speed every frame: updates up to 40 ms late, in any order, make no bumps.
            List<float> steps = shown.Skip(120).Zip(shown.Skip(121), (a, b) => b.X - a.X).ToList();
            Assert.True(steps.Min() > steps.Max() * 0.8f, $"Steps from {steps.Min()} to {steps.Max()}");
            Assert.InRange(steps.Average() / (float)Frame, speed * 0.95f, speed * 1.05f);

            // About a trip and a bit behind where it really is: no more than a quarter of a second.
            float really = speed * (float)(300 * Frame);
            Assert.InRange(shown[^1].X, really - speed * 0.25f, really);
        }

        [Fact]
        public void A_copy_goes_straight_to_where_something_jumped_to_and_doesnt_carry_on_after()
        {
            NetworkTransform copy = Copy(8);
            List<Vector3> shown = Play(copy, 8, 120, t => new Vector3(t < 0.5 ? 0f : 80f, 0f, 0f), _ => 0);

            Assert.DoesNotContain(shown, p => p.X > 0.01f && p.X < 79.99f);
            Assert.Equal(80f, shown[^1].X, 0.01f);
        }

        [Fact]
        public void When_updates_stop_coming_for_a_while_a_copy_carries_on_then_glides_back_without_jumping()
        {
            NetworkTransform copy = Copy(9);
            const float speed = 6f;

            // It stops at 1 s, but nothing gets through from 0.9 s to 1.4 s, so the copy guesses it carried on.
            Vector3 Path(double t) => new(speed * (float)Math.Min(t, 1.0), 0f, 0f);
            List<Vector3> shown = Play(copy, 9, 150, Path, _ => 0, t => t < 0.9 || t > 1.4);

            float furthest = shown.Max(p => p.X);
            Assert.True(furthest > speed + 0.1f, "It should carry on a little while updates are missing");
            Assert.True(furthest < speed + speed * NetworkTransform.MostGuess + 0.05f, $"It carried on to {furthest}, too far");

            List<float> steps = shown.Zip(shown.Skip(1), (a, b) => MathF.Abs(b.X - a.X)).ToList();
            Assert.True(steps.Max() < speed * (float)Frame * 2.5f, $"It jumped {steps.Max()} in a frame");
            Assert.Equal(speed, shown[^1].X, 0.05f);
        }

        [Fact]
        public void When_the_line_gets_far_slower_a_copy_soon_moves_steadily_again_instead_of_guessing_for_good()
        {
            NetworkTransform copy = Copy(10);

            // Back and forth, each way half a second, so a copy that guesses on overshoots at each turn. From 3 s on,
            // every message takes 0.7 s longer.
            const float speed = 6f;
            static float At(double t) => speed * (float)Math.Abs(t % 1.0 - 0.5);
            List<Vector3> shown = Play(copy, 10, 600, t => new Vector3(At(t), 0f, 0f), sent => sent * 0.05 > 3 ? 0.7 : 0);

            Assert.All(shown.Skip(300), p => Assert.InRange(p.X, -0.1f, speed * 0.5f + 0.1f));
            Assert.True(shown.Skip(300).Min(p => p.X) < 0.5f && shown.Skip(300).Max(p => p.X) > speed * 0.5f - 0.5f, "It should still go all the way both ways");
            List<float> steps = shown.Skip(300).Zip(shown.Skip(301), (a, b) => MathF.Abs(b.X - a.X)).ToList();
            Assert.True(steps.Max() < speed * (float)Frame * 1.3f, $"It jumped {steps.Max()} in a frame");
        }

        [Fact]
        public void A_characters_copy_never_guesses_its_way_through_the_floor_or_a_wall()
        {
            var floor = new GameObject("Floor");
            floor.Transform.Position = new Vector3(0f, -0.5f, 0f);
            floor.AddComponent<Vertex.Physics.BoxCollider>().Size = new Vector3(60f, 1f, 60f);
            var wall = new GameObject("Wall");
            wall.Transform.Position = new Vector3(5f, 2f, 0f);
            wall.AddComponent<Vertex.Physics.BoxCollider>().Size = new Vector3(1f, 4f, 10f);
            NetworkTransform copy = Copy(11);
            float radius = copy.GameObject.AddComponent<Vertex.Physics.CharacterController>().Radius;
            copy.GameObject.RemoveComponent(copy);
            copy = copy.GameObject.AddComponent<NetworkTransform>();

            // Falling and running at the wall, landing and stopping at it at 1 s; nothing gets through from just before till 1.6 s.
            Vector3 Path(double t)
            {
                float left = (float)Math.Max(1.0 - t, 0.0);
                return new Vector3(4.5f - radius - 6f * left, 8f * left, 0f);
            }

            List<Vector3> shown = Play(copy, 11, 150, Path, _ => 0, t => t < 0.96 || t > 1.6);
            Assert.True(shown.Min(p => p.Y) > -0.02f, $"It sank to {shown.Min(p => p.Y):0.00}");
            Assert.True(shown.Max(p => p.X) < 4.5f - radius + 0.1f, $"It went on to {shown.Max(p => p.X):0.00}, into the wall");
            Assert.Equal(0f, shown[^1].Y, 0.02f);
            Assert.Equal(4.5f - radius, shown[^1].X, 0.02f);
        }

        [Fact]
        public void The_owner_sends_all_its_things_moves_together_a_few_times_a_second()
        {
            var mine = new List<NetworkTransform>();
            for (int i = 0; i < 50; i++)
            {
                var gameObject = new GameObject($"Mine {i}");
                gameObject.AddComponent<NetworkObject>().NetworkId = 100u + (uint)i;
                NetworkTransform moves = gameObject.AddComponent<NetworkTransform>();
                moves.SendRate = 20f;
                mine.Add(moves);
            }

            RunFrames(_loop, 1);
            _transport.Sent.Clear();
            RunFrames(_loop, 60);

            // 20 times in the second, each time all 50 in two messages (no more than fit in a packet), not 1000 messages.
            List<byte[]> moveMessages = _transport.Sent.Where(s => s.Data[0] == 0xE8).Select(s => s.Data).ToList();
            Assert.InRange(moveMessages.Count, 38, 42);
            Assert.All(moveMessages, m => Assert.True(m.Length <= 1200));
            Assert.All(_transport.Sent.Where(s => s.Data[0] == 0xE8), s => Assert.Equal(SendMode.Unreliable, s.Mode));
            Assert.InRange(moveMessages.Sum(m => BinaryPrimitives.ReadUInt16LittleEndian(m.AsSpan(9))), 50 * 19, 50 * 21);
        }

        [Fact]
        public void The_round_trip_to_another_player_is_measured()
        {
            Assert.Null(Network.Ping(Them));
            _transport.Sent.Clear();
            for (int i = 0; i < 70 && !_transport.Sent.Any(s => s.Data[0] == 0xE4); i++) RunFrames(_loop, 1);
            byte[] ping = Assert.Single(_transport.Sent, s => s.Data[0] == 0xE4 && s.To == Them).Data;

            // They answer a tenth of a second later.
            RunFrames(_loop, 6);
            var pong = new byte[21];
            pong[0] = 0xE5;
            ping.AsSpan(1, 8).CopyTo(pong.AsSpan(1));
            BinaryPrimitives.WriteDoubleLittleEndian(pong.AsSpan(9), 5000.0);
            _transport.Receive(Them, pong);
            Assert.InRange(Network.Ping(Them) ?? 0, 95, 120);

            // And their pings are answered with their time back.
            _transport.Sent.Clear();
            var theirs = new byte[9];
            theirs[0] = 0xE4;
            BinaryPrimitives.WriteDoubleLittleEndian(theirs.AsSpan(1), 1234.5);
            _transport.Receive(Them, theirs);
            byte[] answer = Assert.Single(_transport.Sent, s => s.Data[0] == 0xE5).Data;
            Assert.Equal(1234.5, BinaryPrimitives.ReadDoubleLittleEndian(answer.AsSpan(1)));
        }
    }
}
