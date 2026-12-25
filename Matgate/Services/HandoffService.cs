using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Matgate.Models;

namespace Matgate.Services;

// Another program of ours (MatHub, the device management) hands a connection over: it says with its key what to open (POST /api/handoff) and gets an address that is good once and for two
// minutes; the browser of the person goes there, signs in like always, and MatGate opens it as a quick connection in memory. Nothing of it is stored, neither side sees a password it did not have.
// The key is made in Administration -> Sign-in and kept only as a hash (handoff.json).
public sealed class HandoffService(JsonDataStore store)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(2);
    private const int MaxOpen = 500;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };
    private readonly string _path = Path.Combine(store.DataDirectory, "handoff.json");
    private readonly ConcurrentDictionary<string, (HandoffTicket Ticket, DateTimeOffset Until)> _open = new();
    private readonly object _gate = new();

    private sealed record Stored(string KeyHash, DateTimeOffset Created);

    // When the key was made; null: no program may hand anything over.
    public DateTimeOffset? Since => Load()?.Created;

    // A new key (the one before stops working at once). It is shown this once.
    public string NewKey()
    {
        var key = "mgh_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        lock (_gate)
        {
            var part = _path + ".tmp";
            File.WriteAllText(part, JsonSerializer.Serialize(new Stored(Hash(key), DateTimeOffset.UtcNow), JsonOptions));
            File.Move(part, _path, overwrite: true);
        }

        return key;
    }

    public void RemoveKey()
    {
        lock (_gate)
        {
            File.Delete(_path);
        }

        _open.Clear();
    }

    public bool IsKey(string? key) =>
        !string.IsNullOrEmpty(key) && Load() is { } stored
        && CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Hash(key)), Encoding.ASCII.GetBytes(stored.KeyHash));

    // Keeps the ticket and returns its address part, or null when it is not one MatGate opens.
    public string? Keep(HandoffTicket ticket)
    {
        if (!ticket.IsValid)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        foreach (var old in _open.Where(entry => entry.Value.Until <= now).ToList())
        {
            _open.TryRemove(old.Key, out _);
        }

        if (_open.Count >= MaxOpen)
        {
            return null;
        }

        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
        _open[code] = (ticket, now + Lifetime);
        return code;
    }

    // Once: whoever comes second finds nothing.
    public HandoffTicket? Take(string code) =>
        _open.TryRemove(code, out var entry) && entry.Until > DateTimeOffset.UtcNow ? entry.Ticket : null;

    private Stored? Load()
    {
        lock (_gate)
        {
            try
            {
                return File.Exists(_path) ? JsonSerializer.Deserialize<Stored>(File.ReadAllText(_path), JsonOptions) : null;
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }

    private static string Hash(string key) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key.Trim())));
}

// What is handed over. Kind "rdp": a remote desktop - Relay is the WebSocket of the program that carries the connection when MatGate cannot reach the computer itself.
// Kind "help": a QuickDesk for the person at the computer - Callback is told where its program is, so it starts there without anybody downloading it.
public sealed record HandoffTicket
{
    public const string RemoteDesktop = "rdp";
    public const string Help = "help";

    public string Kind { get; init; } = "";

    public string Name { get; init; } = "";

    public string Host { get; init; } = "";

    public int Port { get; init; } = 3389;

    public string? UserName { get; init; }

    public string? Domain { get; init; }

    public string? Relay { get; init; }

    public string? Callback { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsValid => Name.Length is > 0 and <= 200 && Kind switch
    {
        RemoteDesktop => Host.Length is > 0 and <= 255 && Port is > 0 and < 65536 && (Relay is null || Is(Relay, "ws", "wss")),
        Help => Is(Callback, "http", "https"),
        _ => false,
    };

    private static bool Is(string? address, params string[] schemes) =>
        address is { Length: <= 1000 } && Uri.TryCreate(address, UriKind.Absolute, out var uri) && schemes.Contains(uri.Scheme);

    public ServerEndpoint ToServer(string notes) => new()
    {
        Name = Name,
        Protocol = ServerProtocol.Rdp,
        Host = Host,
        Port = Port,
        UserName = UserName ?? "",
        Domain = Domain ?? "",
        Relay = Relay ?? "",
        Notes = notes,
    };
}
