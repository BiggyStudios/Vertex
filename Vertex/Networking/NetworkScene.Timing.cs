using System.Buffers.Binary;
using System.Numerics;

namespace Vertex.Networking
{
    public static partial class NetworkScene
    {
        /// <summary>How often each machine pings each other one, to keep the round trip to them up to date (seconds).</summary>
        private const double PingEvery = 1.0;

        /// <summary>The most moves in one message, keeping it under a packet's size.</summary>
        private const int MovesPerMessage = 34;

        private static readonly Dictionary<PeerId, PeerClock> _clocks = new();
        private static readonly List<NetworkTransform> _transforms = new();
        private static readonly HashSet<NetworkTransform> _owned = new();
        private static double _nextPing;
        private static readonly byte[] _moves = new byte[11 + MovesPerMessage * 32];

        /// <summary>
        /// This machine's network clock (seconds): moves on with each frame. Messages are stamped with it, so other machines
        /// can tell how far apart they were sent however they arrive.
        /// </summary>
        internal static double Now { get; set; }

        /// <summary>What's known about <paramref name="peer"/>'s clock, or null before anything stamped has come from them.</summary>
        internal static PeerClock? ClockOf(PeerId peer) => _clocks.GetValueOrDefault(peer);

        private static PeerClock Clock(PeerId peer)
        {
            if (!_clocks.TryGetValue(peer, out PeerClock? clock)) _clocks[peer] = clock = new PeerClock();
            return clock;
        }

        /// <summary>The round trip to <paramref name="peer"/> and back, in seconds, or null before it's been measured.</summary>
        internal static double? RoundTrip(PeerId peer) => ClockOf(peer) is { RoundTrip: >= 0 } clock ? clock.RoundTrip : null;

        internal static void Register(NetworkTransform transform) => _transforms.Add(transform);

        internal static void Unregister(NetworkTransform transform)
        {
            _transforms.Remove(transform);
            _owned.Remove(transform);
        }

        /// <summary>The network transforms there are now, everyone's.</summary>
        internal static IReadOnlyList<NetworkTransform> Transforms => _transforms;

        /// <summary>Called at the start of each frame, before messages are received: moves the clock on.</summary>
        internal static void BeginFrame()
        {
            Now += Time.UnscaledDeltaTime;
            foreach (PeerClock clock in _clocks.Values) clock.Advance(Time.UnscaledDeltaTime);
        }

        /// <summary>
        /// Called at the end of each frame, once everything has moved: sends where this machine's things are, synced
        /// variables that changed, and pings.
        /// </summary>
        internal static void EndFrame()
        {
            if (!_listening || !Network.InSession) return;

            if (Now >= _nextPing)
            {
                _nextPing = Now + PingEvery;
                foreach (PeerId peer in Network.Peers) Ping(peer);
            }

            SendMoves();
            SendSynced();
        }

        /// <summary>Forgets everything about other machines and their messages (for tests, which start each with a new scene).</summary>
        internal static void Reset()
        {
            ForgetTimings();
            _transforms.Clear();
            _unplaced.Clear();
            _lastSync = double.NegativeInfinity;
            RpcSender = default;
        }

        private static void ForgetTimings()
        {
            _clocks.Clear();
            _owned.Clear();
            _nextPing = 0;
            foreach (NetworkTransform transform in _transforms) transform.Forget();
        }

        // ---------------------------------------------------------------- Pings

        private static void Ping(PeerId peer)
        {
            Span<byte> message = stackalloc byte[9];
            message[0] = PingMessage;
            BinaryPrimitives.WriteDoubleLittleEndian(message[1..], Now);
            Network.Send(peer, message, SendMode.Unreliable);
        }

        private static void ReceivePing(PeerId from, ReadOnlySpan<byte> data)
        {
            if (data.Length < 9) return;
            double sentAt = BinaryPrimitives.ReadDoubleLittleEndian(data[1..]);
            PeerClock clock = Clock(from);
            clock.Heard(sentAt);

            // The answer: their time back, ours, and how far behind we show their things beyond the gap between updates.
            Span<byte> answer = stackalloc byte[21];
            answer[0] = PongMessage;
            BinaryPrimitives.WriteDoubleLittleEndian(answer[1..], sentAt);
            BinaryPrimitives.WriteDoubleLittleEndian(answer[9..], Now);
            BinaryPrimitives.WriteSingleLittleEndian(answer[17..], clock.Shown);
            Network.Send(from, answer, SendMode.Unreliable);
        }

        private static void ReceivePong(PeerId from, ReadOnlySpan<byte> data)
        {
            if (data.Length < 21) return;
            PeerClock clock = Clock(from);
            clock.Answered(BinaryPrimitives.ReadDoubleLittleEndian(data[1..]));
            clock.Heard(BinaryPrimitives.ReadDoubleLittleEndian(data[9..]));
            clock.TheirMargin = Math.Clamp(BinaryPrimitives.ReadSingleLittleEndian(data[17..]), 0f, 0.5f);
        }

        // ---------------------------------------------------------------- Moves

        /// <summary>
        /// Sends where this machine's network transforms are, those due an update this frame, all in one message (or a
        /// few) stamped with the time. Updates fall due on the clock's whole steps (every 1/20 s at 20 a second), so things
        /// sending as often go together rather than each in a packet of its own.
        /// </summary>
        private static void SendMoves()
        {
            int count = 0;
            foreach (NetworkTransform transform in _transforms)
            {
                if (transform.Networked is not { } networked || networked.NetworkId == 0 || transform.GameObject.IsDestroyed) continue;

                // It's changed hands (the host left, and this machine is host now): what it knew of its moves is no use.
                bool mine = networked.IsMine;
                if (mine != _owned.Contains(transform))
                {
                    transform.Forget();
                    if (mine) _owned.Add(transform);
                    else _owned.Remove(transform);
                }

                if (!mine || !transform.GameObject.ActiveInHierarchy) continue;

                double step = transform.Interval;
                if (Math.Floor(Now / step) == Math.Floor(transform.LastSent / step) && Now - transform.LastSent < step * 1.5) continue;
                transform.LastSent = Now;

                Vector3 position = transform.Transform.WorldPosition;
                Quaternion rotation = transform.Transform.WorldRotation;
                transform.Sent(Now, position, rotation);

                Span<byte> at = _moves.AsSpan(11 + count * 32);
                BinaryPrimitives.WriteUInt32LittleEndian(at, networked.NetworkId);
                BinaryPrimitives.WriteSingleLittleEndian(at[4..], position.X);
                BinaryPrimitives.WriteSingleLittleEndian(at[8..], position.Y);
                BinaryPrimitives.WriteSingleLittleEndian(at[12..], position.Z);
                BinaryPrimitives.WriteSingleLittleEndian(at[16..], rotation.X);
                BinaryPrimitives.WriteSingleLittleEndian(at[20..], rotation.Y);
                BinaryPrimitives.WriteSingleLittleEndian(at[24..], rotation.Z);
                BinaryPrimitives.WriteSingleLittleEndian(at[28..], rotation.W);
                if (++count == MovesPerMessage)
                {
                    SendMoves(count);
                    count = 0;
                }
            }

            if (count > 0) SendMoves(count);
        }

        private static void SendMoves(int count)
        {
            _moves[0] = TransformsMessage;
            BinaryPrimitives.WriteDoubleLittleEndian(_moves.AsSpan(1), Now);
            BinaryPrimitives.WriteUInt16LittleEndian(_moves.AsSpan(9), (ushort)count);
            Network.Broadcast(_moves.AsSpan(0, 11 + count * 32), SendMode.Unreliable);
        }

        private static void ReceiveTransforms(PeerId from, ReadOnlySpan<byte> data)
        {
            if (data.Length < 11) return;
            double sentAt = BinaryPrimitives.ReadDoubleLittleEndian(data[1..]);
            int count = Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data[9..]), (data.Length - 11) / 32);
            Clock(from).Heard(sentAt);

            for (int i = 0; i < count; i++)
            {
                ReadOnlySpan<byte> at = data[(11 + i * 32)..];
                if (Find(BinaryPrimitives.ReadUInt32LittleEndian(at)) is not { } moved || moved.IsMine) continue;

                // Only from whoever's in charge of it (a message from before it changed hands is no use).
                if (moved.OwnerPeer != from) continue;
                var position = new Vector3(BinaryPrimitives.ReadSingleLittleEndian(at[4..]), BinaryPrimitives.ReadSingleLittleEndian(at[8..]),
                    BinaryPrimitives.ReadSingleLittleEndian(at[12..]));
                var rotation = new Quaternion(BinaryPrimitives.ReadSingleLittleEndian(at[16..]), BinaryPrimitives.ReadSingleLittleEndian(at[20..]),
                    BinaryPrimitives.ReadSingleLittleEndian(at[24..]), BinaryPrimitives.ReadSingleLittleEndian(at[28..]));
                moved.GetComponent<NetworkTransform>()?.Receive(sentAt, position, rotation);
            }
        }
    }
}
