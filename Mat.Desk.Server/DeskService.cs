using Mat.Remote.Contracts.Desk;

namespace Mat.Desk.Server;

// The business layer of the Desk-API v1 (docs/thixdesk-plan.md): what the ways of DeskEndpoints ask for, so that they only carry requests in and answers out.
// Who is the viewer, what a host may do, who sees which host, which host a viewer reaches.
public sealed class DeskService(
    AppDeviceStore devices,
    DeskRegistry registry,
    DeskSettingsStore settings,
    DeskQuickLimiter limiter,
    IDeskDirectory directory,
    IDeskAudit audit,
    DeskServerOptions options,
    DeskNodes? nodes = null,
    DeskComputerBook? computers = null,
    IDeskBranding? branding = null)
{
    // The app that signs in for the Desk-API (client_id of /app/authorize).
    public const string App = "thixdesk";

    // Step 16: the host program's designs, permanent links and queues (DeskNoBranding: none).
    private readonly IDeskBranding _branding = branding ?? DeskNoBranding.Instance;

    public enum QuickOutcome
    {
        Registered,
        TooManyRequests,
        Off,
        InviteRequired,
        InviteUnknown,
        Full,
        BadPcKey,

        // This PC's id is connected right now (409 id_in_use).
        IdInUse,

        // Step 16: the organisation behind the invitation or link is blocked (403 organisation_blocked).
        Blocked,
    }

    public sealed record QuickResult(QuickOutcome Outcome, QuickResponse? Response);

    public enum ResolveProblem
    {
        None,
        NotFound,
        Forbidden,
        Unreachable,
    }

    public sealed record Resolution(DeskTarget? Target, ResolveProblem Problem, string? Message = null);

    public DeskInfo Info(string version)
    {
        var current = settings.Current;
        var quickDesk = current.QuickDesk != DeskApi.QuickOff;
        List<string> features = [.. DeskApi.Features];
        if (directory.SupportsDevices)
        {
            features.Add(DeskApi.FeatureUnattended);
            if (current.QuickDeskUnattended && quickDesk)
            {
                features.Add(DeskApi.FeatureQuickDeskUnattended);
            }
        }

        // Step 13: anonymous viewers where the administrator allows them (they reach QuickDesk hosts only); relay while a node takes sessions.
        if (current.AnonymousConnections && quickDesk)
        {
            features.Add(DeskApi.FeatureAnonymous);
        }

        if (nodes is { AnyHealthy: true })
        {
            features.Add(DeskApi.FeatureRelay);
        }

        // Step 14: the viewer's USB devices while the administrator lets them through ("USB-Weiterleitung"); the saved computers where the host program keeps them.
        if (current.Usb)
        {
            features.Add(DeskApi.FeatureUsb);
        }

        if (computers is { Supported: true })
        {
            features.Add(DeskApi.FeatureComputers);
        }

        // Step 16: designs of QuickDesk and permanent links where the host program keeps them.
        if (_branding.Supported)
        {
            features.Add(DeskApi.FeatureBrand);
        }

        return new DeskInfo(
            DeskApi.Version,
            options.Kind,
            current.DisplayName.Length > 0 ? current.DisplayName : options.DefaultName,
            version,
            quickDesk,
            features)
        {
            QuickDeskMode = current.QuickDesk,
        };
    }

    // The settings, as the host program's settings page shows them (step 11).
    public DeskSettings Settings => settings.Current;

    // POST /api/desk/quick: the throttle first (it counts every try, also the refused ones), then the server's setting and the invitation - or, step 16, the permanent link
    // (IDeskBranding.FindLinkAsync) and whether the organisation behind either is blocked.
    public async Task<QuickResult> RegisterQuickAsync(QuickRequest request, string address, CancellationToken cancellationToken = default)
    {
        // Counted per sender as the registry counts it (an IPv4 address, an IPv6 /64): one prefix is one sender, however many addresses it has.
        if (!limiter.TryAcquire(DeskRegistry.AddressGroup(address)))
        {
            return new QuickResult(QuickOutcome.TooManyRequests, null);
        }

        var mode = settings.Current.QuickDesk;
        var code = DeskRegistry.CodeOf(request);
        DeskQuickLink? link = null;
        if (mode != DeskApi.QuickOff)
        {
            if (DeskApi.IsQuickLinkCode(code))
            {
                link = await _branding.FindLinkAsync(code, cancellationToken);
            }
            else if (registry.FindInvite(code) is { QueueId: { } queue } && await _branding.IsQueueBlockedAsync(queue, cancellationToken))
            {
                return new QuickResult(QuickOutcome.Blocked, null);
            }
        }

        var registration = registry.Register(request, mode, address, directory.IsDeviceOnline, link);
        if (registration.Problem == DeskRegistry.RegisterProblem.None && registration.Host is { QuickLink: { } usedLink })
        {
            await LinkUsedAsync(usedLink, DeskLinkUse.Connection, cancellationToken);
        }

        return registration.Problem switch
        {
            DeskRegistry.RegisterProblem.Off => new QuickResult(QuickOutcome.Off, null),
            DeskRegistry.RegisterProblem.InviteRequired => new QuickResult(QuickOutcome.InviteRequired, null),
            DeskRegistry.RegisterProblem.InviteUnknown => new QuickResult(QuickOutcome.InviteUnknown, null),
            DeskRegistry.RegisterProblem.Blocked => new QuickResult(QuickOutcome.Blocked, null),
            DeskRegistry.RegisterProblem.Full or DeskRegistry.RegisterProblem.LinkFull => new QuickResult(QuickOutcome.Full, null),
            DeskRegistry.RegisterProblem.BadPcKey => new QuickResult(QuickOutcome.BadPcKey, null),
            DeskRegistry.RegisterProblem.IdInUse => new QuickResult(QuickOutcome.IdInUse, null),
            _ => new QuickResult(
                QuickOutcome.Registered,
                new QuickResponse(registration.Host!.DeskId, registration.Token!, (int)DeskRegistry.IdleLifetime.TotalSeconds)
                {
                    PcId = registration.PcId,
                    KeptDays = registration.PcId ? (int)DeskApi.IdKeepTime.TotalDays : null,
                }),
        };
    }

    // The host behind a quick token (the host's socket).
    public QuickHost? HostForToken(string? token) => registry.FindByToken(token);

    // The person of a request's "Authorization: Bearer mgd_..." and the device - nothing for no token, a wrong one, or a person who is gone or
    // switched off. The same sign-in the host program's app API uses (AppDeviceStore).
    // anyApp: a token of any app counts (signing out), not only ThixDesk's.
    public async Task<(DeskPerson? Person, AppDevice? Device)> ViewerAsync(string? authorization, string address, CancellationToken cancellationToken, bool anyApp = false)
    {
        const string scheme = "Bearer ";
        if (authorization is null || !authorization.StartsWith(scheme, StringComparison.OrdinalIgnoreCase))
        {
            return (null, null);
        }

        var device = devices.FindByToken(authorization[scheme.Length..].Trim());
        // Only a ThixDesk device: a ThixGate token is not for this (its sign-in question did not say so).
        if (device is null || (!anyApp && device.App != App))
        {
            return (null, null);
        }

        var person = await directory.FindPersonAsync(device.UserId, cancellationToken);
        if (person is null)
        {
            devices.RemoveUser(device.UserId);
            return (null, null);
        }

        if (!person.IsEnabled)
        {
            return (null, null);
        }

        devices.Touch(device, address, DateTimeOffset.UtcNow);
        return (person, device);
    }

    // POST /app/api/token: the app trades its code for its token. Nothing when the code is wrong or the person is gone or switched off.
    public async Task<(DeskPerson Person, AppDeviceStore.IssuedToken Issued)?> SignInAsync(AppTokenRequest? request, string address, CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var pending = devices.RedeemCode(request?.Code, request?.CodeVerifier, request?.RedirectUri, now);
        var person = pending is null ? null : await directory.FindPersonAsync(pending.UserId, cancellationToken);
        if (pending is null || person is not { IsEnabled: true })
        {
            return null;
        }

        return (person, devices.AddDevice(pending, address, now));
    }

    // POST /app/api/logout: the device of the token goes, its token with it.
    public async Task<(DeskPerson Person, AppDevice Device)?> SignOutAsync(string? authorization, string address, CancellationToken cancellationToken)
    {
        var (person, device) = await ViewerAsync(authorization, address, cancellationToken, anyApp: true);
        if (person is null || device is null)
        {
            return null;
        }

        devices.Remove(person.Id, device.Id);
        return (person, device);
    }

    public async Task<IReadOnlyList<DeskSessionEntry>> SessionsAsync(DeskPerson person, CancellationToken cancellationToken) =>
        registry.SessionsFor(person, await directory.OnlineDevicesAsync(person, cancellationToken));

    // An invitation of this person, with the downloads that carry it (the server hands the host program out under them: QuickDeskFiles). No invitation (and nothing kept) when the address cannot go into a file name: not https, or too long (the address goes into the name; it is refused here, not when somebody loads it).
    public (InviteResponse? Invite, QuickDeskFiles.Problem Problem) CreateInvite(Guid userId, string? note, Uri publicAddress)
    {
        if (QuickDeskFiles.AddressProblem(publicAddress, new string('A', DeskApi.InviteLength)) is var problem and not QuickDeskFiles.Problem.None)
        {
            return (null, problem);
        }

        var invite = registry.CreateInvite(userId, note);
        return (new InviteResponse(
            invite.Code,
            invite.Note.Length > 0 ? invite.Note : null,
            invite.Expires,
            QuickDeskFiles.Systems.ToDictionary(system => system, system => $"/desk/quick/{invite.Code}/{system}")), QuickDeskFiles.Problem.None);
    }

    // Step 16: what POST /app/api/desk/invites gives - the invitation, the problem of the address, or UnknownDesign (the person may not use the design asked for: 400 unknown_design).
    public sealed record InviteResult(InviteResponse? Invite, QuickDeskFiles.Problem Problem, bool UnknownDesign = false);

    // An invitation of this person with a design (null: the one the host program picks) that lands in the person's waiting queue (IDeskBranding.InviteBrandingAsync).
    public async Task<InviteResult> CreateInviteAsync(DeskPerson person, string? note, string? designId, Uri publicAddress, CancellationToken cancellationToken = default)
    {
        var asked = string.IsNullOrWhiteSpace(designId) ? null : designId.Trim();
        if (asked is not null && !DeskApi.IsDesignId(asked))
        {
            return new InviteResult(null, QuickDeskFiles.Problem.None, UnknownDesign: true);
        }

        if (await _branding.InviteBrandingAsync(person, asked, cancellationToken) is not { } branding)
        {
            return new InviteResult(null, QuickDeskFiles.Problem.None, UnknownDesign: true);
        }

        if (QuickDeskFiles.AddressProblem(publicAddress, new string('A', DeskApi.InviteLength)) is var problem and not QuickDeskFiles.Problem.None)
        {
            return new InviteResult(null, problem);
        }

        var invite = registry.CreateInvite(person.Id, note, branding.QueueId, branding.DesignId);
        return new InviteResult(ResponseOf(invite), QuickDeskFiles.Problem.None);
    }

    // An invitation as the apps get it: the code, the note, until when, the downloads that carry it, its design and when it was made.
    public static InviteResponse ResponseOf(DeskInvite invite) =>
        new(
            invite.Code,
            invite.Note.Length > 0 ? invite.Note : null,
            invite.Expires,
            QuickDeskFiles.Systems.ToDictionary(system => system, system => $"/desk/quick/{invite.Code}/{system}"))
        {
            DesignId = invite.DesignId,
            Created = invite.Created,
        };

    // Feature "invites": the person's own invitations that still count, newest first (GET /app/api/desk/invites).
    public IReadOnlyList<InviteResponse> OwnInvites(DeskPerson person) => [.. registry.InvitesOf(person.Id).Select(ResponseOf)];

    // Feature "invites": the person takes one of their own invitations back (DELETE /app/api/desk/invites/{code}); false when they have no valid one with this code.
    public bool DeleteOwnInvite(DeskPerson person, string? code) => registry.DeleteInvite(code, person.Id);

    // ---- step 16: designs and permanent links (IDeskBranding)

    // Whether the host program keeps designs and links (feature "brand").
    public bool BrandingSupported => _branding.Supported;

    // Step 16 E: tells the host program that a permanent link was used (its counters). Never fails the caller.
    public async Task LinkUsedAsync(string code, DeskLinkUse use, CancellationToken cancellationToken = default)
    {
        try
        {
            await _branding.LinkUsedAsync(code, use, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Only a counter: the download or the registration goes on.
        }
    }

    // The designs this person may give an invitation (GET DeskApi.DesignsPath): names cleaned like a design's name (DeskBrandText.Clean), ids checked, at most DeskApi.MaxDesignChoices; none without designs.
    public async Task<IReadOnlyList<DeskDesignChoice>> DesignsAsync(DeskPerson person, CancellationToken cancellationToken)
    {
        if (!_branding.Supported)
        {
            return [];
        }

        var designs = await _branding.DesignsForAsync(person, cancellationToken);
        return [.. designs
            .Where(design => DeskApi.IsDesignId(design.Id))
            .Select(design => design with { Name = DeskBrandText.Clean(design.Name, DeskBrandLimits.InternalNameLength) is { Length: > 0 } name ? name : design.Id })
            .Take(DeskApi.MaxDesignChoices)];
    }

    public enum CodeKind
    {
        Unknown,
        Invite,
        Link,

        // The organisation behind it is blocked (403 organisation_blocked).
        Blocked,
    }

    // What a code of a download address or of GET DeskApi.BrandPath is: an invitation that counts, a permanent link that is switched on, one of a blocked organisation, or nothing.
    // queueId/designId: what it carries.
    public async Task<(CodeKind Kind, string? QueueId, string? DesignId)> CodeAsync(string? code, CancellationToken cancellationToken = default)
    {
        var normalized = DeskRegistry.NormalizeInvite(code);
        if (DeskApi.IsQuickLinkCode(normalized))
        {
            var link = await _branding.FindLinkAsync(normalized, cancellationToken);
            if (link is null || link.Code != normalized || !link.Enabled)
            {
                return (CodeKind.Unknown, null, null);
            }

            if (link.Blocked || (link.QueueId is { } linkQueue && await _branding.IsQueueBlockedAsync(linkQueue, cancellationToken)))
            {
                return (CodeKind.Blocked, null, null);
            }

            return (CodeKind.Link, link.QueueId, link.DesignId);
        }

        if (registry.FindInvite(normalized) is not { } invite)
        {
            return (CodeKind.Unknown, null, null);
        }

        if (invite.QueueId is { } queue && await _branding.IsQueueBlockedAsync(queue, cancellationToken))
        {
            return (CodeKind.Blocked, null, null);
        }

        return (CodeKind.Invite, invite.QueueId, invite.DesignId);
    }

    // GET DeskApi.BrandPath?code=...: the design of an invitation or a permanent link as QuickDesk shows it - held to its rules (DeskBrand.Clean), its logo at the server's own
    // address. Null (404) for an unknown, switched-off or blocked code, one without a design, and while QuickDesk is off.
    public async Task<DeskBrand?> BrandForCodeAsync(string? code, CancellationToken cancellationToken = default)
    {
        if (!_branding.Supported || !QuickDeskAllowed)
        {
            return null;
        }

        var (kind, _, designId) = await CodeAsync(code, cancellationToken);
        if (kind is not (CodeKind.Invite or CodeKind.Link) || !DeskApi.IsDesignId(designId))
        {
            return null;
        }

        if (await _branding.BrandAsync(designId!, cancellationToken) is not { } brand)
        {
            return null;
        }

        return (brand with
        {
            DesignId = designId!,
            Logo = string.IsNullOrEmpty(brand.Logo) ? null : DeskApi.BrandLogoPath(designId!, brand.Version),
        }).Clean();
    }

    // GET /desk/quick/brand/{designId}/{version}.png: the logo, when it is a PNG of at most DeskBrandLimits.LogoMaxBytes (the host program makes it; this only makes sure nothing
    // else goes out under the address). Null (404) otherwise.
    public async Task<byte[]?> LogoAsync(string? designId, int version, CancellationToken cancellationToken = default)
    {
        if (!_branding.Supported || !DeskApi.IsDesignId(designId) || version < 1)
        {
            return null;
        }

        var logo = await _branding.LogoAsync(designId!, version, cancellationToken);
        return logo is { Length: > 0 and <= DeskBrandLimits.LogoMaxBytes } && logo.AsSpan().StartsWith(DeskBrandLimits.PngSignature) ? logo : null;
    }

    // ---- installed devices that an app sets up (step 9.3: "Unbeaufsichtigter Zugriff") and that a QuickDesk session makes (step 11 B: "Dauerhafter Zugriff")

    public bool SupportsDevices => directory.SupportsDevices;

    public enum DeviceOutcome
    {
        Done,
        NotSupported,
        BadRequest,
        UnknownGroup,
        UnknownDevice,
        TooMany,
        NotAllowed,
    }

    // How long the agent has to take the instruction to remove itself before its connection is let go.
    public static readonly TimeSpan UninstallGrace = TimeSpan.FromMilliseconds(300);

    // Key: the key of the connection the host program made (step 11: the permit's undo needs it).
    public sealed record DeviceResult(DeviceOutcome Outcome, DeviceResponse? Response = null, Guid Key = default);

    public async Task<IReadOnlyList<DeskGroupEntry>> GroupsAsync(DeskPerson person, CancellationToken cancellationToken) =>
        (await directory.GroupsOfAsync(person, cancellationToken)).Select(group => new DeskGroupEntry(group.Id, DeskSettings.CleanName(group.Name))).ToList();

    // Registers the device (or gives the person's own one a new token) for an app (ThixDesk: origin "thixdesk"). The rules are the library's, the same for every host program (step 11 A): the name
    // and the system are cleaned, the limit of the account (DeskSettings.MaxDevicesPerAccount) is passed on to the host program, the registration goes into the journal with the address it came from.
    public Task<DeviceResult> RegisterDeviceAsync(DeskPerson person, DeviceRequest? request, CancellationToken cancellationToken, string address = "")
        => MakeDeviceAsync(person, request, DeviceOrigins.ThixDesk, address, cancellationToken);

    // The one way a device is made, whoever asked (the person's app, or a permit that a QuickDesk session produced): its fixed id is made here, the assignment and the token by the host program. The
    // registration goes into the journal - a device that can be connected to without anybody at the machine is something an administrator wants to find again.
    internal async Task<DeviceResult> MakeDeviceAsync(DeskPerson person, DeviceRequest? request, string origin, string address, CancellationToken cancellationToken, Guid? replaceKeyOverride = null)
    {
        if (!directory.SupportsDevices)
        {
            return new DeviceResult(DeviceOutcome.NotSupported);
        }

        var name = DeskSettings.CleanName(request?.Name);
        if (request is null || name.Length == 0)
        {
            return new DeviceResult(DeviceOutcome.BadRequest);
        }

        Guid? replace = replaceKeyOverride;
        if (replace is null && !string.IsNullOrWhiteSpace(request.ReplaceDeskId))
        {
            if (DeskApi.ParseId(request.ReplaceDeskId) is not { } deskId || registry.DeviceOf(deskId) is not { } key)
            {
                return new DeviceResult(DeviceOutcome.UnknownDevice);
            }

            replace = key;
        }

        if (request.PcKey is not null && !PcKey.IsValid(request.PcKey))
        {
            return new DeviceResult(DeviceOutcome.BadRequest);
        }

        var os = new string((request.Os ?? "").Where(char.IsAsciiLetterOrDigit).Take(16).ToArray()).ToLowerInvariant();
        var installId = new string((request.InstallId ?? "").Where(char.IsAsciiLetterOrDigit).Take(64).ToArray()).ToLowerInvariant();
        var registration = await directory.RegisterDeviceAsync(
            person,
            new DeskDeviceRequest(name, os, request.GroupId, replace, installId, DeviceOrigins.Normalize(origin), DeskSettings.CleanName(person.ShownName), settings.Current.MaxDevicesPerAccount),
            cancellationToken);
        switch (registration.Outcome)
        {
            case DeskDeviceRegistrationOutcome.TooMany:
                return new DeviceResult(DeviceOutcome.TooMany);
            case DeskDeviceRegistrationOutcome.UnknownGroup:
                return new DeviceResult(DeviceOutcome.UnknownGroup);
            case DeskDeviceRegistrationOutcome.UnknownDevice:
                return new DeviceResult(DeviceOutcome.UnknownDevice);
            case DeskDeviceRegistrationOutcome.NotAllowed:
                return new DeviceResult(DeviceOutcome.NotAllowed);
        }

        var id = registry.DeviceId(registration.Key, request.PcKey);
        var now = DateTimeOffset.UtcNow;
        audit.Record(new DeskLogEntry
        {
            Kind = replace is null ? "Desk device registered" : "Desk device renewed",
            Started = now,
            Ended = now,
            UserId = person.Id,
            UserName = person.UserName,
            DeskId = id,
            HostName = registration.Name,
            HostKind = "device",
            Outcome = registration.GroupName is null ? "user" : "group",
            Address = address.Length > 0 ? address : null,
            Origin = DeviceOrigins.Normalize(origin) is { Length: > 0 } known ? known : null,
        });
        return new DeviceResult(
            DeviceOutcome.Done,
            new DeviceResponse(id, registration.Token, registration.Name, registration.GroupName is null ? DeviceAssignment.User : DeviceAssignment.Group, registration.GroupName),
            registration.Key);
    }

    // The person's own devices (online or not).
    public async Task<IReadOnlyList<DeviceEntry>> DevicesAsync(DeskPerson person, CancellationToken cancellationToken) =>
        ToEntries(await directory.OwnDevicesAsync(person, cancellationToken), all: false);

    // Every account's devices for an administrator (DeviceEntry.Owner says whose); null for a person who is no administrator.
    public async Task<IReadOnlyList<DeviceEntry>?> AllDevicesAsync(DeskPerson person, CancellationToken cancellationToken) =>
        person.IsAdmin ? ToEntries(await directory.AllDevicesAsync(person, cancellationToken), all: true) : null;

    private List<DeviceEntry> ToEntries(IReadOnlyList<DeskOwnDevice> devices, bool all) =>
        devices
            .Select(device => new DeviceEntry(
                registry.DeviceId(device.Key),
                device.Name,
                device.Os,
                device.Online,
                device.GroupName is null ? DeviceAssignment.User : DeviceAssignment.Group,
                device.GroupName,
                device.InstallId.Length == 0 ? null : device.InstallId)
            {
                Origin = device.Origin.Length == 0 ? null : device.Origin,
                Supporter = device.Supporter.Length == 0 ? null : device.Supporter,
                Owner = all && device.Owner.Length > 0 ? device.Owner : null,
                Created = device.Created,
                LastSeen = device.LastSeen,
            })
            .ToList();

    // Takes one of the person's own devices away - or, with all = true and an administrator, any device. False: it is not theirs (or not there) - the answer is the same. The agent of the device is
    // told to remove itself first when it is online (desk.uninstall: an agent that an app set up does; any other ignores it), then its token stops working.
    public async Task<bool> RemoveDeviceAsync(DeskPerson person, string? deskId, CancellationToken cancellationToken, string address = "", bool all = false)
    {
        if (!directory.SupportsDevices || registry.DeviceOf(DeskApi.ParseId(deskId)) is not { } key)
        {
            return false;
        }

        if (all && !person.IsAdmin)
        {
            return false;
        }

        var candidates = all ? await directory.AllDevicesAsync(person, cancellationToken) : await directory.OwnDevicesAsync(person, cancellationToken);
        var device = candidates.FirstOrDefault(candidate => candidate.Key == key);
        if (device is null)
        {
            return false;
        }

        return await TakeDeviceAwayAsync(person, key, device.Name, device.Origin, DeskApi.ParseId(deskId)!, address, all, cancellationToken);
    }

    internal async Task<bool> TakeDeviceAwayAsync(DeskPerson person, Guid key, string name, string origin, string deskId, string address, bool any, CancellationToken cancellationToken, bool tellAgent = true)
    {
        var instructed = false;
        if (tellAgent && directory.DeviceLink(key) is { IsOpen: true } link)
        {
            try
            {
                await link.SendEventAsync(DeskOps.Uninstall, new System.Text.Json.Nodes.JsonObject { ["reason"] = "removed" });
                instructed = true;
                // The host program lets go of the connection when it removes the device, and a connection that is cut off can lose what is on its way: the agent gets a moment to take it.
                await Task.Delay(UninstallGrace, cancellationToken);
            }
            catch (Exception exception) when (exception is InvalidOperationException or System.Net.WebSockets.WebSocketException or ObjectDisposedException)
            {
                // the agent is gone already: its token stops working all the same
            }
        }

        if (!(any ? await directory.RemoveAnyDeviceAsync(person, key, cancellationToken) : await directory.RemoveDeviceAsync(person, key, cancellationToken)))
        {
            return false;
        }

        registry.ForgetDevice(key);
        var now = DateTimeOffset.UtcNow;
        audit.Record(new DeskLogEntry
        {
            Kind = "Desk device removed",
            Started = now,
            Ended = now,
            UserId = person.Id,
            UserName = person.UserName,
            DeskId = deskId,
            HostName = name,
            HostKind = "device",
            Outcome = instructed ? "uninstall" : "none",
            Address = address.Length > 0 ? address : null,
            Origin = DeviceOrigins.Normalize(origin) is { Length: > 0 } known ? known : null,
        });
        return true;
    }

    // The invitations of a user that still count, newest first (the page "QuickDesk erstellen").
    public IReadOnlyList<DeskInvite> InvitesOf(Guid userId) => registry.InvitesOf(userId);

    public bool IsInviteValid(string? code) => registry.IsInviteValid(code);

    // The sessions that run or wait for the host's answer right now (the pages of the host program show them with their mode).
    // Step 13: with the anonymous ones and those on relay nodes (DeskActiveSession.Anonymous, Until, Node).
    public IReadOnlyList<DeskActiveSession> ActiveSessions() => registry.ActiveSessions();

    // Step 13: the relay nodes as their heartbeats tell them (empty for a server without nodes).
    public IReadOnlyList<DeskNodeState> Nodes() => nodes?.Nodes() ?? [];

    // Step 13: an administrator ends an anonymous session or one on a relay node ("Beenden"). False for any other.
    public bool CloseSession(string session) => nodes?.Close(session) ?? false;

    // The setting of the server: whether QuickDesk may be used at all.
    public bool QuickDeskAllowed => settings.Current.QuickDesk != DeskApi.QuickOff;

    // The host a viewer asked for by its id. A QuickDesk host may be reached by anybody signed in who knows its id (the password is the host's to
    // check, and so is the question); a device only by who may connect to it, as in the browser.
    // Step 16: a QuickDesk host that came with an invitation or a permanent link only by who sees it (DeskRegistry.MayReach: the invitation's supporter, its queue, who sees all
    // sessions) - for anybody else it is not there.
    public async Task<Resolution> ResolveAsync(DeskPerson person, string? deskId, CancellationToken cancellationToken)
    {
        if (DeskApi.ParseId(deskId) is not { } id)
        {
            return new Resolution(null, ResolveProblem.NotFound);
        }

        // (A PC whose installed agent holds the same id is then reached as the device, by who may connect to that.)
        if (registry.Find(id) is { IsConnected: true, Link: { } hostLink } host && DeskRegistry.MayReach(person, host))
        {
            // A supporter of the host's queue (the firm of the invitation or the permanent link) counts as the one who invited: no password, the question at the PC stays.
            var queueMember = host.QueueId is { } queue && person.Queues.Contains(queue);
            return new Resolution(new DeskTarget(host.DeskId, host.Name, "quick", hostLink, host.InviteOwnerId, WatchOnly: false, SupportsViewMode: host.SupportsViewMode, HostViewOnly: host.ViewOnly) { QueueMember = queueMember, Host = host }, ResolveProblem.None);
        }

        if (registry.DeviceOf(id) is not { } deviceKey)
        {
            return new Resolution(null, ResolveProblem.NotFound);
        }

        var access = await directory.OpenDeviceAsync(person, deviceKey, cancellationToken);
        return access.Problem switch
        {
            DeskDeviceProblem.None => new Resolution(new DeskTarget(id, access.Name, "device", access.Link!, null, access.WatchOnly), ResolveProblem.None),
            DeskDeviceProblem.Forbidden => new Resolution(null, ResolveProblem.Forbidden),
            DeskDeviceProblem.Unreachable => new Resolution(null, ResolveProblem.Unreachable, access.Message),
            _ => new Resolution(null, ResolveProblem.NotFound),
        };
    }
}
