using System.Net;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Mat.Remote.Contracts.Desk;
using Matgate.Agent;
using Matgate.Agent.Desk;
using Xunit;
using static Matgate.DeskHost.Tests.UsbIpBytes;

namespace Matgate.DeskHost.Tests;

// The host's side of USB redirection behind the gate (step 14 B): offer, question, the loopback bridge with a fake virtual host controller (it connects to the port as the driver would),
// the test playing the viewer's usbipd, flow control, the filter, and every end.
public sealed class DeskGateUsbTests : IDisposable
{
    private const string Session = "viewer-session-1";
    private const string Device = "dev-0001-abcd";
    private const string Bus = "1-2";

    private readonly FrameLog _toViewer = new();
    private readonly List<DeskNotice> _notices = [];
    private readonly List<DeskUsbRequest> _questions = [];
    private TaskCompletionSource<bool> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<bool> _usbAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _asked;
    private long _viewerSeq;
    private long _hostSeq;

    public DeskGateUsbTests() => Build();

    private FakeController Controller { get; } = new();

    private DeskHandshake Handshake { get; set; } = null!;

    private DeskPolicy Policy { get; set; } = null!;

    private DeskUsb Usb { get; set; } = null!;

    private DeskGate Gate { get; set; } = null!;

    private FakeScreenPlugin Screen { get; set; } = null!;

    private DeskPermanentHost? Permanent { get; set; }

    private readonly TaskCompletionSource<bool> _permanentAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void Build(bool anonymous = false, bool confirm = true, TimeSpan? answerTime = null, int window = DeskUsbLimits.Window, int chunk = 64 * 1024,
        Func<DeskUsbRequest, CancellationToken, Task<bool>>? question = null, bool permanent = false)
    {
        Handshake = new DeskHandshake(_ =>
        {
            Interlocked.Increment(ref _asked);
            return _answer.Task;
        }, newPassword: () => "Abc234") { AllowAnonymous = anonymous };
        Policy = new DeskPolicy();
        Usb = new DeskUsb(Controller, confirm ? question ?? Ask : null, Notice)
        {
            AnswerTime = answerTime ?? DeskUsbLimits.AnswerTime,
            Window = window,
            ChunkBytes = chunk,
            // Only the fake controller's own connections count as the controller's (the Windows check would see this test process, not the kernel).
            PeerCheck = Controller,
        };
        Screen = new FakeScreenPlugin();
        Permanent = permanent
            ? new DeskPermanentHost(_ => _permanentAnswer.Task, (_, _) => new TaskCompletionSource<DeskPermanentResult>().Task, Handshake.IsAccepted)
            : null;
        Gate = new DeskGate(Screen, Handshake, Policy, notice: Notice, permanent: Permanent, usb: Usb);
    }

    // The controller was told to let go of the device (that runs in the background of the end).
    private Task UnpluggedAsync(int count = 1) => _toViewer.WaitFor(() => Controller.UnpluggedPorts().Length == count, "the device unplugged");

    private string[] ScreenEvents()
    {
        while (true)
        {
            try
            {
                return [.. Screen.Events];
            }
            catch (InvalidOperationException)
            {
                // Written by another thread at this moment.
            }
            catch (ArgumentException)
            {
            }
        }
    }

    private Task<bool> Ask(DeskUsbRequest request, CancellationToken cancelled)
    {
        lock (_questions)
        {
            _questions.Add(request);
        }

        return _usbAnswer.Task;
    }

    private void Notice(DeskNotice notice)
    {
        lock (_notices)
        {
            _notices.Add(notice);
        }
    }

    private List<DeskNoticeKind> Notices()
    {
        lock (_notices)
        {
            return [.. _notices.Select(notice => notice.Kind)];
        }
    }

    public void Dispose()
    {
        Gate.Detached(_toViewer.SendAsync);
        Controller.Dispose();
    }

    private static AgentFrame Frame(string op, JsonObject? data = null, byte[]? payload = null)
    {
        data ??= [];
        data["session"] = Session;
        return new AgentFrame { Kind = "evt", Op = op, Data = data, Payload = payload ?? [] };
    }

    private Task Send(AgentFrame frame) => Gate.EventAsync(frame, _toViewer.SendAsync);

    private async Task AcceptAndOpenAsync(string? mode = null, bool anonymous = false)
    {
        var hello = new JsonObject { ["viewer"] = "Anna Meier", ["server"] = "Support" };
        if (mode is not null)
        {
            hello["mode"] = mode;
        }

        if (anonymous)
        {
            hello["anonymous"] = true;
        }

        await Send(Frame(DeskOps.Hello, hello));
        await _toViewer.NextAsync(DeskOps.Auth);
        await Send(Frame(DeskOps.Password, new JsonObject { ["password"] = "Abc234" }));
        await _toViewer.WaitFor(() => Volatile.Read(ref _asked) == 1);
        _answer.SetResult(true);
        await _toViewer.NextAsync(DeskOps.Accepted);
        await Gate.AnswerAsync(new AgentFrame { Id = 1, Kind = "req", Op = "screen.open", Data = new JsonObject { ["session"] = Session } }, _toViewer.SendAsync, CancellationToken.None);
    }

    private Task OfferAsync(string id = Device, string busId = Bus, int cls = 0) => Send(Frame(DeskUsbOps.Offer, new JsonObject
    {
        ["id"] = id,
        ["busId"] = busId,
        ["vid"] = 0x0781,
        ["pid"] = 0x5567,
        ["class"] = cls,
        ["name"] = "SanDisk Stick",
    }));

    private async Task<AgentFrame> StateAsync(string? id = Device)
    {
        var state = await _toViewer.NextAsync(DeskUsbOps.State);
        Assert.Equal((Session, id), (state.Text("session"), state.Text("id")));
        return state;
    }

    // The viewer's usbipd sends bytes (as screen.usb.data in order).
    private Task FromViewerAsync(byte[] bytes, string id = Device) =>
        Send(Frame(DeskUsbOps.Data, new JsonObject { ["id"] = id, ["seq"] = _viewerSeq++ }, bytes));

    // What the host sent to the viewer, `count` bytes of it, acknowledged as the viewer would.
    private async Task<byte[]> ToViewerAsync(int count, bool ack = true)
    {
        var bytes = new List<byte>();
        while (bytes.Count < count)
        {
            var data = await _toViewer.NextAsync(DeskUsbOps.Data);
            Assert.Equal((Device, _hostSeq++), (data.Text("id"), data.Long("seq")));
            Assert.InRange(data.Payload.Length, 1, DeskUsbLimits.MaxChunk);
            bytes.AddRange(data.Payload.ToArray());
            if (ack)
            {
                await Send(Frame(DeskUsbOps.Ack, new JsonObject { ["id"] = Device, ["bytes"] = (long)data.Payload.Length }));
            }
        }

        Assert.Equal(count, bytes.Count);
        return [.. bytes];
    }

    // Offer, yes, the controller imports the device through the bridge: attached.
    private async Task AttachAsync()
    {
        await AcceptAndOpenAsync();
        await _toViewer.NextAsync(DeskSessionOps.Features);
        await OfferAsync();
        Assert.Equal(DeskUsbStates.Asked, (await StateAsync()).Text("state"));
        _usbAnswer.SetResult(true);
        Assert.Equal(ImportRequest(Bus), await ToViewerAsync(40));
        await FromViewerAsync(ImportReply(Bus));
        Assert.Equal(320, (await _toViewer.NextAsync(DeskUsbOps.Ack)).Long("bytes"));
        var attached = await StateAsync();
        Assert.Equal((DeskUsbStates.Attached, "SanDisk Stick"), (attached.Text("state"), attached.Text("name")));
        Assert.Equal(ImportReply(Bus), Controller.ImportReply);
    }

    // ---- the hello and the features

    [Fact]
    public void The_host_says_usb_in_its_hello_only_with_a_question_and_a_controller()
    {
        Assert.Contains(DeskApi.HostFeatureUsb, Features(Gate));

        Build(confirm: false);
        Assert.DoesNotContain(DeskApi.HostFeatureUsb, Features(Gate));

        Controller.Available = false;
        Controller.CanInstall = false;
        Build();
        Assert.DoesNotContain(DeskApi.HostFeatureUsb, Features(Gate));

        static List<string> Features(DeskGate gate)
        {
            var hello = new JsonObject();
            gate.Describe(new JsonArray(), hello);
            return [.. ((JsonArray)hello["deskFeatures"]!).Select(node => node!.GetValue<string>())];
        }
    }

    [Fact]
    public async Task The_viewer_learns_usb_with_the_features_and_what_changes_it()
    {
        Controller.Available = false;
        await AcceptAndOpenAsync();

        var features = await _toViewer.NextAsync(DeskSessionOps.Features);
        Assert.Equal((true, DeskUsbReasons.Installable), (features.Bool("usb"), features.Text("usbReason")));

        Policy.Set(usb: false);
        var off = await _toViewer.NextAsync(DeskSessionOps.Features);
        Assert.Equal((false, DeskUsbReasons.Off), (off.Bool("usb"), off.Text("usbReason")));
    }

    [Fact]
    public async Task Taking_control_back_tells_the_viewer_usb_is_off_in_view()
    {
        await AcceptAndOpenAsync();
        Assert.True((await _toViewer.NextAsync(DeskSessionOps.Features)).Bool("usb"));

        await Handshake.RevokeControlAsync();

        var features = await _toViewer.NextAsync(DeskSessionOps.Features);
        Assert.Equal((false, DeskUsbReasons.ViewOnly), (features.Bool("usb"), features.Text("usbReason")));
    }

    // ---- a device all the way

    [Fact]
    public async Task Offer_question_yes_attach_data_both_ways_with_acks_and_detach_by_the_viewer()
    {
        await AttachAsync();
        var question = Assert.Single(_questions);
        Assert.Equal((Session, Device, "Anna Meier", "SanDisk Stick", 0x0781, 0x5567, "other", false, false),
            (question.Session, question.Id, question.Viewer, question.Name, question.Vid, question.Pid, question.Kind, question.MaybeInput, question.InstallsDriver));
        var device = Assert.Single(Usb.Devices);
        Assert.Equal(("SanDisk Stick", "Anna Meier", DeskUsbStates.Attached), (device.Name, device.Viewer, device.State));

        // The controller reads the configuration; the viewer's answer is checked and reaches it unchanged.
        var configuration = Configuration(1, MassStorage);
        var get = Submit(1, true, 0, configuration.Length, GetConfiguration(configuration.Length));
        await Controller.SendAsync(get);
        Assert.Equal(get, await ToViewerAsync(get.Length));
        var answer = Return(1, configuration);
        await FromViewerAsync(answer);
        Assert.Equal(answer, await Controller.ReadAsync(answer.Length));
        Assert.Equal(answer.Length, (await _toViewer.NextAsync(DeskUsbOps.Ack)).Long("bytes"));

        // Bulk OUT of 200 KB (more than one frame) and the device's answer.
        var data = Enumerable.Range(0, 200_000).Select(index => (byte)(index * 7)).ToArray();
        var write = Submit(2, false, 2, data.Length, data: data);
        await Controller.SendAsync(write);
        Assert.Equal(write, await ToViewerAsync(write.Length));
        await FromViewerAsync(Return(2, actual: data.Length));
        Assert.Equal(Return(2, actual: data.Length), await Controller.ReadAsync(48));

        await Send(Frame(DeskUsbOps.Detach, new JsonObject { ["id"] = Device, ["reason"] = "viewer" }));

        var detached = await StateAsync();
        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Viewer), (detached.Text("state"), detached.Text("reason")));
        await UnpluggedAsync();
        Assert.Equal([Controller.Port], Controller.UnpluggedPorts());
        Assert.Empty(Usb.Devices);
        Assert.Equal([DeskNoticeKind.UsbAsked, DeskNoticeKind.UsbAttached, DeskNoticeKind.UsbDetached], Notices());
        await Controller.WaitClosedAsync();
    }

    [Fact]
    public async Task The_host_sends_no_more_than_the_window_before_the_viewer_acknowledges()
    {
        Build(window: 4096, chunk: 1024);
        await AttachAsync();

        var write = Submit(2, false, 2, 20_000, data: new byte[20_000]);
        await Controller.SendAsync(write);
        await _toViewer.WaitFor(() => _toViewer.PayloadBytes(DeskUsbOps.Data) > 4096 - 1024, "the window nearly full");
        await Task.Delay(300);
        Assert.InRange(_toViewer.PayloadBytes(DeskUsbOps.Data), 4096 - 1023, 4096);

        Assert.Equal(write, await ToViewerAsync(write.Length));
    }

    [Fact]
    public async Task Data_of_the_viewer_beyond_the_window_or_out_of_order_detaches_the_device()
    {
        await AttachAsync();

        _viewerSeq += 5;
        await FromViewerAsync([1, 2, 3]);

        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Error), (StateOf(await StateAsync())));
    }

    [Fact]
    public async Task A_keyboard_is_blocked_by_what_the_device_says_whatever_the_offer_said()
    {
        await AttachAsync();
        var configuration = Configuration(1, Keyboard);
        var get = Submit(1, true, 0, configuration.Length, GetConfiguration(configuration.Length));
        await Controller.SendAsync(get);
        await ToViewerAsync(get.Length);

        await FromViewerAsync(Return(1, configuration));

        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.Class), StateOf(await StateAsync()));
        await UnpluggedAsync();
        Assert.Equal([Controller.Port], Controller.UnpluggedPorts());
        await Controller.WaitClosedAsync();
        Assert.Equal(0, Controller.Received);
    }

    [Fact]
    public async Task A_hub_is_blocked_at_the_import_and_never_attached()
    {
        await AcceptAndOpenAsync();
        await OfferAsync();
        await StateAsync();
        _usbAnswer.SetResult(true);
        await ToViewerAsync(40);

        await FromViewerAsync(ImportReply(Bus, deviceClass: 0x09));

        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.Class), StateOf(await StateAsync()));
        await _toViewer.WaitFor(() => Controller.Stopped.Count == 1, "the controller's attempts stopped");
        Assert.Empty(Controller.Unplugged);
        Assert.Equal([DeskNoticeKind.UsbAsked, DeskNoticeKind.UsbRefused], Notices());
    }

    // ---- who may connect to the bridge

    [Fact]
    public async Task Connections_that_are_not_the_controllers_are_closed_and_the_controller_still_attaches()
    {
        Controller.Intruders = 2;

        await AttachAsync();

        Assert.Equal(2, Controller.IntrudersClosed);
        Assert.Equal(DeskUsbStates.Attached, Assert.Single(Usb.Devices).State);
    }

    [Fact]
    public async Task Too_many_connections_that_are_not_the_controllers_end_the_device()
    {
        Controller.Intruders = DeskUsb.MaxPeerRejections;
        await AcceptAndOpenAsync();
        await _toViewer.NextAsync(DeskSessionOps.Features);
        await OfferAsync();
        Assert.Equal(DeskUsbStates.Asked, (await StateAsync()).Text("state"));

        _usbAnswer.SetResult(true);

        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Error), StateOf(await StateAsync()));
        Assert.Equal(DeskUsb.MaxPeerRejections, Controller.IntrudersClosed);
        Assert.Null(Controller.ImportReply);
        Assert.Empty(Usb.Devices);
        await _toViewer.WaitFor(() => Controller.Stopped.Count == 1, "the controller's attempts stopped");
    }

    // ---- no, and what is refused before asking

    [Fact]
    public async Task No_is_denied_and_nothing_is_attached()
    {
        await AcceptAndOpenAsync();
        await OfferAsync();
        await StateAsync();

        _usbAnswer.SetResult(false);

        Assert.Equal((DeskUsbStates.Denied, null), StateOf(await StateAsync()));
        Assert.Equal(0, Controller.Attaches);
        Assert.Empty(Usb.Devices);
    }

    [Fact]
    public async Task A_question_that_breaks_is_a_no_and_one_nobody_answers_times_out()
    {
        Build(question: (_, _) => throw new InvalidOperationException("The dialog broke."));
        await AcceptAndOpenAsync();
        await OfferAsync();
        await StateAsync();
        Assert.Equal(DeskUsbStates.Denied, (await StateAsync()).Text("state"));

        Dispose();
        _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _asked = 0;
        Build(answerTime: TimeSpan.FromMilliseconds(200));
        await AcceptAndOpenAsync();
        await OfferAsync();
        await StateAsync();
        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Timeout), StateOf(await StateAsync()));
        Assert.Equal(0, Controller.Attaches);
    }

    [Fact]
    public async Task A_watching_session_is_refused_without_asking()
    {
        await AcceptAndOpenAsync(mode: DeskModes.View);

        await OfferAsync();

        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.ViewOnly), StateOf(await StateAsync()));
        Assert.Empty(_questions);
    }

    [Fact]
    public async Task An_anonymous_viewer_is_refused_without_asking()
    {
        Build(anonymous: true);
        await AcceptAndOpenAsync(anonymous: true);

        await OfferAsync();

        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.Anonymous), StateOf(await StateAsync()));
        Assert.Empty(_questions);
    }

    [Fact]
    public async Task An_offer_before_the_session_was_let_in_is_answered_off()
    {
        await Send(Frame(DeskOps.Hello, new JsonObject { ["viewer"] = "Anna Meier", ["server"] = "Support" }));

        await OfferAsync();

        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.Off), StateOf(await StateAsync()));
        Assert.Empty(_questions);
    }

    [Fact]
    public async Task Bad_ids_a_busy_id_the_limit_and_a_missing_driver_are_refused()
    {
        // Every question is answered yes at once; the controller takes its time to attach, so the devices stay.
        Build(question: (_, _) => Task.FromResult(true));
        Controller.HoldAttach = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await AcceptAndOpenAsync();
        await OfferAsync(id: "short");
        Assert.Equal(DeskUsbReasons.BadOffer, (await StateAsync("short")).Text("reason"));
        await OfferAsync(id: "dev-0002-abcd", busId: "1-2 & calc");
        Assert.Equal(DeskUsbReasons.BadOffer, (await StateAsync("dev-0002-abcd")).Text("reason"));

        for (var index = 0; index < DeskUsbLimits.MaxDevices; index++)
        {
            await OfferAsync(id: $"dev-100{index}-abcd");
            Assert.Equal(DeskUsbStates.Asked, (await StateAsync($"dev-100{index}-abcd")).Text("state"));
            await _toViewer.WaitFor(() => !Usb.Asking, "the question answered");
        }

        await OfferAsync(id: "dev-1000-abcd");
        Assert.Equal(DeskUsbReasons.Busy, (await StateAsync("dev-1000-abcd")).Text("reason"));
        await OfferAsync(id: "dev-9999-abcd");
        Assert.Equal(DeskUsbReasons.Limit, (await StateAsync("dev-9999-abcd")).Text("reason"));

        Controller.Available = false;
        Controller.CanInstall = false;
        await Send(Frame(DeskUsbOps.Detach, new JsonObject { ["id"] = "dev-1000-abcd" }));
        await StateAsync("dev-1000-abcd");
        await OfferAsync(id: "dev-8888-abcd");
        Assert.Equal(DeskUsbReasons.NoDriver, (await StateAsync("dev-8888-abcd")).Text("reason"));
    }

    [Fact]
    public async Task A_missing_driver_is_installed_after_the_yes()
    {
        Controller.Available = false;
        await AcceptAndOpenAsync();
        await OfferAsync();
        await StateAsync();
        await _toViewer.WaitFor(() => { lock (_questions) { return _questions.Count == 1; } }, "the question");
        Assert.True(Assert.Single(_questions).InstallsDriver);

        _usbAnswer.SetResult(true);

        Assert.Equal(DeskUsbStates.Installing, (await StateAsync()).Text("state"));
        Assert.Equal(ImportRequest(Bus), await ToViewerAsync(40));
        Assert.Equal(1, Controller.Installs);
    }

    // ---- every end detaches

    [Fact]
    public async Task The_end_of_the_session_detaches_the_device()
    {
        await AttachAsync();

        await Send(Frame(DeskOps.Bye));

        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Ended), StateOf(await StateAsync()));
        await UnpluggedAsync();
        Assert.Equal([Controller.Port], Controller.UnpluggedPorts());
        Assert.Empty(Usb.Devices);
    }

    [Fact]
    public async Task Switching_usb_off_detaches_the_device()
    {
        await AttachAsync();

        Policy.Set(usb: false);

        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Off), StateOf(await StateAsync()));
        await UnpluggedAsync();
        Assert.Equal([Controller.Port], Controller.UnpluggedPorts());
    }

    [Fact]
    public async Task Taking_control_back_detaches_the_device()
    {
        await AttachAsync();

        await Handshake.RevokeControlAsync();

        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.ViewOnly), StateOf(await StateAsync()));
        await UnpluggedAsync();
        Assert.Equal([Controller.Port], Controller.UnpluggedPorts());
    }

    [Fact]
    public async Task The_persons_trennen_detaches_the_device()
    {
        await AttachAsync();

        Assert.True(await Usb.DetachAsync(Device));

        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Customer), StateOf(await StateAsync()));
        await UnpluggedAsync();
        Assert.Equal([Controller.Port], Controller.UnpluggedPorts());
    }

    [Fact]
    public async Task The_connection_going_detaches_the_device()
    {
        await AttachAsync();

        Gate.Detached(_toViewer.SendAsync);

        await _toViewer.WaitFor(() => Controller.Unplugged.Count == 1, "the device unplugged");
        await _toViewer.WaitFor(() => Usb.Devices.Count == 0, "no device left");
    }

    // ---- the question holds the viewer's input; limits of the questions

    [Fact]
    public async Task While_the_person_is_asked_the_viewers_input_is_held_and_what_it_held_down_is_let_go()
    {
        await AcceptAndOpenAsync();
        await _toViewer.NextAsync(DeskSessionOps.Features);
        await Send(Frame("screen.input", new JsonObject { ["t"] = "k", ["x"] = 1 }));
        Assert.Contains("screen.input:1", ScreenEvents());

        await OfferAsync();
        await StateAsync();

        // The key the viewer held is let go, and its input stops: it cannot click "Zulassen" itself.
        Assert.True(Usb.Asking);
        await _toViewer.WaitFor(() => ScreenEvents().Contains("screen.input:"), "the held keys let go");
        await Send(Frame("screen.input", new JsonObject { ["t"] = "m", ["x"] = 2 }));
        Assert.DoesNotContain("screen.input:2", ScreenEvents());

        // The yes counts (the pause is no "view only") and the input comes back.
        _usbAnswer.SetResult(true);
        Assert.Equal(ImportRequest(Bus), await ToViewerAsync(40));
        await _toViewer.WaitFor(() => !Usb.Asking, "the question over");
        await Send(Frame("screen.input", new JsonObject { ["t"] = "m", ["x"] = 3 }));
        Assert.Contains("screen.input:3", ScreenEvents());
    }

    [Fact]
    public async Task One_question_at_a_time_and_no_more_offers_after_two_refusals()
    {
        var answers = 0;
        Build(answerTime: TimeSpan.FromMilliseconds(300), question: (_, cancelled) =>
            Interlocked.Increment(ref answers) == 1 ? Task.FromResult(false) : Task.Delay(Timeout.Infinite, cancelled).ContinueWith(_ => false));
        await AcceptAndOpenAsync();

        await OfferAsync(id: "dev-0001-abcd");
        Assert.Equal(DeskUsbStates.Asked, (await StateAsync("dev-0001-abcd")).Text("state"));
        Assert.Equal(DeskUsbStates.Denied, (await StateAsync("dev-0001-abcd")).Text("state"));

        await OfferAsync(id: "dev-0002-abcd");
        Assert.Equal(DeskUsbStates.Asked, (await StateAsync("dev-0002-abcd")).Text("state"));
        // A second offer while the question is open: busy.
        await OfferAsync(id: "dev-0003-abcd");
        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.Busy), StateOf(await StateAsync("dev-0003-abcd")));
        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Timeout), StateOf(await StateAsync("dev-0002-abcd")));

        // A no and a question nobody answered: the session offers nothing more.
        await OfferAsync(id: "dev-0004-abcd");
        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.Limit), StateOf(await StateAsync("dev-0004-abcd")));
        Assert.Equal(2, Volatile.Read(ref answers));
    }

    [Fact]
    public async Task An_attached_device_goes_on_while_another_is_asked_about()
    {
        await AttachAsync();
        _usbAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await OfferAsync(id: "dev-0002-abcd");
        Assert.Equal(DeskUsbStates.Asked, (await StateAsync("dev-0002-abcd")).Text("state"));
        Assert.True(Usb.Asking);

        await ReadConfigurationAsync();
    }

    [Fact]
    public async Task An_attached_device_goes_on_while_the_person_is_asked_about_permanent_access_but_no_new_one_is_taken()
    {
        Build(permanent: true);
        await AttachAsync();

        await Send(Frame(DeskOps.OfferPermanent, new JsonObject { ["offer"] = "o1", ["supporter"] = "Anna Meier", ["server"] = "Matgate" }));
        await _toViewer.WaitFor(() => Permanent!.InputPaused, "the question about permanent access");

        await ReadConfigurationAsync();
        await OfferAsync(id: "dev-0002-abcd");
        Assert.Equal((DeskUsbStates.Blocked, DeskUsbReasons.ViewOnly), StateOf(await StateAsync("dev-0002-abcd")));
        Assert.Single(Usb.Devices);
    }

    // The controller reads the configuration of the attached device through the bridge, the viewer answers.
    private async Task ReadConfigurationAsync()
    {
        var configuration = Configuration(1, MassStorage);
        var get = Submit(1, true, 0, configuration.Length, GetConfiguration(configuration.Length));
        await Controller.SendAsync(get);
        Assert.Equal(get, await ToViewerAsync(get.Length));
        var answer = Return(1, configuration);
        await FromViewerAsync(answer);
        Assert.Equal(answer, await Controller.ReadAsync(answer.Length));
        Assert.Equal(answer.Length, (await _toViewer.NextAsync(DeskUsbOps.Ack)).Long("bytes"));
    }

    // ---- ends do not wait for the driver

    [Fact]
    public async Task A_driver_that_hangs_on_detach_does_not_hold_the_event_loop()
    {
        await AttachAsync();
        Controller.HoldDetach = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var detach = Send(Frame(DeskUsbOps.Detach, new JsonObject { ["id"] = Device }));
        Assert.Same(detach, await Task.WhenAny(detach, Task.Delay(FrameLog.Wait)));
        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Viewer), StateOf(await StateAsync()));
        Assert.Empty(Usb.Devices);
        // The next event is taken at once, while usbip.exe still hangs.
        _usbAnswer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await OfferAsync(id: "dev-0002-abcd");
        Assert.Equal(DeskUsbStates.Asked, (await StateAsync("dev-0002-abcd")).Text("state"));
        var detached = Usb.WhenDetachedAsync();
        Assert.False(detached.IsCompleted);

        Controller.HoldDetach.SetResult();
        await detached.WaitAsync(FrameLog.Wait);
        Assert.Equal([Controller.Port], Controller.UnpluggedPorts());
        await Controller.WaitClosedAsync();
    }

    [Fact]
    public async Task The_end_of_the_session_closes_the_screen_before_the_devices_end()
    {
        await AttachAsync();
        Controller.HoldDetach = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        await Send(Frame(DeskOps.Bye));

        var state = await StateAsync();
        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Ended), StateOf(state));
        Assert.Contains($"screen.close:{Session}", ScreenEvents());
        Controller.HoldDetach.SetResult();
        await UnpluggedAsync();
    }

    [Fact]
    public async Task A_failure_of_the_driver_of_any_kind_ends_the_device_as_an_error()
    {
        Controller.AttachThrows = new NotSupportedException("Something nobody expected.");
        await AcceptAndOpenAsync();
        await OfferAsync();
        await StateAsync();

        _usbAnswer.SetResult(true);

        Assert.Equal((DeskUsbStates.Detached, DeskUsbReasons.Error), StateOf(await StateAsync()));
        Assert.Empty(Usb.Devices);
        Assert.False(Usb.Asking);
    }

    private static (string? State, string? Reason) StateOf(AgentFrame state) => (state.Text("state"), state.Text("reason"));

    // The virtual host controller as usbip-win2 is: it connects to the bridge's port itself, asks for the bus id, and is plugged in once the import was answered.
    private sealed class FakeController : IUsbAttacher, ILoopbackPeerCheck, IDisposable
    {
        private readonly HashSet<int> _ownPorts = [];
        private TcpClient? _client;
        private int _intrudersClosed;

        // Other programs of this PC that connect to the bridge before the controller does (each waits until the bridge closes its connection).
        public int Intruders { get; set; }

        public int IntrudersClosed => Volatile.Read(ref _intrudersClosed);

        // The bridge's check: only connections from the controller's own (bound before connecting) ports.
        public bool IsController(IPEndPoint remote, IPEndPoint local)
        {
            lock (_ownPorts)
            {
                return remote.Address.Equals(IPAddress.Loopback) && _ownPorts.Contains(remote.Port);
            }
        }
        private NetworkStream? _stream;
        private int _attaches;
        private int _installs;

        public bool Platform => true;

        public bool Available { get; set; } = true;

        public bool CanInstall { get; set; } = true;

        public int Port => 7;

        public int Attaches => Volatile.Read(ref _attaches);

        public int Installs => Volatile.Read(ref _installs);

        public byte[]? ImportReply { get; private set; }

        public List<int> Unplugged { get; } = [];

        public List<int> Stopped { get; } = [];

        // Bytes that reached the controller after the import.
        public int Received { get; private set; }

        // Set: attaching waits for it (the driver takes its time); detaching waits for it (usbip.exe hangs); attaching throws it.
        public TaskCompletionSource? HoldAttach { get; set; }

        public TaskCompletionSource? HoldDetach { get; set; }

        public Exception? AttachThrows { get; set; }

        public int[] UnpluggedPorts()
        {
            lock (Unplugged)
            {
                return [.. Unplugged];
            }
        }

        public Task<bool> InstallAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _installs);
            Available = true;
            return Task.FromResult(true);
        }

        public async Task<int> AttachAsync(int tcpPort, string busId, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _attaches);
            if (AttachThrows is { } exception)
            {
                throw exception;
            }

            if (HoldAttach is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
            }

            for (var intruder = 0; intruder < Intruders; intruder++)
            {
                using var other = new TcpClient();
                await other.ConnectAsync("127.0.0.1", tcpPort, cancellationToken);
                try
                {
                    var one = new byte[1];
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                    timeout.CancelAfter(FrameLog.Wait);
                    Assert.Equal(0, await other.GetStream().ReadAsync(one, timeout.Token));
                }
                catch (IOException)
                {
                    // Reset instead of closed: closed as well.
                }

                Interlocked.Increment(ref _intrudersClosed);
            }

            _client = new TcpClient(new IPEndPoint(IPAddress.Loopback, 0)) { NoDelay = true };
            lock (_ownPorts)
            {
                _ownPorts.Add(((IPEndPoint)_client.Client.LocalEndPoint!).Port);
            }

            await _client.ConnectAsync("127.0.0.1", tcpPort, cancellationToken);
            _stream = _client.GetStream();
            await _stream.WriteAsync(UsbIpBytes.ImportRequest(busId), cancellationToken);
            var reply = new byte[320];
            try
            {
                await _stream.ReadExactlyAsync(reply, cancellationToken);
            }
            catch (EndOfStreamException)
            {
                throw new UsbAttachException("The connection closed during the import.");
            }

            ImportReply = reply;
            return Port;
        }

        public async Task DetachAsync(int? port, int tcpPort, string busId)
        {
            if (HoldDetach is { } hold)
            {
                await hold.Task;
            }

            lock (Unplugged)
            {
                if (port is { } plugged)
                {
                    Unplugged.Add(plugged);
                }

                Stopped.Add(tcpPort);
            }
        }

        public Task SendAsync(byte[] bytes) => _stream!.WriteAsync(bytes).AsTask();

        public async Task<byte[]> ReadAsync(int count)
        {
            var bytes = new byte[count];
            using var timeout = new CancellationTokenSource(FrameLog.Wait);
            await _stream!.ReadExactlyAsync(bytes, timeout.Token);
            Received += count;
            return bytes;
        }

        // The bridge closed the connection.
        public async Task WaitClosedAsync()
        {
            using var timeout = new CancellationTokenSource(FrameLog.Wait);
            var buffer = new byte[1];
            try
            {
                while (await _stream!.ReadAsync(buffer, timeout.Token) > 0)
                {
                    Received++;
                }
            }
            catch (IOException)
            {
            }
        }

        public void Dispose() => _client?.Dispose();
    }
}
