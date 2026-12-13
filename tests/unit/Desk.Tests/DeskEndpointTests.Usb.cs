using System.Net;
using System.Net.Http.Json;
using System.Text.Json.Nodes;
using Mat.Desk.Server;
using Mat.Remote.Contracts.Desk;
using Matgate.Services;
using Xunit;

namespace Matgate.Desk.Tests;

// Step 14 (docs/thixdesk-plan.md) on Matgate's wiring: the setting "USB-Weiterleitung" in desk-settings.json, and the saved computers in desk-computers/<user>.json.
public sealed partial class DeskEndpointTests
{
    [Fact]
    public async Task USB_forwarding_is_on_until_switched_off_and_kept_in_the_file_only_when_off()
    {
        var path = Path.Combine(_folder, "desk-settings.json");
        Assert.True(_settings.Current.Usb);
        Assert.Contains(DeskApi.FeatureUsb, (await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json))!.Features);
        // The file of before stays as it was.
        _settings.Save(DeskApi.QuickInvite, "Support Schmoldt IT");
        Assert.Equal(["quickDesk", "displayName"], JsonNode.Parse(File.ReadAllText(path))!.AsObject().Select(pair => pair.Key).ToArray());

        _settings.Save(new DeskSettings { Usb = false });
        Assert.False(JsonNode.Parse(File.ReadAllText(path))!["usb"]!.GetValue<bool>());
        Assert.False(new DeskSettingsStore(new DeskJsonStore(_folder)).Current.Usb);
        Assert.DoesNotContain(DeskApi.FeatureUsb, (await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json))!.Features);
        _settings.Save(DeskApi.QuickOn, "Support");
        Assert.False(_settings.Current.Usb);

        _settings.Save(new DeskSettings());
        Assert.Null(JsonNode.Parse(File.ReadAllText(path))!["usb"]);
        // An old file reads as on.
        File.WriteAllText(path, "{ \"quickDesk\": \"invite\", \"displayName\": \"X\" }");
        Assert.True(new DeskSettingsStore(new DeskJsonStore(_folder)).Current.Usb);
    }

    [Fact]
    public async Task Matgate_keeps_the_saved_computers_of_each_account_in_a_file_of_its_own()
    {
        Assert.Contains(DeskApi.FeatureComputers, (await _http.GetFromJsonAsync<DeskInfo>(DeskApi.InfoPath, DeskApi.Json))!.Features);
        var anna = Token(_anna);
        var profile = Guid.NewGuid();
        var computer = Guid.NewGuid();
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(Request(HttpMethod.Put, DeskComputerPaths.Profiles + "/" + profile, anna, new DeskProfile(profile, "Wartung", new DeskConnectionSettings { Quality = "low" }, IsDefault: true)))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.SendAsync(Request(HttpMethod.Put, DeskComputerPaths.Computers + "/" + computer, anna, new DeskSavedComputer(computer, "123 456 789", "Buchhaltung", ProfileId: profile)))).StatusCode);

        var file = Path.Combine(_folder, "desk-computers", _anna.Id.ToString("D") + ".json");
        Assert.True(File.Exists(file));
        // A restart reads it back; Bernd has none.
        var store = new DeskJsonStore(_folder);
        var list = store.LoadComputers(_anna.Id.ToString("D"))!;
        Assert.Equal(("123456789", "Buchhaltung", profile), (list.Computers[0].DeskId, list.Computers[0].Name, list.Computers[0].ProfileId));
        Assert.Equal("low", list.Profiles[0].Settings.Quality);
        Assert.Null(store.LoadComputers(_bernd.Id.ToString("D")));
        Assert.Null(store.LoadComputers("../app-devices"));
        var bernd = await _http.SendAsync(Request(HttpMethod.Get, DeskComputerPaths.Computers, Token(_bernd)));
        Assert.Empty((await bernd.Content.ReadFromJsonAsync<DeskComputerList>(DeskApi.Json))!.Computers);
    }
}
