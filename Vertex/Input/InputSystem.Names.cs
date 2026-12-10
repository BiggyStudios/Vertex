namespace Vertex.Input
{
    public static partial class InputSystem
    {
        /// <summary>
        /// A key's name for showing to players: "W", "Space", "Left Mouse", and pad controls as printed on that kind of
        /// pad ("A" on an Xbox pad, "Cross" on a PlayStation one, "B" on a Switch one; "LT", "L2", "ZL"). For prompts and
        /// rebinding screens.
        /// </summary>
        public static string NameOf(Key key, GamepadKind kind = GamepadKind.Other)
        {
            if (PadButtonOf(key) is GamepadButton button) return NameOf(button, kind);

            return key switch
            {
                Key.MouseLeft => "Left Mouse",
                Key.MouseRight => "Right Mouse",
                Key.MouseMiddle => "Middle Mouse",
                Key.MouseBack => "Mouse Back",
                Key.MouseForward => "Mouse Forward",
                >= Key.Number0 and <= Key.Number9 => ((int)(key - Key.Number0)).ToString(),
                >= Key.Keypad0 and <= Key.Keypad9 => "Keypad " + (int)(key - Key.Keypad0),
                Key.ShiftLeft => "Left Shift",
                Key.ShiftRight => "Right Shift",
                Key.ControlLeft => "Left Ctrl",
                Key.ControlRight => "Right Ctrl",
                Key.AltLeft => "Left Alt",
                Key.AltRight => "Right Alt",
                Key.SuperLeft or Key.SuperRight => OperatingSystem.IsMacOS() ? "Cmd" : "Win",
                Key.Apostrophe => "'",
                Key.Comma => ",",
                Key.Minus => "-",
                Key.Period => ".",
                Key.Slash => "/",
                Key.Semicolon => ";",
                Key.Equal => "=",
                Key.LeftBracket => "[",
                Key.BackSlash => "\\",
                Key.RightBracket => "]",
                Key.GraveAccent => "`",
                Key.Backspace => "Backspace",
                Key.Escape => "Esc",
                Key.PageUp => "Page Up",
                Key.PageDown => "Page Down",
                Key.CapsLock => "Caps Lock",
                Key.ScrollLock => "Scroll Lock",
                Key.NumLock => "Num Lock",
                Key.PrintScreen => "Print Screen",
                Key.KeypadDecimal => "Keypad .",
                Key.KeypadDivide => "Keypad /",
                Key.KeypadMultiply => "Keypad *",
                Key.KeypadSubtract => "Keypad -",
                Key.KeypadAdd => "Keypad +",
                Key.KeypadEnter => "Keypad Enter",
                Key.KeypadEqual => "Keypad =",
                Key.Unknown => "None",
                _ => key.ToString()
            };
        }

        /// <summary>A pad control's name as printed on that kind of pad (see <see cref="NameOf(Key, GamepadKind)"/>).</summary>
        public static string NameOf(GamepadButton button, GamepadKind kind = GamepadKind.Other)
        {
            bool sony = kind == GamepadKind.PlayStation, nintendo = kind == GamepadKind.Switch;
            return button switch
            {
                GamepadButton.South => sony ? "Cross" : nintendo ? "B" : "A",
                GamepadButton.East => sony ? "Circle" : nintendo ? "A" : "B",
                GamepadButton.West => sony ? "Square" : nintendo ? "Y" : "X",
                GamepadButton.North => sony ? "Triangle" : nintendo ? "X" : "Y",
                GamepadButton.LeftShoulder => sony ? "L1" : nintendo ? "L" : "LB",
                GamepadButton.RightShoulder => sony ? "R1" : nintendo ? "R" : "RB",
                GamepadButton.LeftTrigger => sony ? "L2" : nintendo ? "ZL" : "LT",
                GamepadButton.RightTrigger => sony ? "R2" : nintendo ? "ZR" : "RT",
                GamepadButton.Select => sony ? "Share" : nintendo ? "-" : "View",
                GamepadButton.Start => sony ? "Options" : nintendo ? "+" : "Menu",
                GamepadButton.Home => sony ? "PS" : nintendo ? "Home" : "Guide",
                GamepadButton.LeftStickPress => sony ? "L3" : "Left Stick",
                GamepadButton.RightStickPress => sony ? "R3" : "Right Stick",
                GamepadButton.DpadUp => "D-Pad Up",
                GamepadButton.DpadRight => "D-Pad Right",
                GamepadButton.DpadDown => "D-Pad Down",
                GamepadButton.DpadLeft => "D-Pad Left",
                GamepadButton.LeftStickUp => "Left Stick Up",
                GamepadButton.LeftStickDown => "Left Stick Down",
                GamepadButton.LeftStickLeft => "Left Stick Left",
                GamepadButton.LeftStickRight => "Left Stick Right",
                GamepadButton.RightStickUp => "Right Stick Up",
                GamepadButton.RightStickDown => "Right Stick Down",
                GamepadButton.RightStickLeft => "Right Stick Left",
                _ => "Right Stick Right"
            };
        }
    }
}
