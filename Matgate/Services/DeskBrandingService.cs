using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Models;

namespace Matgate.Services;

// Step 16 E (docs/thixdesk-plan.md): QuickDesk in an own design and permanent links in Matgate - the business layer of Administration -> Remote maintenance, of the page /q/<code>
// and of "QuickDesk erstellen", and Matgate's IDeskBranding for the library (feature "brand", GET /app/api/desk/quick/brand, the logos, GET /app/api/desk/designs).
//
// Matgate has no organisations: the server is the one organisation (its name: the display name of Remote maintenance), its administrator keeps the designs and the links. The waiting
// queue of an invitation or a link is the server's (DeskQueues.Server: served by everybody with "Fernwartung: Server-Warteschlange bedienen") or a group's (DeskQueues.Group: its members).
// A person's queues (DeskPerson.Queues, QueuesOf): the server's for who serves it, the ones of their groups, every one for an administrator - a supporter of the host's
// queue needs no password from the customer (the question at the PC stays), as the library decides.
//
// The rules of a design are the plan's table (DeskBrandLimits, DeskBrandText); the logo is always drawn anew (DeskLogoImages); the accent is checked for contrast (DeskBrandColours).
// Every change of a design counts its version up (QuickDesk fetches it again, the logo's address changes). Nothing is blocked in Matgate: there is nobody above the administrator.
public sealed class DeskBrandingService(DeskBrandingStore store, JsonDataStore data, DeskSettingsStore settings, DeskServerOptions options, DeskRegistry registry) : IDeskBranding
{
    // How many designs and links the server keeps at most (a design list goes to the apps whole: DeskApi.MaxDesignChoices).
    public const int MaxDesigns = DeskApi.MaxDesignChoices;
    public const int MaxLinks = 100;

    // Hosts of one link at once: 1 to this (DeskApi.QuickLinkMaxHosts by default).
    public const int MaxHostsLimit = 200;

    // The internal note of a link.
    public const int LinkNoteLength = 200;

    // ---- designs

    // The designs, the default first, then by name.
    public IReadOnlyList<DeskDesign> Designs() =>
        [.. store.Read().Designs.OrderByDescending(design => design.IsDefault).ThenBy(design => design.InternalName, StringComparer.CurrentCultureIgnoreCase)];

    public DeskDesign? FindDesign(string? id) => store.Read().Designs.FirstOrDefault(design => design.Id == id);

    // The name of the one organisation (the server): what Remote maintenance calls it, else "MatGate".
    public string Organisation => settings.Current.DisplayName is { Length: > 0 } name ? name : options.DefaultName;

    // Makes (id null) or changes a design. A logo replaces the old one, removeLogo takes it away; nothing is saved while a field is wrong. The first design is the default.
    public DeskBrandingResult SaveDesign(string? id, DeskDesignInput input, DeskLogoUpload? logo, bool removeLogo)
    {
        var errors = Check(input, out var clean);
        DeskLogoResult? made = null;
        if (logo is { Bytes.Length: > 0 })
        {
            made = DeskLogoImages.Make(logo.Bytes, logo.FileName, logo.ContentType);
            if (made.Png is null)
            {
                errors.Add(new DeskFieldError("logo", made.German!, made.English!));
            }
        }

        if (errors.Count > 0)
        {
            return new DeskBrandingResult(null, errors);
        }

        return store.Update(all =>
        {
            DeskDesign? design;
            if (id is not null)
            {
                design = all.Designs.FirstOrDefault(candidate => candidate.Id == id);
                if (design is null)
                {
                    return DeskBrandingResult.Fail("id", "Dieses Design gibt es nicht (mehr).", "This design does not exist (any more).");
                }

                design.Version++;
            }
            else
            {
                if (all.Designs.Count >= MaxDesigns)
                {
                    return DeskBrandingResult.Fail("id", $"Höchstens {MaxDesigns} Designs.", $"{MaxDesigns} designs at most.");
                }

                design = new DeskDesign();
                all.Designs.Add(design);
            }

            design.InternalName = clean.InternalName!;
            design.DisplayName = clean.DisplayName!;
            design.Accent = clean.Accent;
            design.Welcome = clean.Welcome;
            design.Note = clean.Note;
            design.Phone = clean.Phone;
            design.Email = clean.Email;
            design.Web = clean.Web;
            design.QuestionNote = clean.QuestionNote;
            design.UpdatedAt = DateTimeOffset.UtcNow;
            if (made?.Png is { } png)
            {
                store.WriteLogo(design.Id, png);
                design.HasLogo = true;
            }
            else if (removeLogo && design.HasLogo)
            {
                store.DeleteLogo(design.Id);
                design.HasLogo = false;
            }

            if (input.IsDefault || !all.Designs.Any(other => other.IsDefault && other != design))
            {
                foreach (var other in all.Designs)
                {
                    other.IsDefault = other == design;
                }
            }

            return new DeskBrandingResult(design.Id, []);
        });
    }

    public bool MakeDefault(string id) => store.Update(all =>
    {
        if (all.Designs.All(design => design.Id != id))
        {
            return false;
        }

        foreach (var design in all.Designs)
        {
            design.IsDefault = design.Id == id;
        }

        return true;
    });

    // Deletes a design that no permanent link uses; the default goes to the oldest design left.
    public DeskBrandingResult DeleteDesign(string id) => store.Update(all =>
    {
        var design = all.Designs.FirstOrDefault(candidate => candidate.Id == id);
        if (design is null)
        {
            return DeskBrandingResult.Fail("id", "Dieses Design gibt es nicht (mehr).", "This design does not exist (any more).");
        }

        if (all.Links.Any(link => link.DesignId == id))
        {
            return DeskBrandingResult.Fail("id", "Ein Dauer-Link nutzt dieses Design – erst den Link ändern oder löschen.", "A permanent link uses this design - change or delete the link first.");
        }

        all.Designs.Remove(design);
        store.DeleteLogo(design.Id);
        if (design.IsDefault && all.Designs.OrderBy(other => other.CreatedAt).FirstOrDefault() is { } next)
        {
            next.IsDefault = true;
        }

        return new DeskBrandingResult(id, []);
    });

    // Checks the fields of a design and gives them cleaned (the plan's table; texts as DeskBrandText.Clean leaves them).
    public static List<DeskFieldError> Check(DeskDesignInput input, out DeskDesignInput clean)
    {
        var errors = new List<DeskFieldError>();
        var internalName = DeskBrandText.Clean(input.InternalName, DeskBrandLimits.InternalNameLength);
        var displayName = DeskBrandText.Clean(input.DisplayName, DeskBrandLimits.NameLength);
        if (internalName is null)
        {
            errors.Add(new DeskFieldError("internalName", "Der interne Name fehlt.", "The internal name is missing."));
        }

        if (displayName is null)
        {
            errors.Add(new DeskFieldError("displayName", "Der Anzeigename fehlt.", "The display name is missing."));
        }

        string? accent = null;
        if (!string.IsNullOrWhiteSpace(input.Accent))
        {
            accent = DeskBrandText.Colour(input.Accent);
            if (accent is null)
            {
                errors.Add(new DeskFieldError("accent", "Die Farbe muss #RRGGBB sein.", "The colour must be #RRGGBB."));
            }
        }

        TooLong(errors, "welcome", input.Welcome, DeskBrandLimits.WelcomeLength);
        TooLong(errors, "note", input.Note, DeskBrandLimits.NoteLength);
        TooLong(errors, "questionNote", input.QuestionNote, DeskBrandLimits.QuestionNoteLength);
        var phone = Optional(errors, "phone", input.Phone, DeskBrandText.Phone, "Die Telefonnummer ist ungültig.", "The phone number is not valid.");
        var email = Optional(errors, "email", input.Email, DeskBrandText.Email, "Die E-Mail-Adresse ist ungültig.", "The e-mail address is not valid.");
        var web = Optional(errors, "web", input.Web, DeskBrandText.Web, "Die Website muss eine https-Adresse sein.", "The website must be an https address.");
        clean = new DeskDesignInput(
            internalName,
            displayName,
            accent,
            DeskBrandText.Clean(input.Welcome, DeskBrandLimits.WelcomeLength),
            DeskBrandText.Clean(input.Note, DeskBrandLimits.NoteLength, paragraphs: true),
            phone,
            email,
            web,
            DeskBrandText.Clean(input.QuestionNote, DeskBrandLimits.QuestionNoteLength),
            input.IsDefault);
        return errors;
    }

    private static void TooLong(List<DeskFieldError> errors, string field, string? value, int max)
    {
        if (value is not null && value.Trim().Length > max)
        {
            errors.Add(new DeskFieldError(field, $"Höchstens {max} Zeichen.", $"{max} characters at most."));
        }
    }

    private static string? Optional(List<DeskFieldError> errors, string field, string? value, Func<string?, string?> rule, string german, string english)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var clean = rule(value);
        if (clean is null)
        {
            errors.Add(new DeskFieldError(field, german, english));
        }

        return clean;
    }

    // ---- permanent links

    // The links, oldest first.
    public IReadOnlyList<DeskLinkRecord> Links() => [.. store.Read().Links.OrderBy(link => link.CreatedAt)];

    public DeskLinkRecord? FindLink(Guid id) => store.Read().Links.FirstOrDefault(link => link.Id == id);

    // A new link to a design and a queue. Refused at the limit and when the server's address is too long (or not https) for a QuickDesk file with a link's code.
    public async Task<DeskBrandingResult> CreateLinkAsync(string? designId, string? queue, string? note, int maxHosts, Uri publicAddress, CancellationToken cancellationToken = default)
    {
        if (QuickDeskFiles.AddressProblem(publicAddress, new string('A', DeskApi.QuickLinkLength), link: true) is var problem and not QuickDeskFiles.Problem.None)
        {
            return problem == QuickDeskFiles.Problem.NotHttps
                ? DeskBrandingResult.Fail("address", "QuickDesk braucht die https-Adresse dieses Servers (MAT_PUBLIC_URL).", "QuickDesk needs the https address of this server (MAT_PUBLIC_URL).")
                : DeskBrandingResult.Fail("address", "Die Adresse dieses Servers ist zu lang für den Namen einer QuickDesk-Datei mit Dauer-Link (MAT_PUBLIC_URL).", "This server's address is too long for the name of a QuickDesk file with a permanent link (MAT_PUBLIC_URL).");
        }

        if (await CheckQueueAsync(queue, cancellationToken) is { } queueError)
        {
            return queueError;
        }

        return store.Update(all =>
        {
            if (all.Links.Count >= MaxLinks)
            {
                return DeskBrandingResult.Fail("id", $"Höchstens {MaxLinks} Dauer-Links.", $"{MaxLinks} permanent links at most.");
            }

            if (all.Designs.All(design => design.Id != designId))
            {
                return DeskBrandingResult.Fail("designId", "Bitte ein Design wählen.", "Please choose a design.");
            }

            var link = new DeskLinkRecord
            {
                Code = NewCode(all),
                DesignId = designId!,
                Queue = queue!,
                Note = DeskBrandText.Clean(note, LinkNoteLength),
                MaxHosts = Math.Clamp(maxHosts, 1, MaxHostsLimit),
            };
            all.Links.Add(link);
            return new DeskBrandingResult(link.Id.ToString(), []);
        });
    }

    public async Task<DeskBrandingResult> UpdateLinkAsync(Guid id, string? designId, string? queue, string? note, bool enabled, int maxHosts, CancellationToken cancellationToken = default)
    {
        if (await CheckQueueAsync(queue, cancellationToken) is { } queueError)
        {
            return queueError;
        }

        return store.Update(all =>
        {
            var link = all.Links.FirstOrDefault(candidate => candidate.Id == id);
            if (link is null)
            {
                return DeskBrandingResult.Fail("id", "Diesen Dauer-Link gibt es nicht (mehr).", "This permanent link does not exist (any more).");
            }

            if (all.Designs.All(design => design.Id != designId))
            {
                return DeskBrandingResult.Fail("designId", "Bitte ein Design wählen.", "Please choose a design.");
            }

            link.DesignId = designId!;
            link.Queue = queue!;
            link.Note = DeskBrandText.Clean(note, LinkNoteLength);
            link.Enabled = enabled;
            link.MaxHosts = Math.Clamp(maxHosts, 1, MaxHostsLimit);
            return new DeskBrandingResult(link.Id.ToString(), []);
        });
    }

    public bool SetLinkEnabled(Guid id, bool enabled) => store.Update(all =>
    {
        if (all.Links.FirstOrDefault(link => link.Id == id) is not { } link)
        {
            return false;
        }

        link.Enabled = enabled;
        return true;
    });

    // "Neu erzeugen": a new code; the old one is void at once (a QuickDesk file with it cannot register any more). The counters stay.
    public string? RegenerateLink(Guid id) => store.Update(all =>
    {
        if (all.Links.FirstOrDefault(link => link.Id == id) is not { } link)
        {
            return null;
        }

        link.Code = NewCode(all);
        return link.Code;
    });

    public bool DeleteLink(Guid id) => store.Update(all => all.Links.RemoveAll(link => link.Id == id) > 0);

    private static string NewCode(DeskBrandingData all)
    {
        while (true)
        {
            var code = DeskQuickLinks.NewCode();
            if (all.Links.All(link => link.Code != code))
            {
                return code;
            }
        }
    }

    private async Task<DeskBrandingResult?> CheckQueueAsync(string? queue, CancellationToken cancellationToken)
    {
        if (queue == DeskQueues.Server)
        {
            return null;
        }

        return DeskQueues.GroupOf(queue) is { } group && (await data.GetGroupsAsync(cancellationToken)).Any(candidate => candidate.Id == group)
            ? null
            : DeskBrandingResult.Fail("queue", "Bitte eine Warteschlange wählen (Server oder Gruppe).", "Please choose a waiting queue (the server or a group).");
    }

    // What the public page of a link shows (anybody, no sign-in); null when there is no such link, it is off, its design is gone, or QuickDesk is off on the server.
    public DeskPublicLink? PublicLink(string? code)
    {
        var normalized = DeskRegistry.NormalizeInvite(code);
        if (!DeskApi.IsQuickLinkCode(normalized) || settings.Current.QuickDesk == DeskApi.QuickOff)
        {
            return null;
        }

        var all = store.Read();
        if (all.Links.FirstOrDefault(link => link.Code == normalized) is not { Enabled: true } link
            || all.Designs.FirstOrDefault(design => design.Id == link.DesignId) is not { } design)
        {
            return null;
        }

        return new DeskPublicLink(
            link.Code,
            design.DisplayName,
            Organisation,
            design.HasLogo ? DeskApi.BrandLogoPath(design.Id, design.Version) : null,
            DeskBrandColours.Of(design.Accent),
            design.Welcome,
            design.Note,
            design.Phone,
            design.Email,
            design.Web);
    }

    // ---- queues and invitations

    // The waiting queues a person sees: the server's for who serves it (MatgateUser.ServesServerQueue), every group's for an administrator, else the ones of their groups.
    public static IReadOnlySet<string> QueuesOf(MatgateUser user, IReadOnlyList<UserGroup> groups)
    {
        var queues = new HashSet<string>(StringComparer.Ordinal);
        if (user.IsAdmin || user.ServesServerQueue)
        {
            queues.Add(DeskQueues.Server);
        }

        foreach (var group in groups.Where(group => user.IsAdmin || group.MemberIds.Contains(user.Id)))
        {
            queues.Add(DeskQueues.Group(group.Id));
        }

        return queues;
    }

    // The queues a person may send an invitation to (besides their own list): the server's, and the groups they are in (an administrator: every group).
    public async Task<IReadOnlyList<(string Queue, string Name)>> InviteQueuesAsync(MatgateUser user, CancellationToken cancellationToken = default)
    {
        var groups = await data.GetGroupsAsync(cancellationToken);
        return [(DeskQueues.Server, Organisation), .. groups
            .Where(group => user.IsAdmin || group.MemberIds.Contains(user.Id))
            .OrderBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(group => (DeskQueues.Group(group.Id), group.Name))];
    }

    // An invitation from the page "QuickDesk erstellen": with a design (null: the default) and a queue (null: only the person's own list, as before step 16).
    // UnknownDesign/UnknownQueue: the choice is not one the person may make.
    public async Task<(DeskInvite? Invite, QuickDeskFiles.Problem Problem, bool BadChoice)> CreateInviteAsync(
        MatgateUser user, string? note, string? designId, string? queue, Uri publicAddress, CancellationToken cancellationToken = default)
    {
        var design = string.IsNullOrWhiteSpace(designId) ? DefaultDesign()?.Id : FindDesign(designId.Trim())?.Id;
        if (!string.IsNullOrWhiteSpace(designId) && design is null)
        {
            return (null, QuickDeskFiles.Problem.None, true);
        }

        var chosenQueue = string.IsNullOrWhiteSpace(queue) ? null : queue.Trim();
        if (chosenQueue is not null && (await InviteQueuesAsync(user, cancellationToken)).All(choice => choice.Queue != chosenQueue))
        {
            return (null, QuickDeskFiles.Problem.None, true);
        }

        if (QuickDeskFiles.AddressProblem(publicAddress, new string('A', DeskApi.InviteLength)) is var problem and not QuickDeskFiles.Problem.None)
        {
            return (null, problem, false);
        }

        return (registry.CreateInvite(user.Id, note, chosenQueue, design), QuickDeskFiles.Problem.None, false);
    }

    private DeskDesign? DefaultDesign() => store.Read().Designs.FirstOrDefault(design => design.IsDefault);

    // ---- IDeskBranding (asked by the library)

    public bool Supported => true;

    public Task<DeskQuickLink?> FindLinkAsync(string code, CancellationToken cancellationToken)
    {
        var link = store.Read().Links.FirstOrDefault(candidate => candidate.Code == code);
        return Task.FromResult(link is null
            ? null
            : new DeskQuickLink(link.Code, link.DesignId)
            {
                QueueId = link.Queue,
                Note = link.Note,
                Enabled = link.Enabled,
                MaxHosts = Math.Clamp(link.MaxHosts, 1, MaxHostsLimit),
            });
    }

    public Task<DeskBrand?> BrandAsync(string designId, CancellationToken cancellationToken) =>
        Task.FromResult(FindDesign(designId) is { } design ? BrandOf(design, Organisation) : null);

    // A design as QuickDesk is to show it (the library holds it to its rules afterwards): the accent per mode as DeskBrandColours fits it.
    public static DeskBrand BrandOf(DeskDesign design, string organisation)
    {
        var accent = DeskBrandColours.Of(design.Accent);
        return new DeskBrand(design.Id, design.Version, design.DisplayName)
        {
            Accent = accent is null ? null : new DeskBrandAccent(accent.Light, accent.Dark),
            Welcome = design.Welcome,
            Note = design.Note,
            Contact = design.Phone is null && design.Email is null && design.Web is null ? null : new DeskBrandContact(design.Phone, design.Email, design.Web),
            QuestionNote = design.QuestionNote,
            Logo = design.HasLogo ? DeskApi.BrandLogoPath(design.Id, design.Version) : null,
            Organisation = organisation,
        };
    }

    // Only the current version has a logo (an older address is gone with the change).
    public Task<byte[]?> LogoAsync(string designId, int version, CancellationToken cancellationToken) =>
        Task.FromResult(FindDesign(designId) is { HasLogo: true } design && design.Version == version ? store.ReadLogo(design.Id) : null);

    // An invitation from an app lands in the person's own list (as before step 16) with the design asked for, else the server's default.
    public Task<DeskInviteBranding?> InviteBrandingAsync(DeskPerson person, string? designId, CancellationToken cancellationToken)
    {
        if (designId is null)
        {
            return Task.FromResult<DeskInviteBranding?>(new DeskInviteBranding(null, DefaultDesign()?.Id));
        }

        return Task.FromResult<DeskInviteBranding?>(FindDesign(designId) is { } design ? new DeskInviteBranding(null, design.Id) : null);
    }

    // Every design of the server, to everybody who may invite (the default first).
    public Task<IReadOnlyList<DeskDesignChoice>> DesignsForAsync(DeskPerson person, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<DeskDesignChoice>>([.. Designs().Select(design => new DeskDesignChoice(design.Id, design.InternalName, design.IsDefault))]);

    // The counters of a link.
    public Task LinkUsedAsync(string code, DeskLinkUse use, CancellationToken cancellationToken)
    {
        store.Update(all =>
        {
            if (all.Links.FirstOrDefault(link => link.Code == code) is { } link)
            {
                if (use == DeskLinkUse.Download)
                {
                    link.Downloads++;
                }
                else
                {
                    link.Connections++;
                }

                link.LastUsed = DateTimeOffset.UtcNow;
            }

            return true;
        });
        return Task.CompletedTask;
    }
}
