using System.Numerics;

namespace Vertex.Rendering
{
    /// <summary>What shape of light a <see cref="Light2D"/> gives.</summary>
    public enum Light2DType
    {
        /// <summary>The same light everywhere: the scene's daylight or moonlight, under the others.</summary>
        Global,

        /// <summary>A circle of light round the object, fading out to its radius: a torch, a lamp, a glowing pickup.</summary>
        Point,

        /// <summary>A cone of light along the object's up (its green arrow), fading out to its radius: a flashlight, a street lamp.</summary>
        Spot
    }

    /// <summary>
    /// Lights a 2D game's sprites and tilemaps (those with Lit on, as they are unless changed). Once a scene has any 2D
    /// light, lit sprites are as bright as the light on them: dark where none reach, so give the scene a Global light for
    /// its overall brightness and Point and Spot lights round torches and windows. Lights only reach across the picture
    /// (X and Y): how near or far along Z doesn't matter. A scene with no 2D lights draws its sprites as they are.
    /// 3D meshes aren't lit by them; they have <see cref="Light"/>.
    /// </summary>
    public sealed class Light2D : Component
    {
        /// <summary>The most 2D lights drawn at once in a view; the nearest are kept.</summary>
        public const int MaxInView = 64;

        [Tooltip("Global lights everything the same; Point lights a circle round it; Spot lights a cone along its up")]
        public Light2DType Type { get; set; } = Light2DType.Point;

        public Color Color { get; set; } = Color.White;

        [Tooltip("How bright it is: 1 shows sprites as they are where it's full, more makes them glow")]
        [Range(0f, 4f)]
        public float Intensity { get; set; } = 1f;

        [Tooltip("How far it reaches, in units, before the object's scale")]
        [ShowWhen(nameof(Type), Light2DType.Point, Light2DType.Spot)]
        public float Radius { get; set; } = 4f;

        [Tooltip("How far out it stays full brightness before it starts to fade, in units")]
        [ShowWhen(nameof(Type), Light2DType.Point, Light2DType.Spot)]
        public float InnerRadius { get; set; }

        [Tooltip("How it fades towards its edge: 1 evenly, more fading sooner, less staying bright further out")]
        [Range(0.1f, 4f), ShowWhen(nameof(Type), Light2DType.Point, Light2DType.Spot)]
        public float Falloff { get; set; } = 1f;

        [Tooltip("How wide its cone is, edge to edge, in degrees")]
        [Range(1f, 360f), ShowWhen(nameof(Type), Light2DType.Spot)]
        public float SpotAngle { get; set; } = 60f;

        [Tooltip("How much of the cone's edge fades out: 0 a hard edge, 1 fading from the middle")]
        [Range(0f, 1f), ShowWhen(nameof(Type), Light2DType.Spot)]
        public float SpotSoftness { get; set; } = 0.3f;

        [Tooltip("The layers of sprites and tiles it lights")]
        public LayerMask Layers { get; set; } = LayerMask.Everything;

        /// <summary>How far it reaches in the world: <see cref="Radius"/> times the object's larger scale across the picture.</summary>
        public float WorldRadius
        {
            get
            {
                Vector3 scale = Transform.WorldScale;
                return MathF.Max(Radius, 0f) * MathF.Max(MathF.Abs(scale.X), MathF.Abs(scale.Y));
            }
        }

        /// <summary>How bright it is at <paramref name="point"/>, 0 to 1 (before colour and intensity), as the shaders work it out.</summary>
        public float BrightnessAt(Vector3 point) => Brightness(Data, point);

        /// <summary>How bright <paramref name="light"/> is at <paramref name="point"/>, 0 to 1: the sprite shader's sum, one light of it.</summary>
        internal static float Brightness(in Light2DData light, Vector3 point)
        {
            if (light.Radius < 0f) return 1f;

            var offset = new Vector2(point.X - light.Position.X, point.Y - light.Position.Y);
            float distance = offset.Length();
            if (distance >= light.Radius) return 0f;

            float brightness = MathF.Pow(1f - SmoothStep(light.InnerRadius, light.Radius, distance), light.Falloff);
            if (light.ConeOuter >= -1f && distance > 1e-4f) brightness *= SmoothStep(light.ConeOuter, light.ConeInner, Vector2.Dot(offset / distance, light.Direction));
            return brightness;
        }

        /// <summary>The cosines of half the cone's angle at its edge and where its edge starts to fade.</summary>
        internal (float Outer, float Inner) Cone
        {
            get
            {
                float half = Math.Clamp(SpotAngle, 1f, 360f) * 0.5f * MathF.PI / 180f;
                float innerHalf = half * (1f - Math.Clamp(SpotSoftness, 0f, 1f));
                float outer = MathF.Cos(half), inner = MathF.Cos(innerHalf);
                // A hard edge still needs a sliver to fade across.
                return (outer, MathF.Max(inner, outer + 1e-4f));
            }
        }

        private static float SmoothStep(float from, float to, float x)
        {
            float t = Math.Clamp((x - from) / (MathF.Max(to - from, 1e-6f)), 0f, 1f);
            return t * t * (3f - 2f * t);
        }


        /// <summary>Its reach (and where it starts to fade), and a spot's cone, while it's selected in the editor.</summary>
        protected internal override void OnDrawGizmosSelected()
        {
            if (Type == Light2DType.Global) return;

            Light2DData light = Data;
            Gizmos.Color = Color with { A = 1f };
            float from = 0f, to = MathF.Tau;
            if (Type == Light2DType.Spot && SpotAngle < 360f)
            {
                float facing = MathF.Atan2(light.Direction.Y, light.Direction.X), half = Math.Clamp(SpotAngle, 1f, 360f) * MathF.PI / 360f;
                (from, to) = (facing - half, facing + half);
                Gizmos.DrawLine(light.Position, Around(light.Position, light.Radius, from));
                Gizmos.DrawLine(light.Position, Around(light.Position, light.Radius, to));
            }

            Arc(light.Position, light.Radius, from, to);
            if (light.InnerRadius > 0.001f)
            {
                Gizmos.Color = Color with { A = 0.45f };
                Arc(light.Position, light.InnerRadius, from, to);
            }
        }

        private static Vector3 Around(Vector3 centre, float radius, float angle) => centre + new Vector3(MathF.Cos(angle), MathF.Sin(angle), 0f) * radius;

        private static void Arc(Vector3 centre, float radius, float from, float to)
        {
            int segments = Math.Max((int)(48f * (to - from) / MathF.Tau), 4);
            for (int i = 0; i < segments; i++)
            {
                Gizmos.DrawLine(Around(centre, radius, from + (to - from) * i / segments), Around(centre, radius, from + (to - from) * (i + 1) / segments));
            }
        }

        /// <summary>It as the shaders take it.</summary>
        internal Light2DData Data
        {
            get
            {
                Vector3 color = Shaders.FrameUniforms.ToLinear(Color) * MathF.Max(Intensity, 0f);
                if (Type == Light2DType.Global) return new Light2DData(Vector3.Zero, -1f, color, 0f, Vector2.UnitY, -2f, -1f, Layers.Value, 1f);

                float radius = WorldRadius;
                float inner = Math.Clamp(InnerRadius * radius / MathF.Max(Radius, 1e-4f), 0f, radius);
                Vector3 up = Transform.Up;
                var direction = new Vector2(up.X, up.Y);
                direction = direction.LengthSquared() > 1e-8f ? Vector2.Normalize(direction) : Vector2.UnitY;
                (float outer, float innerCone) = Type == Light2DType.Spot ? Cone : (-2f, -1f);
                return new Light2DData(Transform.WorldPosition, radius, color, inner, direction, outer, innerCone, Layers.Value, MathF.Max(Falloff, 0.01f));
            }
        }
    }

    /// <summary>
    /// A 2D light as the sprite shaders take it (see <see cref="Light2D"/>). <see cref="Radius"/> is negative for a global
    /// light; <see cref="ConeOuter"/> below -1 for one with no cone.
    /// </summary>
    public readonly record struct Light2DData(Vector3 Position, float Radius, Vector3 Color, float InnerRadius, Vector2 Direction, float ConeOuter,
        float ConeInner, uint Layers, float Falloff);
}
