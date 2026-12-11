using Vertex.Serialization;

namespace Vertex.Audio
{
    /// <summary>
    /// Where sounds go before they're heard: groups (buses) with a volume and effects each, one feeding into another, so
    /// the music, the gunfire and the menus can be turned up, muffled or given an echo apart. Every group goes into its
    /// <see cref="MixerGroup.Parent"/> and in the end into Master, and what a group does is done to everything in the groups
    /// under it too: turn down "Effects" and "Weapons" under it goes down with it.
    /// <para>
    /// Snapshots are saved settings for some of the groups ("Paused": the world muffled, the music quieter), which the mix
    /// moves to over a few seconds with <see cref="TransitionTo(string?, float)"/>, or blends between with <see cref="Blend"/>.
    /// </para>
    /// <para>
    /// Make one in the editor (Create › Data Asset › Audio Mixer) and fill it in the inspector, or in code. The game uses
    /// <see cref="Sound.Mixer"/>; an <see cref="AudioSource"/> picks a group by name, and <see cref="Sound.Play(AudioClip, float, float, MixerGroup?)"/>
    /// takes one.
    /// </para>
    /// </summary>
    public sealed class AudioMixer : DataAsset
    {
        /// <summary>The groups, the first being Master (made if there's none). Each goes into the one its Parent names.</summary>
        [Tooltip("The groups (buses): each goes into the one named as its Parent, and all in the end into Master")]
        public List<MixerGroup> Groups { get; set; } = [new MixerGroup { Name = MixerGroup.MasterName }];

        /// <summary>Saved settings for some of the groups, to move the mix to (see <see cref="TransitionTo(string?, float)"/>).</summary>
        [Tooltip("Saved settings for some of the groups, which the game moves the mix to over a few seconds")]
        public List<MixerSnapshot> Snapshots { get; set; } = new();

        /// <summary>The group everything goes into in the end: the one named Master, else the first.</summary>
        public MixerGroup Master
        {
            get
            {
                if (Find(MixerGroup.MasterName) is { } master) return master;
                if (Groups.Count > 0)
                {
                    Groups[0].Mixer = this;
                    return Groups[0];
                }

                var made = new MixerGroup { Name = MixerGroup.MasterName, Mixer = this };
                Groups.Add(made);
                return made;
            }
        }

        /// <summary>The group called <paramref name="name"/> (any case), or null if there's none.</summary>
        public MixerGroup? Find(string? name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            foreach (MixerGroup group in Groups)
            {
                if (!string.Equals(group.Name, name, StringComparison.OrdinalIgnoreCase)) continue;
                group.Mixer = this;
                return group;
            }

            return null;
        }

        /// <summary>The group called <paramref name="name"/>, made (going into Master) if there's none yet.</summary>
        public MixerGroup this[string name] => Find(name) ?? Add(name);

        /// <summary>Adds a group called <paramref name="name"/> going into <paramref name="parent"/> (Master if none is given).</summary>
        public MixerGroup Add(string name, string? parent = null)
        {
            var group = new MixerGroup { Name = name, Parent = parent ?? "", Mixer = this };
            Groups.Add(group);
            return group;
        }

        /// <summary>The group <paramref name="group"/> goes into: its Parent, else Master. Null for Master itself.</summary>
        public MixerGroup? ParentOf(MixerGroup group)
        {
            MixerGroup master = Master;
            if (group == master) return null;
            return Find(group.Parent) is { } parent && parent != group ? parent : master;
        }

        /// <summary>The snapshot called <paramref name="name"/> (any case), or null.</summary>
        public MixerSnapshot? Snapshot(string? name) =>
            string.IsNullOrEmpty(name) ? null : Snapshots.FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));

        /// <summary>The snapshot the mix last moved to; null while it's on the groups' own settings.</summary>
        [DontSave, HideInInspector]
        public MixerSnapshot? Current { get; private set; }

        /// <summary>
        /// Moves the mix to the snapshot called <paramref name="snapshot"/> over <paramref name="seconds"/>: the groups it
        /// lists to its settings, and the rest back to their own. Null (or a name there's no snapshot of) goes back to every
        /// group's own settings.
        /// </summary>
        public void TransitionTo(string? snapshot, float seconds = 0.5f) => TransitionTo(Snapshot(snapshot), seconds);

        /// <summary>Moves the mix to <paramref name="snapshot"/> over <paramref name="seconds"/> (null: back to the groups' own settings).</summary>
        public void TransitionTo(MixerSnapshot? snapshot, float seconds = 0.5f)
        {
            Current = snapshot;
            foreach (MixerGroup group in Groups)
            {
                MixerSnapshotGroup? set = snapshot?.Groups.FirstOrDefault(g => string.Equals(g.Group, group.Name, StringComparison.OrdinalIgnoreCase));
                group.MoveTo(set?.Values, seconds);
            }

            Sound.Using(this);
        }

        /// <summary>
        /// Sets the mix to a blend of snapshots at once, each counting as much as its weight: ("Calm", 0.25), ("Fight", 0.75)
        /// is mostly the fight's mix. A group a snapshot doesn't list counts as its own settings in that one.
        /// </summary>
        public void Blend(params (MixerSnapshot Snapshot, float Weight)[] snapshots)
        {
            float total = snapshots.Sum(s => MathF.Max(s.Weight, 0f));
            Current = null;
            foreach (MixerGroup group in Groups)
            {
                if (total <= 0f)
                {
                    group.MoveTo(null, 0f);
                    continue;
                }

                MixValues sum = default;
                foreach ((MixerSnapshot snapshot, float weight) in snapshots)
                {
                    if (weight <= 0f) continue;
                    MixValues values = snapshot.Groups.FirstOrDefault(g => string.Equals(g.Group, group.Name, StringComparison.OrdinalIgnoreCase))?.Values ?? group.Own;
                    sum = sum.Plus(values, weight / total);
                }

                group.MoveTo(sum, 0f);
            }

            Sound.Using(this);
        }

        /// <summary>Saves what every group is set to now as the snapshot called <paramref name="name"/> (replacing one of that name).</summary>
        public MixerSnapshot Capture(string name)
        {
            var snapshot = new MixerSnapshot { Name = name };
            foreach (MixerGroup group in Groups) snapshot.Groups.Add(MixerSnapshotGroup.From(group.Name, group.Now));

            int at = Snapshots.FindIndex(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (at >= 0) Snapshots[at] = snapshot;
            else Snapshots.Add(snapshot);
            return snapshot;
        }

        /// <summary>Puts every group back as it was loaded: no snapshot, faders up. Play mode's Stop does this.</summary>
        public void Restart()
        {
            Current = null;
            foreach (MixerGroup group in Groups)
            {
                group.MoveTo(null, 0f);
                group.Fader = 1f;
            }
        }

        /// <summary>
        /// Moves transitions on by <paramref name="deltaTime"/> and works out what each group does to its sounds, through
        /// every group it goes into. Sound does this once a frame.
        /// </summary>
        internal void Step(float deltaTime)
        {
            bool soloing = false;
            foreach (MixerGroup group in Groups)
            {
                group.Mixer = this;
                group.Advance(deltaTime);
                soloing |= group.Solo;
            }

            foreach (MixerGroup group in Groups) group.Settle(Resolve(group, soloing));
        }

        /// <summary>What <paramref name="group"/> does to its sounds, with every group above it.</summary>
        private GroupMix Resolve(MixerGroup group, bool soloing)
        {
            float volume = 1f, pitch = 1f, keepHigh = 1f, keepLow = 1f;
            bool zones = true, soloed = false;
            GroupMix mix = default;
            bool reverbFound = false, echoFound = false, distortionFound = false;

            // Up the chain from the group, at most as many steps as there are groups (a loop of parents stops there).
            MixerGroup? at = group;
            for (int step = 0; at != null && step <= Groups.Count; step++, at = ParentOf(at))
            {
                MixValues now = at.Now;
                volume *= at.Mute ? 0f : MathF.Max(now.Volume, 0f) * Math.Clamp(at.Fader, 0f, 4f);
                pitch *= Math.Clamp(now.Pitch, 0.1f, 4f);
                keepHigh *= 1f - Math.Clamp(now.Muffle, 0f, 1f);
                keepLow *= 1f - Math.Clamp(now.Thin, 0f, 1f);
                zones &= at.ReverbZones;
                soloed |= at.Solo;

                // Effects come from the nearest group that has each.
                if (!reverbFound && now.Reverb > 0f)
                {
                    reverbFound = true;
                    mix = mix with { Reverb = Math.Clamp(now.Reverb, 0f, 1f), Room = at.Room, ReverbFrom = at };
                }

                if (!echoFound && now.Echo > 0f)
                {
                    echoFound = true;
                    mix = mix with { Echo = Math.Clamp(now.Echo, 0f, 1f), EchoDelay = at.EchoDelay, EchoFeedback = at.EchoFeedback, EchoFrom = at };
                }

                if (!distortionFound && now.Distortion > 0f)
                {
                    distortionFound = true;
                    mix = mix with { Distortion = Math.Clamp(now.Distortion, 0f, 1f), DistortionFrom = at };
                }
            }

            if (soloing && !soloed) volume = 0f;
            return mix with { Volume = volume, Pitch = pitch, KeepHigh = keepHigh, KeepLow = keepLow, ReverbZones = zones };
        }
    }

    /// <summary>
    /// A group (bus) of an <see cref="AudioMixer"/>: its sounds and those of the groups under it get its volume and pitch,
    /// muffling, thinning and effects (reverb, echo, distortion), on top of what the groups it goes into do.
    /// </summary>
    public sealed class MixerGroup
    {
        public const string MasterName = "Master";

        [Tooltip("What it's called: sounds and audio sources pick it by this name")]
        public string Name { get; set; } = "Group";

        [Tooltip("The group it goes into (empty: Master). Master's own is ignored")]
        public string Parent { get; set; } = "";

        [Tooltip("How loud its sounds are, on top of the groups it goes into: 1 as they are")]
        [Range(0f, 1f)]
        public float Volume { get; set; } = 1f;

        [Tooltip("How high its sounds are: 2 an octave up, 0.5 an octave down (slow motion)")]
        [Range(0.1f, 3f)]
        public float Pitch { get; set; } = 1f;

        [Tooltip("Silences it and everything under it")]
        public bool Mute { get; set; }

        [Tooltip("Silences every group but those soloed (and those under them), to hear these alone")]
        public bool Solo { get; set; }

        [Header("Effects")]
        [Tooltip("Takes off the high sounds, as through a wall or under water: 0 clear, 1 deeply muffled")]
        [Range(0f, 1f)]
        public float Muffle { get; set; }

        [Tooltip("Takes off the low sounds, as over a radio or a phone: 0 full, 1 thin and tinny")]
        [Range(0f, 1f)]
        public float Thin { get; set; }

        [Tooltip("How much of its sound echoes round a room (the room below)")]
        [Range(0f, 1f)]
        public float Reverb { get; set; }

        [Tooltip("The kind of room its reverb sounds like")]
        public ReverbRoom Room { get; set; } = ReverbRoom.Hall;

        [Tooltip("How much of its sound repeats back as an echo")]
        [Range(0f, 1f)]
        public float Echo { get; set; }

        [Tooltip("Seconds between the sound and its echo")]
        [Range(0.01f, 0.2f)]
        public float EchoDelay { get; set; } = 0.12f;

        [Tooltip("How much of each echo echoes again: 0 one echo, near 1 a long trail")]
        [Range(0f, 0.95f)]
        public float EchoFeedback { get; set; } = 0.4f;

        [Tooltip("Crunches its sound up, as through a broken speaker: 0 clean, 1 harsh")]
        [Range(0f, 1f)]
        public float Distortion { get; set; }

        [Tooltip("Whether reverb zones round the listener add their echo to its sounds (off for music and menus)")]
        public bool ReverbZones { get; set; } = true;

        /// <summary>
        /// A volume on top of everything else, for the game's own volume settings ("Music volume"): not saved with the mixer,
        /// and no snapshot moves it. Starts at 1.
        /// </summary>
        [DontSave, HideInInspector]
        public float Fader { get; set; } = 1f;

        /// <summary>The mixer it's in (set as the mixer finds or steps it).</summary>
        internal AudioMixer? Mixer { get; set; }

        /// <summary>Its settings that snapshots move, as they are in its own settings.</summary>
        internal MixValues Own => new(Volume, Pitch, Muffle, Thin, Reverb, Echo, Distortion);

        // Where a snapshot (or a blend) is taking it: from what it was, to these, over this long. Null: its own settings.
        private MixValues? _to;
        private MixValues _from;
        private float _transition, _elapsed;

        /// <summary>Its settings that snapshots move, as they are now: its own, or a snapshot's, or between the two.</summary>
        internal MixValues Now
        {
            get
            {
                MixValues to = _to ?? Own;
                if (_elapsed >= _transition) return to;
                float t = _elapsed / _transition;
                return _from.Lerp(to, t * t * (3f - 2f * t));
            }
        }

        internal void MoveTo(MixValues? to, float seconds)
        {
            _from = Now;
            _to = to;
            _transition = MathF.Max(seconds, 0f);
            _elapsed = 0f;
        }

        internal void Advance(float deltaTime)
        {
            if (_elapsed < _transition) _elapsed = MathF.Min(_elapsed + MathF.Max(deltaTime, 0f), _transition);
        }

        /// <summary>What it does to its sounds now, with the groups it goes into: worked out once a frame.</summary>
        internal GroupMix Heard { get; private set; } = GroupMix.Untouched;

        /// <summary>Goes up each time <see cref="Heard"/> changes, so voices know to take the change.</summary>
        internal int Version { get; private set; }

        internal void Settle(GroupMix mix)
        {
            if (mix == Heard) return;
            Heard = mix;
            Version++;
        }

        /// <summary>How loud its sounds come out, after every group they go through: for meters and tests.</summary>
        public float HeardVolume => Heard.Volume;

        public override string ToString() => Name;
    }

    /// <summary>A snapshot: settings for some of a mixer's groups, which the mix can move to.</summary>
    public sealed class MixerSnapshot
    {
        [Tooltip("What it's called: the game moves to it by this name")]
        public string Name { get; set; } = "Snapshot";

        [Tooltip("The groups it sets. Groups it doesn't list go back to their own settings")]
        public List<MixerSnapshotGroup> Groups { get; set; } = new();

        public override string ToString() => Name;
    }

    /// <summary>One group's settings in a <see cref="MixerSnapshot"/>.</summary>
    public sealed class MixerSnapshotGroup
    {
        [Tooltip("The group it sets, by name")]
        public string Group { get; set; } = "";

        [Range(0f, 1f)]
        public float Volume { get; set; } = 1f;

        [Range(0.1f, 3f)]
        public float Pitch { get; set; } = 1f;

        [Range(0f, 1f)]
        public float Muffle { get; set; }

        [Range(0f, 1f)]
        public float Thin { get; set; }

        [Range(0f, 1f)]
        public float Reverb { get; set; }

        [Range(0f, 1f)]
        public float Echo { get; set; }

        [Range(0f, 1f)]
        public float Distortion { get; set; }

        internal MixValues Values => new(Volume, Pitch, Muffle, Thin, Reverb, Echo, Distortion);

        internal static MixerSnapshotGroup From(string group, MixValues values) => new()
        {
            Group = group,
            Volume = values.Volume,
            Pitch = values.Pitch,
            Muffle = values.Muffle,
            Thin = values.Thin,
            Reverb = values.Reverb,
            Echo = values.Echo,
            Distortion = values.Distortion
        };
    }

    /// <summary>The settings of a group that snapshots set and blend.</summary>
    internal readonly record struct MixValues(float Volume, float Pitch, float Muffle, float Thin, float Reverb, float Echo, float Distortion)
    {
        public MixValues Lerp(MixValues to, float t) => new(
            Volume + (to.Volume - Volume) * t, Pitch + (to.Pitch - Pitch) * t, Muffle + (to.Muffle - Muffle) * t, Thin + (to.Thin - Thin) * t,
            Reverb + (to.Reverb - Reverb) * t, Echo + (to.Echo - Echo) * t, Distortion + (to.Distortion - Distortion) * t);

        public MixValues Plus(MixValues other, float weight) => new(
            Volume + other.Volume * weight, Pitch + other.Pitch * weight, Muffle + other.Muffle * weight, Thin + other.Thin * weight,
            Reverb + other.Reverb * weight, Echo + other.Echo * weight, Distortion + other.Distortion * weight);
    }

    /// <summary>
    /// What a group does to its sounds, with every group it goes into: how loud and high, how much of the high and low
    /// sound is kept, and how much goes to each effect (and whose effect it is).
    /// </summary>
    internal readonly record struct GroupMix
    {
        public static readonly GroupMix Untouched = new() { Volume = 1f, Pitch = 1f, KeepHigh = 1f, KeepLow = 1f, ReverbZones = true };

        public float Volume { get; init; }
        public float Pitch { get; init; }
        public float KeepHigh { get; init; }
        public float KeepLow { get; init; }
        public bool ReverbZones { get; init; }

        public float Reverb { get; init; }
        public ReverbRoom Room { get; init; }
        public MixerGroup? ReverbFrom { get; init; }

        public float Echo { get; init; }
        public float EchoDelay { get; init; }
        public float EchoFeedback { get; init; }
        public MixerGroup? EchoFrom { get; init; }

        public float Distortion { get; init; }
        public MixerGroup? DistortionFrom { get; init; }
    }
}
