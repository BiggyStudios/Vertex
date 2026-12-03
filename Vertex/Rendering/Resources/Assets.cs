using Vertex.Audio;
using Vertex.Rendering;
using Vertex.Serialization;
using Vertex.UI;

namespace Vertex
{
    /// <summary>
    /// Files loaded once and shared: asking for the same texture again gives the one already loaded, so a hundred
    /// objects using it share one copy on the GPU. The same goes for materials (so changing one changes everything that
    /// uses it), prefabs, fonts and sounds.
    /// </summary>
    public static class Assets
    {
        private static readonly Dictionary<string, Texture> _textures = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Material> _materials = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Prefab> _prefabs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Font> _fonts = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, AudioClip> _sounds = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Graphs.Graph> _graphs = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Shader> _shaders = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, Animation.AnimationClip> _animations = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, BakedLighting?> _bakedLighting = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, AI.NavMesh?> _navMeshes = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, DataAsset> _data = new(StringComparer.OrdinalIgnoreCase);
        private static readonly Dictionary<string, TerrainData> _terrains = new(StringComparer.OrdinalIgnoreCase);

        // Held while the lists of loaded files are looked at or changed: a scene loading in the background loads its files
        // on another thread. Not while a file is read, so the game isn't held up by one.
        private static readonly object _lock = new();

        /// <summary>The texture in <paramref name="path"/>, loaded the first time it's asked for.</summary>
        public static Texture LoadTexture(string path) => Load(_textures, path, Texture.Load);

        /// <summary>The terrain in a .terrain file (see <see cref="TerrainData"/>), loaded the first time it's asked for: every terrain using it shares it.</summary>
        public static TerrainData LoadTerrain(string path) => Load(_terrains, path, TerrainData.Load);

        /// <summary>A scene's baked navmesh (see <see cref="AI.NavigationSettings.NavMeshFile"/>), or null, said once, if it can't be read.</summary>
        public static AI.NavMesh? LoadNavMesh(string path) => Load(_navMeshes, path, full =>
        {
            try
            {
                return AI.NavMesh.Load(full);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or EndOfStreamException)
            {
                Log.Error($"Couldn't read the navmesh {Path.GetFileName(full)}: {exception.Message}");
                return null;
            }
        });

        /// <summary>A scene's baked light (see <see cref="Lighting.BakedLightingFile"/>), or null, said once, if it can't be read.</summary>
        public static BakedLighting? LoadBakedLighting(string path) => Load(_bakedLighting, path, full =>
        {
            try
            {
                return BakedLighting.Load(full);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or EndOfStreamException)
            {
                Log.Error($"Couldn't read the baked lighting {Path.GetFileName(full)}: {exception.Message}");
                return null;
            }
        });

        /// <summary>
        /// The material in a .material file (made in an editor), loaded the first time it's asked for. Everything given it
        /// shares it: change it, and they all change.
        /// </summary>
        public static Material LoadMaterial(string path) => Load(_materials, path, full =>
        {
            var material = new Material { Source = full };
            SceneFile.LoadMaterial(AssetFiles.ReadAllText(full), material);
            return material;
        });

        /// <summary>The prefab in a .prefab file, loaded the first time it's asked for. See <see cref="Prefab"/>.</summary>
        public static Prefab LoadPrefab(string path) => Load(_prefabs, path, full => new Prefab(full, AssetFiles.ReadAllText(full)));

        /// <summary>
        /// The data asset in a .asset file (see <see cref="DataAsset"/>), loaded the first time it's asked for. Everything
        /// given it shares it.
        /// </summary>
        /// <exception cref="InvalidDataException">It isn't a data asset, or its type isn't in the game's code.</exception>
        public static DataAsset LoadData(string path)
        {
            DataAsset data = Load(_data, path, ReadData);

            // Its type's code was let go (rebuilt in the editor): read again as the new type.
            if (LoadedCode.IsGone(data.GetType().Assembly))
            {
                lock (_lock) _data.Remove(Path.GetFullPath(path));
                data = Load(_data, path, ReadData);
            }

            return data;
        }

        /// <summary>The data asset in a .asset file, as the type it's made of: <c>Assets.LoadData&lt;WeaponData&gt;("Data/Pistol.asset")</c>.</summary>
        /// <exception cref="InvalidCastException">It holds another type of data asset.</exception>
        public static T LoadData<T>(string path) where T : DataAsset =>
            LoadData(path) as T ?? throw new InvalidCastException($"{Path.GetFileName(path)} isn't a {typeof(T).Name}.");

        private static DataAsset ReadData(string full)
        {
            DataAsset data = SceneFile.LoadData(AssetFiles.ReadAllText(full));
            data.Source = full;
            data.OnLoaded();
            return data;
        }

        /// <summary>The data assets loaded so far: for an editor, which saves them when they're changed.</summary>
        internal static IEnumerable<DataAsset> LoadedData => Snapshot(_data);

        /// <summary>The font in a .ttf or .otf file, loaded the first time it's asked for.</summary>
        public static Font LoadFont(string path) => Load(_fonts, path, full => Font.Load(full));

        /// <summary>The sound in a .wav file, loaded the first time it's asked for.</summary>
        public static AudioClip LoadSound(string path) => Load(_sounds, path, AudioClip.Load);

        /// <summary>
        /// The graph in a graph file (a .vscript visual script), loaded the first time it's asked for. Everything using it
        /// shares it, so a change made in an editor reaches scripts already running.
        /// </summary>
        public static Graphs.Graph LoadGraph(string path) => Load(_graphs, path, Graphs.Graph.Load);

        /// <summary>
        /// The shader in a .glsl file or a shader graph (a .shadergraph file; see <see cref="Shader"/>), loaded the first
        /// time it's asked for. Everything using it shares it, so when the file changes, they all change. A shader graph's
        /// shader follows its graph (see <see cref="LoadGraph"/>), so a change made in an editor shows straight away.
        /// </summary>
        public static Shader LoadShader(string path) => Load(_shaders, path, full =>
            Path.GetExtension(full).Equals(ShaderGraphs.ShaderNodes.Extension, StringComparison.OrdinalIgnoreCase) ? Shader.FromGraph(LoadGraph(full)) : Shader.Load(full));

        /// <summary>
        /// The animation in a .anim file (made in the editor's Animation panel), or one of a model file's own, by the model's
        /// path, a #, and its name: <c>"Models/Robot.glb#Walk"</c>. Loaded the first time it's asked for; everything playing
        /// it shares it, so a change made in the editor shows straight away.
        /// </summary>
        /// <exception cref="FileNotFoundException">The model has no animation of that name.</exception>
        public static Animation.AnimationClip LoadAnimation(string path)
        {
            int hash = path.LastIndexOf('#');
            if (hash <= 0 || Path.GetExtension(path.AsSpan(0, hash)).Equals(Animation.AnimationClip.Extension, StringComparison.OrdinalIgnoreCase))
            {
                return Load(_animations, path, Animation.AnimationClip.Load);
            }

            string model = Path.GetFullPath(path[..hash]);
            string name = path[(hash + 1)..];
            return Load(_animations, model + "#" + name, _ =>
                Model.LoadAnimations(model).FirstOrDefault(c => c.Name == name) ?? throw new FileNotFoundException($"{Path.GetFileName(model)} has no animation called {name}.", path));
        }

        /// <summary>
        /// The animation kept by <see cref="RelativePath"/> ("Animations/Door.anim", "Models/Robot.glb#Walk"), loaded; null if
        /// its file or the model's animation isn't there.
        /// </summary>
        public static Animation.AnimationClip? FindAnimation(string saved)
        {
            int hash = saved.LastIndexOf('#');
            string file = hash > 0 ? saved[..hash] : saved;
            if (FindFile(file) is not { } found) return null;
            try
            {
                return LoadAnimation(hash > 0 ? found + saved[hash..] : found);
            }
            catch (Exception exception) when (exception is IOException or InvalidDataException or System.Text.Json.JsonException)
            {
                return null;
            }
        }

        /// <summary>
        /// A project file's path as it's kept in graphs and sent over the network: from the first of
        /// <see cref="Application.AssetFolders"/> it's in ("Prefabs/Rocket.prefab"), so it's found wherever the game's
        /// installed. A file outside them keeps its full path.
        /// </summary>
        public static string RelativePath(string path)
        {
            string full = Path.GetFullPath(path);
            foreach (string folder in Application.AssetFolders)
            {
                string relative = Path.GetRelativePath(Path.GetFullPath(folder), full);
                if (!relative.StartsWith("..", StringComparison.Ordinal) && !Path.IsPathRooted(relative)) return relative.Replace('\\', '/');
            }

            return full;
        }

        private static readonly Dictionary<string, string?> _found = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>Where a file kept by <see cref="RelativePath"/> is: looked for in <see cref="Application.AssetFolders"/>; null if it isn't there.</summary>
        public static string? FindFile(string saved)
        {
            if (saved.Length == 0) return null;
            string? known;
            lock (_lock) _found.TryGetValue(saved, out known);
            if (known != null && AssetFiles.Exists(known)) return known;

            string? found = Path.IsPathRooted(saved) ? (AssetFiles.Exists(saved) ? saved : null) : null;
            foreach (string folder in Application.AssetFolders)
            {
                if (found != null) break;
                string candidate = Path.GetFullPath(Path.Combine(folder, saved));
                if (AssetFiles.Exists(candidate)) found = candidate;
            }

            lock (_lock) _found[saved] = found;
            return found;
        }

        private static T Load<T>(Dictionary<string, T> loaded, string path, Func<string, T> load)
        {
            string full = Path.GetFullPath(path);
            lock (_lock)
            {
                if (loaded.TryGetValue(full, out T? asset)) return asset;
            }

            T made = load(full);
            lock (_lock)
            {
                // Loaded meanwhile on another thread: everything shares that one.
                if (loaded.TryGetValue(full, out T? first)) return first;
                loaded[full] = made;
            }

            return made;
        }

        private static bool Has<T>(Dictionary<string, T> loaded, string full, out T value)
        {
            lock (_lock) return loaded.TryGetValue(full, out value!);
        }

        private static List<T> Snapshot<T>(Dictionary<string, T> loaded)
        {
            lock (_lock) return loaded.Values.ToList();
        }

        /// <summary>The material loaded from <paramref name="path"/>, if it has been: for an editor, which needn't load it to ask.</summary>
        internal static Material? LoadedMaterial(string path) => Has(_materials, Path.GetFullPath(path), out Material found) ? found : null;

        /// <summary>The texture loaded from <paramref name="path"/>, if it has been.</summary>
        internal static Texture? LoadedTexture(string path) => Has(_textures, Path.GetFullPath(path), out Texture found) ? found : null;

        /// <summary>The materials loaded from files so far: for an editor, which saves them when they're changed.</summary>
        internal static IEnumerable<Material> LoadedMaterials => Snapshot(_materials);

        /// <summary>
        /// Goes up each time a file is said to have changed, moved or gone (<see cref="Reload"/>, <see cref="Moved"/>,
        /// <see cref="Forget"/>), so what remembers where files were (a prefab's copies) looks again.
        /// </summary>
        internal static int FilesVersion { get; private set; }

        /// <summary>The prefabs loaded so far.</summary>
        internal static IEnumerable<Prefab> LoadedPrefabs => Snapshot(_prefabs);

        /// <summary>
        /// Reads a changed file again where it can be done in place (a material, graph or shader: everything using it sees
        /// the change; a prefab: copies made after), and otherwise forgets it, so it's read again next time it's asked for.
        /// </summary>
        public static void Reload(string path)
        {
            FilesVersion++;
            string full = Path.GetFullPath(path);
            if (Has(_materials, full, out Material? material) && File.Exists(full))
            {
                try
                {
                    SceneFile.LoadMaterial(File.ReadAllText(full), material);
                }
                catch (Exception)
                {
                    // Half-written, perhaps: kept as it was.
                }
            }
            else if (Has(_prefabs, full, out Prefab? prefab) && File.Exists(full))
            {
                try
                {
                    prefab.Json = File.ReadAllText(full);
                }
                catch (Exception)
                {
                    // Kept as it was.
                }
            }
            else if (Has(_graphs, full, out Graphs.Graph? graph) && File.Exists(full))
            {
                try
                {
                    // Not when it's what was just saved from here (an editor saving as it goes).
                    string json = File.ReadAllText(full);
                    if (json != graph.SavedJson)
                    {
                        graph.ReadJson(json);
                        graph.SavedJson = json;
                    }
                }
                catch (Exception)
                {
                    // Half-written, perhaps: kept as it was.
                }
            }
            else if (Has(_shaders, full, out Shader? shader) && File.Exists(full))
            {
                try
                {
                    string code = File.ReadAllText(full);
                    if (code != shader.Code) shader.SetCode(code);
                }
                catch (IOException)
                {
                    // Still being written: kept as it was.
                }
            }
            else if (Has(_animations, full, out Animation.AnimationClip? clip) && File.Exists(full))
            {
                try
                {
                    string json = File.ReadAllText(full);
                    if (json != clip.SavedJson)
                    {
                        clip.ReadJson(json);
                        clip.SavedJson = json;
                    }
                }
                catch (Exception)
                {
                    // Half-written, perhaps: kept as it was.
                }
            }
            else if (Has(_terrains, full, out _) && File.Exists(full))
            {
                // Kept as it is: an editor saves it as it's sculpted and painted, so the one loaded is newest.
            }
            else if (Has(_data, full, out DataAsset data) && File.Exists(full))
            {
                try
                {
                    // Read into the one loaded, so everything using it sees the change (unless its type changed).
                    DataAsset read = SceneFile.LoadData(File.ReadAllText(full), data);
                    if (read != data)
                    {
                        Forget(full);
                        return;
                    }

                    data.OnLoaded();
                }
                catch (Exception)
                {
                    // Half-written, perhaps: kept as it was.
                }
            }
            else
            {
                Forget(full);
            }
        }

        /// <summary>The graphs loaded so far: for an editor, which saves them when they're changed.</summary>
        internal static IEnumerable<Graphs.Graph> LoadedGraphs => Snapshot(_graphs);

        /// <summary>
        /// A file (or a folder of them) moved or renamed: what was loaded from it is kept, and told its new place, so
        /// everything using it still does, and saves the new path with it.
        /// </summary>
        public static void Moved(string from, string to)
        {
            FilesVersion++;
            string before = Path.GetFullPath(from), after = Path.GetFullPath(to);
            lock (_lock) MoveAll(before, after);
        }

        private static void MoveAll(string before, string after)
        {
            // A model's own animations are kept as its path, a #, and their name: they move with it.
            string? Remap(string key) =>
                string.Equals(key, before, StringComparison.OrdinalIgnoreCase) ? after
                : key.StartsWith(before + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || key.StartsWith(before + "#", StringComparison.OrdinalIgnoreCase)
                    ? after + key[before.Length..]
                : null;

            MoveIn(_textures, Remap, (texture, path) => texture.Source = path);
            MoveIn(_materials, Remap, (material, path) => material.Source = path);
            MoveIn(_prefabs, Remap, (prefab, path) => prefab.Source = path);
            MoveIn(_fonts, Remap, (font, path) => font.Source = path);
            MoveIn(_sounds, Remap, (clip, path) => clip.Source = path);
            MoveIn(_graphs, Remap, (graph, path) => graph.Source = path);
            MoveIn(_shaders, Remap, (shader, path) => shader.Source = path);
            MoveIn(_animations, Remap, (clip, path) => clip.Source = path);
            MoveIn(_data, Remap, (data, path) => data.Source = path);
            MoveIn(_terrains, Remap, (terrain, path) => terrain.Source = path);
            Model.Moved(Remap);
            _found.Clear();
        }

        private static void MoveIn<T>(Dictionary<string, T> loaded, Func<string, string?> remap, Action<T, string> tell)
        {
            foreach (string key in loaded.Keys.ToList())
            {
                if (remap(key) is not { } moved) continue;
                T asset = loaded[key];
                loaded.Remove(key);
                loaded[moved] = asset;
                tell(asset, moved);
            }
        }

        /// <summary>Forgets a loaded file, so it's read again next time: after it's been changed on disk, moved or deleted.</summary>
        public static void Forget(string path)
        {
            FilesVersion++;
            string full = Path.GetFullPath(path);
            lock (_lock) ForgetAll(full);
        }

        private static void ForgetAll(string full)
        {
            _textures.Remove(full);
            _materials.Remove(full);
            _prefabs.Remove(full);
            _fonts.Remove(full);
            _sounds.Remove(full);
            _graphs.Remove(full);
            _shaders.Remove(full);
            _animations.Remove(full);
            _bakedLighting.Remove(full);
            _navMeshes.Remove(full);
            _data.Remove(full);
            _terrains.Remove(full);
            Model.Forget(full);

            // A model's own animations go with it.
            foreach (string key in _animations.Keys.Where(k => k.StartsWith(full + "#", StringComparison.OrdinalIgnoreCase)).ToList()) _animations.Remove(key);
        }

        /// <summary>The animations loaded so far: for an editor, which saves them when they're changed.</summary>
        internal static IEnumerable<Animation.AnimationClip> LoadedAnimations => Snapshot(_animations);
    }
}
