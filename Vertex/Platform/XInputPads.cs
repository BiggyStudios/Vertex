using System.Numerics;
using System.Runtime.InteropServices;

using Vertex.Input;

namespace Vertex.Platform
{
    /// <summary>
    /// Xbox pads (and those that act like them) on Windows, read through XInput, which can also rumble them: GLFW reads
    /// them too but can't rumble, so <see cref="GlfwGamepads"/> leaves them to this. Up to four, by XInput's slot.
    /// </summary>
    internal sealed partial class XInputPads : IGamepadSource
    {
        private const int Slots = 4;

        // Asking an empty slot is slow (a millisecond or more), so empty ones are asked again only now and then.
        private const double RecheckSeconds = 1.5;

        private readonly Gamepad?[] _pads = new Gamepad?[Slots];
        private readonly double[] _checkAt = new double[Slots];
        private bool _useEx = true;
        private bool _broken;

        public void Poll()
        {
            if (_broken) return;

            double now = Environment.TickCount64 / 1000.0;
            for (int slot = 0; slot < Slots; slot++)
            {
                Gamepad? pad = _pads[slot];
                if (pad == null && now < _checkAt[slot]) continue;

                if (!Read(slot, out State state))
                {
                    if (_broken) return;
                    if (pad != null)
                    {
                        Gamepad.Disconnect(pad);
                        _pads[slot] = null;
                        Log.Info($"Gamepad disconnected: {pad}.");
                    }

                    _checkAt[slot] = now + RecheckSeconds;
                    continue;
                }

                if (pad == null)
                {
                    pad = _pads[slot] = Gamepad.Connect("Xbox Controller", "78696e70757401000000000000000000", this, slot, GamepadKind.Xbox);
                    Log.Info($"Gamepad connected: {pad} (XInput slot {slot + 1}), can rumble.");
                }

                Feed(pad, state.Pad);
            }
        }

        private bool Read(int slot, out State state)
        {
            state = default;
            try
            {
                uint result;
                if (_useEx)
                {
                    try
                    {
                        result = GetStateEx((uint)slot, out state);
                    }
                    catch (EntryPointNotFoundException)
                    {
                        _useEx = false;
                        result = GetState((uint)slot, out state);
                    }
                }
                else result = GetState((uint)slot, out state);

                return result == 0;
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                Log.Warning($"XInput isn't there, so Xbox pads are read without rumble: {exception.Message}");
                _broken = true;
                return false;
            }
        }

        // XInput's buttons, in GamepadButton's order up to the d-pad (0x400 is the guide button, only from the Ex call).
        private static readonly ushort[] _bits = [0x1000, 0x2000, 0x4000, 0x8000, 0x0100, 0x0200, 0x0020, 0x0010, 0x0400, 0x0040, 0x0080, 0x0001, 0x0008, 0x0002, 0x0004];

        private static void Feed(Gamepad pad, PadState state)
        {
            for (int i = 0; i < Gamepad.PhysicalButtons; i++) pad.Buttons[i] = (state.Buttons & _bits[i]) != 0;
            pad.RawLeft = Stick(state.LeftX, state.LeftY);
            pad.RawRight = Stick(state.RightX, state.RightY);
            pad.RawLeftTrigger = state.LeftTrigger / 255f;
            pad.RawRightTrigger = state.RightTrigger / 255f;
            pad.Refresh();
        }

        private static Vector2 Stick(short x, short y) => new(MathF.Max(x / 32767f, -1f), MathF.Max(y / 32767f, -1f));

        public bool CanRumble(Gamepad pad) => !_broken;

        public void Rumble(Gamepad pad, float low, float high)
        {
            if (_broken || pad.Handle is not int slot) return;

            var vibration = new Vibration { Low = (ushort)(low * 65535f), High = (ushort)(high * 65535f) };
            try
            {
                SetState((uint)slot, ref vibration);
            }
            catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
            {
                _broken = true;
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PadState
        {
            public ushort Buttons;
            public byte LeftTrigger;
            public byte RightTrigger;
            public short LeftX;
            public short LeftY;
            public short RightX;
            public short RightY;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct State
        {
            public uint Packet;
            public PadState Pad;

            // XInputGetStateEx writes four more bytes than XInputGetState.
            public uint Padding;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct Vibration
        {
            public ushort Low;
            public ushort High;
        }

        [LibraryImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
        private static partial uint GetState(uint slot, out State state);

        // Ordinal 100: XInputGetState with the guide button, not named in XInput's exports.
        [LibraryImport("xinput1_4.dll", EntryPoint = "#100")]
        private static partial uint GetStateEx(uint slot, out State state);

        [LibraryImport("xinput1_4.dll", EntryPoint = "XInputSetState")]
        private static partial uint SetState(uint slot, ref Vibration vibration);
    }
}
