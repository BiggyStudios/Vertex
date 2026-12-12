using System.Numerics;
using System.Runtime.CompilerServices;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Editor.Inspection;
using Vertex.Graphs;
using Vertex.Input;
using Vertex.Physics;
using Vertex.Rendering;
using Vertex.UI;

namespace Vertex.Editor.Panels
{
    /// <summary>
    /// The panel on the right: what the selected object is made of. Its name, then its transform, then each of its
    /// components as a card that folds open and shut, then Add Component. With the scene selected, its lighting and sky.
    /// </summary>
    public sealed partial class InspectorPanel : IDockPanel
    {
        private readonly EditorContext _context;
        private readonly PropertyGrid _grid;

        // Component cards that have been folded shut.
        private readonly ConditionalWeakTable<object, object> _folded = new();

        private int _shownSelection = -1;
        private float _selectedAt;

        private string _search = "";
        private int _highlighted;

        private const float _cardHeader = 32f;
        private const float _cardGap = 8f;

        public string Title => "Inspector";
        public Icon Icon => Icons.Sliders;

        public InspectorPanel(EditorContext context)
        {
            _context = context;
            _grid = new PropertyGrid(context);
        }

        public void Draw(Rect rect)
        {
            Rect content = PanelFrame.Draw(rect, "Inspector");

            // A new selection eases in.
            if (_shownSelection != _context.Selection.Version)
            {
                _shownSelection = _context.Selection.Version;
                _selectedAt = Ui.Time;
                Popup.Close();
            }

            float appear = Ui.EaseOut((Ui.Time - _selectedAt) / 0.2f);
            int scrollId = Ui.Id("inspector.scroll");
            var scroll = ScrollView.Begin(scrollId, content);
            _scrollTop = scroll.Top;
            Ui.Opacity = appear;

            float x = content.X + Theme.Padding;
            float width = content.Width - Theme.Padding * 2f;
            float y = scroll.Top + Theme.Padding + (1f - appear) * 6f;
            float top = y;

            if (_context.Selection.Count > 1) y = DrawObjects(_context.Selection.Objects, x, y, width);
            else if (_context.Selection.Object is { } selected) y = DrawObject(selected, x, y, width);
            else if (_context.Selection.Scene) y = DrawScene(x, y, width);
            else if (_context.Selection.Asset is { } asset) y = DrawAsset(asset, x, y, width);
            else DrawNothing(content);

            Ui.Opacity = 1f;
            scroll.End(y - top + Theme.Padding * 2f);
        }

        private static void DrawNothing(Rect content)
        {
            Vector2 centre = content.Centre - new Vector2(0f, 30f);
            Icons.Cube(centre, 34f, Theme.TextFaint);
            Ui.Text(new Rect(content.X, centre.Y + 26f, content.Width, 20f), "Nothing selected", Theme.TextDim, align: 0.5f);
            Ui.Text(new Rect(content.X, centre.Y + 46f, content.Width, 18f), "Pick an object in the scene or the outliner", Theme.TextFaint,
                align: 0.5f, size: Theme.SmallTextSize);
        }

        // ---------------------------------------------------------------- The scene

        private float DrawScene(float x, float y, float width)
        {
            var header = new Rect(x, y, width, 30f);
            Icons.Scene(new Vector2(header.X + 10f, header.Centre.Y), 18f, Theme.AccentText);
            string name = _context.SceneName;
            if (TextInput.Draw(Ui.Id("scene.name"), header.CutLeft(26f), ref name) && name.Trim().Length > 0) _context.SceneName = name.Trim();
            y += 30f + 12f;

            Lighting lighting = _context.Scene.Lighting;
            y = Card(lighting, "Lighting & Sky", Icons.Light, x, y, width, removable: false, body: (cy) => _grid.Draw(lighting, x + 12f, cy, width - 24f));
            return Card(_bakeCard, "Baked Lighting", Icons.Light, x, y, width, removable: false,
                body: (cy) => LightingPanel.DrawBaking(_context, _grid, x + 12f, cy, width - 24f));
        }

        // What the Baked Lighting card folds by.
        private readonly object _bakeCard = new();

        // ---------------------------------------------------------------- An asset

        private readonly Dictionary<string, (int Width, int Height)> _imageSizes = new();

        private float DrawAsset(AssetEntry asset, float x, float y, float width)
        {
            var header = new Rect(x, y, width, 30f);
            AssetsPanel.DrawPicture(asset, header.TakeLeft(30f));
            Ui.Text(header.CutLeft(40f), asset.Name, Theme.Text, bold: true, size: Theme.TitleSize);
            y += 34f;
            Ui.Text(new Rect(x, y, width, 18f), _context.Assets?.Relative(asset.Path) ?? asset.Path, Theme.TextFaint, size: Theme.SmallTextSize);
            y += 28f;

            // Of several picked in the Assets panel, the last is shown here.
            if (_context.Selection.Assets.Count > 1)
            {
                Ui.Text(new Rect(x, y - 6f, width, 18f), $"{_context.Selection.Assets.Count} files selected  ·  this one shown", Theme.TextFaint, size: Theme.SmallTextSize);
                y += 22f;
            }

            switch (asset.Kind)
            {
                case AssetKind.Texture:
                {
                    var preview = new Rect(x, y, width, width);
                    Ui.Rect(preview, Theme.Field, 6f);
                    AssetsPanel.DrawPicture(asset, preview.Shrink(6f));
                    y += width + 10f;

                    if (!_imageSizes.TryGetValue(asset.Path, out var size))
                    {
                        try
                        {
                            using FileStream stream = File.OpenRead(asset.Path);
                            var info = StbImageSharp.ImageInfo.FromStream(stream);
                            size = info is { } read ? (read.Width, read.Height) : (0, 0);
                        }
                        catch (Exception)
                        {
                            size = (0, 0);
                        }

                        _imageSizes[asset.Path] = size;
                    }

                    Ui.Text(new Rect(x, y, width, 20f), $"{size.Width} × {size.Height} pixels", Theme.TextDim);
                    y += 26f;
                    Ui.Text(new Rect(x, y, width, 20f), "Drag onto a texture slot, or onto an object in the scene.", Theme.TextFaint, size: Theme.SmallTextSize);
                    y += 30f;
                    y = TextureSettingsOf(asset.Path, size, x, y, width);
                    break;
                }

                case AssetKind.Scene:
                    if (Widgets.Button(Ui.Id("asset.open"), new Rect(x, y, width, 30f), "Open Scene", ButtonStyle.Primary)) _context.OpenScene(asset.Path);
                    y += 40f;
                    break;

                case AssetKind.Sound:
                    y = SoundPreview.Draw(asset.Path, x, y, width);
                    break;

                case AssetKind.Material:
                {
                    Material material;
                    try
                    {
                        material = Assets.LoadMaterial(asset.Path);
                    }
                    catch (Exception exception)
                    {
                        Ui.Text(new Rect(x, y, width, 20f), $"Can't be read: {exception.Message}", Theme.Danger, size: Theme.SmallTextSize);
                        return y + 26f;
                    }

                    var ball = new Rect(x + width * 0.5f - 60f, y, 120f, 120f);
                    AssetsPanel.DrawPicture(asset, ball);
                    y += 130f;
                    y = Note("Shared by everything that uses it: changes are saved to the file as you make them.", x, y, width) + 8f;
                    y = _grid.Draw(material, x, y, width);
                    break;
                }

                case AssetKind.Data:
                {
                    DataAsset data;
                    try
                    {
                        data = Assets.LoadData(asset.Path);
                    }
                    catch (Exception exception)
                    {
                        string? typeName = File.Exists(asset.Path) ? Vertex.Serialization.SceneFile.DataTypeNameOf(File.ReadAllText(asset.Path)) : null;
                        return Note(typeName != null
                            ? $"A {typeName}, but there's no {typeName} in the game's code now (renamed or removed?), so it can't be shown."
                            : $"Can't be read: {exception.Message}", x, y, width);
                    }

                    Ui.Text(new Rect(x, y, width, 20f), ComponentCatalog.DisplayName(data.GetType()), Theme.TextDim);
                    y += 26f;
                    y = Note($"Give it to anything with a {ComponentCatalog.DisplayName(data.GetType())} slot: everything given it shares it, and changes are saved to the file as you make them.", x, y, width) + 8f;
                    y = _grid.Draw(data, x, y, width);
                    if (data is SpriteAtlas atlas) y = AtlasPreview(atlas, x, y, width);
                    break;
                }

                case AssetKind.Prefab:
                {
                    var buttons = new Rect(x, y, width, 30f);
                    if (Widgets.Button(Ui.Id("asset.openPrefab"), buttons.Column(0, 2, 6f), "Open", ButtonStyle.Primary)) _context.OpenPrefab(asset.Path);
                    if (Widgets.Button(Ui.Id("asset.addPrefab"), buttons.Column(1, 2, 6f), "Add to Scene")) _context.AddPrefab(asset.Path, _context.SpawnPoint);
                    y += 40f;
                    y = Note("Open it (or double-click it) to change it in a tab of its own: every copy in the scene updates. Drag it into the scene for more copies.", x, y, width);
                    break;
                }

                case AssetKind.VisualScript or AssetKind.VisualEffect or AssetKind.AudioGraph or AssetKind.ShaderGraph or AssetKind.AnimationGraph or AssetKind.BehaviorTree:
                    y = DrawVisualScriptAsset(asset, x, y, width);
                    break;

                case AssetKind.Script or AssetKind.Shader:
                    y = DrawScript(asset, x, y, width);
                    break;

                case AssetKind.Animation:
                    y = DrawAnimationAsset(asset, x, y, width);
                    break;

                case AssetKind.Model:
                    if (Widgets.Button(Ui.Id("asset.add"), new Rect(x, y, width, 30f), "Add to Scene", ButtonStyle.Primary)) AssetsPanel.AddModel(_context, asset.Path, _context.SpawnPoint);
                    y += 40f;
                    break;
            }

            return y;
        }

        // Each texture's settings as shown, and as last saved, by path.
        private readonly Dictionary<string, (TextureSettings Shown, string Saved)> _textureSettings = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>The settings being shown for the texture at <paramref name="path"/>, once it's been shown: for tests.</summary>
        internal TextureSettings? TextureSettingsShown(string path) => _textureSettings.TryGetValue(path, out var entry) ? entry.Shown : null;

        /// <summary>
        /// A texture file's settings (see <see cref="TextureSettings"/>): changed in place, undoable, saved beside it as they
        /// change and given to the texture if it's loaded, so the scene shows them at once. Returns where they end.
        /// </summary>
        private float TextureSettingsOf(string path, (int Width, int Height) size, float x, float y, float width)
        {
            if (!_textureSettings.TryGetValue(path, out var entry))
            {
                TextureSettings read = TextureSettings.For(path);
                entry = (read, read.ToJson());
                _textureSettings[path] = entry;
            }

            TextureSettings settings = entry.Shown;
            Ui.Text(new Rect(x, y, width, 22f), "Settings", Theme.Text, bold: true);
            y += 28f;
            y = _grid.Draw(settings, x, y, width);

            // Changed (or undone): saved, and the loaded texture follows.
            string json = settings.ToJson();
            if (json != entry.Saved)
            {
                bool resized = TextureSettings.FromJson(entry.Saved).MaxSize != settings.MaxSize;
                _textureSettings[path] = (settings, json);
                try
                {
                    settings.Save(path);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    _context.Notify($"Couldn't save the texture's settings: {exception.Message}");
                }

                if (Assets.LoadedTexture(path) is { } loaded)
                {
                    if (resized) loaded.Reload(settings);
                    else settings.ApplyTo(loaded);
                }

                // Its picture here and in the Assets panel shows them too.
                Thumbnails.Forget(path);
            }

            // What it takes on the graphics card, and whether compressing is still going on.
            int shownWidth = size.Width, shownHeight = size.Height;
            while ((shownWidth > settings.MaxSize || shownHeight > settings.MaxSize) && (shownWidth > 1 || shownHeight > 1))
            {
                shownWidth = Math.Max(shownWidth / 2, 1);
                shownHeight = Math.Max(shownHeight / 2, 1);
            }

            double bytes = (double)shownWidth * shownHeight * (settings.Mipmaps ? 4.0 / 3.0 : 1.0);
            double full = bytes * 4, compressed = settings.Compression == TextureCompression.None ? full
                : settings.NormalMap || settings.Compression == TextureCompression.HighQuality ? bytes : bytes * 0.5;
            static string Megabytes(double b) => b >= 1048576 ? $"{b / 1048576:0.#} MB" : $"{Math.Max(b / 1024, 1):0} KB";
            string memory = settings.Compression == TextureCompression.None
                ? $"{shownWidth} × {shownHeight} on the graphics card: {Megabytes(full)}"
                : $"{shownWidth} × {shownHeight} on the graphics card: about {Megabytes(compressed)} compressed ({Megabytes(full)} as it is)";
            if (settings.Compression != TextureCompression.None && Assets.LoadedTexture(path) is { Compressed: null }) memory += "  ·  compressing…";
            Ui.Text(new Rect(x, y + 4f, width, 18f), memory, Theme.TextFaint, size: Theme.SmallTextSize);
            return y + 28f;
        }

        /// <summary>A small faint note, wrapped onto as many lines as it takes. Returns where it ends.</summary>
        private static float Note(string text, float x, float y, float width)
        {
            foreach (string line in Ui.Wrap(text, width, Theme.SmallTextSize))
            {
                Ui.Text(new Rect(x, y, width, 17f), line, Theme.TextFaint, size: Theme.SmallTextSize);
                y += 17f;
            }

            return y + 4f;
        }

        private readonly Dictionary<string, (DateTime Written, string[] Lines)> _scripts = new();

        /// <summary>A script or a shader: open it in the code editor, and the start of it to read.</summary>
        private float DrawScript(AssetEntry asset, float x, float y, float width)
        {
            if (Widgets.Button(Ui.Id("asset.openScript"), new Rect(x, y, width, 30f), "Open in Code Editor", ButtonStyle.Primary))
            {
                try
                {
                    System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(asset.Path) { UseShellExecute = true });
                }
                catch (Exception exception)
                {
                    _context.Notify($"Couldn't open {asset.Name}: {exception.Message}");
                }
            }

            y += 38f;
            y = asset.Kind == AssetKind.Shader ? DrawShaderNotes(asset, x, y, width) : Note("After changing code, rebuild it (Ctrl+R) for the editor to see it.", x, y, width) + 6f;

            DateTime written = File.Exists(asset.Path) ? File.GetLastWriteTimeUtc(asset.Path) : default;
            if (!_scripts.TryGetValue(asset.Path, out var script) || script.Written != written)
            {
                string[] lines;
                try
                {
                    lines = File.ReadLines(asset.Path).Take(80).Select(line => line.Replace("\t", "    ")).ToArray();
                }
                catch (Exception)
                {
                    lines = ["(can't be read)"];
                }

                script = (written, lines);
                _scripts[asset.Path] = script;
            }

            const float lineHeight = 16f;
            var code = new Rect(x, y, width, script.Lines.Length * lineHeight + 16f);
            Ui.Rect(code, Theme.Field, 6f);
            float lineY = code.Y + 8f;
            foreach (string line in script.Lines)
            {
                Ui.Text(new Rect(code.X + 10f, lineY, code.Width - 20f, lineHeight), line, line.TrimStart().StartsWith("//") ? Theme.TextFaint : Theme.TextDim,
                    size: Theme.SmallTextSize);
                lineY += lineHeight;
            }

            return code.Bottom + 10f;
        }

        /// <summary>A shader: what it's for, what's wrong with it if anything, and its settings.</summary>
        private float DrawShaderNotes(AssetEntry asset, float x, float y, float width)
        {
            Shader shader;
            try
            {
                shader = Assets.LoadShader(asset.Path);
            }
            catch (Exception exception)
            {
                return Note($"Can't be read: {exception.Message}", x, y, width) + 6f;
            }

            y = Note("Saved changes show at once. " + WhereToUse(shader), x, y, width) + 4f;
            return ShaderSummary(shader, x, y, width);
        }

        /// <summary>Where a shader goes to be seen: on a camera's Post Effect, or as a material's Shader.</summary>
        private static string WhereToUse(Shader shader) => shader.IsSurface
            ? "Choose it as a material's Shader to see it on what uses the material."
            : "Put it on a camera with a Post Effect component to see it.";

        /// <summary>What's wrong with a shader, if anything, and its settings.</summary>
        private static float ShaderSummary(Shader shader, float x, float y, float width)
        {
            if (shader.Problem is { } problem)
            {
                foreach (string line in problem.Split('\n').Where(l => l.Trim().Length > 0).Take(8).SelectMany(l => Ui.Wrap(l.Trim(), width, Theme.SmallTextSize)))
                {
                    Ui.Text(new Rect(x, y, width, 17f), line, Theme.Danger, size: Theme.SmallTextSize);
                    y += 17f;
                }

                y += 6f;
            }

            foreach (ShaderProperty property in shader.Properties.Where(p => !p.Hidden))
            {
                var row = new Rect(x, y, width, 18f);
                Ui.Text(row, ComponentCatalog.SplitWords(property.Name), Theme.Text, size: Theme.SmallTextSize);
                Ui.Text(row, property.Type.ToString().ToLowerInvariant(), Theme.TextFaint, align: 1f, size: Theme.SmallTextSize);
                y += 18f;
            }

            return y + 8f;
        }

        // ---------------------------------------------------------------- An object

        private float DrawObject(GameObject gameObject, float x, float y, float width)
        {
            // Name, and whether it's switched on.
            var header = new Rect(x, y, width, 30f);
            bool active = gameObject.Active;
            if (Widgets.Checkbox(Ui.Id("object.active"), header.TakeLeft(24f), ref active, active ? "Switched on: click to hide it and stop its scripts" : "Switched off"))
            {
                SetValue.Apply(_context.History, active ? "Switch On" : "Switch Off", gameObject, typeof(GameObject).GetProperty(nameof(GameObject.Active))!, active);
            }

            string name = gameObject.Name;
            // Renamed as it's typed, so the outliner keeps up; one undo for the lot.
            int nameId = Ui.Id("object.name");
            if (TextInput.Draw(nameId, header.CutLeft(30f), ref name, live: true) && name.Trim().Length > 0)
            {
                SetValue.Apply(_context.History, "Rename", gameObject, typeof(GameObject).GetProperty(nameof(GameObject.Name))!, name.Trim());
            }

            _grid.TypingSession(nameId);

            y += 34f;
            y = TagAndLayer([gameObject], x, y, width) + 10f;

            if (gameObject.Prefab is { } prefab && _context.Stage?.Root != gameObject) y = PrefabBar(gameObject, prefab, x, y, width);

            // A piece of UI is placed by its rectangle, not its transform: that comes first instead.
            UIRect? uiRect = gameObject.GetComponent<UIRect>();
            if (uiRect != null)
            {
                y = Card(uiRect, "Rect", Icons.UIRect, x, y, width, removable: true, body: cy => DrawUIRect(uiRect, x + 12f, cy, width - 24f));
            }
            else
            {
                y = Card(gameObject.Transform, "Transform", Icons.Move, x, y, width, removable: false, body: cy => DrawTransform(gameObject.Transform, x + 12f, cy, width - 24f),
                    menu: () => TransformMenu([gameObject.Transform]));
            }

            y = DrawComponents(gameObject, uiRect, x, y, width);

            y += 4f;
            return AddComponentButton([gameObject], x, y, width);
        }

        private static readonly System.Reflection.PropertyInfo _tagProperty = typeof(GameObject).GetProperty(nameof(GameObject.Tag))!;
        private static readonly System.Reflection.PropertyInfo _layerProperty = typeof(GameObject).GetProperty(nameof(GameObject.Layer))!;

        /// <summary>
        /// The objects' tag and layer, side by side, each a dropdown of the project's (see <see cref="Tags"/> and
        /// <see cref="Layers"/>) ending in a way to add one. Returns where the row ends.
        /// </summary>
        private float TagAndLayer(IReadOnlyList<GameObject> objects, float x, float y, float width)
        {
            GameObject main = objects[^1];
            var row = new Rect(x, y, width, Theme.RowHeight);
            Rect left = row.Column(0, 2, 14f), right = row.Column(1, 2, 14f);

            // Tags: the project's, and the objects' own if it isn't one of them.
            Ui.Text(left.TakeLeft(36f), "Tag", Theme.TextDim, size: Theme.SmallTextSize);
            List<string> tags = Tags.All.ToList();
            if (!tags.Contains(main.Tag)) tags.Add(main.Tag);
            bool sameTag = objects.All(o => o.Tag == main.Tag);
            int? tagPick = Widgets.MenuButton(Ui.Id("object.tag"), left.CutLeft(36f), sameTag ? main.Tag : "—",
                () => [.. tags.Select(t => new MenuItem(t) { Checked = sameTag && t == main.Tag }), MenuItem.Separator, new MenuItem("Add Tag…")],
                "A word for what kind of object it is, for code to find it by (GameObject.FindWithTag, CompareTag)");
            if (tagPick is int t && t < tags.Count) SetAll(objects, "Change Tag", _tagProperty, _ => tags[t]);
            else if (tagPick == tags.Count + 1) _context.ShowTagsAndLayers();

            // Layers: the named ones, and the objects' own if it has no name.
            Ui.Text(right.TakeLeft(42f), "Layer", Theme.TextDim, size: Theme.SmallTextSize);
            List<int> layers = Layers.Named().ToList();
            if (!layers.Contains(main.Layer)) layers.Add(main.Layer);
            static string LayerLabel(int layer) => Layers.NameOf(layer) is { Length: > 0 } name ? name : $"Layer {layer}";
            bool sameLayer = objects.All(o => o.Layer == main.Layer);
            int? layerPick = Widgets.MenuButton(Ui.Id("object.layer"), right.CutLeft(42f), sameLayer ? LayerLabel(main.Layer) : "—",
                () => [.. layers.Select(l => new MenuItem($"{l}  {LayerLabel(l)}") { Checked = sameLayer && l == main.Layer }), MenuItem.Separator, new MenuItem("Add Layer…")],
                "Which cameras draw it (Culling Mask), which raycasts hit it, and what its collider collides with");
            if (layerPick is int l && l < layers.Count) SetAll(objects, "Change Layer", _layerProperty, _ => layers[l]);
            else if (layerPick == layers.Count + 1) _context.ShowTagsAndLayers();

            return y + Theme.RowHeight;
        }

        // ---------------------------------------------------------------- Several objects

        private static readonly System.Reflection.PropertyInfo _activeProperty = typeof(GameObject).GetProperty(nameof(GameObject.Active))!;
        private static readonly System.Reflection.PropertyInfo _nameProperty = typeof(GameObject).GetProperty(nameof(GameObject.Name))!;

        /// <summary>
        /// Several objects at once: the main one's (the last picked) values are shown, and a change goes to them all. Its
        /// transform, then the components they all have; a value that isn't the same on them all shows a dash.
        /// </summary>
        private float DrawObjects(IReadOnlyList<GameObject> objects, float x, float y, float width)
        {
            GameObject main = objects[^1];
            List<GameObject> others = objects.Take(objects.Count - 1).ToList();

            var header = new Rect(x, y, width, 30f);
            bool active = main.Active;
            bool mixedActive = others.Any(o => o.Active != active);
            if (Widgets.Checkbox(Ui.Id("object.active"), header.TakeLeft(24f), ref active, "Switch them all on or off", mixedActive))
            {
                SetAll(objects, active ? "Switch On" : "Switch Off", _activeProperty, _ => active);
            }

            // One name for them all, as it's typed.
            string name = main.Name;
            bool sameName = others.All(o => o.Name == name);
            if (!sameName) name = "";
            int nameId = Ui.Id("object.name");
            if (TextInput.Draw(nameId, header.CutLeft(30f), ref name, sameName ? "" : "—", live: true) && name.Trim().Length > 0)
            {
                string named = name.Trim();
                SetAll(objects, "Rename", _nameProperty, _ => named, mergeKey: ("rename", main, objects.Count));
            }

            _grid.TypingSession(nameId);
            y += 32f;
            y = TagAndLayer(objects, x, y, width) + 4f;
            Ui.Text(new Rect(x, y, width, 18f), $"{objects.Count} objects selected  ·  changes go to them all", Theme.TextFaint, size: Theme.SmallTextSize);
            y += 26f;

            // Placed by a transform, or (all UI) by a rectangle. A mix of the two has neither in common.
            List<UIRect?> rects = objects.Select(o => o.GetComponent<UIRect>()).ToList();
            if (rects.All(r => r == null))
            {
                y = Card(main.Transform, "Transform", Icons.Move, x, y, width, removable: false,
                    body: cy => DrawTransform(main.Transform, x + 12f, cy, width - 24f, others.Select(o => o.Transform).ToList()),
                    menu: () => TransformMenu([main.Transform, .. others.Select(o => o.Transform)]));
            }
            else if (rects.All(r => r != null))
            {
                UIRect mainRect = rects[^1]!;
                List<UIRect> otherRects = rects.Take(rects.Count - 1).Select(r => r!).ToList();
                y = Card(mainRect, "Rect", Icons.UIRect, x, y, width, removable: true, body: cy => DrawUIRect(mainRect, x + 12f, cy, width - 24f, otherRects),
                    alsoOn: otherRects);
            }
            else
            {
                y = Note("Some of these are UI, placed by a rectangle, and some aren't: select just one kind to move them together.", x, y, width) + 6f;
            }

            y = DrawSharedComponents(main, others, x, y, width);
            y += 4f;
            return AddComponentButton(objects, x, y, width);
        }

        /// <summary>The components every one of the objects has, each a card that changes them all. Returns where they end.</summary>
        private float DrawSharedComponents(GameObject main, List<GameObject> others, float x, float y, float width)
        {
            var seen = new Dictionary<Type, int>();
            int shared = 0;
            foreach (Component component in main.Components.ToList())
            {
                if (component is UIRect) continue;

                // The same kind of component on each of the others: the first if there's one, the second if this is the second...
                Type type = component.GetType();
                int nth = seen.GetValueOrDefault(type);
                seen[type] = nth + 1;

                var matching = new List<Component>(others.Count);
                foreach (GameObject other in others)
                {
                    if (other.Components.Where(c => c.GetType() == type).Skip(nth).FirstOrDefault() is not { } same) break;
                    matching.Add(same);
                }

                if (matching.Count < others.Count) continue;
                shared++;
                y = Card(component, ComponentCatalog.DisplayName(type), ComponentIcons.For(component), x, y, width, removable: true,
                    body: cy => _grid.Draw(component, x + 12f, cy, width - 24f, others: matching), alsoOn: matching);
            }

            // Components only some have aren't shown: say so.
            bool hidden = others.Prepend(main).Any(o => o.Components.Count(c => c is not UIRect) != shared);
            if (hidden) y = Note("Components only some of them have aren't shown: select one on its own to see all of its own.", x, y, width) + 6f;
            return y;
        }

        /// <summary>Sets a property on each of <paramref name="targets"/>, as one change to undo.</summary>
        private void SetAll<T>(IEnumerable<T> targets, string name, System.Reflection.PropertyInfo property, Func<T, object?> value, object? mergeKey = null) where T : notnull
        {
            try
            {
                List<IUndoable> changes = targets.Select(t => (IUndoable)new SetValue(name, t, property, property.GetValue(t), value(t))).ToList();
                _context.History.Do(new ChangeGroup(name, changes), mergeKey);
            }
            catch (Exception exception)
            {
                _context.Notify($"Couldn't change {property.Name}: {(exception.InnerException ?? exception).Message}");
            }
        }

        /// <summary>Which of X, Y and Z differ between <paramref name="value"/> and <paramref name="others"/>: 1, 2 and 4.</summary>
        private static int Differs(Vector3 value, IEnumerable<Vector3> others)
        {
            int mixed = 0;
            foreach (Vector3 other in others) mixed |= (other.X != value.X ? 1 : 0) | (other.Y != value.Y ? 2 : 0) | (other.Z != value.Z ? 4 : 0);
            return mixed;
        }

        /// <summary>A transform's position, rotation and scale; with <paramref name="others"/>, a change goes to them too (just the axes changed).</summary>
        private float DrawTransform(Transform transform, float x, float y, float width, IReadOnlyList<Transform>? others = null)
        {
            int id = Ui.Id(RuntimeHelpers.GetHashCode(transform), "transform");
            var position = typeof(Transform).GetProperty(nameof(Transform.Position))!;
            var rotation = typeof(Transform).GetProperty(nameof(Transform.Rotation))!;
            var scale = typeof(Transform).GetProperty(nameof(Transform.Scale))!;
            others ??= [];

            void Set(string name, System.Reflection.PropertyInfo property, Func<Transform, object?> value)
            {
                if (others.Count == 0) SetValue.Apply(_context.History, name, transform, property, value(transform));
                else SetAll(others.Prepend(transform), name, property, value, mergeKey: (transform, property, others.Count));
            }

            int pMixed = Differs(transform.Position, others.Select(t => t.Position));
            PropertyGrid.Row(Ui.Id(id, "p"), x, y, width, "Position", "Where it is, relative to its parent: in metres along X, Y and Z", out Rect field, pMixed != 0);
            Vector3 p = transform.Position, pBefore = p;
            if (NumberField.Vector3(Ui.Id(id, "position"), field, ref p, mixed: pMixed))
            {
                Set("Move", position, t => t == transform ? p : PropertyGrid.Blend(pBefore, p, t.Position));
            }

            y += Theme.RowHeight + PropertyGrid.RowGap;

            Vector3 angles = _grid.Angles(transform, "Rotation", transform.Rotation);
            int rMixed = 0;
            foreach (Transform other in others) rMixed |= PropertyGrid.AnglesDiffer(angles, _grid.Angles(other, "Rotation", other.Rotation));
            PropertyGrid.Row(Ui.Id(id, "r"), x, y, width, "Rotation", "How it's turned, in degrees about X (pitch), Y (yaw) and Z (roll)", out field, rMixed != 0);
            if (_grid.RotationField(Ui.Id(id, "rotation"), field, transform, "Rotation", transform.Rotation, others.Select(t => ((object)t, t.Rotation)).ToList(), rMixed) is { } turned)
            {
                Set("Rotate", rotation, t => t == transform ? turned[0] : turned[1 + others.ToList().IndexOf(t)]);
            }

            y += Theme.RowHeight + PropertyGrid.RowGap;

            int sMixed = Differs(transform.Scale, others.Select(t => t.Scale));
            PropertyGrid.Row(Ui.Id(id, "s"), x, y, width, "Scale", "How big it is along each axis: 1 is its own size", out field, sMixed != 0);
            Vector3 s = transform.Scale, sBefore = s;
            if (NumberField.Vector3(Ui.Id(id, "scale"), field, ref s, mixed: sMixed))
            {
                Set("Scale", scale, t => t == transform ? s : PropertyGrid.Blend(sBefore, s, t.Scale));
            }

            return y + Theme.RowHeight + PropertyGrid.RowGap;
        }

        /// <summary>
        /// A card with a header (arrow, icon, name, and for components an on/off box and a menu) and a body that slides
        /// open and shut. Returns where the next card goes.
        /// </summary>
        /// <param name="alsoOn">The same component on the other selected objects: switching it on or off, or removing it, does them all.</param>
        /// <param name="menu">For a card that isn't a component's (a transform's), what its menu has, if it has one.</param>
        private float Card(object owner, string title, Icon icon, float x, float y, float width, bool removable, Func<float, float> body, bool draggable = false,
            bool lifted = false, IReadOnlyList<Component>? alsoOn = null, Func<List<MenuItem>>? menu = null)
        {
            int id = Ui.Id(RuntimeHelpers.GetHashCode(owner), "card");
            bool open = !_folded.TryGetValue(owner, out _);
            float openness = Ui.Smooth(Ui.Id(id, "open"), open ? 1f : 0f, 16f);
            float bodyHeight = Ui.Recall(Ui.Id(id, "height"));
            float shownBody = bodyHeight * openness;

            var card = new Rect(x - 4f, y, width + 8f, _cardHeader + shownBody);

            // Picked up to move: it floats over the rest, with a shadow.
            if (lifted) Ui.Shadow(card, 6f, 22f, 0.9f);
            Ui.Rect(card, lifted ? Theme.ControlHover : Theme.PanelRaised, 6f);
            Ui.Outline(card, lifted ? Theme.Accent.WithAlpha(0.6f) : Theme.Border, 6f);

            // The header: clicking it folds the card, except over the box and the menu.
            var header = new Rect(card.X, card.Y, card.Width, _cardHeader);
            Rect menuButton = header.TakeRight(30f).Shrink(3f);
            Rect toggle = header.CutRight(30f).TakeRight(26f);
            Rect titleRect = removable ? header.CutRight(58f) : menu != null ? header.CutRight(30f) : header;

            Color iconColor = ComponentIcons.ColorFor(owner.GetType());
            bool nowOpen = Widgets.Foldout(id, titleRect.Shrink(2f, 3f), title, open, icon: icon, iconColor: owner is Component or Transform ? iconColor : null);

            // Its header can be dragged to move it up or down among the others; letting go after a drag isn't a click.
            if (draggable)
            {
                if (Ui.ActiveId == id && Ui.MousePressed()) PressCard(owner, y);
                bool overHeader = titleRect.Contains(Ui.Mouse) && Ui.HotId == id;
                float grip = Ui.Smooth(Ui.Id(id, "grip"), overHeader || lifted ? 1f : 0f, 18f);
                if (grip > 0.01f) DrawGrip(new Vector2(titleRect.Right - 10f, titleRect.Centre.Y), Theme.TextFaint.WithAlpha(grip));
            }

            if (nowOpen != open && _cardDropFrame != Ui.Frame)
            {
                if (nowOpen) _folded.Remove(owner);
                else _folded.AddOrUpdate(owner, owner);
            }

            if (owner is Component component)
            {
                var enabledProperty = typeof(Component).GetProperty(nameof(Component.Enabled))!;
                bool enabled = component.Enabled;
                bool mixed = alsoOn != null && alsoOn.Any(c => c.Enabled != enabled);
                if (Widgets.Checkbox(Ui.Id(id, "enabled"), toggle, ref enabled, enabled ? "On: click to switch it off" : "Off: click to switch it on", mixed))
                {
                    if (alsoOn is { Count: > 0 }) SetAll(alsoOn.Prepend(component), enabled ? "Enable" : "Disable", enabledProperty, _ => enabled);
                    else SetValue.Apply(_context.History, enabled ? "Enable" : "Disable", component, enabledProperty, enabled);
                }

                menu = () => alsoOn is { Count: > 0 } ? RemoveFromAllMenu([component, .. alsoOn]) : ComponentMenu(component);
            }

            // The menu hangs from its button, or opens where the mouse is on a right-click anywhere on the header.
            if (menu != null)
            {
                int menuId = Ui.Id(id, "menu");
                bool rightClicked = Ui.MousePressed(MouseButton.Right) && (Ui.HotId == id || Ui.HotId == menuId) && header.Contains(Ui.Mouse);
                if (Widgets.IconButton(menuId, menuButton, Icons.More, "More") || rightClicked)
                {
                    List<MenuItem> items = menu();
                    if (rightClicked) Menu.Open(menuId, Ui.Mouse, items);
                    else Menu.Open(menuId, new Vector2(menuButton.X, menuButton.Bottom + 3f), items, flipBy: menuButton.Height + 6f);
                }
            }

            if (openness > 0.001f)
            {
                float top = y + _cardHeader;
                Ui.PushClip(new Rect(card.X, top, card.Width, shownBody));
                Ui.Rect(new Rect(card.X + 8f, top, card.Width - 16f, 1f), Theme.Border);
                float end = body(top + 10f) + 6f;
                Ui.PopClip();
                Ui.Remember(Ui.Id(id, "height"), end - top);
            }

            return y + card.Height + _cardGap;
        }

        // ---------------------------------------------------------------- Moving components by dragging

        // A component card pressed on, where, and how far down its header the mouse was; and the one being dragged.
        private object? _pressedCard;
        private Vector2 _pressedAt;
        private float _grabbedAt;
        private Component? _dragging;
        private int _dropIndex;
        private int _cardDropFrame = -1;

        // Cards slide to their places while a card is dragged, and for a moment after it's let go.
        private float _slideUntil;

        private void PressCard(object owner, float cardY)
        {
            _pressedCard = owner;
            _pressedAt = Ui.Mouse;
            _grabbedAt = Ui.Mouse.Y - cardY;
        }

        private static void DrawGrip(Vector2 centre, Color color)
        {
            for (int row = -1; row <= 1; row++)
            {
                for (int column = 0; column < 2; column++) Ui.Circle(centre + new Vector2((column - 0.5f) * 5f, row * 5f), 1.2f, color);
            }
        }

        /// <summary>
        /// The object's components as cards, under its transform. A card's header can be dragged up or down: the others
        /// slide apart to make room where it would go, and it settles into place when let go.
        /// </summary>
        private float DrawComponents(GameObject gameObject, UIRect? fixedFirst, float x, float y, float width)
        {
            // Through a copy: removing one from its menu changes the list. The UI rectangle is shown above, not here.
            List<Component> components = gameObject.Components.Where(c => c != fixedFirst).ToList();
            float scrollTop = _scrollTop;

            // A press that moves far enough becomes a drag; letting go drops it.
            if (_pressedCard is Component pressed && _dragging == null && Ui.MouseHeld() && Vector2.Distance(Ui.Mouse, _pressedAt) > 6f && components.Contains(pressed))
            {
                _dragging = pressed;
                Popup.Close();
            }

            if (!Ui.MouseHeld()) _pressedCard = null;
            if (_dragging != null && !components.Contains(_dragging)) _dragging = null;

            if (_dragging is { } dropped && !Ui.MouseHeld())
            {
                // Where it's let go from, so it eases from there into its new place.
                Ui.Snap(SlideKey(dropped), Ui.Mouse.Y - _grabbedAt - scrollTop);
                _dragging = null;
                _cardDropFrame = Ui.Frame;
                _slideUntil = Ui.Time + 0.6f;

                int from = gameObject.Components.ToList().IndexOf(dropped);
                int to = _dropIndex + (fixedFirst != null && gameObject.Components.ToList().IndexOf(fixedFirst) <= _dropIndex ? 1 : 0);
                if (from >= 0 && to != from) MoveTo(dropped, to);
                components = gameObject.Components.Where(c => c != fixedFirst).ToList();
            }

            float Height(Component component) => Ui.Recall(Ui.Id(Ui.Id(RuntimeHelpers.GetHashCode(component), "card"), "full"), _cardHeader + _cardGap);

            // Where each card goes: in order, with a gap where the dragged one would land.
            var targets = new List<(Component Component, float Y)>();
            float at = y;
            if (_dragging is { } held)
            {
                float heldHeight = Height(held);
                float heldCentre = Ui.Mouse.Y - _grabbedAt + heldHeight * 0.5f;
                List<Component> others = components.Where(c => c != held).ToList();

                _dropIndex = others.Count;
                float scan = y;
                for (int i = 0; i < others.Count; i++)
                {
                    float height = Height(others[i]);
                    if (scan + height * 0.5f > heldCentre)
                    {
                        _dropIndex = i;
                        break;
                    }

                    scan += height;
                }

                for (int i = 0; i < others.Count; i++)
                {
                    if (i == _dropIndex) at += heldHeight;
                    targets.Add((others[i], at));
                    at += Height(others[i]);
                }

                if (_dropIndex == others.Count) at += heldHeight;
            }
            else
            {
                foreach (Component component in components)
                {
                    targets.Add((component, at));
                    at += Height(component);
                }
            }

            // Each card eases to its place (measured from the top of the scrolled list, so scrolling doesn't lag).
            bool slide = _dragging != null || Ui.Time < _slideUntil;
            foreach ((Component component, float target) in targets)
            {
                int key = SlideKey(component);
                float shown = slide ? Ui.Smooth(key, target - scrollTop, 18f, target - scrollTop) + scrollTop : target;
                if (!slide) Ui.Snap(key, target - scrollTop);

                float end = Card(component, ComponentCatalog.DisplayName(component.GetType()), ComponentIcons.For(component), x, shown, width, removable: true,
                    body: cy => ComponentBody(component, x + 12f, cy, width - 24f), draggable: true);
                Ui.Remember(Ui.Id(Ui.Id(RuntimeHelpers.GetHashCode(component), "card"), "full"), end - shown);
            }

            // The dragged card last, over the rest, following the mouse.
            if (_dragging is { } dragged)
            {
                float top = Ui.Mouse.Y - _grabbedAt;
                Ui.Cursor = Vertex.Input.CursorShape.Hand;
                float end = Card(dragged, ComponentCatalog.DisplayName(dragged.GetType()), ComponentIcons.For(dragged), x, top, width, removable: true,
                    body: cy => _grid.Draw(dragged, x + 12f, cy, width - 24f), draggable: true, lifted: true);
                Ui.Remember(Ui.Id(Ui.Id(RuntimeHelpers.GetHashCode(dragged), "card"), "full"), end - top);
            }

            return at;
        }

        /// <summary>A component's values; a visual script's or effect's with ways to open its graph or make one.</summary>
        private float ComponentBody(Component component, float x, float y, float width)
        {
            y = _grid.Draw(component, x, y, width);
            return component switch
            {
                Vertex.Scripting.VisualScript script => ScriptVariables(script, x, GraphButtons(component, script.Script, nameof(Vertex.Scripting.VisualScript.Script), "Edit Script",
                    "New Visual Script", "Scripts", (folder, name) => _context.CreateVisualScript(folder, name), "visual scripts", x, y, width), width),
                Vertex.Effects.VisualEffect effect => GraphButtons(component, effect.Effect, nameof(Vertex.Effects.VisualEffect.Effect), "Edit Effect",
                    "New VFX Graph", "Effects", (folder, name) => _context.CreateVfxGraph(folder, name), "VFX graphs", x, y, width),
                Vertex.Audio.AudioSource source => GraphValues(source, source.AudioGraph, nameof(Vertex.Audio.AudioSource.Properties), source.Properties, "Properties", "graph",
                    x, GraphButtons(component, source.AudioGraph, nameof(Vertex.Audio.AudioSource.AudioGraph), "Edit Audio Graph", "New Audio Graph", "Audio",
                        (folder, name) => _context.CreateAudioGraph(folder, name), "audio graphs", x, y, width), width),
                Vertex.Animation.Animator animator => AnimatorBody(animator, x, y, width),
                Terrain terrain => TerrainBody(terrain, x, y, width),
                Tilemap tilemap => TilemapBody(tilemap, x, y, width),
                Vertex.Splines.Spline spline => SplineBody(spline, x, y, width),
                Vertex.AI.BehaviorTree tree => GraphValues(tree, tree.Tree, nameof(Vertex.AI.BehaviorTree.Variables), tree.Variables, "Variables", "tree",
                    x, GraphButtons(component, tree.Tree, nameof(Vertex.AI.BehaviorTree.Tree), "Edit Behavior Tree", "New Behavior Tree", "AI",
                        (folder, name) => _context.CreateBehaviorTree(folder, name), "behaviour trees", x, y, width), width),
                _ => y
            };
        }

        /// <summary>
        /// Under an Animator: a button to edit its animations in the Animation panel, its graph's (open it, or make one),
        /// and the graph's parameters, for this object's own starting values.
        /// </summary>
        private float AnimatorBody(Vertex.Animation.Animator animator, float x, float y, float width)
        {
            float labelWidth = PropertyGrid.LabelWidth(width);
            var button = new Rect(x + labelWidth, y, width - labelWidth, 26f);
            if (Widgets.Button(Ui.Id(RuntimeHelpers.GetHashCode(animator), "editAnimation"), button, "Edit Animation", tooltip: "Show its animations in the Animation panel, to change them and make new ones",
                    icon: Icons.Keyframes))
            {
                _context.Selection.Select(animator.GameObject);
                _context.OpenAnimation(animator.Clip?.Source ?? "");
            }

            y += 26f + PropertyGrid.RowGap;
            y = GraphButtons(animator, animator.AnimationGraph, nameof(Vertex.Animation.Animator.AnimationGraph), "Edit Animation Graph", "New Animation Graph", "Animations",
                (folder, name) => _context.CreateAnimationGraph(folder, name), "animation graphs", x, y, width);

            // Triggers are only ever set by the game, for a moment: there's nothing to start them at.
            return GraphValues(animator, animator.AnimationGraph, nameof(Vertex.Animation.Animator.Parameters), animator.Parameters, "Parameters", "graph", x, y, width,
                skip: Vertex.Animation.AnimationNodes.Trigger);
        }

        /// <summary>A .anim file, or a model's own animation: how long it is, what it moves, and a button to open it in the Animation panel.</summary>
        private float DrawAnimationAsset(AssetEntry asset, float x, float y, float width)
        {
            if (Widgets.Button(Ui.Id("asset.openAnimation"), new Rect(x, y, width, 30f), "Open in Animation Panel", ButtonStyle.Primary, icon: Icons.Keyframes))
            {
                _context.OpenAnimation(asset.Path);
            }

            y += 40f;
            try
            {
                Vertex.Animation.AnimationClip clip = Assets.LoadAnimation(asset.Path);
                string tracks = clip.Tracks.Count == 1 ? "1 track" : $"{clip.Tracks.Count} tracks";
                string loop = clip.Loop ? "loops" : "plays once";
                Ui.Text(new Rect(x, y, width, 20f), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{clip.Length:0.##} seconds, {tracks}, {loop}"), Theme.TextDim);
                y += 26f;
                if (clip.IsImported) y = Note($"It's {asset.PartOf}'s own, from the model file, so it can't be changed here. Duplicate it in the Animation panel to make one of your own from it.", x, y, width);
            }
            catch (Exception exception)
            {
                y = Note($"Couldn't read it: {exception.Message}", x, y, width);
            }

            return Note("Choose it as an Animator's Clip to play it on an object, or on a Clip node of an animation graph.", x, y, width);
        }

        /// <summary>Under a component that plays a graph: open it in a tab, or make a new one for it (in Assets/<paramref name="folderName"/>).</summary>
        private float GraphButtons(Component component, Vertex.Graphs.Graph? graph, string property, string edit, string make, string folderName,
            Func<string, string, string> create, string what, float x, float y, float width)
        {
            var button = new Rect(x + PropertyGrid.LabelWidth(width), y, width - PropertyGrid.LabelWidth(width), 26f);
            int id = RuntimeHelpers.GetHashCode(component);
            if (graph is { Source: { } source })
            {
                if (Widgets.Button(Ui.Id(id, "openGraph"), button, edit, ButtonStyle.Primary, "Open the graph in a tab", Icons.Graph)) _context.OpenGraph(source);
            }
            else if (_context.Assets is { } assets)
            {
                if (Widgets.Button(Ui.Id(id, "newGraph"), button, make, ButtonStyle.Primary, $"Make a file for this object in Assets/{folderName}, and open it", Icons.Plus))
                {
                    try
                    {
                        string path = create(Path.Combine(assets.Root, folderName), PrefabSafeName(component.GameObject.Name));
                        SetValue.Apply(_context.History, make, component, component.GetType().GetProperty(property)!, Assets.LoadGraph(path));
                        _context.OpenGraph(path);
                    }
                    catch (Exception exception)
                    {
                        _context.Notify($"Couldn't make the graph: {exception.Message}");
                    }
                }
            }
            else
            {
                return Note($"Open a project to make {what} for it.", x, y, width);
            }

            return y + 26f + PropertyGrid.RowGap;
        }

        /// <summary>A visual script's variables, for this object's own values.</summary>
        private float ScriptVariables(Vertex.Scripting.VisualScript script, float x, float y, float width) =>
            GraphValues(script, script.Script, nameof(Vertex.Scripting.VisualScript.Variables), script.Variables, "Variables", "script", x, y, width);

        /// <summary>
        /// A graph's variables, to give this object values of its own (a gun's own fire rate, the door a switch opens, the
        /// footsteps an audio source plays). Ones left as the graph starts them are shown faint; one set here has a button
        /// to put it back. They're kept in the component's list property <paramref name="listName"/>.
        /// </summary>
        private float GraphValues(Component component, Vertex.Graphs.Graph? graph, string listName, List<Vertex.Scripting.ScriptVariableValue> list,
            string title, string graphWord, float x, float y, float width, PortType? skip = null)
        {
            if (graph is not { Variables.Count: > 0 } || graph.Variables.All(v => v.Type == skip)) return y;

            Ui.Text(new Rect(x, y + 4f, width, 20f), title, Theme.TextDim, size: Theme.SmallTextSize, bold: true);
            y += 26f;

            int id = Ui.Id(RuntimeHelpers.GetHashCode(component), "variables");
            float labelWidth = PropertyGrid.LabelWidth(width);
            System.Reflection.PropertyInfo property = component.GetType().GetProperty(listName)!;
            foreach (Vertex.Graphs.GraphVariable variable in graph.Variables.Where(v => v.Type != skip).ToList())
            {
                int rowId = Ui.Id(id, variable.Name);
                Vertex.Scripting.ScriptVariableValue? own = list.FirstOrDefault(v => v.Name == variable.Name);
                object? value = own != null ? own.Get(variable.Type) : variable.Value;
                var label = new Rect(x, y, labelWidth - 6f, Theme.RowHeight);
                var field = new Rect(x + labelWidth, y, width - labelWidth, Theme.RowHeight);

                // Each change is a new list, so undo has the one before to go back to.
                void Change(object? next, bool reset = false)
                {
                    List<Vertex.Scripting.ScriptVariableValue> values = list.Where(v => v.Name != variable.Name).Select(v => v.Copy()).ToList();
                    if (!reset) values.Add(new Vertex.Scripting.ScriptVariableValue(variable.Name, variable.Type, next));
                    _context.History.Do(new SetValue(reset ? $"Reset {variable.Name}" : $"Change {variable.Name}", component, property, list, values), (component, variable.Name));
                }

                if (own != null)
                {
                    var reset = new Rect(label.Right - 20f, y + (Theme.RowHeight - 20f) * 0.5f, 20f, 20f);
                    if (Widgets.IconButton(Ui.Id(rowId, "reset"), reset, Icons.Undo, $"Back to the {graphWord}'s starting value")) Change(null, reset: true);
                    label = label.CutRight(22f);
                }

                Widgets.Label(Ui.Id(rowId, "label"), label, variable.Name,
                    own != null ? $"{variable.Type.Name}, set for this object" : $"{variable.Type.Name}, as the {graphWord} starts it", own != null ? Theme.Text : Theme.TextFaint);

                PortType type = variable.Type;
                if (type == PortType.Number)
                {
                    float number = value is float f ? f : 0f;
                    if (NumberField.Float(rowId, field, ref number)) Change(number);
                }
                else if (type == PortType.Boolean)
                {
                    bool on = value is true;
                    if (Widgets.Checkbox(rowId, new Rect(field.X, field.Y, Theme.RowHeight, Theme.RowHeight), ref on)) Change(on);
                }
                else if (type == PortType.Text)
                {
                    string text = value as string ?? "";
                    if (TextInput.Draw(rowId, field, ref text)) Change(text);
                }
                else if (type == PortType.Vector)
                {
                    var vector = value is Vector3 v ? v : Vector3.Zero;
                    if (NumberField.Vector3(rowId, field, ref vector)) Change(vector);
                }
                else if (type == PortType.Color)
                {
                    ColorField.Draw(rowId, field, value is Color c ? c : Color.White, (color, finished) =>
                    {
                        Change(color);
                        if (finished) _context.History.EndMerge();
                    });
                }
                else if (type == PortType.Object)
                {
                    _grid.ReferenceField(rowId, field, typeof(GameObject), value, true, picked => Change(picked));
                }

                y += Theme.RowHeight + PropertyGrid.RowGap;
            }

            return y;
        }

        private static string PrefabSafeName(string name)
        {
            string safe = new(name.Where(c => !Path.GetInvalidFileNameChars().Contains(c)).ToArray());
            return safe.Trim().Length > 0 ? safe.Trim() : "Script";
        }

        /// <summary>A .vscript file: open it, and what's in it.</summary>
        private float DrawVisualScriptAsset(AssetEntry asset, float x, float y, float width)
        {
            var buttons = new Rect(x, y, width, 30f);
            if (asset.Kind == AssetKind.AudioGraph)
            {
                // Listened to here, as the game would play it: again for another random choice.
                bool playing = SoundPreview.IsPlaying(asset.Path);
                if (Widgets.Button(Ui.Id("asset.playGraph"), buttons.Column(1, 2, 6f), playing ? "Stop" : "Play", icon: playing ? Icons.Stop : Icons.Play))
                {
                    SoundPreview.Toggle(asset.Path);
                }

                buttons = buttons.Column(0, 2, 6f);
            }

            if (Widgets.Button(Ui.Id("asset.openGraph"), buttons, "Open Graph", ButtonStyle.Primary, icon: Icons.Graph)) _context.OpenGraph(asset.Path);
            y += 40f;

            try
            {
                Vertex.Graphs.Graph graph = Assets.LoadGraph(asset.Path);
                (string one, string several, _) = graph.Library?.VariableWords ?? ("variable", "variables", "");
                string Count(int n, string word, string words) => $"{n} {(n == 1 ? word : words)}";
                string variables = Count(graph.Variables.Count, one.ToLowerInvariant(), several.ToLowerInvariant());
                Ui.Text(new Rect(x, y, width, 20f), $"{Count(graph.Nodes.Count, "node", "nodes")}, {Count(graph.Links.Count, "link", "links")}, {variables}", Theme.TextDim);
                y += 26f;
            }
            catch (Exception exception)
            {
                Ui.Text(new Rect(x, y, width, 20f), $"Can't be read: {exception.Message}", Theme.Danger, size: Theme.SmallTextSize);
                y += 26f;
            }

            if (asset.Kind == AssetKind.ShaderGraph)
            {
                Shader? shader = null;
                try
                {
                    shader = Assets.LoadShader(asset.Path);
                }
                catch (Exception)
                {
                    // Said above, as the graph couldn't be read.
                }

                if (shader == null) return y;
                y = Note(WhereToUse(shader) + " Double-click to edit.", x, y, width) + 4f;
                return ShaderSummary(shader, x, y, width);
            }

            return Note(asset.Kind switch
            {
                AssetKind.VisualEffect => "Add a Visual Effect component to an object and choose this file to play it there. Double-click to edit.",
                AssetKind.AudioGraph => "Add an Audio Source component to an object and choose this file as its Audio Graph to play it there. Double-click to edit.",
                AssetKind.AnimationGraph => "Add an Animator to a character and choose this file as its Animation Graph: the game sets its parameters (animator.Set(\"Speed\", 4)) and it blends the animations to match. Double-click to edit.",
                AssetKind.BehaviorTree => "Add a Behavior Tree component to a character and choose this file as its Tree: it decides what the character does, each frame. A Nav Mesh Agent on it walks it where the tree says. Double-click to edit.",
                _ => "Add a Visual Script component to an object and choose this file to run it on the object. Double-click to edit."
            }, x, y, width);
        }

        private static int SlideKey(Component component) => Ui.Id(Ui.Id(RuntimeHelpers.GetHashCode(component), "card"), "slide");

        // Where the inspector's scrolled contents start this frame, for the cards' sliding.
        private float _scrollTop;

        private void MoveTo(Component component, int to)
        {
            GameObject gameObject = component.GameObject;
            int from = gameObject.Components.ToList().IndexOf(component);
            to = Math.Clamp(to, 0, gameObject.Components.Count - 1);
            if (from == to) return;

            _context.History.Do(new ChangeGroup($"Move {ComponentCatalog.DisplayName(component.GetType())}",
            [
                new RemoveComponent(gameObject, component),
                new AddComponentAt(gameObject, component, to)
            ]));
        }

        // ---------------------------------------------------------------- Prefab copies

        /// <summary>A bar over a prefab copy: which prefab, and buttons to save its changes to it or throw them away.</summary>
        private float PrefabBar(GameObject gameObject, Prefab prefab, float x, float y, float width)
        {
            var bar = new Rect(x - 4f, y, width + 8f, 34f);
            Ui.Rect(bar, Theme.Hex(0x6FA8FF).WithAlpha(0.12f), 6f);
            Ui.Outline(bar, Theme.Hex(0x6FA8FF).WithAlpha(0.3f), 6f);
            Icons.Prefab(new Vector2(bar.X + 16f, bar.Centre.Y), 14f, Theme.Hex(0x6FA8FF));

            Rect buttons = bar.Shrink(5f).TakeRight(MathF.Min(196f, bar.Width * 0.62f));
            Rect apply = buttons.Column(2, 3, 4f), revert = buttons.Column(1, 3, 4f), select = buttons.Column(0, 3, 4f);
            Ui.Text(new Rect(bar.X + 30f, bar.Y, buttons.X - bar.X - 34f, bar.Height), prefab.Name, Theme.Hex(0x8FBCFF));

            if (Widgets.Button(Ui.Id("prefab.open"), select, "Open", ButtonStyle.Subtle, $"Open {prefab.Name}.prefab in a tab of its own, to change it and every copy") &&
                File.Exists(prefab.Source))
            {
                _context.OpenPrefab(prefab.Source);
            }

            if (Widgets.Button(Ui.Id("prefab.revert"), revert, "Revert", ButtonStyle.Subtle, "Throw away this copy's changes: make it again from the prefab"))
            {
                _context.RevertPrefab(gameObject);
            }

            if (Widgets.Button(Ui.Id("prefab.apply"), apply, "Apply", ButtonStyle.Primary, "Save this copy's changes to the prefab, and update every other copy"))
            {
                _context.ApplyPrefab(gameObject);
            }

            return y + bar.Height + 10f;
        }

        // ---------------------------------------------------------------- UI rectangles

        private static readonly (string Name, Vector2 Min, Vector2 Max)[] _anchorPresets =
        [
            ("Top Left", new(0f, 0f), new(0f, 0f)), ("Top", new(0.5f, 0f), new(0.5f, 0f)), ("Top Right", new(1f, 0f), new(1f, 0f)),
            ("Left", new(0f, 0.5f), new(0f, 0.5f)), ("Middle", new(0.5f), new(0.5f)), ("Right", new(1f, 0.5f), new(1f, 0.5f)),
            ("Bottom Left", new(0f, 1f), new(0f, 1f)), ("Bottom", new(0.5f, 1f), new(0.5f, 1f)), ("Bottom Right", new(1f, 1f), new(1f, 1f)),
            ("Stretch Across Top", new(0f, 0f), new(1f, 0f)), ("Stretch Across Middle", new(0f, 0.5f), new(1f, 0.5f)), ("Stretch Across Bottom", new(0f, 1f), new(1f, 1f)),
            ("Stretch Down Left", new(0f, 0f), new(0f, 1f)), ("Stretch Down Middle", new(0.5f, 0f), new(0.5f, 1f)), ("Stretch Down Right", new(1f, 0f), new(1f, 1f)),
            ("Fill", new(0f, 0f), new(1f, 1f))
        ];

        /// <summary>
        /// A UI rectangle: where it keeps to in its parent (picked from a grid of the usual choices, which keeps it where it
        /// is on screen), then its position and size.
        /// </summary>
        private float DrawUIRect(UIRect rect, float x, float y, float width, IReadOnlyList<UIRect>? others = null)
        {
            int id = Ui.Id(RuntimeHelpers.GetHashCode(rect), "uirect");
            bool mixed = others != null && others.Any(o => o.AnchorMin != rect.AnchorMin || o.AnchorMax != rect.AnchorMax);
            PropertyGrid.Row(Ui.Id(id, "anchors"), x, y, width, "Keep To", "Which part of its parent it stays put against as the screen changes size", out Rect field, mixed);

            int current = Array.FindIndex(_anchorPresets, p => p.Min == rect.AnchorMin && p.Max == rect.AnchorMax);
            string[] names = [.. _anchorPresets.Select(p => p.Name), .. current < 0 ? new[] { "Custom" } : []];
            int shown = mixed ? -1 : current < 0 ? names.Length - 1 : current;
            if (Widgets.Dropdown(Ui.Id(id, "preset"), field, names, shown) is int picked && picked < _anchorPresets.Length)
            {
                (Vector2 min, Vector2 max) = (_anchorPresets[picked].Min, _anchorPresets[picked].Max);
                _context.History.Do(new ChangeGroup("Change Anchors", (others ?? []).Prepend(rect).SelectMany(r => AnchorChanges(r, min, max)).ToList()));
            }

            y += Theme.RowHeight + PropertyGrid.RowGap;
            return _grid.Draw(rect, x, y, width, others: others);
        }

        /// <summary>The changes to a UI rectangle's anchors (and pivot to match) that keep it where it is on the screen.</summary>
        private static IEnumerable<IUndoable> AnchorChanges(UIRect rect, Vector2 min, Vector2 max)
        {
            (Vector2 parentPosition, Vector2 parentSize) = UISystem.ParentRect(rect.GameObject);
            Vector2 screenPosition = rect.ScreenPosition, screenSize = rect.ScreenSize;
            Vector2 pivot = new(min.X == max.X ? min.X : 0.5f, min.Y == max.Y ? min.Y : 0.5f);

            var after = new UIRect { AnchorMin = min, AnchorMax = max, Pivot = pivot };
            (Vector2 position, Vector2 size) = after.PlacementFor(screenPosition, screenSize, parentPosition, parentSize);

            Type type = typeof(UIRect);
            return
            [
                new SetValue("Anchors", rect, type.GetProperty(nameof(UIRect.AnchorMin))!, rect.AnchorMin, min),
                new SetValue("Anchors", rect, type.GetProperty(nameof(UIRect.AnchorMax))!, rect.AnchorMax, max),
                new SetValue("Anchors", rect, type.GetProperty(nameof(UIRect.Pivot))!, rect.Pivot, pivot),
                new SetValue("Anchors", rect, type.GetProperty(nameof(UIRect.Position))!, rect.Position, position),
                new SetValue("Anchors", rect, type.GetProperty(nameof(UIRect.Size))!, rect.Size, size)
            ];
        }

        private List<MenuItem> ComponentMenu(Component component)
        {
            GameObject gameObject = component.GameObject;
            int index = gameObject.Components.ToList().IndexOf(component);
            return
            [
                new MenuItem("Move Up", () => Move(component, -1)) { Enabled = index > 0, Icon = (c, s, col) => Icons.Chevron(c, s, col, -90f) },
                new MenuItem("Move Down", () => Move(component, 1)) { Enabled = index < gameObject.Components.Count - 1, Icon = (c, s, col) => Icons.Chevron(c, s, col, 90f) },
                MenuItem.Separator,
                new MenuItem("Remove Component", () =>
                {
                    _context.History.Do(new RemoveComponent(gameObject, component));
                    _context.Notify($"Removed {ComponentCatalog.DisplayName(component.GetType())}");
                }) { Icon = Icons.Trash }
            ];
        }

        /// <summary>
        /// A transform's menu: putting its position, rotation or scale (or all three) back to where a new object starts,
        /// on each of <paramref name="transforms"/> (all the objects selected), as one change to undo.
        /// </summary>
        private List<MenuItem> TransformMenu(IReadOnlyList<Transform> transforms)
        {
            var position = typeof(Transform).GetProperty(nameof(Transform.Position))!;
            var rotation = typeof(Transform).GetProperty(nameof(Transform.Rotation))!;
            var scale = typeof(Transform).GetProperty(nameof(Transform.Scale))!;
            (System.Reflection.PropertyInfo Property, object Start)[] all = [(position, Vector3.Zero), (rotation, Quaternion.Identity), (scale, Vector3.One)];

            bool Differs((System.Reflection.PropertyInfo Property, object Start) value) => transforms.Any(t => !Equals(value.Property.GetValue(t), value.Start));

            MenuItem Reset(string name, params (System.Reflection.PropertyInfo Property, object Start)[] values) => new(name, () =>
            {
                var changes = new List<IUndoable>();
                foreach (Transform transform in transforms)
                {
                    foreach ((System.Reflection.PropertyInfo property, object start) in values)
                    {
                        object? before = property.GetValue(transform);
                        if (!Equals(before, start)) changes.Add(new SetValue(name, transform, property, before, start));
                    }
                }

                if (changes.Count > 0) _context.History.Do(new ChangeGroup(name, changes));
            })
            { Enabled = values.Any(Differs) };

            return
            [
                Reset("Reset Transform", all) with { Icon = Icons.Rotate },
                MenuItem.Separator,
                Reset("Reset Position", all[0]),
                Reset("Reset Rotation", all[1]),
                Reset("Reset Scale", all[2])
            ];
        }

        /// <summary>The menu of a component the selected objects all have: taking it off them all.</summary>
        private List<MenuItem> RemoveFromAllMenu(IReadOnlyList<Component> components) =>
        [
            new MenuItem($"Remove from All {components.Count}", () =>
            {
                string name = ComponentCatalog.DisplayName(components[0].GetType());
                _context.History.Do(new ChangeGroup($"Remove {name}", components.Select(c => (IUndoable)new RemoveComponent(c.GameObject, c)).ToList()));
                _context.Notify($"Removed {name} from {components.Count} objects");
            }) { Icon = Icons.Trash }
        ];

        private void Move(Component component, int by)
        {
            GameObject gameObject = component.GameObject;
            int from = gameObject.Components.ToList().IndexOf(component);
            int to = Math.Clamp(from + by, 0, gameObject.Components.Count - 1);
            if (from == to) return;

            _context.History.Do(new ChangeGroup(by < 0 ? "Move Component Up" : "Move Component Down",
            [
                new RemoveComponent(gameObject, component),
                new AddComponentAt(gameObject, component, to)
            ]));
        }

        /// <summary>Puts a component back in at a given place: the second half of moving it.</summary>
        private sealed class AddComponentAt(GameObject gameObject, Component component, int index) : IUndoable
        {
            public string Name => "Move Component";
            public void Redo() => gameObject.AttachComponent(component, index);
            public void Undo() => gameObject.DetachComponent(component);
        }

        // ---------------------------------------------------------------- Adding components

        private float AddComponentButton(IReadOnlyList<GameObject> gameObjects, float x, float y, float width)
        {
            int id = Ui.Id("addComponent");
            var button = new Rect(x + width * 0.15f, y, width * 0.7f, 30f);
            if (Widgets.Button(id, button, "Add Component", ButtonStyle.Normal, icon: Icons.Plus) && !Popup.IsOpen(id))
            {
                Popup.Open(id, button.Grow(0f) with { X = x, Width = width });
                _search = "";
                _highlighted = 0;
                TextInput.Focus(Ui.Id(id, "search"), selectAll: true);
            }

            Popup.Show(id, new Vector2(width, 320f), inner => AddComponentPopup(id, inner, gameObjects));
            return y + 30f + Theme.Padding;
        }

        private void AddComponentPopup(int id, Rect rect, IReadOnlyList<GameObject> gameObjects)
        {
            int searchId = Ui.Id(id, "search");

            // Read before the search box takes them: Escape closes the list, Enter adds what's highlighted.
            if (InputSystem.GetKeyDown(Key.Escape))
            {
                InputSystem.Consume(Key.Escape);
                Popup.Close();
                Ui.FocusId = 0;
                return;
            }

            bool enter = InputSystem.GetKeyDown(Key.Enter) || InputSystem.GetKeyDown(Key.KeypadEnter);
            if (enter) InputSystem.Consume(Key.Enter);
            Ui.KeepFocus(searchId);
            if (TextInput.Draw(searchId, rect.TakeTop(28f), ref _search, "Search components", live: true, icon: Icons.Search)) _highlighted = 0;

            string search = _search.Trim();
            List<ComponentType> matches = ComponentCatalog.All
                .Where(type => search.Length == 0 || type.Name.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                               type.Type.Name.Contains(search, StringComparison.OrdinalIgnoreCase))
                .ToList();

            // While typing in the search box, the arrows move through the list.
            bool canScript = _context.Project != null;
            int rows = matches.Count + (canScript ? 1 : 0);
            if (InputSystem.GetKeyDown(Key.Down)) _highlighted = Math.Min(_highlighted + 1, rows - 1);
            if (InputSystem.GetKeyDown(Key.Up)) _highlighted = Math.Max(_highlighted - 1, 0);

            Rect listRect = rect.CutTop(34f);
            int scrollId = Ui.Id(id, "list");
            var scroll = ScrollView.Begin(scrollId, listRect);
            float y = scroll.Top;
            string? category = null;
            const float rowHeight = 26f;
            float highlightY = -1f;

            for (int i = 0; i < matches.Count; i++)
            {
                ComponentType type = matches[i];
                if (search.Length == 0 && type.Category != category)
                {
                    category = type.Category;
                    Ui.Text(new Rect(listRect.X + 6f, y + 4f, listRect.Width, 20f), category.ToUpperInvariant(), Theme.TextFaint, size: 10.5f, bold: true);
                    y += 24f;
                }

                var row = new Rect(listRect.X, y, listRect.Width - 8f, rowHeight);
                Interaction interaction = Ui.Interact(Ui.Id(id, type.Type.FullName!), row);
                if (interaction.Hovered && Ui.MouseMovedLately) _highlighted = i;
                if (i == _highlighted) highlightY = y;

                if (interaction.Clicked || enter && i == _highlighted)
                {
                    Add(gameObjects, type);
                    Popup.Close();
                    Ui.FocusId = 0;
                }

                y += rowHeight;
            }

            // Last, a new script of the game's own: named what was searched for, if anything was.
            string scriptName = EditorContext.ClassName(search.Length > 0 ? search : "NewScript");
            float scriptY = y + 6f;
            if (canScript)
            {
                var row = new Rect(listRect.X, scriptY, listRect.Width - 8f, rowHeight);
                Interaction interaction = Ui.Interact(Ui.Id(id, "newScript"), row);
                if (interaction.Hovered && Ui.MouseMovedLately) _highlighted = matches.Count;
                if (_highlighted == matches.Count) highlightY = scriptY;
                if (interaction.Clicked || enter && _highlighted == matches.Count)
                {
                    Popup.Close();
                    Ui.FocusId = 0;
                    _context.CreateScriptFor(gameObjects, scriptName);
                }
            }

            if (highlightY >= 0f)
            {
                float slid = Ui.Smooth(Ui.Id(id, "highlight"), highlightY - scroll.Top, 30f) + scroll.Top;
                Ui.Rect(new Rect(listRect.X, slid, listRect.Width - 8f, rowHeight), Theme.Accent.WithAlpha(0.85f), 4f);
                ScrollView.Reveal(scrollId, highlightY - scroll.Top - 24f, highlightY - scroll.Top + rowHeight, listRect.Height);
            }

            // Text over the highlight, so it's drawn second.
            y = scroll.Top;
            category = null;
            for (int i = 0; i < matches.Count; i++)
            {
                ComponentType type = matches[i];
                if (search.Length == 0 && type.Category != category)
                {
                    category = type.Category;
                    y += 24f;
                }

                var row = new Rect(listRect.X, y, listRect.Width - 8f, rowHeight);
                bool lit = i == _highlighted;
                ComponentIcons.For(type.Type)(new Vector2(row.X + 18f, row.Centre.Y), 15f, lit ? Color.White : ComponentIcons.ColorFor(type.Type));
                Ui.Text(row.Shrink(10f, 0f) with { X = row.X + 34f, Width = row.Width - 44f }, type.Name, lit ? Color.White : Theme.Text);
                if (search.Length > 0) Ui.Text(row.Shrink(10f, 0f), type.Category, lit ? Color.White.WithAlpha(0.7f) : Theme.TextFaint, align: 1f, size: Theme.SmallTextSize);
                y += rowHeight;
            }

            if (canScript)
            {
                var row = new Rect(listRect.X, scriptY, listRect.Width - 8f, rowHeight);
                bool lit = _highlighted == matches.Count;
                Ui.Rect(new Rect(row.X + 6f, scriptY - 4f, row.Width - 12f, 1f), Theme.Border);
                Icons.Plus(new Vector2(row.X + 18f, row.Centre.Y), 12f, lit ? Color.White : Theme.TextDim);
                Ui.Text(row.Shrink(10f, 0f) with { X = row.X + 32f }, search.Length > 0 ? $"New script \"{scriptName}\"" : "New Script", lit ? Color.White : Theme.Text);
                Ui.Text(row.Shrink(10f, 0f), "C#", lit ? Color.White.WithAlpha(0.7f) : Theme.TextFaint, align: 1f, size: Theme.SmallTextSize);
                y = scriptY + rowHeight;
            }
            else if (matches.Count == 0)
            {
                Ui.Text(new Rect(listRect.X, listRect.Y + 10f, listRect.Width, 20f), "No components match", Theme.TextFaint, align: 0.5f);
            }

            scroll.End(y - scroll.Top);
        }

        /// <summary>Adds a new component of <paramref name="type"/> to each of the objects, as one change to undo.</summary>
        private void Add(IReadOnlyList<GameObject> gameObjects, ComponentType type)
        {
            var changes = new List<IUndoable>(gameObjects.Count);
            try
            {
                foreach (GameObject gameObject in gameObjects)
                {
                    var component = (Component)Activator.CreateInstance(type.Type)!;

                    // A new mesh renderer shows something straight away.
                    if (component is MeshRenderer renderer && renderer.Mesh == null) renderer.Mesh = Primitives.Cube;
                    changes.Add(new AddComponent(gameObject, component));
                }
            }
            catch (Exception exception)
            {
                _context.Notify($"Couldn't add {type.Name}: {(exception.InnerException ?? exception).Message}");
                return;
            }

            if (changes.Count == 1) _context.History.Do(changes[0]);
            else _context.History.Do(new ChangeGroup($"Add {type.Name}", changes));
            _context.Notify(changes.Count == 1 ? $"Added {type.Name}" : $"Added {type.Name} to {changes.Count} objects");
        }
    }
}
