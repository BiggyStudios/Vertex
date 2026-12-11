using Silk.NET.OpenAL;

namespace Vertex.Audio.OpenAL
{
    /// <summary>
    /// OpenAL Soft's effects (EFX): filters that take off high or low sound, and effect slots (reverb, echo, distortion)
    /// that voices send part of their sound to. Silk.NET's binding leaves them out, so they're looked up by name. Each
    /// mixer group's effect gets a slot of its own; reverb zones share one.
    /// </summary>
    internal sealed unsafe class OpenALEffects : IDisposable
    {
        // From efx.h.
        public const int MaxSendsAttribute = 0x20003;
        private const int _directFilter = 0x20005;
        private const int _auxiliarySendFilter = 0x20006;

        private const int _effectType = 0x8001;
        private const int _effectReverb = 0x0001;
        private const int _effectDistortion = 0x0003;
        private const int _effectEcho = 0x0004;

        private const int _slotEffect = 0x0001;
        private const int _slotGain = 0x0002;

        private const int _filterType = 0x8001;
        private const int _filterBandpass = 0x0003;
        private const int _filterLowpass = 0x0001;
        private const int _bandpassGain = 0x0001, _bandpassGainLF = 0x0002, _bandpassGainHF = 0x0003;
        private const int _lowpassGain = 0x0001, _lowpassGainHF = 0x0002;

        private readonly delegate* unmanaged[Cdecl]<int, uint*, void> _genEffects, _deleteEffects, _genSlots, _deleteSlots, _genFilters, _deleteFilters;
        private readonly delegate* unmanaged[Cdecl]<uint, int, int, void> _effecti, _sloti, _filteri;
        private readonly delegate* unmanaged[Cdecl]<uint, int, float, void> _effectf, _slotf, _filterf;
        private readonly delegate* unmanaged[Cdecl]<uint, int, int, int, int, void> _source3i;
        private readonly delegate* unmanaged[Cdecl]<uint, int, int, void> _sourcei;

        private readonly uint _filter;
        private readonly List<uint> _effects = new(), _slots = new();

        /// <summary>How many effects each voice can send to (asked for 4; the device may give fewer).</summary>
        public int Sends { get; }

        private OpenALEffects(AL al, int sends)
        {
            Sends = sends;
            _genEffects = (delegate* unmanaged[Cdecl]<int, uint*, void>)Find(al, "alGenEffects");
            _deleteEffects = (delegate* unmanaged[Cdecl]<int, uint*, void>)Find(al, "alDeleteEffects");
            _genSlots = (delegate* unmanaged[Cdecl]<int, uint*, void>)Find(al, "alGenAuxiliaryEffectSlots");
            _deleteSlots = (delegate* unmanaged[Cdecl]<int, uint*, void>)Find(al, "alDeleteAuxiliaryEffectSlots");
            _genFilters = (delegate* unmanaged[Cdecl]<int, uint*, void>)Find(al, "alGenFilters");
            _deleteFilters = (delegate* unmanaged[Cdecl]<int, uint*, void>)Find(al, "alDeleteFilters");
            _effecti = (delegate* unmanaged[Cdecl]<uint, int, int, void>)Find(al, "alEffecti");
            _effectf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)Find(al, "alEffectf");
            _sloti = (delegate* unmanaged[Cdecl]<uint, int, int, void>)Find(al, "alAuxiliaryEffectSloti");
            _slotf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)Find(al, "alAuxiliaryEffectSlotf");
            _filteri = (delegate* unmanaged[Cdecl]<uint, int, int, void>)Find(al, "alFilteri");
            _filterf = (delegate* unmanaged[Cdecl]<uint, int, float, void>)Find(al, "alFilterf");
            _source3i = (delegate* unmanaged[Cdecl]<uint, int, int, int, int, void>)Find(al, "alSource3i");
            _sourcei = (delegate* unmanaged[Cdecl]<uint, int, int, void>)Find(al, "alSourcei");

            uint filter;
            _genFilters(1, &filter);
            _filter = filter;
        }

        private static void* Find(AL al, string name)
        {
            void* function = (void*)al.GetProcAddress(name);
            if (function == null) throw new InvalidOperationException($"OpenAL has no {name}.");
            return function;
        }

        /// <summary>The effects, if the device has them (OpenAL Soft always does), with <paramref name="sends"/> per voice; else null.</summary>
        public static OpenALEffects? Open(ALContext alc, AL al, Device* device, int sends)
        {
            try
            {
                if (!alc.IsExtensionPresent(device, "ALC_EXT_EFX") || sends <= 0) return null;
                return new OpenALEffects(al, Math.Min(sends, 4));
            }
            catch (Exception exception)
            {
                Log.Warning($"No audio effects: {exception.Message}");
                return null;
            }
        }

        // ---------------------------------------------------------------- Slots

        /// <summary>A slot with an effect of its own, which voices send to.</summary>
        public sealed class Slot(uint id, uint effect)
        {
            public uint Id { get; } = id;
            public uint Effect { get; } = effect;
            public object? Shape;
        }

        private Slot NewSlot(int kind)
        {
            uint effect, slot;
            _genEffects(1, &effect);
            _effecti(effect, _effectType, kind);
            _genSlots(1, &slot);
            _slotf(slot, _slotGain, 1f);
            _effects.Add(effect);
            _slots.Add(slot);
            return new Slot(slot, effect);
        }

        public Slot NewReverb() => NewSlot(_effectReverb);
        public Slot NewEcho() => NewSlot(_effectEcho);
        public Slot NewDistortion() => NewSlot(_effectDistortion);

        /// <summary>Sets a reverb slot to sound like <paramref name="shape"/> (only if it's changed).</summary>
        public void SetReverb(Slot slot, ReverbShape shape)
        {
            if (slot.Shape is ReverbShape was && was == shape) return;
            slot.Shape = shape;
            uint e = slot.Effect;
            _effectf(e, 0x0001, Math.Clamp(shape.Density, 0f, 1f));
            _effectf(e, 0x0002, Math.Clamp(shape.Diffusion, 0f, 1f));
            _effectf(e, 0x0003, Math.Clamp(shape.Gain, 0f, 1f));
            _effectf(e, 0x0004, Math.Clamp(shape.GainHF, 0f, 1f));
            _effectf(e, 0x0005, Math.Clamp(shape.DecayTime, 0.1f, 20f));
            _effectf(e, 0x0006, Math.Clamp(shape.DecayHFRatio, 0.1f, 2f));
            _effectf(e, 0x0007, Math.Clamp(shape.ReflectionsGain, 0f, 3.16f));
            _effectf(e, 0x0008, Math.Clamp(shape.ReflectionsDelay, 0f, 0.3f));
            _effectf(e, 0x0009, Math.Clamp(shape.LateGain, 0f, 10f));
            _effectf(e, 0x000A, Math.Clamp(shape.LateDelay, 0f, 0.1f));
            _effectf(e, 0x000B, Math.Clamp(shape.AirAbsorptionHF, 0.892f, 1f));
            _effecti(e, 0x000D, shape.LimitHigh >= 0.5f ? 1 : 0);
            // A slot takes its effect's settings when the effect is put in it.
            _sloti(slot.Id, _slotEffect, (int)e);
        }

        /// <summary>Sets an echo slot's delay and how much each echo echoes again.</summary>
        public void SetEcho(Slot slot, float delay, float feedback)
        {
            var shape = (delay, feedback);
            if (slot.Shape is ValueTuple<float, float> was && was == shape) return;
            slot.Shape = shape;
            _effectf(slot.Effect, 0x0001, Math.Clamp(delay, 0f, 0.207f));
            _effectf(slot.Effect, 0x0002, Math.Clamp(delay, 0f, 0.404f));
            _effectf(slot.Effect, 0x0003, 0.5f);
            _effectf(slot.Effect, 0x0004, Math.Clamp(feedback, 0f, 1f));
            _effectf(slot.Effect, 0x0005, -1f);
            _sloti(slot.Id, _slotEffect, (int)slot.Effect);
        }

        /// <summary>Sets a distortion slot's harshness, 0 to 1.</summary>
        public void SetDistortion(Slot slot, float amount)
        {
            if (slot.Shape is float was && was == amount) return;
            slot.Shape = amount;
            _effectf(slot.Effect, 0x0001, Math.Clamp(0.2f + 0.8f * amount, 0f, 1f));
            _effectf(slot.Effect, 0x0002, 0.3f);
            _effectf(slot.Effect, 0x0003, 8000f);
            _effectf(slot.Effect, 0x0004, 3600f);
            _effectf(slot.Effect, 0x0005, 3600f);
            _sloti(slot.Id, _slotEffect, (int)slot.Effect);
        }

        // ---------------------------------------------------------------- Voices

        /// <summary>
        /// Sets what a voice's own (dry) sound keeps: all of it at <paramref name="gain"/>, and the share of its low and high
        /// sound. A voice keeping everything gets no filter at all.
        /// </summary>
        public void SetDirect(uint voice, float gain, float keepLow, float keepHigh)
        {
            if (gain >= 0.999f && keepLow >= 0.999f && keepHigh >= 0.999f)
            {
                _sourcei(voice, _directFilter, 0);
                return;
            }

            // OpenAL copies a filter's settings into the voice as it's given, so one filter serves every voice.
            _filteri(_filter, _filterType, _filterBandpass);
            _filterf(_filter, _bandpassGain, Math.Clamp(gain, 0f, 1f));
            _filterf(_filter, _bandpassGainLF, Math.Clamp(keepLow, 0f, 1f));
            _filterf(_filter, _bandpassGainHF, Math.Clamp(keepHigh, 0f, 1f));
            _sourcei(voice, _directFilter, (int)_filter);
        }

        /// <summary>Sends <paramref name="level"/> of a voice to <paramref name="slot"/> on send <paramref name="send"/>; no slot or 0 sends nothing.</summary>
        public void SetSend(uint voice, int send, Slot? slot, float level, float keepHigh)
        {
            if (send >= Sends) return;
            if (slot == null || level <= 0f)
            {
                _source3i(voice, _auxiliarySendFilter, 0, send, 0);
                return;
            }

            _filteri(_filter, _filterType, _filterLowpass);
            _filterf(_filter, _lowpassGain, Math.Clamp(level, 0f, 1f));
            _filterf(_filter, _lowpassGainHF, Math.Clamp(keepHigh, 0f, 1f));
            _source3i(voice, _auxiliarySendFilter, (int)slot.Id, send, (int)_filter);
        }

        public void Dispose()
        {
            uint filter = _filter;
            _deleteFilters(1, &filter);
            foreach (uint slot in _slots)
            {
                uint id = slot;
                _deleteSlots(1, &id);
            }

            foreach (uint effect in _effects)
            {
                uint id = effect;
                _deleteEffects(1, &id);
            }

            _slots.Clear();
            _effects.Clear();
        }
    }
}
