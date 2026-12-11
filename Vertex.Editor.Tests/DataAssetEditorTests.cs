using Vertex.Editor.Editing;
using Vertex.Editor.Inspection;
using Vertex.Serialization;

namespace Vertex.Editor.Tests
{
    public class EnemyData : DataAsset
    {
        public float Health = 100f;
        public string Title = "Grunt";
    }

    public class BossData : EnemyData
    {
        public int Phases = 3;
    }

    public class LootData : DataAsset
    {
        public int Coins = 5;
    }

    /// <summary>Data assets in the editor: made from the game's types, filled in in the inspector and saved as they change.</summary>
    public class DataAssetEditorTests : EditorTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexEditorTests", Guid.NewGuid().ToString("N"));
        private readonly EditorApp _app;
        private readonly string _root;

        public DataAssetEditorTests()
        {
            Directory.CreateDirectory(_folder);
            Project.Create(Path.Combine(_folder, "Game" + Project.Extension), "Game");
            _app = new EditorApp();
            _app.Context.OpenProject(_folder);
            _root = _app.Context.Assets!.Root;
        }

        public override void Dispose()
        {
            base.Dispose();
            foreach (string file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)) Assets.Forget(file);
            Directory.Delete(_folder, recursive: true);
        }

        [Fact]
        public void The_games_data_types_can_be_made_and_their_changes_are_saved_to_the_file()
        {
            Assert.Contains(typeof(EnemyData), ComponentCatalog.DataTypes);
            Assert.DoesNotContain(typeof(DataAsset), ComponentCatalog.DataTypes);

            string path = _app.Context.CreateData(_root, typeof(EnemyData));
            Assert.Equal("New EnemyData.asset", Path.GetFileName(path));
            Assert.Equal(AssetKind.Data, AssetDatabase.KindOf(path));

            _app.Context.Selection.SelectAsset(new AssetEntry(path, AssetKind.Data));
            Frame(_app, 2);

            EnemyData enemy = Assets.LoadData<EnemyData>(path);
            SetValue.Apply(_app.Context.History, "Set Health", enemy, typeof(EnemyData).GetField(nameof(EnemyData.Health))!, 250f);
            Frame(_app, 2);

            Assert.Equal(250f, Assert.IsType<EnemyData>(SceneFile.LoadData(File.ReadAllText(path))).Health);

            // Undone, it's saved back.
            _app.Context.History.Undo();
            Frame(_app, 2);
            Assert.Equal(100f, Assert.IsType<EnemyData>(SceneFile.LoadData(File.ReadAllText(path))).Health);
        }

        [Fact]
        public void An_audio_mixer_is_made_as_a_data_asset_and_its_groups_and_snapshots_are_edited_and_saved()
        {
            Assert.Contains(typeof(Audio.AudioMixer), ComponentCatalog.DataTypes);
            string path = _app.Context.CreateData(_root, typeof(Audio.AudioMixer));
            var mixer = Assets.LoadData<Audio.AudioMixer>(path);
            Assert.Equal(["Master"], mixer.Groups.Select(g => g.Name));

            _app.Context.Selection.SelectAsset(new AssetEntry(path, AssetKind.Data));
            Frame(_app, 3);

            mixer.Add("Music");
            mixer.Snapshots.Add(new Audio.MixerSnapshot { Name = "Paused", Groups = { new Audio.MixerSnapshotGroup { Group = "Music", Volume = 0.3f } } });
            SetValue.Apply(_app.Context.History, "Set Volume", mixer["Music"], typeof(Audio.MixerGroup).GetProperty(nameof(Audio.MixerGroup.Volume))!, 0.5f);
            Frame(_app, 3);

            var saved = Assert.IsType<Audio.AudioMixer>(SceneFile.LoadData(File.ReadAllText(path)));
            Assert.Equal(0.5f, saved["Music"].Volume);
            Assert.Equal(0.3f, saved.Snapshot("Paused")!.Groups[0].Volume);

            // An audio source using it is drawn too, its group a choice of the mixer's.
            var radio = new GameObject("Radio");
            var source = radio.AddComponent<Audio.AudioSource>();
            source.Mixer = mixer;
            source.Group = "Music";
            Scene.Active.ApplyChanges();
            _app.Context.Selection.Select(radio);
            Frame(_app, 3);
            Assert.Same(mixer["Music"], source.OutputGroup);
        }

        [Fact]
        public void A_slot_offers_only_files_of_its_type_and_types_made_from_it()
        {
            string grunt = _app.Context.CreateData(_root, typeof(EnemyData));
            string boss = _app.Context.CreateData(_root, typeof(BossData));
            string loot = _app.Context.CreateData(_root, typeof(LootData));

            bool Fits(Type slot, string path) => PropertyGrid.DataTypeOf(path) is { } type && slot.IsAssignableFrom(type);
            Assert.True(Fits(typeof(EnemyData), grunt));
            Assert.True(Fits(typeof(EnemyData), boss));
            Assert.False(Fits(typeof(EnemyData), loot));
            Assert.False(Fits(typeof(BossData), grunt));
            Assert.True(Fits(typeof(DataAsset), loot));

            Assert.Equal(MemberKind.Asset, InspectedMember.KindOf(typeof(EnemyData)));
            Assert.Equal(AssetKind.Data, PropertyGrid.AssetKindOf(typeof(BossData))?.Kind);
        }
    }
}
