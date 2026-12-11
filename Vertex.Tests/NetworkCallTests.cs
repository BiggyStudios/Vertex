using System.Buffers.Binary;
using System.Numerics;
using System.Text;

using Vertex.Networking;
using Vertex.Physics;

namespace Vertex.Tests
{
    /// <summary>A component with a method other machines can call.</summary>
    internal sealed class Door : Component
    {
        public readonly List<string> Heard = new();
        public PeerId By = new(99);

        [Rpc]
        private void Open(float speed, Vector3 at, Door who, DoorKind kind)
        {
            Heard.Add($"{speed} {at.X},{at.Y},{at.Z} {who.GameObject.Name} {kind}");
            By = NetworkScene.RpcSender;
        }

        public void Unmarked(float speed) => Heard.Add("unmarked");

        public void CallOpen(NetworkTarget to, float speed) => Rpc(nameof(Open), to, speed, new Vector3(1f, 2f, 3f), this, DoorKind.Sliding);
    }

    internal enum DoorKind { Swinging, Sliding }

    /// <summary>A component with variables kept the same on every machine.</summary>
    internal sealed class Health : Component
    {
        [Synced(Changed = nameof(Hurt))]
        public float Value { get; set; } = 100f;

        [Synced]
        public string Label = "";

        public readonly List<float> Before = new();

        private void Hurt(float before) => Before.Add(before);
    }

    /// <summary>RPCs, synced variables and lag compensation.</summary>
    public class NetworkCallTests : EngineTest
    {
        private static readonly PeerId Them = new(2);

        private readonly FakeTransport _transport = new();
        private readonly GameLoop _loop;
        private readonly List<LogEntry> _logged = new();

        public NetworkCallTests()
        {
            _loop = new GameLoop(new EmptyGame());
            _loop.Load();
            Log.Written += _logged.Add;
        }

        public override void Dispose()
        {
            Log.Written -= _logged.Add;
            base.Dispose();
        }

        private void Connect()
        {
            Network.Start(_transport);
            NetworkScene.Listen();
            _transport.Start();
            _transport.Join(Them);
        }

        private static GameObject Networked(string name, uint id, PeerId owner)
        {
            var gameObject = new GameObject(name);
            NetworkObject networked = gameObject.AddComponent<NetworkObject>();
            networked.NetworkId = id;
            networked.Owner = owner;
            return gameObject;
        }

        // ---------------------------------------------------------------- RPCs

        [Fact]
        public void An_rpc_runs_on_the_same_component_on_the_machines_its_for()
        {
            GameObject house = Networked("House", 40, default);
            var hall = new GameObject("Hall");
            hall.Transform.Parent = house.Transform;
            hall.AddComponent<Door>();
            Door back = hall.AddComponent<Door>();
            RunFrames(_loop, 1);

            // Alone, a call for everyone runs here, and one for the others doesn't.
            back.CallOpen(NetworkTarget.Everyone, 2f);
            Assert.Equal("2 1,2,3 Hall Sliding", Assert.Single(back.Heard));
            back.CallOpen(NetworkTarget.Others, 3f);
            Assert.Single(back.Heard);

            // Online, a call for the others goes out, and runs where it arrives: on the second door, not the first.
            Connect();
            _transport.Sent.Clear();
            back.Heard.Clear();
            back.CallOpen(NetworkTarget.Others, 5f);
            Assert.Empty(back.Heard);
            byte[] sent = Assert.Single(_transport.Sent, s => s.Data[0] == 0xE6).Data;

            _transport.Receive(Them, sent);
            Assert.Equal("5 1,2,3 Hall Sliding", Assert.Single(back.Heard));
            Assert.Empty(hall.GetComponents<Door>().First().Heard);
            Assert.Equal(Them, back.By);
        }

        [Fact]
        public void Only_methods_marked_as_rpcs_can_be_called_from_another_machine()
        {
            GameObject house = Networked("House", 41, default);
            Door door = house.AddComponent<Door>();
            RunFrames(_loop, 1);
            Connect();

            Assert.Throws<ArgumentException>(() => NetworkScene.Rpc(door, nameof(Door.Unmarked), NetworkTarget.Everyone, 1f));
            Assert.Throws<ArgumentException>(() => NetworkScene.Rpc(door, "Open", NetworkTarget.Everyone, 1f));

            // Another machine asking for a method that isn't an RPC gets nothing run.
            _transport.Sent.Clear();
            door.CallOpen(NetworkTarget.Others, 1f);
            byte[] sent = Assert.Single(_transport.Sent, s => s.Data[0] == 0xE6).Data;
            byte[] open = Encoding.UTF8.GetBytes("Open");
            int at = sent.AsSpan().IndexOf(open);
            byte[] asking = sent.ToArray();
            Encoding.UTF8.GetBytes("Shut").CopyTo(asking, at);
            _transport.Receive(Them, asking);
            Assert.Empty(door.Heard);
            Assert.Contains(_logged, e => e.Message.Contains("isn't an RPC"));
        }

        [Fact]
        public void An_rpc_needs_a_network_object()
        {
            Door door = new GameObject("Shed").AddComponent<Door>();
            Assert.Throws<InvalidOperationException>(() => door.CallOpen(NetworkTarget.Everyone, 1f));
        }

        // ---------------------------------------------------------------- Synced variables

        private static byte[] Said(uint id, int member, object value)
        {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream, Encoding.UTF8);
            writer.Write((byte)0xE7);
            writer.Write((ushort)1);
            writer.Write(id);
            writer.Write((byte)1);
            writer.Write(NetworkObject.TypeKey(typeof(Health)));
            writer.Write((byte)0);
            writer.Write((byte)member);
            NetworkValues.Write(writer, value);
            writer.Flush();
            return stream.ToArray();
        }

        // Health's synced variables by name: Label, then Value.
        private const int LabelMember = 0, ValueMember = 1;

        [Fact]
        public void The_owners_synced_variables_go_out_when_they_change_and_to_whoever_joins()
        {
            Connect();
            Health health = Networked("Crate", 50, default).AddComponent<Health>();
            RunFrames(_loop, 3);

            // Both at first, then nothing while nothing changes.
            List<byte[]> said = _transport.Sent.Where(s => s.Data[0] == 0xE7).Select(s => s.Data).ToList();
            byte[] first = Assert.Single(said);
            _transport.Sent.Clear();
            RunFrames(_loop, 10);
            Assert.DoesNotContain(_transport.Sent, s => s.Data[0] == 0xE7);

            // A change goes out once, by itself, reliably.
            health.Value = 80f;
            RunFrames(_loop, 10);
            (_, byte[] change, SendMode mode) = Assert.Single(_transport.Sent, s => s.Data[0] == 0xE7);
            Assert.Equal(SendMode.Reliable, mode);
            Assert.True(change.Length < first.Length);

            // Someone joining gets all of them.
            _transport.Sent.Clear();
            _transport.Join(new PeerId(3));
            Assert.Single(_transport.Sent, s => s.Data[0] == 0xE7 && s.To == new PeerId(3));
        }

        [Fact]
        public void Another_machines_word_sets_its_synced_variables_here()
        {
            Connect();
            Health health = Networked("Crate", 51, Them).AddComponent<Health>();
            RunFrames(_loop, 1);

            _transport.Receive(Them, Said(51, ValueMember, 75f));
            _transport.Receive(Them, Said(51, LabelMember, "Cracked"));
            Assert.Equal(75f, health.Value);
            Assert.Equal("Cracked", health.Label);
            Assert.Equal(new[] { 100f }, health.Before);

            // Nobody else's word counts.
            _transport.Join(new PeerId(3));
            _transport.Receive(new PeerId(3), Said(51, ValueMember, 1f));
            Assert.Equal(75f, health.Value);
        }

        [Fact]
        public void A_guess_at_another_machines_synced_variable_stands_till_the_owner_says_otherwise_or_goes_back()
        {
            Connect();
            Health health = Networked("Crate", 52, Them).AddComponent<Health>();
            RunFrames(_loop, 1);
            _transport.Receive(Them, Said(52, ValueMember, 75f));

            // A guess the owner backs up stays, with nothing more to tell.
            health.Value = 40f;
            RunFrames(_loop, 10);
            _transport.Receive(Them, Said(52, ValueMember, 40f));
            RunFrames(_loop, 120);
            Assert.Equal(40f, health.Value);
            Assert.Equal(new[] { 100f }, health.Before);

            // One it doesn't goes back after a moment.
            health.Value = 10f;
            RunFrames(_loop, 20);
            Assert.Equal(10f, health.Value);
            RunFrames(_loop, 60);
            Assert.Equal(40f, health.Value);
            Assert.Equal(new[] { 100f, 10f }, health.Before);
        }

        [Fact]
        public void A_word_about_an_object_not_made_yet_is_kept_for_it()
        {
            Connect();
            RunFrames(_loop, 1);
            _transport.Receive(Them, Said(53, ValueMember, 33f));
            RunFrames(_loop, 5);

            Health health = Networked("Late Crate", 53, Them).AddComponent<Health>();
            RunFrames(_loop, 5);
            Assert.Equal(33f, health.Value);
        }

        // ---------------------------------------------------------------- Lag compensation

        /// <summary>Slides along X at 10 m a second.</summary>
        private sealed class Slider : Component
        {
            protected internal override void Update() => Transform.Position = new Vector3(Transform.Position.X + 10f * Time.DeltaTime, 0f, 0f);
        }

        [Fact]
        public void Rewinding_puts_this_machines_things_where_another_player_saw_them()
        {
            Connect();
            GameObject target = Networked("Target", 60, default);
            target.AddComponent<NetworkTransform>().SendRate = 20f;
            target.AddComponent<BoxCollider>().Size = Vector3.One;
            target.AddComponent<Slider>();
            RunFrames(_loop, 60);

            // Their round trip is 200 ms.
            var pong = new byte[21];
            pong[0] = 0xE5;
            BinaryPrimitives.WriteDoubleLittleEndian(pong.AsSpan(1), NetworkScene.Now - 0.2);
            BinaryPrimitives.WriteDoubleLittleEndian(pong.AsSpan(9), 0.0);
            BinaryPrimitives.WriteSingleLittleEndian(pong.AsSpan(17), 0.03f);
            _transport.Receive(Them, pong);

            NetworkTransform moves = target.GetComponent<NetworkTransform>()!;
            float behind = LagCompensation.Behind(Them, moves);
            Assert.Equal(0.2f + 0.05f + 0.03f, behind, 0.01f);

            // On their screen it was 2.8 m back: a shot there misses it now, and hits it rewound.
            float now = target.Transform.WorldPosition.X;
            (Vector3 seen, _) = LagCompensation.SeenBy(moves, Them);
            Assert.Equal(now - 10f * behind, seen.X, 0.15f);

            PhysicsWorld physics = Scene.Active.Physics;
            Vector3 above = new(seen.X, 5f, 0f);
            Assert.False(physics.Raycast(above, -Vector3.UnitY, 10f, out _));
            using (LagCompensation.Rewound rewound = LagCompensation.Rewind(Them))
            {
                Assert.Equal(1, rewound.Bodies);
                Assert.True(physics.Raycast(above, -Vector3.UnitY, 10f, out RaycastHit hit));
                Assert.Same(target, hit.Collider.GameObject);
                Assert.Equal(now, target.Transform.WorldPosition.X);
            }

            Assert.False(physics.Raycast(above, -Vector3.UnitY, 10f, out _));
            Assert.True(physics.Raycast(new Vector3(now, 5f, 0f), -Vector3.UnitY, 10f, out _));

            // Never further back than MostRewind.
            BinaryPrimitives.WriteDoubleLittleEndian(pong.AsSpan(1), NetworkScene.Now - 3.0);
            for (int i = 0; i < 20; i++) _transport.Receive(Them, pong);
            Assert.Equal(LagCompensation.MostRewind, LagCompensation.Behind(Them, moves));
        }
    }
}
