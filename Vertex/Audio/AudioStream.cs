using System.Numerics;

using Vertex.Audio.OpenAL;

namespace Vertex.Audio
{
    /// <summary>
    /// Sound that arrives bit by bit and plays as it comes: someone's voice over the network, or sound made by code.
    /// <see cref="Write"/> adds 16-bit samples to the end; it starts once <see cref="StartAfter"/> seconds are waiting, and
    /// if it runs dry it waits for that much again, so uneven arrivals don't stutter. Heard everywhere alike, or from
    /// <see cref="Position"/> in the world. It has a voice of its own (it never takes one from other sounds); dispose it
    /// when it's done with. Without an audio device it takes what's written and plays nothing.
    /// </summary>
    public sealed class AudioStream : IDisposable
    {
        private OpenALDevice.StreamVoice? _voice;
        private OpenALDevice? _device;

        /// <param name="sampleRate">Samples a second.</param>
        /// <param name="channels">1 (mono, which can be placed in the world) or 2 (stereo, samples left then right).</param>
        public AudioStream(int sampleRate, int channels = 1)
        {
            SampleRate = Math.Clamp(sampleRate, 1000, 192000);
            Channels = Math.Clamp(channels, 1, 2);
            Sound.Join(this);
        }

        public int SampleRate { get; }

        public int Channels { get; }

        /// <summary>Where it's heard from, as <see cref="Spatial"/> says; null (as it starts) for the same in both ears.</summary>
        public Vector3? Position { get; set; }

        /// <summary>How it fades with distance, when it has a <see cref="Position"/>.</summary>
        public SpatialSettings Spatial { get; set; } = new();

        /// <summary>How loud, 1 as written.</summary>
        public float Volume { get; set; } = 1f;

        /// <summary>The mixer group it plays through (see <see cref="AudioMixer"/>); null for the game's mixer's Master.</summary>
        public MixerGroup? Group { get; set; }

        /// <summary>Seconds that must be waiting before it starts, and starts again after running dry.</summary>
        public float StartAfter { get; set; } = 0.06f;

        /// <summary>
        /// The most seconds it holds waiting: what's written past that is dropped, so a stream that fell behind doesn't
        /// stay behind.
        /// </summary>
        public float MostWaiting { get; set; } = 0.5f;

        /// <summary>Seconds written and not yet played.</summary>
        public float Waiting => _voice != null && _device != null ? _device.Waiting(_voice) / (float)SampleRate : 0f;

        /// <summary>Whether it's playing now (false before it starts, and while it waits after running dry).</summary>
        public bool IsPlaying => _voice != null && _device != null && _device.IsPlaying(_voice);

        public bool IsDisposed { get; private set; }

        /// <summary>Adds samples (16-bit; left then right for stereo) to the end of what's to play.</summary>
        public void Write(ReadOnlySpan<short> samples)
        {
            if (IsDisposed || samples.Length < Channels || Voice() is not { } voice) return;

            float room = MostWaiting - Waiting;
            int fits = (int)MathF.Max(room * SampleRate, 0f) * Channels;
            if (fits < samples.Length) samples = samples[..(fits - fits % Channels)];
            if (samples.Length == 0) return;

            _device!.Queue(voice, samples, Channels, SampleRate);
            Update();
        }

        /// <summary>Drops whatever's waiting to play, so it starts afresh with what's written next.</summary>
        public void Clear()
        {
            if (_voice != null && _device != null) _device.Clear(_voice);
        }

        /// <summary>Puts its place and volume into effect and starts it when enough's waiting. Sound does this every frame.</summary>
        internal void Update()
        {
            if (IsDisposed || _voice == null || _device == null) return;

            SoundPlacement placement = (Position is { } at ? SoundPlacement.At(at, Spatial) : SoundPlacement.Everywhere) with { Group = Sound.Using(Group) };
            _device.Set(_voice, placement, Volume);

            if (!_device.IsPlaying(_voice) && Waiting >= StartAfter) _device.Play(_voice);
        }

        private OpenALDevice.StreamVoice? Voice()
        {
            if (_voice != null) return _voice;
            _device = Sound.Device;
            _voice = _device?.OpenStream();
            return _voice;
        }

        /// <summary>The audio device is closing: the voice goes with it.</summary>
        internal void Lose()
        {
            _voice = null;
            _device = null;
        }

        public void Dispose()
        {
            if (IsDisposed) return;
            IsDisposed = true;
            if (_voice != null) _device?.Close(_voice);
            _voice = null;
            _device = null;
            Sound.Leave(this);
        }
    }
}
