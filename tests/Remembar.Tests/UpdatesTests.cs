using System.Runtime.InteropServices;
using Remembar.Updates;

namespace Remembar.Tests;

/// <summary>The pure parts of the in-app updater: the About line, the ARM64 switch, and the local test feed.</summary>
public class UpdatesTests
{
    // ── BuildIdentity ────────────────────────────────────────────────────────────────────────────

    [Theory]
    [InlineData(Architecture.X64, Architecture.X64, InstallKind.Installed, "win", "Windows x64 · win channel")]
    [InlineData(Architecture.Arm64, Architecture.Arm64, InstallKind.Installed, "win-arm64", "Windows ARM64 · win-arm64 channel")]
    [InlineData(Architecture.X64, Architecture.Arm64, InstallKind.Installed, "win", "Windows x64 (emulated on ARM64) · win channel")]
    [InlineData(Architecture.X64, Architecture.X64, InstallKind.Portable, "win", "Windows x64 · portable · win channel")]
    [InlineData(Architecture.X64, Architecture.X64, InstallKind.NotInstalled, "win", "Windows x64 · not installed (dev build)")]
    [InlineData(Architecture.X64, Architecture.X64, InstallKind.Installed, null, "Windows x64")]
    [InlineData(Architecture.X64, Architecture.X64, InstallKind.Installed, "  ", "Windows x64")]
    public void Describe_names_architecture_install_and_channel(Architecture process, Architecture machine,
        InstallKind install, string? channel, string expected)
    {
        Assert.Equal(expected, BuildIdentity.Describe(process, machine, install, channel));
    }

    // ── NativeBuild ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Only_x64_on_ARM64_has_a_native_build_to_switch_to()
    {
        Assert.Equal("win-arm64", NativeBuild.SwitchChannel(Architecture.X64, Architecture.Arm64));
        Assert.Null(NativeBuild.SwitchChannel(Architecture.Arm64, Architecture.Arm64));
        Assert.Null(NativeBuild.SwitchChannel(Architecture.X64, Architecture.X64));
        Assert.Null(NativeBuild.SwitchChannel(Architecture.X86, Architecture.Arm64));
    }

    // ── UpdateFeed ───────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void Local_feed_accepts_an_existing_absolute_folder()
    {
        string dir = Directory.CreateTempSubdirectory("remembar-feed-").FullName;
        try
        {
            Assert.Equal(Path.GetFullPath(dir), UpdateFeed.LocalDirFrom(dir));
            Assert.Equal(Path.GetFullPath(dir), UpdateFeed.LocalDirFrom($"  \"{dir}\"  "));
        }
        finally { Directory.Delete(dir); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(@"releases")]                    // relative
    [InlineData(@"\\server\share\releases")]     // another machine
    [InlineData("//server/share/releases")]
    [InlineData("https://example.com/releases")]
    [InlineData(@"C:\no\such\folder\remembar-feed")]
    public void Local_feed_refuses_anything_else(string? value)
    {
        Assert.Null(UpdateFeed.LocalDirFrom(value));
    }
}
