using Vertex.Editor.Editing;
using Vertex.UI;

namespace Vertex.Editor.Tests
{
    /// <summary>Languages in the editor: the project's string tables, the Localization panel, and play mode keeping the language shown.</summary>
    public class LocalizationEditorTests : EditorTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexEditorTests", Guid.NewGuid().ToString("N"));
        private readonly EditorApp _app;

        public LocalizationEditorTests()
        {
            Directory.CreateDirectory(_folder);
            Project.Create(Path.Combine(_folder, "Game" + Project.Extension), "Game");
            string tables = Path.Combine(_folder, "Assets", Localization.Folder);
            Directory.CreateDirectory(tables);
            File.WriteAllText(Path.Combine(tables, "Strings.csv"), "key,en,fr,ja\n@name,English,Français,日本語\nPlay,,Jouer,\nQuit,,Quitter,終了\n");
            _app = new EditorApp();
            _app.Context.OpenProject(_folder);
        }

        public override void Dispose()
        {
            base.Dispose();
            Localization.Clear();
            Directory.Delete(_folder, recursive: true);
        }

        [Fact]
        public void The_projects_tables_are_read_the_panel_shows_them_and_a_text_set_to_translate_follows_the_language_picked()
        {
            _app.Dock.Show("Localization");
            Frame(_app, 3);
            Assert.True(_app.Dock.IsOpen("Localization"));
            Assert.Equal(["en", "fr", "ja"], Localization.Languages.Select(l => l.Code));

            var label = new GameObject("Label").AddComponent<UIText>();
            label.Text = "PLAY";
            label.Translate = true;
            _app.Context.Scene.ApplyChanges();
            Localization.Language = "fr";
            Frame(_app, 2);
            Assert.Equal("JOUER", label.Shown);

            // The editor writes a translation into the table, and it's read back.
            Localization.WriteCell(Localization.FileOf("Play")!, "Play", "ja", "プレイ");
            Assert.Equal("プレイ", Localization.Text("Play", "ja"));
            Assert.Contains("プレイ", File.ReadAllText(Path.Combine(_folder, "Assets", Localization.Folder, "Strings.csv")));
            Frame(_app, 2);
        }

        [Fact]
        public void A_game_that_changes_the_language_leaves_the_editor_showing_the_one_it_was()
        {
            Localization.Language = "fr";
            _app.Context.Play.Start();
            Frame(_app, 2);
            Localization.Language = "ja";
            _app.Context.Play.Stop();
            Assert.Equal("fr", Localization.Language);
        }
    }
}
