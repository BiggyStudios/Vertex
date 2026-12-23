using System.Numerics;

using Vertex.Input;

namespace Vertex.UI
{
    /// <summary>
    /// Lays out, draws and clicks the UI made of objects (see <see cref="UICanvas"/>): once a frame, after the scene has
    /// updated, over the top of the game. Each canvas's objects are drawn parents first, then children in order, and each
    /// object's graphics in the order of its components.
    /// </summary>
    public static class UISystem
    {
        /// <summary>
        /// One piece of UI laid out this frame, in the order drawn: its rectangle, the rectangle a <see cref="UIMask"/> or
        /// <see cref="UIScrollView"/> above it keeps it inside (null if none does, on the screen), how it's scaled (a point
        /// p of it is drawn at p × <see cref="Scale"/> + <see cref="Offset"/>), how see-through and shaded it's drawn, and
        /// whether it may take the mouse.
        /// </summary>
        internal readonly record struct Element(GameObject GameObject, UIRect Rect, (Vector2 Position, Vector2 Size)? Clip = null)
        {
            public Vector2 Offset { get; init; }
            public float Scale { get; init; } = 1f;
            public float Alpha { get; init; } = 1f;
            public Color Tint { get; init; }
            public float TintAmount { get; init; }
            public bool Interactable { get; init; } = true;

            /// <summary>A point on the screen as a point of this piece, before its scaling.</summary>
            public Vector2 ToLocal(Vector2 point) => (point - Offset) / Scale;

            /// <summary>Whether <paramref name="point"/> (on the screen) is on it and not hidden by a mask.</summary>
            public bool Shows(Vector2 point) =>
                Rect.Contains(ToLocal(point)) && (Clip is not { } clip || point.X >= clip.Position.X && point.Y >= clip.Position.Y &&
                    point.X < clip.Position.X + clip.Size.X && point.Y < clip.Position.Y + clip.Size.Y);
        }

        // What's handed down the tree as it's laid out: everything above a piece that changes how it's drawn.
        private readonly record struct Inherited((Vector2 Position, Vector2 Size)? Clip, Vector2 Offset, float Scale, float Alpha, Color Tint, float TintAmount, bool Interactable)
        {
            public static readonly Inherited Screen = new(null, Vector2.Zero, 1f, 1f, default, 0f, true);

            public Vector2 ToScreen(Vector2 point) => point * Scale + Offset;
        }

        private static readonly List<Element> _elements = new();
        private static UIGraphic? _pressed;
        private static UIInputField? _focused;

        /// <summary>
        /// The size of the screen the UI was last laid out on, in UI units: the whole window in a game, the game's picture in
        /// an editor. Pieces at the top of a canvas are placed against this.
        /// </summary>
        public static Vector2 ScreenSize { get; private set; }

        /// <summary>Whether the mouse is over a piece of UI that takes clicks (a button), so the game can leave the click alone.</summary>
        public static bool MouseOverUI { get; private set; }

        /// <summary>
        /// Keys that click as the left mouse button does, wherever the pointer is: a gamepad's A button, for a game that
        /// steers the pointer with a stick. None by default.
        /// </summary>
        public static List<Key> ClickKeys { get; } = new();

        /// <summary>Keys that right-click as the right mouse button does (see <see cref="ClickKeys"/>).</summary>
        public static List<Key> RightClickKeys { get; } = new();

        /// <summary>The text box being typed in, if any. Clicking another piece of UI, or Enter or Escape, lets it go.</summary>
        public static UIInputField? FocusedInput
        {
            get => _focused is { GameObject.IsDestroyed: false, Enabled: true } ? _focused : null;
            set => _focused = value;
        }

        /// <summary>Whether a text box is being typed in, so the game can leave the keys alone (not jump on Space, say).</summary>
        public static bool Typing => FocusedInput != null;

        /// <summary>
        /// Raised when the mouse comes onto a piece of UI that takes it (a button, a switch, a slider), once each time it
        /// comes: for a game to play a soft tick as the pointer moves along its menu. Not raised again while it stays.
        /// </summary>
        public static event Action<UIGraphic>? HoverStarted;

        /// <summary>
        /// Raised when the left button (or a click key) goes down on a piece of UI that takes the mouse, before the piece
        /// hears it: for a game to play one click sound for every button, switch and slider it has.
        /// </summary>
        public static event Action<UIGraphic>? Pressed;

        private static UIGraphic? _lastHovered;

        /// <summary>What was laid out last frame, in the order drawn (so the last is on top): for an editor picking pieces out.</summary>
        internal static IReadOnlyList<Element> Elements => _elements;

        private static bool ClickDown()
        {
            if (InputSystem.GetMouseButtonDown(MouseButton.Left)) return true;
            foreach (Key key in ClickKeys)
            {
                if (InputSystem.GetKeyDown(key)) return true;
            }

            return false;
        }

        private static bool ClickHeld()
        {
            if (InputSystem.GetMouseButton(MouseButton.Left)) return true;
            foreach (Key key in ClickKeys)
            {
                if (InputSystem.GetKey(key)) return true;
            }

            return false;
        }

        private static bool ClickUp()
        {
            if (InputSystem.GetMouseButtonUp(MouseButton.Left)) return true;
            foreach (Key key in ClickKeys)
            {
                if (InputSystem.GetKeyUp(key)) return true;
            }

            return false;
        }

        private static bool RightClickDown()
        {
            if (InputSystem.GetMouseButtonDown(MouseButton.Right)) return true;
            foreach (Key key in RightClickKeys)
            {
                if (InputSystem.GetKeyDown(key)) return true;
            }

            return false;
        }

        /// <summary>Lays out and draws the scene's UI, and clicks its buttons. <paramref name="interactive"/> false draws it without the mouse doing anything.</summary>
        internal static void Update(Scene scene, bool interactive = true)
        {
            Layout(scene);

            // The topmost piece under the mouse that takes it gets it; the cursor must be free to point with.
            Vector2 mouse = Canvas.MousePosition;
            bool canPoint = interactive && !InputSystem.CursorLocked;
            UIGraphic? hovered = null;
            Element hoveredElement = default;
            if (canPoint)
            {
                for (int i = _elements.Count - 1; i >= 0 && hovered == null; i--)
                {
                    Element element = _elements[i];
                    if (!element.Interactable || !element.Shows(mouse) || !Canvas.InClip(mouse)) continue;
                    foreach (Component component in element.GameObject.Components)
                    {
                        if (component is UIGraphic { Enabled: true, TakesMouse: true } graphic)
                        {
                            hovered = graphic;
                            hoveredElement = element;
                        }
                    }
                }

                // The wheel scrolls the innermost scroll view under the pointer.
                if (InputSystem.ScrollDelta != 0f)
                {
                    for (int i = _elements.Count - 1; i >= 0; i--)
                    {
                        if (_elements[i].GameObject.GetComponent<UIScrollView>() is not { Enabled: true } view || !_elements[i].Shows(mouse)) continue;
                        view.ScrollBy(-InputSystem.ScrollDelta * view.WheelStep);
                        break;
                    }
                }
            }

            MouseOverUI = hovered != null;
            if (hovered != _lastHovered)
            {
                _lastHovered = hovered;
                if (hovered != null) Tell(HoverStarted, "HoverStarted", hovered);
            }

            if (canPoint && ClickDown())
            {
                // Pressing anywhere but the text box being typed in lets it go.
                if (hovered != _focused) _focused = null;
                _pressed = hovered;
                if (hovered != null) Tell(Pressed, "Pressed", hovered);
                if (hovered is { } target) Guarded(target, "Press", () => target.Press(hoveredElement.ToLocal(mouse), hoveredElement.Rect.ScreenPosition, hoveredElement.Rect.ScreenSize));
            }

            if (canPoint && RightClickDown() && hovered is { } rightTarget) Guarded(rightTarget, "RightPress", rightTarget.RightPress);

            if (_pressed != null && ClickHeld())
            {
                if (_pressed.GameObject.IsDestroyed) _pressed = null;
                else if (ElementOf(_pressed) is { } element && _pressed is { } dragged) Guarded(dragged, "Drag", () => dragged.Drag(element.ToLocal(mouse), element.Rect.ScreenPosition, element.Rect.ScreenSize));
            }

            if (!ClickHeld())
            {
                UIGraphic? released = _pressed;
                _pressed = null;
                if (released != null)
                {
                    bool over = released == hovered && ClickUp();
                    Guarded(released, "Release", () => released.Release(over));
                }
            }

            if (interactive && FocusedInput is { } typing) Guarded(typing, "Type", typing.Type);

            foreach (Element element in _elements)
            {
                bool clipped = element.Clip != null, scaled = element.Scale != 1f || element.Offset != Vector2.Zero;
                bool faded = element.Alpha < 1f, tinted = element.TintAmount > 0f;
                if (clipped) Canvas.PushClip(element.Clip!.Value.Position, element.Clip.Value.Size);
                if (scaled) Canvas.PushTransform(element.Offset, element.Scale);
                if (faded) Canvas.PushAlpha(element.Alpha);
                if (tinted) Canvas.PushTint(element.Tint, element.TintAmount);

                foreach (Component component in element.GameObject.Components)
                {
                    if (component is not UIGraphic { Enabled: true } graphic) continue;
                    bool over = graphic == hovered;
                    try
                    {
                        graphic.Draw(element.Rect.ScreenPosition, element.Rect.ScreenSize, over, graphic == _pressed && (over || graphic is UISlider));
                    }
                    catch (Exception exception)
                    {
                        Failed(graphic, "Draw", exception);
                    }
                }

                if (tinted) Canvas.PopTint();
                if (faded) Canvas.PopAlpha();
                if (scaled) Canvas.PopScale();
                if (clipped) Canvas.PopClip();
            }
        }

        // Game code runs from here (click handlers, a game's own pieces drawing themselves): one that throws is logged (once
        // for the same problem), and the rest of the UI, and the game, carry on.
        private static readonly HashSet<string> _failures = new();

        private static void Guarded(UIGraphic graphic, string what, Action action)
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                Failed(graphic, what, exception);
            }
        }

        private static void Tell(Action<UIGraphic>? heard, string what, UIGraphic graphic)
        {
            if (heard != null) Guarded(graphic, what, () => heard(graphic));
        }

        private static void Failed(UIGraphic graphic, string what, Exception exception)
        {
            if (_failures.Add(graphic.GetType().FullName + "." + what + ": " + exception.Message)) Log.Error($"{graphic.GetType().Name}.{what} on {graphic.GameObject?.Name} failed: {exception.Message}", exception);
        }

        private static Element? ElementOf(UIGraphic graphic)
        {
            foreach (Element element in _elements)
            {
                if (element.GameObject == graphic.GameObject) return element;
            }

            return null;
        }

        /// <summary>Works out where every piece of the scene's UI goes on the screen, without drawing it.</summary>
        private static readonly List<UICanvas> _canvases = new();

        internal static void Layout(Scene scene)
        {
            _elements.Clear();
            ScreenSize = Canvas.Size;

            _canvases.Clear();
            _canvases.AddRange(scene.FindComponents<UICanvas>());
            List<UICanvas> canvases = _canvases;

            // Highest order last, so on top; a canvas inside another is laid out with it, not again.
            canvases.Sort((a, b) => a.Order.CompareTo(b.Order));
            foreach (UICanvas canvas in canvases)
            {
                if (HasCanvasAbove(canvas.GameObject) || !canvas.GameObject.ActiveInHierarchy) continue;

                // A canvas scaled up lays out on a smaller screen, drawn bigger to fill it.
                float scale = MathF.Max(canvas.Scale, 0.01f);
                Vector2 screen = Canvas.Size / scale;
                FitTree(canvas.GameObject);
                LayoutTree(canvas.GameObject, Vector2.Zero, screen, Inherited.Screen with { Scale = scale }, placed: false);
            }
        }

        private static bool HasCanvasAbove(GameObject gameObject)
        {
            for (Transform? parent = gameObject.Transform.Parent; parent != null; parent = parent.Parent)
            {
                if (parent.GameObject.GetComponent<UICanvas>() is { Enabled: true }) return true;
            }

            return false;
        }

        // Sizes every rectangle with a UIContentFit to what's in it, the deepest first, so a fitted row knows its fitted words.
        private static void FitTree(GameObject gameObject)
        {
            if (!gameObject.Active) return;
            foreach (Transform child in gameObject.Transform.Children) FitTree(child.GameObject);

            if (gameObject.GetComponent<UIContentFit>() is not { Enabled: true } fit || gameObject.GetComponent<UIRect>() is not { } rect) return;
            Vector2 preferred;
            if (gameObject.GetComponent<UILayoutGroup>() is { Enabled: true } group) preferred = group.PreferredSize(LaidOutChildren(gameObject));
            else
            {
                // The first graphic on it that has a size of its own: words, or a piece the game made.
                float width = fit.FitWidth ? float.PositiveInfinity : rect.AnchorMin.X != rect.AnchorMax.X && rect.ScreenSize.X > 0f ? rect.ScreenSize.X : rect.Size.X;
                Vector2? wanted = null;
                foreach (Component component in gameObject.Components)
                {
                    if (component is UIGraphic { Enabled: true } graphic && graphic.PreferredSize(width) is { } own)
                    {
                        wanted = own;
                        break;
                    }
                }

                if (wanted is not { } found) return;
                preferred = found;
            }

            preferred = Vector2.Max(preferred + fit.Extra, fit.MinSize);
            Vector2 size = rect.Size;
            if (fit.FitWidth) size.X = preferred.X;
            if (fit.FitHeight) size.Y = preferred.Y;
            rect.Size = size;
        }

        private static readonly List<UIRect> _arranged = new();

        // The rectangles under an object that a layout group places: those active and not ignoring layout.
        private static List<UIRect> LaidOutChildren(GameObject gameObject)
        {
            var children = new List<UIRect>();
            foreach (Transform child in gameObject.Transform.Children)
            {
                if (child.GameObject.Active && child.GameObject.GetComponent<UIRect>() is { IgnoreLayout: false } childRect) children.Add(childRect);
            }

            return children;
        }

        /// <param name="placed">Its rectangle has already been set by a layout group above it, so its own anchors don't place it.</param>
        private static void LayoutTree(GameObject gameObject, Vector2 parentPosition, Vector2 parentSize, Inherited inherited, bool placed)
        {
            if (!gameObject.Active) return;

            if (gameObject.GetComponent<UIRect>() is { } rect)
            {
                if (gameObject.GetComponent<UIWorldAnchor>() is { Enabled: true } anchor)
                {
                    // Over its point in the world (the screen's units, taking the canvas's scale off), or hidden.
                    if (anchor.Locate(ScreenSize) is not { } point) return;
                    Vector2 size = Vector2.Max(rect.Size, Vector2.Zero);
                    rect.Place((point - inherited.Offset) / inherited.Scale - size * rect.Pivot, size);
                }
                else if (gameObject.GetComponent<UIFollowMouse>() is { Enabled: true } follow)
                {
                    Vector2 size = Vector2.Max(rect.Size, Vector2.Zero);
                    rect.Place((follow.Place(size * inherited.Scale, ScreenSize) - inherited.Offset) / inherited.Scale, size);
                }
                else if (!placed)
                {
                    rect.Layout(parentPosition, parentSize);
                }

                // Its own fading, shading and scaling, and what the mouse over a clickable above it does to it.
                float scale = MathF.Max(rect.Scale, 0f), alpha = 1f;
                bool hoverFaded = false;
                Color tint = inherited.Tint;
                float tintAmount = inherited.TintAmount;
                if (gameObject.GetComponent<UITransition>() is { Enabled: true } transition)
                {
                    float hover = transition.Amount();
                    Vector2 grow = transition.HoverGrow * hover;
                    rect.Place(rect.ScreenPosition + transition.HoverOffset * hover - grow * rect.Pivot, rect.ScreenSize + grow);
                    scale *= 1f + (transition.HoverScale - 1f) * hover;
                    alpha *= transition.IdleAlpha + (transition.HoverAlpha - transition.IdleAlpha) * hover;
                    hoverFaded = alpha <= 0.001f;
                    if (transition.HoverTintAmount > 0f && hover > 0f)
                    {
                        // Shaded on top of any shading from above, as Canvas.PushTint would.
                        float amount = transition.HoverTintAmount * hover;
                        float total = 1f - (1f - tintAmount) * (1f - amount);
                        float under = tintAmount * (1f - amount) / total, over = amount / total;
                        Color to = transition.HoverTint;
                        tint = new Color(tint.R * under + to.R * over, tint.G * under + to.G * over, tint.B * under + to.B * over, tint.A * under + to.A * over);
                        tintAmount = total;
                    }
                }

                bool interactable = inherited.Interactable;
                if (gameObject.GetComponent<UIGroup>() is { Enabled: true } group)
                {
                    alpha *= Math.Clamp(group.Alpha, 0f, 1f);
                    if (group.Alpha <= 0.001f) hoverFaded = false;
                    interactable &= group.Interactable;
                }

                // Gone with nothing to draw, unless only a hover has faded it out: then the mouse must still find it to fade it in.
                if (alpha <= 0.001f && !hoverFaded) return;

                if (scale != 1f)
                {
                    // Scaled about its pivot: a point p goes to pivot + (p - pivot) × scale, then as everything above it.
                    Vector2 pivot = rect.ScreenPosition + rect.ScreenSize * rect.Pivot;
                    inherited = inherited with { Offset = inherited.ToScreen(pivot * (1f - scale)), Scale = inherited.Scale * scale };
                }

                inherited = inherited with { Alpha = inherited.Alpha * alpha, Tint = tint, TintAmount = tintAmount, Interactable = interactable };
                _elements.Add(new Element(gameObject, rect, inherited.Clip)
                {
                    Offset = inherited.Offset,
                    Scale = inherited.Scale,
                    Alpha = inherited.Alpha,
                    Tint = inherited.Tint,
                    TintAmount = inherited.TintAmount,
                    Interactable = inherited.Interactable
                });
                parentPosition = rect.ScreenPosition;
                parentSize = rect.ScreenSize;

                // What's under a mask (or in a scroll view) is kept inside its rectangle, and any mask's above it.
                UIScrollView? view = gameObject.GetComponent<UIScrollView>() is { Enabled: true } scroller ? scroller : null;
                if (view != null || gameObject.GetComponent<UIMask>() is { Enabled: true })
                {
                    inherited = inherited with { Clip = Intersect(inherited.Clip, (inherited.ToScreen(parentPosition), parentSize * inherited.Scale)) };
                }

                if (view != null)
                {
                    LayoutScrolled(gameObject, view, parentPosition, parentSize, inherited);
                    return;
                }
            }

            LayoutChildren(gameObject, parentPosition, parentSize, inherited);
        }

        private static void LayoutChildren(GameObject gameObject, Vector2 parentPosition, Vector2 parentSize, Inherited inherited)
        {
            IReadOnlyList<Transform> children = gameObject.Transform.Children;
            if (gameObject.GetComponent<UILayoutGroup>() is { Enabled: true } group)
            {
                _arranged.Clear();
                foreach (Transform child in children)
                {
                    if (child.GameObject.Active && child.GameObject.GetComponent<UIRect>() is { IgnoreLayout: false } childRect) _arranged.Add(childRect);
                }

                // Arranged into a copy, as the children laid out below may arrange their own.
                group.Arrange(_arranged.ToArray(), parentPosition, parentSize);
                foreach (Transform child in children)
                {
                    bool arranged = child.GameObject.GetComponent<UIRect>() is { IgnoreLayout: false };
                    LayoutTree(child.GameObject, parentPosition, parentSize, inherited, placed: arranged);
                }

                return;
            }

            foreach (Transform child in children) LayoutTree(child.GameObject, parentPosition, parentSize, inherited, placed: false);
        }

        // A scroll view's children, moved up by how far it's scrolled; then how tall they came to, for how far it can go.
        private static void LayoutScrolled(GameObject gameObject, UIScrollView view, Vector2 position, Vector2 size, Inherited inherited)
        {
            view.Step();
            int first = _elements.Count;
            LayoutChildren(gameObject, position - new Vector2(0f, view.Shown), size, inherited);

            float bottom = position.Y - view.Shown;
            for (int i = first; i < _elements.Count; i++)
            {
                UIRect child = _elements[i].Rect;
                bottom = MathF.Max(bottom, child.ScreenPosition.Y + child.ScreenSize.Y);
            }

            view.ContentHeight = bottom - (position.Y - view.Shown);
            view.MaxScroll = MathF.Max(view.ContentHeight - size.Y, 0f);
        }

        private static (Vector2 Position, Vector2 Size) Intersect((Vector2 Position, Vector2 Size)? outer, (Vector2 Position, Vector2 Size) inner)
        {
            if (outer is not { } o) return inner;
            Vector2 from = Vector2.Max(o.Position, inner.Position);
            Vector2 to = Vector2.Min(o.Position + o.Size, inner.Position + inner.Size);
            return (from, Vector2.Max(to - from, Vector2.Zero));
        }

        /// <summary>The rectangle a piece of UI is laid out in: its parent's, or the whole screen at the top.</summary>
        public static (Vector2 Position, Vector2 Size) ParentRect(GameObject gameObject)
        {
            for (Transform? parent = gameObject.Transform.Parent; parent != null; parent = parent.Parent)
            {
                if (parent.GameObject.GetComponent<UIRect>() is { } rect) return (rect.ScreenPosition, rect.ScreenSize);
                if (parent.GameObject.GetComponent<UICanvas>() is { } canvas) return (Vector2.Zero, ScreenSize / MathF.Max(canvas.Scale, 0.01f));
            }

            return (Vector2.Zero, ScreenSize);
        }

        internal static void Reset()
        {
            _elements.Clear();
            _pressed = null;
            _focused = null;
            _lastHovered = null;
            HoverStarted = null;
            Pressed = null;
            MouseOverUI = false;
            ClickKeys.Clear();
            RightClickKeys.Clear();
        }
    }
}
