using System.Numerics;

using Vertex.UI;

namespace Vertex.Tests
{
    /// <summary>String tables: reading them, looking text up, fitting shown text to patterns, plurals, fonts and wrapping.</summary>
    public class LocalizationTests : EngineTest
    {
        private readonly string _folder = Path.Combine(Path.GetTempPath(), "VertexLocalizationTests", Guid.NewGuid().ToString("N"));
        private readonly string _baseBefore = Application.BaseDirectory;

        private const string Table = "key,en,fr,ru,ja\n"
                                     + "@name,English,Français,Русский,日本語\n"
                                     + "# A comment\n"
                                     + "Play,,Jouer,Играть,プレイ\n"
                                     + "Rocket Launcher,,Lance-roquettes,Ракетница,ロケットランチャー\n"
                                     + "\"Hello, friend\",,\"Bonjour, l'ami\",,\n"
                                     + "{0} left,,Encore {0},Осталось: {0},残り{0}\n"
                                     + "{0} dropped {1},,{0} a lâché {1},{0} бросает: {1},{0}が{1}を落とした\n"
                                     + "Zone {0} of {1},,Zone {0} sur {1},Зона {0} из {1},ゾーン {0}/{1}\n"
                                     + "{0} kills,,\"{0, plural, one {# élimination} other {# éliminations}}\",\"{0, plural, one {# убийство} few {# убийства} many {# убийств} other {# убийства}}\",{0}キル\n"
                                     + "\"Two\nlines\",,\"Deux\nlignes\",,\n"
                                     + "menu.quit,Quit,Quitter,Выйти,\n";

        public LocalizationTests()
        {
            Directory.CreateDirectory(_folder);
        }

        public override void Dispose()
        {
            Application.BaseDirectory = _baseBefore;
            base.Dispose();
            try { Directory.Delete(_folder, true); } catch (IOException) { }
        }

        [Fact]
        public void A_table_is_read_with_its_languages_names_and_quoted_cells_and_text_falls_back_to_the_first_language_then_the_key()
        {
            Localization.AddTable(Table);
            Assert.Equal(["en", "fr", "ru", "ja"], Localization.Languages.Select(l => l.Code));
            Assert.Equal("Français", Localization.Languages[1].Name);
            Assert.Equal("en", Localization.Language);

            Assert.Equal("Play", Localization.Text("Play"));
            Assert.Equal("Quit", Localization.Text("menu.quit"));
            Assert.Equal("Unknown words", Localization.Text("Unknown words"));

            int version = Localization.Version, changes = 0;
            Localization.Changed += Count;
            Localization.Language = "fr";
            Localization.Changed -= Count;
            Assert.Equal(1, changes);
            Assert.True(Localization.Version > version);
            Assert.Equal("Jouer", Localization.Text("Play"));
            Assert.Equal("Bonjour, l'ami", Localization.Text("Hello, friend"));
            Assert.Equal("Deux\nlignes", Localization.Text("Two\nlines"));
            Assert.Equal("Quitter", Localization.Text("menu.quit"));

            // Russian has no "Hello, friend": the first language's.
            Localization.Language = "ru";
            Assert.Equal("Hello, friend", Localization.Text("Hello, friend"));
            Assert.Equal("Играть", Localization.Text("Play", "ru"));
            Assert.Equal("Jouer", Localization.Text("Play", "fr"));

            void Count() => changes++;
        }

        [Fact]
        public void Shown_text_is_found_in_any_case_and_fitted_to_patterns_whose_slots_are_translated_too()
        {
            Localization.AddTable(Table);
            Localization.Language = "fr";

            Assert.Equal("Jouer", Localization.Translate("Play"));
            Assert.Equal("JOUER", Localization.Translate("PLAY"));
            Assert.Equal("Lance-roquettes", Localization.Translate("rocket launcher"));
            Assert.Equal("Encore 12", Localization.Translate("12 left"));
            Assert.Equal("ENCORE 3", Localization.Translate("3 LEFT"));
            Assert.Equal("Sam a lâché Lance-roquettes", Localization.Translate("Sam dropped Rocket Launcher"));
            Assert.Equal("Zone 3 sur 8", Localization.Translate("Zone 3 of 8"));
            Assert.Equal("Quitter", Localization.Translate("Quit"));
            Assert.Equal("Jouer\nEncore 2", Localization.Translate("Play\n2 left"));

            // What nothing fits comes back as it was, and is noted to translate later; numbers alone aren't.
            Assert.Equal("Nothing like it", Localization.Translate("Nothing like it"));
            Assert.Equal("12:30", Localization.Translate("12:30"));
            Assert.Contains("Nothing like it", Localization.Missed);
            Assert.DoesNotContain("12:30", Localization.Missed);
            Assert.DoesNotContain("12 left", Localization.Missed);

            Localization.Language = "ja";
            Assert.Equal("Samがロケットランチャーを落とした", Localization.Translate("Sam dropped Rocket Launcher"));
            Assert.Equal("残り5", Localization.Translate("5 LEFT"));
        }

        [Fact]
        public void Text_joined_by_a_separator_is_translated_a_side_at_a_time_with_its_spacing_kept()
        {
            Localization.AddTable(Table);
            Localization.Language = "fr";

            Assert.Equal("ZONE 3 SUR 8  ·  ENCORE 12", Localization.Translate("ZONE 3 OF 8  ·  12 LEFT"));
            Assert.Equal("Jouer | Quitter | Encore 2", Localization.Translate("Play | Quit | 2 left"));
            Assert.Equal("Lance-roquettes: Encore 4", Localization.Translate("Rocket Launcher: 4 left"));

            // A side nothing fits stays as it was; neither side found is a miss, as before.
            Assert.Equal("Jouer  ·  Sam", Localization.Translate("Play  ·  Sam"));
            Assert.Equal("Nobody · knows", Localization.Translate("Nobody · knows"));
            Assert.Contains("Nobody · knows", Localization.Missed);
            Assert.DoesNotContain("Play  ·  Sam", Localization.Missed);
        }

        [Fact]
        public void Plurals_take_each_languages_own_forms()
        {
            Localization.AddTable(Table);
            Localization.Language = "ru";
            Assert.Equal("1 убийство", Localization.Format("{0} kills", 1));
            Assert.Equal("3 убийства", Localization.Format("{0} kills", 3));
            Assert.Equal("5 убийств", Localization.Format("{0} kills", 5));
            Assert.Equal("21 убийство", Localization.Format("{0} kills", 21));
            Assert.Equal("12 убийств", Localization.Format("{0} kills", 12));
            Assert.Equal("5 убийств", Localization.Translate("5 kills"));

            Localization.Language = "fr";
            Assert.Equal("1 élimination", Localization.Format("{0} kills", 1));
            Assert.Equal("0 élimination", Localization.Format("{0} kills", 0));
            Assert.Equal("7 éliminations", Localization.Format("{0} kills", 7));

            Assert.Equal("one", Localization.PluralOf("pl", 1));
            Assert.Equal("few", Localization.PluralOf("pl", 24));
            Assert.Equal("many", Localization.PluralOf("pl", 25));
            Assert.Equal("many", Localization.PluralOf("pl", 12));
            Assert.Equal("other", Localization.PluralOf("ja", 1));
            Assert.Equal("one", Localization.PluralOf("en", 1));
            Assert.Equal("other", Localization.PluralOf("en", 0));
        }

        [Fact]
        public void The_computers_language_finds_the_nearest_the_tables_have()
        {
            Localization.AddTable("key,en,es,pt-BR,zh-Hans,zh-Hant\nPlay,,Jugar,Jogar,开始,開始\n");
            Assert.Equal("es", Localization.Closest("es-MX"));
            Assert.Equal("pt-BR", Localization.Closest("pt-PT"));
            Assert.Equal("zh-Hant", Localization.Closest("zh-TW"));
            Assert.Equal("zh-Hans", Localization.Closest("zh-CN"));
            Assert.Null(Localization.Closest("de-DE"));
        }

        [Fact]
        public void Tables_are_read_from_the_localization_folder_and_the_editor_writes_cells_and_new_keys_into_them()
        {
            Application.BaseDirectory = _folder;
            string tables = Path.Combine(_folder, "Assets", "Localization");
            Directory.CreateDirectory(tables);
            File.WriteAllText(Path.Combine(tables, "Menus.csv"), "key,en,de\nPlay,,Spielen\n");
            File.WriteAllText(Path.Combine(tables, "Weapons.csv"), "﻿key,en,fr\nRifle,,Fusil\n");

            Localization.Clear();
            Assert.Equal(["en", "de", "fr"], Localization.Languages.Select(l => l.Code));
            Assert.Equal("Fusil", Localization.Text("Rifle", "fr"));
            Assert.Equal(Path.Combine(tables, "Menus.csv"), Localization.FileOf("Play"));

            Localization.WriteCell(Path.Combine(tables, "Menus.csv"), "Play", "fr", "Jouer, vite");
            Assert.Equal("Jouer, vite", Localization.Text("Play", "fr"));
            Assert.Equal("Spielen", Localization.Text("Play", "de"));
            Assert.Contains("\"Jouer, vite\"", File.ReadAllText(Path.Combine(tables, "Menus.csv")));

            Localization.AddKeys(Path.Combine(tables, "New.csv"), ["Shield", "Play"]);
            Assert.True(Localization.Has("Shield"));
            Assert.Equal("key,en\nShield\n", File.ReadAllText(Path.Combine(tables, "New.csv")));
        }

        [Fact]
        public void A_ui_text_set_to_translate_shows_and_measures_the_language_picked()
        {
            Localization.AddTable(Table);
            var text = new GameObject("Label").AddComponent<UIText>();
            text.Text = "ROCKET LAUNCHER";
            text.Wrap = false;
            Vector2 english = text.Measure();
            Assert.Equal("ROCKET LAUNCHER", text.Shown);

            Localization.Language = "fr";
            Assert.Equal("ROCKET LAUNCHER", text.Shown);
            text.Translate = true;
            Assert.Equal("LANCE-ROQUETTES", text.Shown);
            Assert.NotEqual(english.X, text.Measure().X);
        }

        [Fact]
        public void Fonts_take_the_languages_fonts_nearest_their_weight_and_lines_break_between_chinese_and_japanese_characters()
        {
            Assert.Equal(400, Font.Default.Weight);
            Assert.Equal(700, Font.DefaultBold.Weight);

            // Two files for one language, a regular and a bold (the engine's own Noto Sans, written out).
            string regular = Path.Combine(_folder, "Regular.ttf"), bold = Path.Combine(_folder, "Bold.ttf");
            using (Stream stream = typeof(Font).Assembly.GetManifestResourceStream("Vertex.Fonts.NotoSans-Regular.ttf")!)
            using (FileStream file = File.Create(regular)) stream.CopyTo(file);
            using (Stream stream = typeof(Font).Assembly.GetManifestResourceStream("Vertex.Fonts.NotoSans-Bold.ttf")!)
            using (FileStream file = File.Create(bold)) stream.CopyTo(file);
            Localization.AddTable($"key,en,ja\n@font,,{regular};{bold}\nPlay,,プレイ\n");
            Localization.Language = "ja";
            Assert.Equal([regular, bold], Localization.Current!.Fonts);
            Assert.Equal([700, 400], Localization.FallbackFonts(700).Select(Font.WeightOf));
            Assert.Equal([400, 700], Localization.FallbackFonts(400).Select(Font.WeightOf));

            Assert.Equal(["日", "本", "語。", "Two", "words"], Canvas.Pieces("日本語。Two words").Select(p => p.Piece));
            Assert.Equal([false, false, false, false, true], Canvas.Pieces("日本語。Two words").Select(p => p.Spaced));
            Assert.Equal(["「日", "本」"], Canvas.Pieces("「日本」").Select(p => p.Piece));
        }
    }
}
