using Vertex.Networking;

namespace Vertex.Tests
{
    /// <summary>Events sent with <see cref="NetworkScene.SendEvent"/>, and which components they reach.</summary>
    public class NetworkEventTests : EngineTest
    {
        private sealed class Listener : Component
        {
            public readonly List<string> Heard = new();

            protected internal override void OnNetworkEvent(NetworkEvent networkEvent) => Heard.Add(networkEvent.Name);
        }

        private sealed class LateListener : Component
        {
            public readonly List<string> Heard = new();

            protected internal override void OnNetworkEvent(NetworkEvent networkEvent) => Heard.Add(networkEvent.Name);
        }

        private sealed class Deaf : Component
        {
        }

        private sealed class SenderListener : Component
        {
            public readonly List<PeerId> Senders = new();

            protected internal override void OnNetworkEvent(NetworkEvent networkEvent) => Senders.Add(networkEvent.Sender);
        }

        [Fact]
        public void An_event_about_no_object_reaches_every_component_that_listens_and_only_enabled_ones()
        {
            Listener top = new GameObject("Top").AddComponent<Listener>();
            var parent = new GameObject("Parent");
            parent.AddComponent<Deaf>();
            var child = new GameObject("Child");
            child.Transform.Parent = parent.Transform;
            Listener under = child.AddComponent<Listener>();
            Listener off = new GameObject("Off").AddComponent<Listener>();
            off.Enabled = false;
            Scene.Active.ApplyChanges();

            NetworkScene.SendEvent("Round Over", null, NetworkTarget.Everyone);
            Assert.Equal(["Round Over"], top.Heard);
            Assert.Equal(["Round Over"], under.Heard);
            Assert.Empty(off.Heard);

            // A kind of listener the scene hadn't had until now hears the next one too.
            LateListener late = new GameObject("Late").AddComponent<LateListener>();
            Scene.Active.ApplyChanges();
            NetworkScene.SendEvent("Boss Down", null, NetworkTarget.Everyone);
            Assert.Equal(["Boss Down"], late.Heard);
            Assert.Equal(["Round Over", "Boss Down"], top.Heard);
        }

        [Fact]
        public void An_event_says_which_machine_sent_it_this_one_for_its_own_and_the_peer_for_one_that_arrives()
        {
            SenderListener listener = new GameObject("Listener").AddComponent<SenderListener>();
            Scene.Active.ApplyChanges();
            var transport = new FakeTransport();
            NetworkScene.Listen();
            Network.Start(transport);
            try
            {
                transport.Start();
                transport.Join(new PeerId(2));

                // Sent from here: it's this machine's.
                NetworkScene.SendEvent("Wave Over", null, NetworkTarget.Everyone);
                Assert.Equal([new PeerId(1)], listener.Senders);

                // The same, arriving from the other player: theirs, whatever name it carries.
                byte[] sent = Assert.Single(transport.Sent, s => s.Data[0] == 0xE3).Data;
                transport.Receive(new PeerId(2), sent);
                Assert.Equal([new PeerId(1), new PeerId(2)], listener.Senders);
            }
            finally
            {
                Network.Stop();
            }
        }
    }
}
