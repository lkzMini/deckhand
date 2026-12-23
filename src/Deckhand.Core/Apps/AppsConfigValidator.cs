using Deckhand.Core.Share;
using System.Globalization;

namespace Deckhand.Core.Apps;

/// <summary>
/// Expands environment variables and validates <see cref="AppsConfig"/> at startup.
/// </summary>
public static class AppsConfigValidator
{
    private const int MaxIdLength = 32;
    private const int MaxNameLength = 64;

    public static AppsConfig NormalizeAndValidate(AppsConfig config)
    {
        ArgumentNullException.ThrowIfNull(config);

        if (config.Apps is null)
        {
            throw new InvalidDataException("The apps config must contain an \"apps\" list.");
        }

        var apps = new List<AppDefinition>(config.Apps.Count);
        for (var index = 0; index < config.Apps.Count; index++)
        {
            var app = config.Apps[index];
            if (app is null)
            {
                throw new InvalidDataException($"The apps config contains a null entry at index {index}.");
            }

            var launch = app.Launch
                ?? throw new InvalidDataException($"App '{app.Id}' must have a launch definition.");

            var normalizedLaunch = launch with
            {
                Aumid = (launch.Aumid ?? string.Empty).Trim(),
                UpdateExe = NormalizePath(launch.UpdateExe, $"App '{app.Id}' launch.updateExe", required: false),
                ProcessStart = (launch.ProcessStart ?? string.Empty).Trim(),
                Path = NormalizePath(launch.Path, $"App '{app.Id}' launch.path", required: false),
                WorkingDirectory = NormalizePath(
                    launch.WorkingDirectory,
                    $"App '{app.Id}' launch.workingDirectory",
                    required: false),
                Arguments = launch.Arguments ?? [],
                Url = (launch.Url ?? string.Empty).Trim(),
            };

            apps.Add(app with
            {
                Id = (app.Id ?? string.Empty).Trim(),
                Name = (app.Name ?? string.Empty).Trim(),
                Launch = normalizedLaunch,
            });
        }

        if (config.Version is < 1 or > AppsConfig.CurrentVersion)
        {
            throw new InvalidDataException(
                $"The apps config has version {config.Version}; this Deckhand reads up to {AppsConfig.CurrentVersion}.");
        }

        var normalized = config with { Apps = apps };
        Validate(normalized);
        return normalized;
    }

    /// <summary>One entry with its paths expanded, for reading an icon. It is not validated.</summary>
    public static AppDefinition Expand(AppDefinition app)
    {
        static string Full(string? value) => Environment.ExpandEnvironmentVariables(value ?? string.Empty).Trim();
        return app with
        {
            Launch = app.Launch with
            {
                Path = Full(app.Launch.Path),
                UpdateExe = Full(app.Launch.UpdateExe),
                WorkingDirectory = Full(app.Launch.WorkingDirectory),
            },
        };
    }

    private static void Validate(AppsConfig config)
    {
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in config.Apps)
        {
            ValidateId(app.Id);
            if (!ids.Add(app.Id))
            {
                throw new InvalidDataException($"The apps config contains duplicate app id '{app.Id}'.");
            }

            if (string.IsNullOrWhiteSpace(app.Name))
            {
                throw new InvalidDataException($"App '{app.Id}' must have a name.");
            }

            if (app.Name.Length > MaxNameLength || HasControlCharacters(app.Name))
            {
                throw new InvalidDataException(
                    $"App '{app.Id}' name must be at most {MaxNameLength} characters with no control characters.");
            }

            if (!Enum.IsDefined(app.CloseBehavior))
            {
                throw new InvalidDataException($"App '{app.Id}' has an invalid closeBehavior.");
            }

            if ((app.CloseBehavior == AppCloseBehavior.GracefulOnly || IsObs(app.Id)) && app.AllowForceClose)
            {
                throw new InvalidDataException(
                    $"App '{app.Id}' cannot allow force close because its closeBehavior is gracefulOnly. "
                    + "OBS must never allow force close.");
            }

            if (IsObs(app.Id) && app.CloseBehavior != AppCloseBehavior.GracefulOnly)
            {
                throw new InvalidDataException("App 'obs' must use closeBehavior gracefulOnly.");
            }

            ValidateLaunch(app);
            ValidateIcon(app);
        }
    }

    private static void ValidateId(string id)
    {
        if (string.IsNullOrEmpty(id) || id.Length > MaxIdLength)
        {
            throw new InvalidDataException(
                $"App id '{id}' must be 1-{MaxIdLength} lowercase letters, digits or hyphens starting with a letter.");
        }

        if (id[0] is < 'a' or > 'z')
        {
            throw new InvalidDataException(
                $"App id '{id}' must be a lowercase slug starting with a letter.");
        }

        foreach (var character in id)
        {
            var valid = character is >= 'a' and <= 'z'
                or >= '0' and <= '9'
                or '-';
            if (!valid)
            {
                throw new InvalidDataException(
                    $"App id '{id}' must be a lowercase slug (letters, digits, hyphens).");
            }
        }
    }

    private static void ValidateLaunch(AppDefinition app)
    {
        var launch = app.Launch;
        switch (launch.Type)
        {
            case AppLaunchKind.Msix:
                if (string.IsNullOrWhiteSpace(launch.Aumid)
                    || launch.Aumid.Any(char.IsWhiteSpace)
                    || HasControlCharacters(launch.Aumid))
                {
                    throw new InvalidDataException(
                        $"App '{app.Id}' msix launch requires an aumid (PackageFamilyName!App).");
                }

                var separator = launch.Aumid.IndexOf('!');
                if (separator <= 0 || separator == launch.Aumid.Length - 1
                    || launch.Aumid.IndexOf('!', separator + 1) >= 0)
                {
                    throw new InvalidDataException(
                        $"App '{app.Id}' aumid must have the form PackageFamilyName!App.");
                }

                break;

            case AppLaunchKind.Squirrel:
                if (string.IsNullOrWhiteSpace(launch.UpdateExe) || !System.IO.Path.IsPathFullyQualified(launch.UpdateExe))
                {
                    throw new InvalidDataException(
                        $"App '{app.Id}' squirrel launch requires an absolute updateExe path.");
                }

                if (string.IsNullOrWhiteSpace(launch.ProcessStart)
                    || launch.ProcessStart is "." or ".."
                    || launch.ProcessStart.IndexOfAny(['/', '\\']) >= 0
                    || HasControlCharacters(launch.ProcessStart)
                    || launch.ProcessStart != System.IO.Path.GetFileName(launch.ProcessStart))
                {
                    throw new InvalidDataException(
                        $"App '{app.Id}' squirrel launch requires a plain processStart filename.");
                }

                break;

            case AppLaunchKind.Executable:
                if (string.IsNullOrWhiteSpace(launch.Path) || !System.IO.Path.IsPathFullyQualified(launch.Path))
                {
                    throw new InvalidDataException(
                        $"App '{app.Id}' executable launch requires an absolute path.");
                }

                if (string.IsNullOrWhiteSpace(launch.WorkingDirectory)
                    || !System.IO.Path.IsPathFullyQualified(launch.WorkingDirectory))
                {
                    throw new InvalidDataException(
                        $"App '{app.Id}' executable launch requires an absolute workingDirectory.");
                }

                break;

            case AppLaunchKind.Command:
                if (!System.IO.Path.IsPathFullyQualified(launch.Path)
                    || !launch.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Action '{app.Id}' requires the absolute path of a .exe file.");
                }

                // Arguments such as --startstreaming would bypass every OBS safeguard.
                if (System.IO.Path.GetFileNameWithoutExtension(launch.Path).ToLowerInvariant() is "obs64" or "obs32" or "obs")
                {
                    throw new InvalidDataException($"Action '{app.Id}' cannot run OBS.");
                }

                if (launch.Arguments.Any(argument => argument is null || argument.Any(char.IsControl)))
                {
                    throw new InvalidDataException($"Action '{app.Id}' has an invalid argument.");
                }

                break;

            case AppLaunchKind.Folder:
                if (!System.IO.Path.IsPathFullyQualified(launch.Path))
                {
                    throw new InvalidDataException($"Action '{app.Id}' requires an absolute folder path.");
                }

                break;

            case AppLaunchKind.Url:
                if (ShareService.ParseLink(launch.Url) is null)
                {
                    throw new InvalidDataException($"Action '{app.Id}' requires an http or https address.");
                }

                break;

            default:
                throw new InvalidDataException($"App '{app.Id}' has an invalid launch type.");
        }

        if (app.IsAction && (app.AllowForceClose || IsObs(app.Id)))
        {
            throw new InvalidDataException($"Action '{app.Id}' cannot be OBS or allow force close.");
        }
    }

    private static void ValidateIcon(AppDefinition app)
    {
        var icon = app.Icon ?? string.Empty;
        if (icon.Length > 0 && (icon != System.IO.Path.GetFileName(icon) || icon is "." or ".."
                || HasControlCharacters(icon)))
        {
            throw new InvalidDataException($"App '{app.Id}' icon must be a plain file name.");
        }
    }

    private static string NormalizePath(string? value, string description, bool required)
    {
        var trimmed = (value ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            if (required)
            {
                throw new InvalidDataException($"{description} is required.");
            }

            return string.Empty;
        }

        var expanded = Environment.ExpandEnvironmentVariables(trimmed);
        if (expanded.Contains('%'))
        {
            throw new InvalidDataException(
                $"{description} contains an unknown environment variable: '{trimmed}'.");
        }

        if (!System.IO.Path.IsPathFullyQualified(expanded))
        {
            throw new InvalidDataException(
                $"{description} must be an absolute path after expanding environment variables: '{trimmed}'.");
        }

        try
        {
            return System.IO.Path.GetFullPath(expanded);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new InvalidDataException($"{description} is not a valid path: '{trimmed}'.", ex);
        }
    }

    private static bool IsObs(string id) => string.Equals(id, "obs", StringComparison.OrdinalIgnoreCase);

    private static bool HasControlCharacters(string value) => value.Any(char.IsControl);
}
