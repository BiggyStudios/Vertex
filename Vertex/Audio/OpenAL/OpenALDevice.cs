using System.Numerics;
using System.Runtime.CompilerServices;

using Silk.NET.OpenAL;

namespace Vertex.Audio.OpenAL
{
    /// <summary>
    /// Audio through OpenAL Soft. Keeps a fixed set of voices (OpenAL sources) and reuses whichever has finished,
    /// or the one that started longest ago if all are busy. Nothing outside this class talks to OpenAL.
    /// </summary>
    internal sealed unsafe class OpenALDevice : IDisposable
    {
        private const int _voiceCount = 32;

        private readonly ALContext _alc;
        private readonly AL _al;
        private readonly Device* _device;
        private readonly Context* _context;
        private readonly uint[] _voices = new uint[_voiceCount];

        // Counts each time a voice starts a new sound, so a handle to what it played before can tell it's gone.
        private readonly int[] _generations = new int[_voiceCount];
        private int _nextVoice;

        // OpenAL copies of clips. Weak keys, so dropping a clip doesn't keep it alive here.
        private readonly ConditionalWeakTable<AudioClip, ClipBuffer> _buffers = new();

        public OpenALDevice()
        {
            _alc = ALContext.GetApi(soft: true);
            _al = AL.GetApi(soft: true);

            // An empty name picks the system's default output.
            _device = _alc.OpenDevice("");
            if (_device == null) throw new InvalidOperationException("Couldn't open an audio device.");

            _context = _alc.CreateContext(_device, null);
            _alc.MakeContextCurrent(_context);

            // Gain = reference distance / distance, so loudness halves each time the distance doubles. OpenAL Soft also lets
            // each voice have a model of its own, for sounds that fade evenly to silence instead (Rolloff.Linear).
            _al.DistanceModel(DistanceModel.InverseDistanceClamped);
            _perVoiceModels = _al.IsExtensionPresent("AL_EXT_source_distance_model");
            if (_perVoiceModels) _al.Enable((Capability)_sourceDistanceModelCapability);

            for (int i = 0; i < _voices.Length; i++) _voices[i] = _al.GenSource();
        }

        /// <summary>Starts a clip on a free voice. Returns which voice, and which of the sounds it has played this is.</summary>
        public (int Voice, int Generation) Play(AudioClip clip, in SoundPlacement placement, float volume, float pitch, bool loop = false)
        {
            uint buffer = GetBuffer(clip);
            int index = TakeVoice();
            uint voice = _voices[index];
            int generation = ++_generations[index];

            _al.SourceStop(voice);
            _al.SetSourceProperty(voice, SourceInteger.Buffer, buffer);
            _al.SetSourceProperty(voice, SourceBoolean.Looping, loop);
            _al.SetSourceProperty(voice, SourceFloat.Gain, MathF.Max(volume, 0f));
            _al.SetSourceProperty(voice, SourceFloat.Pitch, Math.Clamp(pitch, 0.1f, 4f));
            Place(voice, placement);

            _al.SourcePlay(voice);
            return (index, generation);
        }

        // AL_EXT_source_distance_model: switched on, each voice can have a distance model (AL_DISTANCE_MODEL) of its own.
        private const int _sourceDistanceModelCapability = 0x200;
        private const int _sourceDistanceModel = 0xD000;
        private readonly bool _perVoiceModels;

        // How fast the listener moves. Doppler shifts are worked out here, per voice, from how fast each moves relative
        // to it (OpenAL's own listener stays still), so each sound can have its own amount.
        private Vector3 _listenerVelocity;

        /// <summary>Puts a voice where it's heard from: in the world with its fall-off, cone and Doppler, or everywhere alike, panned.</summary>
        private void Place(uint voice, in SoundPlacement placement)
        {
            if (placement.Position is Vector3 world)
            {
                SpatialSettings spatial = placement.Spatial.Clamped();
                _al.SetSourceProperty(voice, SourceBoolean.SourceRelative, false);
                world = ToOpenAL(world);
                _al.SetSourceProperty(voice, SourceVector3.Position, world.X, world.Y, world.Z);
                _al.SetSourceProperty(voice, SourceFloat.ReferenceDistance, spatial.FullVolumeDistance);
                _al.SetSourceProperty(voice, SourceFloat.MaxDistance, spatial.MaxDistance);
                _al.SetSourceProperty(voice, SourceFloat.RolloffFactor, spatial.Rolloff == Rolloff.None ? 0f : 1f);
                if (_perVoiceModels)
                {
                    DistanceModel model = spatial.Rolloff == Rolloff.Linear ? DistanceModel.LinearDistanceClamped : DistanceModel.InverseDistanceClamped;
                    _al.SetSourceProperty(voice, (SourceInteger)_sourceDistanceModel, (int)model);
                }

                // A cone all round is no cone: OpenAL takes a voice with no direction as sounding the same every way.
                Vector3 facing = spatial.ConeAngle >= 360f || placement.Forward == Vector3.Zero ? Vector3.Zero : ToOpenAL(Vector3.Normalize(placement.Forward));
                _al.SetSourceProperty(voice, SourceVector3.Direction, facing.X, facing.Y, facing.Z);
                _al.SetSourceProperty(voice, SourceFloat.ConeInnerAngle, spatial.ConeAngle);
                _al.SetSourceProperty(voice, SourceFloat.ConeOuterAngle, spatial.OuterConeAngle);
                _al.SetSourceProperty(voice, SourceFloat.ConeOuterGain, spatial.OuterConeVolume);

                Vector3 velocity = ToOpenAL((placement.Velocity - _listenerVelocity) * spatial.Doppler);
                _al.SetSourceProperty(voice, SourceVector3.Velocity, velocity.X, velocity.Y, velocity.Z);
            }
            else
            {
                // At the listener, with no fall-off: the same in both ears, or put to one side by its pan.
                float pan = Math.Clamp(placement.Pan, -1f, 1f);
                _al.SetSourceProperty(voice, SourceBoolean.SourceRelative, true);
                _al.SetSourceProperty(voice, SourceVector3.Position, pan, 0f, -MathF.Sqrt(1f - pan * pan));
                _al.SetSourceProperty(voice, SourceFloat.RolloffFactor, 0f);
                _al.SetSourceProperty(voice, SourceVector3.Direction, 0f, 0f, 0f);
                _al.SetSourceProperty(voice, SourceVector3.Velocity, 0f, 0f, 0f);
            }
        }

        /// <summary>Whether the sound a handle points at is still playing on its voice.</summary>
        public bool IsPlaying(int index, int generation)
        {
            if (index < 0 || index >= _voices.Length || _generations[index] != generation) return false;
            _al.GetSourceProperty(_voices[index], GetSourceInteger.SourceState, out int state);
            return state == (int)SourceState.Playing;
        }

        /// <summary>How far into its clip a playing sound is, in seconds; 0 once it has stopped.</summary>
        public float Offset(int index, int generation)
        {
            if (!IsPlaying(index, generation)) return 0f;
            _al.GetSourceProperty(_voices[index], SourceFloat.SecOffset, out float seconds);
            return seconds;
        }

        /// <summary>Jumps a playing sound to <paramref name="seconds"/> into its clip.</summary>
        public void Seek(int index, int generation, float seconds)
        {
            if (IsPlaying(index, generation)) _al.SetSourceProperty(_voices[index], SourceFloat.SecOffset, MathF.Max(seconds, 0f));
        }

        /// <summary>Changes a playing sound's volume and pitch, and where and how it's heard.</summary>
        public void Set(int index, int generation, in SoundPlacement placement, float volume, float pitch)
        {
            if (index < 0 || index >= _voices.Length || _generations[index] != generation) return;
            uint voice = _voices[index];
            _al.SetSourceProperty(voice, SourceFloat.Gain, MathF.Max(volume, 0f));
            _al.SetSourceProperty(voice, SourceFloat.Pitch, Math.Clamp(pitch, 0.1f, 4f));
            Place(voice, placement);
        }

        public void Stop(int index, int generation)
        {
            if (index >= 0 && index < _voices.Length && _generations[index] == generation) _al.SourceStop(_voices[index]);
        }

        /// <summary>Stops every voice.</summary>
        public void StopAll()
        {
            foreach (uint voice in _voices) _al.SourceStop(voice);
        }

        /// <summary>
        /// A point or direction in the world as OpenAL takes it. Its axes are the other way round from Vertex's (its -Z is
        /// ahead with +X to the right; Vertex's +Z is), so Z is turned round, or the left and right ears would swap.
        /// </summary>
        private static Vector3 ToOpenAL(Vector3 v) => new(v.X, v.Y, -v.Z);

        public void SetListener(Vector3 position, Vector3 forward, Vector3 up, Vector3 velocity)
        {
            _listenerVelocity = velocity;
            position = ToOpenAL(position);
            forward = ToOpenAL(forward);
            up = ToOpenAL(up);
            _al.SetListenerProperty(ListenerVector3.Position, position.X, position.Y, position.Z);

            float* orientation = stackalloc float[6] { forward.X, forward.Y, forward.Z, up.X, up.Y, up.Z };
            _al.SetListenerProperty(ListenerFloatArray.Orientation, orientation);
        }

        public void SetVolume(float volume) => _al.SetListenerProperty(ListenerFloat.Gain, Math.Clamp(volume, 0f, 1f));

        /// <summary>A voice that's finished playing, or else the one that started longest ago.</summary>
        private int TakeVoice()
        {
            for (int i = 0; i < _voices.Length; i++)
            {
                int index = (_nextVoice + i) % _voices.Length;
                uint voice = _voices[index];
                _al.GetSourceProperty(voice, GetSourceInteger.SourceState, out int state);
                if (state == (int)SourceState.Playing) continue;

                _nextVoice = (_nextVoice + i + 1) % _voices.Length;
                return index;
            }

            int oldest = _nextVoice;
            _nextVoice = (_nextVoice + 1) % _voices.Length;
            return oldest;
        }

        private uint GetBuffer(AudioClip clip)
        {
            if (_buffers.TryGetValue(clip, out ClipBuffer? existing)) return existing.Id;

            uint id = _al.GenBuffer();
            BufferFormat format = clip.Channels == 1 ? BufferFormat.Mono16 : BufferFormat.Stereo16;
            _al.BufferData(id, format, clip.Samples, clip.SampleRate);

            _buffers.Add(clip, new ClipBuffer(id));
            clip.Disposed += OnClipDisposed;
            return id;
        }

        private void OnClipDisposed(AudioClip clip)
        {
            if (!_buffers.TryGetValue(clip, out ClipBuffer? buffer)) return;

            DeleteBuffer(buffer.Id);
            _buffers.Remove(clip);
        }

        private void DeleteBuffer(uint id)
        {
            // OpenAL won't delete a buffer a voice is still using, so stop and detach those first.
            foreach (uint voice in _voices)
            {
                _al.GetSourceProperty(voice, GetSourceInteger.Buffer, out int attached);
                if ((uint)attached != id) continue;

                _al.SourceStop(voice);
                _al.SetSourceProperty(voice, SourceInteger.Buffer, 0u);
            }

            _al.DeleteBuffer(id);
        }

        public void Dispose()
        {
            foreach (uint voice in _voices)
            {
                _al.SourceStop(voice);
                _al.DeleteSource(voice);
            }

            foreach (KeyValuePair<AudioClip, ClipBuffer> entry in _buffers) _al.DeleteBuffer(entry.Value.Id);
            _buffers.Clear();

            _alc.MakeContextCurrent(null);
            _alc.DestroyContext(_context);
            _alc.CloseDevice(_device);
            _al.Dispose();
            _alc.Dispose();
        }

        private sealed record ClipBuffer(uint Id);
    }
}
