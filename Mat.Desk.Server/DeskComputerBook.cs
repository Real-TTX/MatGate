using Mat.Remote.Contracts.Desk;

namespace Mat.Desk.Server;

// Step 14 A (docs/thixdesk-plan.md): the saved computers, groups and profiles of one account - the business side of the ways in DeskComputerPaths, and what a host program's own
// pages call (MatDesk "Meine Computer") with the person they signed in. Keeps nothing itself: each call reads the person's list from the IDeskStore, checks, changes and writes it
// whole, under one lock (two calls of the same person cannot lose each other's change). Everything here is the viewer's wish; nothing of it reaches a host unasked.
public sealed class DeskComputerBook(IDeskStore store, Func<DateTimeOffset>? clock = null)
{
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public enum Problem
    {
        None,

        // 400 bad_request: no body, no name, a Desk-ID that is not nine digits.
        BadRequest,

        // 400 too_long: a name over DeskComputerLimits.MaxName, a note over MaxNote.
        TooLong,

        // 400 bad_settings: DeskConnectionSettings.Problem() said why.
        BadSettings,

        // 404
        UnknownComputer,
        UnknownGroup,
        UnknownProfile,

        // 409 too_many: DeskComputerLimits.
        TooMany,

        // 501: the host program keeps no lists (IDeskStore.SupportsComputers).
        NotSupported,
    }

    public sealed record Result<T>(Problem Problem, T? Value = default)
    {
        public bool Ok => Problem == Problem.None;
    }

    public bool Supported => store.SupportsComputers;

    // GET: the person's list (empty when they have none). Computers by name, groups by order and name, profiles by name.
    public Result<DeskComputerList> List(DeskPerson person)
    {
        if (!Supported)
        {
            return new(Problem.NotSupported);
        }

        lock (_gate)
        {
            return new(Problem.None, Sorted(Load(person)));
        }
    }

    // PUT computers/{id}: makes or replaces the computer with this id.
    public Result<DeskSavedComputer> PutComputer(DeskPerson person, Guid id, DeskSavedComputer? body)
    {
        if (!Supported)
        {
            return new(Problem.NotSupported);
        }

        if (body is null || id == Guid.Empty || DeskIdOf(body.DeskId) is not { } deskId)
        {
            return new(Problem.BadRequest);
        }

        var (name, nameProblem) = Name(body.Name);
        var (note, noteProblem) = Note(body.Note);
        if (nameProblem != Problem.None || noteProblem != Problem.None)
        {
            return new(nameProblem != Problem.None ? nameProblem : noteProblem);
        }

        if (body.Settings?.Problem() is not null)
        {
            return new(Problem.BadSettings);
        }

        lock (_gate)
        {
            var list = Load(person);
            if (body.GroupId is { } groupId && list.Groups.All(group => group.Id != groupId))
            {
                return new(Problem.UnknownGroup);
            }

            if (body.ProfileId is { } profileId && list.Profiles.All(profile => profile.Id != profileId))
            {
                return new(Problem.UnknownProfile);
            }

            var computers = list.Computers.ToList();
            var index = computers.FindIndex(computer => computer.Id == id);
            if (index < 0 && computers.Count >= DeskComputerLimits.MaxComputers)
            {
                return new(Problem.TooMany);
            }

            var saved = body with { Id = id, DeskId = deskId, Name = name, Note = note, Updated = _clock() };
            if (index < 0)
            {
                computers.Add(saved);
            }
            else
            {
                computers[index] = saved;
            }

            Save(person, list with { Computers = computers });
            return new(Problem.None, saved);
        }
    }

    public Problem DeleteComputer(DeskPerson person, Guid id)
    {
        if (!Supported)
        {
            return Problem.NotSupported;
        }

        lock (_gate)
        {
            var list = Load(person);
            if (list.Computers.All(computer => computer.Id != id))
            {
                return Problem.UnknownComputer;
            }

            Save(person, list with { Computers = [.. list.Computers.Where(computer => computer.Id != id)] });
            return Problem.None;
        }
    }

    // PUT groups/{id}.
    public Result<DeskComputerGroup> PutGroup(DeskPerson person, Guid id, DeskComputerGroup? body)
    {
        if (!Supported)
        {
            return new(Problem.NotSupported);
        }

        if (body is null || id == Guid.Empty)
        {
            return new(Problem.BadRequest);
        }

        var (name, problem) = Name(body.Name);
        if (problem != Problem.None)
        {
            return new(problem);
        }

        lock (_gate)
        {
            var list = Load(person);
            if (body.ProfileId is { } profileId && list.Profiles.All(profile => profile.Id != profileId))
            {
                return new(Problem.UnknownProfile);
            }

            var groups = list.Groups.ToList();
            var index = groups.FindIndex(group => group.Id == id);
            if (index < 0 && groups.Count >= DeskComputerLimits.MaxGroups)
            {
                return new(Problem.TooMany);
            }

            var saved = body with { Id = id, Name = name, Updated = _clock() };
            if (index < 0)
            {
                groups.Add(saved);
            }
            else
            {
                groups[index] = saved;
            }

            Save(person, list with { Groups = groups });
            return new(Problem.None, saved);
        }
    }

    // DELETE groups/{id}: its computers go to "Ohne Gruppe".
    public Problem DeleteGroup(DeskPerson person, Guid id)
    {
        if (!Supported)
        {
            return Problem.NotSupported;
        }

        lock (_gate)
        {
            var list = Load(person);
            if (list.Groups.All(group => group.Id != id))
            {
                return Problem.UnknownGroup;
            }

            var now = _clock();
            Save(person, list with
            {
                Groups = [.. list.Groups.Where(group => group.Id != id)],
                Computers = [.. list.Computers.Select(computer => computer.GroupId == id ? computer with { GroupId = null, Updated = now } : computer)],
            });
            return Problem.None;
        }
    }

    // PUT profiles/{id}. A profile that is the default makes every other one not the default.
    public Result<DeskProfile> PutProfile(DeskPerson person, Guid id, DeskProfile? body)
    {
        if (!Supported)
        {
            return new(Problem.NotSupported);
        }

        if (body is null || id == Guid.Empty)
        {
            return new(Problem.BadRequest);
        }

        var (name, problem) = Name(body.Name);
        if (problem != Problem.None)
        {
            return new(problem);
        }

        var settings = body.Settings ?? DeskConnectionSettings.Empty;
        if (settings.Problem() is not null)
        {
            return new(Problem.BadSettings);
        }

        lock (_gate)
        {
            var list = Load(person);
            var profiles = list.Profiles.ToList();
            var index = profiles.FindIndex(profile => profile.Id == id);
            if (index < 0 && profiles.Count >= DeskComputerLimits.MaxProfiles)
            {
                return new(Problem.TooMany);
            }

            var now = _clock();
            var saved = body with { Id = id, Name = name, Settings = settings, Updated = now };
            if (saved.IsDefault)
            {
                profiles = [.. profiles.Select(profile => profile.IsDefault && profile.Id != id ? profile with { IsDefault = false, Updated = now } : profile)];
            }

            if (index < 0)
            {
                profiles.Add(saved);
            }
            else
            {
                profiles[index] = saved;
            }

            Save(person, list with { Profiles = profiles });
            return new(Problem.None, saved);
        }
    }

    // DELETE profiles/{id}: computers and groups with it fall back to the default.
    public Problem DeleteProfile(DeskPerson person, Guid id)
    {
        if (!Supported)
        {
            return Problem.NotSupported;
        }

        lock (_gate)
        {
            var list = Load(person);
            if (list.Profiles.All(profile => profile.Id != id))
            {
                return Problem.UnknownProfile;
            }

            var now = _clock();
            Save(person, new DeskComputerList(
                [.. list.Computers.Select(computer => computer.ProfileId == id ? computer with { ProfileId = null, Updated = now } : computer)],
                [.. list.Groups.Select(group => group.ProfileId == id ? group with { ProfileId = null, Updated = now } : group)],
                [.. list.Profiles.Where(profile => profile.Id != id)]));
            return Problem.None;
        }
    }

    // POST computers/import: the desktop app's entries of this server from before, once. A computer whose Desk-ID (or id) the list has already is skipped - the entry there wins;
    // groups are matched by name (case does not count), a new name becomes a new group. What does not pass the checks (no name, a bad Desk-ID, bad settings) and what is over the
    // limits is left out; names and notes that are too long are cut. Profiles named by imported entries that the list does not have are dropped (the app has none of its own yet).
    public Result<DeskComputerList> Import(DeskPerson person, DeskComputerImport? body)
    {
        if (!Supported)
        {
            return new(Problem.NotSupported);
        }

        if (body is null)
        {
            return new(Problem.BadRequest);
        }

        lock (_gate)
        {
            var list = Load(person);
            var now = _clock();
            var groups = list.Groups.ToList();
            var computers = list.Computers.ToList();
            var profileIds = list.Profiles.Select(profile => profile.Id).ToHashSet();

            // The imported group's id -> the group of the list it became.
            var groupMap = new Dictionary<Guid, Guid>();
            foreach (var group in body.Groups ?? [])
            {
                if (group is null || Cut(group.Name, DeskComputerLimits.MaxName) is not { Length: > 0 } name)
                {
                    continue;
                }

                if (groups.FirstOrDefault(existing => string.Equals(existing.Name, name, StringComparison.OrdinalIgnoreCase)) is { } same)
                {
                    groupMap[group.Id] = same.Id;
                    continue;
                }

                if (groups.Count >= DeskComputerLimits.MaxGroups)
                {
                    continue;
                }

                var id = group.Id != Guid.Empty && groups.All(existing => existing.Id != group.Id) ? group.Id : Guid.NewGuid();
                groups.Add(new DeskComputerGroup(id, name, group.Order, group.ProfileId is { } p && profileIds.Contains(p) ? p : null, now));
                groupMap[group.Id] = id;
            }

            foreach (var computer in body.Computers ?? [])
            {
                if (computer is null || DeskIdOf(computer.DeskId) is not { } deskId || Cut(computer.Name, DeskComputerLimits.MaxName) is not { Length: > 0 } name ||
                    computer.Settings?.Problem() is not null)
                {
                    continue;
                }

                if (computers.Count >= DeskComputerLimits.MaxComputers)
                {
                    break;
                }

                if (computers.Any(existing => existing.DeskId == deskId || existing.Id == computer.Id))
                {
                    continue;
                }

                computers.Add(computer with
                {
                    Id = computer.Id != Guid.Empty ? computer.Id : Guid.NewGuid(),
                    DeskId = deskId,
                    Name = name,
                    Note = Cut(computer.Note, DeskComputerLimits.MaxNote) is { Length: > 0 } note ? note : null,
                    GroupId = computer.GroupId is { } g && groupMap.TryGetValue(g, out var mapped) ? mapped : computer.GroupId is { } own && groups.Any(group => group.Id == own) ? own : null,
                    ProfileId = computer.ProfileId is { } p && profileIds.Contains(p) ? p : null,
                    Updated = now,
                });
            }

            var result = new DeskComputerList(computers, groups, list.Profiles);
            Save(person, result);
            return new(Problem.None, Sorted(result));
        }
    }

    // The error word of a problem, as the ways answer it ({"error": ...}).
    public static string ErrorOf(Problem problem) => problem switch
    {
        Problem.TooLong => "too_long",
        Problem.BadSettings => "bad_settings",
        Problem.UnknownComputer => "unknown_computer",
        Problem.UnknownGroup => "unknown_group",
        Problem.UnknownProfile => "unknown_profile",
        Problem.TooMany => "too_many",
        Problem.NotSupported => "not_supported",
        _ => "bad_request",
    };

    // A Desk-ID as it is kept: nine digits, spaces left out; null for anything else.
    public static string? DeskIdOf(string? text)
    {
        var id = (text ?? "").Replace(" ", "", StringComparison.Ordinal);
        return id.Length == 9 && id.All(char.IsAsciiDigit) ? id : null;
    }

    private DeskComputerList Load(DeskPerson person)
    {
        var list = store.LoadComputers(Key(person));
        return new DeskComputerList(list?.Computers ?? [], list?.Groups ?? [], list?.Profiles ?? []);
    }

    private void Save(DeskPerson person, DeskComputerList list) => store.SaveComputers(Key(person), list);

    private static string Key(DeskPerson person) => person.Id.ToString("D");

    private static DeskComputerList Sorted(DeskComputerList list) => new(
        [.. list.Computers.OrderBy(computer => computer.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(computer => computer.DeskId, StringComparer.Ordinal)],
        [.. list.Groups.OrderBy(group => group.Order).ThenBy(group => group.Name, StringComparer.CurrentCultureIgnoreCase)],
        [.. list.Profiles.OrderBy(profile => profile.Name, StringComparer.CurrentCultureIgnoreCase)]);

    private static string Clean(string? text) => new string((text ?? "").Where(character => !char.IsControl(character)).ToArray()).Trim();

    private static (string Name, Problem Problem) Name(string? text)
    {
        var name = Clean(text);
        return name.Length == 0 ? (name, Problem.BadRequest) : name.Length > DeskComputerLimits.MaxName ? (name, Problem.TooLong) : (name, Problem.None);
    }

    // A note keeps its line breaks; empty is none.
    private static (string? Note, Problem Problem) Note(string? text)
    {
        var note = new string((text ?? "").Where(character => character is '\n' or '\r' or '\t' || !char.IsControl(character)).ToArray()).Trim();
        return note.Length > DeskComputerLimits.MaxNote ? (null, Problem.TooLong) : (note.Length == 0 ? null : note, Problem.None);
    }

    private static string Cut(string? text, int max)
    {
        var clean = Clean(text);
        return clean.Length > max ? clean[..max].Trim() : clean;
    }
}
