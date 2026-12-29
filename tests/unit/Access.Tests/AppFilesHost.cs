using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Mat.Desk.Server;
using Matgate.Agent;
using Matgate.Models;
using Matgate.Services;
using Matgate.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Matgate.Access.Tests;

// The file endpoints of MatGate on a listener of their own: the browser's (/api/files, cookie and CSRF header) and an app's (/app/api/files, device
// token), and the library with writing connections back (/app/api/library, /app/api/connections), with a data folder that goes with the test. `gateway` decides where the files are; null: MatGate's own (the live tests).
internal sealed class AppFilesHost : IAsyncDisposable
{
    public const string Csrf = "csrf-of-the-test";
    private const string Redirect = "http://127.0.0.1:50123/callback";

    private readonly WebApplication _app;
    private readonly string _folder;

    private AppFilesHost(WebApplication app, string folder)
    {
        _app = app;
        _folder = folder;
        // Cookies are set by hand: a request says itself whether it comes from the browser or from an app.
        Http = new HttpClient(new SocketsHttpHandler { UseCookies = false, AllowAutoRedirect = false }) { BaseAddress = new Uri(app.Urls.First()) };
    }

    public HttpClient Http { get; }

    public LogLines Log { get; private init; } = new();

    public JsonDataStore Store => _app.Services.GetRequiredService<JsonDataStore>();

    public AgentClientPool Agents => _app.Services.GetRequiredService<AgentClientPool>();

    public WebsiteSiteService Sites => _app.Services.GetRequiredService<WebsiteSiteService>();

    // A file of the data folder, as it is on the disk.
    public string Stored(string name) => File.ReadAllText(Path.Combine(_folder, name));

    public static async Task<AppFilesHost> StartAsync(IFileGatewayService? gateway = null)
    {
        var folder = Path.Combine(Path.GetTempPath(), "matgate-app-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var log = new LogLines();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = folder, EnvironmentName = "Test" });
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        builder.Logging.AddProvider(log);
        builder.Configuration["Matgate:DataDirectory"] = folder;
        // Passwords are stored encrypted, as in an installation.
        builder.Configuration["Matgate:SecretKey"] = "secret-key-of-the-test";
        builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie();
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<SecretProtector>();
        builder.Services.AddSingleton<JsonDataStore>();
        builder.Services.AddSingleton<AgentClientPool>();
        builder.Services.AddSingleton<HtmlViews>();
        builder.Services.AddSingleton<GuacamoleConfigWriter>();
        builder.Services.AddSingleton<WebsiteProxyService>();
        builder.Services.AddSingleton<WebsiteSiteService>();
        builder.Services.AddMatgateDesk();
        if (gateway is null)
        {
            builder.Services.AddSingleton<IFileGatewayService, FileGatewayService>();
        }
        else
        {
            builder.Services.AddSingleton(gateway);
        }

        var app = builder.Build();
        app.UseWebSockets();
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapFileEndpoints();
        app.MapAppFileEndpoints();
        app.MapAppLibraryEndpoints();
        app.MapAppAgentEndpoints();
        app.Map("/api/agent/attach", EndpointMapping.AgentAttachAsync);
        app.MapGet("/test/sign-in/{id:guid}", async (Guid id, HttpContext context) =>
        {
            var identity = new ClaimsIdentity([new(ClaimTypes.NameIdentifier, id.ToString()), new("csrf", Csrf)], CookieAuthenticationDefaults.AuthenticationScheme);
            await context.SignInAsync(new ClaimsPrincipal(identity));
        });
        await app.StartAsync();
        return new AppFilesHost(app, folder) { Log = log };
    }

    // A device token of this user, as the sign-in of the app hands it out.
    public string Token(MatgateUser user, string app = "matgate-ios")
    {
        var devices = _app.Services.GetRequiredService<AppDeviceStore>();
        var verifier = AppDeviceStore.Base64Url(RandomNumberGenerator.GetBytes(32));
        var challenge = AppDeviceStore.Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        var now = DateTimeOffset.UtcNow;
        var code = devices.CreateCode(user.Id, app, "Test iPhone", Redirect, challenge, now);
        return devices.AddDevice(devices.RedeemCode(code, verifier, Redirect, now)!, "127.0.0.1", now).Token;
    }

    // A WebSocket of this host: an app's (its device token) or an agent's (its own token).
    public async Task<ClientWebSocket> SocketAsync(string path, string token)
    {
        var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Authorization", "Bearer " + token);
        await socket.ConnectAsync(new Uri(new UriBuilder(new Uri(Http.BaseAddress!, path)) { Scheme = "ws" }.ToString()), CancellationToken.None);
        return socket;
    }

    // The cookie of this user's browser.
    public async Task<string> CookieAsync(MatgateUser user)
    {
        using var response = await Http.GetAsync("/test/sign-in/" + user.Id);
        return response.Headers.GetValues("Set-Cookie").First().Split(';')[0];
    }

    public static HttpRequestMessage Request(HttpMethod method, string path, string? token = null, string? cookie = null, string? csrf = null, object? body = null)
    {
        var request = new HttpRequestMessage(method, path);
        if (token is not null)
        {
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token);
        }

        if (cookie is not null)
        {
            request.Headers.TryAddWithoutValidation("Cookie", cookie);
        }

        if (csrf is not null)
        {
            request.Headers.TryAddWithoutValidation("X-Matgate-Csrf", csrf);
        }

        if (body is not null)
        {
            request.Content = body as HttpContent ?? JsonContent.Create(body);
        }

        return request;
    }

    // An upload as URLSession sends it: the file name in UTF-8 as it is, not encoded.
    public static HttpContent Upload(string folder, string name, byte[] content, bool? overwrite = null)
    {
        const string boundary = "matgate-test-boundary";
        using var body = new MemoryStream();
        void Text(string value) => body.Write(Encoding.UTF8.GetBytes(value));
        void Field(string field, string value) => Text($"--{boundary}\r\nContent-Disposition: form-data; name=\"{field}\"\r\n\r\n{value}\r\n");
        Field("path", folder);
        if (overwrite is { } replace)
        {
            Field("overwrite", replace ? "true" : "false");
        }

        Text($"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{name}\"\r\nContent-Type: application/octet-stream\r\n\r\n");
        body.Write(content);
        Text($"\r\n--{boundary}--\r\n");
        var result = new ByteArrayContent(body.ToArray());
        result.Headers.TryAddWithoutValidation("Content-Type", "multipart/form-data; boundary=" + boundary);
        return result;
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // What MatGate wrote into its log.
    public sealed class LogLines : ILoggerProvider, ILogger
    {
        private readonly List<string> _lines = [];

        public string[] Lines
        {
            get
            {
                lock (_lines)
                {
                    return [.. _lines];
                }
            }
        }

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Information;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (_lines)
            {
                _lines.Add(formatter(state, exception));
            }
        }

        public void Dispose()
        {
        }
    }
}
