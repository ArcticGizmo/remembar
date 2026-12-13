using Remembar.Claude;

namespace Remembar.Tests;

/// <summary>
/// The command lines that open a Claude session in a terminal. Everything that reaches one is checked: the id is a plain
/// token, the account's path and the prompt can't carry anything cmd or Windows Terminal would read into, and
/// <c>claude</c> is found on PATH, never in the folder the terminal opens in.
/// </summary>
public class ClaudeCommandTests
{
    private const string Id = "aaaaaaaa-1111-4111-8111-111111111111";
    private const string Claude = @"C:\Users\me\.local\bin\claude.exe";

    [Fact]
    public void Resume_and_start_take_only_a_plain_id()
    {
        Assert.Equal($"--resume {Id}", ClaudeCommand.ResumeArgs(Id));
        Assert.Equal($"--session-id {Id}", ClaudeCommand.StartArgs(Id));
        Assert.Null(ClaudeCommand.ResumeArgs("abc && calc"));
        Assert.Null(ClaudeCommand.StartArgs("short"));
    }

    [Theory]
    [InlineData("Fix the strip's snap preview, then ship it!", true)]
    [InlineData(@"Look at C:\work\remembar (the Settings page)?", true)]
    [InlineData("50% done", false)]
    [InlineData("say \"hi\"", false)]
    [InlineData("a; b", false)]
    [InlineData("a & b", false)]
    [InlineData("a | b", false)]
    [InlineData("<b>", false)]
    [InlineData("^", false)]
    [InlineData(@"ends with \", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void A_safe_prompt_has_nothing_a_shell_reads_into(string? prompt, bool safe) =>
        Assert.Equal(safe, ClaudeCommand.IsSafePrompt(prompt));

    [Fact]
    public void SafePrompt_flattens_lines_and_drops_what_isnt_safe()
    {
        string? p = ClaudeCommand.SafePrompt("Strip bug\r\n\r\nRepro: drag to the top edge.\nIt's 100% slow; see \"#42\" & <x>");
        Assert.Equal("Strip bug. Repro: drag to the top edge. It's 100 slow see 42 x", p);
        Assert.True(ClaudeCommand.IsSafePrompt(p));
        Assert.Equal(@"path C:\x", ClaudeCommand.SafePrompt(@"path C:\x\"));
        Assert.Null(ClaudeCommand.SafePrompt("\"%;&|"));
        Assert.Null(ClaudeCommand.SafePrompt("   "));
        Assert.Equal(ClaudeCommand.MaxPrompt, ClaudeCommand.SafePrompt(new string('a', 2000))!.Length);
    }

    [Fact]
    public void The_seed_is_the_title_then_the_notes()
    {
        Assert.Equal("Strip bug", ClaudeCommand.SeedPrompt(" Strip bug ", "  "));
        Assert.Equal("Strip bug\nTop edge only", ClaudeCommand.SeedPrompt("Strip bug", "Top edge only\n"));
    }

    [Fact]
    public void The_cmd_line_sets_the_account_unquoted_right_against_the_ampersands()
    {
        Assert.Equal($"{Claude} --resume {Id}", ClaudeCommand.WindowsCmdLine(Claude, $"--resume {Id}", null));
        Assert.Equal($@"set CLAUDE_CONFIG_DIR=C:\Users\me\.claude work&& {Claude} --resume {Id}",
            ClaudeCommand.WindowsCmdLine(Claude, $"--resume {Id}", @"C:\Users\me\.claude work"));
        Assert.Equal($"{Claude} --session-id {Id} \"Fix it\"", ClaudeCommand.WindowsCmdLine(Claude, $"--session-id {Id}", null, "Fix it"));
    }

    [Theory]
    [InlineData(@"C:\a%PATH%")]
    [InlineData(@"C:\a""b")]
    [InlineData(@"C:\a;b")]
    [InlineData(@"C:\a&calc")]
    [InlineData(@"C:\a|b")]
    [InlineData(@"C:\a>b")]
    [InlineData(@"C:\a^b")]
    public void An_account_path_a_shell_would_read_into_refuses_the_launch(string configDir) =>
        Assert.Null(ClaudeCommand.WindowsCmdLine(Claude, $"--resume {Id}", configDir));

    [Fact]
    public void An_unsafe_prompt_or_a_quoted_claude_with_a_prompt_refuses_the_launch()
    {
        Assert.Null(ClaudeCommand.WindowsCmdLine(Claude, $"--session-id {Id}", null, "50%"));
        Assert.Null(ClaudeCommand.WindowsCmdLine(@"C:\Program Files\claude\claude.exe", $"--session-id {Id}", null, "Fix it"));
        // With the account set first the line doesn't start with a quote, so cmd strips nothing.
        Assert.NotNull(ClaudeCommand.WindowsCmdLine(@"C:\Program Files\claude\claude.exe", $"--session-id {Id}", @"C:\acct", "Fix it"));
    }

    [Theory]
    [InlineData(@"C:\work\remembar", "\"C:\\work\\remembar\"")]
    [InlineData(@"C:\", "\"C:\\.\"")]
    [InlineData(@"C:\a;b", "\"C:\\a\\;b\"")]
    public void The_terminal_start_folder_survives_a_trailing_backslash_and_semicolons(string cwd, string expected) =>
        Assert.Equal(expected, ClaudeCommand.WindowsTerminalStartDir(cwd));

    [Fact]
    public void The_copy_fallback_changes_folder_sets_the_account_and_runs_claude()
    {
        Assert.Equal($@"cd /d ""C:\work"" && set ""CLAUDE_CONFIG_DIR=C:\acct"" && claude --resume {Id}",
            ClaudeCommand.CopyText(@"C:\work", $"--resume {Id}", @"C:\acct"));
        Assert.Equal($@"cd /d ""C:\work"" && claude --session-id {Id} ""Fix it""",
            ClaudeCommand.CopyText(@"C:\work", $"--session-id {Id}", null, "Fix it"));
    }

    // ── Finding claude ───────────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Claude_is_found_on_PATH_by_PATHEXT_never_bare_and_never_via_a_relative_entry()
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            @"C:\npm\claude",       // npm's sh script beside the shim: never run
            @"C:\npm\claude.cmd",
            @"C:\bin\claude.exe",
            @".\claude.cmd",
            @"tools\claude.exe",
        };
        bool Exists(string p) => files.Contains(p);
        Assert.Equal(@"C:\npm\claude.cmd", ExecutableSearch.Find("claude", @".;tools;C:\npm;C:\bin", ".COM;.EXE;.BAT;.CMD", Exists));
        Assert.Equal(@"C:\bin\claude.exe", ExecutableSearch.Find("claude", @"C:\bin;C:\npm", ".EXE;.CMD", Exists));
        Assert.Null(ExecutableSearch.Find("claude", @".;tools", ".CMD;.EXE", Exists));
        Assert.Null(ExecutableSearch.Find(@"..\claude", @"C:\bin", ".EXE", Exists));
        Assert.Null(ExecutableSearch.Find("claude", null, ".EXE", Exists));
        Assert.Equal(@"C:\bin\claude.exe", ExecutableSearch.Find("claude.exe", @"""C:\bin""", ".EXE", Exists));
    }

    // ── Where a new session could run ────────────────────────────────────────────────────────────────────

    [Fact]
    public void Recent_folders_put_the_tasks_own_first_then_newest_each_with_its_last_account()
    {
        var work = new ClaudeConfigDir(@"C:\me\.claude-work", @"C:\me\.claude-work", false, "Work");
        var primary = new ClaudeConfigDir(@"C:\me\.claude", @"C:\me\.claude", true);
        DateTime t = new(2026, 12, 13, 9, 0, 0, DateTimeKind.Utc);
        ClaudeSessionInfo S(string cwd, ClaudeConfigDir? dir, int hoursAgo) => new(Id, cwd, null, dir, false, null, null, t.AddHours(-hoursAgo), null);

        var folders = SessionText.RecentFolders(
            [S(@"C:\work\perch", primary, 5), S(@"C:\work\remembar", null, 1), S(@"c:\work\remembar\", work, 3), S(@"C:\work\perch", work, 2), S("", work, 0)],
            [@"C:\work\slides\", @"C:\WORK\PERCH"]);

        Assert.Equal([@"C:\work\slides", @"C:\WORK\PERCH", @"C:\work\remembar"], folders.Select(f => f.Folder));
        Assert.Null(folders[0].Account);
        Assert.Equal("Work", folders[1].Account?.DisplayName); // the newest perch session's account
        Assert.Equal("Work", folders[2].Account?.DisplayName); // the newest one that knew its account
    }
}
