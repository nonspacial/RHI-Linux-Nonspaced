using System.Diagnostics;
using RHI.Platform.Linux.Paths;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (blocker 4, #321): a user build installed with install-user.sh that keeps its data beside it (self-contained:
/// portable.mode and Data in ~/.local/opt/rhi-linux) keeps that data through every reinstall: the data and the marker come
/// across to the new install, and an earlier install that still holds data that wasn't carried is never deleted. The real
/// script, run in an isolated HOME, two upgrades in a row.
/// </summary>
public sealed class InstallUserDataCarryTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("rhi-install-carry-").FullName;

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Home => Path.Combine(_root, "home");
    private string Dest => Path.Combine(Home, ".local", "opt", "rhi-linux");
    private string Prev => Dest + ".prev";

    // A published build (its RHI says which build it is) and the installer, as the repo has them.
    private string Tree(string build)
    {
        var repo = LocalizationKeyUsageTests.RepoRoot();
        var tree = Directory.CreateDirectory(Path.Combine(_root, "tree-" + build)).FullName;
        File.Copy(Path.Combine(repo, "install-user.sh"), Path.Combine(tree, "install-user.sh"), overwrite: true);
        Directory.CreateDirectory(Path.Combine(tree, "packaging"));
        File.Copy(Path.Combine(repo, "packaging", "rhi-linux.desktop"), Path.Combine(tree, "packaging", "rhi-linux.desktop"), overwrite: true);
        var publish = Directory.CreateDirectory(Path.Combine(tree, "artifacts", "linux-x64")).FullName;
        File.WriteAllText(Path.Combine(publish, "RHI"), "#!/bin/sh\necho " + build + "\n");
        File.SetUnixFileMode(Path.Combine(publish, "RHI"), UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return tree;
    }

    private (int Code, string Output) Install(string tree)
    {
        var start = new ProcessStartInfo("bash", [Path.Combine(tree, "install-user.sh")])
        {
            RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
        };
        start.Environment["HOME"] = Directory.CreateDirectory(Home).FullName;
        start.Environment["XDG_DATA_HOME"] = Path.Combine(Home, "share");
        start.Environment["PATH"] = "/usr/bin:/bin";
        using var run = Process.Start(start)!;
        var output = run.StandardOutput.ReadToEnd() + run.StandardError.ReadToEnd();
        run.WaitForExit(30_000);
        return (run.ExitCode, output);
    }

    // What a self-contained RHI keeps in Data: settings, the ledger, the tokens and Tune's backups.
    private static readonly (string Path, byte[] Bytes)[] Stores =
    [
        ("config/settings.json", "{\"UiLanguage\":\"en-US\"}"u8.ToArray()),
        ("data/deployments.json", "{\"Records\":[{\"GameKey\":\"steam:1\"}]}"u8.ToArray()),
        ("config/github_api.txt", "ghp_secret_token"u8.ToArray()),
        ("config/nexus_api.txt", "nexus-key"u8.ToArray()),
        ("data/tune-backups/steam_1/nvngx_dlss.dll", [0x4D, 0x5A, 0x90, 0x00, 0xFF]),
    ];

    private void SelfContained(string folder)
    {
        File.WriteAllText(Path.Combine(folder, RhiDataLocation.MarkerFileName), "self-contained\n");
        foreach (var (rel, bytes) in Stores)
        {
            var path = Path.Combine(folder, RhiDataLocation.DataFolderName, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, bytes);
        }
    }

    private void AssertDataIn(string folder)
    {
        Assert.True(File.Exists(Path.Combine(folder, RhiDataLocation.MarkerFileName)), "portable.mode is missing from " + folder);
        foreach (var (rel, bytes) in Stores)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(folder, RhiDataLocation.DataFolderName, rel)));
    }

    [Fact]
    public void TwoUpgradesInARow_CarryTheSelfContainedData_ByteForByte()
    {
        Assert.Equal(0, Install(Tree("one")).Code);
        SelfContained(Dest);

        var second = Install(Tree("two"));
        Assert.True(second.Code == 0, second.Output);
        AssertDataIn(Dest);
        Assert.Contains("two", File.ReadAllText(Path.Combine(Dest, "RHI")));

        var third = Install(Tree("three"));
        Assert.True(third.Code == 0, third.Output);
        AssertDataIn(Dest);
        Assert.Contains("three", File.ReadAllText(Path.Combine(Dest, "RHI")));
        Assert.False(Directory.Exists(Path.Combine(Prev, RhiDataLocation.DataFolderName)));
    }

    [Fact]
    public void AnEarlierInstallThatStillHoldsData_IsNeverDeleted()
    {
        Assert.Equal(0, Install(Tree("one")).Code);
        Assert.Equal(0, Install(Tree("two")).Code);
        SelfContained(Prev); // an earlier installer left data behind in rhi-linux.prev

        var result = Install(Tree("three"));

        Assert.True(result.Code == 0, result.Output);
        var holders = Directory.EnumerateDirectories(Path.GetDirectoryName(Dest)!, "rhi-linux.prev*")
            .Where(d => Directory.Exists(Path.Combine(d, RhiDataLocation.DataFolderName))).ToList();
        AssertDataIn(Assert.Single(holders));
        Assert.Contains("three", File.ReadAllText(Path.Combine(Dest, "RHI")));
    }

    [Fact]
    public void AFailedSwap_PutsTheOldInstallBack_WithItsData()
    {
        Assert.Equal(0, Install(Tree("one")).Code);
        SelfContained(Dest);
        var tree = Tree("two");
        Break(tree, "if ! mv -- \"$STAGE\" \"$DEST\"; then", "if ! false; then"); // the new install can't go into place

        var result = Install(tree);

        Assert.NotEqual(0, result.Code);
        AssertDataIn(Dest);
        Assert.Contains("one", File.ReadAllText(Path.Combine(Dest, "RHI")));
    }

    [Fact]
    public void ACarryThatFails_PutsTheOldInstallBack_WithItsData()
    {
        Assert.Equal(0, Install(Tree("one")).Code);
        SelfContained(Dest);
        var tree = Tree("two");
        Break(tree, "if mv -- \"$PREV/$name\" \"$DEST/$name\"; then", "if [[ $name != portable.mode ]] && mv -- \"$PREV/$name\" \"$DEST/$name\"; then"); // the marker can't move

        var result = Install(tree);

        Assert.NotEqual(0, result.Code);
        AssertDataIn(Dest);
        Assert.Contains("one", File.ReadAllText(Path.Combine(Dest, "RHI")));
    }

    /// <summary>
    /// Council r2 (Opus F4, Astra 7): the marker can't come across and the data can't go back either. The data is never
    /// deleted (no staging folder that holds it is cleaned up), the installer doesn't claim it put everything back, and it
    /// names the folder the data is in.
    /// </summary>
    [Fact]
    public void ACarryThatFails_AndAMoveBackThatFailsToo_NeverDeletesTheData_AndSaysWhereItIs()
    {
        Assert.Equal(0, Install(Tree("one")).Code);
        SelfContained(Dest);
        var tree = Tree("two");
        Break(tree, "if mv -- \"$PREV/$name\" \"$DEST/$name\"; then", "if [[ $name != portable.mode ]] && mv -- \"$PREV/$name\" \"$DEST/$name\"; then"); // the marker can't move
        Break(tree, "mv -- \"$DEST/$name\" \"$PREV/$name\"", "{ [[ $name != Data ]] && mv -- \"$DEST/$name\" \"$PREV/$name\"; }"); // nor Data back

        var result = Install(tree);

        Assert.NotEqual(0, result.Code);
        Assert.DoesNotContain("was put back with its data", result.Output);
        var holders = Directory.EnumerateDirectories(Path.GetDirectoryName(Dest)!, "rhi-linux*")
            .Where(d => Directory.Exists(Path.Combine(d, RhiDataLocation.DataFolderName))).ToList();
        var holder = Assert.Single(holders);
        foreach (var (rel, bytes) in Stores)
            Assert.Equal(bytes, File.ReadAllBytes(Path.Combine(holder, RhiDataLocation.DataFolderName, rel)));
        Assert.Contains(Path.Combine(holder, RhiDataLocation.DataFolderName), result.Output);
    }

    // A failure the script must survive, put in a copy of it (the same text, one step made to fail).
    private static void Break(string tree, string step, string broken)
    {
        var path = Path.Combine(tree, "install-user.sh");
        var script = File.ReadAllText(path);
        Assert.Contains(step, script);
        File.WriteAllText(path, script.Replace(step, broken));
    }

    [Fact]
    public void ATargetThatAlreadyHasData_KeepsIt_AndTheIncomingDataIsSetAsideNotLost()
    {
        Assert.Equal(0, Install(Tree("one")).Code);
        SelfContained(Dest);
        var tree = Tree("two");
        // A published build that (wrongly) carries a Data folder of its own: never written over the user's
        var stray = Path.Combine(tree, "artifacts", "linux-x64", RhiDataLocation.DataFolderName, "config");
        Directory.CreateDirectory(stray);
        File.WriteAllText(Path.Combine(stray, "settings.json"), "{\"from\":\"build\"}");

        var result = Install(tree);

        Assert.True(result.Code == 0, result.Output);
        AssertDataIn(Dest);
    }
}
