using System.Net;

using Vertex.Networking;

namespace Vertex.Tests
{
    /// <summary>A network manager finding rooms to list, and joining the one picked: what a game's lobby screen does.</summary>
    public class NetworkManagerTests : EngineTest
    {
        public override void Dispose()
        {
            Network.Stop();
            Network.RoomDetails = "";
            base.Dispose();
        }

        [Fact]
        public void Rooms_on_the_local_network_can_be_listed_and_one_picked_to_join()
        {
            var manager = new GameObject("Network").AddComponent<NetworkManager>();
            manager.Service = NetworkService.LocalNetwork;
            manager.SpawnWhenOffline = false;
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 2);

            var lists = new List<IReadOnlyList<RoomInfo>>();
            manager.RoomsFound += rooms => lists.Add(rooms);
            manager.FindRooms();
            Assert.True(manager.Searching);

            // The search takes a moment: the list comes in a frame after it's done, and nothing's joined.
            var waited = System.Diagnostics.Stopwatch.StartNew();
            while (manager.Searching && waited.Elapsed.TotalSeconds < 6)
            {
                RunFrames(loop, 1);
                Thread.Sleep(20);
            }

            Assert.False(manager.Searching);
            Assert.Single(lists);
            Assert.Same(manager.Rooms, lists[0]);
            Assert.Null(Network.Transport);

            // Picking one joins it the local network's way.
            var room = new RoomInfo("Kitchen", 1, 4, false) { EndPoint = new IPEndPoint(IPAddress.Loopback, UdpTransport.DefaultPort + 7) };
            manager.Join(room);
            Assert.IsType<UdpTransport>(Network.Transport);
            Assert.Equal("Joining Kitchen...", manager.Status);
        }

        [Fact]
        public void A_room_on_the_local_network_is_listed_with_the_line_its_host_gives_about_it()
        {
            Network.RoomDetails = "Run started: zone 3 of 8";
            Network.Start(UdpTransport.Host(UdpTransport.DefaultPort + 3, new RoomSettings("Kitchen", "", 4)));

            RoomInfo kitchen = Assert.Single(Search(), room => room.Name == "Kitchen");
            Assert.Equal("Run started: zone 3 of 8", kitchen.Details);
            Assert.Equal(4, kitchen.MaxPlayers);

            // Changed while hosting, the next search hears the new line.
            Network.RoomDetails = "On the island";
            Assert.Equal("On the island", Assert.Single(Search(), room => room.Name == "Kitchen").Details);
        }

        [Fact]
        public void Steam_invites_are_kept_one_per_friend_newest_first_and_accepting_one_asks_the_game_to_join_its_room()
        {
            var manager = new GameObject("Network").AddComponent<NetworkManager>();
            var shown = new List<SteamInvite>();
            var joins = new List<ulong>();
            manager.InviteReceived += shown.Add;
            manager.JoinRequested += joins.Add;

            manager.ReceiveInvite(new SteamInvite(1, "Sam", 100, 0f));
            manager.ReceiveInvite(new SteamInvite(2, "Alex", 200, 1f));
            Assert.Equal(["Alex", "Sam"], manager.Invites.Select(i => i.FromName));
            Assert.Equal(2, shown.Count);

            // Sam asking again (into a new room) replaces their first invite.
            manager.ReceiveInvite(new SteamInvite(1, "Sam", 300, 2f));
            Assert.Equal([300UL, 200UL], manager.Invites.Select(i => i.LobbyId));

            // Declining forgets it; accepting asks the game to join, and forgets it too.
            manager.DeclineInvite(manager.Invites[1]);
            SteamInvite sam = Assert.Single(manager.Invites);
            manager.AcceptInvite(sam);
            Assert.Equal([300UL], joins);
            Assert.Empty(manager.Invites);

            // Only the newest few are kept.
            for (ulong i = 0; i < NetworkManager.MostInvites + 3; i++) manager.ReceiveInvite(new SteamInvite(10 + i, "Friend", 1000 + i, 0f));
            Assert.Equal(NetworkManager.MostInvites, manager.Invites.Count);
            Assert.Equal(1000UL + NetworkManager.MostInvites + 2, manager.Invites[0].LobbyId);
        }

        /// <summary>Searches the local network while the host answers as it updates, as a game's frames would.</summary>
        private static IReadOnlyList<RoomInfo> Search()
        {
            Task<IReadOnlyList<RoomInfo>> search = UdpTransport.FindRoomsAsync(TimeSpan.FromSeconds(1.5));
            while (!search.IsCompleted)
            {
                Network.Transport!.Update();
                Thread.Sleep(10);
            }

            return search.Result;
        }

        [Fact]
        public void Inviting_friends_opens_nothing_outside_a_room_on_Steam()
        {
            var manager = new GameObject("Network").AddComponent<NetworkManager>();
            manager.Service = NetworkService.LocalNetwork;
            manager.SpawnWhenOffline = false;
            manager.FriendsOnly = true;
            var loop = new GameLoop(new EmptyGame());
            loop.Load();
            RunFrames(loop, 2);

            Assert.False(manager.CanInvite);
            Assert.False(manager.InviteFriends());

            // Hosting on the local network: still no Steam room to invite into, and friends-only changes nothing there.
            manager.Port = UdpTransport.DefaultPort + 9;
            manager.Host();
            Assert.IsType<UdpTransport>(Network.Transport);
            Assert.False(manager.InviteFriends());
            Assert.False(manager.InviteFriend(76561197960287930));
            Assert.Empty(manager.Friends);
            Assert.False(manager.SteamOverlayWorks);
            Assert.False(new RoomSettings("Island").FriendsOnly);
        }

        [Fact]
        public void A_start_scene_with_a_network_manager_on_Steam_gives_its_app_ID_so_Steam_starts_before_the_window()
        {
            static string Scene(string values) =>
                """{"objects": [{"name": "World", "components": [], "children": [{"name": "Network", "components": [{"type": "Vertex.Transform, Vertex", "values": {}}, {"type": "Vertex.Networking.NetworkManager, Vertex", "values": {"""
                + values + "}}]}]}]}";

            Assert.Equal(1234, NetworkManager.SteamAppIn(Scene("\"Service\": \"Steam\", \"SteamAppId\": 1234")));
            Assert.Equal(480, NetworkManager.SteamAppIn(Scene("\"MaxPlayers\": 4")));
            Assert.Equal(0, NetworkManager.SteamAppIn(Scene("\"Service\": \"LocalNetwork\", \"SteamAppId\": 1234")));
            Assert.Equal(0, NetworkManager.SteamAppIn("""{"objects": [{"name": "Lonely", "components": [{"type": "Vertex.Light, Vertex", "values": {}}]}]}"""));
            Assert.Equal(0, NetworkManager.SteamAppIn("{ not a scene"));
        }

        [Fact]
        public void Preparing_Steams_overlay_switches_its_Vulkan_layer_on_and_keeps_an_app_ID_Steam_gave()
        {
            string? layer = Environment.GetEnvironmentVariable(SteamTransport.OverlayLayerSwitch);
            string? app = Environment.GetEnvironmentVariable("SteamAppId"), game = Environment.GetEnvironmentVariable("SteamGameId");
            try
            {
                Environment.SetEnvironmentVariable("SteamAppId", null);
                Environment.SetEnvironmentVariable("SteamGameId", "1234");
                NetworkManager.PrepareSteamOverlay(480);
                Assert.Equal("1", Environment.GetEnvironmentVariable(SteamTransport.OverlayLayerSwitch));
                Assert.Equal("480", Environment.GetEnvironmentVariable("SteamAppId"));
                Assert.Equal("1234", Environment.GetEnvironmentVariable("SteamGameId"));
            }
            finally
            {
                Environment.SetEnvironmentVariable(SteamTransport.OverlayLayerSwitch, layer);
                Environment.SetEnvironmentVariable("SteamAppId", app);
                Environment.SetEnvironmentVariable("SteamGameId", game);
            }
        }
    }
}
