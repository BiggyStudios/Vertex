using System.Numerics;

using Vertex.Physics;

namespace Vertex.Networking
{
    /// <summary>
    /// Where another player saw this machine's things when they did something. Other players see what this machine is in
    /// charge of a little in the past: the message took time to reach them, they show it a moment behind to keep it
    /// smooth (<see cref="NetworkTransform"/>), and what they did took time to come back. So a host deciding whether a
    /// player's shot hit should check where its target was <em>on their screen</em>, not where it is now:
    /// <code>
    /// [Rpc] void Fire(Vector3 from, Vector3 direction)
    /// {
    ///     using (LagCompensation.Rewind(NetworkScene.RpcSender))
    ///     {
    ///         if (Scene.Physics.Raycast(from, direction, 100f, out RaycastHit hit)) ...
    ///     }
    /// }
    /// </code>
    /// Only things this machine is in charge of can be put back (it alone knows where they were), and only the last
    /// <see cref="MostRewind"/> seconds.
    /// </summary>
    public static class LagCompensation
    {
        /// <summary>
        /// The furthest back things are put (seconds): a player on a slow line gets no more than this, so they can't hit
        /// what was long gone from everyone else's screen.
        /// </summary>
        public static float MostRewind { get; set; } = 0.4f;

        /// <summary>
        /// How long ago (seconds) what <paramref name="viewer"/> did just now was seen by them, for something of this
        /// machine's moved by <paramref name="moves"/>: the round trip to them and back, plus how far behind they show it.
        /// 0 for this machine's own player, or one whose round trip isn't known yet.
        /// </summary>
        public static float Behind(PeerId viewer, NetworkTransform moves)
        {
            if (!Network.InSession || viewer == Network.LocalPeer || NetworkScene.ClockOf(viewer) is not { RoundTrip: >= 0 } clock) return 0f;
            return Math.Clamp((float)clock.RoundTrip + moves.Interval + clock.TheirMargin, 0f, MostRewind);
        }

        /// <summary>
        /// Where <paramref name="moves"/>'s object was on <paramref name="viewer"/>'s screen when they did what just came
        /// in from them. For one this machine isn't in charge of, where it is here.
        /// </summary>
        public static (Vector3 Position, Quaternion Rotation) SeenBy(NetworkTransform moves, PeerId viewer)
        {
            if (moves.Networked is not { IsMine: true }) return (moves.Transform.WorldPosition, moves.Transform.WorldRotation);
            return moves.WasAt(NetworkScene.Now - Behind(viewer, moves));
        }

        /// <summary>
        /// Puts the physics bodies of everything this machine is in charge of where <paramref name="viewer"/> saw them,
        /// until the returned scope ends: raycasts and sphere casts in it hit what they saw. Transforms don't move, and
        /// nothing steps meanwhile, so keep it to the checks.
        /// </summary>
        public static Rewound Rewind(PeerId viewer) => Rewind(viewer, Scene.Active);

        /// <summary><see cref="Rewind(PeerId)"/> in <paramref name="scene"/>.</summary>
        public static Rewound Rewind(PeerId viewer, Scene scene)
        {
            if (!Network.InSession || viewer == Network.LocalPeer) return default;

            PhysicsWorld physics = scene.Physics;
            var shifted = new List<PhysicsWorld.Shifted>();
            foreach (NetworkTransform moves in NetworkScene.Transforms)
            {
                if (moves.Networked is not { IsMine: true } || moves.GameObject.Scene != scene || !moves.GameObject.ActiveInHierarchy) continue;

                Transform transform = moves.Transform;
                (Vector3 position, Quaternion rotation) = SeenBy(moves, viewer);
                if (Vector3.DistanceSquared(position, transform.WorldPosition) < 1e-8f && Quaternion.Dot(rotation, transform.WorldRotation) > 0.99999f) continue;
                physics.ShiftForQueries(moves.GameObject, transform.WorldPosition, transform.WorldRotation, position, rotation, shifted);
            }

            return new Rewound(physics, shifted);
        }

        /// <summary>Things put back in time by <see cref="Rewind(PeerId)"/>: ending it puts them where they are now.</summary>
        public readonly struct Rewound : IDisposable
        {
            private readonly PhysicsWorld? _physics;
            private readonly List<PhysicsWorld.Shifted>? _shifted;

            internal Rewound(PhysicsWorld physics, List<PhysicsWorld.Shifted> shifted)
            {
                _physics = physics;
                _shifted = shifted;
            }

            /// <summary>How many bodies were put back in time.</summary>
            public int Bodies => _shifted?.Count ?? 0;

            public void Dispose()
            {
                if (_physics != null && _shifted != null) _physics.PutBack(_shifted);
            }
        }
    }
}
