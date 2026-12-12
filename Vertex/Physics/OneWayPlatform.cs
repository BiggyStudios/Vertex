using System.Numerics;

namespace Vertex.Physics
{
    /// <summary>
    /// Makes the collider on its object solid from above only: things jump up through it from below, pass through its
    /// sides, and land on its top, as a platformer's ledges and clouds are. "Up" is the object's up (its green arrow), so
    /// turn it to make a wall that only lets things through one way. Works with rigidbodies (2D or 3D) and Character
    /// Controllers. <see cref="LetThrough"/> lets one thing drop down through it, as pressing down does in many games.
    /// </summary>
    public sealed class OneWayPlatform : Component
    {
        [Tooltip("How much of its top things can land on, as an angle in degrees: 180 is the whole top, less leaves its rounded corners and edges for things to slip past")]
        [Range(1f, 180f)]
        public float SurfaceArc { get; set; } = 160f;

        // Things let through for now, and until when (in the game's time).
        private readonly Dictionary<GameObject, float> _letThrough = new();

        /// <summary>
        /// Lets <paramref name="who"/> (and the colliders under it) fall through it for <paramref name="seconds"/>: a
        /// player dropping down from a ledge.
        /// </summary>
        public void LetThrough(GameObject who, float seconds = 0.4f) => _letThrough[who] = Time.TotalTime + MathF.Max(seconds, 0f);

        /// <summary>Whether <paramref name="who"/> is being let through just now.</summary>
        public bool IsLettingThrough(GameObject who)
        {
            for (GameObject? at = who; at != null; at = at.Transform.Parent?.GameObject)
            {
                if (_letThrough.TryGetValue(at, out float until) && until > Time.TotalTime) return true;
            }

            return false;
        }

        /// <summary>Forgets those let through whose time is up.</summary>
        internal void Tidy()
        {
            if (_letThrough.Count == 0) return;
            foreach ((GameObject who, float until) in _letThrough.ToList())
            {
                if (until <= Time.TotalTime || who.IsDestroyed) _letThrough.Remove(who);
            }
        }

        /// <summary>Its up in the world, and the least a contact's push may point along it to count as landing on top.</summary>
        internal (Vector3 Up, float LeastAlong) Surface
        {
            get
            {
                Vector3 up = Transform.Up;
                float half = Math.Clamp(SurfaceArc, 1f, 180f) * 0.5f * MathF.PI / 180f;
                return (up, MathF.Cos(half));
            }
        }
    }
}
