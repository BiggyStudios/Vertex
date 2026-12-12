using System.Numerics;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Editor.Inspection;
using Vertex.Editor.Panels;
using Vertex.Editor.Platform;
using Vertex.Input;
using Vertex.Rendering;
using Vertex.Rendering.Vulkan;
using Vertex.UI;

namespace Vertex.Editor
{
    /// <summary>What the editor can ask of the window it's in: its own title bar has the buttons, so it does the moving too.</summary>
    public interface IWindowControls
    {
        bool Maximized { get; }
        void Minimize();
        void ToggleMaximize();
        void Close();

        /// <summary>Starts moving the window with the mouse, until the button is let go.</summary>
        void BeginMove();

        /// <summary>Covers the whole screen the window is on (true), or puts it back as it was (false): for Fullscreen on Play.</summary>
        void SetFullscreen(bool fullscreen) { }
    }

    /// <summary>
    /// The whole editor window, drawn each frame: the title bar (menus, play controls, the window's own buttons), the
    /// outliner on the left, the scene with the assets under it in the middle, and the inspector on the right, with
    /// dividers between to resize them. Keyboard shortcuts are handled here.
    /// </summary>
    public sealed class EditorApp
    {
        private readonly Renderer? _renderer;
        private readonly IWindowControls? _window;
        private readonly OutlinerPanel _outliner;
        private readonly InspectorPanel _inspector;
        private readonly SceneViewPanel _sceneView;
        private readonly AssetsPanel _assets;

        private readonly List<(string Text, float At)> _notes = new();
        private float _fps;

        private const float _titleBarHeight = 40f;

        private static readonly string[] _menuNames = ["File", "Edit", "Create", "View", "Help"];

        public EditorContext Context { get; }

        /// <summary>The screen's scaling (1.25 at 125%), set by the window; the editor sizes itself by it.</summary>
        public float DisplayScale { get; set; } = 1f;

        /// <summary>How many pixels tall the screen the window is on is, set by the window: for <see cref="Preferences.AutoSize"/>. 0 if unknown.</summary>
        public float ScreenHeight { get; set; }

        /// <summary>
        /// How much bigger to make everything on a big, sharp screen the system doesn't scale up itself: a 1440-pixel-tall
        /// screen (1440p or ultrawide) at 100% gets 125%, a 4K one 150%. A screen the system already scales is left alone.
        /// </summary>
        public static float AutoScale(float displayScale, float screenHeight)
        {
            if (displayScale > 1.05f || screenHeight <= 0f) return 1f;
            return screenHeight >= 2000f ? 1.5f : screenHeight >= 1400f ? 1.25f : 1f;
        }

        /// <summary>Pixels per UI unit for the editor: the screen's scaling, the automatic size, and the size chosen.</summary>
        public float InterfaceScale => DisplayScale * (Context.Preferences.AutoSize ? AutoScale(DisplayScale, ScreenHeight) : 1f) * Context.Preferences.UiScale;

        /// <summary>Set by the window while it's being resized by an edge: the editor's controls leave the mouse alone.</summary>
        public bool InputBlocked { get; set; }

        /// <summary>A mouse pointer the window wants (resize arrows at its edges), over whatever the editor would show.</summary>
        public CursorShape? CursorOverride { get; set; }
        public SceneViewPanel SceneView => _sceneView;
        public InspectorPanel Inspector => _inspector;
        internal AnimationPanel Animation => _animation;
        internal AssetsPanel AssetsPanel => _assets;
        internal ProfilerPanel ProfilerPanel => _profiler;

        /// <summary>Where the panels are docked, as tabs round the scene view.</summary>
        public DockLayout Dock => _dock;

        private readonly DockLayout _dock;
        private readonly ConsolePanel _console;
        private readonly AnimationPanel _animation;
        private readonly LightingPanel _lighting;
        private readonly NavigationPanel _navigation;
        private readonly LocalizationPanel _localization;
        private readonly ProfilerPanel _profiler;

        /// <param name="renderer">For the title bar to say what's drawing; may be null in tests.</param>
        /// <param name="window">The window's controls, for the title bar's buttons; may be null in tests.</param>
        public EditorApp(Renderer? renderer = null, IWindowControls? window = null, Preferences? preferences = null)
        {
            _renderer = renderer;
            _window = window;
            Context = new EditorContext(preferences);
            _outliner = new OutlinerPanel(Context);
            _inspector = new InspectorPanel(Context);
            _sceneView = new SceneViewPanel(Context);
            _assets = new AssetsPanel(Context);
            _console = new ConsolePanel(Context);
            _animation = new AnimationPanel(Context);
            _lighting = new LightingPanel(Context);
            _navigation = new NavigationPanel(Context);
            _localization = new LocalizationPanel(Context);
            _profiler = new ProfilerPanel(Context);
            _dock = new DockLayout(Context.Preferences);
            _dock.Add(_outliner, DockArea.Left);
            _dock.Add(_inspector, DockArea.Right);
            _dock.Add(_assets, DockArea.Bottom);
            _dock.Add(_console, DockArea.Bottom);
            _dock.Add(_animation, DockArea.Bottom);
            _dock.Add(_lighting, DockArea.Right);
            _dock.Add(_navigation, DockArea.Right);
            _dock.Add(_localization, DockArea.Right);
            _dock.Add(_profiler, DockArea.Bottom);

            // Lighting opens beside the Inspector the first time, so its baking can be found.
            if (!Context.Preferences.LightingShown)
            {
                Context.Preferences.LightingShown = true;
                if (!_dock.IsOpen(_lighting.Title)) Context.Preferences.RightTabs.Add(_lighting.Title);
            }

            Context.LightingRequested += () => _dock.Show(_lighting.Title);
            Context.TagsAndLayersRequested += ShowTagsAndLayers;
            Context.AnimationOpenRequested += _ => _dock.Show(_animation.Title);
            Context.ConsoleRequested += () => _dock.Show(_console.Title);
            Context.Notified += text =>
            {
                // The same note again (a value that keeps failing to set) refreshes the one showing.
                if (_notes.Count > 0 && _notes[^1].Text == text)
                {
                    _notes[^1] = (text, Ui.Time - 0.2f);
                    return;
                }

                _notes.Add((text, Ui.Time));
                if (_notes.Count > 3) _notes.RemoveAt(0);
            };

            // The editor's own file browser offers the project and recent projects' folders first.
            FilePicker.Places = () =>
            {
                var places = new List<(string, string)>();
                if (Context.Project is { } project)
                {
                    places.Add((project.Name, project.Directory));
                    places.Add(("Assets", project.AssetsDirectory));
                }

                foreach (string recent in Context.Preferences.RecentProjects.Take(4))
                {
                    string? folder = Path.GetDirectoryName(recent);
                    if (folder != null && Directory.Exists(folder)) places.Add((Path.GetFileNameWithoutExtension(recent), folder));
                }

                return places;
            };
        }

        /// <summary>The pictures of the scene to draw this frame, before the window's 2D layer, and a thumbnail if one's waiting.</summary>
        public RenderView[] Views
        {
            get
            {
                RenderView[] views = _sceneView.Views;
                if (_renderer == null) return views;

                _thumbnails ??= new ThumbnailStage();
                return _thumbnails.Next() is { } thumbnail ? [.. views, thumbnail] : views;
            }
        }

        // Where materials' and models' thumbnails are drawn, once there's a renderer to draw them.
        private ThumbnailStage? _thumbnails;

        /// <summary>Draws the editor for this frame and does whatever was clicked or pressed. Canvas and input must be ready for the frame.</summary>
        public void Update(float deltaTime)
        {
            Preferences preferences = Context.Preferences;

            // The editor's own size; a game's UI in the game view sizes itself (see Canvas.BeginView).
            Canvas.FixedScale = InterfaceScale;

            // Ctrl+P and F11 are the editor's while playing, even with the game holding the keys.
            PlayKeys();

            // While the game has the keyboard and mouse, the editor's controls don't see them (see PlayMode).
            _sceneView.RouteInput();
            InputSystem.Muted = Context.Play.GameFocused || InputBlocked;

            Ui.BeginFrame(deltaTime);
            if (deltaTime > 0f) _fps = _fps <= 0f ? 1f / deltaTime : _fps + (1f / deltaTime - _fps) * MathF.Min(deltaTime * 2f, 1f);

            Context.Update();

            // Audio graphs being listened to move on while the game isn't running (it moves its own on as it runs).
            if (!Context.Play.Playing || Context.Play.Paused) Vertex.Audio.Sound.UpdatePlaybacks(deltaTime);
            if (_renderer != null) _renderer.ShadowResolution = Context.Project?.Settings.ShadowResolution ?? ShadowResolutionDefault;

            // Changes made while the mouse is held (a drag) count as one; letting go ends it.
            if (!Ui.MouseHeld()) Context.History.EndMerge();

            // Edits show without the scene running: new objects come in, deleted ones go.
            if (!Context.Play.Playing) Context.Scene.ApplyChanges();
            if (Context.Selection.Count == 1 && !Context.InScene(Context.Selection.Object!)) Context.Selection.Clear();
            else if (Context.Selection.Count > 1)
            {
                HashSet<GameObject> inScene = Context.Scene.GameObjects.ToHashSet();
                Context.Selection.RemoveWhere(o => o.IsDestroyed || !inScene.Contains(o));
            }

            var screen = new Rect(0f, 0f, Canvas.Width, Canvas.Height);
            Ui.Rect(screen, Theme.Background);

            // Fullscreen on Play: the window covers the screen, and the game's picture covers the window.
            bool fullscreen = Context.Play.Playing && Context.Play.Fullscreen;
            if (fullscreen != _fullscreen)
            {
                _fullscreen = fullscreen;
                _window?.SetFullscreen(fullscreen);
            }

            if (fullscreen)
            {
                _sceneView.Draw(screen, gameOnly: true);
            }
            else
            {
                Rect body = screen.CutTop(_titleBarHeight).Shrink(Theme.Gap).CutTop(0f);
                if (body.Width > 100f && body.Height > 100f) DrawBody(body, preferences);

                DrawTitleBar(screen.TakeTop(_titleBarHeight));
            }

            HandleShortcuts();
            DrawNotes(screen);

            // A drag that locked the cursor (a number box) can end anywhere: make sure it comes back.
            if (InputSystem.CursorLocked && !Context.Play.Playing && !Ui.MouseHeld() && !Ui.MouseHeld(MouseButton.Right) && !_sceneView.MovingCamera)
            {
                InputSystem.CursorLocked = false;
            }

            // An animation preview the Animation panel didn't draw this frame (it's hidden) puts the objects back.
            _animation.AfterFrame();

            if (CursorOverride is { } cursor) Ui.Cursor = cursor;
            Ui.EndFrame();
            InputSystem.Muted = false;
        }

        private bool _fullscreen;

        /// <summary>Whether the game fills the whole screen now (Fullscreen on Play).</summary>
        public bool ShowingFullscreen => _fullscreen;

        /// <summary>
        /// While playing, Ctrl+P stops and F11 switches between the game filling the screen and the editor, even while the
        /// game has the keyboard (otherwise a game filling the screen couldn't be stopped). The game doesn't see them.
        /// </summary>
        private void PlayKeys()
        {
            PlayMode play = Context.Play;
            if (!play.Playing) return;

            if (InputSystem.GetKeyDown(Key.F11))
            {
                play.Fullscreen = !play.Fullscreen;
                InputSystem.Consume(Key.F11);
            }

            bool ctrl = InputSystem.GetKey(Key.ControlLeft) || InputSystem.GetKey(Key.ControlRight);
            bool shift = InputSystem.GetKey(Key.ShiftLeft) || InputSystem.GetKey(Key.ShiftRight);
            if (play.GameFocused && ctrl && !shift && InputSystem.GetKeyDown(Key.P))
            {
                InputSystem.Consume(Key.P);
                play.Stop();
            }
        }

        private const int ShadowResolutionDefault = 2048;

        private void DrawBody(Rect body, Preferences preferences)
        {
            // The docks: left and right of everything, the bottom one under the scene view. Each takes at most two fifths;
            // on a small window they shrink rather than overlap. A dock with no tabs gives its room to the scene view.
            float maxSide = MathF.Max(body.Width * 0.4f, 120f);
            bool hasLeft = _dock.Has(DockArea.Left), hasRight = _dock.Has(DockArea.Right), hasBottom = _dock.Has(DockArea.Bottom);
            float left = hasLeft ? Math.Clamp(preferences.OutlinerWidth, MathF.Min(180f, maxSide), maxSide) : 0f;
            float right = hasRight ? Math.Clamp(preferences.InspectorWidth, MathF.Min(240f, maxSide), maxSide) : 0f;

            Rect leftRect = body.TakeLeft(left);
            Rect rightRect = body.TakeRight(right);
            Rect middle = body.CutLeft(left, left > 0f ? Theme.Gap : 0f).CutRight(right, right > 0f ? Theme.Gap : 0f);

            float maxBottom = MathF.Max(middle.Height - 200f, 100f);
            float bottom = hasBottom ? Math.Clamp(preferences.AssetsHeight, MathF.Min(120f, maxBottom), maxBottom) : 0f;
            Rect sceneRect = middle.CutBottom(bottom, bottom > 0f ? Theme.Gap : 0f);
            Rect bottomRect = middle.TakeBottom(bottom);

            _sceneView.Draw(sceneRect);
            if (hasBottom) _dock.Draw(DockArea.Bottom, bottomRect);
            if (hasLeft) _dock.Draw(DockArea.Left, leftRect);
            if (hasRight) _dock.Draw(DockArea.Right, rightRect);

            // Frames are only timed while the Profiler shows them.
            if (_profiler.ShownFrame != Ui.Frame) Profiler.Enabled = false;

            // Files dropped where no panel takes them: say where they go.
            if (Context.TakeDroppedFiles() != null) Context.Notify(Context.Assets == null ? "Open a project to bring files into it" : "Drop files on the Assets panel to bring them into the project");

            float value;
            if (hasLeft)
            {
                value = left;
                if (Widgets.Splitter(Ui.Id("split.left"), new Rect(leftRect.Right - 2f, body.Y, Theme.Gap + 4f, body.Height), ref value, 180f, maxSide)) preferences.OutlinerWidth = value;
            }

            if (hasRight)
            {
                value = right;
                if (Widgets.Splitter(Ui.Id("split.right"), new Rect(rightRect.X - Theme.Gap - 2f, body.Y, Theme.Gap + 4f, body.Height), ref value, 240f, maxSide, inverted: true))
                {
                    preferences.InspectorWidth = value;
                }
            }

            if (hasBottom)
            {
                value = bottom;
                if (Widgets.Splitter(Ui.Id("split.assets"), new Rect(middle.X, bottomRect.Y - Theme.Gap - 2f, middle.Width, Theme.Gap + 4f), ref value, 120f, maxBottom, vertical: true, inverted: true))
                {
                    preferences.AssetsHeight = value;
                }
            }

            _dock.UpdateDrag(body, middle);
        }

        // ---------------------------------------------------------------- The title bar

        private void DrawTitleBar(Rect bar)
        {
            // The whole bar moves the window, except where there's a control; double-click to maximise.
            int barId = Ui.Id("titlebar");
            Interaction drag = Ui.Interact(barId, bar);
            if (drag.DoubleClicked) _window?.ToggleMaximize();
            else if (drag.Pressed) _window?.BeginMove();

            // The mark.
            var mark = new Rect(bar.X + 12f, bar.Centre.Y - 11f, 22f, 22f);
            Ui.Rect(mark, Theme.Accent, 6f);
            Ui.Line(new Vector2(mark.X + 6.5f, mark.Y + 7f), new Vector2(mark.Centre.X, mark.Bottom - 6.5f), Color.White, 2f);
            Ui.Line(new Vector2(mark.Centre.X, mark.Bottom - 6.5f), new Vector2(mark.Right - 6.5f, mark.Y + 7f), Color.White, 2f);

            // The menus, which open by clicking and follow the mouse across while one's open.
            float x = mark.Right + 10f;
            for (int i = 0; i < _menuNames.Length; i++)
            {
                float width = Ui.TextWidth(_menuNames[i]) + 20f;
                var header = new Rect(x, bar.Y + 7f, width, bar.Height - 14f);
                int id = Ui.Id("menu." + _menuNames[i]);
                bool open = Menu.IsOpen(id);
                bool anotherOpen = !open && _menuNames.Any(name => Menu.IsOpen(Ui.Id("menu." + name)));

                Interaction interaction = Ui.Interact(id, header);
                if (interaction.Pressed && !open || anotherOpen && header.Contains(Ui.Mouse))
                {
                    Menu.Open(id, new Vector2(header.X, header.Bottom + 4f), MenuItems(_menuNames[i]));
                    open = true;
                }

                Color background = Ui.Smooth(id, open ? Theme.ControlHover : interaction.Hovered ? Theme.Control : Theme.Control.WithAlpha(0f), 24f);
                Ui.Rect(header, background, 5f);
                Ui.Text(header, _menuNames[i], open || interaction.Hovered ? Theme.Text : Theme.TextDim, align: 0.5f);
                x += width + 2f;
            }

            // Which project and scene, and whether it's saved.
            string scene = Context.SceneName + (Context.Dirty ? "  •" : "");
            string title = Context.Project != null ? $"{Context.Project.Name}  /  {scene}" : scene;
            Ui.Text(new Rect(x + 14f, bar.Y, 320f, bar.Height), title, Theme.TextFaint, size: Theme.SmallTextSize);

            DrawPlayControls(bar);

            // The window's own buttons.
            float buttonWidth = 46f;
            var close = new Rect(bar.Right - buttonWidth, bar.Y, buttonWidth, bar.Height);
            var maximize = close.Offset(new Vector2(-buttonWidth, 0f));
            var minimize = maximize.Offset(new Vector2(-buttonWidth, 0f));
            if (WindowButton(Ui.Id("window.min"), minimize, Icons.Minimize, danger: false)) _window?.Minimize();
            if (WindowButton(Ui.Id("window.max"), maximize, _window?.Maximized == true ? Icons.Restore : Icons.Maximize, danger: false)) _window?.ToggleMaximize();
            if (WindowButton(Ui.Id("window.close"), close, Icons.Close, danger: true)) RequestExit();

            // What's drawing, and how fast.
            string device = _renderer?.Backend switch
            {
                VulkanRenderBackend vulkan => $"Vulkan · {vulkan.DeviceName}",
                { } backend => backend.Name,
                null => ""
            };

            string status = _fps > 0f ? $"{device}   {_fps:0} fps" : device;
            Ui.Text(new Rect(bar.Centre.X + 90f, bar.Y, minimize.X - bar.Centre.X - 104f, bar.Height), status, Theme.TextFaint, align: 1f, size: Theme.SmallTextSize);
        }

        private static bool WindowButton(int id, Rect rect, Icon icon, bool danger)
        {
            Interaction interaction = Ui.Interact(id, rect);
            Color hover = danger ? Theme.Danger : Theme.ControlHover;
            Ui.Rect(rect, Ui.Smooth(id, interaction.Hovered ? hover : hover.WithAlpha(0f), 24f));
            icon(rect.Centre, 16f, interaction.Hovered && danger ? Color.White : Theme.TextDim);
            return interaction.Clicked;
        }

        private void DrawPlayControls(Rect bar)
        {
            PlayMode play = Context.Play;
            var pill = new Rect(bar.Centre.X - 52f, bar.Y + 6f, 104f, bar.Height - 12f);
            Ui.Rect(pill, Theme.Panel, 7f);
            Ui.Outline(pill, play.Playing ? Theme.Accent.WithAlpha(0.8f) : Theme.Border, 7f);

            bool busy = Context.Busy != null;
            Rect playButton = pill.Shrink(3f).Column(0, 3, 2f), pauseButton = pill.Shrink(3f).Column(1, 3, 2f), stopButton = pill.Shrink(3f).Column(2, 3, 2f);

            Ui.Opacity = busy ? 0.4f : 1f;
            if (Widgets.IconButton(Ui.Id("play.play"), playButton, Icons.Play, play.Playing ? "Stop (Ctrl+P)" : "Play (Ctrl+P)", selected: play.Playing,
                    color: play.Playing ? Theme.AccentText : Theme.Text) && !busy)
            {
                TogglePlay();
            }

            Ui.Opacity = play.Playing ? 1f : 0.4f;
            if (Widgets.IconButton(Ui.Id("play.pause"), pauseButton, Icons.Pause, "Pause (Ctrl+Shift+P)", selected: play.Paused) && play.Playing) play.Paused = !play.Paused;
            if (Widgets.IconButton(Ui.Id("play.stop"), stopButton, Icons.Stop, "Stop") && play.Playing) play.Stop();
            Ui.Opacity = 1f;

            // Beside them, whether playing fills the screen.
            Preferences preferences = Context.Preferences;
            var fullscreenButton = new Rect(pill.Right + 6f, pill.Y + 3f, pill.Height - 6f, pill.Height - 6f);
            if (Widgets.IconButton(Ui.Id("play.fullscreen"), fullscreenButton, Icons.Maximize,
                    preferences.FullscreenOnPlay ? "Fullscreen on Play: on (F11 switches while playing)" : "Fullscreen on Play: off", selected: preferences.FullscreenOnPlay))
            {
                preferences.FullscreenOnPlay = !preferences.FullscreenOnPlay;
                if (play.Playing) play.Fullscreen = preferences.FullscreenOnPlay;
            }
        }

        private void TogglePlay()
        {
            if (Context.Play.Playing) Context.Play.Stop();
            else Context.Play.Start();
        }

        // ---------------------------------------------------------------- Menus

        private List<MenuItem> MenuItems(string menu)
        {
            GameObject? selected = Context.Selection.Object;
            bool editing = !Context.Play.Playing;

            switch (menu)
            {
                case "File":
                {
                    var items = new List<MenuItem>
                    {
                        new("New Scene", () => ConfirmDiscard(Context.NewScene)) { Shortcut = "Ctrl+N" },
                        new("Open Scene…", OpenSceneDialog) { Shortcut = "Ctrl+O", Icon = Icons.Folder },
                        new("Save Scene", () => Context.SaveScene()) { Shortcut = "Ctrl+S", Enabled = editing },
                        new("Save Scene As…", () => Context.SaveScene(saveAs: true)) { Shortcut = "Ctrl+Shift+S", Enabled = editing },
                        MenuItem.Separator,
                        new("New Project…", () => ConfirmDiscard(Context.NewProject)),
                        new("Open Project…", () => ConfirmDiscard(() => OpenProjectDialog(Context)))
                    };

                    foreach (string recent in Context.Preferences.RecentProjects.Where(p => p != Context.Project?.FilePath).Take(4))
                    {
                        string path = recent;
                        items.Add(new MenuItem("    " + Path.GetFileNameWithoutExtension(path), () => ConfirmDiscard(() => Context.OpenProject(path))) { Enabled = File.Exists(path) });
                    }

                    items.Add(MenuItem.Separator);
                    items.Add(new MenuItem("Rebuild Game Code", Context.BuildGame) { Shortcut = "Ctrl+R", Enabled = Context.Project?.GameProjectFile != null && Context.Busy == null });
                    items.Add(new MenuItem("Build Game…", ShowBuildGame) { Shortcut = "Ctrl+Shift+B", Enabled = Context.Project != null, Icon = Icons.Package });
                    items.Add(new MenuItem("Tester Builds…", ShowTesterBuilds) { Enabled = Context.Project != null, Icon = Icons.UnlockKey });
                    items.Add(new MenuItem("Project Settings…", ShowProjectSettings) { Enabled = Context.Project != null });
                    items.Add(new MenuItem("Tags and Layers…", ShowTagsAndLayers) { Enabled = Context.Project != null });
                    items.Add(MenuItem.Separator);
                    items.Add(new MenuItem("Exit", RequestExit) { Shortcut = "Alt+F4" });
                    return items;
                }

                case "Edit":
                    return
                    [
                        new MenuItem(Context.History.NextUndo is { } undo ? $"Undo {undo}" : "Undo", Context.Undo) { Shortcut = "Ctrl+Z", Enabled = Context.History.CanUndo, Icon = Icons.Undo },
                        new MenuItem(Context.History.NextRedo is { } redo ? $"Redo {redo}" : "Redo", Context.Redo) { Shortcut = "Ctrl+Y", Enabled = Context.History.CanRedo, Icon = Icons.Redo },
                        MenuItem.Separator,
                        new MenuItem("Duplicate", Context.DuplicateSelected) { Shortcut = "Ctrl+D", Enabled = selected != null },
                        new MenuItem("Rename", () => Context.Rename(selected!)) { Shortcut = "F2", Enabled = selected != null },
                        new MenuItem("Delete", Context.DeleteSelected) { Shortcut = "Del", Enabled = selected != null, Icon = Icons.Trash },
                        new MenuItem("Select All", SelectAll) { Shortcut = "Ctrl+A", Enabled = editing },
                        new MenuItem("Frame Selected", _sceneView.FrameSelection) { Shortcut = "F", Enabled = selected != null },
                        MenuItem.Separator,
                        new MenuItem("Snapping…", ShowSnapping) { Icon = Icons.Magnet },
                        new MenuItem("Preferences…", ShowPreferences)
                    ];

                case "Create":
                    return CreateMenu.Items(Context, selected?.Transform.Parent);

                case "View":
                    return
                    [
                        new MenuItem("Outliner", () => _dock.Toggle("Outliner")) { Checked = _dock.IsOpen("Outliner") },
                        new MenuItem("Inspector", () => _dock.Toggle("Inspector")) { Checked = _dock.IsOpen("Inspector") },
                        new MenuItem("Assets", () => _dock.Toggle("Assets")) { Checked = _dock.IsOpen("Assets") },
                        new MenuItem("Console", () => _dock.Toggle("Console")) { Checked = _dock.IsOpen("Console"), Shortcut = "Ctrl+Shift+C" },
                        new MenuItem("Animation", () => _dock.Toggle("Animation")) { Checked = _dock.IsOpen("Animation") },
                        new MenuItem("Lighting", () => _dock.Toggle("Lighting")) { Checked = _dock.IsOpen("Lighting"), Icon = Icons.Light },
                        new MenuItem("Navigation", () => _dock.Toggle("Navigation")) { Checked = _dock.IsOpen("Navigation"), Icon = Icons.Route },
                        new MenuItem("Localization", () => _dock.Toggle("Localization")) { Checked = _dock.IsOpen("Localization"), Icon = Icons.Letter },
                        new MenuItem("Profiler", () => _dock.Toggle("Profiler")) { Checked = _dock.IsOpen("Profiler"), Icon = Icons.Profiler },
                        MenuItem.Separator,
                        new MenuItem("Grid", () => Context.Preferences.ShowGrid = !Context.Preferences.ShowGrid) { Checked = Context.Preferences.ShowGrid },
                        new MenuItem("Post Effects", () => Context.Preferences.ShowEffects = !Context.Preferences.ShowEffects) { Checked = Context.Preferences.ShowEffects },
                        MenuItem.Separator,
                        new MenuItem("Bigger Interface", () => ChangeSize(+0.1f)) { Shortcut = "Ctrl+=" },
                        new MenuItem("Smaller Interface", () => ChangeSize(-0.1f)) { Shortcut = "Ctrl+-" },
                        new MenuItem("Normal Interface Size", () => ChangeSize(0f)) { Shortcut = "Ctrl+0" },
                        new MenuItem("Size to Fit the Screen", () => Context.Preferences.AutoSize = !Context.Preferences.AutoSize) { Checked = Context.Preferences.AutoSize },
                        MenuItem.Separator,
                        new MenuItem("Reset Layout", ResetLayout)
                    ];

                default:
                    return
                    [
                        new MenuItem("Controls", ShowControls),
                        new MenuItem("About Vertex", () => Dialog.Message("About Vertex", "Vertex Editor\nA game engine in C#, drawn with Vulkan."))
                    ];
            }
        }

        /// <summary>Makes everything bigger or smaller by <paramref name="by"/> (0 puts it back to normal), and says how big it is now.</summary>
        private void ChangeSize(float by)
        {
            Preferences preferences = Context.Preferences;
            preferences.UiScale = by == 0f ? 1f : Math.Clamp(MathF.Round((preferences.UiScale + by) * 10f) / 10f, 0.6f, 2f);
            Context.Notify($"Interface size {MathF.Round(InterfaceScale / DisplayScale * 100f)}%");
        }

        private void ResetLayout()
        {
            var defaults = new Preferences();
            Context.Preferences.OutlinerWidth = defaults.OutlinerWidth;
            Context.Preferences.InspectorWidth = defaults.InspectorWidth;
            Context.Preferences.AssetsHeight = defaults.AssetsHeight;
            _dock.Reset();
        }

        public static void OpenProjectDialog(EditorContext context)
        {
            FilePicker.Open("Open Project: a .vertexproject, or a game's .csproj", context.Project?.Directory,
                ("Vertex projects and games", "*.vertexproject;*.csproj"), context.OpenProject);
        }

        private void OpenSceneDialog()
        {
            ConfirmDiscard(() =>
            {
                string? folder = Context.Project != null ? Path.Combine(Context.Project.AssetsDirectory, "Scenes") : null;
                FilePicker.Open("Open Scene", folder, ("Scenes", "*.scene"), Context.OpenScene);
            });
        }

        /// <summary>Runs <paramref name="then"/>, first asking to save the scene if it has unsaved changes.</summary>
        private void ConfirmDiscard(Action then)
        {
            if (!Context.Dirty)
            {
                then();
                return;
            }

            Dialog.Ask("Unsaved changes", $"Save the changes to {Context.SceneName} first?",
                ("Save", () =>
                {
                    if (Context.SaveScene(saved: then)) then();
                }),
                ("Don't Save", then),
                ("Cancel", () => { }));
        }

        /// <summary>Closes the editor, asking about unsaved changes first.</summary>
        public void RequestExit()
        {
            ConfirmDiscard(() =>
            {
                Context.Preferences.Save();
                _window?.Close();
            });
        }

        // ---------------------------------------------------------------- Dialogs

        private void ShowProjectSettings()
        {
            if (Context.Project is not { } project) return;

            var history = new UndoHistory();
            var grid = new PropertyGrid(history, Context.Notify, Context);
            Dialog.Show("Project Settings", new Vector2(600f, 620f), rect =>
            {
                Ui.Text(rect.TakeTop(20f), project.FilePath, Theme.TextFaint, size: Theme.SmallTextSize);
                Rect body = rect.CutTop(28f);
                var scroll = ScrollView.Begin(Ui.Id("projectSettings.scroll"), body);
                float end = grid.Draw(project.Settings, body.X, scroll.Top, body.Width - 10f);
                scroll.End(end - scroll.Top);
            }, closed: () =>
            {
                project.Save();
                Application.Name = project.Name;
                Application.Company = project.Settings.Company;
                Application.Version = project.Settings.Version;
                Context.Notify("Project settings saved");
            });
        }

        /// <summary>
        /// File › Tags and Layers: the project's own tags, the names of its layers, and which layers' colliders collide.
        /// Changes take effect at once (the editor uses <see cref="Layers"/> as the project has them) and are saved on closing.
        /// </summary>
        private void ShowTagsAndLayers()
        {
            if (Context.Project is not { } project) return;

            string newTag = "";
            Dialog.Show("Tags and Layers", new Vector2(640f, 660f), rect =>
            {
                var scroll = ScrollView.Begin(Ui.Id("tagsLayers.scroll"), rect);
                float x = rect.X, width = rect.Width - 12f, y = scroll.Top;
                bool changed = false;

                float Heading(string title, string note)
                {
                    Ui.Text(new Rect(x, y, width, 24f), title, Theme.Text, bold: true);
                    Ui.Text(new Rect(x, y + 24f, width, 20f), note, Theme.TextFaint, size: Theme.SmallTextSize);
                    return y + 52f;
                }

                // Tags: the built-in ones, then the game's own, each with a button to take it away; then a new one.
                y = Heading("Tags", "Untagged and Player are built in. Objects keep a tag that's taken away.");
                foreach (string tag in Tags.All.ToList())
                {
                    var row = new Rect(x, y, width, Theme.RowHeight);
                    bool builtIn = tag is Tags.Untagged or Tags.Player;
                    Ui.Text(row.CutRight(40f), tag, builtIn ? Theme.TextDim : Theme.Text);
                    if (!builtIn && Widgets.IconButton(Ui.Id(Ui.Id("tagsLayers.remove"), tag), row.TakeRight(32f), Icons.Trash, $"Take away {tag}"))
                    {
                        Tags.Remove(tag);
                        changed = true;
                    }

                    y += Theme.RowHeight + 4f;
                }

                var add = new Rect(x, y, width, Theme.RowHeight);
                TextInput.Draw(Ui.Id("tagsLayers.newTag"), add.CutRight(90f), ref newTag, "A new tag");
                if (Widgets.Button(Ui.Id("tagsLayers.addTag"), add.TakeRight(80f), "Add", ButtonStyle.Normal, "Add the tag") && newTag.Trim().Length > 0)
                {
                    Tags.Add(newTag);
                    newTag = "";
                    changed = true;
                }

                y += Theme.RowHeight + 24f;

                // Layers: 0 and 1 are built in; the rest are named here to be used.
                y = Heading("Layers", "Name a layer to use it. Cameras draw, raycasts hit and colliders collide by layer.");
                for (int layer = 0; layer < Layers.Count; layer++)
                {
                    var row = new Rect(x, y, width, Theme.RowHeight);
                    Ui.Text(row.TakeLeft(40f), layer.ToString(), Theme.TextFaint);
                    if (layer < 2)
                    {
                        Ui.Text(row.CutLeft(48f), Layers.NameOf(layer), Theme.TextDim);
                    }
                    else
                    {
                        string name = Layers.NameOf(layer);
                        if (TextInput.Draw(Ui.Id(Ui.Id("tagsLayers.layer"), layer), row.CutLeft(48f), ref name, "Unnamed", live: true))
                        {
                            Layers.SetName(layer, name);
                            changed = true;
                        }
                    }

                    y += Theme.RowHeight + 4f;
                }

                y += 20f;

                // Which named layers collide: each layer's row lights up the layers it collides with.
                y = Heading("Collisions", "Each layer's colliders collide with the layers lit up beside it (triggers too). Click to switch.");
                int[] named = Layers.Named().ToArray();
                foreach (int a in named)
                {
                    var row = new Rect(x, y, width, Theme.RowHeight);
                    Ui.Text(row.TakeLeft(130f), Layers.NameOf(a), Theme.Text);
                    Rect chips = row.CutLeft(138f);
                    for (int i = 0; i < named.Length; i++)
                    {
                        int b = named[i];
                        Rect chip = chips.Column(i, named.Length, 4f);
                        int chipId = Ui.Id(Ui.Id(Ui.Id("tagsLayers.collide"), a), b);
                        Interaction interaction = Ui.Interact(chipId, chip);
                        bool on = Layers.Collide(a, b);
                        Ui.Rect(chip, Ui.Smooth(chipId, on ? Theme.Accent : interaction.Hovered ? Theme.ControlHover : Theme.Control, 24f), Theme.ControlRadius);
                        Ui.Text(chip, Layers.NameOf(b), on ? Color.White : Theme.TextDim, align: 0.5f, size: Theme.SmallTextSize);
                        Ui.Tooltip(chipId, $"{Layers.NameOf(a)} and {Layers.NameOf(b)} {(on ? "collide" : "pass through each other")}");
                        if (interaction.Clicked)
                        {
                            Layers.SetCollide(a, b, !on);
                            changed = true;
                        }
                    }

                    y += Theme.RowHeight + 4f;
                }

                scroll.End(y - scroll.Top);
                if (changed) project.Settings.TagsAndLayers = Layers.Current();
            }, closed: () =>
            {
                project.Settings.TagsAndLayers = Layers.Current();
                project.Save();
                Context.Notify("Tags and layers saved");
            });
        }

        /// <summary>
        /// File › Build Game: what's built (the game's name, version and icon, and where it starts), for which systems,
        /// into which folder; then a Build button, and what the last build made.
        /// </summary>
        private void ShowBuildGame()
        {
            if (Context.Project is not { } project) return;

            Dialog.Show("Build Game", new Vector2(600f, 600f), rect =>
            {
                ProjectSettings settings = project.Settings;
                float y = rect.Y;

                // The game: its icon, name and version, with a way to change them.
                var picture = new Rect(rect.X, y, 64f, 64f);
                string iconPath = settings.Icon.Length > 0 ? Path.Combine(project.AssetsDirectory, settings.Icon) : "";
                if (iconPath.Length > 0 && File.Exists(iconPath) && Thumbnails.Get(iconPath) is { } icon)
                {
                    Canvas.DrawImage(icon, picture.Position, picture.Size, Vector2.Zero, Vector2.One, Ui.Fade(Color.White), 10f);
                }
                else
                {
                    Ui.Rect(picture, Theme.Field, 10f);
                    Icons.Package(picture.Centre, 34f, Theme.TextFaint);
                }

                Ui.Text(new Rect(picture.Right + 14f, y + 6f, rect.Width - 240f, 24f), project.Name, Theme.Text, bold: true);
                string details = settings.Company.Trim().Length > 0 ? $"Version {settings.Version}  ·  {settings.Company}" : $"Version {settings.Version}";
                Ui.Text(new Rect(picture.Right + 14f, y + 32f, rect.Width - 240f, 20f), details, Theme.TextDim, size: Theme.SmallTextSize);
                if (Widgets.Button(Ui.Id("build.settings"), new Rect(rect.Right - 150f, y + 16f, 150f, 30f), "Project Settings…", ButtonStyle.Subtle,
                        "The game's name, version, icon, window and start scene"))
                {
                    ShowProjectSettings();
                    return;
                }

                y += 84f;

                // Where it starts.
                Ui.Text(new Rect(rect.X, y, 110f, 24f), "Starts in", Theme.TextDim);
                string? problem = GameBuilder.Problem(project);
                string starts = problem ?? (settings.StartupScene.Length > 0 ? Path.GetFileNameWithoutExtension(settings.StartupScene)
                    : "What the game's code builds");
                Ui.Text(new Rect(rect.X + 120f, y, rect.Width - 120f, 24f), problem != null ? "Nowhere yet: choose a Startup Scene in Project Settings" : starts,
                    problem != null ? Theme.Warning : Theme.Text);
                y += 36f;

                // For which systems.
                Ui.Text(new Rect(rect.X, y, 110f, 24f), "Build for", Theme.TextDim);
                float x = rect.X + 120f;
                void Platform(string label, bool value, Action<bool> set, string tooltip)
                {
                    bool on = value;
                    if (Widgets.Checkbox(Ui.Id(Ui.Id("build.platform"), label), new Rect(x, y + 3f, 18f, 18f), ref on, tooltip)) set(on);
                    x += 26f;
                    x += Ui.Text(label, new Vector2(x, y + 3f), Theme.Text) + 24f;
                }

                Platform("Windows", settings.BuildWindows, on => settings.BuildWindows = on, "A folder with the game's .exe, for 64-bit Windows 10 and 11");
                Platform("Linux", settings.BuildLinux, on => settings.BuildLinux = on, "A folder with the game's program, for 64-bit Linux");
                Platform("macOS", settings.BuildMac, on => settings.BuildMac = on, "A .app for Macs with Apple Silicon. Built anywhere but a Mac, it has to be signed on one before it opens");
                y += 36f;

                // A build for testing, or for players.
                Ui.Text(new Rect(rect.X, y, 110f, 24f), "Kind", Theme.TextDim);
                bool debug = settings.DebugBuild;
                const string debugTip = "For testing: F3 shows the frame rate and frame times, the console opens with the key left of 1, "
                    + "and the game's code is built for debugging, with the line each error was on. Leave it off for builds to give players";
                if (Widgets.Checkbox(Ui.Id("build.debug"), new Rect(rect.X + 120f, y + 3f, 18f, 18f), ref debug, debugTip)) settings.DebugBuild = debug;
                float after = rect.X + 146f + Ui.Text("Debug Build", new Vector2(rect.X + 146f, y + 3f), Theme.Text) + 14f;
                Ui.Text(new Rect(after, y + 3f, rect.Right - after, 20f), debug ? "F3 frame times, the console, errors with lines" : "For players",
                    Theme.TextFaint, size: Theme.SmallTextSize);
                y += 36f;

                // Packed, or a folder players can look through.
                Ui.Text(new Rect(rect.X, y, 110f, 24f), "Assets", Theme.TextDim);
                bool asFolder = settings.AssetsAsFolder;
                const string folderTip = "Puts the assets in an Assets folder beside the game, for players to look through and change (for mods). "
                    + "Left off, they're packed into one file, so they can't easily be opened or copied out";
                if (Widgets.Checkbox(Ui.Id("build.assetsFolder"), new Rect(rect.X + 120f, y + 3f, 18f, 18f), ref asFolder, folderTip)) settings.AssetsAsFolder = asFolder;
                after = rect.X + 146f + Ui.Text("As a Folder", new Vector2(rect.X + 146f, y + 3f), Theme.Text) + 14f;
                Ui.Text(new Rect(after, y + 3f, rect.Right - after, 20f), asFolder ? "Anyone can open and copy them" : "Packed into one file, not easily taken out",
                    Theme.TextFaint, size: Theme.SmallTextSize);
                y += 36f;

                // For everyone, or for one tester with a key in it saying who and until when.
                Ui.Text(new Rect(rect.X, y, 110f, 24f), "Who for", Theme.TextDim);
                bool tester = settings.TesterBuild;
                const string testerTip = "A build for one person to test: who it's for and the last day it works are signed into its program, "
                    + "and it won't start after that day. Nobody types a key. The builds made are listed in File › Tester Builds";
                if (Widgets.Checkbox(Ui.Id("build.tester"), new Rect(rect.X + 120f, y + 3f, 18f, 18f), ref tester, testerTip)) settings.TesterBuild = tester;
                after = rect.X + 146f + Ui.Text("One Tester", new Vector2(rect.X + 146f, y + 3f), Theme.Text) + 14f;
                string whoNote;
                if (tester)
                {
                    string testerName = settings.TesterName;
                    if (TextInput.Draw(Ui.Id("build.testerName"), new Rect(after, y, rect.Right - after - 150f, 26f), ref testerName, "Their name", live: true))
                    {
                        settings.TesterName = testerName;
                    }

                    Ui.Tooltip(Ui.Id("build.testerName"), "Who it's for: the game can show it, and File › Tester Builds lists who has which");
                    int length = Array.FindIndex(_testerLengths, l => l.Days == settings.TesterDays);
                    if (Widgets.Dropdown(Ui.Id("build.testerDays"), new Rect(rect.Right - 140f, y, 140f, 26f), _testerLengths.Select(l => l.Label).ToList(), length,
                            "How long it works for, from the day it's built") is { } picked)
                    {
                        settings.TesterDays = _testerLengths[picked].Days;
                    }

                    string who = settings.TesterName.Trim().Length > 0 ? GameBuilder.FileName(settings.TesterName) : "(their name)";
                    whoNote = settings.TesterDays > 0
                        ? $"Into Testers/{who} in the build folder. It won't start after {DateTime.Now.AddDays(settings.TesterDays):d MMM yyyy}"
                        : $"Into Testers/{who} in the build folder. It works for as long as it's kept";
                }
                else
                {
                    whoNote = "Anyone with the build can play it";
                }

                Ui.Text(new Rect(rect.X + 120f, y + 30f, rect.Width - 120f, 18f), whoNote, Theme.TextFaint, size: Theme.SmallTextSize);
                y += 58f;

                // Into which folder.
                Ui.Text(new Rect(rect.X, y, 110f, 26f), "Into", Theme.TextDim);
                string folder = settings.BuildFolder;
                if (TextInput.Draw(Ui.Id("build.folder"), new Rect(rect.X + 120f, y, rect.Width - 120f - 96f, 26f), ref folder, "Builds") && folder.Trim().Length > 0)
                {
                    settings.BuildFolder = folder.Trim();
                }

                Ui.Tooltip(Ui.Id("build.folder"), "Where builds go, from the project's folder: each system in a folder of its own inside it");
                string root = Path.GetFullPath(Path.Combine(project.Directory, settings.BuildFolder));
                if (Widgets.Button(Ui.Id("build.open"), new Rect(rect.Right - 88f, y, 88f, 26f), "Show", ButtonStyle.Subtle, "Show the build folder", Icons.Folder))
                {
                    Directory.CreateDirectory(root);
                    NativeDialogs.ShowInFolder(root);
                }

                y += 40f;
                Ui.Text(new Rect(rect.X, y, rect.Width, 18f), "The first build for each system downloads its .NET runtime, so it takes a minute or two.", Theme.TextFaint, size: Theme.SmallTextSize);
                y += 30f;

                // What the last build made.
                foreach ((BuildPlatform platform, GameBuilder.Result result) in Context.LastGameBuild)
                {
                    string system = GameBuilder.FolderNameOf(platform);
                    Ui.Text(new Rect(rect.X, y, rect.Width - 100f, 22f), result.Built ? $"Built for {system}" : $"Didn't build for {system}: what went wrong is in the Console",
                        result.Built ? Theme.Hex(0x4FBF7A) : Theme.Danger);
                    if (result.Built && Widgets.Button(Ui.Id(Ui.Id("build.show"), system), new Rect(rect.Right - 88f, y - 2f, 88f, 26f), "Show", ButtonStyle.Subtle, $"Show the {system} build", Icons.Folder))
                    {
                        NativeDialogs.ShowInFolder(result.Folder);
                    }

                    y += 28f;
                    foreach (string note in result.Notes)
                    {
                        foreach (string line in Ui.Wrap(note, rect.Width - 12f, Theme.SmallTextSize))
                        {
                            Ui.Text(new Rect(rect.X + 12f, y, rect.Width - 12f, 16f), line, Theme.TextFaint, size: Theme.SmallTextSize);
                            y += 16f;
                        }
                    }
                }

                // Build, or what it's doing.
                Rect bottom = rect.TakeBottom(34f);
                var chosen = new List<BuildPlatform>();
                if (settings.BuildWindows) chosen.Add(BuildPlatform.Windows);
                if (settings.BuildLinux) chosen.Add(BuildPlatform.Linux);
                if (settings.BuildMac) chosen.Add(BuildPlatform.Mac);

                if (Context.BuildingGame)
                {
                    Ui.Text(bottom, Context.Busy ?? "Building…", Theme.TextDim);
                }
                else if (Widgets.Button(Ui.Id("build.go"), bottom.TakeRight(150f), chosen.Count > 1 ? $"Build ({chosen.Count})" : "Build", ButtonStyle.Primary,
                             chosen.Count == 0 ? "Choose a system to build for" : null, Icons.Package) && chosen.Count > 0 && problem == null)
                {
                    Context.BuildForPlayers(chosen);
                }
            }, closed: project.Save);
        }

        private static readonly (string Label, int Days)[] _testerLengths =
            [("For a week", 7), ("For two weeks", 14), ("For a month", 30), ("For three months", 91), ("With no end", 0)];

        /// <summary>
        /// File › Tester Builds: the builds made for one tester each (Build Game › One Tester), newest first: who for, when,
        /// and till when, and where the signing key that made them is kept.
        /// </summary>
        private void ShowTesterBuilds()
        {
            if (Context.Project is not { } project) return;

            List<IssuedKey> issued = TesterKeys.Issued(project.Settings);
            Dialog.Show("Tester Builds", new Vector2(600f, 480f), rect =>
            {
                ProjectSettings settings = project.Settings;
                float y = rect.Y;
                foreach (string line in Ui.Wrap("A tester build is made for one person, with who it's for and the last day it works signed into its program: "
                                                + "after that day it won't start. Make one in Build Game, with Who For: One Tester.", rect.Width))
                {
                    Ui.Text(new Rect(rect.X, y, rect.Width, 18f), line, Theme.TextDim);
                    y += 18f;
                }

                y += 14f;
                Rect bottom = rect.TakeBottom(30f);
                var list = new Rect(rect.X, y, rect.Width, bottom.Y - 10f - y);
                if (issued.Count == 0)
                {
                    Ui.Text(new Rect(list.X, list.Y, list.Width, 22f), "None made yet", Theme.TextFaint);
                }

                var scroll = ScrollView.Begin(Ui.Id("testers.list"), list);
                float rowY = scroll.Top;
                DateOnly today = DateOnly.FromDateTime(DateTime.Now);
                foreach (IssuedKey key in issued)
                {
                    bool ran = key.Expires is { } last && today > last;
                    Ui.Text(new Rect(list.X, rowY + 4f, 40f, 20f), $"#{key.Number}", Theme.TextFaint, size: Theme.SmallTextSize);
                    Ui.Text(new Rect(list.X + 42f, rowY + 3f, 200f, 20f), key.Name.Length > 0 ? key.Name : "No name", ran ? Theme.TextFaint : Theme.Text);
                    string about = key.Expires is { } end
                        ? (ran ? $"Made {key.Made:d MMM yyyy}, ran out {end:d MMM yyyy}" : $"Made {key.Made:d MMM yyyy}, works to {end:d MMM yyyy}")
                        : $"Made {key.Made:d MMM yyyy}, with no end";
                    Ui.Text(new Rect(list.X + 250f, rowY + 4f, list.Width - 260f, 20f), about, Theme.TextFaint, size: Theme.SmallTextSize);
                    rowY += 28f;
                }

                scroll.End(rowY - scroll.Top);

                // Where the signing key is.
                if (settings.KeyCheck.Length > 0)
                {
                    Ui.Text(new Rect(bottom.X, bottom.Y + 6f, bottom.Width - 100f, 18f), "Their signing key is kept on this computer, never in the project.",
                        Theme.TextFaint, size: Theme.SmallTextSize);
                    if (Widgets.Button(Ui.Id("testers.show"), bottom.TakeRight(88f), "Show", ButtonStyle.Subtle, "Show the signing key's folder", Icons.Folder))
                    {
                        NativeDialogs.ShowInFolder(TesterKeys.FolderFor(settings));
                    }
                }
            });
        }

        private void ShowPreferences()
        {
            var grid = new PropertyGrid(new UndoHistory(), Context.Notify);
            Dialog.Show("Preferences", new Vector2(520f, 420f), rect =>
            {
                var scroll = ScrollView.Begin(Ui.Id("preferences.scroll"), rect);
                float end = grid.Draw(Context.Preferences, rect.X, scroll.Top, rect.Width - 10f);
                scroll.End(end - scroll.Top);
            }, closed: Context.Preferences.Save);
        }

        private void ShowSnapping()
        {
            var grid = new PropertyGrid(new UndoHistory(), Context.Notify);
            Dialog.Show("Snapping", new Vector2(460f, 230f), rect =>
            {
                grid.Draw(Context.Snap, rect.X, rect.Y, rect.Width);
                Ui.Text(rect.TakeBottom(20f), "Hold Ctrl while dragging a handle for the opposite.", Theme.TextFaint, size: Theme.SmallTextSize);
            }, closed: Context.Preferences.Save);
        }

        private static void ShowControls()
        {
            (string Keys, string What)[] rows =
            [
                ("Right mouse + WASD, Q, E", "Look around and fly (Shift for faster, wheel sets speed)"),
                ("Alt + left mouse", "Orbit round what you're looking at"),
                ("Middle mouse", "Pan"),
                ("Mouse wheel", "Zoom"),
                ("F", "Frame the selection"),
                ("W, E, R", "Move, rotate, scale"),
                ("Ctrl while dragging", "Snap (or not, if snapping's on)"),
                ("Ctrl+D, F2, Del", "Duplicate, rename, delete"),
                ("Ctrl+Z, Ctrl+Y", "Undo, redo"),
                ("Ctrl+P", "Play and stop"),
                ("Esc", "While playing: show the cursor; click the game to hide it"),
                ("Shift+F1", "While playing: give the mouse back to the editor")
            ];

            Dialog.Show("Controls", new Vector2(560f, 64f + rows.Length * 26f), rect =>
            {
                float y = rect.Y;
                foreach ((string keys, string what) in rows)
                {
                    Ui.Text(new Rect(rect.X, y, 190f, 24f), keys, Theme.AccentText);
                    Ui.Text(new Rect(rect.X + 200f, y, rect.Width - 200f, 24f), what, Theme.Text);
                    y += 26f;
                }
            });
        }

        // ---------------------------------------------------------------- Keys

        /// <summary>Selects every object in the scene.</summary>
        private void SelectAll()
        {
            if (Context.Play.Playing) return;
            Context.Selection.Select(Context.Scene.GameObjects);
        }

        private void HandleShortcuts()
        {
            if (Context.Play.GameFocused || Dialog.IsOpen || Ui.KeyboardTaken || Menu.IsAnyOpen || _sceneView.Looking) return;

            bool ctrl = InputSystem.GetKey(Key.ControlLeft) || InputSystem.GetKey(Key.ControlRight);
            bool shift = InputSystem.GetKey(Key.ShiftLeft) || InputSystem.GetKey(Key.ShiftRight);
            GameObject? selected = Context.Selection.Object;

            if (ctrl)
            {
                if (InputSystem.GetKeyDown(Key.Z))
                {
                    if (shift) Context.Redo();
                    else Context.Undo();
                }

                if (InputSystem.GetKeyDown(Key.Y)) Context.Redo();
                if (InputSystem.GetKeyDown(Key.S)) Context.SaveScene(saveAs: shift);
                if (InputSystem.GetKeyDown(Key.O)) OpenSceneDialog();
                if (InputSystem.GetKeyDown(Key.N)) ConfirmDiscard(Context.NewScene);
                if (InputSystem.GetKeyDown(Key.D) && selected != null) Context.DuplicateSelected();
                if (InputSystem.GetKeyDown(Key.A)) SelectAll();
                if (InputSystem.GetKeyDown(Key.R)) Context.BuildGame();
                if (shift && InputSystem.GetKeyDown(Key.B) && Context.Project != null) ShowBuildGame();
                if (InputSystem.GetKeyDown(Key.Equal) || InputSystem.GetKeyDown(Key.KeypadAdd)) ChangeSize(+0.1f);
                if (InputSystem.GetKeyDown(Key.Minus) || InputSystem.GetKeyDown(Key.KeypadSubtract)) ChangeSize(-0.1f);
                if (InputSystem.GetKeyDown(Key.Number0) || InputSystem.GetKeyDown(Key.Keypad0)) ChangeSize(0f);
                if (shift && InputSystem.GetKeyDown(Key.C)) _dock.Toggle("Console");
                if (InputSystem.GetKeyDown(Key.P))
                {
                    if (shift && Context.Play.Playing) Context.Play.Paused = !Context.Play.Paused;
                    else TogglePlay();
                }

                return;
            }

            // Picking a handle puts down a terrain or tilemap tool, so the handles show again.
            if (InputSystem.GetKeyDown(Key.W)) (Context.Tool, Context.TerrainTools.Tool, Context.TilemapTools.Tool) = (TransformTool.Move, SceneEditing.TerrainTool.None, SceneEditing.TilemapTool.None);
            if (InputSystem.GetKeyDown(Key.E)) (Context.Tool, Context.TerrainTools.Tool, Context.TilemapTools.Tool) = (TransformTool.Rotate, SceneEditing.TerrainTool.None, SceneEditing.TilemapTool.None);
            if (InputSystem.GetKeyDown(Key.R)) (Context.Tool, Context.TerrainTools.Tool, Context.TilemapTools.Tool) = (TransformTool.Scale, SceneEditing.TerrainTool.None, SceneEditing.TilemapTool.None);
            if (InputSystem.GetKeyDown(Key.F)) _sceneView.FrameSelection();
            if (InputSystem.GetKeyDown(Key.F2) && selected != null) Context.Rename(selected);
            // A picked spline knot goes first: Delete takes it away, Escape puts it down.
            if ((InputSystem.GetKeyDown(Key.Delete) || InputSystem.GetKeyDown(Key.Backspace)) && selected != null && !Context.SplineTools.DeletePicked(selected, Context.History)) Context.DeleteSelected();
            if (InputSystem.GetKeyDown(Key.Escape))
            {
                if (Context.SplineTools.PickedOn(selected)) Context.SplineTools.Drop();
                else Context.Selection.Clear();
            }
        }

        /// <summary>Short notes along the bottom ("Undo Move Cube"), which rise in and fade away.</summary>
        private void DrawNotes(Rect screen)
        {
            _notes.RemoveAll(note => Ui.Time - note.At > 2.6f);
            float y = screen.Bottom - 24f;
            for (int i = _notes.Count - 1; i >= 0; i--)
            {
                (string text, float at) = _notes[i];
                float age = Ui.Time - at;
                float shown = Ui.EaseOut(age / 0.2f) * (1f - Math.Clamp((age - 2.2f) / 0.4f, 0f, 1f));

                string fitted = Ui.Fit(text, MathF.Min(640f, screen.Width - 80f));
                float width = Ui.TextWidth(fitted) + 32f;
                var note = new Rect(screen.Centre.X - width * 0.5f, y - 32f + (1f - shown) * 10f, width, 32f);
                Ui.Opacity = shown;
                Ui.Shadow(note, 16f, 16f, 0.6f);
                Ui.Rect(note, Theme.Popup, 16f);
                Ui.Outline(note, Theme.BorderStrong, 16f);
                Ui.Text(note, fitted, Theme.Text, align: 0.5f);
                Ui.Opacity = 1f;
                y -= 38f * shown;
            }
        }
    }
}
