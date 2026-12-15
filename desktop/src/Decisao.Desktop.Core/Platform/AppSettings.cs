using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Decisao.Desktop.Core.Platform;

/// <summary>
/// Where the app keeps its files and its few settings (docs/12 §7): the data folder (Windows
/// %LOCALAPPDATA%\decisao.net\desktop, macOS ~/Library/Application Support/decisao.net/desktop, Linux
/// $XDG_DATA_HOME/decisao.net/desktop), with settings.json and one
/// SQLite file per company. Not decisao\desktop: that one is of the archived Lazarus app, whose databases
/// have the same names and another schema (DEPRECATED.md §5). DECISAO_DATA_DIR moves it (the tests, a second station on one computer).
/// </summary>
public sealed class AppSettings
{
    public const string DefaultApiUrl = "https://api.decisao.net/v1";
    public const string DefaultFeed = "https://github.com/decisao/atende-windows/releases/latest/download/latest.json";
    readonly Lock gate = new();

    public string Dir { get; }
    string FilePath => Path.Combine(Dir, "settings.json");

    /// <param name="dir">null is the folder of the user.</param>
    public AppSettings(string? dir = null)
    {
        Dir = dir ?? Environment.GetEnvironmentVariable("DECISAO_DATA_DIR") ?? DefaultDir();
        Directory.CreateDirectory(Dir);
        // Only the user reads the folder of the database (the refresh token may be there, see SecretSealer)
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(Dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    static string DefaultDir()
    {
        if (OperatingSystem.IsWindows())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "decisao.net", "desktop");
        // ~/Library/Application Support, where the apps of the Mac keep their data
        if (OperatingSystem.IsMacOS())
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "decisao.net", "desktop");
        var xdg = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (string.IsNullOrEmpty(xdg))
            xdg = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
        return Path.Combine(xdg, "decisao.net", "desktop");
    }

    JsonObject Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? [] : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    string Get(string section, string key) { lock (gate) return Load()[section].Str(key).Trim(); }

    void Set(string section, string key, string value)
    {
        lock (gate)
        {
            var all = Load();
            if (all[section] is not JsonObject part)
                all[section] = part = [];
            part[key] = value;
            var temp = FilePath + ".tmp";
            File.WriteAllText(temp, all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(temp, FilePath, overwrite: true);
        }
    }

    /// <summary>The base of the API, with /v1 (DECISAO_API_URL overrides it, for the tests and the developer).</summary>
    public string ApiUrl
    {
        get
        {
            var url = Environment.GetEnvironmentVariable("DECISAO_API_URL");
            if (string.IsNullOrWhiteSpace(url))
                url = Get("api", "url");
            return (url.Length > 0 ? url : DefaultApiUrl).TrimEnd('/');
        }
        set => Set("api", "url", value.Trim());
    }

    /// <summary>The company of the last session, opened first (also offline).</summary>
    public string LastCompany
    {
        get
        {
            var id = Get("session", "company");
            return IsCompanyId(id) ? id : "";
        }
        set => Set("session", "company", value);
    }

    /// <summary>The number of this computer in the provisional codes (D03-000124): two digits, 01 when not set.
    /// Each computer of a store gets its own.</summary>
    public string Station
    {
        get
        {
            var n = int.TryParse(Get("pos", "station"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : 1;
            if (n is < 1 or > 99)
                n = 1;
            return n.ToString("00", CultureInfo.InvariantCulture);
        }
        set => Set("pos", "station", value);
    }

    /// <summary>The printer of the receipts, "" for the default one of the system.</summary>
    public string ReceiptPrinter
    {
        get => Get("pos", "printer");
        set => Set("pos", "printer", value);
    }

    /// <summary>The PDV of this computer issues the NFC-e of each sale (docs/12 §4.4): off until the store turns it
    /// on, as each computer of the store chooses (a computer may sell without a printer of receipts).</summary>
    public bool IssueNfce
    {
        get => Get("pos", "nfce") == "on";
        set => Set("pos", "nfce", value ? "on" : "");
    }

    /// <summary>"light", "dark" or "" (the one of the system).</summary>
    public string Theme
    {
        get => Get("ui", "theme");
        set => Set("ui", "theme", value);
    }

    /// <summary>The manifest of the updates of the AppImage (docs/12 §11): DECISAO_UPDATE_FEED, else update.feed,
    /// else the latest release on GitHub; "off" turns the check off.</summary>
    public string UpdateFeed
    {
        get
        {
            var feed = Environment.GetEnvironmentVariable("DECISAO_UPDATE_FEED")?.Trim();
            if (string.IsNullOrEmpty(feed))
                feed = Get("update", "feed");
            if (feed.Length == 0)
                return DefaultFeed;
            return feed.Equals("off", StringComparison.OrdinalIgnoreCase) ? "" : feed;
        }
    }

    public string DatabaseFile(string companyId) =>
        IsCompanyId(companyId) ? Path.Combine(Dir, companyId + ".db") : throw new ArgumentException($"Empresa inválida: {companyId}");

    /// <summary>The id of a company is its CNPJ or CPF, digits and capital letters only: anything else is refused
    /// before it becomes a file name.</summary>
    public static bool IsCompanyId(string? id) =>
        id is { Length: 11 or 14 } && id.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'Z');
}
