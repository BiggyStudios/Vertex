using System.Numerics;

using Vertex.Physics;

namespace Vertex.Networking
{
    /// <summary>
    /// Shows an object's moves on everyone's machine: its owner sends where it is several times a second, stamped with
    /// its clock, and everyone else's copy plays those moves back a steady moment behind, gliding between them however
    /// unevenly they arrive. When updates are late, a copy carries on the way it was going for a little while, and if
    /// that guess was wrong it works the difference off smoothly instead of jumping. A guess never takes a character (one
    /// with a <see cref="CharacterController"/>) through a floor or a wall. Needs a <see cref="NetworkObject"/>
    /// (one's added if it hasn't).
    /// <para>
    /// How far behind copies are is worked out for each player's line as it goes: about one update's gap, plus twice
    /// how late their updates usually are. The owner keeps a second of where it was, for <see cref="LagCompensation"/>.
    /// </para>
    /// </summary>
    public sealed class NetworkTransform : Component
    {
        /// <summary>How many times a second the owner sends where it is. More is smoother and closer, and costs more.</summary>
        [Range(1f, 60f)]
        public float SendRate { get; set; } = 20f;

        /// <summary>How quickly a copy works off a wrong guess (made while updates were late): higher is snappier.</summary>
        public float Smoothing { get; set; } = 18f;

        /// <summary>
        /// Moving faster than this (metres a second) between two updates counts as a jump, not a move: the copy goes
        /// straight there instead of racing across.
        /// </summary>
        public float TeleportSpeed { get; set; } = 50f;

        /// <summary>The longest a copy carries on past the last update it has before stopping to wait (seconds).</summary>
        internal const float MostGuess = 0.25f;

        /// <summary>How much of its past the owner keeps, for lag compensation (seconds).</summary>
        internal const double HistoryLength = 1.0;

        // One update: when it was sent (the owner's clock) and where it was.
        internal readonly record struct Pose(double Time, Vector3 Position, Quaternion Rotation);

        private NetworkObject? _networked;
        private CharacterController? _character;

        // A copy's updates, oldest first (the owner's clock), or the owner's own past (its own clock).
        private readonly List<Pose> _poses = new();
        private Vector3 _error;
        private Quaternion _turnError = Quaternion.Identity;
        private bool _shown;

        internal NetworkObject? Networked => _networked;

        // The owner: when it last sent where it was (the network clock).
        internal double LastSent = double.NegativeInfinity;

        /// <summary>Seconds between updates.</summary>
        internal float Interval => 1f / Math.Clamp(SendRate, 1f, 60f);

        protected internal override void Start()
        {
            _networked = GameObject.GetComponent<NetworkObject>() ?? GameObject.AddComponent<NetworkObject>();
            _character = GameObject.GetComponent<CharacterController>();
            NetworkScene.Register(this);
        }

        protected internal override void OnDestroy() => NetworkScene.Unregister(this);

        protected internal override void Update()
        {
            if (_networked == null || !Network.InSession || _networked.IsMine) return;
            Follow(Time.UnscaledDeltaTime);
        }

        /// <summary>Where the copy should be now: its updates played back a moment behind its owner's clock.</summary>
        internal void Follow(float deltaTime)
        {
            if (_poses.Count == 0 || _networked == null) return;
            if (NetworkScene.ClockOf(_networked.OwnerPeer) is not { } clock) return;

            (Vector3 position, Quaternion rotation) = Sample(clock.Now - clock.Behind(Interval));
            float fade = Smoothing <= 0f ? 0f : MathF.Exp(-Smoothing * deltaTime);
            _error *= fade;
            _turnError = Quaternion.Slerp(Quaternion.Identity, _turnError, fade);
            Transform.WorldPosition = position + _error;
            Transform.WorldRotation = Quaternion.Normalize(_turnError * rotation);
            _shown = true;
        }

        /// <summary>
        /// Where the updates put it at <paramref name="time"/> (the owner's clock): between the two either side, or past
        /// the last carried on as it was going, for a little while.
        /// </summary>
        internal (Vector3 Position, Quaternion Rotation) Sample(double time)
        {
            if (_poses.Count == 0) return (Transform.WorldPosition, Transform.WorldRotation);

            Pose first = _poses[0];
            if (time <= first.Time) return (first.Position, first.Rotation);

            for (int i = 1; i < _poses.Count; i++)
            {
                Pose after = _poses[i];
                if (time > after.Time) continue;

                Pose before = _poses[i - 1];
                double gap = after.Time - before.Time;
                if (Jumped(before, after)) return (before.Position, before.Rotation);
                float t = gap <= 0 ? 1f : (float)((time - before.Time) / gap);
                return (Vector3.Lerp(before.Position, after.Position, t), Quaternion.Slerp(before.Rotation, after.Rotation, t));
            }

            // Past the last update: carry on as the last two showed it going, for a little while.
            Pose last = _poses[^1];
            if (_poses.Count < 2) return (last.Position, last.Rotation);
            Pose previous = _poses[^2];
            double between = last.Time - previous.Time;
            if (between <= 0 || Jumped(previous, last)) return (last.Position, last.Rotation);
            float on = (float)Math.Min(time - last.Time, MostGuess);
            Vector3 velocity = (last.Position - previous.Position) / (float)between;
            return (last.Position + Unblocked(last.Position, velocity * on), last.Rotation);
        }

        /// <summary>
        /// How much of <paramref name="move"/> a character at <paramref name="from"/> could really make: along until it meets a
        /// wall, then down until it meets the floor. The updates of someone landing say they're falling, and a late next one
        /// had their copy fall on through the floor.
        /// </summary>
        private Vector3 Unblocked(Vector3 from, Vector3 move)
        {
            if (_character is not { Enabled: true } character || move == Vector3.Zero) return move;
            const float gap = 0.05f;
            PhysicsWorld physics = GameObject.Scene.Physics;
            Vector3 foot = from + Vector3.UnitY * (character.Radius + gap);

            // A ball as wide as it is: along above what it would step over, down from just above its feet.
            var along = new Vector3(move.X, 0f, move.Z);
            if (physics.SphereCast(foot + Vector3.UnitY * character.StepHeight, character.Radius, along, along.Length(), out RaycastHit wall, character))
            {
                along *= MathF.Max(wall.Distance - gap, 0f) / along.Length();
            }

            float up = move.Y;
            if (up < 0f && physics.SphereCast(foot + along, character.Radius, -Vector3.UnitY, gap - up, out RaycastHit floor, character))
            {
                up = -MathF.Max(floor.Distance - gap, 0f);
            }

            return along + Vector3.UnitY * up;
        }

        private bool Jumped(Pose from, Pose to)
        {
            double gap = Math.Max(to.Time - from.Time, 1e-4);
            return Vector3.Distance(from.Position, to.Position) / gap > TeleportSpeed;
        }

        /// <summary>
        /// An update from the owner, sent at <paramref name="time"/> on its clock. The first one, or one after a jump, puts
        /// the copy straight there. Arriving after the copy had to guess, any difference it makes to where the copy is now
        /// is worked off over the next moments rather than jumped.
        /// </summary>
        internal void Receive(double time, Vector3 position, Quaternion rotation)
        {
            // The same one twice (sent again, or out of order) adds nothing.
            foreach (Pose known in _poses)
            {
                if (known.Time == time) return;
            }

            double now = _networked != null && NetworkScene.ClockOf(_networked.OwnerPeer) is { } clock ? clock.Now - clock.Behind(Interval) : time;
            (Vector3 Position, Quaternion Rotation)? was = _shown ? Sample(now) : null;

            var pose = new Pose(time, position, rotation);
            int at = _poses.Count;
            while (at > 0 && _poses[at - 1].Time > time) at--;
            bool jumped = at > 0 && Jumped(_poses[at - 1], pose);
            _poses.Insert(at, pose);

            if (!_shown || jumped && now >= time)
            {
                // Straight there: the first time, or a jump that's already due.
                _poses.RemoveRange(0, at);
                _error = Vector3.Zero;
                _turnError = Quaternion.Identity;
                Transform.WorldPosition = position;
                Transform.WorldRotation = rotation;
                _shown = true;
            }
            else if (!jumped && was is { } before)
            {
                // Where it should be now may have moved (it was guessing): glide the difference off.
                (Vector3 Position, Quaternion Rotation) after = Sample(now);
                _error += before.Position - after.Position;
                _turnError = Quaternion.Normalize(_turnError * before.Rotation * Quaternion.Inverse(after.Rotation));
                if (_error.Length() > 4f)
                {
                    // Too far out to glide: the guess was badly wrong.
                    _error = Vector3.Zero;
                    _turnError = Quaternion.Identity;
                }
            }

            // Only what's still to be shown, and the one before it, are kept.
            while (_poses.Count > 2 && _poses[1].Time < now) _poses.RemoveAt(0);
            while (_poses.Count > 64) _poses.RemoveAt(0);
        }

        /// <summary>The owner: remembers where it was sent to be at <paramref name="time"/>, for lag compensation.</summary>
        internal void Sent(double time, Vector3 position, Quaternion rotation)
        {
            _poses.Add(new Pose(time, position, rotation));
            while (_poses.Count > 2 && _poses[0].Time < time - HistoryLength) _poses.RemoveAt(0);
        }

        /// <summary>The owner: where it was at <paramref name="time"/> (its clock), as the updates sent then put it.</summary>
        internal (Vector3 Position, Quaternion Rotation) WasAt(double time)
        {
            if (_poses.Count == 0 || time < _poses[^1].Time) return _poses.Count == 0 ? (Transform.WorldPosition, Transform.WorldRotation) : Sample(time);

            // Since the last one sent: between that and where it is now.
            Pose last = _poses[^1];
            double since = NetworkScene.Now - last.Time;
            float t = since <= 0 ? 1f : (float)Math.Clamp((time - last.Time) / since, 0, 1);
            return (Vector3.Lerp(last.Position, Transform.WorldPosition, t), Quaternion.Slerp(last.Rotation, Transform.WorldRotation, t));
        }

        /// <summary>Forgets every update (ownership changed hands, or the session ended).</summary>
        internal void Forget()
        {
            _poses.Clear();
            LastSent = double.NegativeInfinity;
            _error = Vector3.Zero;
            _turnError = Quaternion.Identity;
            _shown = false;
        }
    }
}
