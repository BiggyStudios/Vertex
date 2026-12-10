using System.Numerics;

namespace Vertex.UI
{
    /// <summary>
    /// Fades the piece of UI on its object and everything under it together (a menu fading in), and can stop them all
    /// taking the mouse.
    /// </summary>
    public sealed class UIGroup : Component
    {
        [Tooltip("How see-through it all is: 1 as drawn, 0 gone (still laid out)")]
        [Range(0f, 1f)]
        public float Alpha { get; set; } = 1f;

        [Tooltip("Whether what's under it can be clicked. Off, it's still drawn but the mouse goes through it")]
        public bool Interactable { get; set; } = true;
    }

    /// <summary>
    /// A place to click that draws nothing itself: a card, a row, a tile, made of other pieces of UI under it. Code hears
    /// clicks through <see cref="Clicked"/> and <see cref="RightClicked"/>, and visual scripts on its object through On
    /// Clicked. <see cref="Hover"/> eases in and out as the mouse comes and goes, for <see cref="UITransition"/>s under it
    /// (or code) to follow.
    /// </summary>
    public sealed class UIClickable : UIGraphic
    {
        [Tooltip("Whether it can be clicked")]
        public bool Interactable { get; set; } = true;

        [Tooltip("Shown as chosen: a tab that's open, an option picked. Transitions under it can count it as hovered")]
        public bool Selected { get; set; }

        [Tooltip("Clicks as the button goes down, rather than when it comes back up over it")]
        public bool ClickOnPress { get; set; }

        [Tooltip("How quickly Hover eases in and out")]
        [Range(1f, 60f)]
        public float HoverSpeed { get; set; } = 12f;

        /// <summary>Raised when it's clicked with the left button (or a key standing in for it, see <see cref="UISystem.ClickKeys"/>).</summary>
        public event Action? Clicked;

        /// <summary>Raised when the right button goes down on it.</summary>
        public event Action? RightClicked;

        /// <summary>Whether the mouse was over it, last the UI was drawn.</summary>
        public bool Hovered { get; private set; }

        /// <summary>Whether it's being held down.</summary>
        public bool Pressed { get; private set; }

        /// <summary>How far the hover has eased in, from 0 (the mouse is away) to 1 (it's over it), in real time so it moves while paused.</summary>
        public float Hover { get; private set; }

        /// <summary>Clicks it from code, as if the mouse had.</summary>
        public void Click()
        {
            Clicked?.Invoke();
            TellScripts("Clicked");
        }

        protected internal override bool TakesMouse => Interactable;

        protected internal override void Press(Vector2 mouse, Vector2 position, Vector2 size)
        {
            if (ClickOnPress) Click();
        }

        protected internal override void Release(bool over)
        {
            if (over && !ClickOnPress) Click();
        }

        protected internal override void RightPress() => RightClicked?.Invoke();

        protected internal override void Draw(Vector2 position, Vector2 size, bool hovered, bool pressed)
        {
            Hovered = hovered && Interactable;
            Pressed = pressed && Interactable;
            Hover += ((Hovered ? 1f : 0f) - Hover) * MathF.Min(Time.UnscaledDeltaTime * HoverSpeed, 1f);
        }

        /// <summary>Forgets the hover, so it starts from nothing next time it's shown.</summary>
        public void ResetHover()
        {
            Hover = 0f;
            Hovered = false;
            Pressed = false;
        }
    }

    /// <summary>
    /// Changes the piece of UI on its object (and everything under it) as the mouse comes over the nearest
    /// <see cref="UIClickable"/> on it or above it: moves it, grows it, shades it towards a colour, fades it in or out,
    /// all eased by the clickable's <see cref="UIClickable.Hover"/>. A menu button's label sliding along and lighting up.
    /// </summary>
    public sealed class UITransition : Component
    {
        [Tooltip("How far it moves over, in UI units, with the mouse over it")]
        public Vector2 HoverOffset { get; set; }

        [Tooltip("How much bigger its rectangle gets, in UI units, about its pivot")]
        public Vector2 HoverGrow { get; set; }

        [Tooltip("How many times as big it's drawn, about its pivot")]
        public float HoverScale { get; set; } = 1f;

        [Tooltip("The colour it's shaded towards")]
        public Color HoverTint { get; set; } = Color.White;

        [Tooltip("How far it's shaded towards that colour: 0 not at all, 1 all the way")]
        [Range(0f, 1f)]
        public float HoverTintAmount { get; set; }

        [Tooltip("How see-through it is with the mouse away")]
        [Range(0f, 1f)]
        public float IdleAlpha { get; set; } = 1f;

        [Tooltip("How see-through it is with the mouse over it")]
        [Range(0f, 1f)]
        public float HoverAlpha { get; set; } = 1f;

        [Tooltip("Counts the clickable being Selected as the mouse being over it")]
        public bool WhenSelected { get; set; } = true;

        /// <summary>How far in the hover is for this transition now: its clickable's, or all the way while that's selected.</summary>
        internal float Amount()
        {
            for (Transform? at = Transform; at != null; at = at.Parent)
            {
                if (at.GameObject.GetComponent<UIClickable>() is not { } clickable) continue;
                return WhenSelected && clickable.Selected ? 1f : clickable.Hover;
            }

            return 0f;
        }
    }
}
