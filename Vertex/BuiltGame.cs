using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

using Silk.NET.Core.Loader;

using Vertex.Rendering;

namespace Vertex
{
    /// <summary>How a game's window opens.</summary>
    public enum WindowMode
    {
        /// <summary>A window of its own size, on the desktop.</summary>
        Windowed,

        /// <summary>A window filling the screen but for the taskbar, with its frame.</summary>
        Maximized,

        /// <summary>The whole screen, without a frame (borderless, so Alt+Tab is instant).</summary>
        Fullscreen
    }

    /// <summary>
    /// What a built game is (its name and version) and how it opens: its window, its icon, the scene it starts in. The
    /// editor writes it beside the game's program when it builds it (game.json), from the project's settings; see
    /// <see cref="BuiltGame"/>.
    /// </summary>
    public sealed class PlayerSettings
    {
        public string Name { get; set; } = "Game";
        public string Company { get; set; } = "";
        public string Version { get; set; } = "0.1";

        /// <summary>The scene it starts in, inside the Assets folder ("Scenes/Main.scene"), for a game with no <see cref="Game"/> class of its own.</summary>
        public string StartScene { get; set; } = "";

        /// <summary>A picture in the Assets folder ("Icon.png") for the window's icon; empty for the engine's.</summary>
        public string Icon { get; set; } = "";

        public WindowMode WindowMode { get; set; } = WindowMode.Windowed;
        public int Width { get; set; } = 1280;
        public int Height { get; set; } = 720;
        public bool Resizable { get; set; } = true;
        public int PhysicsRate { get; set; } = 60;
        public int ShadowResolution { get; set; } = 2048;

        /// <summary>A debug build: see <see cref="Application.IsDebugBuild"/>.</summary>
        public bool DebugBuild { get; set; }

        /// <summary>The game's tags, layer names and which layers collide (see <see cref="Layers"/>).</summary>
        public TagsAndLayers TagsAndLayers { get; set; } = new();

        private static readonly JsonSerializerOptions _json = new()
        {
            WriteIndented = true,
            Converters = { new JsonStringEnumConverter() }
        };

        public string ToJson() => JsonSerializer.Serialize(this, _json);

        public static PlayerSettings FromJson(string json) => JsonSerializer.Deserialize<PlayerSettings>(json, _json) ?? new PlayerSettings();
    }

    /// <summary>
    /// Starts a game the editor has built (File › Build Game): its program does nothing but call <see cref="Run(string?)"/>. The
    /// game's settings come from game.json beside it, and its code (if it has any) from the game's own assembly.
    /// </summary>
    public static class BuiltGame
    {
        /// <summary>The settings file beside a built game's program.</summary>
        public const string SettingsFile = "game.json";

        /// <summary>
        /// Opens the game's window and runs it until it's closed. <paramref name="gameAssembly"/> names the game's code: its
        /// <see cref="Game"/> class, if it has one, runs; otherwise it opens in its start scene.
        /// </summary>
        public static void Run(string? gameAssembly) => Run(gameAssembly, null, null);

        /// <summary>
        /// As <see cref="Run(string?)"/>, for a build made for one tester: <paramref name="key"/> says who it's for and the
        /// last day it works, and <paramref name="keyCheck"/> is the half of the game's signing key that checks it (see
        /// <see cref="ProductKeys"/>). Past that day, or with the key changed, it says why it can't start instead.
        /// </summary>
        public static void Run(string? gameAssembly, string? key, string? keyCheck)
        {
            Application.BaseDirectory = AppContext.BaseDirectory;
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            FindPackedLibraries();
            OpenAssetPack(AppContext.BaseDirectory);

            string file = Path.Combine(AppContext.BaseDirectory, SettingsFile);
            PlayerSettings settings = File.Exists(file) ? PlayerSettings.FromJson(File.ReadAllText(file)) : new PlayerSettings();
            Run(settings, gameAssembly, key, keyCheck);
        }

        /// <summary>Runs a game with <paramref name="settings"/>, as <see cref="Run(string?)"/> does with its settings file.</summary>
        public static void Run(PlayerSettings settings, string? gameAssembly) => Run(settings, gameAssembly, null, null);

        /// <summary>Runs a game with <paramref name="settings"/>, as <see cref="Run(string?, string?, string?)"/> does with its settings file.</summary>
        public static void Run(PlayerSettings settings, string? gameAssembly, string? key, string? keyCheck)
        {
            Apply(settings);
            Game game = GameFor(settings, gameAssembly, key, keyCheck);
            VertexWindow window;
            try
            {
                window = new VertexWindow(game, settings);
            }
            catch (PlatformNotSupportedException problem)
            {
                Platform.ErrorBox.Show(settings.Name, problem.Message);
                return;
            }

            window.Renderer.ShadowResolution = Math.Clamp(settings.ShadowResolution, 256, 4096);
            window.Run();
        }

        /// <summary>The game to run: the game itself, unless the build has a key that doesn't let it start, when it's a screen saying why.</summary>
        internal static Game GameFor(PlayerSettings settings, string? gameAssembly, string? key, string? keyCheck)
        {
            if (key != null)
            {
                KeyProblem problem = ProductKeys.Use(key, keyCheck ?? "");
                if (problem != KeyProblem.None) return new CantStart(WhyNot(key, keyCheck ?? "", problem));
            }

            return CreateGame(settings, gameAssembly);
        }

        /// <summary>What a build whose key doesn't let it start tells its player.</summary>
        internal static string WhyNot(string key, string keyCheck, KeyProblem problem) =>
            problem == KeyProblem.Expired && ProductKeys.Read(key, keyCheck) is { Expires: { } last } made
                ? $"This test build of {Application.Name} was made for {made.Name} to play until {last:d MMMM yyyy}, and that's passed. Ask for a new one."
                : $"This test build of {Application.Name} has been changed or damaged, so it can't start. Ask for a new one.";

        /// <summary>What the settings say about the game as a whole: its name, whether it's a debug build, how often physics steps.</summary>
        internal static void Apply(PlayerSettings settings)
        {
            Application.Name = settings.Name;
            Application.Company = settings.Company;
            Application.Version = settings.Version;
            Application.IsDebugBuild = settings.DebugBuild;
            Debug.ShowLines = settings.DebugBuild;
            Time.FixedDeltaTime = 1f / Math.Clamp(settings.PhysicsRate, 10, 240);
            Layers.Use(settings.TagsAndLayers);
        }

        /// <summary>
        /// A game built with its assets packed (see <see cref="AssetPack"/>): its files are read from the pack, found where
        /// they would have been in its Assets folder.
        /// </summary>
        internal static void OpenAssetPack(string folder)
        {
            string pack = Path.Combine(folder, AssetPack.FileName);
            if (File.Exists(pack)) AssetFiles.Mount(AssetPack.Open(pack), Path.Combine(folder, "Assets"));
        }

        /// <summary>
        /// A built game is one program file with the native libraries (the window's, sound's, physics') packed in it, and
        /// .NET unpacks them to a folder of its own when it starts. .NET finds them there, but Silk.NET (the window, sound
        /// and models) looks for its libraries itself, beside the program: this tells it where they were unpacked to.
        /// </summary>
        internal static void FindPackedLibraries()
        {
            if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is not string list) return;
            string[] folders = list.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (folders.Length == 0 || PathResolver.Default is not DefaultPathResolver resolver) return;

            resolver.Resolvers.Insert(0, name => Platform.NativeLibraries.Names(name).SelectMany(file => folders.Select(folder => Path.Combine(folder, file))).Where(File.Exists));
        }

        /// <summary>The game's own <see cref="Game"/> class, or one that opens the start scene.</summary>
        internal static Game CreateGame(PlayerSettings settings, string? gameAssembly)
        {
            if (!string.IsNullOrEmpty(gameAssembly) && GameType(gameAssembly) is { } type) return (Game)Activator.CreateInstance(type)!;
            return new Game { StartScene = settings.StartScene };
        }

        private static Type? GameType(string gameAssembly)
        {
            Assembly assembly;
            try
            {
                assembly = Assembly.Load(gameAssembly);
            }
            catch (Exception exception)
            {
                Log.Error($"Couldn't load the game's code ({gameAssembly}): {exception.Message}");
                return null;
            }

            Type[] types;
            try
            {
                types = assembly.GetTypes();
            }
            catch (ReflectionTypeLoadException exception)
            {
                types = exception.Types.Where(t => t != null).ToArray()!;
            }

            return types.FirstOrDefault(t => t.IsSubclassOf(typeof(Game)) && !t.IsAbstract && t.GetConstructor(Type.EmptyTypes) != null);
        }
    }
}
