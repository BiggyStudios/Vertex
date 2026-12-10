using System.Numerics;

namespace Vertex.UI
{
    /// <summary>Which shape a <see cref="UIShape"/> draws.</summary>
    public enum UIShapeKind
    {
        /// <summary>A filled circle (an oval in a rectangle that isn't square).</summary>
        Circle,

        /// <summary>A circle's outline, <see cref="UIShape.Thickness"/> wide, inside the rectangle.</summary>
        Ring,

        /// <summary>Part of a ring: from <see cref="UIShape.StartAngle"/> round by <see cref="UIShape.Sweep"/> degrees. A cooldown, a charge.</summary>
        Arc,

        /// <summary>A triangle pointing up, its base along the rectangle's foot: an arrowhead, a marker. Turn it with <see cref="UIShape.Rotation"/>.</summary>
        Triangle,

        /// <summary>A diamond touching the middle of each side.</summary>
        Diamond,

        /// <summary>A line across the middle, from the left edge to the right, <see cref="UIShape.Thickness"/> wide with round ends.</summary>
        Line,

        /// <summary>A chevron pointing down, its arms <see cref="UIShape.Thickness"/> wide.</summary>
        Chevron,

        /// <summary>A plus: two bars across the middle, <see cref="UIShape.Thickness"/> wide.</summary>
        Plus,

        /// <summary>A cross: two lines corner to corner, <see cref="UIShape.Thickness"/> wide.</summary>
        Cross
    }

    /// <summary>
    /// A simple shape drawn in its rectangle, smooth-edged: a dot, a ring, a cooldown's arc, an arrowhead, a diamond marker,
    /// a line, a chevron, a plus or a cross. <see cref="Rotation"/> turns it about the rectangle's middle.
    /// </summary>
    public sealed class UIShape : UIGraphic
    {
        public UIShapeKind Kind { get; set; } = UIShapeKind.Circle;

        public Color Color { get; set; } = Color.White;

        [Tooltip("How thick its lines are, in UI units: a ring's, an arc's, a line's, a chevron's, a plus's and a cross's")]
        [Range(0.25f, 32f)]
        public float Thickness { get; set; } = 2f;

        [Tooltip("Turns it about the middle of its rectangle, in degrees clockwise")]
        public float Rotation { get; set; }

        [Tooltip("Where the arc starts, in degrees clockwise from the top")]
        [ShowWhen(nameof(Kind), UIShapeKind.Arc)]
        public float StartAngle { get; set; }

        [Tooltip("How far round the arc goes, in degrees clockwise: 360 is the whole ring")]
        [ShowWhen(nameof(Kind), UIShapeKind.Arc)]
        public float Sweep { get; set; } = 270f;

        /// <summary>How much of a whole ring the arc is, from 0 to 1: <see cref="Sweep"/> as a share of 360 degrees.</summary>
        [Serialization.DontSave, HideInInspector]
        public float Fill
        {
            get => Sweep / 360f;
            set => Sweep = value * 360f;
        }

        protected internal override void Draw(Vector2 position, Vector2 size, bool hovered, bool pressed)
        {
            if (size.X <= 0f || size.Y <= 0f || Color.A <= 0f) return;

            Vector2 centre = position + size * 0.5f;
            Vector2 half = size * 0.5f;
            float radians = Rotation * MathF.PI / 180f;
            float cos = MathF.Cos(radians), sin = MathF.Sin(radians);

            // A point of the shape, from the middle of the rectangle in its own units, turned and put on the screen.
            Vector2 At(float x, float y) => centre + new Vector2(x * cos - y * sin, x * sin + y * cos);

            switch (Kind)
            {
                case UIShapeKind.Circle:
                    if (MathF.Abs(size.X - size.Y) < 0.01f) Canvas.DrawCircle(centre, half.X, Color);
                    else Canvas.DrawRect(position, size, Color, MathF.Min(half.X, half.Y));
                    break;

                case UIShapeKind.Ring:
                    Canvas.DrawCircleOutline(centre, MathF.Min(half.X, half.Y), Color, Thickness);
                    break;

                case UIShapeKind.Arc:
                    // Its line runs inside the rectangle; angles from the top, as a clock's.
                    Canvas.DrawArc(centre, MathF.Max(MathF.Min(half.X, half.Y) - Thickness * 0.5f, 0f), StartAngle - 90f + Rotation, Sweep, Thickness, Color);
                    break;

                case UIShapeKind.Triangle:
                    Canvas.DrawTriangle(At(0f, -half.Y), At(half.X, half.Y), At(-half.X, half.Y), Color);
                    break;

                case UIShapeKind.Diamond:
                    Canvas.DrawQuad(At(0f, -half.Y), At(half.X, 0f), At(0f, half.Y), At(-half.X, 0f), Color);
                    break;

                case UIShapeKind.Line:
                    Canvas.DrawLine(At(-half.X, 0f), At(half.X, 0f), Thickness, Color);
                    break;

                case UIShapeKind.Chevron:
                {
                    float inset = Thickness * 0.5f;
                    Vector2 tip = At(0f, half.Y - inset);
                    Canvas.DrawLine(At(-half.X + inset, -half.Y + inset), tip, Thickness, Color);
                    Canvas.DrawLine(tip, At(half.X - inset, -half.Y + inset), Thickness, Color);
                    break;
                }

                case UIShapeKind.Plus:
                    Canvas.DrawLine(At(-half.X, 0f), At(half.X, 0f), Thickness, Color);
                    Canvas.DrawLine(At(0f, -half.Y), At(0f, half.Y), Thickness, Color);
                    break;

                case UIShapeKind.Cross:
                    Canvas.DrawLine(At(-half.X, -half.Y), At(half.X, half.Y), Thickness, Color);
                    Canvas.DrawLine(At(half.X, -half.Y), At(-half.X, half.Y), Thickness, Color);
                    break;
            }
        }
    }
}
