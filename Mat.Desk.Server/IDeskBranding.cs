using System.Security.Cryptography;
using Mat.Remote.Contracts.Desk;

namespace Mat.Desk.Server;

// Step 16 (docs/thixdesk-plan.md): the designs of QuickDesk, the permanent links and the waiting queues - kept by the host program (MatDesk: per organisation; Matgate: step 16 E),
// asked by the library. The library does the rules: which code counts how (an invitation or a link, quick mode "invite"/"off"), who sees and reaches a waiting host
// (DeskRegistry.Sees/MayReach), what goes out of GET DeskApi.BrandPath (DeskBrand.Clean, the logo's own address) and that a logo is a PNG of at most DeskBrandLimits.LogoMaxBytes.
// A host program without designs leaves the default (DeskNoBranding): no feature "brand", no links, every brand request 404 - the server behaves as before step 16.
public interface IDeskBranding
{
    // Whether this server has designs and links at all (the feature "brand" in GET /app/api/desk/info).
    bool Supported => true;

    // The permanent link with this code (upper case, DeskApi.QuickLinkLength characters) - switched off or blocked as it is (the library tells those apart); null when there is none.
    Task<DeskQuickLink?> FindLinkAsync(string code, CancellationToken cancellationToken) => Task.FromResult<DeskQuickLink?>(null);

    // The current version of a design, as QuickDesk is to show it; null when there is no such design or it is blocked. Logo: anything not empty when the design has one
    // (the library puts its own address in: DeskApi.BrandLogoPath).
    Task<DeskBrand?> BrandAsync(string designId, CancellationToken cancellationToken) => Task.FromResult<DeskBrand?>(null);

    // The logo of a design in this version: the PNG the server made of the upload (DeskBrandLimits.LogoSize square, at most LogoMaxBytes); null when there is none (any more).
    Task<byte[]?> LogoAsync(string designId, int version, CancellationToken cancellationToken) => Task.FromResult<byte[]?>(null);

    // Where an invitation that this person makes goes: the waiting queue (MatDesk: the person's organisation) and the design - the one asked for (designId), else the default
    // the host program picks (null: none). Null when the person may not use the design asked for (400 unknown_design).
    Task<DeskInviteBranding?> InviteBrandingAsync(DeskPerson person, string? designId, CancellationToken cancellationToken) =>
        Task.FromResult<DeskInviteBranding?>(designId is null ? DeskInviteBranding.None : null);

    // The designs this person may give an invitation (MatDesk: those of the person's organisation), the default marked; empty for none.
    Task<IReadOnlyList<DeskDesignChoice>> DesignsForAsync(DeskPerson person, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DeskDesignChoice>>([]);

    // Whether the organisation behind a waiting queue is blocked by the server's administrator: its invitations are refused like its links (403 organisation_blocked).
    Task<bool> IsQueueBlockedAsync(string queueId, CancellationToken cancellationToken) => Task.FromResult(false);

    // Step 16 E: a permanent link was used - its QuickDesk program handed out (Download, once the file was found) or a host registered with it (Connection). For the counters of a
    // link (downloads, connections, last used) where the host program keeps them (Matgate); the default counts nothing (MatDesk counts in front of the library). What this throws
    // never fails the download or the registration (DeskService.LinkUsedAsync swallows it).
    Task LinkUsedAsync(string code, DeskLinkUse use, CancellationToken cancellationToken) => Task.CompletedTask;
}

// What a permanent link was used for (IDeskBranding.LinkUsedAsync).
public enum DeskLinkUse
{
    Download,
    Connection,
}

// What an invitation carries besides its supporter: the waiting queue and the design (each null for none).
public sealed record DeskInviteBranding(string? QueueId, string? DesignId)
{
    public static readonly DeskInviteBranding None = new(null, null);
}

// The default: a host program without designs, links or queues (Matgate until step 16 E).
public sealed class DeskNoBranding : IDeskBranding
{
    public static readonly DeskNoBranding Instance = new();

    public bool Supported => false;
}

public static class DeskQuickLinks
{
    // A new code for a permanent link (the host program keeps it; a code that exists already is the host program's to refuse - the chance is 1 in 31^10).
    public static string NewCode() =>
        new(Enumerable.Range(0, DeskApi.QuickLinkLength).Select(_ => DeskApi.QuickLinkAlphabet[RandomNumberGenerator.GetInt32(DeskApi.QuickLinkAlphabet.Length)]).ToArray());
}
