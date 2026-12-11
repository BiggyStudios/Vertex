using System.Numerics;

namespace Vertex.Audio
{
    /// <summary>The kind of room a reverb sounds like: how big, how hard its walls, how long the sound rings on.</summary>
    public enum ReverbRoom
    {
        Room,
        Bathroom,
        StoneRoom,
        Hall,
        Cave,
        Arena,
        Hangar,
        Corridor,
        StoneCorridor,
        Sewer,
        Forest,
        City,
        Mountains,
        Underwater
    }

    /// <summary>
    /// A place in the world where sounds ring as in a room of its kind: a cave, a hall, a sewer. While the listener is
    /// within <see cref="Radius"/> of it, sounds get its reverb in full; it fades out over <see cref="FadeDistance"/>
    /// beyond. Where zones overlap, their rooms blend by how near each is. Groups of the <see cref="AudioMixer"/> with
    /// Reverb Zones off (music, menus) aren't touched.
    /// </summary>
    public sealed class ReverbZone : Component
    {
        [Tooltip("The kind of room it sounds like")]
        public ReverbRoom Room { get; set; } = ReverbRoom.Cave;

        [Tooltip("Within this many metres of it the reverb is full")]
        public float Radius { get; set; } = 10f;

        [Tooltip("How many metres beyond the radius it takes to fade away")]
        public float FadeDistance { get; set; } = 5f;

        [Tooltip("How much reverb, at most: 1 full")]
        [Range(0f, 1f)]
        public float Amount { get; set; } = 1f;

        /// <summary>How much of it is heard from <paramref name="listener"/>: 1 inside its radius, 0 past its fade.</summary>
        public float StrengthAt(Vector3 listener)
        {
            float distance = Vector3.Distance(listener, Transform.WorldPosition);
            float radius = MathF.Max(Radius, 0f);
            if (distance <= radius) return Math.Clamp(Amount, 0f, 1f);
            float fade = MathF.Max(FadeDistance, 0f);
            if (fade <= 0f || distance >= radius + fade) return 0f;
            float t = 1f - (distance - radius) / fade;
            return Math.Clamp(Amount, 0f, 1f) * t * t * (3f - 2f * t);
        }

        protected internal override void OnDrawGizmosSelected()
        {
            Gizmos.Color = new Color(0.45f, 0.75f, 1f, 1f);
            Gizmos.DrawWireSphere(Transform.WorldPosition, MathF.Max(Radius, 0f));
            Gizmos.Color = new Color(0.45f, 0.75f, 1f, 0.4f);
            Gizmos.DrawWireSphere(Transform.WorldPosition, MathF.Max(Radius, 0f) + MathF.Max(FadeDistance, 0f));
        }

        /// <summary>
        /// The reverb the listener at <paramref name="listener"/> is in: the rooms of the zones reaching it blended by
        /// strength, and how strong (the strongest zone's).
        /// </summary>
        internal static (ReverbShape Shape, float Level) Around(Scene scene, Vector3 listener)
        {
            ReverbShape sum = default;
            float total = 0f, strongest = 0f;
            foreach (ReverbZone zone in scene.FindComponents<ReverbZone>())
            {
                if (!zone.Enabled || !zone.GameObject.ActiveInHierarchy) continue;
                float strength = zone.StrengthAt(listener);
                if (strength <= 0f) continue;
                sum = sum.Plus(ReverbShape.Of(zone.Room), strength);
                total += strength;
                strongest = MathF.Max(strongest, strength);
            }

            return total > 0f ? (sum.Scaled(1f / total), strongest) : (ReverbShape.Of(ReverbRoom.Room), 0f);
        }
    }

    /// <summary>
    /// The settings of OpenAL's reverb for a kind of room (from the EFX presets): how dense and diffuse, how quickly the
    /// high sound dies, how long it rings, how loud and late the first reflections and the tail are.
    /// </summary>
    internal readonly record struct ReverbShape(float Density, float Diffusion, float Gain, float GainHF, float DecayTime, float DecayHFRatio,
        float ReflectionsGain, float ReflectionsDelay, float LateGain, float LateDelay, float AirAbsorptionHF, float LimitHigh)
    {
        public static ReverbShape Of(ReverbRoom room) => room switch
        {
            ReverbRoom.Bathroom => new(0.1715f, 1f, 0.3162f, 0.2512f, 1.49f, 0.54f, 0.6531f, 0.007f, 3.2734f, 0.011f, 0.9943f, 1f),
            ReverbRoom.StoneRoom => new(1f, 1f, 0.3162f, 0.7079f, 2.31f, 0.64f, 0.4411f, 0.012f, 1.1003f, 0.017f, 0.9943f, 1f),
            ReverbRoom.Hall => new(1f, 1f, 0.3162f, 0.5623f, 3.92f, 0.7f, 0.2427f, 0.02f, 0.9977f, 0.029f, 0.9943f, 1f),
            ReverbRoom.Cave => new(1f, 1f, 0.3162f, 1f, 2.91f, 1.3f, 0.5f, 0.015f, 0.7063f, 0.022f, 0.9943f, 0f),
            ReverbRoom.Arena => new(1f, 1f, 0.3162f, 0.4477f, 7.24f, 0.33f, 0.2612f, 0.02f, 1.0186f, 0.03f, 0.9943f, 1f),
            ReverbRoom.Hangar => new(1f, 1f, 0.3162f, 0.3162f, 10.05f, 0.23f, 0.5f, 0.02f, 1.256f, 0.03f, 0.9943f, 1f),
            ReverbRoom.Corridor => new(0.3645f, 1f, 0.3162f, 0.7079f, 1.49f, 0.59f, 0.2458f, 0.007f, 1.6615f, 0.011f, 0.9943f, 1f),
            ReverbRoom.StoneCorridor => new(1f, 1f, 0.3162f, 0.7612f, 2.7f, 0.79f, 0.2472f, 0.013f, 1.5758f, 0.02f, 0.9943f, 1f),
            ReverbRoom.Sewer => new(0.3071f, 0.8f, 0.3162f, 0.3162f, 2.81f, 0.14f, 1.6387f, 0.014f, 3.2471f, 0.021f, 0.9943f, 1f),
            ReverbRoom.Forest => new(1f, 0.3f, 0.3162f, 0.0224f, 1.49f, 0.54f, 0.0525f, 0.162f, 0.7682f, 0.088f, 0.9943f, 1f),
            ReverbRoom.City => new(1f, 0.5f, 0.3162f, 0.3981f, 1.49f, 0.67f, 0.073f, 0.007f, 0.1427f, 0.011f, 0.9943f, 1f),
            ReverbRoom.Mountains => new(1f, 0.27f, 0.3162f, 0.0562f, 1.49f, 0.21f, 0.0407f, 0.3f, 0.1919f, 0.1f, 0.9943f, 0f),
            ReverbRoom.Underwater => new(0.3645f, 1f, 0.3162f, 0.01f, 1.49f, 0.1f, 0.5963f, 0.007f, 7.0795f, 0.011f, 0.9943f, 1f),
            _ => new(0.4287f, 1f, 0.3162f, 0.5929f, 0.4f, 0.83f, 0.1503f, 0.002f, 1.0629f, 0.003f, 0.9943f, 1f)
        };

        public ReverbShape Plus(ReverbShape other, float weight) => new(
            Density + other.Density * weight, Diffusion + other.Diffusion * weight, Gain + other.Gain * weight, GainHF + other.GainHF * weight,
            DecayTime + other.DecayTime * weight, DecayHFRatio + other.DecayHFRatio * weight, ReflectionsGain + other.ReflectionsGain * weight,
            ReflectionsDelay + other.ReflectionsDelay * weight, LateGain + other.LateGain * weight, LateDelay + other.LateDelay * weight,
            AirAbsorptionHF + other.AirAbsorptionHF * weight, LimitHigh + other.LimitHigh * weight);

        public ReverbShape Scaled(float by) => default(ReverbShape).Plus(this, by);
    }
}
