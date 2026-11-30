using Vertex.Serialization;

namespace Vertex.Tests
{
    public class WeaponData : DataAsset
    {
        public float Damage = 10f;
        public int Shots { get; set; } = 6;
        public string Title = "Pistol";
        public Prefab? Bullet;
        public WeaponData? Upgrade;

        [DontSave] public float Loaded;
        public float DamagePerSecond;

        protected internal override void OnLoaded() => DamagePerSecond = Damage * Shots;
    }

    public class ShotgunData : WeaponData
    {
        public int Pellets = 8;
    }

    public class Armed : Component
    {
        public WeaponData? Weapon;
        public List<WeaponData?> Spare = new();
        public DataAsset? Anything;
    }

    public class DataAssetTests : EngineTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexTests", Guid.NewGuid().ToString("N"));
        private readonly string[] _assetFolders = Application.AssetFolders;

        public DataAssetTests()
        {
            Directory.CreateDirectory(Path.Combine(_folder, "Data"));
            Application.AssetFolders = [_folder];
        }

        public override void Dispose()
        {
            base.Dispose();
            foreach (string file in Directory.GetFiles(_folder, "*", SearchOption.AllDirectories)) Assets.Forget(file);
            Application.AssetFolders = _assetFolders;
            try { Directory.Delete(_folder, recursive: true); } catch (IOException) { }
        }

        private string Save(string name, DataAsset data)
        {
            string path = Path.Combine(_folder, "Data", name + DataAsset.Extension);
            File.WriteAllText(path, SceneFile.SaveData(data));
            return path;
        }

        [Fact]
        public void A_data_asset_keeps_its_type_and_values_in_its_file()
        {
            string path = Save("Rifle", new WeaponData { Damage = 25f, Shots = 30, Title = "Rifle" });

            Assert.Equal(typeof(WeaponData), SceneFile.DataTypeOf(File.ReadAllText(path)));
            WeaponData rifle = Assets.LoadData<WeaponData>(path);
            Assert.Equal((25f, 30, "Rifle"), (rifle.Damage, rifle.Shots, rifle.Title));
            Assert.Equal("Rifle", rifle.Name);
            Assert.Equal(Path.GetFullPath(path), rifle.Source);

            // Worked out once loaded, and not kept.
            Assert.Equal(750f, rifle.DamagePerSecond);
            Assert.DoesNotContain("Loaded", File.ReadAllText(path));
        }

        [Fact]
        public void Everything_given_the_same_file_shares_it()
        {
            string path = Save("Pistol", new WeaponData());
            Assert.Same(Assets.LoadData(path), Assets.LoadData<WeaponData>(path));
            Assert.Throws<InvalidCastException>(() => Assets.LoadData<ShotgunData>(path));
        }

        [Fact]
        public void A_component_refers_to_its_data_asset_by_file_and_gets_the_shared_one_back()
        {
            string pistol = Save("Pistol", new WeaponData { Damage = 12f });
            string shotgun = Save("Shotgun", new ShotgunData { Pellets = 12 });

            var armed = new GameObject("Player").AddComponent<Armed>();
            armed.Weapon = Assets.LoadData<WeaponData>(pistol);
            armed.Spare = [Assets.LoadData<WeaponData>(shotgun), null];
            armed.Anything = new WeaponData { Damage = 99f, Title = "Made in code" };

            string json = SceneFile.Save(Scene.Active);
            Assert.Contains("\"data\": \"file:Data/Pistol.asset\"", json);

            var scene = new Scene();
            Armed loaded = SceneFile.LoadJson(json, scene).Single().GetComponent<Armed>()!;

            Assert.Same(armed.Weapon, loaded.Weapon);
            ShotgunData spare = Assert.IsType<ShotgunData>(loaded.Spare[0]);
            Assert.Equal(12, spare.Pellets);
            Assert.Null(loaded.Spare[1]);

            // One made in code has no file: it's kept inside the scene.
            WeaponData inside = Assert.IsType<WeaponData>(loaded.Anything);
            Assert.Equal((99f, "Made in code"), (inside.Damage, inside.Title));
            Assert.Null(inside.Source);
            scene.Unload();
        }

        [Fact]
        public void Data_assets_refer_to_files_and_other_data_assets()
        {
            string bullet = Path.Combine(_folder, "Bullet.prefab");
            File.WriteAllText(bullet, SceneFile.SaveObjects([new GameObject("Bullet")]));
            string upgrade = Save("Big Pistol", new WeaponData { Damage = 40f });

            string path = Save("Pistol", new WeaponData { Bullet = Assets.LoadPrefab(bullet), Upgrade = Assets.LoadData<WeaponData>(upgrade) });
            Assets.Forget(path);

            WeaponData pistol = Assets.LoadData<WeaponData>(path);
            Assert.Same(Assets.LoadPrefab(bullet), pistol.Bullet);
            Assert.Same(Assets.LoadData(upgrade), pistol.Upgrade);
        }

        [Fact]
        public void A_changed_file_is_read_into_the_one_loaded()
        {
            string path = Save("Pistol", new WeaponData { Damage = 10f });
            WeaponData pistol = Assets.LoadData<WeaponData>(path);

            File.WriteAllText(path, SceneFile.SaveData(new WeaponData { Damage = 15f, Shots = 2 }));
            Assets.Reload(path);

            Assert.Same(pistol, Assets.LoadData(path));
            Assert.Equal(15f, pistol.Damage);
            Assert.Equal(30f, pistol.DamagePerSecond);
        }

        [Fact]
        public void A_moved_file_takes_its_loaded_data_asset_with_it()
        {
            string path = Save("Pistol", new WeaponData());
            WeaponData pistol = Assets.LoadData<WeaponData>(path);
            string moved = Path.Combine(_folder, "Sidearm.asset");
            File.Move(path, moved);
            Assets.Moved(path, moved);

            Assert.Equal(Path.GetFullPath(moved), pistol.Source);
            Assert.Same(pistol, Assets.LoadData(moved));
        }

        [Fact]
        public void A_file_of_a_type_the_code_no_longer_has_says_so()
        {
            string path = Path.Combine(_folder, "Data", "Old.asset");
            File.WriteAllText(path, """{ "version": 1, "type": "Game.GoneData, Game", "values": {} }""");

            var problem = Assert.Throws<InvalidDataException>(() => Assets.LoadData(path));
            Assert.Contains("Game.GoneData", problem.Message);
            Assert.Null(SceneFile.DataTypeOf(File.ReadAllText(path)));
            Assert.Equal("GoneData", SceneFile.DataTypeNameOf(File.ReadAllText(path)));
        }
    }
}
