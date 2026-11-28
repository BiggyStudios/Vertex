using System.Numerics;

using Vertex.Editor.Editing;
using Vertex.Editor.Gui;
using Vertex.Input;

namespace Vertex.Editor.Tests
{
    /// <summary>Builds for one tester: their key, made with a signing key kept on this computer, put in the build's program.</summary>
    public class TesterKeysTests : EditorTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexSigningTest" + Guid.NewGuid().ToString("N"));
        private readonly string _before = TesterKeys.Folder;

        public TesterKeysTests() => TesterKeys.Folder = _folder;

        public override void Dispose()
        {
            base.Dispose();
            Dialog.Close();
            TesterKeys.Folder = _before;
            if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
        }

        [Fact]
        public void Keys_are_made_in_turn_with_a_signing_key_made_the_first_time_and_kept_off_the_project()
        {
            var settings = new ProjectSettings { Name = "Test Game", TesterBuild = true, TesterName = "Sam", TesterDays = 14 };
            Assert.Empty(settings.KeyCheck);

            IssuedKey sam = TesterKeys.MakeForBuild(settings);
            Assert.NotEmpty(settings.KeyCheck);
            Assert.NotNull(TesterKeys.SecretFor(settings));
            Assert.StartsWith(_folder, TesterKeys.FolderFor(settings));
            Assert.Equal(DateOnly.FromDateTime(DateTime.Now).AddDays(14), sam.Expires);

            IssuedKey alex = TesterKeys.Make(settings, "  Alex ", null);
            Assert.Equal((1, 2), (sam.Number, alex.Number));
            Assert.Equal("Alex", alex.Name);
            Assert.Equal([2, 1], TesterKeys.Issued(settings).Select(k => k.Number));
            Assert.Equal("Sam", ProductKeys.Read(sam.Key, settings.KeyCheck)?.Name);

            // The secret never goes in the project's file, nor in what the build reads beside its program.
            string secret = TesterKeys.SecretFor(settings)!;
            Assert.DoesNotContain(secret, System.Text.Json.JsonSerializer.Serialize(settings));
            Assert.DoesNotContain(sam.Key, settings.ToPlayerSettings().ToJson());

            // On a computer without the secret half, a new signing key is made; builds made before still check with their own.
            string before = settings.KeyCheck;
            TesterKeys.Folder = Path.Combine(_folder, "elsewhere");
            Assert.Null(TesterKeys.SecretFor(settings));
            Assert.Empty(TesterKeys.Issued(settings));
            IssuedKey jo = TesterKeys.Make(settings, "Jo", null);
            Assert.NotEqual(before, settings.KeyCheck);
            Assert.Equal(1, jo.Number);
            Assert.NotNull(ProductKeys.Read(sam.Key, before));
            Assert.Null(ProductKeys.Read(sam.Key, settings.KeyCheck));
        }

        [Fact]
        public void A_tester_builds_program_carries_its_key_and_it_goes_in_a_folder_of_its_own()
        {
            string folder = Path.Combine(_folder, "Game");
            Directory.CreateDirectory(Path.Combine(folder, "Assets", "Scenes"));
            File.WriteAllText(Path.Combine(folder, "Assets", "Scenes", "Main.scene"), "{}");
            Project project = Project.Create(Path.Combine(folder, "Game" + Project.Extension), "Game");
            project.Settings.StartupScene = "Scenes/Main.scene";

            Assert.EndsWith(Path.Combine("Builds", "Windows"), GameBuilder.FolderFor(project, BuildPlatform.Windows));
            Assert.Null(GameBuilder.Problem(project));

            project.Settings.TesterBuild = true;
            Assert.NotNull(GameBuilder.Problem(project));
            project.Settings.TesterName = "Sam: QA";
            Assert.Null(GameBuilder.Problem(project));
            Assert.EndsWith(Path.Combine("Builds", "Testers", "Sam QA", "Windows"), GameBuilder.FolderFor(project, BuildPlatform.Windows));

            IssuedKey key = TesterKeys.MakeForBuild(project.Settings);
            string program = GameBuilder.PlayerProgram("Coin", key.Key, project.Settings.KeyCheck);
            Assert.Contains($"Vertex.BuiltGame.Run(\"Coin\", \"{key.Key}\", \"{project.Settings.KeyCheck}\");", program);
            Assert.Contains("Vertex.BuiltGame.Run(\"Coin\");", GameBuilder.PlayerProgram("Coin"));
        }

        [Fact]
        public void Build_Game_makes_a_build_for_one_tester_by_name_for_as_long_as_is_picked()
        {
            string projectFolder = Path.Combine(_folder, "Game");
            Directory.CreateDirectory(projectFolder);
            Project.Create(Path.Combine(projectFolder, "Game" + Project.Extension), "Game");
            var app = new EditorApp();
            app.Context.OpenProject(projectFolder);
            ProjectSettings settings = app.Context.Project!.Settings;

            void Click(Vector2 at)
            {
                InputSystem.MoveMouse(at);
                Frame(app, 2);
                InputSystem.PressButton(MouseButton.Left);
                Frame(app);
                InputSystem.ReleaseButton(MouseButton.Left);
                Frame(app, 2);
            }

            // Where a control is: down a column of the window until the mouse is over it.
            Vector2 Find(int id, float x)
            {
                for (float y = 140f; y < 800f; y += 6f)
                {
                    InputSystem.MoveMouse(new Vector2(x, y));
                    Frame(app, 2);
                    if (Ui.HotId == id) return new Vector2(x, y);
                }

                throw new InvalidOperationException("It isn't in the window");
            }

            typeof(EditorApp).GetMethod("ShowBuildGame", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(app, null);
            Frame(app, 20);

            // The window is 600 wide in the middle of the screen; what's in it starts 18 in.
            float left = (ScreenWidth - 600f) / 2f + 18f, right = (ScreenWidth + 600f) / 2f - 18f;
            Click(Find(Ui.Id("build.tester"), left + 129f));
            Assert.True(settings.TesterBuild);

            Click(Find(Ui.Id("build.testerName"), right - 200f));
            foreach (char c in "Sam") InputSystem.TypeCharacter(c);
            Frame(app, 2);
            Assert.Equal("Sam", settings.TesterName);

            Click(Find(Ui.Id("build.testerDays"), right - 70f));
            Assert.True(Menu.Pick("For a week"));
            Frame(app, 2);
            Assert.Equal(7, settings.TesterDays);

            // Closing it keeps what was chosen; the signing key isn't made till something's built.
            Dialog.Close();
            ProjectSettings saved = Project.Load(app.Context.Project.FilePath).Settings;
            Assert.Equal((true, "Sam", 7), (saved.TesterBuild, saved.TesterName, saved.TesterDays));
            Assert.Empty(saved.KeyCheck);
        }
    }
}
