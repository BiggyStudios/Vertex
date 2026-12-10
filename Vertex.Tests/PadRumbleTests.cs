using Vertex.Platform;

namespace Vertex.Tests
{
    /// <summary>The reports that shake PlayStation and Switch pads, checked byte by byte (no pad needed).</summary>
    public class PadRumbleTests : EngineTest
    {
        [Theory]
        [InlineData("030000004c050000cc09000000000000", 0x054C, 0x09CC)] // DirectInput's id for a DualShock 4 on Windows
        [InlineData("030000004c050000e60c000000010000", 0x054C, 0x0CE6)] // IOKit's for a DualSense on a Mac
        [InlineData("050000007e0500000920000001800000", 0x057E, 0x2009)] // evdev's for a Switch Pro Controller over Bluetooth
        public void A_pads_maker_and_model_are_read_from_glfws_id(string guid, int vendor, int product)
        {
            Assert.True(RumbleReports.VendorAndProduct(guid, out ushort readVendor, out ushort readProduct));
            Assert.Equal(vendor, readVendor);
            Assert.Equal(product, readProduct);
            Assert.False(RumbleReports.VendorAndProduct("78696e70757401", out _, out _));
        }

        [Fact]
        public void Pads_are_known_by_maker_and_model()
        {
            Assert.Equal(RumbleKind.PlayStation4, RumbleReports.KindOf(0x054C, 0x09CC));
            Assert.Equal(RumbleKind.PlayStation5, RumbleReports.KindOf(0x054C, 0x0CE6));
            Assert.Equal(RumbleKind.Switch, RumbleReports.KindOf(0x057E, 0x2006));
            Assert.Equal(RumbleKind.None, RumbleReports.KindOf(0x057E, 0x2017));
            Assert.Equal(RumbleKind.None, RumbleReports.KindOf(0x045E, 0x02EA));
        }

        [Fact]
        public void PlayStation_pads_get_both_motors_and_leave_their_lights_alone()
        {
            byte[] four = new byte[32];
            RumbleReports.PlayStation4(four, 1f, 0.5f);
            Assert.Equal(new byte[] { 0x05, 0x01, 0, 0, 128, 255, 0, 0 }, four[..8]);
            Assert.All(four[6..], value => Assert.Equal(0, value));

            byte[] five = new byte[48];
            RumbleReports.PlayStation5(five, 0.5f, 1f);
            Assert.Equal(new byte[] { 0x02, 0x03, 0, 255, 128 }, five[..5]);
            Assert.All(five[5..], value => Assert.Equal(0, value));
        }

        [Fact]
        public void Switch_pads_get_their_own_rumble_encoding_on_both_sides()
        {
            // Still: the pads' resting tones at no strength.
            byte[] side = new byte[4];
            RumbleReports.SwitchRumble(side, 0f, 0f);
            Assert.Equal(new byte[] { 0x00, 0x01, 0x40, 0x40 }, side);

            // Amplitude steps as the pads' table has them.
            Assert.Equal(0, RumbleReports.SwitchAmplitude(0f));
            Assert.Equal(1, RumbleReports.SwitchAmplitude(0.010f));
            Assert.Equal(8, RumbleReports.SwitchAmplitude(0.033f));
            Assert.Equal(15, RumbleReports.SwitchAmplitude(0.112f));
            Assert.Equal(16, RumbleReports.SwitchAmplitude(0.117f));
            Assert.Equal(32, RumbleReports.SwitchAmplitude(0.230f));
            Assert.Equal(100, RumbleReports.SwitchAmplitude(1f));
            Assert.Equal(100, RumbleReports.SwitchAmplitude(3f));
            for (int i = 1; i <= 100; i++) Assert.True(RumbleReports.SwitchAmplitude(i / 100f) >= RumbleReports.SwitchAmplitude((i - 1) / 100f));

            // Flat out: the high band's step in byte 1 beside 320 Hz's top bit; the low band's odd bit tops byte 2.
            RumbleReports.SwitchRumble(side, 1f, 1f);
            Assert.Equal(new byte[] { 0x00, 0xC9, 0x40, 0x72 }, side);
            RumbleReports.SwitchRumble(side, 0.02f, 0f);
            Assert.Equal(new byte[] { 0x00, 0x01, 0xC0, 0x42 }, side);

            byte[] report = new byte[49];
            RumbleReports.Switch(report, 17, 1f, 0f);
            Assert.Equal(new byte[] { 0x10, 0x01, 0x00, 0x01, 0x40, 0x72, 0x00, 0x01, 0x40, 0x72 }, report[..10]);

            RumbleReports.SwitchEnable(report, 2);
            Assert.Equal(new byte[] { 0x01, 0x02, 0x00, 0x01, 0x40, 0x40, 0x00, 0x01, 0x40, 0x40, 0x48, 0x01 }, report[..12]);
        }

        [Fact]
        public void Pads_that_arent_playstation_or_switch_pads_get_no_hid_rumble()
        {
            if (!OperatingSystem.IsWindows()) return;

            // An Xbox pad's id (left to XInput), and a PlayStation pad's when none's plugged in, find nothing and don't throw.
            Assert.Null(HidRumble.Find("030000005e040000ea02000000000000", []));
            Assert.Null(HidRumble.Find("030000004c050000a00b000000000000", []));
        }
    }
}
