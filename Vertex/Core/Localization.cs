using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Vertex
{
    /// <summary>
    /// A language the game's string tables have: its code ("fr", "zh-Hans"), its own name for itself ("Français", for a
    /// language menu), and font files that have its letters (for the letters the game's own fonts don't have).
    /// </summary>
    public sealed class Language
    {
        internal Language(string code, int column)
        {
            Code = code;
            Column = column;
            try
            {
                Culture = CultureInfo.GetCultureInfo(code);
            }
            catch (CultureNotFoundException)
            {
                Culture = CultureInfo.InvariantCulture;
            }

            Name = Culture == CultureInfo.InvariantCulture ? code : Culture.NativeName;
        }

        /// <summary>Its code, as the table's header has it: "en", "fr", "zh-Hans", "pt-BR".</summary>
        public string Code { get; }

        /// <summary>What it calls itself, from the table's @name row (else .NET's name for it): "Deutsch", "日本語".</summary>
        public string Name { get; internal set; }

        /// <summary>Font files (paths under the Assets folder) that have its letters, from the table's @font row.</summary>
        public IReadOnlyList<string> Fonts { get; internal set; } = [];

        /// <summary>.NET's culture for it: for upper case and numbers.</summary>
        public CultureInfo Culture { get; }

        /// <summary>Which column of the tables it is (0 is the first language).</summary>
        internal int Column { get; }

        public override string ToString() => $"{Name} ({Code})";
    }

    /// <summary>
    /// The game in other languages. String tables (.csv files in the Assets folder's Localization folder, read the first
    /// time they're wanted) have a row for each piece of text: its key, then what it is in each language, a column each,
    /// headed by the language's code. The first language is the one the game is written in, and a key can simply be
    /// its text in that language:
    /// <code>
    /// key,en,fr,de
    /// @name,English,Français,Deutsch
    /// Play,,Jouer,Spielen
    /// "{0} left",,"Encore {0}","Noch {0}"
    /// </code>
    /// <see cref="Text"/> looks a key up in the <see cref="Current"/> language, <see cref="Format"/> fills in its {0} slots,
    /// and <see cref="Translate"/> takes text as it would be shown and finds it whatever its case, or a pattern it fits
    /// ("12 left" fits "{0} left"): a UI Text with Translate on goes through it. Text missing from a language falls back
    /// to the first language, then to the key. Changing <see cref="Language"/> changes everything shown from the next
    /// frame, and fonts pick up the language's own font files (the @font row) for letters they don't have.
    /// </summary>
    public static class Localization
    {
        /// <summary>The folder under Assets the string tables are read from.</summary>
        public const string Folder = "Localization";

        private static readonly List<Language> _languages = new();
        private static readonly Dictionary<string, string?[]> _rows = new(StringComparer.Ordinal);
        private static readonly Dictionary<string, string> _lowerKeys = new(StringComparer.Ordinal);
        private static readonly List<Pattern> _patterns = new();
        private static readonly Dictionary<string, string> _shown = new(StringComparer.Ordinal);
        private static readonly HashSet<string> _missed = new(StringComparer.Ordinal);
        private static bool _loaded;
        private static string? _language;

        /// <summary>Raised when the language changes (and when the tables are read again).</summary>
        public static event Action? Changed;

        /// <summary>Goes up each time the language or the tables change: anything keeping translated text checks it.</summary>
        public static int Version { get; private set; }

        /// <summary>The languages the tables have, in their columns' order; the first is the one the game is written in.</summary>
        public static IReadOnlyList<Language> Languages
        {
            get
            {
                EnsureLoaded();
                return _languages;
            }
        }

        /// <summary>The language shown now (the first, until one's chosen); null if there are no tables.</summary>
        public static Language? Current
        {
            get
            {
                EnsureLoaded();
                if (_languages.Count == 0) return null;
                return _languages.FirstOrDefault(l => string.Equals(l.Code, _language, StringComparison.OrdinalIgnoreCase)) ?? _languages[0];
            }
        }

        /// <summary>
        /// The code of the language shown ("fr"). Set it to change language; a code the tables don't have shows the first
        /// language. Before any tables, it's "".
        /// </summary>
        public static string Language
        {
            get => Current?.Code ?? _language ?? "";
            set
            {
                if (string.Equals(_language, value, StringComparison.OrdinalIgnoreCase)) return;
                _language = value;
                Touched();
            }
        }

        /// <summary>The language of the computer, as the tables have it ("pt" finds "pt-BR"), else the first language. "" with no tables.</summary>
        public static string SystemLanguage => Closest(CultureInfo.CurrentUICulture.Name) ?? Languages.FirstOrDefault()?.Code ?? "";

        /// <summary>The tables' language nearest <paramref name="code"/>: the same code, else the same language anywhere ("es-MX" finds "es"), or null.</summary>
        public static string? Closest(string code)
        {
            if (string.IsNullOrEmpty(code)) return null;
            Language? same = Languages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
            if (same != null) return same.Code;

            // Chinese is told apart by script: Hans (Simplified) for China and Singapore, Hant (Traditional) elsewhere.
            string wanted = code;
            if (code.StartsWith("zh", StringComparison.OrdinalIgnoreCase) && !code.Contains("Han", StringComparison.OrdinalIgnoreCase))
                wanted = code is "zh-TW" or "zh-HK" or "zh-MO" ? "zh-Hant" : "zh-Hans";
            same = Languages.FirstOrDefault(l => string.Equals(l.Code, wanted, StringComparison.OrdinalIgnoreCase));
            if (same != null) return same.Code;

            string root = code.Split('-')[0];
            return Languages.FirstOrDefault(l => string.Equals(l.Code.Split('-')[0], root, StringComparison.OrdinalIgnoreCase))?.Code;
        }

        /// <summary>Every key the tables have.</summary>
        public static IReadOnlyCollection<string> Keys
        {
            get
            {
                EnsureLoaded();
                return _rows.Keys;
            }
        }

        /// <summary>Whether the tables have <paramref name="key"/>.</summary>
        public static bool Has(string key)
        {
            EnsureLoaded();
            return _rows.ContainsKey(key);
        }

        /// <summary>
        /// What <paramref name="key"/> is in <paramref name="language"/> (its code; the current language if none), falling back
        /// to the first language and then the key itself.
        /// </summary>
        public static string Text(string key, string? language = null)
        {
            EnsureLoaded();
            if (!_rows.TryGetValue(key, out string?[]? row)) return key;
            Language? into = language == null ? Current : _languages.FirstOrDefault(l => string.Equals(l.Code, language, StringComparison.OrdinalIgnoreCase));
            return ValueOf(key, row, into);
        }

        /// <summary>The text of <paramref name="key"/> in the current language with its {0}, {1}... filled in (and any plurals chosen).</summary>
        public static string Format(string key, params object?[] values) => Fill(Text(key), values.Select(v => FormatValue(v)).ToArray(), values);

        /// <summary>
        /// Text as it would be shown, in the current language: found as a key (or as the first language's text) in any case,
        /// an upper-case line coming back in upper case; else fitted to a pattern ("{0} left") whose slots are translated in
        /// turn; else line by line. What isn't found comes back as it was, and is noted in <see cref="Missed"/>.
        /// </summary>
        public static string Translate(string? shown)
        {
            if (string.IsNullOrEmpty(shown)) return shown ?? "";
            EnsureLoaded();
            if (_rows.Count == 0) return shown;
            if (_shown.TryGetValue(shown, out string? known)) return known;

            string translated = Find(shown, 0) ?? Lines(shown) ?? Parts(shown, 0) ?? Miss(shown);
            // Text that changes every frame (timers, counts) mustn't fill the memory: start again now and then.
            if (_shown.Count > 20000) _shown.Clear();
            _shown[shown] = translated;
            return translated;
        }

        /// <summary>
        /// Text <see cref="Translate"/> was given that no key or pattern fits (with letters in it), since the tables were read
        /// or <see cref="ForgetMissed"/>: what's still to translate.
        /// </summary>
        public static IReadOnlyCollection<string> Missed => _missed;

        public static void ForgetMissed() => _missed.Clear();

        /// <summary>Reads the tables again from the Localization folder (as the editor does when one's saved).</summary>
        public static void Reload()
        {
            ClearTables();
            _loaded = true;
            string folder = Application.AssetPath(Folder);
            foreach (string file in AssetFiles.Files(folder).Where(f => f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                try
                {
                    AddTable(AssetFiles.ReadAllText(file), file);
                }
                catch (Exception exception)
                {
                    Log.Warning($"Couldn't read the string table {Path.GetFileName(file)}: {exception.Message}");
                }
            }

            Touched();
        }

        /// <summary>
        /// Adds a string table's text (.csv: a header row of "key" and the language codes, then a row a key). Its languages
        /// join those already read; a key already read gets this table's text where it has some.
        /// </summary>
        public static void AddTable(string csv) => AddTable(csv, null);

        internal static void AddTable(string csv, string? file)
        {
            _loaded = true;
            List<List<string>> rows = Csv.Read(csv);
            if (rows.Count == 0) return;

            // The header names the columns' languages; a language new to the tables is added at the end.
            List<string> header = rows[0];
            var columns = new int[header.Count];
            for (int i = 1; i < header.Count; i++)
            {
                string code = header[i].Trim();
                if (code.Length == 0)
                {
                    columns[i] = -1;
                    continue;
                }

                Language? language = _languages.FirstOrDefault(l => string.Equals(l.Code, code, StringComparison.OrdinalIgnoreCase));
                if (language == null) _languages.Add(language = new Language(code, _languages.Count));
                columns[i] = language.Column;
            }

            for (int r = 1; r < rows.Count; r++)
            {
                List<string> row = rows[r];
                if (row.Count == 0) continue;
                string key = row[0];
                if (key.Length == 0 || key.StartsWith('#')) continue;

                if (key == "@name" || key == "@font")
                {
                    for (int i = 1; i < row.Count && i < columns.Length; i++)
                    {
                        if (columns[i] < 0 || row[i].Trim().Length == 0) continue;
                        Language language = _languages[columns[i]];
                        if (key == "@name") language.Name = row[i].Trim();
                        else language.Fonts = row[i].Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
                    }

                    continue;
                }

                if (file != null) _files.TryAdd(key, file);
                if (!_rows.TryGetValue(key, out string?[]? values))
                {
                    _rows[key] = values = new string?[0];
                    _lowerKeys.TryAdd(key.ToLowerInvariant(), key);
                    if (Pattern.Of(key) is { } pattern) _patterns.Add(pattern);
                }

                for (int i = 1; i < row.Count && i < columns.Length; i++)
                {
                    if (columns[i] < 0 || row[i].Length == 0) continue;
                    if (values.Length <= columns[i]) Array.Resize(ref values, _languages.Count);
                    values[columns[i]] = row[i];
                }

                _rows[key] = values;

                // The first language's own text finds the row too, so a key can be a name ("menu.play") and the text shown "Play".
                if (values.Length > 0 && values[0] is { Length: > 0 } source && source != key) _lowerKeys.TryAdd(source.ToLowerInvariant(), key);
            }

            // The most particular patterns are tried first: the ones with the most words of their own.
            _patterns.Sort((a, b) => b.Literal.CompareTo(a.Literal));
            Touched();
        }

        /// <summary>Forgets every table and the language picked: as if the game had none. Play mode's Stop and tests do this.</summary>
        public static void Clear()
        {
            ClearTables();
            _fontFiles.Clear();
            _loaded = false;
            _language = null;
            Touched();
        }

        private static void ClearTables()
        {
            _files.Clear();
            _languages.Clear();
            _rows.Clear();
            _lowerKeys.Clear();
            _patterns.Clear();
            _missed.Clear();
        }

        private static void EnsureLoaded()
        {
            if (!_loaded) Reload();
        }

        private static void Touched()
        {
            Version++;
            _shown.Clear();
            Changed?.Invoke();
        }

        // ---------------------------------------------------------------- For the editor

        // The file each key was first read from.
        private static readonly Dictionary<string, string> _files = new(StringComparer.Ordinal);

        /// <summary>The file a key was read from, or null (a table added in code).</summary>
        internal static string? FileOf(string key) => _files.GetValueOrDefault(key);

        /// <summary>What a key's cell for a language holds, without falling back: null if it's empty.</summary>
        internal static string? Cell(string key, Language language) =>
            _rows.TryGetValue(key, out string?[]? row) && language.Column < row.Length && row[language.Column] is { Length: > 0 } text ? text : null;

        /// <summary>
        /// Writes <paramref name="text"/> into a key's cell for <paramref name="code"/> in <paramref name="file"/> (a .csv),
        /// adding the row, the language's column or the file itself as needed, then reads the tables again.
        /// </summary>
        internal static void WriteCell(string file, string key, string code, string text)
        {
            List<List<string>> rows = File.Exists(file) ? Csv.Read(File.ReadAllText(file)) : new List<List<string>>();
            if (rows.Count == 0) rows.Add(["key", Languages.FirstOrDefault()?.Code ?? code]);
            List<string> header = rows[0];
            int column = header.FindIndex(1, c => string.Equals(c.Trim(), code, StringComparison.OrdinalIgnoreCase));
            if (column < 0)
            {
                header.Add(code);
                column = header.Count - 1;
            }

            List<string>? row = rows.Skip(1).FirstOrDefault(r => r.Count > 0 && r[0] == key);
            if (row == null) rows.Add(row = [key]);
            while (row.Count <= column) row.Add("");
            row[column] = text;

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, Csv.Write(rows));
            Reload();
        }

        /// <summary>Adds <paramref name="keys"/> as rows of <paramref name="file"/> (made if need be), to be translated; then reads the tables again.</summary>
        internal static void AddKeys(string file, IEnumerable<string> keys)
        {
            List<List<string>> rows = File.Exists(file) ? Csv.Read(File.ReadAllText(file)) : new List<List<string>>();
            if (rows.Count == 0) rows.Add(["key", Languages.FirstOrDefault()?.Code ?? "en"]);
            var have = new HashSet<string>(rows.Skip(1).Where(r => r.Count > 0).Select(r => r[0]), StringComparer.Ordinal);
            foreach (string key in keys.Where(k => !_rows.ContainsKey(k)).OrderBy(k => k, StringComparer.OrdinalIgnoreCase))
            {
                if (have.Add(key)) rows.Add([key]);
            }

            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, Csv.Write(rows));
            Reload();
        }

        // ---------------------------------------------------------------- Looking text up

        private static string ValueOf(string key, string?[] row, Language? language)
        {
            if (language != null && language.Column < row.Length && row[language.Column] is { Length: > 0 } text) return text;
            return row.Length > 0 && row[0] is { Length: > 0 } source ? source : key;
        }

        /// <summary>A row for <paramref name="shown"/>: as it is, or in another case. Its text, put in the same case as what was shown.</summary>
        private static string? Whole(string shown)
        {
            if (_rows.TryGetValue(shown, out string?[]? row)) return ValueOf(shown, row, Current);
            if (!_lowerKeys.TryGetValue(shown.ToLowerInvariant(), out string? key)) return null;
            return Cased(ValueOf(key, _rows[key], Current), shown);
        }

        /// <summary><paramref name="text"/> in upper case if <paramref name="like"/> is all upper case, with a capital if it starts with one.</summary>
        private static string Cased(string text, string like)
        {
            bool anyLetter = false, allUpper = true;
            foreach (char c in like)
            {
                if (!char.IsLetter(c)) continue;
                anyLetter = true;
                if (char.IsLower(c)) allUpper = false;
            }

            CultureInfo culture = Current?.Culture ?? CultureInfo.InvariantCulture;
            if (anyLetter && allUpper && like.Count(char.IsLetter) > 1) return text.ToUpper(culture);
            if (anyLetter && char.IsUpper(like.First(char.IsLetter)) && text.Length > 0 && char.IsLower(text[0])) return char.ToUpper(text[0], culture) + text[1..];
            return text;
        }

        /// <summary>
        /// The translation of <paramref name="shown"/> as a key or a pattern, or null. <paramref name="depth"/> counts how deep
        /// in a pattern's slots it is.
        /// </summary>
        private static string? Find(string shown, int depth)
        {
            if (Whole(shown) is { } whole) return whole;
            if (depth > 3 || !HasLetter(shown)) return null;

            foreach (Pattern pattern in _patterns)
            {
                if (pattern.Match(shown) is not { } parts) continue;

                // Each slot is translated in turn (a name, another pattern); what isn't found stays as it was.
                var filled = new string[parts.Length];
                for (int i = 0; i < parts.Length; i++) filled[i] = HasLetter(parts[i]) ? Find(parts[i], depth + 1) ?? parts[i] : parts[i];
                string text = ValueOf(pattern.Key, _rows[pattern.Key], Current);
                return Cased(Fill(text, filled, filled), shown);
            }

            return null;
        }

        /// <summary>Several lines, each translated on its own; null if it's one line, or none of them is found.</summary>
        private static string? Lines(string shown)
        {
            if (!shown.Contains('\n')) return null;
            string[] lines = shown.Split('\n');
            bool any = false;
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].Trim().Length == 0) continue;
                string line = Translate(lines[i]);
                any |= line != lines[i] || Has(lines[i]);
                lines[i] = line;
            }

            return any ? string.Join('\n', lines) : null;
        }

        /// <summary>
        /// Marks that join two pieces of text into one line ("ZONE 3  ·  ROUND 2", "Rare: does more"): text no key or pattern
        /// fits is split at the first of these it has and each side translated on its own. A colon only splits once. A key's
        /// slot doesn't reach past one unless the key has it too, so set these before the tables are read.
        /// </summary>
        public static List<string> Separators { get; } = ["·", "|", ": "];

        /// <summary>The two sides of the first separator in <paramref name="shown"/>, each translated; null if neither is found.</summary>
        private static string? Parts(string shown, int depth)
        {
            if (depth > 4) return null;
            foreach (string separator in Separators)
            {
                int at = shown.IndexOf(separator, StringComparison.Ordinal);
                if (at <= 0 || at + separator.Length >= shown.Length) continue;
                string before = shown[..at], after = shown[(at + separator.Length)..];
                string? left = Piece(before, depth), right = Piece(after, depth);
                if (left == null && right == null) continue;
                return (left ?? before) + separator + (right ?? after);
            }

            return null;
        }

        /// <summary>One side of a separator, its spaces kept: translated whole, by pattern, or split again; null if none of it is found.</summary>
        private static string? Piece(string piece, int depth)
        {
            string trimmed = piece.Trim();
            if (trimmed.Length == 0 || !HasLetter(trimmed)) return null;
            string? found = Find(trimmed, 0) ?? Parts(trimmed, depth + 1);
            if (found == null) return null;
            int lead = piece.Length - piece.TrimStart().Length, trail = piece.Length - piece.TrimEnd().Length;
            return piece[..lead] + found + piece[(piece.Length - trail)..];
        }

        private static string Miss(string shown)
        {
            if (HasLetter(shown) && _missed.Count < 5000) _missed.Add(shown);
            return shown;
        }

        private static bool HasLetter(string text)
        {
            foreach (char c in text)
            {
                if (char.IsLetter(c)) return true;
            }

            return false;
        }

        // ---------------------------------------------------------------- Filling in

        private static string FormatValue(object? value) => value switch
        {
            null => "",
            IFormattable formattable => formattable.ToString(null, Current?.Culture ?? CultureInfo.InvariantCulture),
            _ => value.ToString() ?? ""
        };

        private static readonly Regex _plural = new(@"\{(\d+),\s*plural,", RegexOptions.Compiled);
        private static readonly Regex _slot = new(@"\{(\d+)\}", RegexOptions.Compiled);

        /// <summary>
        /// Fills {0}, {1}... in <paramref name="text"/> with <paramref name="shown"/>, after choosing plural forms written
        /// ICU's way: "{0, plural, one {# kill} other {# kills}}" (# is the number).
        /// </summary>
        private static string Fill(string text, string[] shown, object?[] values)
        {
            Match plural;
            int guard = 0;
            while ((plural = _plural.Match(text)).Success && guard++ < 16)
            {
                int index = int.Parse(plural.Groups[1].Value, CultureInfo.InvariantCulture);
                int end = Closing(text, plural.Index);
                if (end < 0) break;
                string forms = text[(plural.Index + plural.Length)..end];
                string number = index < shown.Length ? shown[index] : "";
                double amount = index < values.Length && values[index] is IConvertible convertible && double.TryParse(Convert.ToString(convertible, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out double n) ? n
                    : double.TryParse(number, NumberStyles.Float, Current?.Culture ?? CultureInfo.InvariantCulture, out double parsed) ? parsed : 0;
                string chosen = Choose(forms, PluralOf(Current?.Code ?? "en", amount)).Replace("#", number);
                text = text[..plural.Index] + chosen + text[(end + 1)..];
            }

            return _slot.Replace(text, m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is var i && i < shown.Length ? shown[i] : m.Value);
        }

        /// <summary>Where the brace closing the one at <paramref name="open"/> is, or -1.</summary>
        private static int Closing(string text, int open)
        {
            int depth = 0;
            for (int i = open; i < text.Length; i++)
            {
                if (text[i] == '{') depth++;
                else if (text[i] == '}' && --depth == 0) return i;
            }

            return -1;
        }

        /// <summary>The form for <paramref name="category"/> from "one {...} few {...} other {...}", else other's.</summary>
        private static string Choose(string forms, string category)
        {
            var found = new Dictionary<string, string>(StringComparer.Ordinal);
            int i = 0;
            while (i < forms.Length)
            {
                while (i < forms.Length && char.IsWhiteSpace(forms[i])) i++;
                int nameStart = i;
                while (i < forms.Length && forms[i] != '{' && !char.IsWhiteSpace(forms[i])) i++;
                string name = forms[nameStart..i];
                while (i < forms.Length && char.IsWhiteSpace(forms[i])) i++;
                if (i >= forms.Length || forms[i] != '{') break;
                int end = Closing(forms, i);
                if (end < 0) break;
                found[name] = forms[(i + 1)..end];
                i = end + 1;
            }

            return found.TryGetValue(category, out string? form) ? form : found.TryGetValue("other", out string? other) ? other : "";
        }

        /// <summary>
        /// Which plural form a number takes in a language, as the Unicode CLDR has it: "one", "few", "many" or "other".
        /// Known for English, German, Spanish, Portuguese, French, Italian, Dutch, Russian, Ukrainian, Polish, Czech, and
        /// Chinese, Japanese and Korean (which have no plurals); other languages are treated as English.
        /// </summary>
        public static string PluralOf(string language, double number)
        {
            string root = language.Split('-')[0].ToLowerInvariant();
            bool whole = number == Math.Floor(number);
            long n = (long)Math.Abs(Math.Floor(number));
            long ten = n % 10, hundred = n % 100;
            switch (root)
            {
                case "zh" or "ja" or "ko" or "th" or "vi" or "id":
                    return "other";
                case "fr":
                    return n is 0 or 1 ? "one" : "other";
                case "pt" when language.Equals("pt-PT", StringComparison.OrdinalIgnoreCase):
                    return whole && n == 1 ? "one" : "other";
                case "pt":
                    return n is 0 or 1 ? "one" : "other";
                case "ru" or "uk" or "be":
                    if (!whole) return "other";
                    if (ten == 1 && hundred != 11) return "one";
                    if (ten is >= 2 and <= 4 && hundred is < 12 or > 14) return "few";
                    return "many";
                case "pl":
                    if (!whole) return "other";
                    if (n == 1) return "one";
                    if (ten is >= 2 and <= 4 && hundred is < 12 or > 14) return "few";
                    return "many";
                case "cs" or "sk":
                    if (!whole) return "many";
                    return n == 1 ? "one" : n is >= 2 and <= 4 ? "few" : "other";
                default:
                    return whole && n == 1 ? "one" : "other";
            }
        }

        // ---------------------------------------------------------------- Fonts

        private static readonly Dictionary<string, byte[]?> _fontFiles = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The font files for letters a font of <paramref name="weight"/> hasn't got, in the order they're tried: the current
        /// language's own, then every other language's (so a friend's name in another script still shows), each language's
        /// nearest that weight first. Files that can't be read are left out.
        /// </summary>
        internal static IReadOnlyList<byte[]> FallbackFonts(int weight)
        {
            var files = new List<byte[]>();
            if (Current is not { } current) return files;
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Language language in _languages.Where(l => l == current).Concat(_languages.Where(l => l != current)))
            {
                var mine = new List<byte[]>();
                foreach (string path in language.Fonts)
                {
                    if (seen.Add(path) && FontFile(path) is { } bytes) mine.Add(bytes);
                }

                files.AddRange(mine.OrderBy(f => Math.Abs(UI.Font.WeightOf(f) - weight)));
            }

            return files;
        }

        /// <summary>Says which fallback fonts are in use now, so a font knows when to change its own: the current language's code and the tables' version.</summary>
        internal static string FontsKey => _languages.Count == 0 ? "" : $"{Current?.Code}|{_languages.Sum(l => l.Fonts.Count)}";

        private static byte[]? FontFile(string path)
        {
            if (_fontFiles.TryGetValue(path, out byte[]? known)) return known;
            byte[]? bytes = null;
            try
            {
                string full = Path.IsPathRooted(path) ? path : Application.AssetPath(path.Split('/', '\\'));
                if (AssetFiles.Exists(full)) bytes = AssetFiles.ReadAllBytes(full);
                else Log.Warning($"The string tables name a font that isn't there: {path}");
            }
            catch (Exception exception)
            {
                Log.Warning($"Couldn't read the font {path}: {exception.Message}");
            }

            _fontFiles[path] = bytes;
            return bytes;
        }

        // ---------------------------------------------------------------- Patterns

        /// <summary>A key with slots ("{0} left", "Wave {0} of {1}"): what it takes to fit text to it.</summary>
        private sealed class Pattern
        {
            public required string Key { get; init; }
            public required Regex Regex { get; init; }
            public required int[] Slots { get; init; }
            public required string[] Pieces { get; init; }

            /// <summary>How many letters and marks of its own it has: patterns with more are tried first.</summary>
            public int Literal { get; init; }

            public static Pattern? Of(string key)
            {
                MatchCollection slots = _slot.Matches(key);
                if (slots.Count == 0) return null;

                // A slot doesn't reach across lines, or past a separator ("·", ": "), unless the key itself has one: such
                // text is split at the separator instead (see Parts).
                string[] blocked = Separators.Append("\n").Where(s => s.Length > 0 && !key.Contains(s, StringComparison.Ordinal)).ToArray();
                string slotRegex = blocked.Length == 0 ? @"([\s\S]+?)" : "((?:(?!" + string.Join('|', blocked.Select(Regex.Escape)) + @")[\s\S])+?)";
                var regex = new StringBuilder("^");
                var pieces = new List<string>();
                var order = new List<int>();
                int at = 0;
                foreach (Match slot in slots)
                {
                    string piece = key[at..slot.Index];
                    pieces.Add(piece);
                    regex.Append(Regex.Escape(piece)).Append(slotRegex);
                    order.Add(int.Parse(slot.Groups[1].Value, CultureInfo.InvariantCulture));
                    at = slot.Index + slot.Length;
                }

                pieces.Add(key[at..]);
                regex.Append(Regex.Escape(key[at..])).Append('$');

                // A pattern needs some words of its own, or it would fit almost anything ("{0} {1}").
                int literal = pieces.Sum(p => p.Count(c => !char.IsWhiteSpace(c)));
                if (!pieces.Any(p => p.Any(char.IsLetter)) && literal < 2) return null;
                return new Pattern
                {
                    Key = key,
                    Regex = new Regex(regex.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant),
                    Slots = order.ToArray(),
                    Pieces = pieces.Where(p => p.Length > 0).ToArray(),
                    Literal = literal
                };
            }

            /// <summary>What fills each slot, by the slot's number, if <paramref name="shown"/> fits; else null.</summary>
            public string[]? Match(string shown)
            {
                // A quick look for its words, in any case, before the regular expression.
                foreach (string piece in Pieces)
                {
                    if (shown.IndexOf(piece, StringComparison.OrdinalIgnoreCase) < 0) return null;
                }

                Match match = Regex.Match(shown);
                if (!match.Success) return null;
                var parts = new string[Slots.Max() + 1];
                for (int i = 0; i < Slots.Length; i++) parts[Slots[i]] = match.Groups[i + 1].Value;
                for (int i = 0; i < parts.Length; i++) parts[i] ??= "";
                return parts;
            }
        }

        // ---------------------------------------------------------------- CSV

        /// <summary>Comma-separated values as spreadsheets write them: quotes round values with commas, quotes or line breaks.</summary>
        internal static class Csv
        {
            public static List<List<string>> Read(string text)
            {
                var rows = new List<List<string>>();
                var row = new List<string>();
                var value = new StringBuilder();
                bool quoted = false, any = false;
                int i = 0;
                if (text.Length > 0 && text[0] == '﻿') i = 1;
                for (; i < text.Length; i++)
                {
                    char c = text[i];
                    if (quoted)
                    {
                        if (c == '"' && i + 1 < text.Length && text[i + 1] == '"')
                        {
                            value.Append('"');
                            i++;
                        }
                        else if (c == '"') quoted = false;
                        else if (c != '\r') value.Append(c);
                        continue;
                    }

                    switch (c)
                    {
                        case '"':
                            quoted = true;
                            any = true;
                            break;
                        case ',':
                            row.Add(value.ToString());
                            value.Clear();
                            any = true;
                            break;
                        case '\n':
                            row.Add(value.ToString());
                            value.Clear();
                            if (any || row.Count > 1 || row[0].Length > 0) rows.Add(row);
                            row = new List<string>();
                            any = false;
                            break;
                        case '\r':
                            break;
                        default:
                            value.Append(c);
                            any = true;
                            break;
                    }
                }

                if (any || value.Length > 0)
                {
                    row.Add(value.ToString());
                    rows.Add(row);
                }

                return rows;
            }

            /// <summary>One value as a cell: quoted if it has a comma, a quote, a line break or spaces at either end.</summary>
            public static string Cell(string value) =>
                value.IndexOfAny([',', '"', '\n', '\r']) >= 0 || (value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1])))
                    ? "\"" + value.Replace("\"", "\"\"") + "\""
                    : value;

            public static string Write(IEnumerable<IEnumerable<string>> rows) => string.Join("\n", rows.Select(r => string.Join(",", r.Select(Cell)))) + "\n";
        }
    }
}
