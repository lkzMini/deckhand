using Deckhand.Core.Apps;

namespace Deckhand.Tests;

public sealed class AppsConfigTests
{
    [Fact]
    public void DefaultConfig_WithDetectedOBS_IncludesAllFourAppsAndPolicies()
    {
        var obs = new ObsInstall(
            @"C:\Program Files\obs-studio\bin\64bit\obs64.exe",
            @"C:\Program Files\obs-studio\bin\64bit");

        var result = DefaultAppsConfig.Create(obs);
        var config = AppsConfigValidator.NormalizeAndValidate(result.Config);

        Assert.Empty(result.Warnings);
        Assert.Equal(["claude", "whatsapp", "discord", "obs"], config.Apps.Select(app => app.Id));

        var claude = config.Apps.Single(app => app.Id == "claude");
        Assert.Equal("Claude_pzs8sxrjxfjjc!Claude", claude.Launch.Aumid);
        Assert.Equal(AppLaunchKind.Msix, claude.Launch.Type);
        Assert.Equal(AppCloseBehavior.MinimizeToTray, claude.CloseBehavior);
        Assert.True(claude.CanForceClose);

        var whatsapp = config.Apps.Single(app => app.Id == "whatsapp");
        Assert.Equal("5319275A.WhatsAppDesktop_cv1g1gvanyjgm!App", whatsapp.Launch.Aumid);
        Assert.Equal(AppCloseBehavior.MinimizeToTray, whatsapp.CloseBehavior);
        Assert.True(whatsapp.CanForceClose);

        var discord = config.Apps.Single(app => app.Id == "discord");
        Assert.Equal(AppLaunchKind.Squirrel, discord.Launch.Type);
        Assert.Equal("Discord.exe", discord.Launch.ProcessStart);
        Assert.Equal(AppCloseBehavior.MinimizeToTray, discord.CloseBehavior);
        Assert.True(discord.CanForceClose);

        var obsApp = config.Apps.Single(app => app.Id == "obs");
        Assert.Equal(AppLaunchKind.Executable, obsApp.Launch.Type);
        Assert.Equal(obs.ExecutablePath, obsApp.Launch.Path);
        Assert.Equal(obs.WorkingDirectory, obsApp.Launch.WorkingDirectory);
        Assert.Equal(AppCloseBehavior.GracefulOnly, obsApp.CloseBehavior);
        Assert.False(obsApp.AllowForceClose);
        Assert.False(obsApp.CanForceClose);
    }

    [Fact]
    public void DefaultConfig_WithoutDetectedOBS_LeavesObsOutWithWarning()
    {
        var result = DefaultAppsConfig.Create(obs: null);
        var config = AppsConfigValidator.NormalizeAndValidate(result.Config);

        Assert.Equal(["claude", "whatsapp", "discord"], config.Apps.Select(app => app.Id));
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("OBS Studio", warning);
        Assert.Contains("apps.json", warning);
    }

    [Fact]
    public void Store_LoadOrCreate_WritesTemplateAndLoadsExpandedPaths()
    {
        using var temp = new TempDirectory();
        var store = new AppsConfigStore(Path.Combine(temp.Path, "apps.json"));
        var obs = new ObsInstall(
            @"C:\Program Files\obs-studio\bin\64bit\obs64.exe",
            @"C:\Program Files\obs-studio\bin\64bit");

        var created = store.LoadOrCreate(() => DefaultAppsConfig.Create(obs));

        Assert.True(created.Created);
        Assert.Empty(created.Warnings);
        Assert.True(File.Exists(store.FilePath));
        var rawJson = File.ReadAllText(store.FilePath);
        Assert.Contains(@"%LOCALAPPDATA%\\Discord\\Update.exe", rawJson);
        Assert.Contains("\"closeBehavior\": \"gracefulOnly\"", rawJson);

        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var discord = created.Config.Apps.Single(app => app.Id == "discord");
        Assert.Equal(
            Path.GetFullPath(Path.Combine(localAppData, "Discord", "Update.exe")),
            discord.Launch.UpdateExe,
            ignoreCase: true);
        Assert.DoesNotContain("%LOCALAPPDATA%", discord.Launch.UpdateExe);

        var loadedAgain = store.LoadOrCreate(() => throw new InvalidOperationException("Must not recreate."));
        Assert.False(loadedAgain.Created);
        Assert.Empty(loadedAgain.Warnings);
        Assert.Equal(created.Config.Apps.Select(app => app.Id), loadedAgain.Config.Apps.Select(app => app.Id));
    }

    [Fact]
    public void Store_Load_ExpandsEnvironmentVariablesInExecutableLaunch()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "apps.json");
        var json = """
            {
              "apps": [
                {
                  "id": "discord",
                  "name": "Discord",
                  "launch": {
                    "type": "squirrel",
                    "updateExe": "%LOCALAPPDATA%\\Discord\\Update.exe",
                    "processStart": "Discord.exe"
                  },
                  "closeBehavior": "minimizeToTray",
                  "allowForceClose": true
                }
              ]
            }
            """;
        File.WriteAllText(path, json);

        var config = new AppsConfigStore(path).Load();
        var discord = Assert.Single(config.Apps);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Assert.Equal(
            Path.GetFullPath(Path.Combine(localAppData, "Discord", "Update.exe")),
            discord.Launch.UpdateExe,
            ignoreCase: true);
    }

    [Fact]
    public void Store_Load_MalformedJsonOrUnknownEnum_ThrowsInvalidData()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "apps.json");

        File.WriteAllText(path, "{ not json");
        Assert.Throws<InvalidDataException>(() => new AppsConfigStore(path).Load());

        File.WriteAllText(
            path,
            """
            {
              "apps": [
                {
                  "id": "claude",
                  "name": "Claude",
                  "launch": { "type": "msix", "aumid": "Claude_pzs8sxrjxfjjc!Claude" },
                  "closeBehavior": "sometimes",
                  "allowForceClose": true
                }
              ]
            }
            """);
        Assert.Throws<InvalidDataException>(() => new AppsConfigStore(path).Load());

        File.WriteAllText(
            path,
            """
            {
              "apps": [
                {
                  "id": "claude",
                  "name": "Claude",
                  "launch": { "type": "nowhere", "aumid": "Claude_pzs8sxrjxfjjc!Claude" },
                  "closeBehavior": "minimizeToTray",
                  "allowForceClose": true
                }
              ]
            }
            """);
        Assert.Throws<InvalidDataException>(() => new AppsConfigStore(path).Load());
    }

    [Fact]
    public void Validator_RejectsForceCloseForOBS_AndOBSWithNonGracefulOnlyBehavior()
    {
        var obs = CreateExecutableApp("obs", AppCloseBehavior.GracefulOnly) with { AllowForceClose = true };
        var forcedObs = new AppsConfig { Apps = [obs] };
        var forcedError = Assert.Throws<InvalidDataException>(
            () => AppsConfigValidator.NormalizeAndValidate(forcedObs));
        Assert.Contains("gracefulOnly", forcedError.Message);
        Assert.Contains("OBS", forcedError.Message);

        var trayObs = CreateExecutableApp("obs", AppCloseBehavior.MinimizeToTray) with { AllowForceClose = false };
        var trayError = Assert.Throws<InvalidDataException>(
            () => AppsConfigValidator.NormalizeAndValidate(new AppsConfig { Apps = [trayObs] }));
        Assert.Contains("obs", trayError.Message);
    }

    [Fact]
    public void Validator_RejectsForceCloseOnAnyGracefulOnlyApp()
    {
        var app = CreateExecutableApp("notes", AppCloseBehavior.GracefulOnly) with { AllowForceClose = true };
        var error = Assert.Throws<InvalidDataException>(
            () => AppsConfigValidator.NormalizeAndValidate(new AppsConfig { Apps = [app] }));
        Assert.Contains("gracefulOnly", error.Message);
    }

    [Fact]
    public void Validator_RejectsDuplicateAndInvalidIds()
    {
        var first = CreateMsixApp("claude");
        var second = CreateMsixApp("claude");
        var duplicate = Assert.Throws<InvalidDataException>(
            () => AppsConfigValidator.NormalizeAndValidate(new AppsConfig { Apps = [first, second] }));
        Assert.Contains("duplicate", duplicate.Message);

        foreach (var badId in new[] { "Claude", "with space", "1claude", "a_b", "" })
        {
            var invalid = CreateMsixApp(badId);
            Assert.Throws<InvalidDataException>(
                () => AppsConfigValidator.NormalizeAndValidate(new AppsConfig { Apps = [invalid] }));
        }
    }

    [Fact]
    public void Validator_RejectsBadLaunchDefinitionsAndUnknownEnvironmentVariables()
    {
        var msixMissingAumid = new AppsConfig
        {
            Apps =
            [
                new AppDefinition
                {
                    Id = "claude",
                    Name = "Claude",
                    Launch = new AppLaunchDefinition { Type = AppLaunchKind.Msix, Aumid = "no-separator" },
                    CloseBehavior = AppCloseBehavior.MinimizeToTray,
                },
            ],
        };
        Assert.Throws<InvalidDataException>(() => AppsConfigValidator.NormalizeAndValidate(msixMissingAumid));

        var squirrelBadProcess = new AppsConfig
        {
            Apps =
            [
                new AppDefinition
                {
                    Id = "discord",
                    Name = "Discord",
                    Launch = new AppLaunchDefinition
                    {
                        Type = AppLaunchKind.Squirrel,
                        UpdateExe = @"%LOCALAPPDATA%\Discord\Update.exe",
                        ProcessStart = @"bin\Discord.exe",
                    },
                    CloseBehavior = AppCloseBehavior.MinimizeToTray,
                    AllowForceClose = true,
                },
            ],
        };
        Assert.Throws<InvalidDataException>(() => AppsConfigValidator.NormalizeAndValidate(squirrelBadProcess));

        var executableWithoutWorkingDirectory = CreateExecutableApp("obs", AppCloseBehavior.GracefulOnly) with
        {
            Launch = new AppLaunchDefinition
            {
                Type = AppLaunchKind.Executable,
                Path = Path.Combine(Path.GetTempPath(), "obs64.exe"),
                WorkingDirectory = "",
            },
        };
        Assert.Throws<InvalidDataException>(
            () => AppsConfigValidator.NormalizeAndValidate(new AppsConfig { Apps = [executableWithoutWorkingDirectory] }));

        var relativePath = CreateExecutableApp("obs", AppCloseBehavior.GracefulOnly) with
        {
            Launch = new AppLaunchDefinition
            {
                Type = AppLaunchKind.Executable,
                Path = @"bin\64bit\obs64.exe",
                WorkingDirectory = Path.GetTempPath(),
            },
        };
        Assert.Throws<InvalidDataException>(
            () => AppsConfigValidator.NormalizeAndValidate(new AppsConfig { Apps = [relativePath] }));

        var unknownVariable = CreateExecutableApp("obs", AppCloseBehavior.GracefulOnly) with
        {
            Launch = new AppLaunchDefinition
            {
                Type = AppLaunchKind.Executable,
                Path = @"%DECKHAND_TEST_MISSING_VAR%\obs64.exe",
                WorkingDirectory = Path.GetTempPath(),
            },
        };
        Assert.Throws<InvalidDataException>(
            () => AppsConfigValidator.NormalizeAndValidate(new AppsConfig { Apps = [unknownVariable] }));
    }

    private static AppDefinition CreateMsixApp(string id) => new()
    {
        Id = id,
        Name = "Claude",
        Launch = new AppLaunchDefinition
        {
            Type = AppLaunchKind.Msix,
            Aumid = "Claude_pzs8sxrjxfjjc!Claude",
        },
        CloseBehavior = AppCloseBehavior.MinimizeToTray,
        AllowForceClose = true,
    };

    private static AppDefinition CreateExecutableApp(string id, AppCloseBehavior closeBehavior) => new()
    {
        Id = id,
        Name = "OBS Studio",
        Launch = new AppLaunchDefinition
        {
            Type = AppLaunchKind.Executable,
            Path = Path.Combine(Path.GetTempPath(), "obs64.exe"),
            WorkingDirectory = Path.GetTempPath(),
        },
        CloseBehavior = closeBehavior,
        AllowForceClose = false,
    };
}
