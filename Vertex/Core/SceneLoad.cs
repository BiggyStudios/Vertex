using System.Text.Json;

namespace Vertex
{
    /// <summary>
    /// A scene being loaded in the background (see <see cref="Scene.LoadInBackground"/> and
    /// <see cref="Scene.AddInBackground"/>): its file and everything it uses (textures, models, sounds...) are read on
    /// another thread while the game carries on, then its objects are made at the start of a frame. Show
    /// <see cref="Progress"/> on a loading screen, or <c>yield return</c> it in a coroutine to carry on once it's done.
    /// </summary>
    public sealed class SceneLoad : YieldInstruction
    {
        // Those whose files are being read, or are read and waiting to be finished at the start of a frame.
        private static readonly List<SceneLoad> _loading = new();

        private readonly bool _replaces;
        private readonly Scene? _addTo;
        private readonly string[] _assetFolders;
        private JsonDocument? _document;
        private volatile bool _ready;
        private int _filesDone, _files = 1;
        private List<GameObject> _objects = new();

        private SceneLoad(string path, bool replaces, Scene? addTo)
        {
            Path = path;
            _replaces = replaces;
            _addTo = addTo;
            _assetFolders = Application.AssetFolders;
        }

        /// <summary>The scene file being loaded, as it was asked for.</summary>
        public string Path { get; }

        /// <summary>
        /// How far it's got, from 0 to 1: 0.9 once its files are read (waiting for <see cref="SwitchWhenReady"/>, if
        /// that's off), 1 once it's done.
        /// </summary>
        public float Progress => IsDone ? 1f : _ready ? 0.9f : 0.9f * Volatile.Read(ref _filesDone) / Math.Max(Volatile.Read(ref _files), 1);

        /// <summary>Whether its files have all been read: it's finished at the start of the next frame (if <see cref="SwitchWhenReady"/>).</summary>
        public bool IsReady => _ready;

        /// <summary>Whether it's finished: its objects made (and, for <see cref="Scene.LoadInBackground"/>, switched to), or it failed (see <see cref="Error"/>).</summary>
        public bool IsDone { get; private set; }

        /// <summary>
        /// Whether it finishes as soon as its files are read (on to start with). Turn it off to hold it at 0.9 until the
        /// game's ready ("Press any key"), then on again to finish it at the start of the next frame.
        /// </summary>
        public bool SwitchWhenReady { get; set; } = true;

        /// <summary>
        /// The scene it was loaded into once it's done: the new one, for <see cref="Scene.LoadInBackground"/>; the one
        /// added to, for <see cref="Scene.AddInBackground"/>. Null until then, and if it failed.
        /// </summary>
        public Scene? Scene { get; private set; }

        /// <summary>The objects it made, in the order saved: empty until it's done.</summary>
        public IReadOnlyList<GameObject> Objects => _objects;

        /// <summary>Why it failed (no such file, or it couldn't be read), or null.</summary>
        public string? Error { get; private set; }

        /// <summary>Raised once it's done, at the start of the frame it finished in (or failed).</summary>
        public event Action<SceneLoad>? Finished;

        public override bool KeepWaiting => !IsDone;

        /// <summary>
        /// Takes an added scene back out: destroys the objects it added that are still there. For a scene stacked on
        /// another with <see cref="Scene.AddInBackground"/> (a room behind a door, left again); one not done yet is
        /// stopped instead.
        /// </summary>
        public void Remove()
        {
            if (!IsDone)
            {
                Cancel();
                return;
            }

            foreach (GameObject gameObject in _objects)
            {
                if (!gameObject.IsDestroyed && gameObject.Transform.Parent == null) gameObject.Destroy();
            }
        }

        /// <summary>Stops it if it isn't done: nothing's made, and it's done with <see cref="Error"/> saying so.</summary>
        public void Cancel()
        {
            if (IsDone) return;
            lock (_loading) _loading.Remove(this);
            Fail("Cancelled.", say: false);
        }

        internal static SceneLoad Start(string path, Scene? addTo)
        {
            var load = new SceneLoad(path, addTo == null, addTo);
            lock (_loading) _loading.Add(load);

            // An editor may hand back the scene it has open: nothing to read.
            if (addTo == null && Scene.Opening != null)
            {
                load._ready = true;
                return load;
            }

            if (Assets.FindFile(path) is not { } file)
            {
                lock (_loading) _loading.Remove(load);
                load.Fail($"There's no scene at {path} in the game's Assets folder.");
                return load;
            }

            Task.Run(() => load.ReadFiles(file));
            return load;
        }

        private void ReadFiles(string file)
        {
            try
            {
                _document = JsonDocument.Parse(AssetFiles.ReadAllText(file));
                List<(string File, Action Load)> jobs = Serialization.SceneFile.FilesUsedBy(_document.RootElement, _replaces, _assetFolders);
                Volatile.Write(ref _files, jobs.Count + 1);
                Interlocked.Increment(ref _filesDone);

                // A prefab's job adds what's in it as it goes.
                for (int i = 0; i < jobs.Count && !IsDone; i++)
                {
                    try
                    {
                        jobs[i].Load();
                    }
                    catch (Exception)
                    {
                        // Said when the scene's objects are made and find it missing.
                    }

                    Interlocked.Increment(ref _filesDone);
                }
            }
            catch (Exception exception)
            {
                if (!IsDone) Error = $"Couldn't read {System.IO.Path.GetFileName(file)}: {exception.Message}";
            }

            _ready = true;
        }

        /// <summary>Finishes those whose files are read and may finish: at the start of a frame, before anything else runs.</summary>
        internal static void FinishReady()
        {
            List<SceneLoad> ready;
            lock (_loading)
            {
                if (_loading.Count == 0) return;
                ready = _loading.Where(l => l._ready && (l.SwitchWhenReady || l.Error != null)).ToList();
                foreach (SceneLoad load in ready) _loading.Remove(load);
            }

            foreach (SceneLoad load in ready) load.Finish();
        }

        /// <summary>Forgets every load not yet finished (a game stopped, a test's end): none of them finishes.</summary>
        internal static void CancelAll()
        {
            SceneLoad[] all;
            lock (_loading)
            {
                all = _loading.ToArray();
                _loading.Clear();
            }

            foreach (SceneLoad load in all) load.Fail("Cancelled.", say: false);
        }

        private void Finish()
        {
            if (Error != null)
            {
                Fail(Error);
                return;
            }

            try
            {
                if (_replaces)
                {
                    if (_document == null)
                    {
                        Scene = Scene.Load(Path);
                        _objects = Scene.GameObjects.ToList();
                    }
                    else
                    {
                        var scene = new Scene();
                        _objects = Serialization.SceneFile.Load(_document, scene, settings: true, _assetFolders);
                        Scene.SwitchTo(scene);
                        Scene = scene;
                    }
                }
                else
                {
                    _objects = Serialization.SceneFile.Load(_document!, _addTo!, settings: false, _assetFolders);
                    Scene = _addTo;
                }
            }
            catch (Exception exception)
            {
                Fail($"Couldn't load {System.IO.Path.GetFileName(Path)}: {exception.Message}");
                return;
            }
            finally
            {
                _document?.Dispose();
                _document = null;
            }

            IsDone = true;
            Finished?.Invoke(this);
        }

        private void Fail(string error, bool say = true)
        {
            Error = error;
            IsDone = true;
            _document?.Dispose();
            _document = null;
            if (say) Log.Error(error);
            Finished?.Invoke(this);
        }
    }
}
