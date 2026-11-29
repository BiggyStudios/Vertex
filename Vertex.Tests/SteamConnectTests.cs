using Vertex.Networking;

namespace Vertex.Tests
{
    /// <summary>
    /// What a Steam room tells friends of everyone in it: how to join (rich presence "connect"), which Steam hands back to
    /// the game on its command line or to the running game. Steam itself isn't there in tests, so only the words are checked.
    /// </summary>
    public class SteamConnectTests
    {
        [Fact]
        public void A_connect_string_names_the_lobby_and_reads_back()
        {
            Assert.Equal("+connect_lobby 109775241234567890", SteamTransport.ConnectString(109775241234567890));
            Assert.Equal(109775241234567890ul, SteamTransport.LobbyIn(SteamTransport.ConnectString(109775241234567890)));
        }

        [Theory]
        [InlineData("-lan +connect_lobby 42 -windowed", 42ul)]
        [InlineData("+CONNECT_LOBBY  7", 7ul)]
        [InlineData("+connect_lobby", 0ul)]
        [InlineData("+connect_lobby nope", 0ul)]
        [InlineData("", 0ul)]
        [InlineData(null, 0ul)]
        public void A_lobby_is_found_in_whatever_steam_passes_on(string? connect, ulong lobby)
        {
            Assert.Equal(lobby, SteamTransport.LobbyIn(connect));
        }
    }
}
