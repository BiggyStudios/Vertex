using System.Numerics;

using Vertex.Input;

namespace Vertex.UI
{
    /// <summary>
    /// Draws what to press as a picture, for prompts and controls screens: a pad's buttons as they look on that kind of
    /// pad (the A, B, X and Y letters in rings on Xbox and Switch pads; the cross, circle, square and triangle on
    /// PlayStation ones; bumpers, triggers, sticks, the d-pad and the small middle buttons as their shapes), and keys and
    /// mouse buttons in the same style. Plain shapes in one ink, over an optional fill, so they suit any look:
    /// <code>
    /// float width = GamepadIcons.Draw(Key.GamepadSouth, pad.Kind, at, 24f, Color.White);
    /// Canvas.DrawText(font, "Jump", at + new Vector2(width + 6f, 2f), Color.White, 18f);
    /// </code>
    /// </summary>
    public static class GamepadIcons
    {
        /// <summary>How wide <see cref="Draw"/> draws <paramref name="key"/> at this height, in UI units.</summary>
        public static float Width(Key key, GamepadKind kind, float height, Font? font = null)
        {
            if (InputSystem.PadButtonOf(key) is GamepadButton button)
            {
                return button switch
                {
                    GamepadButton.LeftShoulder or GamepadButton.RightShoulder => height * 1.55f,
                    GamepadButton.LeftTrigger or GamepadButton.RightTrigger => height * 1.3f,
                    GamepadButton.Select or GamepadButton.Start => height * 1.3f,
                    _ => height
                };
            }

            if (InputSystem.ButtonOf(key) != null) return height * 0.72f;
            return MathF.Max(height, Canvas.MeasureText(font ?? Font.DefaultBold, InputSystem.NameOf(key), height * 0.5f).X + height * 0.55f);
        }

        /// <summary>
        /// Draws <paramref name="key"/> with its top-left corner at <paramref name="at"/>, <paramref name="height"/> UI units
        /// tall: outlines, letters and symbols in <paramref name="ink"/>, the inside of the shape in <paramref name="fill"/>
        /// (none if left out). Pad controls are drawn as on a <paramref name="kind"/> pad. Returns how wide it drew.
        /// </summary>
        public static float Draw(Key key, GamepadKind kind, Vector2 at, float height, Color ink, Color? fill = null, Font? font = null)
        {
            font ??= Font.DefaultBold;
            float width = Width(key, kind, height, font);
            var centre = at + new Vector2(width, height) * 0.5f;
            float thick = MathF.Max(height * 0.075f, 1f);
            Color inside = fill ?? new Color(0f, 0f, 0f, 0f);

            if (InputSystem.PadButtonOf(key) is GamepadButton button) Pad(button, kind, at, width, height, centre, thick, ink, inside, font);
            else if (InputSystem.ButtonOf(key) is MouseButton mouse) Mouse(mouse, at, width, height, centre, thick, ink, inside, font);
            else
            {
                Box(at, new Vector2(width, height), height * 0.22f, thick, ink, inside);
                Label(font, InputSystem.NameOf(key), centre, height * 0.5f, ink);
            }

            return width;
        }

        /// <summary>
        /// Draws what to press for <paramref name="action"/> on the device in use (<see cref="InputSystem.UsingGamepad"/>, or
        /// <paramref name="gamepad"/> if given; drawn as on a <paramref name="kind"/> pad if given, else the one in use):
        /// each of its keys there side by side, a whole stick as one stick, drawn as on the pad in use. Returns how wide it
        /// drew (0 if the action has nothing bound there).
        /// </summary>
        public static float DrawAction(InputAction action, Vector2 at, float height, Color ink, Color? fill = null, Font? font = null, bool? gamepad = null, GamepadKind? kind = null)
        {
            bool onPad = gamepad ?? InputSystem.UsingGamepad;
            GamepadKind padKind = kind ?? (action.Map?.Gamepad ?? Gamepad.Current)?.Kind ?? GamepadKind.Other;
            float x = 0f, gap = height * 0.18f;
            foreach (Key key in Shown(action, onPad))
            {
                if (x > 0f) x += gap;
                x += key is >= StickLeft and <= StickRight
                    ? WholeStick(key == StickRight, at + new Vector2(x, 0f), height, ink, fill ?? new Color(0f, 0f, 0f, 0f), font ?? Font.DefaultBold)
                    : Draw(key, padKind, at + new Vector2(x, 0f), height, ink, fill, font);
            }

            return x;
        }

        /// <summary>How wide <see cref="DrawAction"/> draws <paramref name="action"/>.</summary>
        public static float ActionWidth(InputAction action, float height, Font? font = null, bool? gamepad = null, GamepadKind? kind = null)
        {
            bool onPad = gamepad ?? InputSystem.UsingGamepad;
            GamepadKind padKind = kind ?? (action.Map?.Gamepad ?? Gamepad.Current)?.Kind ?? GamepadKind.Other;
            float x = 0f, gap = height * 0.18f;
            foreach (Key key in Shown(action, onPad))
            {
                if (x > 0f) x += gap;
                x += key is >= StickLeft and <= StickRight ? height : Width(key, padKind, height, font);
            }

            return x;
        }

        // Stand-ins for a whole stick among the keys shown (not real keys).
        private const Key StickLeft = (Key)90001, StickRight = (Key)90002;

        /// <summary>The action's keys on one device, in order, with all four ways of a stick folded into the stick.</summary>
        private static List<Key> Shown(InputAction action, bool gamepad)
        {
            var keys = action.Bindings.Where(binding => binding.IsGamepad == gamepad && binding.Key != Key.Unknown).Select(binding => binding.Key).Distinct().ToList();
            Fold(keys, Key.GamepadLeftStickUp, StickLeft);
            Fold(keys, Key.GamepadRightStickUp, StickRight);
            return keys;
        }

        private static void Fold(List<Key> keys, Key up, Key stick)
        {
            int at = keys.IndexOf(up);
            if (at < 0 || !keys.Contains(up + 1) || !keys.Contains(up + 2) || !keys.Contains(up + 3)) return;
            keys.RemoveAll(key => key >= up && key <= up + 3);
            keys.Insert(Math.Min(at, keys.Count), stick);
        }

        private static float WholeStick(bool right, Vector2 at, float height, Color ink, Color fill, Font font)
        {
            var centre = at + new Vector2(height * 0.5f);
            float thick = MathF.Max(height * 0.075f, 1f);
            Ring(centre, height * 0.5f, thick, ink, fill);
            Canvas.DrawCircleOutline(centre, height * 0.3f, ink, thick * 0.7f);
            Label(font, right ? "R" : "L", centre, height * 0.32f, ink);
            return height;
        }

        private static void Pad(GamepadButton button, GamepadKind kind, Vector2 at, float width, float height, Vector2 centre, float thick, Color ink, Color fill, Font font)
        {
            float radius = height * 0.5f;
            bool sony = kind == GamepadKind.PlayStation;
            switch (button)
            {
                case GamepadButton.South or GamepadButton.East or GamepadButton.West or GamepadButton.North:
                    Ring(centre, radius, thick, ink, fill);
                    if (sony) Symbol(button, centre, radius * 0.42f, thick * 1.15f, ink);
                    else Label(font, InputSystem.NameOf(button, kind), centre, height * 0.56f, ink);
                    break;

                case GamepadButton.LeftShoulder or GamepadButton.RightShoulder:
                    // A bumper: a low, wide bar.
                    Box(at + new Vector2(0f, height * 0.14f), new Vector2(width, height * 0.72f), height * 0.26f, thick, ink, fill);
                    Label(font, InputSystem.NameOf(button, kind), centre, height * 0.42f, ink);
                    break;

                case GamepadButton.LeftTrigger or GamepadButton.RightTrigger:
                    // A trigger: the full height, against the bumper's low bar.
                    Box(at, new Vector2(width, height), height * 0.3f, thick, ink, fill);
                    Label(font, InputSystem.NameOf(button, kind), centre, height * 0.42f, ink);
                    break;

                case GamepadButton.Select or GamepadButton.Start:
                    MiddleButton(button, kind, at, width, height, centre, thick, ink, fill);
                    break;

                case GamepadButton.Home:
                    Ring(centre, radius, thick, ink, fill);
                    if (sony) Label(font, "PS", centre, height * 0.42f, ink);
                    else House(centre, radius * 0.5f, thick, ink);
                    break;

                case GamepadButton.LeftStickPress or GamepadButton.RightStickPress:
                    Ring(centre, radius, thick, ink, fill);
                    Canvas.DrawCircleOutline(centre, radius * 0.72f, ink, thick * 0.7f);
                    Label(font, InputSystem.NameOf(button, kind), centre, height * 0.36f, ink);
                    break;

                case >= GamepadButton.DpadUp and <= GamepadButton.DpadLeft:
                    Dpad(button, centre, radius, thick, ink, fill);
                    break;

                default:
                    // A stick pushed one way: the stick, its letter, and an arrowhead on that side.
                    bool right = button >= GamepadButton.RightStickUp;
                    Ring(centre, radius, thick, ink, fill);
                    Canvas.DrawCircleOutline(centre, radius * 0.44f, ink, thick * 0.7f);
                    Label(font, right ? "R" : "L", centre, height * 0.3f, ink);
                    Vector2 way = ((button - GamepadButton.LeftStickUp) % 4) switch
                    {
                        0 => -Vector2.UnitY,
                        1 => Vector2.UnitY,
                        2 => -Vector2.UnitX,
                        _ => Vector2.UnitX
                    };
                    var across = new Vector2(-way.Y, way.X);
                    Canvas.DrawTriangle(centre + way * (radius - thick * 1.4f), centre + way * (radius * 0.52f) + across * radius * 0.3f,
                        centre + way * (radius * 0.52f) - across * radius * 0.3f, ink);
                    break;
            }
        }

        /// <summary>The PlayStation pad's four shapes.</summary>
        private static void Symbol(GamepadButton button, Vector2 centre, float size, float thick, Color ink)
        {
            switch (button)
            {
                case GamepadButton.South:
                    Canvas.DrawLine(centre - new Vector2(size), centre + new Vector2(size), thick, ink);
                    Canvas.DrawLine(centre + new Vector2(-size, size), centre + new Vector2(size, -size), thick, ink);
                    break;
                case GamepadButton.East:
                    Canvas.DrawCircleOutline(centre, size * 1.1f, ink, thick);
                    break;
                case GamepadButton.West:
                    Canvas.DrawRectOutline(centre - new Vector2(size * 0.95f), new Vector2(size * 1.9f), ink, thick);
                    break;
                default:
                    var top = new Vector2(centre.X, centre.Y - size * 1.1f);
                    var left = new Vector2(centre.X - size * 1.1f, centre.Y + size * 0.75f);
                    var right = new Vector2(centre.X + size * 1.1f, centre.Y + size * 0.75f);
                    Canvas.DrawPolyline([top, right, left, top], thick, ink);
                    break;
            }
        }

        /// <summary>View and Menu, Share and Options, − and +: a small pill with its mark.</summary>
        private static void MiddleButton(GamepadButton button, GamepadKind kind, Vector2 at, float width, float height, Vector2 centre, float thick, Color ink, Color fill)
        {
            Box(at + new Vector2(0f, height * 0.18f), new Vector2(width, height * 0.64f), height * 0.32f, thick, ink, fill);
            float mark = height * 0.16f;
            bool start = button == GamepadButton.Start;
            switch (kind)
            {
                case GamepadKind.Switch:
                    Canvas.DrawLine(centre - new Vector2(mark, 0f), centre + new Vector2(mark, 0f), thick, ink);
                    if (start) Canvas.DrawLine(centre - new Vector2(0f, mark), centre + new Vector2(0f, mark), thick, ink);
                    break;
                case GamepadKind.PlayStation when !start:
                    // Share: three short upright strokes.
                    for (int i = -1; i <= 1; i++) Canvas.DrawLine(centre + new Vector2(i * mark, -mark * 0.8f), centre + new Vector2(i * mark, mark * 0.8f), thick * 0.8f, ink);
                    break;
                default:
                    if (start)
                    {
                        // Menu and Options: three lines.
                        for (int i = -1; i <= 1; i++) Canvas.DrawLine(centre + new Vector2(-mark, i * mark * 0.75f), centre + new Vector2(mark, i * mark * 0.75f), thick * 0.8f, ink);
                    }
                    else
                    {
                        // View: two windows, one over the other.
                        Canvas.DrawRectOutline(centre - new Vector2(mark * 1.1f, mark * 0.9f), new Vector2(mark * 1.4f, mark * 1.1f), ink, thick * 0.7f);
                        Canvas.DrawRectOutline(centre - new Vector2(mark * 0.3f, mark * 0.2f), new Vector2(mark * 1.4f, mark * 1.1f), ink, thick * 0.7f);
                    }

                    break;
            }
        }

        /// <summary>The d-pad as a cross, the arm for this direction filled in.</summary>
        private static void Dpad(GamepadButton button, Vector2 centre, float radius, float thick, Color ink, Color fill)
        {
            float arm = radius * 0.38f;
            Canvas.DrawRect(centre - new Vector2(radius, arm), new Vector2(radius * 2f, arm * 2f), fill, radius * 0.12f);
            Canvas.DrawRect(centre - new Vector2(arm, radius), new Vector2(arm * 2f, radius * 2f), fill, radius * 0.12f);

            Vector2[] outline =
            [
                centre + new Vector2(-arm, -radius), centre + new Vector2(arm, -radius), centre + new Vector2(arm, -arm),
                centre + new Vector2(radius, -arm), centre + new Vector2(radius, arm), centre + new Vector2(arm, arm),
                centre + new Vector2(arm, radius), centre + new Vector2(-arm, radius), centre + new Vector2(-arm, arm),
                centre + new Vector2(-radius, arm), centre + new Vector2(-radius, -arm), centre + new Vector2(-arm, -arm),
                centre + new Vector2(-arm, -radius)
            ];
            Canvas.DrawPolyline(outline, thick, ink);

            float inset = thick * 1.25f;
            switch (button)
            {
                case GamepadButton.DpadUp:
                    Canvas.DrawRect(centre + new Vector2(-arm + inset, -radius + inset), new Vector2((arm - inset) * 2f, radius - arm), ink, thick * 0.5f);
                    break;
                case GamepadButton.DpadDown:
                    Canvas.DrawRect(centre + new Vector2(-arm + inset, arm), new Vector2((arm - inset) * 2f, radius - arm - inset), ink, thick * 0.5f);
                    break;
                case GamepadButton.DpadLeft:
                    Canvas.DrawRect(centre + new Vector2(-radius + inset, -arm + inset), new Vector2(radius - arm, (arm - inset) * 2f), ink, thick * 0.5f);
                    break;
                default:
                    Canvas.DrawRect(centre + new Vector2(arm, -arm + inset), new Vector2(radius - arm - inset, (arm - inset) * 2f), ink, thick * 0.5f);
                    break;
            }
        }

        /// <summary>A mouse: its body, the split between the buttons, the wheel, and a dot on the button meant.</summary>
        private static void Mouse(MouseButton button, Vector2 at, float width, float height, Vector2 centre, float thick, Color ink, Color fill, Font font)
        {
            Box(at, new Vector2(width, height), width * 0.5f, thick, ink, fill);
            float split = at.Y + height * 0.44f;
            Canvas.DrawLine(new Vector2(at.X + thick, split), new Vector2(at.X + width - thick, split), thick * 0.8f, ink);
            Canvas.DrawLine(new Vector2(centre.X, at.Y + thick), new Vector2(centre.X, split), thick * 0.8f, ink);

            var wheel = new Vector2(width * 0.16f, height * 0.18f);
            var wheelAt = new Vector2(centre.X - wheel.X * 0.5f, at.Y + height * 0.14f);
            if (button == MouseButton.Middle) Canvas.DrawRect(wheelAt, wheel, ink, wheel.X * 0.5f);
            else Canvas.DrawRectOutline(wheelAt, wheel, ink, thick * 0.6f, wheel.X * 0.5f);

            float dot = width * 0.13f;
            switch (button)
            {
                case MouseButton.Left:
                    Canvas.DrawCircle(new Vector2(at.X + width * 0.26f, at.Y + height * 0.27f), dot, ink);
                    break;
                case MouseButton.Right:
                    Canvas.DrawCircle(new Vector2(at.X + width * 0.74f, at.Y + height * 0.27f), dot, ink);
                    break;
                case MouseButton.Middle:
                    break;
                default:
                    // The side buttons: their number on the body.
                    Label(font, button == MouseButton.Button4 ? "4" : "5", new Vector2(centre.X, at.Y + height * 0.72f), height * 0.32f, ink);
                    break;
            }
        }

        private static void House(Vector2 centre, float size, float thick, Color ink)
        {
            var roofTop = new Vector2(centre.X, centre.Y - size * 1.05f);
            Canvas.DrawPolyline([new Vector2(centre.X - size, centre.Y - size * 0.1f), roofTop, new Vector2(centre.X + size, centre.Y - size * 0.1f)], thick, ink);
            Canvas.DrawPolyline([new Vector2(centre.X - size * 0.68f, centre.Y - size * 0.3f), new Vector2(centre.X - size * 0.68f, centre.Y + size * 0.85f),
                new Vector2(centre.X + size * 0.68f, centre.Y + size * 0.85f), new Vector2(centre.X + size * 0.68f, centre.Y - size * 0.3f)], thick, ink);
        }

        private static void Ring(Vector2 centre, float radius, float thick, Color ink, Color fill)
        {
            if (fill.A > 0f) Canvas.DrawCircle(centre, radius, fill);
            Canvas.DrawCircleOutline(centre, radius, ink, thick);
        }

        private static void Box(Vector2 at, Vector2 size, float radius, float thick, Color ink, Color fill)
        {
            if (fill.A > 0f) Canvas.DrawRect(at, size, fill, radius);
            Canvas.DrawRectOutline(at, size, ink, thick, radius);
        }

        private static void Label(Font font, string text, Vector2 centre, float size, Color ink)
        {
            Vector2 measured = Canvas.MeasureText(font, text, size);
            Canvas.DrawText(font, text, centre - measured * 0.5f, ink, size);
        }
    }
}
