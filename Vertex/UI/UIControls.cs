using System.Numerics;

using Vertex.Input;

namespace Vertex.UI
{
    /// <summary>How a <see cref="UIToggle"/> looks.</summary>
    public enum ToggleLook
    {
        /// <summary>A box that's ticked, with the label after it.</summary>
        Box,

        /// <summary>A switch at the right end, its knob sliding across as it goes on, with the label at the left.</summary>
        Switch
    }

    /// <summary>
    /// A box to tick, with a label beside it: a setting that's on or off. Clicking it (the box or the label) switches it.
    /// Code hears through <see cref="Changed"/>, visual scripts on its object through On Value Changed.
    /// </summary>
    public sealed class UIToggle : UIGraphic
    {
        private bool _isOn;

        [Tooltip("Whether it's ticked")]
        public bool IsOn
        {
            get => _isOn;
            set
            {
                if (_isOn == value) return;
                _isOn = value;
                Changed?.Invoke(value);
                TellScripts("Value Changed", ("Value", value));
            }
        }

        public string Label { get; set; } = "Toggle";

        /// <summary>The label's font; with none, the engine's own.</summary>
        public Font? Font { get; set; }

        [Range(6f, 120f)]
        public float FontSize { get; set; } = 20f;

        public Color LabelColor { get; set; } = Color.White;
        public Color BoxColor { get; set; } = new(0.2f, 0.22f, 0.26f, 0.95f);
        public Color CheckColor { get; set; } = new(0.35f, 0.6f, 1f, 1f);

        [Tooltip("A box to tick, or a switch that slides")]
        public ToggleLook Look { get; set; } = ToggleLook.Box;

        [Tooltip("The switch's size, in UI units")]
        [ShowWhen(nameof(Look), ToggleLook.Switch)]
        public Vector2 SwitchSize { get; set; } = new(44f, 22f);

        [Tooltip("The switch's colour when it's off (it shades to Check Color as it goes on)")]
        [ShowWhen(nameof(Look), ToggleLook.Switch)]
        public Color OffColor { get; set; } = new(1f, 1f, 1f, 0.15f);

        [Tooltip("The switch's knob")]
        [ShowWhen(nameof(Look), ToggleLook.Switch)]
        public Color KnobColor { get; set; } = Color.White;

        [Tooltip("Square corners on the box, or on the switch and its knob, rather than round")]
        public bool Square { get; set; }

        [Tooltip("A line round the box, or round the switch and its knob, in this colour: see-through (the default) for none")]
        public Color OutlineColor { get; set; } = new(0f, 0f, 0f, 0f);

        [Range(0f, 8f)]
        public float OutlineWidth { get; set; } = 2f;

        [Tooltip("How quickly it eases on and off")]
        [Range(1f, 60f)]
        public float Speed { get; set; } = 20f;

        /// <summary>Whether it can be clicked. One that can't is drawn faded.</summary>
        public bool Interactable { get; set; } = true;

        /// <summary>Raised when it's ticked or unticked, with whether it's now on.</summary>
        public event Action<bool>? Changed;

        // Eases the tick in and out.
        private float _shown;

        protected internal override bool TakesMouse => Interactable;

        protected internal override void Release(bool over)
        {
            if (over) IsOn = !IsOn;
        }

        protected internal override void Draw(Vector2 position, Vector2 size, bool hovered, bool pressed)
        {
            if (Look == ToggleLook.Switch)
            {
                DrawSwitch(position, size);
                return;
            }

            _shown += ((_isOn ? 1f : 0f) - _shown) * (1f - MathF.Exp(-Speed * Time.DeltaTime));

            float box = MathF.Min(size.Y, 28f);
            var at = new Vector2(position.X, position.Y + (size.Y - box) * 0.5f);
            Color boxColor = Interactable ? BoxColor : UIButton.Faded(BoxColor);
            if (hovered && Interactable) boxColor = Color.Lerp(boxColor, Color.White, 0.08f);
            Canvas.DrawRect(at, new Vector2(box), boxColor, Square ? 0f : box * 0.2f);
            Outline(at, new Vector2(box), Square ? 0f : box * 0.2f);

            if (_shown > 0.01f)
            {
                // Ticked, the box fills with its colour and a white tick is drawn on, stroke by stroke.
                Color fill = Interactable ? CheckColor : UIButton.Faded(CheckColor);
                Canvas.DrawRect(at, new Vector2(box), fill with { A = fill.A * _shown }, Square ? 0f : box * 0.2f);
                Outline(at, new Vector2(box), Square ? 0f : box * 0.2f);

                Vector2 a = at + new Vector2(box * 0.24f, box * 0.52f), b = at + new Vector2(box * 0.42f, box * 0.7f), c = at + new Vector2(box * 0.76f, box * 0.32f);
                float first = Math.Clamp(_shown / 0.4f, 0f, 1f), second = Math.Clamp((_shown - 0.4f) / 0.6f, 0f, 1f);
                Color tick = new(1f, 1f, 1f, Interactable ? 1f : 0.5f);
                Canvas.DrawLine(a, Vector2.Lerp(a, b, first), box * 0.11f, tick);
                if (second > 0f) Canvas.DrawLine(b, Vector2.Lerp(b, c, second), box * 0.11f, tick);
            }

            Color label = Interactable ? LabelColor : UIButton.Faded(LabelColor);
            var labelAt = new Vector2(position.X + box + 10f, position.Y);
            UIText.DrawText(Font ?? UI.Font.Default, Label, FontSize, label, TextAlign.Left, TextVerticalAlign.Middle, wrap: false, shadow: false,
                labelAt, new Vector2(MathF.Max(size.X - box - 10f, 0f), size.Y));
        }

        private void Outline(Vector2 at, Vector2 size, float radius)
        {
            if (OutlineColor.A > 0f && OutlineWidth > 0f) Canvas.DrawRectOutline(at, size, Interactable ? OutlineColor : UIButton.Faded(OutlineColor), OutlineWidth, radius);
        }

        // The switch at the right end, its knob sliding over as it eases on, in real time so it moves while paused.
        private void DrawSwitch(Vector2 position, Vector2 size)
        {
            _shown += ((_isOn ? 1f : 0f) - _shown) * MathF.Min(Time.UnscaledDeltaTime * Speed, 1f);
            Vector2 pill = Vector2.Min(SwitchSize, size);
            var at = new Vector2(position.X + size.X - pill.X, position.Y + (size.Y - pill.Y) * 0.5f);
            Color Shown(Color color) => Interactable ? color : UIButton.Faded(color);
            Canvas.DrawRect(at, pill, Shown(Color.Lerp(OffColor, CheckColor, _shown)), Square ? 0f : pill.Y * 0.5f);
            Outline(at, pill, Square ? 0f : pill.Y * 0.5f);
            float knob = MathF.Max(pill.Y * 0.5f - 3f, 1f);
            var knobAt = at + new Vector2(pill.Y * 0.5f + (pill.X - pill.Y) * _shown, pill.Y * 0.5f);
            if (Square) Canvas.DrawRect(knobAt - new Vector2(knob), new Vector2(knob * 2f), Shown(KnobColor));
            else Canvas.DrawCircle(knobAt, knob, Shown(KnobColor));
            Outline(knobAt - new Vector2(knob), new Vector2(knob * 2f), Square ? 0f : knob);

            if (Label.Length == 0) return;
            UIText.DrawText(Font ?? UI.Font.Default, Label, FontSize, Shown(LabelColor), TextAlign.Left, TextVerticalAlign.Middle, wrap: false, shadow: false,
                position, new Vector2(MathF.Max(size.X - pill.X - 10f, 0f), size.Y));
        }
    }

    /// <summary>
    /// A knob dragged along a track, for a number between <see cref="Min"/> and <see cref="Max"/>: volume, a mouse's
    /// sensitivity. Clicking the track jumps there. Code hears through <see cref="Changed"/>, visual scripts on its object
    /// through On Value Changed.
    /// </summary>
    public sealed class UISlider : UIGraphic
    {
        private float _value = 0.5f;

        [Tooltip("Where the knob is, from Min to Max")]
        public float Value
        {
            get => _value;
            set
            {
                float kept = Keep(value);
                if (kept == _value) return;
                _value = kept;
                Changed?.Invoke(kept);
                TellScripts("Value Changed", ("Value", kept));
            }
        }

        [Tooltip("The value with the knob at the left end")]
        public float Min { get; set; }

        [Tooltip("The value with the knob at the right end")]
        public float Max { get; set; } = 1f;

        [Tooltip("Only lets it stop on whole numbers: 1, 2, 3")]
        public bool WholeNumbers { get; set; }

        public Color TrackColor { get; set; } = new(1f, 1f, 1f, 0.15f);
        public Color FillColor { get; set; } = new(0.35f, 0.6f, 1f, 1f);
        public Color KnobColor { get; set; } = Color.White;

        [Header("Look")]
        [Tooltip("The track runs the whole width, the knob's middle reaching each end, rather than the knob staying inside it")]
        public bool FullWidthTrack { get; set; }

        [Tooltip("How thick the track is, in UI units: 0 sets it by the slider's height")]
        public float TrackHeight { get; set; }

        [Tooltip("How big the knob is, in UI units from its middle: 0 sets it by the slider's height")]
        public float KnobRadius { get; set; }

        [Tooltip("How much bigger the knob gets with the mouse over it or dragging it, in UI units")]
        public float KnobHoverGrow { get; set; }

        [Tooltip("The colour the knob shades to with the mouse over it or dragging it: see-through (the default) for none")]
        public Color KnobHoverColor { get; set; } = new(0f, 0f, 0f, 0f);

        [Tooltip("A soft shadow under the knob, a little bigger than it: see-through (the default) for none")]
        public Color KnobShadowColor { get; set; } = new(0f, 0f, 0f, 0f);

        [Tooltip("How far the knob's shadow sits under it, in UI units")]
        public Vector2 KnobShadowOffset { get; set; } = new(0f, 1.5f);

        [Tooltip("A square knob on a square-ended track, rather than round ones")]
        public bool Square { get; set; }

        [Tooltip("A line round the track and the knob, in this colour: see-through (the default) for none")]
        public Color OutlineColor { get; set; } = new(0f, 0f, 0f, 0f);

        [Range(0f, 8f)]
        public float OutlineWidth { get; set; } = 2f;

        [Tooltip("How quickly the knob's hover eases in and out")]
        [Range(1f, 60f)]
        public float HoverSpeed { get; set; } = 16f;

        // The mouse's hover, eased in real time, and whether it's being dragged.
        private float _hover;
        private bool _dragging;

        /// <summary>Whether it can be dragged. One that can't is drawn faded.</summary>
        public bool Interactable { get; set; } = true;

        /// <summary>Raised when its value changes, with the new value.</summary>
        public event Action<float>? Changed;

        /// <summary>How far along the track the value is, from 0 to 1.</summary>
        public float Fraction => Max != Min ? Math.Clamp((_value - Min) / (Max - Min), 0f, 1f) : 0f;

        private float Keep(float value)
        {
            float low = MathF.Min(Min, Max), high = MathF.Max(Min, Max);
            value = Math.Clamp(value, low, high);
            return WholeNumbers ? MathF.Round(value) : value;
        }

        protected internal override bool TakesMouse => Interactable;

        protected internal override void Press(Vector2 mouse, Vector2 position, Vector2 size)
        {
            _dragging = true;
            Drag(mouse, position, size);
        }

        protected internal override void Release(bool over) => _dragging = false;

        protected internal override void Drag(Vector2 mouse, Vector2 position, Vector2 size)
        {
            (float start, float travel) = Travel(position, size);
            float fraction = Math.Clamp((mouse.X - start) / MathF.Max(travel, 1f), 0f, 1f);
            Value = Min + (Max - Min) * fraction;
        }

        private float KnobSize(Vector2 size) => KnobRadius > 0f ? KnobRadius * 2f : MathF.Min(size.Y, 24f);

        // Where the knob's middle runs, across the screen: from Start, Travel along.
        private (float Start, float Travel) Travel(Vector2 position, Vector2 size)
        {
            if (FullWidthTrack) return (position.X, size.X);
            float knob = KnobSize(size);
            return (position.X + knob * 0.5f, MathF.Max(size.X - knob, 0f));
        }

        private bool Styled => Square || OutlineColor.A > 0f || FullWidthTrack || TrackHeight > 0f || KnobRadius > 0f || KnobHoverGrow != 0f || KnobShadowColor.A > 0f || KnobHoverColor.A > 0f;

        protected internal override void Draw(Vector2 position, Vector2 size, bool hovered, bool pressed)
        {
            if (Styled)
            {
                DrawStyled(position, size, hovered, pressed);
                return;
            }

            float knob = KnobSize(size);
            float trackHeight = MathF.Max(knob * 0.25f, 3f);
            float y = position.Y + (size.Y - trackHeight) * 0.5f;
            float travel = MathF.Max(size.X - knob, 0f);
            float knobX = position.X + travel * Fraction;

            Color Shown(Color color) => Interactable ? color : UIButton.Faded(color);
            Canvas.DrawRect(new Vector2(position.X + knob * 0.5f, y), new Vector2(travel, trackHeight), Shown(TrackColor), trackHeight * 0.5f);
            Canvas.DrawRect(new Vector2(position.X + knob * 0.5f, y), new Vector2(knobX - position.X, trackHeight), Shown(FillColor), trackHeight * 0.5f);

            float grow = Interactable && (hovered || pressed) ? 1.1f : 1f;
            Canvas.DrawCircle(new Vector2(knobX + knob * 0.5f, position.Y + size.Y * 0.5f), knob * 0.5f * grow, Shown(KnobColor));
        }

        // With the look's settings: a track and fill as thick as asked, and a knob that grows and shades as the mouse comes.
        private void DrawStyled(Vector2 position, Vector2 size, bool hovered, bool pressed)
        {
            if (!pressed) _dragging = false;
            _hover += ((Interactable && (hovered || _dragging) ? 1f : 0f) - _hover) * MathF.Min(Time.UnscaledDeltaTime * HoverSpeed, 1f);

            float knob = KnobSize(size) * 0.5f;
            float trackHeight = TrackHeight > 0f ? TrackHeight : MathF.Max(knob * 0.5f, 3f);
            (float start, float travel) = Travel(position, size);
            float y = position.Y + (size.Y - trackHeight) * 0.5f;
            float knobX = start + travel * Fraction;

            Color Shown(Color color) => Interactable ? color : UIButton.Faded(color);
            float ends = Square ? 0f : trackHeight * 0.5f;
            Canvas.DrawRect(new Vector2(start, y), new Vector2(travel, trackHeight), Shown(TrackColor), ends);
            Canvas.DrawRect(new Vector2(start, y), new Vector2(knobX - start, trackHeight), Shown(FillColor), ends);
            bool lined = OutlineColor.A > 0f && OutlineWidth > 0f;
            if (lined) Canvas.DrawRectOutline(new Vector2(start, y), new Vector2(travel, trackHeight), Shown(OutlineColor), OutlineWidth, ends);

            var middle = new Vector2(knobX, y + trackHeight * 0.5f);
            float radius = knob + KnobHoverGrow * _hover;
            Color color = KnobHoverColor.A > 0f ? Color.Lerp(KnobColor, KnobHoverColor, _hover) : KnobColor;
            if (Square)
            {
                if (KnobShadowColor.A > 0f) Canvas.DrawRect(middle + KnobShadowOffset - new Vector2(radius + 1f), new Vector2((radius + 1f) * 2f), Shown(KnobShadowColor));
                Canvas.DrawRect(middle - new Vector2(radius), new Vector2(radius * 2f), Shown(color));
                if (lined) Canvas.DrawRectOutline(middle - new Vector2(radius), new Vector2(radius * 2f), Shown(OutlineColor), OutlineWidth);
                return;
            }

            if (KnobShadowColor.A > 0f) Canvas.DrawCircle(middle + KnobShadowOffset, radius + 1f, Shown(KnobShadowColor));
            Canvas.DrawCircle(middle, radius, Shown(color));
            if (lined) Canvas.DrawCircleOutline(middle, radius, Shown(OutlineColor), OutlineWidth);
        }
    }

    /// <summary>Which way a <see cref="UIProgressBar"/> fills.</summary>
    public enum FillDirection
    {
        LeftToRight,
        RightToLeft,
        BottomToTop,
        TopToBottom
    }

    /// <summary>A bar that fills as <see cref="Value"/> goes from 0 to 1: health, loading, a reload. It only shows; it isn't clicked.</summary>
    public sealed class UIProgressBar : UIGraphic
    {
        [Tooltip("How full it is: 0 empty, 1 full")]
        [Range(0f, 1f)]
        public float Value { get; set; } = 0.5f;

        [Tooltip("Which way it fills")]
        public FillDirection Direction { get; set; } = FillDirection.LeftToRight;

        public Color BackgroundColor { get; set; } = new(0f, 0f, 0f, 0.5f);
        public Color FillColor { get; set; } = new(0.3f, 0.85f, 0.4f, 1f);

        [Range(0f, 64f)]
        public float CornerRadius { get; set; } = 4f;

        [Tooltip("Space between the edge of the bar and its fill, in UI units")]
        [Range(0f, 16f)]
        public float Padding { get; set; } = 2f;

        [Tooltip("Eases the fill to a new value rather than jumping straight there")]
        public bool Smooth { get; set; } = true;

        [Tooltip("A rim round the outside of the bar, in this colour: see-through (the default) for none")]
        public Color OutlineColor { get; set; } = new(0f, 0f, 0f, 0f);

        [Tooltip("How wide the rim round the outside is, in UI units")]
        [Range(0f, 8f)]
        public float OutlineWidth { get; set; } = 1f;

        [Tooltip("The shortest the fill gets while there's any at all, in UI units: as long as the bar is thick keeps its ends round")]
        public float MinFillLength { get; set; }

        // The fill eases to a new value, rather than jumping.
        private float _shown = -1f;

        protected internal override void Draw(Vector2 position, Vector2 size, bool hovered, bool pressed)
        {
            float value = Math.Clamp(Value, 0f, 1f);
            _shown = _shown < 0f || !Smooth ? value : _shown + (value - _shown) * (1f - MathF.Exp(-14f * Time.DeltaTime));

            if (OutlineColor.A > 0f && OutlineWidth > 0f)
                Canvas.DrawRect(position - new Vector2(OutlineWidth), size + new Vector2(OutlineWidth * 2f), OutlineColor, CornerRadius + OutlineWidth);
            Canvas.DrawRect(position, size, BackgroundColor, CornerRadius);

            Vector2 inner = Vector2.Max(size - new Vector2(Padding * 2f), Vector2.Zero);
            Vector2 at = position + new Vector2(Padding);
            Vector2 fill = Direction is FillDirection.LeftToRight or FillDirection.RightToLeft ? new Vector2(inner.X * _shown, inner.Y) : new Vector2(inner.X, inner.Y * _shown);
            if (MinFillLength > 0f && _shown > 0f)
            {
                if (Direction is FillDirection.LeftToRight or FillDirection.RightToLeft) fill.X = MathF.Min(MathF.Max(fill.X, MinFillLength), MathF.Max(inner.X, MinFillLength));
                else fill.Y = MathF.Min(MathF.Max(fill.Y, MinFillLength), MathF.Max(inner.Y, MinFillLength));
            }
            if (Direction == FillDirection.RightToLeft) at.X += inner.X - fill.X;
            if (Direction == FillDirection.BottomToTop) at.Y += inner.Y - fill.Y;
            if (fill.X > 0.01f && fill.Y > 0.01f) Canvas.DrawRect(at, fill, FillColor, MathF.Max(CornerRadius - Padding, 0f));
        }
    }

    /// <summary>
    /// A box to type into: a name, a server's address, a chat message. Click it to type; Enter or clicking elsewhere
    /// finishes. Code hears each change through <see cref="Changed"/> and Enter through <see cref="Submitted"/>; visual
    /// scripts on its object through On Value Changed and On Submitted.
    /// <para>While it's being typed in, <see cref="UISystem.Typing"/> is true, so a game can leave the keys alone.</para>
    /// </summary>
    public sealed class UIInputField : UIGraphic
    {
        private readonly TextField _field = new();
        private string _text = "";

        [Tooltip("What's typed in it")]
        public string Text
        {
            get => _text;
            set
            {
                value ??= "";
                if (_text == value) return;
                _text = value;
                if (_field.Text != value) _field.SetText(value);
                Changed?.Invoke(value);
                TellScripts("Value Changed", ("Value", value));
            }
        }

        [Tooltip("Shown faintly while it's empty: what to type")]
        public string Placeholder { get; set; } = "Type here...";

        [Tooltip("The most characters it takes")]
        public int MaxLength { get; set; } = 64;

        [Tooltip("Shows dots in place of what's typed, for a password")]
        public bool Password { get; set; }

        /// <summary>The font; with none, the engine's own.</summary>
        public Font? Font { get; set; }

        [Range(6f, 120f)]
        public float FontSize { get; set; } = 20f;

        public Color TextColor { get; set; } = Color.White;
        public Color PlaceholderColor { get; set; } = new(1f, 1f, 1f, 0.4f);
        public Color BackgroundColor { get; set; } = new(0f, 0f, 0f, 0.45f);
        public Color FocusColor { get; set; } = new(0.35f, 0.6f, 1f, 1f);

        [Range(0f, 64f)]
        public float CornerRadius { get; set; } = 6f;

        [Tooltip("A line round it while it isn't being typed in: see-through (the default) for one only with the mouse over it")]
        public Color OutlineColor { get; set; } = new(0f, 0f, 0f, 0f);

        [Tooltip("How far in from its left edge the words start, in UI units")]
        public float TextPadding { get; set; } = 10f;

        [Tooltip("The blinking caret's colour while it's typed in: see-through (the default) for the text's")]
        public Color CaretColor { get; set; } = new(0f, 0f, 0f, 0f);

        [Tooltip("How wide the caret is, in UI units")]
        public float CaretWidth { get; set; } = 1.5f;

        [Tooltip("How tall the caret is, in UI units: 0 sets it by the text's size")]
        public float CaretHeight { get; set; }

        /// <summary>Whether it can be typed in. One that can't is drawn faded.</summary>
        public bool Interactable { get; set; } = true;

        /// <summary>Raised as it's typed in, with the text now.</summary>
        public event Action<string>? Changed;

        /// <summary>Raised when Enter is pressed in it, with the text.</summary>
        public event Action<string>? Submitted;

        /// <summary>Whether it's being typed in.</summary>
        public bool IsFocused => UISystem.FocusedInput == this;

        protected internal override bool TakesMouse => Interactable;

        protected internal override void Press(Vector2 mouse, Vector2 position, Vector2 size)
        {
            UISystem.FocusedInput = this;
            if (_field.Text != _text) _field.SetText(_text);
        }

        /// <summary>Takes this frame's typing. Called while it's focused.</summary>
        internal void Type()
        {
            _field.MaxLength = MaxLength;
            _field.PasswordChar = Password ? '•' : null;
            _field.Update();
            Text = _field.Text;

            if (InputSystem.GetKeyDown(Key.Enter) || InputSystem.GetKeyDown(Key.KeypadEnter))
            {
                Submitted?.Invoke(_text);
                TellScripts("Submitted", ("Text", _text));
                UISystem.FocusedInput = null;
            }
            else if (InputSystem.GetKeyDown(Key.Escape))
            {
                UISystem.FocusedInput = null;
            }
        }

        protected internal override void Draw(Vector2 position, Vector2 size, bool hovered, bool pressed)
        {
            Color Shown(Color color) => Interactable ? color : UIButton.Faded(color);
            Canvas.DrawRect(position, size, Shown(BackgroundColor), CornerRadius);
            if (IsFocused) Canvas.DrawRectOutline(position, size, FocusColor, 1.5f, CornerRadius);
            else if (OutlineColor.A > 0f) Canvas.DrawRectOutline(position, size, Shown(OutlineColor), 1f, CornerRadius);
            else if (hovered && Interactable) Canvas.DrawRectOutline(position, size, new Color(1f, 1f, 1f, 0.25f), 1f, CornerRadius);

            Font font = Font ?? UI.Font.Default;
            float padding = TextPadding;
            float width = MathF.Max(size.X - padding * 2f, 0f);
            var at = new Vector2(position.X + padding, position.Y + (size.Y - Canvas.LineHeight(font, FontSize)) * 0.5f);

            Canvas.PushClip(position, size);
            if (_text.Length == 0 && !IsFocused)
            {
                Canvas.DrawText(font, Placeholder, at, Shown(PlaceholderColor), FontSize);
            }
            else
            {
                _field.PasswordChar = Password ? '•' : null;
                if (!IsFocused && _field.Text != _text) _field.SetText(_text);
                _field.Draw(font, at, width, FontSize, Shown(TextColor), caret: IsFocused, CaretColor.A > 0f ? CaretColor : null, CaretWidth, CaretHeight);
            }

            Canvas.PopClip();
        }
    }
}
