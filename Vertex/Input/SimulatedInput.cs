using System.Numerics;

namespace Vertex.Input
{
    /// <summary>
    /// Presses keys and buttons as if the player had: for automated tests, bots and replays. Everything here reaches the
    /// game through <see cref="InputSystem"/> exactly like real input, including GetKeyDown on the next frame.
    /// </summary>
    public static class SimulatedInput
    {
        public static void PressKey(Key key) => InputSystem.PressKey(key);
        public static void ReleaseKey(Key key) => InputSystem.ReleaseKey(key);

        public static void PressButton(MouseButton button) => InputSystem.PressButton(button);
        public static void ReleaseButton(MouseButton button) => InputSystem.ReleaseButton(button);

        /// <summary>Moves the mouse to <paramref name="position"/> in window pixels; the move shows in MouseDelta.</summary>
        public static void MoveMouse(Vector2 position) => InputSystem.MoveMouse(position);

        public static void Scroll(float amount) => InputSystem.Scroll(amount);

        public static void Type(string text)
        {
            foreach (char character in text) InputSystem.TypeCharacter(character);
        }

        /// <summary>Lets go of every key and button that's held.</summary>
        public static void ReleaseAll() => InputSystem.ReleaseAll();

        /// <summary>Forgets all input, as if the game had just started: nothing held, no mouse position, cursor unlocked, no pads.</summary>
        public static void Reset() => InputSystem.Reset();

        // ---------------------------------------------------------------- Gamepads

        private static readonly SimulatedPads _pads = new();

        /// <summary>
        /// Plugs in a pretend gamepad, which shows in <see cref="Gamepad.All"/> like a real one. Its rumble is kept
        /// (<see cref="Gamepad.RumbleNow"/>) rather than felt.
        /// </summary>
        public static Gamepad ConnectGamepad(string name = "Simulated Gamepad", GamepadKind kind = GamepadKind.Xbox, string id = "simulated") =>
            Gamepad.Connect(name, id, _pads, null, kind);

        /// <summary>Unplugs a pad, as if its cable was pulled.</summary>
        public static void DisconnectGamepad(Gamepad pad) => Gamepad.Disconnect(pad);

        /// <summary>Presses a pad's button, or pushes a trigger or stick all the way that way.</summary>
        public static void PressGamepadButton(Gamepad pad, GamepadButton button) => SetGamepadButton(pad, button, 1f);

        public static void ReleaseGamepadButton(Gamepad pad, GamepadButton button) => SetGamepadButton(pad, button, 0f);

        /// <summary>Puts one of a pad's sticks where it's given (-1 to 1 each way, up positive), before the dead zone.</summary>
        public static void MoveGamepadStick(Gamepad pad, bool right, Vector2 stick)
        {
            if (right) pad.RawRight = stick;
            else pad.RawLeft = stick;
            pad.Refresh();
        }

        /// <summary>Pulls one of a pad's triggers this far, from 0 to 1.</summary>
        public static void PullGamepadTrigger(Gamepad pad, bool right, float pulled)
        {
            if (right) pad.RawRightTrigger = pulled;
            else pad.RawLeftTrigger = pulled;
            pad.Refresh();
        }

        private static void SetGamepadButton(Gamepad pad, GamepadButton button, float value)
        {
            switch (button)
            {
                case < (GamepadButton)Gamepad.PhysicalButtons:
                    pad.Buttons[(int)button] = value > 0f;
                    pad.Refresh();
                    break;
                case GamepadButton.LeftTrigger:
                    PullGamepadTrigger(pad, false, value);
                    break;
                case GamepadButton.RightTrigger:
                    PullGamepadTrigger(pad, true, value);
                    break;
                default:
                    bool right = button >= GamepadButton.RightStickUp;
                    // Up, down, left, right, for each stick.
                    Vector2 way = ((button - GamepadButton.LeftStickUp) % 4) switch
                    {
                        0 => Vector2.UnitY,
                        1 => -Vector2.UnitY,
                        2 => -Vector2.UnitX,
                        _ => Vector2.UnitX
                    };
                    MoveGamepadStick(pad, right, way * value);
                    break;
            }
        }

        /// <summary>Pretend pads: nothing to read, rumble kept on the pad itself.</summary>
        private sealed class SimulatedPads : IGamepadSource
        {
            public void Poll() {}

            public bool CanRumble(Gamepad pad) => true;
        }
    }
}
