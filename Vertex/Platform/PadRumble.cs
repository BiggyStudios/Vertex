using System.Globalization;

namespace Vertex.Platform
{
    /// <summary>
    /// A pad's motors, for pads GLFW reads but can't rumble: through evdev on Linux (<see cref="LinuxRumble"/>), HID on
    /// Windows for PlayStation and Switch pads (<see cref="HidRumble"/>), and the GameController framework on Mac
    /// (<see cref="MacRumble"/>).
    /// </summary>
    internal interface IPadRumble : IDisposable
    {
        /// <summary>Whether it can shake the pad now. The Mac's finds its pad a moment after GLFW does.</summary>
        bool Ready => true;

        /// <summary>Sets both motors, each 0 to 1 (heavy, light); 0 and 0 stops them.</summary>
        void Set(float low, float high);

        /// <summary>Called every frame: for pads that need telling again to keep going.</summary>
        void Poll() {}
    }

    /// <summary>The reports that set a pad's motors, for pads spoken to directly (HID on Windows).</summary>
    internal static class RumbleReports
    {
        public const ushort Sony = 0x054C, Nintendo = 0x057E;

        /// <summary>
        /// The USB vendor and product in a GLFW pad id: on every system GLFW writes them as little-endian pairs of hex
        /// digits at characters 8 and 16 ("030000004c050000cc09...": vendor 054c, product 09cc).
        /// </summary>
        public static bool VendorAndProduct(string guid, out ushort vendor, out ushort product)
        {
            bool read = Hex(guid, 8, out vendor);
            return Hex(guid, 16, out product) && read;
        }

        private static bool Hex(string guid, int at, out ushort value)
        {
            value = 0;
            if (guid.Length < at + 4) return false;
            if (!byte.TryParse(guid.AsSpan(at, 2), NumberStyles.HexNumber, null, out byte low)) return false;
            if (!byte.TryParse(guid.AsSpan(at + 2, 2), NumberStyles.HexNumber, null, out byte high)) return false;
            value = (ushort)(low | high << 8);
            return true;
        }

        /// <summary>What kind of pad a vendor and product are, as far as rumble goes.</summary>
        public static RumbleKind KindOf(ushort vendor, ushort product) => (vendor, product) switch
        {
            (Sony, 0x05C4 or 0x09CC or 0x0BA0) => RumbleKind.PlayStation4,
            (Sony, 0x0CE6 or 0x0DF2) => RumbleKind.PlayStation5,
            (Nintendo, 0x2009 or 0x2006 or 0x2007) => RumbleKind.Switch,
            _ => RumbleKind.None
        };

        private static byte Byte(float strength) => (byte)MathF.Round(Math.Clamp(strength, 0f, 1f) * 255f);

        /// <summary>A DualShock 4's USB output report (0x05): only the motors are marked as changed, so its light stays as it was.</summary>
        public static void PlayStation4(Span<byte> report, float low, float high)
        {
            report.Clear();
            report[0] = 0x05;
            report[1] = 0x01;
            report[4] = Byte(high);
            report[5] = Byte(low);
        }

        /// <summary>A DualSense's USB output report (0x02): its motors as a DualShock's (rather than its sound-driven haptics), and nothing else changed.</summary>
        public static void PlayStation5(Span<byte> report, float low, float high)
        {
            report.Clear();
            report[0] = 0x02;
            report[1] = 0x01 | 0x02;
            report[3] = Byte(high);
            report[4] = Byte(low);
        }

        /// <summary>
        /// A Switch pad's rumble-only report (0x10): the same shake for its left and right sides (a Joy-Con uses its own).
        /// <paramref name="counter"/> goes up by one each report sent.
        /// </summary>
        public static void Switch(Span<byte> report, int counter, float low, float high)
        {
            report.Clear();
            report[0] = 0x10;
            report[1] = (byte)(counter & 0x0F);
            SwitchRumble(report.Slice(2, 4), low, high);
            SwitchRumble(report.Slice(6, 4), low, high);
        }

        /// <summary>A Switch pad's report that turns its motors on (subcommand 0x48), which they need before they'll shake.</summary>
        public static void SwitchEnable(Span<byte> report, int counter)
        {
            report.Clear();
            report[0] = 0x01;
            report[1] = (byte)(counter & 0x0F);
            SwitchRumble(report.Slice(2, 4), 0f, 0f);
            SwitchRumble(report.Slice(6, 4), 0f, 0f);
            report[10] = 0x48;
            report[11] = 0x01;
        }

        /// <summary>
        /// One side's four rumble bytes: a high band at 320 Hz shaking <paramref name="high"/> hard and a low band at
        /// 160 Hz shaking <paramref name="low"/> hard (the pads' own resting tones). 0 and 0 is 00 01 40 40, still.
        /// </summary>
        public static void SwitchRumble(Span<byte> into, float low, float high)
        {
            int highLevel = SwitchAmplitude(high), lowLevel = SwitchAmplitude(low);

            // 320 Hz is 0x100 in the high band's 9 bits (its top bit in byte 1), 160 Hz 0x40 in the low band's 7.
            into[0] = 0x00;
            into[1] = (byte)(0x01 | highLevel << 1);
            into[2] = (byte)(0x40 | (lowLevel & 1) << 7);
            into[3] = (byte)(0x40 + (lowLevel >> 1));
        }

        /// <summary>
        /// A strength from 0 to 1 as the pads' amplitude step (0 to 100): steps are a quarter of a doubling apart up to
        /// about 0.11, a sixteenth up to 0.23, then a 32nd, as in the table worked out from the pads.
        /// </summary>
        public static int SwitchAmplitude(float strength)
        {
            if (strength <= 0f) return 0;

            float a = MathF.Min(strength, 1f);
            float level = a > 0.2275f ? MathF.Log2(a * 8.7f) * 32f : a > 0.115f ? MathF.Log2(a * 17f) * 16f : MathF.Log2(a) * 4f + 27.6f;
            return Math.Clamp((int)MathF.Round(level), 1, 100);
        }
    }

    internal enum RumbleKind
    {
        None,
        PlayStation4,
        PlayStation5,
        Switch
    }
}
