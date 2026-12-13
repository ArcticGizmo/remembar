using System.Text.Json;
using Remembar.Claude;

namespace Remembar.Tests;

/// <summary>The wire to perch's control pipe, as perch 0.6.27 speaks it (perch's docs/remembar-sessions-proposal.md).</summary>
public class PerchProtocolTests
{
    private const string Id = "aaaaaaaa-1111-4111-8111-111111111111";

    [Fact]
    public void The_pipe_is_perch_control_and_the_users_sid()
    {
        Assert.Equal("perch-control-S-1-5-21-1-2-3-1001", PerchProtocol.PipeName("S-1-5-21-1-2-3-1001"));
        Assert.Equal("perch-control-user", PerchProtocol.PipeName("@@@"));
        Assert.Equal("perch-control-" + new string('a', 64), PerchProtocol.PipeName(new string('a', 100)));
    }

    [Fact]
    public void A_request_names_the_folder_and_id_and_says_terminal_only_when_asked()
    {
        using JsonDocument window = JsonDocument.Parse(PerchProtocol.Request(@"C:\work\remembar", Id, PerchTarget.Window));
        Assert.Equal(@"C:\work\remembar", window.RootElement.GetProperty("cwd").GetString());
        Assert.Equal(Id, window.RootElement.GetProperty("resume").GetString());
        Assert.False(window.RootElement.TryGetProperty("target", out _)); // absent means window, which old perch reads too

        using JsonDocument terminal = JsonDocument.Parse(PerchProtocol.Request(@"C:\work\remembar", Id, PerchTarget.Terminal));
        Assert.Equal("terminal", terminal.RootElement.GetProperty("target").GetString());
        Assert.False(terminal.RootElement.TryGetProperty("configDir", out _)); // perch works out the account
    }

    [Theory]
    [InlineData("""{"ok":true,"message":"Brought it forward.","action":"focused"}""", true, PerchAction.Focused)]
    [InlineData("""{"ok":false,"message":"x","action":"no-window"}""", false, PerchAction.NoWindow)]
    [InlineData("""{"ok":true,"message":"Opening in Perch.","action":"opened"}""", true, PerchAction.Opened)]
    [InlineData("""{"ok":true,"message":"x","action":"terminal"}""", true, PerchAction.Terminal)]
    [InlineData("""{"ok":true,"message":"x","action":"copied"}""", true, PerchAction.Copied)]
    [InlineData("""{"ok":false,"message":"x","action":"failed"}""", false, PerchAction.Failed)]
    [InlineData("""{"ok":true,"message":"Opening in Perch."}""", true, PerchAction.Opened)]           // perch before 0.6.27
    [InlineData("""{"ok":false,"message":"Perch didn't understand."}""", false, PerchAction.Failed)]
    [InlineData("""{"ok":true,"message":"x","action":"desktop"}""", true, PerchAction.Opened)]      // one added later
    [InlineData("""{"ok":"yes","action":7}""", false, PerchAction.Failed)]
    [InlineData("[1,2]", false, PerchAction.Failed)]
    [InlineData("not json", false, PerchAction.Failed)]
    [InlineData("", false, PerchAction.Failed)]
    [InlineData(null, false, PerchAction.Failed)]
    public void Replies_read_as_perch_means_them(string? line, bool ok, PerchAction action)
    {
        PerchReply r = PerchProtocol.ParseReply(line);
        Assert.Equal((ok, action), (r.Ok, r.Action));
    }

    [Fact]
    public void Starting_perch_passes_the_request_as_separate_arguments()
    {
        Assert.Equal(["--resume", Id, @"C:\a b\c"], PerchProtocol.LaunchArgs(@"C:\a b\c", Id, PerchTarget.Window));
        Assert.Equal(["--resume", Id, "--terminal", @"C:\x"], PerchProtocol.LaunchArgs(@"C:\x", Id, PerchTarget.Terminal));
    }

    [Fact]
    public void Perch_is_the_installed_exe_else_perch_exe_on_PATH_never_its_com_shim()
    {
        string local = @"C:\Users\me\AppData\Local";
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { @"C:\tools\perch.com", @"C:\tools\perch.exe" };
        Assert.Equal(@"C:\tools\perch.exe", PerchProtocol.FindExe(local, @"C:\tools", files.Contains));
        files.Add(local + @"\Perch\current\perch.exe");
        Assert.Equal(local + @"\Perch\current\perch.exe", PerchProtocol.FindExe(local, @"C:\tools", files.Contains));
        Assert.Null(PerchProtocol.FindExe(local, @"C:\only-com", new HashSet<string> { @"C:\only-com\perch.com" }.Contains));
    }

    [Fact]
    public void Notes_say_what_happened_and_leave_no_window_to_perch()
    {
        Assert.Equal("Brought it forward.", PerchProtocol.Note(new(true, "", PerchAction.Focused)));
        Assert.Null(PerchProtocol.Note(new(false, "It's running, but has no window on screen.", PerchAction.NoWindow)));
        Assert.Equal("Asked perch to open it.", PerchProtocol.Note(new(true, "", PerchAction.Started)));
        Assert.Equal("Perch isn't installed.", PerchProtocol.Note(new(false, "Perch isn't installed.", PerchAction.Failed)));
        Assert.Equal("Perch couldn't open it.", PerchProtocol.Note(new(false, " ", PerchAction.Failed)));
    }
}
