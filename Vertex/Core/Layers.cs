namespace Vertex
{
    /// <summary>
    /// A set of layers (see <see cref="Layers"/>): which ones a camera draws (<see cref="Rendering.Camera.CullingMask"/>), or a raycast
    /// can hit. One bit per layer, so they combine with | and &amp;.
    /// <code>
    /// LayerMask solid = LayerMask.Of("Default", "Walls");
    /// if (Scene.Physics.Raycast(from, forward, 50f, out RaycastHit hit, solid)) ...
    /// </code>
    /// </summary>
    public readonly struct LayerMask(uint value) : IEquatable<LayerMask>
    {
        /// <summary>One bit per layer, layer 0 the lowest.</summary>
        public uint Value { get; } = value;

        /// <summary>Every layer.</summary>
        public static LayerMask Everything => new(uint.MaxValue);

        /// <summary>No layer.</summary>
        public static LayerMask Nothing => default;

        /// <summary>What raycasts see unless told otherwise: every layer but Ignore Raycast.</summary>
        public static LayerMask DefaultRaycast => new(~(1u << Layers.IgnoreRaycast));

        /// <summary>The layers with these names. Names no layer has are left out.</summary>
        public static LayerMask Of(params string[] layerNames)
        {
            uint bits = 0;
            foreach (string name in layerNames)
            {
                int layer = Layers.Find(name);
                if (layer >= 0) bits |= 1u << layer;
            }

            return new LayerMask(bits);
        }

        /// <summary>These layers, by number.</summary>
        public static LayerMask Of(params int[] layers)
        {
            uint bits = 0;
            foreach (int layer in layers)
            {
                if (layer is >= 0 and < Layers.Count) bits |= 1u << layer;
            }

            return new LayerMask(bits);
        }

        /// <summary>Whether layer <paramref name="layer"/> is in the set.</summary>
        public bool Contains(int layer) => layer is >= 0 and < Layers.Count && (Value & (1u << layer)) != 0;

        /// <summary>Whether the object's layer is in the set.</summary>
        public bool Contains(GameObject gameObject) => Contains(gameObject.Layer);

        /// <summary>This set with <paramref name="layer"/> in it too.</summary>
        public LayerMask With(int layer) => layer is >= 0 and < Layers.Count ? new LayerMask(Value | (1u << layer)) : this;

        /// <summary>This set without <paramref name="layer"/>.</summary>
        public LayerMask Without(int layer) => layer is >= 0 and < Layers.Count ? new LayerMask(Value & ~(1u << layer)) : this;

        public static LayerMask operator |(LayerMask a, LayerMask b) => new(a.Value | b.Value);
        public static LayerMask operator &(LayerMask a, LayerMask b) => new(a.Value & b.Value);
        public static LayerMask operator ~(LayerMask mask) => new(~mask.Value);
        public static bool operator ==(LayerMask a, LayerMask b) => a.Value == b.Value;
        public static bool operator !=(LayerMask a, LayerMask b) => a.Value != b.Value;
        public static implicit operator LayerMask(uint bits) => new(bits);
        public static implicit operator uint(LayerMask mask) => mask.Value;

        public bool Equals(LayerMask other) => Value == other.Value;
        public override bool Equals(object? obj) => obj is LayerMask other && Equals(other);
        public override int GetHashCode() => (int)Value;

        /// <summary>"Everything", "Nothing", or the names of its layers.</summary>
        public override string ToString()
        {
            if (Value == uint.MaxValue) return "Everything";
            if (Value == 0) return "Nothing";
            var names = new List<string>();
            for (int layer = 0; layer < Layers.Count; layer++)
            {
                if (Contains(layer)) names.Add(Layers.NameOf(layer) is { Length: > 0 } name ? name : $"Layer {layer}");
            }

            return string.Join(", ", names);
        }
    }

    /// <summary>
    /// The 32 layers every object is on one of (<see cref="GameObject.Layer"/>), by number, with the names a game gives
    /// them: what a camera draws (<see cref="Rendering.Camera.CullingMask"/>), what a raycast can hit, and which layers' colliders
    /// collide with which (<see cref="SetCollide"/>). Layer 0 is Default and 1 is Ignore Raycast; the rest are the game's
    /// to name. A project's names and collisions are in its Project Settings, and come with the game when it's built.
    /// </summary>
    public static class Layers
    {
        public const int Count = 32;

        /// <summary>Where objects start.</summary>
        public const int Default = 0;

        /// <summary>Raycasts don't see objects on it unless asked to (see <see cref="LayerMask.DefaultRaycast"/>).</summary>
        public const int IgnoreRaycast = 1;

        private static readonly string[] _names = new string[Count];

        // For each layer, the layers it collides with, a bit each.
        private static readonly uint[] _collides = new uint[Count];

        /// <summary>Goes up when which layers collide changes, so physics can take it up.</summary>
        internal static int Version { get; private set; }

        static Layers() => Reset();

        /// <summary>Layer <paramref name="layer"/>'s name: "" for one the game hasn't named.</summary>
        public static string NameOf(int layer) => layer is >= 0 and < Count ? _names[layer] : "";

        /// <summary>The layer with this name, or -1 for none. Case matters.</summary>
        public static int Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return -1;
            return Array.IndexOf(_names, name);
        }

        /// <summary>Names layer <paramref name="layer"/> (2 to 31: Default and Ignore Raycast keep theirs). "" unnames it.</summary>
        public static void SetName(int layer, string name)
        {
            if (layer is < 2 or >= Count) throw new ArgumentOutOfRangeException(nameof(layer), "Layers 2 to 31 can be named; 0 and 1 are Default and Ignore Raycast.");
            _names[layer] = name.Trim();
        }

        /// <summary>Whether colliders on layer <paramref name="a"/> collide with those on layer <paramref name="b"/> (triggers too). All do to start with.</summary>
        public static bool Collide(int a, int b) => a is >= 0 and < Count && b is >= 0 and < Count && (_collides[a] & (1u << b)) != 0;

        /// <summary>Makes colliders on layers <paramref name="a"/> and <paramref name="b"/> collide, or pass through each other (and not set off each other's triggers).</summary>
        public static void SetCollide(int a, int b, bool collide)
        {
            if (a is < 0 or >= Count) throw new ArgumentOutOfRangeException(nameof(a));
            if (b is < 0 or >= Count) throw new ArgumentOutOfRangeException(nameof(b));
            if (Collide(a, b) == collide) return;

            if (collide)
            {
                _collides[a] |= 1u << b;
                _collides[b] |= 1u << a;
            }
            else
            {
                _collides[a] &= ~(1u << b);
                _collides[b] &= ~(1u << a);
            }

            Version++;
        }

        /// <summary>The layers with names, in order: what an editor offers to pick from.</summary>
        public static IEnumerable<int> Named()
        {
            for (int layer = 0; layer < Count; layer++)
            {
                if (_names[layer].Length > 0) yield return layer;
            }
        }

        /// <summary>Takes a project's or a built game's names, collisions and tags.</summary>
        public static void Use(TagsAndLayers settings)
        {
            Reset();
            for (int layer = 2; layer < Count; layer++)
            {
                _names[layer] = settings.Layers is { } names && layer < names.Length ? (names[layer] ?? "").Trim() : "";
            }

            foreach (int[] pair in settings.IgnoredCollisions)
            {
                if (pair is [int a, int b] && a is >= 0 and < Count && b is >= 0 and < Count) SetCollide(a, b, false);
            }

            Tags.Use(settings.Tags);
        }

        /// <summary>The layers as they are now, as a project or a built game keeps them.</summary>
        public static TagsAndLayers Current()
        {
            var settings = new TagsAndLayers { Layers = (string[])_names.Clone(), Tags = [.. Tags.Custom] };
            settings.Layers[0] = settings.Layers[1] = "";
            for (int a = 0; a < Count; a++)
            {
                for (int b = a; b < Count; b++)
                {
                    if (!Collide(a, b)) settings.IgnoredCollisions.Add([a, b]);
                }
            }

            return settings;
        }

        /// <summary>Back to the start: only Default and Ignore Raycast named, everything colliding, only the built-in tags.</summary>
        internal static void Reset()
        {
            Array.Fill(_names, "");
            _names[Default] = "Default";
            _names[IgnoreRaycast] = "Ignore Raycast";
            Array.Fill(_collides, uint.MaxValue);
            Version++;
            Tags.Use([]);
        }
    }

    /// <summary>
    /// The tags objects can have (<see cref="GameObject.Tag"/>): a word to tell kinds of object apart ("Player", "Enemy",
    /// "Pickup") without looking at their components. Untagged and Player are built in; a project adds its own in Project
    /// Settings, or a game with <see cref="Add"/>.
    /// </summary>
    public static class Tags
    {
        public const string Untagged = "Untagged";
        public const string Player = "Player";

        private static readonly List<string> _custom = new();

        /// <summary>Every tag: the built-in ones, then the game's own.</summary>
        public static IEnumerable<string> All => [Untagged, Player, .. _custom];

        /// <summary>The game's own tags.</summary>
        public static IReadOnlyList<string> Custom => _custom;

        /// <summary>Whether a tag is one of <see cref="All"/>.</summary>
        public static bool Exists(string tag) => tag is Untagged or Player || _custom.Contains(tag);

        /// <summary>Adds a tag of the game's own. Nothing happens if it's already there.</summary>
        public static void Add(string tag)
        {
            tag = tag.Trim();
            if (tag.Length > 0 && !Exists(tag)) _custom.Add(tag);
        }

        /// <summary>Takes away one of the game's own tags (objects that have it keep it).</summary>
        public static void Remove(string tag) => _custom.Remove(tag);

        internal static void Use(IEnumerable<string> tags)
        {
            _custom.Clear();
            foreach (string tag in tags) Add(tag);
        }
    }

    /// <summary>A project's layer names, which layers collide, and tags: kept in its project file and a built game's game.json.</summary>
    public sealed class TagsAndLayers
    {
        /// <summary>The tags the game adds to Untagged and Player.</summary>
        public List<string> Tags { get; set; } = new();

        /// <summary>The 32 layers' names, by number ("" for unnamed). 0 and 1 are always Default and Ignore Raycast.</summary>
        public string[] Layers { get; set; } = new string[Vertex.Layers.Count];

        /// <summary>The pairs of layers that don't collide, as [a, b].</summary>
        public List<int[]> IgnoredCollisions { get; set; } = new();
    }
}
