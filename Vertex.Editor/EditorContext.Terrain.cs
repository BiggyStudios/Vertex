using System.Numerics;

using Vertex.Editor.Editing;
using Vertex.Input;
using Vertex.Physics;
using Vertex.Rendering;

namespace Vertex.Editor
{
    // Terrains: making new ones (each with a .terrain file of its own in the project), the tools for shaping and painting
    // them, and saving their files as they're changed.
    public sealed partial class EditorContext
    {
        /// <summary>The terrain tools, and their brush: chosen in the inspector, used in the scene view.</summary>
        public SceneEditing.TerrainTools TerrainTools { get; } = new();

        // What each terrain file was last saved as (see TerrainData.SavedStamp), so it's only written when it's changed.
        private readonly Dictionary<TerrainData, int> _terrainsSaved = new();

        /// <summary>
        /// Makes a terrain 256 metres square, centred on <paramref name="at"/>, with a collider and one plain grassy layer
        /// to start painting from. Its file goes in the project's Assets/Terrains; without a project it isn't kept.
        /// </summary>
        public GameObject CreateTerrain(Vector3 at, Transform? parent = null)
        {
            TerrainData data = NewTerrainData("Terrain");
            return Create("Terrain", gameObject =>
            {
                gameObject.Transform.Position = at - new Vector3(data.Size.X * 0.5f, 0f, data.Size.Y * 0.5f);
                gameObject.AddComponent<Terrain>().Data = data;
                gameObject.AddComponent<TerrainCollider>();
            }, parent);
        }

        /// <summary>A new flat terrain's data, saved in Assets/Terrains (named after <paramref name="name"/>) when a project's open.</summary>
        public TerrainData NewTerrainData(string name)
        {
            var data = new TerrainData();
            data.AddLayer(new TerrainLayer { Tint = new Color(0.33f, 0.46f, 0.22f), Roughness = 0.9f });
            if (Assets is not { } assets)
            {
                Notify("Open a project to keep the terrain: without one it isn't saved");
                return data;
            }

            try
            {
                string folder = Path.Combine(assets.Root, "Terrains");
                Directory.CreateDirectory(folder);
                string path = Panels.AssetsPanel.Unique(Path.Combine(folder, name), TerrainData.Extension);
                data.Save(path);
                Assets.Refresh();
                data = Vertex.Assets.LoadTerrain(path);
                _terrainsSaved[data] = data.SavedStamp();
            }
            catch (Exception exception)
            {
                Notify($"Couldn't save the terrain: {exception.Message}");
            }

            return data;
        }

        /// <summary>
        /// Writes the files of the scene's terrains that have changed since they were last saved: once a stroke's
        /// finished, not while the mouse is held.
        /// </summary>
        private void SaveChangedTerrains()
        {
            if (InputSystem.GetMouseButton(MouseButton.Left) || Play.Playing) return;
            foreach (Terrain terrain in Scene.FindComponents<Terrain>())
            {
                if (terrain.Data is not { Source: { } path } data) continue;
                int stamp = data.SavedStamp();
                // As it was loaded, the first time it's seen.
                if (!_terrainsSaved.TryGetValue(data, out int saved))
                {
                    _terrainsSaved[data] = stamp;
                    continue;
                }

                if (saved == stamp) continue;
                _terrainsSaved[data] = stamp;
                try
                {
                    data.Save(path);
                }
                catch (Exception exception)
                {
                    Notify($"Couldn't save {Path.GetFileName(path)}: {exception.Message}");
                }
            }
        }
    }

    /// <summary>
    /// A change to the whole of a terrain (its size, its resolution, its layers): everything it held before and after,
    /// put back on undo and redo.
    /// </summary>
    public sealed class TerrainChange : IUndoable
    {
        private readonly TerrainData _data;
        private readonly TerrainData.State _before;
        private TerrainData.State? _after;

        public string Name { get; }

        /// <summary>Starts the change: what <paramref name="data"/> holds now is what undo puts back.</summary>
        public TerrainChange(string name, TerrainData data)
        {
            Name = name;
            _data = data;
            _before = data.Capture();
        }

        /// <summary>Makes the change with <paramref name="change"/>, and records it in <paramref name="history"/>.</summary>
        public static void Make(UndoHistory history, string name, TerrainData data, Action change)
        {
            var made = new TerrainChange(name, data);
            change();
            made._after = data.Capture();
            history.Record(made);
        }

        public void Undo() => _data.Restore(_before);
        public void Redo() => _data.Restore(_after ?? _before);
    }
}
