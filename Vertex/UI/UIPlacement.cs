using System.Numerics;

using Vertex.Rendering;

namespace Vertex.UI
{
    /// <summary>
    /// Keeps a piece of UI over a point in the world as the camera moves: a name over someone's head, a health bar over an
    /// enemy, a damage number, a marker on an objective. Its rectangle's pivot goes on the point. Behind the camera it
    /// hides; with <see cref="KeepOnScreen"/>, a point off the screen puts it at the edge instead, the way to turn
    /// (<see cref="EdgeDirection"/>), for an arrow to point along.
    /// </summary>
    public sealed class UIWorldAnchor : Component
    {
        [Tooltip("What it follows; with none, World Position")]
        public GameObject? Target { get; set; }

        [Tooltip("The point it follows when there's no target, in the world")]
        public Vector3 WorldPosition { get; set; }

        [Tooltip("Added to the point in the world: 2 up puts it over someone's head")]
        public Vector3 Offset { get; set; }

        [Tooltip("Added on the screen, in UI units, after the point's found")]
        public Vector2 ScreenOffset { get; set; }

        [Tooltip("Hidden further off than this, in metres: 0 for no limit")]
        public float MaxDistance { get; set; }

        [Tooltip("Hidden while it's on the screen and nearer than this, in metres: someone right beside you needs no marker")]
        public float HideWithin { get; set; }

        [Header("Off the screen")]
        [Tooltip("Off the screen or behind, it sits at the screen's edge the way to turn, rather than hiding")]
        public bool KeepOnScreen { get; set; }

        [Tooltip("How far inside the screen's edges the point must be to count as on it, in UI units: nearer the edge it's hidden, or at the edge. 0 shows it wherever the point is in front of the camera")]
        public float ScreenMargin { get; set; }

        [Tooltip("How far in from the screen's edges it sits when the point's off it, in UI units")]
        [ShowWhen(nameof(KeepOnScreen), true)]
        public float EdgeInset { get; set; } = 56f;

        /// <summary>Whether it was shown last frame: over the point, or at the edge.</summary>
        public bool Showing { get; private set; }

        /// <summary>Whether, last frame, the point was off the screen and it sat at the edge instead.</summary>
        public bool AtEdge { get; private set; }

        /// <summary>The way to the point from the middle of the screen while <see cref="AtEdge"/> (y down), as a length-1 direction.</summary>
        public Vector2 EdgeDirection { get; private set; }

        /// <summary>How far the point was from the camera last frame, in metres.</summary>
        public float Distance { get; private set; }

        /// <summary>The point it follows now, in the world.</summary>
        public Vector3 Point => (Target is { IsDestroyed: false } target ? target.Transform.WorldPosition : WorldPosition) + Offset;

        /// <summary>
        /// Works out where on the screen (<paramref name="screen"/> UI units big, see <see cref="UISystem.ScreenSize"/>) its pivot
        /// goes now, or null if it's hidden, and sets <see cref="Showing"/>, <see cref="AtEdge"/>, <see cref="EdgeDirection"/> and
        /// <see cref="Distance"/>. It's laid out this way each frame; code can call it first to set up what it shows (an arrow at
        /// the edge, a marker over the point).
        /// </summary>
        public Vector2? Locate(Vector2 screen)
        {
            Showing = false;
            AtEdge = false;
            if (Camera.Main is not { } camera || screen.X <= 0f || screen.Y <= 0f) return null;

            Vector3 point = Point;
            Vector3 eye = camera.Transform.WorldPosition;
            Distance = Vector3.Distance(point, eye);
            if (MaxDistance > 0f && Distance > MaxDistance) return null;

            Vector3 local = Vector3.Transform(point - eye, Quaternion.Inverse(camera.Transform.WorldRotation));
            Vector2? onScreen = camera.WorldToScreen(point, screen);

            if (!KeepOnScreen && ScreenMargin <= 0f)
            {
                if (onScreen is not { } seen || HideWithin > 0f && Distance < HideWithin) return null;
                Showing = true;
                return seen + ScreenOffset;
            }

            float margin = MathF.Max(ScreenMargin, 0f);
            if (local.Z > 0.1f && onScreen is { } at && at.X > margin && at.Y > margin && at.X < screen.X - margin && at.Y < screen.Y - margin)
            {
                if (HideWithin > 0f && Distance < HideWithin) return null;
                Showing = true;
                return at + ScreenOffset;
            }

            if (!KeepOnScreen) return null;

            // Off the screen (or behind): round the edge, the way to turn.
            var direction = new Vector2(local.X, -local.Y);
            if (local.Z < 0f && direction.LengthSquared() < 1e-4f) direction = new Vector2(0f, 1f);
            if (direction.LengthSquared() < 1e-12f) direction = new Vector2(0f, 1f);
            direction = Vector2.Normalize(direction);

            Vector2 middle = screen * 0.5f;
            Vector2 reach = middle - new Vector2(EdgeInset);
            float scale = MathF.Min(MathF.Abs(direction.X) > 1e-4f ? reach.X / MathF.Abs(direction.X) : float.MaxValue,
                MathF.Abs(direction.Y) > 1e-4f ? reach.Y / MathF.Abs(direction.Y) : float.MaxValue);
            Showing = true;
            AtEdge = true;
            EdgeDirection = direction;
            return middle + direction * scale + ScreenOffset;
        }
    }

    /// <summary>
    /// Keeps its object's rectangle beside the mouse pointer, on the screen: a tooltip. Its corner nearest the pointer goes
    /// <see cref="Offset"/> from it, and it moves to the other side of the pointer when it would go off an edge.
    /// </summary>
    public sealed class UIFollowMouse : Component
    {
        [Tooltip("How far from the pointer its corner sits, in UI units")]
        public Vector2 Offset { get; set; } = new(16f, 16f);

        [Tooltip("How near the screen's edges it may come, in UI units")]
        public float Margin { get; set; } = 8f;

        /// <summary>Where its top-left goes for a rectangle <paramref name="size"/> big on a screen <paramref name="screen"/> big.</summary>
        internal Vector2 Place(Vector2 size, Vector2 screen)
        {
            Vector2 mouse = Canvas.MousePosition;
            Vector2 at = mouse + Offset;
            if (at.X + size.X > screen.X - Margin) at.X = mouse.X - Offset.X - size.X;
            if (at.Y + size.Y > screen.Y - Margin) at.Y = mouse.Y - Offset.Y - size.Y;
            return Vector2.Max(at, new Vector2(Margin));
        }
    }

    /// <summary>
    /// A window onto UI taller than it: what's under its object scrolls up and down inside its rectangle, with the mouse
    /// wheel over it (or <see cref="ScrollBy"/> from code: a gamepad's stick), and is hidden past its edges. A thin bar
    /// down its right side shows where in it you are.
    /// </summary>
    public sealed class UIScrollView : UIGraphic
    {
        [Tooltip("How far down it's scrolled, in UI units")]
        public float Scroll { get; set; }

        [Tooltip("How far a notch of the mouse wheel scrolls it, in UI units")]
        public float WheelStep { get; set; } = 60f;

        [Tooltip("Eases to where it's scrolled to, rather than jumping")]
        public bool Smooth { get; set; } = true;

        [Tooltip("Shows a thin bar down the right side while there's more than fits")]
        public bool ShowScrollbar { get; set; } = true;

        public Color ScrollbarColor { get; set; } = new(1f, 1f, 1f, 0.25f);

        [Range(1f, 16f)]
        public float ScrollbarWidth { get; set; } = 4f;

        [Tooltip("How far in from the right edge the bar is, in UI units: less than 0 puts it outside")]
        public float ScrollbarInset { get; set; }

        /// <summary>How tall what's in it is, in UI units, as last laid out.</summary>
        public float ContentHeight { get; internal set; }

        /// <summary>The furthest it can scroll: how much taller what's in it is than the window.</summary>
        public float MaxScroll { get; internal set; }

        // Where it's drawn scrolled to now, easing towards Scroll.
        internal float Shown;

        /// <summary>Scrolls it by <paramref name="amount"/> UI units (down for more than 0), kept to what there is.</summary>
        public void ScrollBy(float amount) => Scroll = Math.Clamp(Scroll + amount, 0f, MaxScroll);

        /// <summary>Scrolls straight to the top, with no easing.</summary>
        public void ToTop()
        {
            Scroll = 0f;
            Shown = 0f;
        }

        internal void Step()
        {
            Scroll = Math.Clamp(Scroll, 0f, MaxScroll);
            Shown = Smooth ? Shown + (Scroll - Shown) * MathF.Min(Time.UnscaledDeltaTime * 14f, 1f) : Scroll;
            if (MathF.Abs(Shown - Scroll) < 0.05f) Shown = Scroll;
        }

        protected internal override void Draw(Vector2 position, Vector2 size, bool hovered, bool pressed)
        {
            if (!ShowScrollbar || MaxScroll <= 0.5f || ContentHeight <= 0f) return;

            float share = Math.Clamp(size.Y / ContentHeight, 0.08f, 1f);
            float bar = size.Y * share;
            float y = position.Y + (size.Y - bar) * (Shown / MaxScroll);
            Canvas.DrawRect(new Vector2(position.X + size.X - ScrollbarWidth - ScrollbarInset, y), new Vector2(ScrollbarWidth, bar), ScrollbarColor, ScrollbarWidth * 0.5f);
        }
    }

    /// <summary>
    /// A list of the same piece of UI over and over, one for each of something: inventory slots, rows of a scoreboard, chat
    /// lines. Its object's first child is the template: hidden, and copied for each item by <see cref="SetCount"/> (copies
    /// are kept for next time), each then filled in by code. Put it with a layout group to arrange them.
    /// </summary>
    public sealed class UIList : Component
    {
        private readonly List<GameObject> _items = new();
        private GameObject? _template;

        /// <summary>The piece copied for each item: the object's first child.</summary>
        public GameObject? Template
        {
            get
            {
                if (_template is { IsDestroyed: false }) return _template;
                _template = Transform.Children.Count > 0 ? Transform.Children[0].GameObject : null;
                return _template;
            }
        }

        /// <summary>How many items are shown.</summary>
        public int Count { get; private set; }

        /// <summary>The copy showing item <paramref name="index"/>.</summary>
        public GameObject this[int index] => _items[index];

        /// <summary>
        /// Shows <paramref name="count"/> items: copies the template as needed, shows the first <paramref name="count"/>
        /// copies and hides the rest. Returns the copies shown, in order.
        /// </summary>
        public IReadOnlyList<GameObject> SetCount(int count)
        {
            if (Template is not { } template) return [];
            if (template.Active) template.Active = false;
            _items.RemoveAll(item => item.IsDestroyed);
            count = Math.Max(count, 0);

            while (_items.Count < count)
            {
                GameObject copy = template.Clone(Transform);
                copy.Name = $"{template.Name} {_items.Count + 1}";
                _items.Add(copy);
            }

            for (int i = 0; i < _items.Count; i++)
            {
                bool shown = i < count;
                if (_items[i].Active != shown) _items[i].Active = shown;
            }

            Count = count;
            return _items.GetRange(0, count);
        }

        protected internal override void Start()
        {
            if (Template is { Active: true } template && Count == 0) template.Active = false;
        }
    }
}
