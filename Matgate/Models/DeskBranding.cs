namespace Matgate.Models;

// Step 16 E (docs/thixdesk-plan.md): QuickDesk in an own design and permanent links in Matgate. Matgate has no organisations: the server is the one organisation, its
// administrator keeps the designs and the links (Administration -> Remote maintenance). Kept in desk-branding.json (DeskBrandingStore), the logos beside it in desk-logos/.

// A design of QuickDesk. Id: the design id the Desk-API uses (32 hex characters, DeskApi.IsDesignId). Version: counts up with every change (QuickDesk fetches the design again,
// the logo's address changes). Accent: the colour chosen ("#RRGGBB"); the variants per mode are worked out when it goes out (DeskBrandColours). HasLogo: desk-logos/<id>.png is
// the PNG the server made of the upload (never the upload itself).
public sealed class DeskDesign
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public int Version { get; set; } = 1;

    // Only for the administrator ("Hauptmarke", "Schule").
    public string InternalName { get; set; } = "";

    // In the head of QuickDesk instead of "QuickDesk".
    public string DisplayName { get; set; } = "";

    public string? Accent { get; set; }

    public string? Welcome { get; set; }

    public string? Note { get; set; }

    public string? Phone { get; set; }

    public string? Email { get; set; }

    public string? Web { get; set; }

    public string? QuestionNote { get; set; }

    public bool HasLogo { get; set; }

    public bool IsDefault { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;

    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// A permanent link ("Dauer-Link"): a download address without an end to one design and one waiting queue. Queue: DeskQueues.Server (everybody with "see desk sessions") or
// DeskQueues.Group(id) (the members of a group). The counters are written when the link is used (IDeskBranding.LinkUsedAsync).
public sealed class DeskLinkRecord
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Code { get; set; } = "";

    public string DesignId { get; set; } = "";

    public string Queue { get; set; } = DeskQueues.Server;

    public string? Note { get; set; }

    public bool Enabled { get; set; } = true;

    public int MaxHosts { get; set; } = Mat.Remote.Contracts.Desk.DeskApi.QuickLinkMaxHosts;

    public int Downloads { get; set; }

    public int Connections { get; set; }

    public DateTimeOffset? LastUsed { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
}

// What desk-branding.json holds.
public sealed class DeskBrandingData
{
    public List<DeskDesign> Designs { get; set; } = [];

    public List<DeskLinkRecord> Links { get; set; } = [];
}

// The waiting queues of Matgate (DeskInvite.QueueId, DeskQuickLink.QueueId, DeskPerson.Queues): the server's own, or one per group.
public static class DeskQueues
{
    public const string Server = "server";

    private const string GroupPrefix = "group-";

    public static string Group(Guid groupId) => GroupPrefix + groupId.ToString("N");

    // The group of a queue id; null for the server's queue or anything else.
    public static Guid? GroupOf(string? queue) =>
        queue is not null && queue.StartsWith(GroupPrefix, StringComparison.Ordinal) && Guid.TryParseExact(queue[GroupPrefix.Length..], "N", out var id) ? id : null;

    public static bool IsValid(string? queue) => queue == Server || GroupOf(queue) is not null;
}

// The design as its form sends it (not yet checked).
public sealed record DeskDesignInput(
    string? InternalName,
    string? DisplayName,
    string? Accent,
    string? Welcome,
    string? Note,
    string? Phone,
    string? Email,
    string? Web,
    string? QuestionNote,
    bool IsDefault);

// An uploaded logo: the bytes as they came, and what the browser said about them.
public sealed record DeskLogoUpload(byte[] Bytes, string? FileName, string? ContentType);

// A field that was not right, and what to tell (German and English).
public sealed record DeskFieldError(string Field, string German, string English)
{
    public string Text(bool de) => de ? German : English;
}

// The outcome of a change of a design or a link: its id, or why not.
public sealed record DeskBrandingResult(string? Id, IReadOnlyList<DeskFieldError> Errors)
{
    public bool Ok => Id is not null && Errors.Count == 0;

    public static DeskBrandingResult Fail(string field, string german, string english) => new(null, [new DeskFieldError(field, german, english)]);
}

// The accent of a design per mode: the colour chosen, or - when it is too weak against a surface - a variant made darker (light) or lighter (dark).
public sealed record DeskAccentColours(string Chosen, string Light, string Dark)
{
    public bool Adjusted => Light != Chosen || Dark != Chosen;
}

// What the public page of a link (/q/<code>) shows; null fields: none.
public sealed record DeskPublicLink(
    string Code,
    string DisplayName,
    string Organisation,
    string? Logo,
    DeskAccentColours? Accent,
    string? Welcome,
    string? Note,
    string? Phone,
    string? Email,
    string? Web);

// What Administration -> Remote maintenance shows of the designs and links: the lists, the groups a link may go to, and the server's public address (for the link's address).
public sealed record DeskBrandingAdminData(IReadOnlyList<DeskDesign> Designs, IReadOnlyList<DeskLinkRecord> Links, IReadOnlyList<UserGroup> Groups, string PublicBase);
