using System.Numerics;

namespace Vertex.Networking
{
    /// <summary>How a <see cref="NetworkManager"/> finds other players.</summary>
    public enum NetworkService
    {
        /// <summary>Through Steam, anywhere in the world (Steam must be running).</summary>
        Steam,

        /// <summary>On this network (or this PC, for trying it with two copies), with no Steam needed.</summary>
        LocalNetwork
    }

    /// <summary>What a <see cref="NetworkManager"/> does when the game starts.</summary>
    public enum ConnectOnStart
    {
        /// <summary>Nothing: a script connects (Quick Match, Host Game, Join Game nodes).</summary>
        Nothing,

        /// <summary>Joins a game that has room, or hosts one if there's none.</summary>
        QuickMatch,

        Host
    }

    /// <summary>
    /// Runs a network game: connects through Steam or the local network, and gives each player their own copy of
    /// <see cref="PlayerPrefab"/>, owned by them, at a <see cref="SpawnPoint"/>. Put one in the scene; visual scripts
    /// connect with Quick Match, Host Game or Join Game, and talk with Send Network Event.
    /// <para>
    /// Steam uses <see cref="SteamAppId"/>: 480 is Valve's Spacewar app, which anyone can use to try things out. Rooms are
    /// tagged with <see cref="GameTag"/>, so only this game's are found among everything else testing with it.
    /// </para>
    /// </summary>
    public sealed class NetworkManager : Component
    {
        [Header("Connection")]
        public NetworkService Service { get; set; } = NetworkService.Steam;

        /// <summary>The Steam app the game runs as. 480 (Spacewar) is free for anyone to test with; a released game needs its own.</summary>
        public int SteamAppId { get; set; } = 480;

        /// <summary>Marks this game's rooms, so it only finds its own among every other game using the same Steam app.</summary>
        public string GameTag { get; set; } = "vertex-game";

        /// <summary>What a room this machine hosts is called. Left empty, a Steam room is named after its host ("Sam's room").</summary>
        public string RoomName { get; set; } = "Vertex Game";

        /// <summary>The most players in a room: 2 for a duel.</summary>
        public int MaxPlayers { get; set; } = 2;

        /// <summary>
        /// A room hosted on Steam lets in only the host's friends, who join from Steam's friends list or an invite, and isn't
        /// listed. Changing it while hosting on Steam opens the room to everyone, or closes it to friends, there and then.
        /// </summary>
        public bool FriendsOnly
        {
            get => _friendsOnly;
            set
            {
                _friendsOnly = value;
                if (_steam != null) _steam.FriendsOnly = value;
            }
        }

        private bool _friendsOnly;

        /// <summary>The port a local network game is hosted on.</summary>
        public int Port { get; set; } = UdpTransport.DefaultPort;

        public ConnectOnStart ConnectOnStart { get; set; } = ConnectOnStart.Nothing;

        /// <summary>Each player's own object (with a <see cref="NetworkTransform"/>, so the others see it move).</summary>
        [Header("Players")]
        public Prefab? PlayerPrefab { get; set; }

        /// <summary>Gives this machine its player while it isn't connected too, to play alone (it's swapped for a networked one on connecting).</summary>
        public bool SpawnWhenOffline { get; set; } = true;

        /// <summary>
        /// Raised with a friend's Steam lobby when the player accepts an invite or picks Join Game in Steam while the game's
        /// running. With nothing listening, the manager joins it straight away; a game that opens another scene first
        /// listens, and joins with <see cref="JoinLobby"/> once it's there.
        /// </summary>
        public event Action<ulong>? JoinRequested;

        /// <summary>
        /// Raised when a Steam friend invites the player into their room while the game's running (it's added to
        /// <see cref="Invites"/> first): for showing it in the game, with a way to <see cref="AcceptInvite"/>, so the player
        /// needn't open Steam's overlay or leave the game.
        /// </summary>
        public event Action<SteamInvite>? InviteReceived;

        /// <summary>
        /// Steam invites not answered yet, newest first: one per friend (a friend inviting again replaces their last), at
        /// most <see cref="MostInvites"/>. Joining a room takes away any invite into it.
        /// </summary>
        public IReadOnlyList<SteamInvite> Invites => _invites;

        /// <summary>How many unanswered invites <see cref="Invites"/> keeps: the oldest go.</summary>
        public const int MostInvites = 8;

        private readonly List<SteamInvite> _invites = new();

        /// <summary>The network manager in the scene, if there is one.</summary>
        public static NetworkManager? Instance { get; private set; }

        /// <summary>This machine's player, once it's been made.</summary>
        public GameObject? LocalPlayer { get; private set; }

        /// <summary>How it's going, for showing: "Offline", "Looking for a game...", "In Vertex Game (2 players)".</summary>
        public string Status { get; private set; } = "Offline";

        private SteamTransport? _steam;
        private Task<IReadOnlyList<RoomInfo>>? _localSearch;

        protected internal override void Start()
        {
            Instance = this;

            // Started with -lan: the local network instead of Steam, to try a game with two copies on one PC.
            if (Environment.GetCommandLineArgs().Any(a => a.Equals("-lan", StringComparison.OrdinalIgnoreCase))) Service = NetworkService.LocalNetwork;
            NetworkScene.Listen();
            Network.SessionStarted += OnSessionStarted;
            Network.SessionEnded += OnSessionEnded;
            Network.JoinFailed += OnJoinFailed;

            // Started already connected (a scene loaded in a game), the player's made now; alone, only if it's wanted.
            if (Network.InSession || SpawnWhenOffline) SpawnLocalPlayer();
            if (ConnectOnStart == ConnectOnStart.QuickMatch) QuickMatch();
            else if (ConnectOnStart == ConnectOnStart.Host) Host();
        }

        protected internal override void OnDestroy()
        {
            Network.SessionStarted -= OnSessionStarted;
            Network.SessionEnded -= OnSessionEnded;
            Network.JoinFailed -= OnJoinFailed;
            if (Instance == this)
            {
                Instance = null;
                Leave();
            }
        }

        protected internal override void Update()
        {
            if (Network.InSession) Status = $"In {Network.RoomName} ({Network.Peers.Count + 1} player{(Network.Peers.Count == 0 ? "" : "s")})";

            // A list of the local network's rooms, found.
            if (_roomSearch is { IsCompleted: true } found)
            {
                _roomSearch = null;
                Searching = false;
                Rooms = found.IsCompletedSuccessfully ? found.Result : [];
                RoomsFound?.Invoke(Rooms);
            }

            // A search of the local network, finished: join the first room with space, or host one.
            if (_localSearch is not { IsCompleted: true } search) return;
            _localSearch = null;
            RoomInfo? room = search.IsCompletedSuccessfully ? search.Result.FirstOrDefault(Joinable) : null;
            if (room?.EndPoint is { } endPoint) Network.Start(UdpTransport.Join(endPoint.Address.ToString(), endPoint.Port));
            else Host();
        }

        private static bool Joinable(RoomInfo room) => !room.IsFull && !room.HasPassword && room.IsSameVersion;

        /// <summary>
        /// This game's rooms the last <see cref="FindRooms"/> found, through Steam or on the local network as
        /// <see cref="Service"/> says: for a list to pick from.
        /// </summary>
        public IReadOnlyList<RoomInfo> Rooms { get; private set; } = [];

        /// <summary>Looking for rooms now (see <see cref="FindRooms"/>).</summary>
        public bool Searching { get; private set; }

        /// <summary>Raised when <see cref="FindRooms"/> has found what there is.</summary>
        public event Action<IReadOnlyList<RoomInfo>>? RoomsFound;

        private Task<IReadOnlyList<RoomInfo>>? _roomSearch;

        /// <summary>
        /// Looks for this game's rooms, without joining any: <see cref="Rooms"/> fills in (and <see cref="RoomsFound"/>
        /// is raised) when they're found. For a list to join from (see <see cref="Join(RoomInfo, string)"/>).
        /// </summary>
        public void FindRooms()
        {
            Searching = true;
            if (Service == NetworkService.LocalNetwork)
            {
                _roomSearch = UdpTransport.FindRoomsAsync(TimeSpan.FromSeconds(1.5));
                return;
            }

            if (StartSteam() is not { } steam)
            {
                Searching = false;
                Rooms = [];
                RoomsFound?.Invoke(Rooms);
                return;
            }

            steam.RoomsFound -= OnRoomList;
            steam.RoomsFound += OnRoomList;
            steam.FindRooms();
        }

        private void OnRoomList(IReadOnlyList<RoomInfo> rooms)
        {
            if (_steam != null) _steam.RoomsFound -= OnRoomList;
            Searching = false;
            Rooms = rooms;
            RoomsFound?.Invoke(rooms);
        }

        /// <summary>Joins <paramref name="room"/>, one <see cref="FindRooms"/> found: a Steam lobby, or a game on the local network.</summary>
        public void Join(RoomInfo room, string password = "")
        {
            Status = $"Joining {room.Name}...";
            if (room.LobbyId != 0)
            {
                if (StartSteam() is { } steam) steam.JoinLobby(room.LobbyId, password);
                return;
            }

            if (room.EndPoint is not { } endPoint) return;
            try
            {
                Network.Start(UdpTransport.Join(endPoint.Address.ToString(), endPoint.Port, password));
            }
            catch (Exception exception)
            {
                Status = $"Couldn't join {room.Name}: {exception.Message}";
                Log.Warning(Status);
            }
        }

        /// <summary>Joins the Steam lobby <paramref name="lobbyId"/>: a friend's, from an invite or the command line.</summary>
        public void JoinLobby(ulong lobbyId)
        {
            Status = "Joining a friend's game...";
            if (StartSteam() is { } steam) steam.JoinLobby(lobbyId);
        }

        /// <summary>Hosts a room for others to join.</summary>
        public void Host()
        {
            var room = new RoomSettings(RoomName, "", Math.Max(MaxPlayers, 1)) { FriendsOnly = FriendsOnly };
            Status = "Hosting...";
            if (Service == NetworkService.LocalNetwork)
            {
                try
                {
                    Network.Start(UdpTransport.Host(Port, room));
                }
                catch (Exception exception)
                {
                    Status = $"Couldn't host: {exception.Message}";
                    Log.Warning(Status);
                }

                return;
            }

            if (StartSteam() is { } steam) steam.HostLobby(room);
        }

        /// <summary>Whether <see cref="InviteFriends"/> can open anything: we're in a room on Steam.</summary>
        public bool CanInvite => _steam is { InSession: true } && Network.Transport == _steam;

        /// <summary>
        /// Opens Steam's overlay on the list of friends to invite into the room. Returns false, opening nothing, when not
        /// in a room on Steam, or when Steam's overlay isn't working in this game (<see cref="SteamOverlayWorks"/>): then
        /// show <see cref="Friends"/> and invite with <see cref="InviteFriend"/> instead.
        /// </summary>
        public bool InviteFriends() => CanInvite && _steam!.ShowInviteDialog();

        /// <summary>Whether Steam's overlay is drawn in this game (see <see cref="PrepareSteamOverlay"/>).</summary>
        public bool SteamOverlayWorks => _steam?.OverlayWorks == true;

        /// <summary>
        /// The player's Steam friends, those playing this game first, then those online: for a game's own list to invite
        /// from. Empty without Steam.
        /// </summary>
        public IReadOnlyList<SteamFriend> Friends => _steam?.Friends() ?? [];

        /// <summary>
        /// Invites one Steam friend into the room: Steam sends them a chat message with a button to join, so it works
        /// without the overlay. Returns false when not in a room on Steam.
        /// </summary>
        public bool InviteFriend(ulong friend) => CanInvite && _steam!.InviteFriend(friend);

        /// <summary>
        /// Lets Steam's overlay (its invite list, chat, Shift+Tab) draw in a game run without Steam starting it: from a
        /// terminal, an IDE, or its own folder. Call it first thing, before the window opens, with the same app ID as
        /// <see cref="SteamAppId"/>.
        /// </summary>
        public static void PrepareSteamOverlay(int appId = 480) => SteamTransport.PrepareOverlay((uint)Math.Max(appId, 0));

        /// <summary>
        /// Connects to Steam before the window opens, as <paramref name="appId"/>, with its overlay let in
        /// (<see cref="PrepareSteamOverlay"/>): Steam's overlay only draws in a game that connected before making its
        /// graphics. A game's window does this itself when its start scene has a network manager on Steam
        /// (<see cref="SteamAppIn(string)"/>), so only a game that connects some other way needs to call it.
        /// </summary>
        public static void StartSteamEarly(int appId = 480) => SteamTransport.StartEarly((uint)Math.Max(appId, 0));

        /// <summary>
        /// The Steam app ID of the network manager in a saved scene (its file's text), if it has one on Steam; else 0. So
        /// Steam can be connected before the game's window opens.
        /// </summary>
        public static int SteamAppIn(string sceneJson)
        {
            try
            {
                using var document = System.Text.Json.JsonDocument.Parse(sceneJson);
                return SteamAppIn(document.RootElement);
            }
            catch (System.Text.Json.JsonException)
            {
                return 0;
            }
        }

        private static int SteamAppIn(System.Text.Json.JsonElement element)
        {
            if (element.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                foreach (System.Text.Json.JsonElement item in element.EnumerateArray())
                {
                    if (SteamAppIn(item) is var found and > 0) return found;
                }

                return 0;
            }

            if (element.ValueKind != System.Text.Json.JsonValueKind.Object) return 0;
            if (element.TryGetProperty("type", out var type) && type.ValueKind == System.Text.Json.JsonValueKind.String
                && type.GetString()!.StartsWith(typeof(NetworkManager).FullName + ",", StringComparison.Ordinal))
            {
                if (!element.TryGetProperty("values", out var values) || values.ValueKind != System.Text.Json.JsonValueKind.Object) return 480;
                if (values.TryGetProperty(nameof(Service), out var service) && (service.ValueKind == System.Text.Json.JsonValueKind.String ? service.GetString() != nameof(NetworkService.Steam) : service.TryGetInt32(out int kind) && kind != (int)NetworkService.Steam)) return 0;
                return values.TryGetProperty(nameof(SteamAppId), out var app) && app.TryGetInt32(out int id) ? Math.Max(id, 0) : 480;
            }

            foreach (System.Text.Json.JsonProperty property in element.EnumerateObject())
            {
                if (SteamAppIn(property.Value) is var found and > 0) return found;
            }

            return 0;
        }

        /// <summary>
        /// Before a game's window opens: connects to Steam if <paramref name="startScene"/> has a network manager on it (see
        /// <see cref="StartSteamEarly"/>). Not with -lan, which plays on the local network instead.
        /// </summary>
        internal static void StartSteamForScene(string? startScene)
        {
            if (string.IsNullOrEmpty(startScene) || Environment.GetCommandLineArgs().Any(a => a.Equals("-lan", StringComparison.OrdinalIgnoreCase))) return;
            try
            {
                if (Assets.FindFile(startScene) is not { } file) return;
                string text = AssetFiles.ReadAllText(file);
                if (text.Contains(typeof(NetworkManager).FullName!, StringComparison.Ordinal) && SteamAppIn(text) is var app and > 0) StartSteamEarly(app);
            }
            catch (Exception exception)
            {
                Log.Warning($"Couldn't get Steam ready before the window opened: {exception.Message}");
            }
        }

        /// <summary>Joins a game that has room, or hosts one if there isn't one.</summary>
        public void QuickMatch()
        {
            Status = "Looking for a game...";
            if (Service == NetworkService.LocalNetwork)
            {
                Network.Stop();
                _localSearch = UdpTransport.FindRoomsAsync(TimeSpan.FromSeconds(1.5));
                return;
            }

            if (StartSteam() is not { } steam) return;
            steam.RoomsFound -= OnSteamRooms;
            steam.RoomsFound += OnSteamRooms;
            steam.FindRooms();
        }

        /// <summary>Joins the game hosted at <paramref name="address"/> on the local network ("192.168.1.20", or "localhost" on this PC).</summary>
        public void Join(string address)
        {
            Status = $"Joining {address}...";
            try
            {
                Network.Start(UdpTransport.Join(address, Port));
            }
            catch (Exception exception)
            {
                Status = $"Couldn't join {address}: {exception.Message}";
                Log.Warning(Status);
            }
        }

        /// <summary>Leaves the game. Other players' objects go; this machine's player stays, to carry on alone.</summary>
        public void Leave()
        {
            _localSearch = null;
            _steam = null;
            Network.Stop();
            Status = "Offline";
        }

        private SteamTransport? StartSteam()
        {
            if (_steam != null && Network.Transport == _steam) return _steam;

            Network.Stop();
            _steam = SteamTransport.TryStart((uint)Math.Max(SteamAppId, 0), GameTag, out string error);
            if (_steam == null)
            {
                Status = $"Steam isn't available: {error}";
                Log.Warning($"{Status}. Is Steam running? (Or use the local network.)");
                return null;
            }

            _steam.JoinRequested += OnJoinRequested;
            _steam.Invited += ReceiveInvite;
            Network.Start(_steam);
            return _steam;
        }

        private void OnJoinRequested(ulong lobby)
        {
            ForgetInvitesTo(lobby);
            if (JoinRequested != null) JoinRequested(lobby);
            else JoinLobby(lobby);
        }

        /// <summary>
        /// Joins the room <paramref name="invite"/> is into, as accepting it in Steam would: <see cref="JoinRequested"/> is
        /// raised first if a game listens (to open another scene, say), else it joins straight away.
        /// </summary>
        public void AcceptInvite(SteamInvite invite)
        {
            Log.Info($"Accepted {invite.FromName}'s invite.");
            OnJoinRequested(invite.LobbyId);
        }

        /// <summary>Takes <paramref name="invite"/> off <see cref="Invites"/>. Steam has no way to tell the friend.</summary>
        public void DeclineInvite(SteamInvite invite) => _invites.Remove(invite);

        /// <summary>
        /// A friend's invite: kept in <see cref="Invites"/> and passed on (<see cref="InviteReceived"/>). Steam's are handed
        /// in here; a game can hand in its own to try how it shows them without a friend to send one.
        /// </summary>
        public void ReceiveInvite(SteamInvite invite)
        {
            if (invite.LobbyId == 0 || (_steam is { } steam && invite.LobbyId == steam.LobbyId)) return;

            _invites.RemoveAll(i => i.From == invite.From || i.LobbyId == invite.LobbyId);
            _invites.Insert(0, invite);
            if (_invites.Count > MostInvites) _invites.RemoveRange(MostInvites, _invites.Count - MostInvites);
            InviteReceived?.Invoke(invite);
        }

        private void ForgetInvitesTo(ulong lobby) => _invites.RemoveAll(i => i.LobbyId == lobby);

        private void OnSteamRooms(IReadOnlyList<RoomInfo> rooms)
        {
            if (_steam == null) return;
            _steam.RoomsFound -= OnSteamRooms;
            if (rooms.FirstOrDefault(Joinable) is { } room)
            {
                Status = $"Joining {room.Name}...";
                _steam.JoinLobby(room.LobbyId);
            }
            else
            {
                Host();
            }
        }

        private void OnJoinFailed(JoinError error)
        {
            Status = $"Couldn't join: {error}";
            Log.Warning(Status);
        }

        private void OnSessionStarted()
        {
            if (_steam != null && Network.Transport == _steam) ForgetInvitesTo(_steam.LobbyId);


            // The player made for playing alone is swapped for one everyone can see.
            if (LocalPlayer != null && !LocalPlayer.IsDestroyed)
            {
                // Never told anyone about, so there's nobody to tell it's gone.
                if (LocalPlayer.GetComponent<NetworkObject>() is { } networked) networked.Despawned = true;
                LocalPlayer.Destroy();
            }
            LocalPlayer = null;
            SpawnLocalPlayer();
        }

        private void OnSessionEnded() => Status = "Offline";

        /// <summary>
        /// This machine's place among the players, in the order they came, so each starts at a different spawn point: the
        /// host first, and someone joining after everyone already there (who may not be known yet as it starts: the host at
        /// least is there). Peer IDs don't say who came first.
        /// </summary>
        private static int LocalIndex() => !Network.InSession || Network.IsHost ? 0 : Math.Max(Network.Peers.Count, 1);

        private void SpawnLocalPlayer()
        {
            if (PlayerPrefab == null) return;

            SpawnPoint? point = SpawnPoint.At(LocalIndex());
            Vector3 position = point?.Transform.WorldPosition ?? Transform.WorldPosition;
            Quaternion rotation = point?.Transform.WorldRotation ?? Quaternion.Identity;
            LocalPlayer = NetworkScene.Spawn(PlayerPrefab, position, rotation, isPlayer: true);
        }
    }
}
