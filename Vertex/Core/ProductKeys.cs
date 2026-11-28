using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Vertex
{
    /// <summary>Why a build's key doesn't let it start.</summary>
    public enum KeyProblem
    {
        None,

        /// <summary>It isn't a key at all: damaged, or cut short.</summary>
        NotAKey,

        /// <summary>It's shaped like a key, but not one this game's signing key made (or it's been changed).</summary>
        NotForThisGame,

        /// <summary>It was good until the day it was made to stop.</summary>
        Expired
    }

    /// <summary>What a key says: its number, who it was made for, and the last day it works (none for a key that doesn't stop).</summary>
    public sealed record ProductKey(int Number, string Name, DateOnly? Expires);

    /// <summary>
    /// Builds made for one tester (Build Game › For a Tester): the editor puts a key in the build's program saying who
    /// it's for and the last day it works, signed with a secret only the game's maker has (kept by the editor, never in
    /// the project). The build checks it as it starts, with the other half of the signing key, which can check a key but
    /// not make one: past its last day, or with its key changed, it shows why it can't start instead of the game. Players
    /// never type anything, and the game's code needn't do anything either (it can show <see cref="Current"/>).
    /// <para>
    /// It keeps honest people honest rather than stopping someone set on it: a copy of the build works for whoever it's
    /// passed to until it runs out, and the check is in the program, which can be changed.
    /// </para>
    /// </summary>
    public static class ProductKeys
    {
        private const byte FormatVersion = 1;
        private const int SignatureSize = 64;
        private const int MaxNameBytes = 24;
        private const int HeaderSize = 7;

        /// <summary>The longest name a key can carry, in bytes of UTF-8.</summary>
        public const int MaxName = MaxNameBytes;

        /// <summary>The highest number a key can have.</summary>
        public const int MaxNumber = 0xFFFFFF;

        // Days are counted from here, so the last day fits in two bytes (up to 2204).
        private static readonly DateOnly _firstDay = new(2025, 1, 1);

        // Crockford's base 32: no I, L, O or U, so a key can't be misread.
        private const string Digits = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";

        /// <summary>Who this build was made for and until when: null for a build made for everyone (and in the editor).</summary>
        public static ProductKey? Current { get; private set; }

        /// <summary>
        /// Checks the key a build was made with against the half of its signing key that checks keys, today. If it's good,
        /// it's <see cref="Current"/>; otherwise says why not.
        /// </summary>
        internal static KeyProblem Use(string key, string publicKey)
        {
            Current = Check(key, publicKey, DateOnly.FromDateTime(DateTime.Now), out KeyProblem problem);
            return problem;
        }

        /// <summary>What <paramref name="text"/> says, if it's a key made with the other half of <paramref name="publicKey"/>, whatever the day; null if it isn't.</summary>
        public static ProductKey? Read(string text, string publicKey)
        {
            byte[]? bytes = Decode(text);
            if (bytes == null || bytes.Length < HeaderSize + SignatureSize || bytes[0] != FormatVersion) return null;

            int nameLength = bytes[6];
            if (nameLength > MaxNameBytes || bytes.Length != HeaderSize + nameLength + SignatureSize) return null;

            int payload = HeaderSize + nameLength;
            if (!Verify(publicKey, bytes.AsSpan(0, payload), bytes.AsSpan(payload))) return null;

            int number = bytes[1] << 16 | bytes[2] << 8 | bytes[3];
            int days = BinaryPrimitives.ReadUInt16BigEndian(bytes.AsSpan(4));
            string name = Encoding.UTF8.GetString(bytes, HeaderSize, nameLength);
            return new ProductKey(number, name, days == 0 ? null : _firstDay.AddDays(days - 1));
        }

        /// <summary>What <paramref name="text"/> says, if it's a key made with the other half of <paramref name="publicKey"/> that still works on <paramref name="today"/>; null and why not otherwise.</summary>
        public static ProductKey? Check(string text, string publicKey, DateOnly today, out KeyProblem problem)
        {
            ProductKey? key = Read(text, publicKey);
            problem = key != null ? KeyProblem.None
                : Decode(text) is { Length: >= HeaderSize + SignatureSize } ? KeyProblem.NotForThisGame
                : KeyProblem.NotAKey;
            if (key?.Expires is { } last && today > last)
            {
                problem = KeyProblem.Expired;
                return null;
            }

            return key;
        }

        // ---------------------------------------------------------------- Making keys

        /// <summary>
        /// A new signing key for a game: the secret half that makes keys (keep it to yourself, and safe: without it no more
        /// keys can be made that this game takes), and the half that checks them, which goes in the game. Both are base 64.
        /// </summary>
        public static (string Secret, string Public) NewSigningKey()
        {
            using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            return (Convert.ToBase64String(ecdsa.ExportPkcs8PrivateKey()), Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()));
        }

        /// <summary>
        /// A key numbered <paramref name="number"/>, for <paramref name="name"/> (cut to fit), that works until the end of
        /// <paramref name="expires"/> (or always), signed with the secret half of a signing key.
        /// </summary>
        public static string Make(string secret, int number, string name, DateOnly? expires)
        {
            if (number < 0 || number > MaxNumber) throw new ArgumentOutOfRangeException(nameof(number), $"A key's number is from 0 to {MaxNumber}.");
            if (expires is { } day && (day < _firstDay || day.DayNumber - _firstDay.DayNumber + 1 > ushort.MaxValue)) throw new ArgumentOutOfRangeException(nameof(expires));

            byte[] nameBytes = Fit(name.Trim());
            var payload = new byte[HeaderSize + nameBytes.Length];
            payload[0] = FormatVersion;
            payload[1] = (byte)(number >> 16);
            payload[2] = (byte)(number >> 8);
            payload[3] = (byte)number;
            BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), (ushort)(expires is { } last ? last.DayNumber - _firstDay.DayNumber + 1 : 0));
            payload[6] = (byte)nameBytes.Length;
            nameBytes.CopyTo(payload, HeaderSize);

            using var ecdsa = ECDsa.Create();
            ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(secret), out _);
            byte[] signature = ecdsa.SignData(payload, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            return Encode([.. payload, .. signature]);
        }

        /// <summary>Whether <paramref name="publicKey"/> is the checking half of <paramref name="secret"/>.</summary>
        public static bool Matches(string secret, string publicKey)
        {
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportPkcs8PrivateKey(Convert.FromBase64String(secret), out _);
                return Convert.ToBase64String(ecdsa.ExportSubjectPublicKeyInfo()) == publicKey;
            }
            catch (Exception exception) when (exception is FormatException or CryptographicException)
            {
                return false;
            }
        }

        // ---------------------------------------------------------------- Inside

        /// <summary>Back to a build made for everyone. For tests.</summary>
        internal static void Reset() => Current = null;

        private static bool Verify(string publicKey, ReadOnlySpan<byte> payload, ReadOnlySpan<byte> signature)
        {
            if (publicKey.Length == 0) return false;
            try
            {
                using var ecdsa = ECDsa.Create();
                ecdsa.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
                return ecdsa.VerifyData(payload, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            catch (Exception exception) when (exception is FormatException or CryptographicException)
            {
                return false;
            }
        }

        /// <summary>The name as UTF-8, cut at a whole letter to fit.</summary>
        private static byte[] Fit(string name)
        {
            while (Encoding.UTF8.GetByteCount(name) > MaxNameBytes) name = name[..^1];
            return Encoding.UTF8.GetBytes(name);
        }

        /// <summary>Base 32 in groups of five, joined with dashes.</summary>
        private static string Encode(byte[] bytes)
        {
            var text = new StringBuilder();
            int buffer = 0, bits = 0, written = 0;
            void Put(int digit)
            {
                if (written > 0 && written % 5 == 0) text.Append('-');
                text.Append(Digits[digit]);
                written++;
            }

            foreach (byte b in bytes)
            {
                buffer = buffer << 8 | b;
                bits += 8;
                while (bits >= 5)
                {
                    bits -= 5;
                    Put(buffer >> bits & 31);
                }
            }

            if (bits > 0) Put(buffer << (5 - bits) & 31);
            return text.ToString();
        }

        /// <summary>
        /// The bytes of a key in any case, with or without its dashes and with spaces or line breaks
        /// anywhere; O is read as 0 and I or L as 1. Null if it has anything else in it.
        /// </summary>
        private static byte[]? Decode(string text)
        {
            var bytes = new List<byte>(text.Length * 5 / 8);
            int buffer = 0, bits = 0;
            foreach (char c in text)
            {
                if (c == '-' || char.IsWhiteSpace(c)) continue;
                char upper = char.ToUpperInvariant(c) switch
                {
                    'O' => '0',
                    'I' or 'L' => '1',
                    var other => other
                };

                int digit = Digits.IndexOf(upper);
                if (digit < 0) return null;
                buffer = (buffer << 5 | digit) & 0xFFFF;
                bits += 5;
                if (bits >= 8)
                {
                    bits -= 8;
                    bytes.Add((byte)(buffer >> bits));
                }
            }

            return bytes.ToArray();
        }
    }
}
