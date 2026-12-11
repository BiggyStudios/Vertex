using Vertex.Editor.Gui;

namespace Vertex.Editor.Panels
{
    /// <summary>
    /// The game in other languages (View › Localization): which language the scene and game are shown in, how much of
    /// each language is translated, and every piece of text in the string tables (Assets/Localization/*.csv) to look
    /// through and translate, a language at a time. Text the game showed while playing that no table has can be added
    /// to the tables in one go.
    /// </summary>
    public sealed class LocalizationPanel : IDockPanel
    {
        private readonly EditorContext _context;
        private string _search = "";
        private bool _onlyMissing;

        public string Title => "Localization";
        public Icon Icon => Icons.Letter;

        public LocalizationPanel(EditorContext context)
        {
            _context = context;
        }

        /// <summary>Where a new table goes, and texts seen while playing.</summary>
        private string? Folder => _context.Assets is { } assets ? Path.Combine(assets.Root, Localization.Folder) : null;

        public void Draw(Rect rect)
        {
            Rect content = PanelFrame.Draw(rect, Title);
            float x = content.X + Theme.Padding, width = content.Width - Theme.Padding * 2f;
            float y = content.Y + Theme.Padding;
            IReadOnlyList<Language> languages = Localization.Languages;

            if (languages.Count == 0)
            {
                y = Note("No string tables yet. A table is a .csv file in Assets/Localization: a row for each piece of text, a column for each language. "
                         + "UI Texts with Translate on show it in the language picked here.", x, y, width);
                if (Folder != null && Widgets.Button(Ui.Id("localization.make"), new Rect(x, y + 4f, MathF.Min(width, 200f), 30f), "Make a String Table", ButtonStyle.Primary))
                {
                    Localization.WriteCell(Path.Combine(Folder, "Strings.csv"), "@name", "en", "English");
                }

                return;
            }

            // Which language everything's shown in, then each language's share translated.
            var row = new Rect(x, y, width, Theme.RowHeight);
            Widgets.Label(Ui.Id("localization.showLabel"), row.TakeLeft(110f), "Show in", "The language the scene view and the game are shown in (texts with Translate on)");
            string[] names = languages.Select(l => $"{l.Name} ({l.Code})").ToArray();
            int current = languages.ToList().IndexOf(Localization.Current!);
            if (Widgets.Dropdown(Ui.Id("localization.show"), row.CutLeft(110f), names, current) is int picked) Localization.Language = languages[picked].Code;
            y += Theme.RowHeight + 8f;

            List<string> keys = Localization.Keys.Where(k => !k.StartsWith('@')).ToList();
            foreach (Language language in languages.Skip(1))
            {
                int done = keys.Count(k => Localization.Cell(k, language) != null);
                var line = new Rect(x, y, width, 18f);
                Ui.Text(line.TakeLeft(150f), language.Name, Theme.TextDim, size: Theme.SmallTextSize);
                Rect bar = line.CutLeft(150f).CutRight(60f, 6f).Shrink(0f, 6f);
                Ui.Rect(bar, Theme.Control, 3f);
                if (keys.Count > 0) Ui.Rect(new Rect(bar.X, bar.Y, bar.Width * done / keys.Count, bar.Height), done == keys.Count ? Theme.Accent : Theme.TextFaint, 3f);
                Ui.Text(line.TakeRight(56f), keys.Count == 0 ? "—" : $"{100f * done / keys.Count:0}%", Theme.TextDim, align: 1f, size: Theme.SmallTextSize);
                y += 18f;
            }

            y += 6f;
            y = DrawMissed(x, y, width);

            // The rows: each key and what it is in the language shown (the first language shows the keys' own text).
            Language shown = Localization.Current!;
            var search = new Rect(x, y, width, Theme.RowHeight);
            TextInput.Draw(Ui.Id("localization.search"), search.CutRight(130f, 6f), ref _search, "Search", live: true);
            var only = new Rect(search.Right - 124f, y, Theme.RowHeight, Theme.RowHeight);
            Widgets.Checkbox(Ui.Id("localization.onlyMissing"), only, ref _onlyMissing, "Only rows not yet translated into the language shown");
            Widgets.Label(Ui.Id("localization.onlyMissingLabel"), new Rect(only.Right + 4f, y, 100f, Theme.RowHeight), "Untranslated");
            y += Theme.RowHeight + 6f;

            List<string> rows = keys.Where(k => _search.Length == 0 || k.Contains(_search, StringComparison.OrdinalIgnoreCase)
                                                || (Localization.Cell(k, shown)?.Contains(_search, StringComparison.OrdinalIgnoreCase) ?? false))
                .Where(k => !_onlyMissing || Localization.Cell(k, shown) == null).ToList();

            var list = new Rect(x - Theme.Padding, y, content.Width, content.Bottom - y);
            var scroll = ScrollView.Begin(Ui.Id("localization.rows"), list);
            const float rowHeight = 28f;
            int first = Math.Max(0, (int)((list.Y - scroll.Top) / rowHeight) - 1);
            int last = Math.Min(rows.Count, first + (int)(list.Height / rowHeight) + 3);
            float half = (width - 8f) * 0.5f;
            for (int i = first; i < last; i++)
            {
                string key = rows[i];
                float top = scroll.Top + i * rowHeight;
                var keyRect = new Rect(x, top + 2f, half, rowHeight - 4f);
                Ui.Text(keyRect, key, Theme.TextDim, size: Theme.SmallTextSize);
                if (shown.Column == 0 && Localization.Cell(key, shown) == null)
                {
                    Ui.Text(new Rect(x + half + 8f, top + 2f, half, rowHeight - 4f), "(the key itself)", Theme.TextFaint, size: Theme.SmallTextSize);
                    continue;
                }

                string text = Localization.Cell(key, shown) ?? "";
                if (TextInput.Draw(Ui.Id(Ui.Id(Ui.Id("localization.cell"), shown.Code), key), new Rect(x + half + 8f, top + 2f, half, rowHeight - 4f), ref text, "Not translated"))
                {
                    Localization.WriteCell(Localization.FileOf(key) ?? Path.Combine(Folder!, "Strings.csv"), key, shown.Code, text);
                }
            }

            scroll.End(rows.Count * rowHeight + Theme.Padding);
        }

        /// <summary>Text the game showed while playing that no table has: how much, and a button to add it as keys to be translated.</summary>
        private float DrawMissed(float x, float y, float width)
        {
            int missed = Localization.Missed.Count;
            if (missed == 0 || Folder == null) return y;
            var row = new Rect(x, y, width, 26f);
            Ui.Text(row.CutRight(150f, 6f), $"{missed} {(missed == 1 ? "text" : "texts")} shown while playing aren't in the tables", Theme.TextDim, size: Theme.SmallTextSize);
            if (Widgets.Button(Ui.Id("localization.addMissed"), row.TakeRight(150f), "Add to the Tables", tooltip: "Adds them as rows of Localization/New Strings.csv, to translate"))
            {
                Localization.AddKeys(Path.Combine(Folder, "New Strings.csv"), Localization.Missed.ToList());
                Localization.ForgetMissed();
            }

            return y + 32f;
        }

        private static float Note(string text, float x, float y, float width)
        {
            foreach (string line in Ui.Wrap(text, width, Theme.SmallTextSize))
            {
                Ui.Text(new Rect(x, y, width, 16f), line, Theme.TextFaint, size: Theme.SmallTextSize);
                y += 16f;
            }

            return y + 6f;
        }
    }
}
