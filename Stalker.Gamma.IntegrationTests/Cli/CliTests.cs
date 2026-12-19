using System.Text.Json;
using Stalker.Gamma.Models;
using Stalker.Gamma.Services;

namespace Stalker.Gamma.IntegrationTests.Cli;

/// <summary>
/// Runs the CLI the way people and GUI wrappers do: a profile from config create, then
/// full-install from an offline archive of <see cref="FakeGamma"/>, then commands on the install.
/// Nothing touches the network: the mod pack maker list is served from 127.0.0.1 and the repo
/// urls point at local folders.
/// </summary>
public class CliTests : IDisposable
{
    private readonly FakeGamma _fake = new(offlineArchive: true);
    private readonly ListServer _server = new() { Body = FakeGamma.ListText };
    private readonly CliRunner _cli;

    public CliTests() => _cli = new CliRunner(Path.Join(_fake.Root, "appdata"), _fake.Root);

    public void Dispose()
    {
        _server.Dispose();
        _fake.Dispose();
    }

    private static void AssertSucceeded(CliResult result)
    {
        Assert.True(result.ExitCode == 0, result.ToString());
        Assert.True(result.Result.GetProperty("success").GetBoolean(), result.ToString());
    }

    private string Relative(string path) => Path.GetRelativePath(_fake.Root, path);

    /// <param name="stalkerGammaRepoUrl">Defaults to the fixture's Stalker_GAMMA repo</param>
    private async Task CreateProfileAsync(string? stalkerGammaRepoUrl = null)
    {
        AssertSucceeded(
            await _cli.RunAsync(
                "config",
                "create",
                // relative to the working directory, which is the fixture's root
                "--anomaly",
                Relative(_fake.Anomaly),
                "--gamma",
                Relative(_fake.Gamma),
                "--cache",
                Relative(_fake.Cache),
                "--mod-pack-maker-url",
                _server.Url,
                // what update apply installs as modlist.txt, which none of its tests look at
                "--mod-list-url",
                _server.Url,
                // update check compares the installed repos with these local folders
                "--gamma-setup-repo-url",
                _fake.RepoPath("gamma_setup"),
                "--stalker-gamma-repo-url",
                stalkerGammaRepoUrl ?? _fake.RepoPath("Stalker_GAMMA"),
                "--gamma-large-files-repo-url",
                _fake.RepoPath("gamma_large_files_v2"),
                "--teivaz-anomaly-gunslinger-repo-url",
                _fake.RepoPath("teivaz_anomaly_gunslinger"),
                "--json"
            )
        );
    }

    private async Task<CliResult> FullInstallAsync(params string[] extraArgs)
    {
        var archive = _fake.CreateOfflineArchive("offline.zip");
        return await _cli.RunAsync([
            "full-install",
            "--offline-archive-path",
            archive,
            "--json",
            .. extraArgs,
        ]);
    }

    private string ModList => Path.Join(_fake.Gamma, "profiles", "G.A.M.M.A", "modlist.txt");

    [SevenZipFact]
    public async Task Config_create_saves_the_profile_with_full_paths()
    {
        await CreateProfileAsync();

        var result = await _cli.RunAsync("config", "--json");

        AssertSucceeded(result);
        var message = result.MessagesOfType("profile").Single();
        Assert.Equal(
            Path.Join(_cli.AppData, "settings.json"),
            message.GetProperty("settingsPath").GetString()
        );
        Assert.True(File.Exists(Path.Join(_cli.AppData, "settings.json")));
        var profile = message.GetProperty("profile");
        AssertSameFolder(_fake.Anomaly, profile.GetProperty("anomaly").GetString()!);
        AssertSameFolder(_fake.Gamma, profile.GetProperty("gamma").GetString()!);
        AssertSameFolder(_fake.Cache, profile.GetProperty("cache").GetString()!);
    }

    /// <summary>
    /// The CLI resolves relative paths against its working directory, which may be spelled
    /// differently, e.g. /private/var for /var on macOS
    /// </summary>
    private static void AssertSameFolder(string expected, string stored)
    {
        Assert.True(Path.IsPathFullyQualified(stored), stored);
        Directory.CreateDirectory(expected);
        var marker = Path.Join(expected, $"{Guid.NewGuid():N}.marker");
        File.WriteAllText(marker, "");
        try
        {
            Assert.True(File.Exists(Path.Join(stored, Path.GetFileName(marker))), stored);
        }
        finally
        {
            File.Delete(marker);
        }
    }

    [SevenZipTheory]
    [InlineData("full-install")]
    [InlineData("update", "apply")]
    [InlineData("update", "check")]
    [InlineData("anomaly", "install")]
    [InlineData("anomaly", "check")]
    [InlineData("cache", "prune", "check")]
    [InlineData("cache", "backup")]
    public async Task Commands_that_need_a_profile_fail_without_one(params string[] command)
    {
        var result = await _cli.RunAsync([.. command, "--json"]);

        Assert.Equal(1, result.ExitCode);
        // GUI wrappers rely on every --json command ending with a result message
        Assert.False(result.Result.GetProperty("success").GetBoolean());
        Assert.Contains("No active profile", result.Result.GetProperty("error").GetString());
        Assert.False(Directory.Exists(Path.Join(_fake.Gamma, "mods")));
    }

    [SevenZipFact]
    public async Task Full_install_from_an_offline_archive()
    {
        await CreateProfileAsync();

        var result = await FullInstallAsync();

        AssertSucceeded(result);
        Assert.Equal(
            "simple",
            File.ReadAllText(
                _fake.ModFile("2- Simple Addon - Author A", "gamedata", "scripts", "simple.script")
            )
        );
        Assert.Equal(
            "core",
            File.ReadAllText(_fake.ModFile("G.A.M.M.A. Core", "gamedata", "configs", "core.ltx"))
        );
        Assert.Equal(
            "anomaly exe",
            File.ReadAllText(Path.Join(_fake.Anomaly, "bin", "AnomalyDX11.exe"))
        );
        // the lists come from the archive
        Assert.Equal(FakeGamma.ModListText, File.ReadAllText(ModList));
        // GUI wrappers show progress and warnings from the JSON
        var progress = result.MessagesOfType("progress").ToList();
        Assert.NotEmpty(progress);
        var warnings = result
            .MessagesOfType("log")
            .Where(x => x.GetProperty("level").GetString() == "Warning")
            .Select(x => x.GetProperty("message").GetString()!)
            .ToList();
        Assert.Contains(warnings, w => w.StartsWith("Metadata Addon was not installed"));
        Assert.Contains(warnings, w => w.StartsWith("Missing Addon was not installed"));
        // the last one counts every record that completed, including the last, which is all of
        // them but the addons that weren't installed
        Assert.Equal(
            progress[^1].GetProperty("total").GetInt32()
                - warnings.Count(w => w.Contains(" was not installed")),
            progress[^1].GetProperty("complete").GetInt32()
        );
        // a finished install leaves nothing to resume
        Assert.False(File.Exists(ResumeState.GetPath(_fake.Gamma)));
        Assert.NotEmpty(Directory.EnumerateFiles(Path.Join(_cli.AppData, "logs")));
    }

    [SevenZipFact]
    public async Task Finish_message_is_written_after_all_progress()
    {
        await CreateProfileAsync();

        // too long for any progress to be written before the install is done
        var result = await FullInstallAsync("--progress-update-interval-ms", "600000");

        AssertSucceeded(result);
        var messages = result.Messages;
        var finished = messages.FindIndex(x =>
            x.GetProperty("type").GetString() == "log"
            && x.GetProperty("message").GetString() == "Install finished"
        );
        var lastProgress = messages.FindLastIndex(x =>
            x.GetProperty("type").GetString() == "progress"
        );
        Assert.True(lastProgress >= 0, result.ToString());
        Assert.True(finished > lastProgress, result.ToString());
        // the result is still the last message
        Assert.Equal("result", messages[^1].GetProperty("type").GetString());
    }

    [SevenZipFact]
    public async Task Anomaly_install_over_gamma_puts_back_gammas_files_it_replaced()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync());
        var alsoft = Path.Join(_fake.Anomaly, "bin", "alsoft.ini");
        Assert.Equal("gamma alsoft", File.ReadAllText(alsoft));
        // a file GAMMA put there that the user changed, which Anomaly's archive doesn't have
        var patch = Path.Join(_fake.Anomaly, "gamedata", "configs", "patch.ltx");
        File.WriteAllText(patch, "changed by the user");
        // the fixture's archive isn't the real one, so it's passed off as one that was already
        // verified: the stamp has the real archive's MD5 and this file's size and modified time
        var archive = new FileInfo(Path.Join(_fake.Cache, "Anomaly-1.5.3-Full.2.7z"));
        File.WriteAllText(
            $"{archive.FullName}.verified",
            $"d6bce51a4e6d98f9610ef0aa967ba964 {archive.Length} {archive.LastWriteTimeUtc.Ticks}"
        );

        var result = await _cli.RunAsync("anomaly", "install", "--json");

        AssertSucceeded(result);
        // it wasn't hashed again, or downloaded since its MD5 isn't the real one
        Assert.DoesNotContain(
            result.MessagesOfType("progress"),
            x => x.GetProperty("operation").GetString() is "CheckMd5" or "Download"
        );
        Assert.True(archive.Exists);
        // extracting it put Anomaly's back first
        Assert.Contains(
            result.MessagesOfType("log"),
            x =>
                x.GetProperty("message").GetString()
                == "Put back 1 of GAMMA's files that Anomaly's archive replaced: bin/alsoft.ini"
        );
        Assert.Equal("gamma alsoft", File.ReadAllText(alsoft));
        Assert.Equal("changed by the user", File.ReadAllText(patch));
        Assert.Equal(
            "anomaly exe",
            File.ReadAllText(Path.Join(_fake.Anomaly, "bin", "AnomalyDX11.exe"))
        );
        Assert.Empty(Directory.EnumerateDirectories(_fake.Anomaly, ".Stalker_GAMMA*"));
    }

    [SevenZipFact]
    public async Task Missing_offline_archive_is_an_error()
    {
        await CreateProfileAsync();

        var result = await _cli.RunAsync(
            "full-install",
            "--offline-archive-path",
            Path.Join(_fake.Root, "missing.zip"),
            "--json"
        );

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("missing.zip", result.Result.GetProperty("error").GetString());
        Assert.False(Directory.Exists(Path.Join(_fake.Gamma, "mods")));
    }

    [SevenZipFact]
    public async Task Failed_install_resumes_where_it_stopped()
    {
        await CreateProfileAsync();
        // ModOrganizer.ini is written after every addon and repo is installed, so all of them are
        // done when it fails. A failure while they're still running cancels the rest, which leaves
        // which of them finished up to timing.
        var mo2Ini = Path.Join(_fake.Gamma, "ModOrganizer.ini");
        Directory.CreateDirectory(mo2Ini);

        var failed = await FullInstallAsync();

        Assert.Equal(1, failed.ExitCode);
        Assert.False(failed.Result.GetProperty("success").GetBoolean());
        Assert.Contains("ModOrganizer.ini", failed.Result.GetProperty("error").GetString());
        var resumePath = ResumeState.GetPath(_fake.Gamma);
        Assert.Contains("Complete\tSimple Addon | simple_addon.zip", File.ReadAllLines(resumePath));

        // left in an addon that's already installed, so it's only kept if the addon is skipped
        var marker = _fake.ModFile("2- Simple Addon - Author A", "gamedata", "marker.txt");
        File.WriteAllText(marker, "");
        Directory.Delete(mo2Ini);

        var resumed = await FullInstallAsync("--resume");

        AssertSucceeded(resumed);
        Assert.True(File.Exists(marker));
        Assert.Equal(
            "core",
            File.ReadAllText(_fake.ModFile("G.A.M.M.A. Core", "gamedata", "configs", "core.ltx"))
        );
        Assert.Equal("mo2", File.ReadAllText(Path.Join(_fake.Gamma, "ModOrganizer.exe")));
        Assert.False(File.Exists(resumePath));
    }

    [SevenZipFact]
    public async Task Cache_backup_installs_offline_after_the_install_is_gone()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync());
        // a change to the installed modlist is what the backup installs
        AssertSucceeded(
            await _cli.RunAsync("mo2", "mod", "disable", "2- Simple Addon - Author A", "--json")
        );
        var backups = Path.Join(_fake.Root, "backups");
        Directory.CreateDirectory(backups);

        var backup = await _cli.RunAsync("cache", "backup", "--output", backups, "--json");

        AssertSucceeded(backup);
        var message = backup.MessagesOfType("offlineBackup").Single();
        Assert.Equal(FakeGamma.Version, message.GetProperty("gammaVersion").GetString());
        var path = message.GetProperty("path").GetString()!;
        Assert.Equal(
            Path.Join(
                backups,
                $"stalker-gamma-{FakeGamma.Version}-cache.{DateTime.Now:yyyy-MM-dd}.tar"
            ),
            path
        );
        Assert.Equal([path], Directory.GetFiles(backups));
        Assert.Equal(
            1,
            backup.MessagesOfType("progress").Last().GetProperty("progress").GetDouble()
        );

        // a second backup the same day doesn't overwrite the first
        var again = await _cli.RunAsync("cache", "backup", "--output", backups, "--json");
        Assert.Equal(1, again.ExitCode);
        Assert.Contains("already exists", again.Result.GetProperty("error").GetString());

        DeleteFolder(_fake.Gamma);
        DeleteFolder(_fake.Cache);
        DeleteFolder(_fake.Anomaly);

        var install = await _cli.RunAsync("full-install", "--offline-archive-path", path, "--json");

        AssertSucceeded(install);
        Assert.Equal(
            "core",
            File.ReadAllText(_fake.ModFile("G.A.M.M.A. Core", "gamedata", "configs", "core.ltx"))
        );
        Assert.Equal(
            "simple",
            File.ReadAllText(
                _fake.ModFile("2- Simple Addon - Author A", "gamedata", "scripts", "simple.script")
            )
        );
        Assert.Contains("-2- Simple Addon - Author A", File.ReadAllLines(ModList));
    }

    [SevenZipFact]
    public async Task Cache_backup_of_a_minimal_install_is_an_error()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync("--minimal"));

        var result = await _cli.RunAsync("cache", "backup", "--output", _fake.Root, "--json");

        Assert.Equal(1, result.ExitCode);
        Assert.Contains("--minimal", result.Result.GetProperty("error").GetString());
        Assert.Empty(Directory.EnumerateFiles(_fake.Root, "*.tar*"));
    }

    private static void DeleteFolder(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }
        // git writes its objects read-only, which Windows won't delete
        foreach (
            var file in new DirectoryInfo(path).EnumerateFiles("*", SearchOption.AllDirectories)
        )
        {
            file.IsReadOnly = false;
        }
        Directory.Delete(path, true);
    }

    [SevenZipFact]
    public async Task Cache_prune_deletes_old_archives_but_not_update_applys_records()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync());
        var downloads = Path.Join(_fake.Gamma, "downloads");
        // an addon's archive from before it was updated, which the list no longer names
        var oldArchive = Path.Join(downloads, "simple_addon.1.zip");
        File.WriteAllText(oldArchive, "old");
        // what update apply writes for each GAMMA repo once it installs from it
        var appliedCommit = Path.Join(downloads, "Stalker_GAMMA.applied-commit");
        File.WriteAllText(appliedCommit, new string('a', 40));
        // prune refuses a list with an addon whose archive name is only known from ModDB
        _server.Body = string.Join(
            '\n',
            FakeGamma.ListLines.Where(line => !line.Contains("Metadata Addon"))
        );

        var check = await _cli.RunAsync("cache", "prune", "check", "--json");

        AssertSucceeded(check);
        Assert.Equal([Path.GetFileName(oldArchive)], PrunedArchiveNames(check));

        var apply = await _cli.RunAsync("cache", "prune", "apply", "--json");

        AssertSucceeded(apply);
        Assert.Equal([Path.GetFileName(oldArchive)], PrunedArchiveNames(apply));
        Assert.False(File.Exists(oldArchive));
        Assert.Equal(new string('a', 40), File.ReadAllText(appliedCommit));
        Assert.True(File.Exists(Path.Join(downloads, "simple_addon.zip")));
    }

    private static List<string> PrunedArchiveNames(CliResult result) =>
        result
            .MessagesOfType("prune")
            .Single()
            .GetProperty("archives")
            .EnumerateArray()
            .Select(x => Path.GetFileName(x.GetProperty("path").GetString()!))
            .ToList();

    [SevenZipFact]
    public async Task Mo2_mod_commands_edit_the_installed_modlist()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync());

        AssertSucceeded(
            await _cli.RunAsync("mo2", "mod", "disable", "2- Simple Addon - Author A", "--json")
        );
        AssertSucceeded(
            await _cli.RunAsync("mo2", "mod", "enable", "9- Missing Addon - Author D", "--json")
        );

        var lines = File.ReadAllLines(ModList);
        Assert.Contains("-2- Simple Addon - Author A", lines);
        Assert.Contains("+9- Missing Addon - Author D", lines);
        Assert.Contains("+6- Exos - arti", lines);

        var status = await _cli.RunAsync(
            "mo2",
            "mod",
            "status",
            "2- Simple Addon - Author A",
            "--json"
        );
        AssertSucceeded(status);
        Assert.Contains("Disabled", status.StdOut);
    }

    [SevenZipFact]
    public async Task Update_check_lists_what_changed_in_the_online_list()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync());
        var lines = FakeGamma.ListLines.ToArray();
        // a new version of an addon has a new archive, so a new MD5
        lines[1] = lines[1]
            .Replace("simple_addon.zip", "simple_addon_v2.zip")
            .Replace("00000000000000000000000000000001", "10000000000000000000000000000001");
        _server.Body = string.Join(
            '\n',
            [
                .. lines,
                FakeGamma.Line(
                    "https://www.moddb.com/addons/start/100005",
                    "0",
                    " - Author E",
                    " New Addon",
                    "https://www.moddb.com/mods/stalker-anomaly/addons/new-addon",
                    "new_addon.zip",
                    "00000000000000000000000000000005"
                ),
            ]
        );

        var result = await _cli.RunAsync("update", "check", "--json");

        AssertSucceeded(result);
        Assert.Equal(
            [
                ("Added", "New Addon", null, "new_addon.zip"),
                ("Modified", "Simple Addon", "simple_addon.zip", "simple_addon_v2.zip"),
            ],
            Updates(result)
        );
    }

    [SevenZipFact]
    public async Task Update_check_finds_nothing_right_after_an_install()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync());

        var result = await _cli.RunAsync("update", "check", "--json");

        AssertSucceeded(result);
        Assert.Empty(Updates(result));
        Assert.Empty(Warnings(result));
    }

    [SevenZipFact]
    public async Task Update_check_lists_a_repo_with_new_commits()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync());
        var installed = GitService.GetCommitSha(
            Path.Join(_fake.Gamma, "downloads", "Stalker_GAMMA.git")
        );
        var latest = _fake.AddUpstreamCommit(
            "Stalker_GAMMA",
            "G.A.M.M.A/modpack_addons/G.A.M.M.A. Core/gamedata/configs/new.ltx",
            "new"
        );

        var result = await _cli.RunAsync("update", "check", "--json");

        AssertSucceeded(result);
        Assert.Equal([("Modified", "Stalker_GAMMA", installed[..7], latest[..7])], Updates(result));
    }

    [SevenZipFact]
    public async Task Update_check_warns_about_a_repo_it_cant_check()
    {
        // e.g. a mirror that's down, or a typo in the url
        var unreachable = Path.Join(_fake.Root, "no-such-repo");
        await CreateProfileAsync(stalkerGammaRepoUrl: unreachable);
        AssertSucceeded(await FullInstallAsync());

        var result = await _cli.RunAsync("update", "check", "--json");

        // it isn't reported as an update when its latest commit is unknown
        AssertSucceeded(result);
        Assert.Empty(Updates(result));
        var warning = Assert.Single(Warnings(result));
        Assert.StartsWith("Unable to check Stalker_GAMMA for updates", warning);
    }

    [SevenZipFact]
    public async Task Update_apply_leaves_an_installed_mod_organizer_alone()
    {
        await CreateProfileAsync();
        AssertSucceeded(await FullInstallAsync());
        SetOrigins();
        // extracting Mod Organizer deletes the folders it has, with what the user put there
        var userPlugin = Path.Join(_fake.Gamma, "plugins", "user_plugin.py");
        File.WriteAllText(userPlugin, "user");
        // and it would have to be downloaded again
        File.Delete(Path.Join(_fake.Gamma, "downloads", "ModOrganizer.v2.5.2.7z"));
        _fake.AddUpstreamCommit(
            "Stalker_GAMMA",
            "G.A.M.M.A/modpack_addons/G.A.M.M.A. Core/gamedata/configs/new.ltx",
            "new"
        );

        var result = await _cli.RunAsync("update", "apply", "--json");

        AssertSucceeded(result);
        Assert.Equal("user", File.ReadAllText(userPlugin));
        Assert.Equal("mo2", File.ReadAllText(Path.Join(_fake.Gamma, "ModOrganizer.exe")));
        Assert.Equal(
            "new",
            File.ReadAllText(_fake.ModFile("G.A.M.M.A. Core", "gamedata", "configs", "new.ltx"))
        );
        var progress = result.MessagesOfType("progress").ToList();
        Assert.Equal(
            ["Skipped"],
            progress
                .Where(x => x.GetProperty("name").GetString() == "ModOrganizer")
                .Select(x => x.GetProperty("operation").GetString())
                .Distinct()
        );
        // it still counts as done
        Assert.Equal(
            progress[^1].GetProperty("total").GetInt32(),
            progress[^1].GetProperty("complete").GetInt32()
        );
    }

    /// <summary>
    /// Points the installed repos at the fixture's, like the remotes real clones have
    /// </summary>
    private void SetOrigins()
    {
        foreach (
            var name in new[]
            {
                "Stalker_GAMMA",
                "gamma_setup",
                "gamma_large_files_v2",
                "teivaz_anomaly_gunslinger",
            }
        )
        {
            using var repo = new LibGit2Sharp.Repository(
                Path.Join(_fake.Gamma, "downloads", $"{name}.git")
            );
            repo.Network.Remotes.Add("origin", _fake.RepoPath(name));
        }
    }

    [SevenZipFact]
    public async Task Invalid_settings_file_fails_with_a_json_result()
    {
        Directory.CreateDirectory(_cli.AppData);
        var settingsPath = Path.Join(_cli.AppData, "settings.json");
        await File.WriteAllTextAsync(settingsPath, "{ not json");

        var result = await _cli.RunAsync("update", "check", "--json");

        Assert.Equal(1, result.ExitCode);
        Assert.Equal("update check", result.Result.GetProperty("command").GetString());
        Assert.False(result.Result.GetProperty("success").GetBoolean());
        Assert.Contains(settingsPath, result.Result.GetProperty("error").GetString());
        // the framework's stack trace isn't printed
        Assert.DoesNotContain("   at ", result.StdOut + result.StdErr);
    }

    private static List<(string? Status, string? Name, string? Old, string? New)> Updates(
        CliResult result
    ) =>
        result
            .MessagesOfType("updates")
            .Single()
            .GetProperty("updates")
            .EnumerateArray()
            .Select(x =>
                (
                    Status: x.GetProperty("status").GetString(),
                    Name: x.GetProperty("addonName").GetString(),
                    Old: Text(x, "oldZipName"),
                    New: Text(x, "newZipName")
                )
            )
            .OrderBy(x => x.Name, StringComparer.Ordinal)
            .ToList();

    private static List<string> Warnings(CliResult result) =>
        result
            .MessagesOfType("log")
            .Where(x => x.GetProperty("level").GetString() == "Warning")
            .Select(x => x.GetProperty("message").GetString()!)
            .ToList();

    private static string? Text(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;
}
