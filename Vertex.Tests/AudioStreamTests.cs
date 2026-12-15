using Vertex.Audio;

namespace Vertex.Tests
{
    /// <summary>Streamed sound and the microphone where there's no audio device, as on a server or in these tests.</summary>
    public class AudioStreamTests : EngineTest
    {
        [Fact]
        public void A_stream_takes_what_is_written_without_an_audio_device_and_plays_nothing()
        {
            var stream = new AudioStream(48000) { Position = new System.Numerics.Vector3(1f, 2f, 3f), Volume = 0.5f };
            stream.Write(new short[960]);
            Sound.Update();

            Assert.Equal(0f, stream.Waiting);
            Assert.False(stream.IsPlaying);

            stream.Dispose();
            stream.Write(new short[960]);
            Assert.True(stream.IsDisposed);
        }

        [Fact]
        public void Nothing_is_read_from_a_microphone_that_is_not_recording()
        {
            Microphone.Stop();
            Assert.False(Microphone.IsRecording);
            Assert.Equal("", Microphone.Device);
            Assert.Equal(0, Microphone.Read(new short[480]));
            Assert.Equal(0, Microphone.Available);
        }

        [Fact]
        public void Without_an_audio_device_there_are_no_outputs_to_choose_and_none_can_be_chosen()
        {
            Assert.False(Sound.IsAvailable);
            Assert.Empty(Sound.OutputDevices);
            Assert.Equal("", Sound.OutputDevice);
            Assert.False(Sound.UseOutputDevice("Speakers"));
            Assert.False(Sound.UseOutputDevice(null));
        }
    }
}
