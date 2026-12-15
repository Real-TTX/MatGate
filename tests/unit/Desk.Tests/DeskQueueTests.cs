using System.Text.Json.Nodes;
using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Services;
using Xunit;

namespace Matgate.Desk.Tests;

// Step 16 A (docs/thixdesk-plan.md): permanent links in the registry and every quick mode, the waiting queue and design a host takes from its invitation or link, "taken by",
// the field "l" of the file name, the contract of a design - with Matgate's own store, which keeps the queue and the design of an invitation in its file.
public sealed class DeskQueueTests
{
    private const string Code = "K7Q2K7Q2K7";

    private static QuickRequest Request(string? invite = null, string? link = null) => new("KUNDE-PC", "windows", "1.0", invite, Link: link);

    private static DeskQuickLink Link(string code = Code, string? queue = "org-a") => new(code, "design-a") { QueueId = queue };

    [Fact]
    public void A_permanent_link_counts_like_an_invitation_in_every_quick_mode()
    {
        using var rig = new Rig();

        Assert.Equal(DeskRegistry.RegisterProblem.None, rig.Registry.Register(Request(link: Code), DeskApi.QuickOn, "a", link: Link()).Problem);
        Assert.Equal(DeskRegistry.RegisterProblem.None, rig.Registry.Register(Request(link: Code), DeskApi.QuickInvite, "a", link: Link()).Problem);
        Assert.Equal(DeskRegistry.RegisterProblem.Off, rig.Registry.Register(Request(link: Code), DeskApi.QuickOff, "a", link: Link()).Problem);

        // A code the host program does not know (or knows under another code) is unknown in every mode - also where a host needs nothing ("on").
        Assert.Equal(DeskRegistry.RegisterProblem.InviteUnknown, rig.Registry.Register(Request(link: Code), DeskApi.QuickOn, "a").Problem);
        Assert.Equal(DeskRegistry.RegisterProblem.InviteUnknown, rig.Registry.Register(Request(link: Code), DeskApi.QuickInvite, "a", link: Link("ABCDEFGHJK")).Problem);
        Assert.Equal(DeskRegistry.RegisterProblem.InviteUnknown, rig.Registry.Register(Request(link: Code), DeskApi.QuickInvite, "a", link: Link() with { Enabled = false }).Problem);
        Assert.Equal(DeskRegistry.RegisterProblem.Blocked, rig.Registry.Register(Request(link: Code), DeskApi.QuickInvite, "a", link: Link() with { Blocked = true }).Problem);

        // In the field of the invitation, typed in lower case with blanks: the same.
        var host = rig.Registry.Register(Request(invite: " k7q2 k7q2 k7 "), DeskApi.QuickInvite, "a", link: Link()).Host!;
        Assert.Equal((Code, "org-a", "design-a", (Guid?)null, (string?)null), (host.QuickLink, host.QueueId, host.DesignId, host.InviteOwnerId, host.Invite));
    }

    [Fact]
    public void A_permanent_link_takes_only_so_many_hosts_at_once()
    {
        using var rig = new Rig();
        var link = Link() with { MaxHosts = 2 };

        Assert.Equal(DeskRegistry.RegisterProblem.None, rig.Registry.Register(Request(link: Code), DeskApi.QuickOn, "a", link: link).Problem);
        Assert.Equal(DeskRegistry.RegisterProblem.None, rig.Registry.Register(Request(link: Code), DeskApi.QuickOn, "a", link: link).Problem);
        Assert.Equal(DeskRegistry.RegisterProblem.LinkFull, rig.Registry.Register(Request(link: Code), DeskApi.QuickOn, "a", link: link).Problem);

        // The ids that were never used run out after two minutes: room again.
        rig.Now = Rig.Start.AddMinutes(3);
        Assert.Equal(DeskRegistry.RegisterProblem.None, rig.Registry.Register(Request(link: Code), DeskApi.QuickOn, "a", link: link).Problem);
    }

    [Fact]
    public void An_invitation_keeps_its_queue_and_design_in_Matgates_file_and_gives_them_to_its_host()
    {
        using var rig = new Rig();
        var owner = Guid.NewGuid();
        var invite = rig.Registry.CreateInvite(owner, null, "org-a", "design-a");
        var plain = rig.Registry.CreateInvite(owner, null);

        var again = new DeskRegistry(new DeskJsonStore(rig.Folder), () => rig.Now);
        var host = again.Register(Request(invite.Code), DeskApi.QuickInvite, "a").Host!;
        Assert.Equal((owner, "org-a", "design-a", (string?)null), (host.InviteOwnerId, host.QueueId, host.DesignId, host.QuickLink));
        Assert.Null(again.FindInvite(plain.Code)!.QueueId);
        Assert.Null(again.FindInvite(plain.Code)!.DesignId);

        // An invitation without them is written as before (nothing new in the file).
        var file = JsonNode.Parse(File.ReadAllText(Path.Combine(rig.Folder, "desk-invites.json")))!.AsArray();
        var written = file.Single(item => item!["Code"]?.GetValue<string>() == plain.Code || item!["code"]?.GetValue<string>() == plain.Code)!.AsObject();
        Assert.DoesNotContain(written, pair => pair.Key.Equals("QueueId", StringComparison.OrdinalIgnoreCase) || pair.Key.Equals("DesignId", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Who_sees_a_waiting_host_the_supporter_of_its_invitation_its_queue_and_who_sees_all()
    {
        using var rig = new Rig();
        var anna = new DeskPerson(Guid.NewGuid(), "anna", "Anna", true, false) { Queues = new HashSet<string> { "org-a" } };
        var carl = new DeskPerson(Guid.NewGuid(), "carl", "Carl", true, false) { Queues = new HashSet<string> { "org-a" } };
        var bob = new DeskPerson(Guid.NewGuid(), "bob", "Bob", true, false) { Queues = new HashSet<string> { "org-b" } };
        var lead = new DeskPerson(Guid.NewGuid(), "lead", "Lead", true, SeesAllSessions: true);
        var (fromInvite, _, _) = await rig.ConnectHostAsync(rig.Registry.CreateInvite(anna.Id, null, "org-a").Code);
        var (legacy, _, _) = await rig.ConnectHostAsync(rig.Registry.CreateInvite(anna.Id, null).Code);
        var fromLink = rig.Registry.Register(Request(link: Code), DeskApi.QuickOn, "a", link: Link()).Host!;
        var (adHoc, _, _) = await rig.ConnectHostAsync();

        string[] Seen(DeskPerson person) => [.. rig.Registry.SessionsFor(person, []).Select(entry => entry.DeskId).Order()];
        static string[] Sorted(params string[] ids) => [.. ids.Order()];

        Assert.Equal(Sorted(fromInvite.DeskId, legacy.DeskId), Seen(anna));
        Assert.Equal([fromInvite.DeskId], Seen(carl));
        Assert.Empty(Seen(bob));
        Assert.Equal(Sorted(fromInvite.DeskId, legacy.DeskId, adHoc.DeskId), Seen(lead));

        // The rules themselves, also for a host that is not connected yet (it is not listed then).
        Assert.True(DeskRegistry.Sees(carl, fromLink) && DeskRegistry.MayReach(carl, fromLink));
        Assert.False(DeskRegistry.Sees(bob, fromLink) || DeskRegistry.MayReach(bob, fromLink));
        Assert.False(DeskRegistry.MayReach(carl, legacy));
        Assert.True(DeskRegistry.MayReach(bob, adHoc) && !DeskRegistry.Sees(bob, adHoc));
        Assert.True(DeskRegistry.MayReach(lead, fromLink));
    }

    [Fact]
    public async Task Taken_by_names_who_is_connected_or_has_been_asking_for_half_a_minute_at_most()
    {
        using var rig = new Rig();
        var anna = new DeskPerson(Guid.NewGuid(), "anna", "Anna", true, false) { Queues = new HashSet<string> { "org-a" } };
        var (host, _, _) = await rig.ConnectHostAsync(rig.Registry.CreateInvite(Guid.NewGuid(), null, "org-a").Code);

        DeskSessionEntry Entry() => rig.Registry.SessionsFor(anna, []).Single();

        Assert.Null(Entry().TakenBy);
        var session = rig.Registry.BeginSession(host.DeskId, host.Name, "Carl Kollege")!;
        Assert.Equal(("Carl Kollege", true), (Entry().TakenBy, Entry().Busy));

        // Asking without an answer for longer than that: busy, but nobody has taken it.
        rig.Now = Rig.Start + DeskRegistry.TakenByAsking + TimeSpan.FromSeconds(1);
        Assert.Equal(((string?)null, true), (Entry().TakenBy, Entry().Busy));

        // The person at the PC said yes: connected, taken.
        rig.Registry.SetSessionMode(host.DeskId, DeskModes.Control);
        Assert.Equal("Carl Kollege", Entry().TakenBy);

        rig.Registry.EndSession(host.DeskId, session);
        Assert.Null(Entry().TakenBy);

        // Somebody without an account is "Anonym", whatever they are called.
        rig.Registry.BeginSession(host.DeskId, host.Name, "Microsoft Support", anonymous: true);
        Assert.Equal(DeskApi.AnonymousViewer, Entry().TakenBy);
    }

    [Fact]
    public void The_file_name_of_a_permanent_link_carries_it_in_the_field_l_and_a_long_address_is_refused_sooner()
    {
        var server = new Uri("https://desk.rltx.de");
        var code = QuickDeskFiles.Code(server, Code, link: true);
        var encoded = code.Replace('-', '+').Replace('_', '/');
        var json = JsonNode.Parse(Convert.FromBase64String(encoded.PadRight(encoded.Length + ((4 - (encoded.Length % 4)) % 4), '=')))!.AsObject();
        Assert.Equal("{\"v\":1,\"u\":\"https://desk.rltx.de\",\"l\":\"K7Q2K7Q2K7\"}", json.ToJsonString());
        Assert.Equal($"QuickDesk_{code}.exe", QuickDeskFiles.FileName(server, Code, QuickDeskFiles.Windows, link: true));

        // The name stays under 200 characters: an address that still fits with an invitation may not with a link.
        var host = Enumerable.Range(60, 80).Select(length => new Uri("https://" + new string('a', length) + ".de"))
            .First(address => QuickDeskFiles.CanName(address, "K7Q2") && !QuickDeskFiles.CanName(address, Code, link: true));
        Assert.Equal(QuickDeskFiles.Problem.NameTooLong, QuickDeskFiles.AddressProblem(host, new string('A', DeskApi.QuickLinkLength), link: true));
        Assert.Equal(QuickDeskFiles.Problem.None, QuickDeskFiles.AddressProblem(host, "K7Q2"));
        Assert.All(QuickDeskFiles.Systems, system => Assert.True((QuickDeskFiles.FileName(server, Code, system, link: true)?.Length ?? 0) < QuickDeskFiles.MaxNameLength));
    }

    [Fact]
    public void A_link_code_and_a_design_id_are_told_by_their_form_and_a_design_is_held_to_its_limits()
    {
        Assert.True(DeskApi.IsQuickLinkCode("K7Q2K7Q2K7"));
        Assert.False(DeskApi.IsQuickLinkCode("K7Q2"));
        Assert.False(DeskApi.IsQuickLinkCode("K7Q2K7Q2K0"));
        Assert.Equal(DeskApi.QuickLinkLength, DeskQuickLinks.NewCode().Length);
        Assert.True(DeskApi.IsQuickLinkCode(DeskQuickLinks.NewCode()));
        Assert.True(DeskApi.IsDesignId("design_1-a"));
        Assert.False(DeskApi.IsDesignId("../x"));
        Assert.False(DeskApi.IsDesignId(new string('a', 65)));

        var brand = new DeskBrand("d1", 1, new string('N', 80))
        {
            Welcome = "⁦Hallo⁩ " + new string('w', 300),
            Note = new string('n', 600),
            QuestionNote = new string('q', 300),
            Organisation = "  ",
            Contact = new DeskBrandContact("call me", "a@b", "javascript:alert(1)"),
            Accent = new DeskBrandAccent("#12345", "#ABCDEF"),
            Logo = "https://evil.example/logo.png",
        }.Clean()!;
        Assert.Equal((60, 200, 500, 200), (brand.Name.Length, brand.Welcome!.Length, brand.Note!.Length, brand.QuestionNote!.Length));
        Assert.StartsWith("Hallo ", brand.Welcome);
        Assert.Null(brand.Organisation);
        Assert.Null(brand.Contact);
        Assert.Equal((null, "#ABCDEF"), (brand.Accent!.Light, brand.Accent.Dark));
        Assert.Null(brand.Logo);
        Assert.Null(new DeskBrand("d1", 0, "Name").Clean());
        Assert.Null(new DeskBrand("d1", 1, "​").Clean());
    }
}
