using Deckhand.Core.Apps;

namespace Deckhand.Tests;

public sealed class AppsConfigTests
{
    [Fact]
    public void DefaultConfig_PreselectsNothingButTheDetectedObs()
    {
        var obs = new ObsInstall(
            @"C:\Program Files\obs-studio\bin\64bit\obs64.exe",
            @"C:\Program Files\obs-studio\bin\64bit");

        var result = DefaultAppsConfig.Create(obs);
        var config = AppsConfigValidator.NormalizeAndValidate(result.Config);

        Assert.Empty(result.Warnings);
        Assert.Equal(AppsConfig.CurrentVersion, config.Version);
        var obsApp = Assert.Single(config.Apps);
        Assert.Equal("obs", obsApp.Id);
        Assert.Equal(obs.ExecutablePath, obsApp.Launch.Path);
        Assert.Equal(obs.WorkingDirectory, obsApp.Launch.WorkingDirectory);
        Assert.Equal(AppCloseBehavior.GracefulOnly, obsApp.CloseBehavior);
        Assert.False(obsApp.CanForceClose);
    }

    [Fact]
    public void DefaultConfig_WithoutDetectedOBS_IsEmptyWithWarning()
    {
        var result = DefaultAppsConfig.Create(obs: null);

        Assert.Empty(AppsConfigValidator.NormalizeAndValidate(result.Config).Apps);
        Assert.Contains("OBS Studio", Assert.Single(result.Warnings));
    }

    [Fact]
    public void Store_MigratesVersion1KeepingEntriesTemplatesAndABackup()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "apps.json");
        var original = """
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
        File.WriteAllText(path, original);
        var store = new AppsConfigStore(path);

        var loaded = store.LoadOrCreate(() => throw new InvalidOperationException("Must not recreate."));

        Assert.Equal(AppsConfig.CurrentVersion, loaded.Config.Version);
        Assert.Equal("discord", Assert.Single(loaded.Config.Apps).Id);
        Assert.Equal(original, File.ReadAllText(path + ".v1.bak"));
        Assert.Contains("%LOCALAPPDATA%", File.ReadAllText(path));
        Assert.Contains("\"version\": 2", File.ReadAllText(path));
    }

    [Fact]
    public void Actions_AcceptOnlyFixedLocalTargets()
    {
        static void Validate(AppLaunchDefinition launch) => AppsConfigValidator.NormalizeAndValidate(new AppsConfig
        {
            Apps = [new AppDefinition { Id = "action", Name = "Action", Launch = launch }],
        });

        Validate(new() { Type = AppLaunchKind.Command, Path = @"C:\Tools\tool.exe", Arguments = ["--flag", "a b"] });
        Validate(new() { Type = AppLaunchKind.Folder, Path = @"%USERPROFILE%\Videos" });
        Validate(new() { Type = AppLaunchKind.Url, Url = "https://example.com/page" });

        foreach (var bad in new AppLaunchDefinition[]
        {
            new() { Type = AppLaunchKind.Command, Path = "tool.exe" },
            new() { Type = AppLaunchKind.Command, Path = @"C:\Tools\script.bat" },
            new() { Type = AppLaunchKind.Command, Path = @"C:\obs\obs64.exe", Arguments = ["--startstreaming"] },
            new() { Type = AppLaunchKind.Folder, Path = "Videos" },
            new() { Type = AppLaunchKind.Url, Url = "file:///C:/Windows" },
        })
        {
            Assert.Throws<InvalidDataException>(() => Validate(bad));
        }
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
