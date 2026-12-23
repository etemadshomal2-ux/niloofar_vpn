using System.Text.Json;
using System.Text.RegularExpressions;

namespace NiloofarVPN.Windows.Services;

public sealed record FirefoxProfile(string Name, string DirectoryPath, string SessionToken)
{
    public override string ToString() => Name;
}

public static class FirefoxProfileReader
{
    private static readonly Regex TokenPattern = new("^[0-9a-fA-F]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool IsValidSessionToken(string? token) =>
        token is not null && TokenPattern.IsMatch(token.Trim());

    public static string? ParseSessionToken(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("accountData", out var accountData) ||
            accountData.ValueKind != JsonValueKind.Object ||
            !accountData.TryGetProperty("sessionToken", out var tokenElement) ||
            tokenElement.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var token = tokenElement.GetString()?.Trim();
        return IsValidSessionToken(token) ? token : null;
    }

    public static IReadOnlyList<FirefoxProfile> FindProfiles()
    {
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if (string.IsNullOrWhiteSpace(appData))
            return [];

        var profilesDirectory = Path.Combine(appData, "Mozilla", "Firefox", "Profiles");
        if (!Directory.Exists(profilesDirectory))
            return [];

        var profiles = new List<FirefoxProfile>();
        foreach (var profileDirectory in Directory.EnumerateDirectories(profilesDirectory))
        {
            var signedInUserPath = Path.Combine(profileDirectory, "signedInUser.json");
            if (!File.Exists(signedInUserPath))
                continue;

            try
            {
                var json = File.ReadAllText(signedInUserPath);
                var token = ParseSessionToken(json);
                if (token is null)
                    continue;

                profiles.Add(new FirefoxProfile(
                    Path.GetFileName(profileDirectory),
                    profileDirectory,
                    token));
            }
            catch (IOException)
            {
                // Firefox may be updating its profile while this scan runs.
            }
            catch (UnauthorizedAccessException)
            {
                // Ignore profiles the current Windows user cannot read.
            }
            catch (JsonException)
            {
                // Ignore incomplete or malformed profile state.
            }
        }

        return profiles.OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ToArray();
    }
}
