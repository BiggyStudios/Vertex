using System.Numerics;

using Vertex.Audio;
using Vertex.Serialization;

namespace Vertex.Tests
{
    /// <summary>The audio mixer: groups feeding into groups, their effects, snapshots, faders and reverb zones.</summary>
    public class AudioMixerTests : EngineTest
    {
        /// <summary>A stand-in audio device that keeps where each sound was asked to play.</summary>
        private sealed class Voices : IVoices
        {
            public readonly List<SoundPlacement> Started = new();

            public PlayingSound Start(AudioClip clip, in SoundPlacement placement, float volume, float pitch, bool loop)
            {
                Started.Add(placement);
                return default;
            }

            public bool IsPlaying(int voice, int generation) => false;
            public float Offset(int voice, int generation) => 0f;
            public void Seek(int voice, int generation, float seconds) { }
            public void Set(int voice, int generation, in SoundPlacement placement, float volume, float pitch) { }
            public void Stop(int voice, int generation) { }
            public void StopAll() { }
        }

        private readonly IVoices _before = Sound.Voices;

        public override void Dispose()
        {
            Sound.Voices = _before;
            base.Dispose();
        }

        private static AudioMixer Mixer()
        {
            var mixer = new AudioMixer();
            mixer.Add("Effects");
            mixer.Add("Weapons", "Effects");
            mixer.Add("Music");
            mixer.Step(0f);
            return mixer;
        }

        [Fact]
        public void A_groups_volume_and_pitch_carry_down_to_the_groups_under_it_and_mute_and_solo_silence_them()
        {
            AudioMixer mixer = Mixer();
            mixer.Master.Volume = 0.8f;
            mixer["Effects"].Volume = 0.5f;
            mixer["Weapons"].Volume = 0.5f;
            mixer["Effects"].Pitch = 0.5f;
            mixer.Step(0f);

            Assert.Equal(0.2f, mixer["Weapons"].HeardVolume, 4);
            Assert.Equal(0.5f, mixer["Weapons"].Heard.Pitch, 4);
            Assert.Equal(0.8f, mixer["Music"].HeardVolume, 4);

            mixer["Effects"].Mute = true;
            mixer.Step(0f);
            Assert.Equal(0f, mixer["Weapons"].HeardVolume);
            Assert.Equal(0.8f, mixer["Music"].HeardVolume, 4);

            mixer["Effects"].Mute = false;
            mixer["Music"].Solo = true;
            mixer.Step(0f);
            Assert.Equal(0f, mixer["Weapons"].HeardVolume);
            Assert.Equal(0.8f, mixer["Music"].HeardVolume, 4);
        }

        [Fact]
        public void Muffling_adds_up_down_the_chain_and_each_effect_comes_from_the_nearest_group_with_it()
        {
            AudioMixer mixer = Mixer();
            mixer["Effects"].Muffle = 0.5f;
            mixer["Weapons"].Muffle = 0.5f;
            mixer["Effects"].Reverb = 0.3f;
            mixer["Effects"].Room = ReverbRoom.Cave;
            mixer["Weapons"].Reverb = 0.6f;
            mixer["Weapons"].Room = ReverbRoom.Arena;
            mixer["Effects"].Echo = 0.4f;
            mixer["Music"].ReverbZones = false;
            mixer.Step(0f);

            GroupMix weapons = mixer["Weapons"].Heard;
            Assert.Equal(0.25f, weapons.KeepHigh, 4);
            Assert.Equal(0.6f, weapons.Reverb, 4);
            Assert.Equal(ReverbRoom.Arena, weapons.Room);
            Assert.Same(mixer["Weapons"], weapons.ReverbFrom);
            Assert.Equal(0.4f, weapons.Echo, 4);
            Assert.Same(mixer["Effects"], weapons.EchoFrom);
            Assert.True(weapons.ReverbZones);
            Assert.False(mixer["Music"].Heard.ReverbZones);
        }

        [Fact]
        public void A_snapshot_moves_the_groups_it_lists_over_its_time_and_sends_the_rest_back_to_their_own()
        {
            AudioMixer mixer = Mixer();
            mixer["Music"].Volume = 1f;
            var paused = new MixerSnapshot { Name = "Paused" };
            paused.Groups.Add(new MixerSnapshotGroup { Group = "Effects", Volume = 0.2f, Muffle = 0.8f });
            paused.Groups.Add(new MixerSnapshotGroup { Group = "Music", Volume = 0.5f });
            mixer.Snapshots.Add(paused);
            var calm = new MixerSnapshot { Name = "Calm" };
            calm.Groups.Add(new MixerSnapshotGroup { Group = "Music", Volume = 0.3f });
            mixer.Snapshots.Add(calm);

            mixer.TransitionTo("paused", 1f);
            mixer.Step(0.5f);
            Assert.Equal(0.6f, mixer["Effects"].HeardVolume, 3);
            Assert.Equal(0.4f, 1f - mixer["Effects"].Heard.KeepHigh, 3);

            mixer.Step(0.6f);
            Assert.Equal(0.2f, mixer["Effects"].HeardVolume, 4);
            Assert.Equal(0.5f, mixer["Music"].HeardVolume, 4);
            Assert.Same(paused, mixer.Current);

            // The calm snapshot doesn't list Effects: it goes back to its own settings.
            mixer.TransitionTo("Calm", 0f);
            mixer.Step(0f);
            Assert.Equal(1f, mixer["Effects"].HeardVolume, 4);
            Assert.Equal(1f, mixer["Effects"].Heard.KeepHigh, 4);
            Assert.Equal(0.3f, mixer["Music"].HeardVolume, 4);

            // And none at all: everything back to its own.
            mixer.TransitionTo((string?)null, 0f);
            mixer.Step(0f);
            Assert.Equal(1f, mixer["Music"].HeardVolume, 4);
            Assert.Null(mixer.Current);
        }

        [Fact]
        public void Snapshots_blend_by_weight_and_capture_saves_the_mix_as_it_is()
        {
            AudioMixer mixer = Mixer();
            var quiet = new MixerSnapshot { Name = "Quiet", Groups = { new MixerSnapshotGroup { Group = "Music", Volume = 0f } } };
            var loud = new MixerSnapshot { Name = "Loud", Groups = { new MixerSnapshotGroup { Group = "Music", Volume = 1f } } };

            mixer.Blend((quiet, 1f), (loud, 3f));
            mixer.Step(0f);
            Assert.Equal(0.75f, mixer["Music"].HeardVolume, 4);

            MixerSnapshot captured = mixer.Capture("Now");
            Assert.Equal(0.75f, captured.Groups.Single(g => g.Group == "Music").Volume, 4);
            Assert.Equal(4, captured.Groups.Count);
            Assert.Same(captured, mixer.Snapshot("now"));
        }

        [Fact]
        public void A_fader_is_on_top_of_snapshots_and_isnt_saved_with_the_mixer()
        {
            AudioMixer mixer = Mixer();
            mixer["Music"].Volume = 0.5f;
            mixer["Music"].Fader = 0.5f;
            mixer.Snapshots.Add(new MixerSnapshot { Name = "Up", Groups = { new MixerSnapshotGroup { Group = "Music", Volume = 1f, Reverb = 0.2f } } });
            mixer.TransitionTo("Up", 0f);
            mixer.Step(0f);
            Assert.Equal(0.5f, mixer["Music"].HeardVolume, 4);

            string json = SceneFile.SaveData(mixer);
            Assert.DoesNotContain("Fader", json);
            Assert.DoesNotContain("Current", json);
            var loaded = (AudioMixer)SceneFile.LoadData(json);
            Assert.Equal(["Master", "Effects", "Weapons", "Music"], loaded.Groups.Select(g => g.Name));
            Assert.Equal("Effects", loaded["Weapons"].Parent);
            Assert.Equal(0.5f, loaded["Music"].Volume);
            Assert.Equal(1f, loaded["Music"].Fader);
            Assert.Equal(0.2f, loaded.Snapshot("Up")!.Groups[0].Reverb);
        }

        [Fact]
        public void A_loop_of_parents_doesnt_hang()
        {
            var mixer = new AudioMixer();
            mixer.Add("A", "B").Volume = 0.5f;
            mixer.Add("B", "A");
            mixer.Step(0f);
            Assert.True(mixer["A"].HeardVolume <= 0.5f);
        }

        [Fact]
        public void Reverb_zones_are_full_inside_their_radius_fade_beyond_and_blend_where_they_meet()
        {
            var cave = new GameObject("Cave").AddComponent<ReverbZone>();
            cave.Room = ReverbRoom.Cave;
            cave.Radius = 10f;
            cave.FadeDistance = 10f;
            var hall = new GameObject("Hall").AddComponent<ReverbZone>();
            hall.Room = ReverbRoom.Hall;
            hall.Transform.Position = new Vector3(40f, 0f, 0f);
            Scene.Active.ApplyChanges();

            Assert.Equal(1f, cave.StrengthAt(new Vector3(5f, 0f, 0f)));
            Assert.Equal(0.5f, cave.StrengthAt(new Vector3(15f, 0f, 0f)), 3);
            Assert.Equal(0f, cave.StrengthAt(new Vector3(25f, 0f, 0f)));

            (ReverbShape inCave, float level) = ReverbZone.Around(Scene.Active, Vector3.Zero);
            Assert.Equal(1f, level);
            Assert.Equal(ReverbShape.Of(ReverbRoom.Cave).DecayTime, inCave.DecayTime, 4);

            Assert.Equal(0f, ReverbZone.Around(Scene.Active, new Vector3(25f, 0f, 0f)).Level);

            hall.Radius = 31f;
            (ReverbShape between, _) = ReverbZone.Around(Scene.Active, new Vector3(9f, 0f, 0f));
            float cavesDecay = ReverbShape.Of(ReverbRoom.Cave).DecayTime, hallsDecay = ReverbShape.Of(ReverbRoom.Hall).DecayTime;
            Assert.Equal((cavesDecay + hallsDecay) / 2f, between.DecayTime, 3);
        }

        [Fact]
        public void Sounds_go_through_the_group_they_are_given_and_an_audio_source_finds_its_group_by_name()
        {
            var voices = new Voices();
            Sound.Voices = voices;
            Sound.Mixer = Mixer();
            AudioClip clip = AudioClip.FromSamples(new float[800], 8000);

            Sound.Play(clip, group: Sound.Mixer["Music"]);
            Sound.PlayAt(clip, Vector3.One, group: Sound.Mixer["Weapons"]);
            Sound.Play(clip);
            Assert.Equal(["Music", "Weapons", null], voices.Started.Select(p => p.Group?.Name));

            var source = new GameObject("Radio").AddComponent<AudioSource>();
            source.Sound = clip;
            source.PlayOnStart = false;
            source.Group = "effects";
            Scene.Active.ApplyChanges();
            Assert.Same(Sound.Mixer["Effects"], source.OutputGroup);
            Assert.Same(Sound.Mixer["Effects"], source.Play()!.Group);
            Assert.Equal(["", "Master", "Effects", "Weapons", "Music"], source.GroupNames());

            source.Group = "Nowhere";
            Assert.Same(Sound.Mixer.Master, source.OutputGroup);
        }

        [Fact]
        public void Play_mode_and_tests_put_the_mixer_back()
        {
            AudioMixer mixer = Mixer();
            mixer["Music"].Fader = 0.2f;
            Sound.Mixer = mixer;
            Sound.ResetMixer();
            Assert.NotSame(mixer, Sound.Mixer);
            Assert.Equal(1f, mixer["Music"].Fader);
            Assert.Equal(["Master"], Sound.Mixer.Groups.Select(g => g.Name));
        }
    }
}
