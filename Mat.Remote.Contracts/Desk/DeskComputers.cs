using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mat.Remote.Contracts.Desk;

// Step 14 A (docs/thixdesk-plan.md): saved computers with their own settings, named profiles and groups - one list per account ON THE DESK SERVER (feature "computers"),
// the same for the browser (MatDesk "Meine Computer") and the desktop app. Everything here is a WISH of the viewer: the host still decides (exchange switches, view only,
// the question for each USB device). Never a password, a token or a session id in here.
//
//   GET    /app/api/desk/computers                 -> DeskComputerList (computers, groups, profiles of the account)
//   PUT    /app/api/desk/computers/{id}            <- DeskSavedComputer (create or replace; id = GUID chosen by the client) -> DeskSavedComputer
//   DELETE /app/api/desk/computers/{id}            -> 204 / 404
//   PUT    /app/api/desk/groups/{id}               <- DeskComputerGroup -> DeskComputerGroup
//   DELETE /app/api/desk/groups/{id}               -> 204 (its computers go to "Ohne Gruppe")
//   PUT    /app/api/desk/profiles/{id}             <- DeskProfile -> DeskProfile
//   DELETE /app/api/desk/profiles/{id}             -> 204 (computers and groups with it fall back to the default)
//   POST   /app/api/desk/computers/import          <- DeskComputerImport -> DeskComputerList (an entry with a Desk-ID the list has already is skipped)
// Errors: 400 {"error":"bad_request"|"too_long"|"bad_settings"}, 404 {"error":"unknown_computer"|"unknown_group"|"unknown_profile"}, 409 {"error":"too_many"} (DeskComputerLimits),
// 403 {"error":"forbidden"} (not a desk app token / session of the account).
public static class DeskComputerPaths
{
    public const string Computers = "/app/api/desk/computers";
    public const string Groups = "/app/api/desk/groups";
    public const string Profiles = "/app/api/desk/profiles";
    public const string Import = "/app/api/desk/computers/import";
}

public static class DeskComputerLimits
{
    public const int MaxComputers = 1000;
    public const int MaxGroups = 100;
    public const int MaxProfiles = 50;
    public const int MaxName = 60;
    public const int MaxNote = 500;
    public const int MaxUsbRules = 20;

    // DeskConnectionSettings.Extra (fields of a later version, kept unread): at most this many fields and this many bytes as JSON - a server keeps the lists in memory.
    public const int MaxExtraFields = 32;
    public const int MaxExtraBytes = 4 * 1024;

    // Request bodies of the computers API (PUT of one entry, the import of the app).
    public const int MaxBodyBytes = 64 * 1024;
    public const int MaxImportBytes = 2 * 1024 * 1024;
}

// One set of connection settings. Every field is optional: null = the level below counts (computer > its profile > its group's profile > the default profile > the app).
public sealed record DeskConnectionSettings
{
    // "control" | "view"
    public string? Mode { get; init; }

    // Monitor index (0 = the main screen), or ScreenFrames.AllMonitors (-2) for all in one picture - to a server only where it lists DeskApi.FeatureAllMonitors, an older one refuses it.
    public int? Monitor { get; init; }

    // "native" | "auto" | "<w>x<h>"
    public string? Resolution { get; init; }

    // "auto" | "high" | "balanced" | "low"
    public string? Quality { get; init; }

    // "h264" | "tiles" | "pyrowave" (step 15: H.264 over the server, PyroWave once the direct connection in the local network stands)
    public string? Picture { get; init; }

    public bool? Clipboard { get; init; }

    public bool? Sound { get; init; }

    public bool? Files { get; init; }

    public bool? FullScreen { get; init; }

    // The viewer's USB devices to offer for this computer (null = the level below; an empty list = none).
    public IReadOnlyList<DeskUsbRule>? Usb { get; init; }

    // Fields of a later version: kept and written back unchanged.
    [JsonExtensionData]
    public Dictionary<string, JsonElement>? Extra { get; init; }

    public static readonly DeskConnectionSettings Empty = new();

    // This over that: a field set here wins, otherwise the one of "below".
    public DeskConnectionSettings Over(DeskConnectionSettings? below) => below is null ? this : new DeskConnectionSettings
    {
        Mode = Mode ?? below.Mode,
        Monitor = Monitor ?? below.Monitor,
        Resolution = Resolution ?? below.Resolution,
        Quality = Quality ?? below.Quality,
        Picture = Picture ?? below.Picture,
        Clipboard = Clipboard ?? below.Clipboard,
        Sound = Sound ?? below.Sound,
        Files = Files ?? below.Files,
        FullScreen = FullScreen ?? below.FullScreen,
        Usb = Usb ?? below.Usb,
    };

    // Values a client or the server keeps; anything else is "bad_settings".
    public static readonly IReadOnlyList<string> Modes = [DeskModes.Control, DeskModes.View];
    public static readonly IReadOnlyList<string> Qualities = ["auto", "high", "balanced", "low"];
    public static readonly IReadOnlyList<string> Pictures = [DeskApi.PictureH264, DeskApi.PictureTiles, DeskApi.PicturePyrowave];

    public static bool IsResolution(string value) =>
        value is "native" or "auto" ||
        (value.Split('x') is [var w, var h] && int.TryParse(w, out var width) && int.TryParse(h, out var height) && width is >= 320 and <= 16384 && height is >= 200 and <= 16384);

    // Null when the settings are fine, else the reason.
    public string? Problem()
    {
        if (Mode is not null && !Modes.Contains(Mode))
        {
            return "mode";
        }

        if (Monitor is (< 0 or > 32) and not ScreenFrames.AllMonitors)
        {
            return "monitor";
        }

        if (Resolution is not null && !IsResolution(Resolution))
        {
            return "resolution";
        }

        if (Quality is not null && !Qualities.Contains(Quality))
        {
            return "quality";
        }

        if (Picture is not null && !Pictures.Contains(Picture))
        {
            return "picture";
        }

        if (Usb is { } usb && (usb.Count > DeskComputerLimits.MaxUsbRules ||
            usb.Any(rule => rule.Vid is < 0 or > 0xFFFF || rule.Pid is < 0 or > 0xFFFF || rule.Serial?.Length > 128 || rule.Name?.Length > DeskComputerLimits.MaxName)))
        {
            return "usb";
        }

        if (Extra is { Count: > 0 } extra && (extra.Count > DeskComputerLimits.MaxExtraFields || JsonSerializer.SerializeToUtf8Bytes(extra).Length > DeskComputerLimits.MaxExtraBytes))
        {
            return "extra";
        }

        return null;
    }
}

// A saved computer. Id: GUID of the client that made it. DeskId: 9 digits (no spaces). GroupId/ProfileId: null = none. Settings: what differs from the profile.
public sealed record DeskSavedComputer(
    Guid Id,
    string DeskId,
    string Name,
    Guid? GroupId = null,
    string? Note = null,
    Guid? ProfileId = null,
    DeskConnectionSettings? Settings = null,
    DateTimeOffset? LastConnected = null,
    DateTimeOffset? Updated = null);

// A group of computers; Order ascending (gaps of 1024), ties by name. ProfileId: the profile of its computers that name none.
public sealed record DeskComputerGroup(Guid Id, string Name, int Order = 0, Guid? ProfileId = null, DateTimeOffset? Updated = null);

// A named set of settings. IsDefault: the profile of every computer without one (at most one per account).
public sealed record DeskProfile(Guid Id, string Name, DeskConnectionSettings Settings, bool IsDefault = false, DateTimeOffset? Updated = null);

public sealed record DeskComputerList(
    IReadOnlyList<DeskSavedComputer> Computers,
    IReadOnlyList<DeskComputerGroup> Groups,
    IReadOnlyList<DeskProfile> Profiles)
{
    // What counts for one computer: its own settings over its profile, its group's profile, the default profile.
    public DeskConnectionSettings Effective(DeskSavedComputer computer)
    {
        var profiles = Profiles.ToDictionary(profile => profile.Id);
        var groupProfile = computer.GroupId is { } groupId && Groups.FirstOrDefault(group => group.Id == groupId)?.ProfileId is { } gp && profiles.TryGetValue(gp, out var g) ? g.Settings : null;
        var own = computer.ProfileId is { } pid && profiles.TryGetValue(pid, out var p) ? p.Settings : null;
        var fallback = Profiles.FirstOrDefault(profile => profile.IsDefault)?.Settings;
        return (computer.Settings ?? DeskConnectionSettings.Empty).Over((own ?? groupProfile ?? DeskConnectionSettings.Empty).Over(fallback));
    }
}

// POST /app/api/desk/computers/import: the desktop app's entries of this server from before (MatCloud), once.
public sealed record DeskComputerImport(IReadOnlyList<DeskSavedComputer> Computers, IReadOnlyList<DeskComputerGroup> Groups);
