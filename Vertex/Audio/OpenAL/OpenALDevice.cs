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

        // ---------------------------------------------------------------- The mixer

        // Each voice's group, and its own volume and pitch before the group's; and which of the group's settings it has.
        private readonly VoiceMix[] _mixes = Enumerable.Range(0, _voiceCount).Select(_ => new VoiceMix()).ToArray();

        // Filters and effects, if the device has them. Without, groups still set volume and pitch.
        private readonly OpenALEffects? _effects;

        // Each group's own effects: reverb, echo, distortion. And the one reverb the reverb zones share.
        private readonly Dictionary<(MixerGroup Group, int Kind), OpenALEffects.Slot> _slots = new();
        private OpenALEffects.Slot? _zoneSlot;
        private float _zoneLevel;
        private int _zoneVersion;

        /// <summary>A voice's group (null: the game's mixer's Master) and its own volume and pitch, and what of the group's it took last.</summary>
        internal sealed class VoiceMix
        {
            public MixerGroup? Group;
            public float Volume = 1f, Pitch = 1f;
            public MixerGroup? AppliedGroup;
            public int AppliedVersion = -1, AppliedZones = -1;
        }

        /// <summary>
        /// Puts the reverb zones' reverb (as heard where the listener is) into effect, and each playing voice's group's
        /// settings where they've changed since it last took them. Called once a frame.
        /// </summary>
        public void Remix(ReverbShape zones, float level)
        {
            if (_effects != null)
            {
                _zoneSlot ??= _effects.NewReverb();
                _effects.SetReverb(_zoneSlot, zones);
            }

            if (MathF.Abs(level - _zoneLevel) > 0.001f || (level == 0f) != (_zoneLevel == 0f))
            {
                _zoneLevel = level;
                _zoneVersion++;
            }

            for (int i = 0; i < _voices.Length; i++)
            {
                _al.GetSourceProperty(_voices[i], GetSourceInteger.SourceState, out int state);
                if (state == (int)SourceState.Playing) Mix(_voices[i], _mixes[i], onlyIfChanged: true);
            }

            foreach (StreamVoice stream in _streams) Mix(stream.Source, stream.Mix, onlyIfChanged: true);
        }

        /// <summary>Gives a voice its group's volume, pitch, filtering and effects, on top of its own volume and pitch.</summary>
        private void Mix(uint voice, VoiceMix mix, bool onlyIfChanged = false)
        {
            MixerGroup group = mix.Group ?? Sound.Mixer.Master;
            GroupMix heard = group.Heard;
            if (onlyIfChanged && group == mix.AppliedGroup && group.Version == mix.AppliedVersion && (!heard.ReverbZones || mix.AppliedZones == _zoneVersion)) return;
            mix.AppliedGroup = group;
            mix.AppliedVersion = group.Version;
            mix.AppliedZones = _zoneVersion;

            _al.SetSourceProperty(voice, SourceFloat.Gain, MathF.Max(mix.Volume * heard.Volume, 0f));
            _al.SetSourceProperty(voice, SourceFloat.Pitch, Math.Clamp(mix.Pitch * heard.Pitch, 0.1f, 4f));
            if (_effects == null) return;

            // Distortion is put in the way of the sound, not beside it: the clean sound gives way to it.
            _effects.SetDirect(voice, 1f - 0.7f * heard.Distortion, heard.KeepLow, heard.KeepHigh);
            _effects.SetSend(voice, 0, heard.ReverbZones ? _zoneSlot : null, _zoneLevel, heard.KeepHigh);
            _effects.SetSend(voice, 1, heard.ReverbFrom is { } reverbs ? Reverb(reverbs, heard.Room) : null, heard.Reverb, heard.KeepHigh);
            _effects.SetSend(voice, 2, heard.EchoFrom is { } echoes ? Echo(echoes, heard.EchoDelay, heard.EchoFeedback) : null, heard.Echo, heard.KeepHigh);
            _effects.SetSend(voice, 3, heard.DistortionFrom is { } distorts ? Distortion(distorts, heard.Distortion) : null, heard.Distortion, 1f);
        }

        private OpenALEffects.Slot SlotOf(MixerGroup group, int kind, Func<OpenALEffects.Slot> make)
        {
            if (!_slots.TryGetValue((group, kind), out OpenALEffects.Slot? slot)) _slots[(group, kind)] = slot = make();
            return slot;
        }

        private OpenALEffects.Slot Reverb(MixerGroup group, ReverbRoom room)
        {
            OpenALEffects.Slot slot = SlotOf(group, 0, _effects!.NewReverb);
            _effects.SetReverb(slot, ReverbShape.Of(room));
            return slot;
        }

        private OpenALEffects.Slot Echo(MixerGroup group, float delay, float feedback)
        {
            OpenALEffects.Slot slot = SlotOf(group, 1, _effects!.NewEcho);
            _effects.SetEcho(slot, delay, feedback);
            return slot;
        }

        private OpenALEffects.Slot Distortion(MixerGroup group, float amount)
        {
            OpenALEffects.Slot slot = SlotOf(group, 2, _effects!.NewDistortion);
            _effects.SetDistortion(slot, amount);
            return slot;
        }

        public OpenALDevice()
        {
            _alc = ALContext.GetApi(soft: true);
            _al = AL.GetApi(soft: true);

            // An empty name picks the system's default output.
            _device = _alc.OpenDevice("");
            if (_device == null) throw new InvalidOperationException("Couldn't open an audio device.");

            // Room for four effects on each voice (reverb zones, a group's reverb, echo, distortion).
            int* attributes = stackalloc int[] { OpenALEffects.MaxSendsAttribute, 4, 0 };
            _context = _alc.CreateContext(_device, attributes);
            if (_context == null) _context = _alc.CreateContext(_device, null);
            _alc.MakeContextCurrent(_context);

            int sends = 0;
            _alc.GetContextProperty(_device, (GetContextInteger)OpenALEffects.MaxSendsAttribute, 1, &sends);
            _effects = OpenALEffects.Open(_alc, _al, _device, sends);

            // Gain = reference distance / distance, so loudness halves each time the distance doubles. OpenAL Soft also lets
            // each voice have a model of its own, for sounds that fade evenly to silence instead (Rolloff.Linear).
            _al.DistanceModel(DistanceModel.InverseDistanceClamped);
            _perVoiceModels = _al.IsExtensionPresent("AL_EXT_source_distance_model");
            if (_perVoiceModels) _al.Enable((Capability)_sourceDistanceModelCapability);

            for (int i = 0; i < _voices.Length; i++) _voices[i] = _al.GenSource();
        }

        // ---------------------------------------------------------------- Which output

        // ALC_ENUMERATE_ALL_EXT's full device names (ALC_DEVICE_SPECIFIER's, without it), and ALC_SOFT_reopen_device's call,
        // which moves an open device to another output with every voice, buffer and effect kept. Silk.NET's binding has
        // neither, so they're looked up by name.
        private const int _allDevicesSpecifier = 0x1013, _deviceSpecifier = 0x1005;
        private delegate* unmanaged[Cdecl]<void*, int, byte*> _getString;
        private delegate* unmanaged[Cdecl]<void*, byte*, int*, byte> _reopen;
        private bool _looked;

        private void LookUp()
        {
            if (_looked) return;
            _looked = true;
            _getString = (delegate* unmanaged[Cdecl]<void*, int, byte*>)_alc.Context.GetProcAddress("alcGetString");
            if (_alc.IsExtensionPresent(_device, "ALC_SOFT_reopen_device"))
            {
                _reopen = (delegate* unmanaged[Cdecl]<void*, byte*, int*, byte>)_alc.Context.GetProcAddress("alcReopenDeviceSOFT");
            }
        }

        private int NamesSpecifier => _alc.IsExtensionPresent(null, "ALC_ENUMERATE_ALL_EXT") ? _allDevicesSpecifier : _deviceSpecifier;

        /// <summary>The outputs there are (speakers, headphones), by name, asked afresh each time.</summary>
        public List<string> OutputNames()
        {
            LookUp();
            var names = new List<string>();
            if (_getString == null) return names;

            // A list of names, each ending in a zero, with one more zero after the last.
            byte* text = _getString(null, NamesSpecifier);
            while (text != null && *text != 0)
            {
                string name = System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)text) ?? "";
                names.Add(name);
                text += System.Text.Encoding.UTF8.GetByteCount(name) + 1;
            }

            return names;
        }

        /// <summary>The name of the output sound plays through now.</summary>
        public string OutputName
        {
            get
            {
                LookUp();
                byte* text = _getString != null ? _getString(_device, NamesSpecifier) : null;
                return text == null ? "" : System.Runtime.InteropServices.Marshal.PtrToStringUTF8((IntPtr)text) ?? "";
            }
        }

        /// <summary>Whether sound can be moved to another output while it plays (OpenAL Soft's ALC_SOFT_reopen_device).</summary>
        public bool CanChangeOutput
        {
            get
            {
                LookUp();
                return _reopen != null;
            }
        }

        /// <summary>Moves all sound to the output called <paramref name="name"/> ("" for the system's own), still playing. False if it couldn't.</summary>
        public bool ChangeOutput(string name)
        {
            LookUp();
            if (_reopen == null) return false;
            int* attributes = stackalloc int[] { OpenALEffects.MaxSendsAttribute, 4, 0 };
            if (name.Length == 0) return _reopen(_device, null, attributes) != 0;
            byte* text = (byte*)System.Runtime.InteropServices.Marshal.StringToCoTaskMemUTF8(name);
            try
            {
                return _reopen(_device, text, attributes) != 0;
            }
            finally
            {
                System.Runtime.InteropServices.Marshal.FreeCoTaskMem((IntPtr)text);
            }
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
            _mixes[index] = new VoiceMix { Group = placement.Group, Volume = volume, Pitch = pitch };
            Mix(voice, _mixes[index]);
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
            VoiceMix mix = _mixes[index];
            mix.Group = placement.Group;
            mix.Volume = volume;
            mix.Pitch = pitch;
            Mix(voice, mix);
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

        // ---------------------------------------------------------------- Streams

        // Voices of their own for streamed sound (see AudioStream), outside the shared ones, so a burst of sounds never takes one.
        private readonly List<StreamVoice> _streams = new();

        /// <summary>A voice of its own for sound that arrives bit by bit, queued as it comes.</summary>
        public StreamVoice OpenStream()
        {
            var stream = new StreamVoice(_al.GenSource());
            _streams.Add(stream);
            return stream;
        }

        /// <summary>Adds <paramref name="samples"/> (16-bit, <paramref name="channels"/> interleaved) to the end of what a stream has to play.</summary>
        public void Queue(StreamVoice stream, ReadOnlySpan<short> samples, int channels, int sampleRate)
        {
            Unqueue(stream);
            uint buffer = stream.Free.Count > 0 ? stream.Free.Pop() : _al.GenBuffer();
            fixed (short* data = samples)
            {
                _al.BufferData(buffer, channels == 2 ? BufferFormat.Stereo16 : BufferFormat.Mono16, data, samples.Length * sizeof(short), sampleRate);
            }

            _al.SourceQueueBuffers(stream.Source, 1, &buffer);
            stream.Queued.Enqueue((buffer, samples.Length / Math.Max(channels, 1)));
        }

        /// <summary>Takes the pieces a stream has finished playing off its queue, to be used again.</summary>
        public void Unqueue(StreamVoice stream)
        {
            _al.GetSourceProperty(stream.Source, GetSourceInteger.BuffersProcessed, out int done);
            for (int i = 0; i < done && stream.Queued.Count > 0; i++)
            {
                uint buffer = 0;
                _al.SourceUnqueueBuffers(stream.Source, 1, &buffer);
                stream.Queued.Dequeue();
                stream.Free.Push(buffer);
            }

            // A stopped voice counts everything on its queue as played, even what's queued after it stopped: rewound, it
            // goes back to waiting to start, and what comes next waits to be played.
            _al.GetSourceProperty(stream.Source, GetSourceInteger.SourceState, out int state);
            if (state == (int)SourceState.Stopped) _al.SourceRewind(stream.Source);
        }

        /// <summary>How many samples (per channel) a stream has still to play.</summary>
        public int Waiting(StreamVoice stream)
        {
            Unqueue(stream);
            int total = 0;
            foreach ((uint _, int samples) in stream.Queued) total += samples;
            _al.GetSourceProperty(stream.Source, GetSourceInteger.SampleOffset, out int played);
            return Math.Max(total - played, 0);
        }

        public bool IsPlaying(StreamVoice stream)
        {
            _al.GetSourceProperty(stream.Source, GetSourceInteger.SourceState, out int state);
            return state == (int)SourceState.Playing;
        }

        /// <summary>Starts a stream playing what it has queued (again, after it ran out).</summary>
        public void Play(StreamVoice stream)
        {
            if (stream.Queued.Count > 0) _al.SourcePlay(stream.Source);
        }

        /// <summary>Stops a stream and lets go of everything it had queued.</summary>
        public void Clear(StreamVoice stream)
        {
            _al.SourceStop(stream.Source);
            Unqueue(stream);
        }

        /// <summary>Changes a stream's volume, and where and how it's heard.</summary>
        public void Set(StreamVoice stream, in SoundPlacement placement, float volume)
        {
            stream.Mix.Group = placement.Group;
            stream.Mix.Volume = volume;
            Mix(stream.Source, stream.Mix);
            Place(stream.Source, placement);
        }

        public void Close(StreamVoice stream)
        {
            if (!_streams.Remove(stream)) return;
            DeleteStream(stream);
        }

        private void DeleteStream(StreamVoice stream)
        {
            _al.SourceStop(stream.Source);
            Unqueue(stream);
            _al.SetSourceProperty(stream.Source, SourceInteger.Buffer, 0u);
            foreach (uint buffer in stream.Free) _al.DeleteBuffer(buffer);
            foreach ((uint buffer, int _) in stream.Queued) _al.DeleteBuffer(buffer);
            _al.DeleteSource(stream.Source);
        }

        /// <summary>A stream's OpenAL source, the pieces queued on it (and how many samples each), and pieces free to use again.</summary>
        internal sealed class StreamVoice(uint source)
        {
            public uint Source { get; } = source;
            public Queue<(uint Buffer, int Samples)> Queued { get; } = new();
            public Stack<uint> Free { get; } = new();
            public VoiceMix Mix { get; } = new();
        }


        public void Dispose()
        {
            foreach (StreamVoice stream in _streams) DeleteStream(stream);
            _streams.Clear();

            foreach (uint voice in _voices)
            {
                _al.SourceStop(voice);
                _al.DeleteSource(voice);
            }

            foreach (KeyValuePair<AudioClip, ClipBuffer> entry in _buffers) _al.DeleteBuffer(entry.Value.Id);
            _buffers.Clear();
            _effects?.Dispose();

            _alc.MakeContextCurrent(null);
            _alc.DestroyContext(_context);
            _alc.CloseDevice(_device);
            _al.Dispose();
            _alc.Dispose();
        }

        private sealed record ClipBuffer(uint Id);
    }
}
