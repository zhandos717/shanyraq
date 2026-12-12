using System.Text.Json.Nodes;
using Shanyraq.Core;

namespace Shanyraq.Core.Tests;

public class SecurityTests
{
    private static JsonObject Reparse(byte[] header) => Frames.ParseHeader(header[..^1])!;

    [Fact]
    public void Sealed_header_verifies_after_the_wire_round_trip()
    {
        var c = new TeacherClient("Кабинет 7", "Құпия");
        var h = Reparse(c.Header("input", new JsonObject { ["events"] = new JsonArray(new JsonObject { ["t"] = "move", ["x"] = 0.25, ["y"] = 10 }), ["text"] = "Сәлем" }));
        Assert.True(Signer.VerifyRequest(h, "Кабинет 7", "Құпия"));
        Assert.True(Signer.Verify(h, "Кабинет 7", "Құпия")); // older agents still accept it
    }

    [Fact]
    public void Changing_the_command_of_a_captured_header_is_rejected()
    {
        var h = Reparse(new TeacherClient("214", "secret").Header("screen", new JsonObject { ["small"] = 1 }));
        h["cmd"] = "shutdown";
        Assert.False(Signer.VerifyRequest(h, "214", "secret"));
        var g = Reparse(new TeacherClient("214", "secret").Header("kill", new JsonObject { ["names"] = new JsonArray("chrome.exe") }));
        ((JsonArray)g["names"]!).Add("explorer.exe");
        Assert.False(Signer.VerifyRequest(g, "214", "secret"));
    }

    [Fact]
    public void Legacy_header_without_sig2_is_rejected()
    {
        var h = Signer.Signed("214", "secret");
        h["cmd"] = "shutdown";
        Assert.False(Signer.VerifyRequest(h, "214", "secret"));
    }

    [Fact]
    public void Same_request_is_accepted_only_once()
    {
        var guard = new ReplayGuard();
        var bytes = new TeacherClient("214", "secret").Header("lock");
        Assert.True(Signer.VerifyRequest(Reparse(bytes), "214", "secret", guard));
        Assert.False(Signer.VerifyRequest(Reparse(bytes), "214", "secret", guard));
        Assert.True(Signer.VerifyRequest(Reparse(new TeacherClient("214", "secret").Header("lock")), "214", "secret", guard));
    }

    [Fact]
    public void Wrong_password_fails_sig2()
    {
        var h = Reparse(new TeacherClient("214", "secret").Header("lock"));
        Assert.False(Signer.VerifyRequest(h, "214", "other"));
    }

    [Fact]
    public void Student_chat_header_is_sealed()
    {
        var h = Reparse(ChatWire.StudentHeader("214", "secret", 5, "abc", "Сұрақ бар"));
        Assert.True(Signer.VerifyRequest(h, "214", "secret"));
    }

    [Theory]
    [InlineData(100L, 10L << 30, true)]
    [InlineData(5L << 30, 100L << 30, false)]          // over the size limit
    [InlineData(2L << 30, (2L << 30) + 100, false)]   // would leave less than 1 GB free
    public void File_room_check(long size, long free, bool ok) =>
        Assert.Equal(ok, StudentServer.HasRoomFor("C:\\", size, free));
}
