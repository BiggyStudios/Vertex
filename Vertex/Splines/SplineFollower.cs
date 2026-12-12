using System.Numerics;

using Vertex.Physics;

namespace Vertex.Splines
{
    /// <summary>What a <see cref="SplineFollower"/> does at the end of its spline.</summary>
    public enum SplineLoop
    {
        /// <summary>Stops there.</summary>
        Once,

        /// <summary>Starts again from the beginning (round and round, on a closed spline).</summary>
        Loop,

        /// <summary>Turns back, there and back for ever: a moving platform, a guard's patrol.</summary>
        PingPong
    }

    /// <summary>
    /// Moves its object along a <see cref="Spline"/> at a steady speed: a train on its rails, a camera on a dolly, a
    /// patrol route, a moving platform. With a Rigidbody (kinematic, for a platform) it moves in physics steps, so what
    /// stands on it is carried along.
    /// </summary>
    public sealed class SplineFollower : Component
    {
        [Tooltip("The spline it follows. With none, the one on its parent")]
        public Spline? Spline { get; set; }

        [Tooltip("How fast it goes, in units a second. Less than 0 goes backwards")]
        public float Speed { get; set; } = 2f;

        [Tooltip("How far along the spline it is, in units: where it starts")]
        public float Distance { get; set; }

        [Tooltip("What it does at the end: stop, start again, or turn back")]
        public SplineLoop Loop { get; set; } = SplineLoop.Loop;

        [Tooltip("Turns to face along the spline, its up the spline's (a road's banking, a coaster's loops)")]
        public bool FaceForward { get; set; } = true;

        [Tooltip("Where it is from the spline: x to its right, y up, z ahead, in units")]
        public Vector3 Offset { get; set; }

        [Tooltip("Starts moving as soon as the game does")]
        public bool PlayOnStart { get; set; } = true;

        /// <summary>Whether it's moving.</summary>
        public bool IsPlaying { get; private set; }

        /// <summary>Raised when it reaches an end: the end of a Once, each end of a PingPong, each lap of a Loop.</summary>
        public event Action? ReachedEnd;

        /// <summary>How far along it is, from 0 to 1.</summary>
        public float T => SplineToFollow is { } spline ? spline.TAtDistance(Distance) : 0f;

        // Which way it's going along a PingPong: 1 as Speed says, -1 coming back.
        private float _heading = 1f;

        /// <summary>The spline it follows: its own, or its parent's.</summary>
        public Spline? SplineToFollow => Spline ?? Transform.Parent?.GameObject.GetComponent<Spline>();

        /// <summary>Starts moving.</summary>
        public void Play() => IsPlaying = true;

        /// <summary>Stops where it is.</summary>
        public void Stop() => IsPlaying = false;

        protected internal override void Start()
        {
            IsPlaying = PlayOnStart;
            Place();
        }

        // Moved in physics steps when it's a body, so what it carries moves with it; otherwise each frame.
        protected internal override void Update()
        {
            if (GetComponent<Rigidbody>() == null) Move(Time.DeltaTime);
        }

        protected internal override void FixedUpdate()
        {
            if (GetComponent<Rigidbody>() != null) Move(Time.FixedDeltaTime);
        }

        private void Move(float deltaTime)
        {
            if (!IsPlaying || SplineToFollow is not { } spline) return;

            float length = spline.Length;
            if (length <= 1e-5f) return;

            Distance += Speed * _heading * deltaTime;
            bool forwards = Speed * _heading >= 0f;
            bool past = forwards ? Distance >= length : Distance <= 0f;
            if (past && !(spline.Closed && Loop == SplineLoop.Loop))
            {
                switch (Loop)
                {
                    case SplineLoop.Once:
                        Distance = Math.Clamp(Distance, 0f, length);
                        IsPlaying = false;
                        break;
                    case SplineLoop.PingPong:
                        // Bounced back by however far it went past.
                        Distance = forwards ? length - (Distance - length) : -Distance;
                        Distance = Math.Clamp(Distance, 0f, length);
                        _heading = -_heading;
                        break;
                    default:
                        Distance = forwards ? Distance - length : Distance + length;
                        break;
                }

                ReachedEnd?.Invoke();
            }
            else if (past)
            {
                Distance -= MathF.Floor(Distance / length) * length;
                ReachedEnd?.Invoke();
            }

            Place();
        }

        /// <summary>Puts it where <see cref="Distance"/> says, facing along the spline if it should.</summary>
        public void Place()
        {
            if (SplineToFollow is not { } spline || spline.SegmentCount == 0) return;

            float t = spline.TAtDistance(Distance);
            Vector3 position = spline.PositionAt(t), forward = spline.DirectionAt(t), up = spline.UpAt(t);
            // Facing the way it's going, on a PingPong's way back too.
            if (Speed * _heading < 0f) forward = -forward;
            Vector3 right = Vector3.Normalize(Vector3.Cross(up, forward));
            Transform.WorldPosition = position + right * Offset.X + up * Offset.Y + forward * Offset.Z;
            if (FaceForward) Transform.WorldRotation = MathHelper.LookRotation(forward, up);
        }
    }
}
