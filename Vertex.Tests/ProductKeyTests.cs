namespace Vertex.Tests
{
    /// <summary>Keys in tester builds: made with the secret half of a signing key, checked by the build with the other.</summary>
    public class ProductKeyTests : EngineTest
    {
        private static readonly DateOnly _today = new(2026, 11, 28);
        private static readonly (string Secret, string Public) _signing = ProductKeys.NewSigningKey();

        private static ProductKey? Check(string key, out KeyProblem problem, DateOnly? on = null) =>
            ProductKeys.Check(key, _signing.Public, on ?? _today, out problem);

        [Fact]
        public void A_key_says_who_it_was_made_for_and_until_when_and_reads_back_however_its_written()
        {
            string key = ProductKeys.Make(_signing.Secret, 7, "Sam", new DateOnly(2026, 12, 31));
            Assert.Matches("^[0-9A-Z]{5}(-[0-9A-Z]{1,5})+$", key);
            Assert.True(ProductKeys.Matches(_signing.Secret, _signing.Public));

            Assert.Equal(new ProductKey(7, "Sam", new DateOnly(2026, 12, 31)), Check(key, out KeyProblem problem));
            Assert.Equal(KeyProblem.None, problem);

            // Lower case, without its dashes, broken over lines, or with O and I for 0 and 1, it's the same key.
            string written = key.ToLowerInvariant().Replace("-", "").Insert(20, "\n  ").Replace('0', 'o').Replace('1', 'i');
            Assert.Equal(7, Check(written, out _)?.Number);

            // One that never stops, with a long name cut to fit.
            ProductKey? always = Check(ProductKeys.Make(_signing.Secret, ProductKeys.MaxNumber, "Somebody with a very long name indeed", null), out _);
            Assert.Null(always?.Expires);
            Assert.Equal(ProductKeys.MaxNumber, always?.Number);
            Assert.Equal("Somebody with a very lon", always?.Name);
        }

        [Fact]
        public void Keys_that_are_changed_cut_short_made_for_another_game_or_run_out_arent_taken()
        {
            string key = ProductKeys.Make(_signing.Secret, 3, "Alex", new DateOnly(2026, 12, 1));

            // One letter changed.
            int at = key.Length / 2;
            if (key[at] == '-') at++;
            char other = key[at] == 'A' ? 'B' : 'A';
            Assert.Null(Check(key[..at] + other + key[(at + 1)..], out KeyProblem changed));
            Assert.Equal(KeyProblem.NotForThisGame, changed);

            Assert.Null(Check(key[..^6], out KeyProblem cut));
            Assert.Equal(KeyProblem.NotForThisGame, cut);
            Assert.Null(Check("hello there", out KeyProblem nonsense));
            Assert.Equal(KeyProblem.NotAKey, nonsense);

            (string otherSecret, _) = ProductKeys.NewSigningKey();
            Assert.Null(Check(ProductKeys.Make(otherSecret, 3, "Alex", null), out KeyProblem stranger));
            Assert.Equal(KeyProblem.NotForThisGame, stranger);

            // Good on its last day, not after; it still reads, to say who it was for.
            Assert.NotNull(Check(key, out _, on: new DateOnly(2026, 12, 1)));
            Assert.Null(Check(key, out KeyProblem late, on: new DateOnly(2026, 12, 2)));
            Assert.Equal(KeyProblem.Expired, late);
            Assert.Equal("Alex", ProductKeys.Read(key, _signing.Public)?.Name);
        }

        [Fact]
        public void A_tester_build_runs_its_game_until_its_key_runs_out_then_says_why_it_cant_start()
        {
            var settings = new PlayerSettings { Name = "Coin Grab", StartScene = "Scenes/Main.scene" };
            BuiltGame.Apply(settings);
            DateOnly today = DateOnly.FromDateTime(DateTime.Now);

            // A build for everyone.
            Assert.IsNotType<CantStart>(BuiltGame.GameFor(settings, null, null, null));
            Assert.Null(ProductKeys.Current);

            // Made for Sam, till next week: the game runs, and knows who it's for.
            string good = ProductKeys.Make(_signing.Secret, 2, "Sam", today.AddDays(7));
            Game game = BuiltGame.GameFor(settings, null, good, _signing.Public);
            Assert.Equal("Scenes/Main.scene", game.StartScene);
            Assert.Equal("Sam", ProductKeys.Current?.Name);

            // Ran out yesterday.
            string old = ProductKeys.Make(_signing.Secret, 3, "Jo", today.AddDays(-1));
            CantStart ran = Assert.IsType<CantStart>(BuiltGame.GameFor(settings, null, old, _signing.Public));
            Assert.Null(ProductKeys.Current);
            Assert.Contains("Coin Grab", ran.Reason);
            Assert.Contains("Jo", ran.Reason);

            // Its key swapped for one another game made.
            string stranger = ProductKeys.Make(ProductKeys.NewSigningKey().Secret, 4, "Sam", null);
            Assert.Contains("changed or damaged", Assert.IsType<CantStart>(BuiltGame.GameFor(settings, null, stranger, _signing.Public)).Reason);
        }
    }
}
