using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Vertex.Editor.Editing
{
    /// <summary>A tester build that's been made (its key), as the list in File › Tester Builds shows it.</summary>
    public sealed class IssuedKey
    {
        public int Number { get; set; }
        public string Name { get; set; } = "";
        public DateOnly Made { get; set; }
        public DateOnly? Expires { get; set; }
        public string Key { get; set; } = "";
    }

    /// <summary>
    /// The keys put in builds made for one tester (see <see cref="ProductKeys"/>). The secret half of the project's
    /// signing key, and the list of keys made with it, are kept on this computer in the user's application data, never in
    /// the project, so they don't go wherever the project's shared. The project keeps only the half that checks keys.
    /// <para>
    /// A signing key is made the first time one's needed. On a computer without the secret half, a new one is made:
    /// builds already given out carry their own key and its checking half, so they keep working till they run out.
    /// </para>
    /// </summary>
    public static class TesterKeys
    {
        private const string SecretFile = "signing.key";
        private const string IssuedFile = "keys.json";

        private static readonly JsonSerializerOptions _json = new() { WriteIndented = true };

        /// <summary>Where every project's signing keys are kept. Tests point it somewhere of their own.</summary>
        public static string Folder { get; set; } =
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Vertex", "Signing Keys");

        /// <summary>The folder for the signing key the project's settings name, named from its checking half.</summary>
        public static string FolderFor(ProjectSettings settings)
        {
            byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(settings.KeyCheck));
            return Path.Combine(Folder, Convert.ToHexString(hash, 0, 6).ToLowerInvariant());
        }

        /// <summary>The secret half of the project's signing key, if it has one and it's on this computer.</summary>
        public static string? SecretFor(ProjectSettings settings)
        {
            if (settings.KeyCheck.Length == 0) return null;
            string file = Path.Combine(FolderFor(settings), SecretFile);
            if (!File.Exists(file)) return null;
            string secret = File.ReadAllText(file).Trim();
            return ProductKeys.Matches(secret, settings.KeyCheck) ? secret : null;
        }

        /// <summary>Why a tester build can't be made as the settings are, or null if it can.</summary>
        public static string? Problem(ProjectSettings settings) =>
            settings.TesterName.Trim().Length == 0 ? "A tester build needs the name of who it's for: type it in Build Game." : null;

        /// <summary>
        /// A new key for <paramref name="name"/> that works until the end of <paramref name="expires"/> (or always),
        /// numbered one after the last and added to the list, signed with the project's signing key (made now if it has
        /// none here, which changes its settings: save them after).
        /// </summary>
        public static IssuedKey Make(ProjectSettings settings, string name, DateOnly? expires)
        {
            string secret = SecretFor(settings) ?? MakeSigningKey(settings);
            List<IssuedKey> issued = Issued(settings);
            int number = issued.Count == 0 ? 1 : issued.Max(k => k.Number) + 1;
            var key = new IssuedKey
            {
                Number = number,
                Name = name.Trim(),
                Made = DateOnly.FromDateTime(DateTime.Now),
                Expires = expires,
                Key = ProductKeys.Make(secret, number, name, expires)
            };

            issued.Add(key);
            File.WriteAllText(Path.Combine(FolderFor(settings), IssuedFile), JsonSerializer.Serialize(issued.OrderBy(k => k.Number), _json));
            return key;
        }

        /// <summary>The key for the next tester build, as the settings say: who for, and for how many days from today.</summary>
        public static IssuedKey MakeForBuild(ProjectSettings settings) =>
            Make(settings, settings.TesterName, settings.TesterDays > 0 ? DateOnly.FromDateTime(DateTime.Now).AddDays(settings.TesterDays) : null);

        /// <summary>The tester builds made with the project's signing key on this computer, newest first.</summary>
        public static List<IssuedKey> Issued(ProjectSettings settings)
        {
            string file = Path.Combine(FolderFor(settings), IssuedFile);
            if (settings.KeyCheck.Length == 0 || !File.Exists(file)) return [];
            try
            {
                return (JsonSerializer.Deserialize<List<IssuedKey>>(File.ReadAllText(file), _json) ?? []).OrderByDescending(k => k.Number).ToList();
            }
            catch (JsonException exception)
            {
                Log.Warning($"Couldn't read the list of tester builds: {exception.Message}");
                return [];
            }
        }

        /// <summary>Gives the project a new signing key, kept on this computer, and returns its secret half.</summary>
        private static string MakeSigningKey(ProjectSettings settings)
        {
            (string secret, string check) = ProductKeys.NewSigningKey();
            settings.KeyCheck = check;

            string folder = FolderFor(settings);
            Directory.CreateDirectory(folder);
            File.WriteAllText(Path.Combine(folder, SecretFile), secret);
            File.WriteAllText(Path.Combine(folder, "About.txt"),
                $"The signing key for {settings.Name}'s tester builds, made {DateTime.Now:d MMMM yyyy}, and the list of builds made with it. "
                + "Keep it to yourself: anyone with it can make keys for your game.\n");
            return secret;
        }
    }
}
