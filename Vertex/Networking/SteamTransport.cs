using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

using Steamworks;

namespace Vertex.Networking
{
    /// <summary>
    /// Networking over Steam. A room is a Steam lobby, and messages go peer to peer through Valve's relay network,
    /// so nobody forwards ports and players' IP addresses stay private. Needs the Steam client running and logged in.
    /// Players find rooms with <see cref="FindRooms"/>, or join through Steam invites and the overlay's "Join Game"
    /// (both handled automatically).
    /// <para>
    /// Joining the lobby isn't enough to be in the room: the lobby's owner (the host, or whoever Steam hands the lobby
    /// to if they leave) checks the newcomer's password first, then tells everyone to let them in. Until then nobody
    /// sends them anything or listens to them.
    /// </para>
    /// </summary>
    public sealed class SteamTransport : INetworkTransport
    {
        // Every game testing with the same app ID (like Spacewar's 480) shares one lobby list, so lobbies are tagged.
        private const string _gameKey = "vertex_game";
        private const string _nameKey = "vertex_name";
        private const string _lockedKey = "vertex_locked";
        private const string _versionKey = "vertex_version";
        private const string _pingKey = "vertex_ping";
        private const string _detailsKey = "vertex_details";
        private const int _channel = 0;
        private const int _maxMessagesPerUpdate = 256;
        private const double _joinRetryInterval = 1.0;
        private const double _joinGiveUpAfter = 10.0;

        // Every message starts with one of these. Letting people in shares the game's channel, so a welcome always
        // arrives before the game's first messages to the newcomer.
        private enum Packet : byte
        {
            Data,     // a game message
            Join,     // newcomer -> owner: the game version, then the password, if any (see JoinRequest)
            Welcome,  // owner -> newcomer: you're in, with everyone else who is
            Refused,  // owner -> newcomer: why not (a JoinError)
            Admitted, // owner -> everyone in: let this newcomer in too
            Kicked,   // owner -> one of us: you're out, for this many seconds (65535: for good)
            Removed   // owner -> everyone else: drop this one, and keep them out for this many seconds
        }

        private readonly string _gameTag;
        private readonly HashSet<PeerId> _peers = new();

        // What came from someone in the lobby before they were known to be in, and who asked to talk before Steam listed
        // them in the lobby here (see EarlyMessages).
        private readonly EarlyMessages _early = new();
        private readonly HashSet<PeerId> _sessionsAsked = new();
        private readonly IntPtr[] _messages = new IntPtr[_maxMessagesPerUpdate];
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private CSteamID _lobby = CSteamID.Nil;

        // Whether the owner has let this machine in. The owner of a lobby is always in.
        private bool _admitted;

        // The room's password: the one set when hosting, or the one given when joining, which is the room's too once
        // it's let us in. Kept for checking newcomers should the lobby pass to us.
        private byte[] _password = [];

        // Who's been kicked, how many times, and until when they're kept out. Everyone keeps the list, so whoever owns
        // the lobby next keeps them out too.
        private readonly Dictionary<PeerId, (int Kicks, double Until)> _bans = new();

        private RoomSettings? _hosting;
        private bool _quickJoin;

        // The lobby being created or joined, so one that comes through after leaving (a cancelled join) is left again.
        private bool _creating;
        private ulong _expectedLobby;

        // Whether the lobby we own lists where we are on Steam's network, for others to estimate their ping to it.
        private bool _pingListed;
        private double _joinStarted;
        private double _lastJoinSent;

        // The lobby our Steam rich presence says friends can join (and how many are in it), or 0.
        private ulong _joinableLobby;
        private int _joinableCount;

        // A friend's lobby the player asked to join, from inside Steam's callbacks: passed on once they've finished (see Update).
        private ulong _askedToJoin;
        private bool _disposed;

        // Steam's API is started once and kept till the program ends: shutting it down when a session ends (and starting it
        // again for the next) took the overlay with it, and doing it from a callback crashed the game.
        private static bool _apiStarted;
        private static uint _apiAppId;

        // Steam calls these back from SteamAPI.RunCallbacks, during Update. They must be kept alive.
        private readonly Callback<LobbyEnter_t> _lobbyEntered;
        private readonly Callback<LobbyChatUpdate_t> _lobbyMembersChanged;
        private readonly Callback<GameLobbyJoinRequested_t> _joinRequested;
        private readonly Callback<GameRichPresenceJoinRequested_t> _presenceJoinRequested;
        private readonly Callback<SteamNetworkingMessagesSessionRequest_t> _sessionRequested;
        private readonly Callback<GameOverlayActivated_t> _overlayActivated;
        private readonly Callback<LobbyInvite_t> _invited;
        private readonly CallResult<LobbyCreated_t> _lobbyCreated;
        private readonly CallResult<LobbyMatchList_t> _lobbyListReceived;

        public PeerId LocalPeer { get; }
        public bool InSession => _lobby != CSteamID.Nil && _admitted;
        public IReadOnlyCollection<PeerId> Peers => _peers;
        public PeerId HostPeer => InSession ? Owner : LocalPeer;
        public string RoomName => InSession ? SteamMatchmaking.GetLobbyData(_lobby, _nameKey) : "";
        // Only a private room's password survives being let in (see Handle), and the host knows it from the start,
        // before Steam may have the lobby's data.
        public bool RoomIsPrivate => InSession && _password.Length > 0;

        /// <summary>
        /// The Steam ID of the player logged in to Steam on this computer, once <see cref="StartApi"/> has connected (with or
        /// without a room); else 0.
        /// </summary>
        public static ulong LocalUser => _apiStarted ? SteamUser.GetSteamID().m_SteamID : 0;

        /// <summary>The current lobby's ID, or 0. Others can join it with <see cref="JoinLobby"/>.</summary>
        public ulong LobbyId => _lobby.m_SteamID;

        /// <summary>The lobby last joined or tried, so one that refused (say, for a missing password) can be tried again.</summary>
        public ulong JoinTarget { get; private set; }

        public event Action<PeerId>? PeerJoined;
        public event Action<PeerId>? PeerLeft;
        public event MessageHandler? MessageReceived;
        public event Action? SessionStarted;
        public event Action? SessionEnded;
        public event Action<JoinError>? JoinFailed;
        public event Action<TimeSpan?>? Kicked;

        /// <summary>Raised with this game's rooms after <see cref="FindRooms"/>.</summary>
        public event Action<IReadOnlyList<RoomInfo>>? RoomsFound;

        /// <summary>
        /// Raised with a friend's lobby when the player accepts an invite or picks Join Game in Steam while the game's
        /// running. With nothing listening, the transport joins it straight away; a game that needs to get ready first
        /// (open another scene, say) listens and joins when it's ready.
        /// </summary>
        public event Action<ulong>? JoinRequested;

        /// <summary>
        /// Raised when a Steam friend invites the player into their room while the game's running, so the game can show the
        /// invite and join without Steam's overlay (<see cref="JoinLobby"/>). Steam still shows its own notice too.
        /// Invites into the lobby we're in, or the one we're joining, aren't passed on.
        /// </summary>
        public event Action<SteamInvite>? Invited;

        // Invites that came inside Steam's callbacks, passed on at the end of Update (see AskedToJoin).
        private readonly List<SteamInvite> _invites = new();

        private PeerId Owner => new(SteamMatchmaking.GetLobbyOwner(_lobby).m_SteamID);
        private double Now => _clock.Elapsed.TotalSeconds;

        private SteamTransport(string gameTag)
        {
            _gameTag = gameTag;
            LocalPeer = new PeerId(SteamUser.GetSteamID().m_SteamID);

            _lobbyEntered = Callback<LobbyEnter_t>.Create(OnLobbyEntered);
            _lobbyMembersChanged = Callback<LobbyChatUpdate_t>.Create(OnLobbyMembersChanged);
            _joinRequested = Callback<GameLobbyJoinRequested_t>.Create(request => AskedToJoin(request.m_steamIDLobby.m_SteamID));
            _presenceJoinRequested = Callback<GameRichPresenceJoinRequested_t>.Create(request =>
            {
                if (LobbyIn(request.m_rgchConnect) is ulong lobby and not 0) AskedToJoin(lobby);
            });
            _sessionRequested = Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnSessionRequested);
            _overlayActivated = Callback<GameOverlayActivated_t>.Create(OnOverlayActivated);
            _invited = Callback<LobbyInvite_t>.Create(OnInvited);
            _lobbyCreated = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            _lobbyListReceived = CallResult<LobbyMatchList_t>.Create(OnLobbyListReceived);

            // Start finding the nearest relays now, so the first connection doesn't have to wait for it.
            SteamNetworkingUtils.InitRelayNetworkAccess();
        }

        /// <summary>
        /// Connects to the running Steam client as <paramref name="appId"/> (480 is Valve's Spacewar test app).
        /// <paramref name="gameTag"/> marks this game's lobbies so <see cref="FindRooms"/> skips other games using the same app ID.
        /// Returns null, with the reason in <paramref name="error"/>, if Steam isn't running or refuses.
        /// </summary>
        public static SteamTransport? TryStart(uint appId, string gameTag, out string error)
        {
            if (!StartApi(appId, out error)) return null;
            return new SteamTransport(gameTag);
        }

        /// <summary>
        /// Connects to the running Steam client as <paramref name="appId"/>, once for the whole program: later calls just say
        /// whether it's connected. It stays connected until the program ends.
        /// </summary>
        public static bool StartApi(uint appId, out string error)
        {
            error = "";
            if (_apiStarted)
            {
                if (appId != _apiAppId) Log.Warning($"Steam is already running this game as app {_apiAppId}, not {appId}.");
                return true;
            }

            // Steam looks for the app ID in steam_appid.txt next to the exe, or in this variable.
            Environment.SetEnvironmentVariable("SteamAppId", appId.ToString());

            try
            {
                if (SteamAPI.InitEx(out string message) != ESteamAPIInitResult.k_ESteamAPIInitResult_OK)
                {
                    error = message;
                    return false;
                }
            }
            catch (DllNotFoundException exception)
            {
                error = $"The Steam API library is missing: {exception.Message}";
                return false;
            }

            _apiStarted = true;
            _apiAppId = appId;
            if (!_stopsOnExit)
            {
                _stopsOnExit = true;
                AppDomain.CurrentDomain.ProcessExit += (_, _) => StopApi();
            }

            return true;
        }

        private static bool _stopsOnExit;

        /// <summary>
        /// Disconnects from Steam, if <see cref="StartApi"/> connected: when the program ends, or the editor stops playing (so
        /// Steam doesn't go on showing the game as running). Never from inside a transport's Update.
        /// </summary>
        public static void StopApi()
        {
            if (!_apiStarted) return;
            _apiStarted = false;
            SteamAPI.Shutdown();
        }

        /// <summary>
        /// Gets Steam ready before the game's window opens, as <paramref name="appId"/>: switches on its overlay's Vulkan
        /// layer (see <see cref="PrepareOverlay"/>) and connects to Steam now, since the overlay only draws in a game that
        /// connected before making its graphics. Does nothing more if Steam isn't running; connecting later still works,
        /// without the overlay.
        /// </summary>
        public static void StartEarly(uint appId)
        {
            PrepareOverlay(appId);
            if (StartApi(appId, out string error)) Log.Info($"Connected to Steam as app {appId}.");
            else Log.Info($"Steam isn't connected yet: {error}");
        }

        /// <summary>The Steam name of <see cref="LocalPeer"/> or anyone else.</summary>
        public string GetName(PeerId peer) => SteamFriends.GetFriendPersonaName(new CSteamID(peer.Value));

        /// <summary>
        /// Creates a lobby for <paramref name="room"/> and joins it. It's listed for anyone to find (unless it's
        /// <see cref="RoomSettings.FriendsOnly"/>), and friends can join through Steam; with a password, only those who
        /// give it get in. With no room, it's named after you.
        /// </summary>
        public void HostLobby(RoomSettings? room = null)
        {
            LeaveLobby();
            _creating = true;
            _hosting = room ?? new RoomSettings($"{GetName(LocalPeer)}'s room");
            if (_hosting.Name.Trim().Length == 0) _hosting = _hosting with { Name = $"{GetName(LocalPeer)}'s room" };
            _friendsOnly = _hosting.FriendsOnly;
            _password = Encoding.UTF8.GetBytes(_hosting.Password);
            _lobbyCreated.Set(SteamMatchmaking.CreateLobby(_hosting.FriendsOnly ? ELobbyType.k_ELobbyTypeFriendsOnly : ELobbyType.k_ELobbyTypePublic, Math.Clamp(_hosting.MaxPlayers, 1, 250)));
            Log.Info("Creating a Steam lobby...");
        }

        /// <summary>
        /// Joins a lobby, giving <paramref name="password"/> to its owner. <see cref="SessionStarted"/> is raised once
        /// the owner lets you in, or <see cref="JoinFailed"/> if they refuse or the lobby can't be joined.
        /// </summary>
        public void JoinLobby(ulong lobbyId, string password = "")
        {
            if (lobbyId == _lobby.m_SteamID) return;

            LeaveLobby();
            JoinTarget = _expectedLobby = lobbyId;
            _password = Encoding.UTF8.GetBytes(password);
            SteamMatchmaking.JoinLobby(new CSteamID(lobbyId));
            Log.Info("Joining a Steam lobby...");
        }

        // Steam says this from inside SteamAPI.RunCallbacks. A game usually leaves its session and opens another scene for
        // it, which closes this transport: done there, that pulled Steam's callbacks out from under it and crashed. So it's
        // kept for the end of Update.
        private void AskedToJoin(ulong lobby) => _askedToJoin = lobby;

        // Steam says this for invites to any game on the same app ID, so only this one's count (Spacewar's 480 is shared).
        private void OnInvited(LobbyInvite_t invite)
        {
            if (invite.m_ulGameID != 0 && (uint)(invite.m_ulGameID & 0xFFFFFF) != SteamUtils.GetAppID().m_AppId) return;
            if (invite.m_ulSteamIDLobby == 0 || invite.m_ulSteamIDLobby == _lobby.m_SteamID || invite.m_ulSteamIDLobby == _expectedLobby) return;

            string name = Clean(SteamFriends.GetFriendPersonaName(new CSteamID(invite.m_ulSteamIDUser)));
            Log.Info($"{name} invited us into their room.");
            _invites.Add(new SteamInvite(invite.m_ulSteamIDUser, name.Length > 0 ? name : "A friend", invite.m_ulSteamIDLobby, Time.UnscaledTotalTime));
        }

        /// <summary>
        /// Opens Steam's overlay on the list of friends to invite into the lobby we're in. Returns false, opening nothing,
        /// when we aren't in one or the overlay isn't working in this game (see <see cref="PrepareOverlay"/>).
        /// </summary>
        public bool ShowInviteDialog()
        {
            if (!InSession || !OverlayWorks) return false;
            Log.Info("Opening Steam's invite list, as the game asked.");
            SteamFriends.ActivateGameOverlayInviteDialog(_lobby);
            return true;
        }

        /// <summary>Whether Steam's overlay is over the game now.</summary>
        public bool OverlayOpen { get; private set; }

        // Said in the log, so an overlay that seems to open by itself can be told apart: Shift+Tab (Steam's own key for it,
        // which a game using Shift and Tab can hit by chance), or the game asking.
        private void OnOverlayActivated(GameOverlayActivated_t activated)
        {
            OverlayOpen = activated.m_bActive != 0;
            if (OverlayOpen) Log.Info(activated.m_bUserInitiated ? "Steam's overlay opened: the player pressed its key (Shift+Tab unless changed in Steam)." : "Steam's overlay opened for the game.");
        }

        /// <summary>Whether Steam's overlay is drawn in this game, so <see cref="ShowInviteDialog"/> shows something.</summary>
        public bool OverlayWorks => SteamUtils.IsOverlayEnabled();

        /// <summary>
        /// The player's Steam friends: those in this game first, then those online, then the rest, each by name. With
        /// these a game can show its own list to invite from (<see cref="InviteFriend"/>), which needs no overlay.
        /// </summary>
        public IReadOnlyList<SteamFriend> Friends()
        {
            var friends = new List<SteamFriend>();
            uint app = SteamUtils.GetAppID().m_AppId;
            int count = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
            for (int i = 0; i < count; i++)
            {
                CSteamID id = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
                EPersonaState state = SteamFriends.GetFriendPersonaState(id);
                bool playing = SteamFriends.GetFriendGamePlayed(id, out FriendGameInfo_t game) && (uint)(game.m_gameID.m_GameID & 0xFFFFFF) == app;
                friends.Add(new SteamFriend(id.m_SteamID, SteamFriends.GetFriendPersonaName(id), state != EPersonaState.k_EPersonaStateOffline, playing));
            }

            return friends.OrderByDescending(f => f.InThisGame).ThenByDescending(f => f.Online).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
        }

        /// <summary>
        /// Invites one friend into the lobby we're in: Steam sends it to them as a chat message with a button to join. It
        /// needs no overlay on either side. Returns false when we aren't in a lobby or Steam refuses.
        /// </summary>
        public bool InviteFriend(ulong friend) => InSession && SteamMatchmaking.InviteUserToLobby(_lobby, new CSteamID(friend));

        /// <summary>
        /// Lets Steam's overlay draw in a game that Steam didn't start (run from a terminal, an IDE or its own folder),
        /// as <paramref name="appId"/>. Steam only switches its Vulkan overlay layer on for games it starts itself, and the
        /// layer is picked up as the window's Vulkan instance is made, so call this before the first window opens. It
        /// changes nothing for a game Steam started.
        /// </summary>
        public static void PrepareOverlay(uint appId)
        {
            if (Environment.GetEnvironmentVariable("SteamAppId") is not { Length: > 0 }) Environment.SetEnvironmentVariable("SteamAppId", appId.ToString());
            if (Environment.GetEnvironmentVariable("SteamGameId") is not { Length: > 0 }) Environment.SetEnvironmentVariable("SteamGameId", appId.ToString());
            Environment.SetEnvironmentVariable(OverlayLayerSwitch, "1");
        }

        /// <summary>The variable that switches on Steam's Vulkan overlay layer (VK_LAYER_VALVE_steam_overlay).</summary>
        public const string OverlayLayerSwitch = "ENABLE_VK_LAYER_VALVE_steam_overlay_1";

        /// <summary>Lists this game's rooms from anywhere in the world, full ones included: see <see cref="RoomsFound"/>.</summary>
        public void FindRooms()
        {
            _quickJoin = false;
            RequestLobbies();
            Log.Info("Looking for Steam lobbies...");
        }

        /// <summary>Joins the first room of this game that has space and no password, from anywhere in the world.</summary>
        public void FindLobby()
        {
            _quickJoin = true;
            RequestLobbies();
            Log.Info("Looking for a Steam lobby...");
        }

        private void RequestLobbies()
        {
            SteamMatchmaking.AddRequestLobbyListStringFilter(_gameKey, _gameTag, ELobbyComparison.k_ELobbyComparisonEqual);
            if (_quickJoin)
            {
                SteamMatchmaking.AddRequestLobbyListFilterSlotsAvailable(1);
                SteamMatchmaking.AddRequestLobbyListStringFilter(_versionKey, Network.GameVersion, ELobbyComparison.k_ELobbyComparisonEqual);
            }
            SteamMatchmaking.AddRequestLobbyListDistanceFilter(ELobbyDistanceFilter.k_ELobbyDistanceFilterWorldwide);
            _lobbyListReceived.Set(SteamMatchmaking.RequestLobbyList());
        }

        /// <summary>
        /// The owner only: tells <paramref name="peer"/> to leave and everyone else to drop them, keeping them out for
        /// <paramref name="firstBan"/>, or for good if they've been kicked before. Steam can't take anyone out of a lobby,
        /// so a changed copy of the game could stay in it, but nobody sends it anything or listens to it.
        /// </summary>
        public void Kick(PeerId peer, TimeSpan firstBan)
        {
            if (!InSession || Owner != LocalPeer || !_peers.Contains(peer)) return;

            bool forGood = _bans.ContainsKey(peer);
            ushort seconds = forGood ? ushort.MaxValue : (ushort)Math.Clamp(Math.Ceiling(firstBan.TotalSeconds), 0, ushort.MaxValue - 1);
            Span<byte> removed = stackalloc byte[10];
            BinaryPrimitives.WriteUInt64LittleEndian(removed, peer.Value);
            BinaryPrimitives.WriteUInt16LittleEndian(removed[8..], seconds);
            foreach (PeerId other in _peers)
            {
                if (other != peer) SendPacket(other, Packet.Removed, removed);
            }

            // Their session is left open, so closing it doesn't drop this before it's sent; Steam closes it once idle.
            SendPacket(peer, Packet.Kicked, removed[8..]);
            Remove(peer, seconds, closeSession: false);
        }

        /// <summary>Drops a kicked player, and keeps them out for <paramref name="seconds"/> (65535: for good).</summary>
        private void Remove(PeerId peer, ushort seconds, bool closeSession = true)
        {
            int kicks = (_bans.TryGetValue(peer, out var before) ? before.Kicks : 0) + 1;
            _bans[peer] = (kicks, seconds == ushort.MaxValue ? double.PositiveInfinity : Now + seconds);
            _early.Forget(peer);
            if (!_peers.Remove(peer)) return;

            if (closeSession)
            {
                SteamNetworkingIdentity identity = Identity(peer);
                SteamNetworkingMessages.CloseSessionWithUser(ref identity);
            }

            PeerLeft?.Invoke(peer);
        }

        /// <summary>Leaves the room, or stops joining or creating one.</summary>
        public void LeaveLobby()
        {
            _creating = false;
            _expectedLobby = 0;
            if (_lobby == CSteamID.Nil) return;

            bool wasInSession = InSession;
            foreach (PeerId peer in _peers)
            {
                SteamNetworkingIdentity identity = Identity(peer);
                SteamNetworkingMessages.CloseSessionWithUser(ref identity);
            }

            SteamMatchmaking.LeaveLobby(_lobby);
            _lobby = CSteamID.Nil;
            _admitted = false;
            _pingListed = false;
            _bans.Clear();
            _early.Clear();
            _sessionsAsked.Clear();
            ShowJoinable();

            foreach (PeerId peer in _peers.ToArray())
            {
                _peers.Remove(peer);
                PeerLeft?.Invoke(peer);
            }

            if (wasInSession) SessionEnded?.Invoke();
        }

        public void Send(PeerId peer, ReadOnlySpan<byte> data, SendMode mode)
        {
            if (_peers.Contains(peer)) SendPacket(peer, Packet.Data, data, mode == SendMode.Reliable);
        }

        public unsafe void Update()
        {
            if (_disposed) return;
            SteamAPI.RunCallbacks();
            if (_disposed) return;

            int count;
            do
            {
                count = SteamNetworkingMessages.ReceiveMessagesOnChannel(_channel, _messages, _messages.Length);

                for (int i = 0; i < count; i++)
                {
                    try
                    {
                        SteamNetworkingMessage_t message = SteamNetworkingMessage_t.FromIntPtr(_messages[i]);
                        var from = new PeerId(message.m_identityPeer.GetSteamID64());
                        var packet = new ReadOnlySpan<byte>((void*)message.m_pData, message.m_cbSize);
                        if (packet.Length > 0 && !_disposed) Handle(from, (Packet)packet[0], packet[1..]);
                    }
                    finally
                    {
                        SteamNetworkingMessage_t.Release(_messages[i]);
                    }
                }
            }
            while (count == _messages.Length && !_disposed);

            if (_disposed) return;

            if (InSession && !_pingListed && Owner == LocalPeer) ListPingLocation();
            if (InSession && Owner == LocalPeer) ListRoom();
            ShowJoinable();

            // Waiting to be let in: ask again now and then (whoever owns the lobby now), and give up eventually.
            if (_lobby != CSteamID.Nil && !_admitted)
            {
                if (Now - _joinStarted > _joinGiveUpAfter)
                {
                    Log.Warning("The lobby's owner never answered.");
                    LeaveLobby();
                    JoinFailed?.Invoke(JoinError.NoAnswer);
                }
                else if (Now - _lastJoinSent >= _joinRetryInterval)
                {
                    SendJoin();
                }
            }

            // Last, as whoever's listening may close this transport to go and join.
            while (_invites.Count > 0 && !_disposed)
            {
                SteamInvite invite = _invites[0];
                _invites.RemoveAt(0);
                Invited?.Invoke(invite);
            }

            if (_askedToJoin != 0 && !_disposed)
            {
                ulong lobby = _askedToJoin;
                _askedToJoin = 0;
                if (JoinRequested != null) JoinRequested(lobby);
                else JoinLobby(lobby);
            }
        }

        private void Handle(PeerId from, Packet type, ReadOnlySpan<byte> body)
        {
            switch (type)
            {
                case Packet.Data:
                    // Ignore anyone who isn't in the room. Someone in the lobby who isn't known to be in yet may just
                    // have beaten the owner's word that they are (or our own welcome): kept till then.
                    if (_admitted && _peers.Contains(from)) MessageReceived?.Invoke(from, body);
                    else if (_lobby != CSteamID.Nil && BanOn(from) == null && IsMember(from)) _early.Hold(from, body);
                    break;

                case Packet.Join:
                    if (_admitted && Owner == LocalPeer && IsMember(from)) LetIn(from, body);
                    break;

                case Packet.Welcome:
                    if (_admitted || _lobby == CSteamID.Nil || from != Owner) return;

                    // Whatever was typed for a room with no password isn't its password, should the lobby pass to us.
                    _admitted = true;
                    if (SteamMatchmaking.GetLobbyData(_lobby, _lockedKey) != "1") _password = [];
                    Log.Info($"In lobby {_lobby.m_SteamID} as {GetName(LocalPeer)}.");
                    SessionStarted?.Invoke();

                    AddPeer(from);
                    for (int offset = 0; offset + 8 <= body.Length; offset += 8)
                    {
                        AddPeer(new PeerId(BinaryPrimitives.ReadUInt64LittleEndian(body[offset..])));
                    }
                    break;

                case Packet.Refused:
                    if (_admitted || _lobby == CSteamID.Nil || from != Owner || body.Length < 1) return;

                    var error = (JoinError)body[0];
                    Log.Warning($"The lobby's owner refused: {error}.");
                    LeaveLobby();
                    JoinFailed?.Invoke(error);
                    break;

                case Packet.Admitted:
                    if (_admitted && from == Owner && body.Length >= 8)
                    {
                        var admitted = new PeerId(BinaryPrimitives.ReadUInt64LittleEndian(body));
                        if (BanOn(admitted) == null) AddPeer(admitted);
                    }
                    break;

                case Packet.Kicked:
                    if (!_admitted || from != Owner) return;

                    Log.Warning("The lobby's owner kicked us.");
                    int seconds = body.Length >= 2 ? BinaryPrimitives.ReadUInt16LittleEndian(body) : ushort.MaxValue;
                    Kicked?.Invoke(seconds == ushort.MaxValue ? null : TimeSpan.FromSeconds(seconds));
                    LeaveLobby();
                    break;

                case Packet.Removed:
                    if (_admitted && from == Owner && body.Length >= 10)
                    {
                        Remove(new PeerId(BinaryPrimitives.ReadUInt64LittleEndian(body)), BinaryPrimitives.ReadUInt16LittleEndian(body[8..]));
                    }
                    break;
            }
        }

        /// <summary>
        /// The owner checks a newcomer's game version and password, then welcomes them and tells everyone else, or
        /// refuses them.
        /// </summary>
        private void LetIn(PeerId newcomer, ReadOnlySpan<byte> request)
        {
            if (BanOn(newcomer) is { } ban)
            {
                SendPacket(newcomer, Packet.Refused, [(byte)(ban.Kicks > 1 ? JoinError.Banned : JoinError.Kicked)]);
                return;
            }

            if (!JoinRequest.Read(request, out string version, out ReadOnlySpan<byte> password) || version != Network.GameVersion)
            {
                SendPacket(newcomer, Packet.Refused, [(byte)JoinError.WrongVersion]);
                return;
            }

            // A room with no password lets anyone in, whatever they typed.
            if (_password.Length > 0 && !CryptographicOperations.FixedTimeEquals(password, _password))
            {
                SendPacket(newcomer, Packet.Refused, [(byte)JoinError.WrongPassword]);
                return;
            }

            // Asked again if the first welcome was slow or lost: just welcome them again.
            bool isNew = !_peers.Contains(newcomer);
            Span<byte> id = stackalloc byte[8];
            BinaryPrimitives.WriteUInt64LittleEndian(id, newcomer.Value);
            if (isNew)
            {
                foreach (PeerId peer in _peers) SendPacket(peer, Packet.Admitted, id);
            }

            var others = new byte[8 * _peers.Count];
            int offset = 0;
            foreach (PeerId peer in _peers)
            {
                if (peer == newcomer) continue;
                BinaryPrimitives.WriteUInt64LittleEndian(others.AsSpan(offset), peer.Value);
                offset += 8;
            }

            SendPacket(newcomer, Packet.Welcome, others.AsSpan(0, offset));

            // Only after the welcome, so the game's first messages to them arrive after it.
            if (isNew) AddPeer(newcomer);
        }

        private void SendJoin()
        {
            _lastJoinSent = Now;
            SendPacket(Owner, Packet.Join, JoinRequest.Write(_password));
        }

        private void OnLobbyCreated(LobbyCreated_t result, bool ioFailure)
        {
            if (ioFailure || result.m_eResult != EResult.k_EResultOK)
            {
                if (!_creating) return;

                _creating = false;
                Log.Warning($"Couldn't create a Steam lobby: {result.m_eResult}");
                JoinFailed?.Invoke(JoinError.NoAnswer);
                return;
            }

            // Created, but no longer wanted.
            var lobby = new CSteamID(result.m_ulSteamIDLobby);
            if (!_creating && lobby != _lobby)
            {
                SteamMatchmaking.LeaveLobby(lobby);
                return;
            }

            RoomSettings room = _hosting ?? new RoomSettings($"{GetName(LocalPeer)}'s room");
            SteamMatchmaking.SetLobbyData(lobby, _gameKey, _gameTag);
            SteamMatchmaking.SetLobbyData(lobby, _nameKey, room.Name);
            SteamMatchmaking.SetLobbyData(lobby, _lockedKey, room.HasPassword ? "1" : "0");
            SteamMatchmaking.SetLobbyData(lobby, _versionKey, Network.GameVersion);
            Log.Info("Lobby created. Invite friends from the Steam overlay (Shift+Tab).");
        }

        private void OnLobbyListReceived(LobbyMatchList_t result, bool ioFailure)
        {
            var rooms = new List<RoomInfo>();
            for (int i = 0; !ioFailure && i < result.m_nLobbiesMatching; i++)
            {
                CSteamID lobby = SteamMatchmaking.GetLobbyByIndex(i);
                string name = Clean(SteamMatchmaking.GetLobbyData(lobby, _nameKey));
                rooms.Add(new RoomInfo(name.Length > 0 ? name : "Steam room", SteamMatchmaking.GetNumLobbyMembers(lobby),
                    SteamMatchmaking.GetLobbyMemberLimit(lobby), SteamMatchmaking.GetLobbyData(lobby, _lockedKey) == "1")
                {
                    LobbyId = lobby.m_SteamID,
                    Version = SteamMatchmaking.GetLobbyData(lobby, _versionKey),
                    Ping = EstimatePing(SteamMatchmaking.GetLobbyData(lobby, _pingKey)),
                    Details = Clean(SteamMatchmaking.GetLobbyData(lobby, _detailsKey), RoomSettings.MaxDetailsLength)
                });
            }

            if (!_quickJoin)
            {
                RoomsFound?.Invoke(rooms);
                return;
            }

            foreach (RoomInfo room in rooms)
            {
                if (room.HasPassword || room.IsFull || !room.IsSameVersion || room.LobbyId == _lobby.m_SteamID) continue;

                JoinLobby(room.LobbyId);
                return;
            }

            Log.Warning("No lobbies found. Host one instead.");
        }

        private void OnLobbyEntered(LobbyEnter_t entered)
        {
            var lobby = new CSteamID(entered.m_ulSteamIDLobby);
            bool created = _creating && SteamMatchmaking.GetLobbyOwner(lobby).m_SteamID == LocalPeer.Value;
            bool wanted = created || lobby.m_SteamID == _expectedLobby;

            if (entered.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                if (!wanted) return;

                _expectedLobby = 0;
                var response = (EChatRoomEnterResponse)entered.m_EChatRoomEnterResponse;
                Log.Warning($"Couldn't join the lobby: {response}");
                JoinFailed?.Invoke(response == EChatRoomEnterResponse.k_EChatRoomEnterResponseFull ? JoinError.Full : JoinError.NoAnswer);
                return;
            }

            // Joining was cancelled while Steam was still getting us in.
            if (!wanted)
            {
                SteamMatchmaking.LeaveLobby(lobby);
                return;
            }

            _lobby = lobby;
            _creating = false;
            _expectedLobby = 0;
            JoinTarget = _lobby.m_SteamID;

            // Our own lobby: nobody to ask.
            if (created)
            {
                _admitted = true;
                Log.Info($"In lobby {_lobby.m_SteamID} as {GetName(LocalPeer)}.");
                SessionStarted?.Invoke();
                return;
            }

            _joinStarted = Now;
            SendJoin();
        }

        private void OnLobbyMembersChanged(LobbyChatUpdate_t update)
        {
            if (update.m_ulSteamIDLobby != _lobby.m_SteamID) return;

            // Someone entering waits to be let in (see LetIn); this only notices them going.
            var peer = new PeerId(update.m_ulSteamIDUserChanged);
            var change = (EChatMemberStateChange)update.m_rgfChatMemberStateChange;
            if (change.HasFlag(EChatMemberStateChange.k_EChatMemberStateChangeEntered))
            {
                AcceptAsked(peer);
                return;
            }

            _early.Forget(peer);
            _sessionsAsked.Remove(peer);
            if (_peers.Remove(peer))
            {
                // Left, disconnected, kicked or banned.
                SteamNetworkingIdentity identity = Identity(peer);
                SteamNetworkingMessages.CloseSessionWithUser(ref identity);
                PeerLeft?.Invoke(peer);
            }
        }

        private void OnSessionRequested(SteamNetworkingMessagesSessionRequest_t request)
        {
            // Anyone in the lobby, including newcomers asking to be let in.
            SteamNetworkingIdentity identity = request.m_identityRemote;
            var peer = new PeerId(identity.GetSteamID64());
            if (_peers.Contains(peer) || IsMember(peer)) SteamNetworkingMessages.AcceptSessionWithUser(ref identity);

            // Steam may not have told us yet that they've come into the lobby: answered when it does.
            else if (_lobby != CSteamID.Nil && _sessionsAsked.Count < EarlyMessages.MostSenders) _sessionsAsked.Add(peer);
        }

        /// <summary>The ban keeping <paramref name="peer"/> out right now, if there is one.</summary>
        private (int Kicks, double Until)? BanOn(PeerId peer) => _bans.TryGetValue(peer, out var ban) && Now < ban.Until ? ban : null;

        /// <summary>
        /// Lists where this machine is on Steam's relay network in the lobby we own, once Steam knows (it takes a few
        /// seconds after starting), so anyone looking at the lobby can estimate their ping to it.
        /// </summary>
        private void ListPingLocation()
        {
            if (SteamNetworkingUtils.GetLocalPingLocation(out SteamNetworkPingLocation_t location) < 0f) return;

            SteamNetworkingUtils.ConvertPingLocationToString(ref location, out string text, Constants.k_cchMaxSteamNetworkingPingLocationString);
            SteamMatchmaking.SetLobbyData(_lobby, _pingKey, text);
            _pingListed = true;
        }

        /// <summary>The estimated ping to a lobby from where its owner listed, or null if they didn't or Steam can't tell yet.</summary>
        private static int? EstimatePing(string location)
        {
            if (location.Length == 0 || !SteamNetworkingUtils.ParsePingLocationString(location, out SteamNetworkPingLocation_t parsed)) return null;

            int ping = SteamNetworkingUtils.EstimatePingTimeFromLocalHost(ref parsed);
            return ping >= 0 ? ping : null;
        }

        private bool IsMember(PeerId peer)
        {
            if (_lobby == CSteamID.Nil) return false;

            int members = SteamMatchmaking.GetNumLobbyMembers(_lobby);
            for (int i = 0; i < members; i++)
            {
                if (SteamMatchmaking.GetLobbyMemberByIndex(_lobby, i).m_SteamID == peer.Value) return true;
            }

            return false;
        }

        private void AddPeer(PeerId peer)
        {
            if (peer == LocalPeer || !_peers.Add(peer)) return;
            AcceptAsked(peer);
            PeerJoined?.Invoke(peer);

            // What they sent before we knew they were in, in the order they sent it.
            foreach (byte[] early in _early.Release(peer))
            {
                if (_disposed || !_admitted || !_peers.Contains(peer)) break;
                MessageReceived?.Invoke(peer, early);
            }
        }

        /// <summary>Lets <paramref name="peer"/> talk to us if they asked before Steam listed them in the lobby here.</summary>
        private void AcceptAsked(PeerId peer)
        {
            if (!_sessionsAsked.Remove(peer)) return;
            SteamNetworkingIdentity identity = Identity(peer);
            SteamNetworkingMessages.AcceptSessionWithUser(ref identity);
        }

        /// <summary>Sends a packet: its type, then the body.</summary>
        private unsafe void SendPacket(PeerId to, Packet type, ReadOnlySpan<byte> body, bool reliable = true)
        {
            int length = body.Length + 1;
            Span<byte> packet = length <= 1024 ? stackalloc byte[length] : new byte[length];
            packet[0] = (byte)type;
            body.CopyTo(packet[1..]);

            int flags = reliable ? Constants.k_nSteamNetworkingSend_Reliable : Constants.k_nSteamNetworkingSend_UnreliableNoNagle;
            flags |= Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;

            SteamNetworkingIdentity identity = Identity(to);
            fixed (byte* bytes = packet)
            {
                SteamNetworkingMessages.SendMessageToUser(ref identity, (IntPtr)bytes, (uint)length, flags, _channel);
            }
        }

        private string _details = "", _detailsListed = "";
        private bool _friendsOnly, _friendsOnlyListed;
        private CSteamID _listedLobby;

        /// <summary>The line about the room that searches show (see <see cref="Network.RoomDetails"/>). Only the lobby's owner's counts.</summary>
        public void SetRoomDetails(string details) => _details = Clean(details, RoomSettings.MaxDetailsLength);

        /// <summary>
        /// Whether the lobby we host lets in only our friends and stays out of searches (see <see cref="RoomSettings.FriendsOnly"/>),
        /// changed while it's open. The next lobby hosted takes its own setting.
        /// </summary>
        public bool FriendsOnly
        {
            get => _friendsOnly;
            set => _friendsOnly = value;
        }

        /// <summary>The owner: puts the room's details and who may find it into the lobby, when they've changed (or the lobby has).</summary>
        private void ListRoom()
        {
            if (_listedLobby != _lobby)
            {
                _listedLobby = _lobby;
                _detailsListed = "";
                _friendsOnlyListed = _hosting?.FriendsOnly ?? false;
            }

            if (_detailsListed != _details && SteamMatchmaking.SetLobbyData(_lobby, _detailsKey, _details)) _detailsListed = _details;
            if (_friendsOnlyListed != _friendsOnly && SteamMatchmaking.SetLobbyType(_lobby, _friendsOnly ? ELobbyType.k_ELobbyTypeFriendsOnly : ELobbyType.k_ELobbyTypePublic))
            {
                _friendsOnlyListed = _friendsOnly;
                Log.Info(_friendsOnly ? "The lobby is for friends only now." : "The lobby is open to everyone now.");
            }
        }

        /// <summary>No control characters, and no longer than a room name can be: lobby data is whatever its owner wrote.</summary>
        private static string Clean(string name, int most = RoomSettings.MaxNameLength)
        {
            string cleaned = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
            return cleaned.Length > most ? cleaned[..most] : cleaned;
        }

        /// <summary>
        /// What friends of everyone in the room see on Steam: while we're in one, our rich presence says how to join it
        /// ("connect"), so a friend of any player in the room can join from Steam's friends list, without knowing the host,
        /// and it groups us with the others there. Cleared when we leave. Only touches Steam when something's changed.
        /// </summary>
        private void ShowJoinable()
        {
            ulong lobby = InSession ? _lobby.m_SteamID : 0;
            int count = lobby != 0 ? SteamMatchmaking.GetNumLobbyMembers(_lobby) : 0;
            if (lobby == _joinableLobby && count == _joinableCount) return;

            if (lobby == 0) SteamFriends.ClearRichPresence();
            else
            {
                SteamFriends.SetRichPresence("connect", ConnectString(lobby));
                SteamFriends.SetRichPresence("steam_player_group", lobby.ToString());
                SteamFriends.SetRichPresence("steam_player_group_size", count.ToString());
            }

            _joinableLobby = lobby;
            _joinableCount = count;
        }

        /// <summary>
        /// How Steam is told to start the game to join <paramref name="lobby"/>: it adds this to the command line when the
        /// game isn't running ("+connect_lobby 1234", which games read with <see cref="LobbyIn"/>), or hands it over if it is.
        /// </summary>
        public static string ConnectString(ulong lobby) => $"+connect_lobby {lobby}";

        /// <summary>The lobby a connect string or command line names ("+connect_lobby 1234"), or 0 if none.</summary>
        public static ulong LobbyIn(string? connect)
        {
            string[] words = (connect ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
            int at = Array.FindIndex(words, w => w.Equals("+connect_lobby", StringComparison.OrdinalIgnoreCase));
            return at >= 0 && at + 1 < words.Length && ulong.TryParse(words[at + 1], out ulong lobby) ? lobby : 0;
        }

        private static SteamNetworkingIdentity Identity(PeerId peer)
        {
            var identity = new SteamNetworkingIdentity();
            identity.SetSteamID64(peer.Value);
            return identity;
        }

        /// <summary>Leaves the lobby and stops listening to Steam. Steam itself stays connected (see <see cref="StartApi"/>).</summary>
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            LeaveLobby();

            _lobbyEntered.Dispose();
            _lobbyMembersChanged.Dispose();
            _joinRequested.Dispose();
            _presenceJoinRequested.Dispose();
            _sessionRequested.Dispose();
            _overlayActivated.Dispose();
            _invited.Dispose();
            _lobbyCreated.Dispose();
            _lobbyListReceived.Dispose();
        }
    }
}
