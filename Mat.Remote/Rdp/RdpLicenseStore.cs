using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Matgate.Display.Rdp;

// Where the licences live that terminal servers issue to this computer (Remote Desktop licences "per device"),
// together with the id licence servers know this computer by.
//
// Both have to outlast the program. A terminal server first hands out a temporary licence and turns it into a
// real one when the client shows it again; a client that never does is refused when the temporary one has run
// out. And with a new id every time, every start would use up another licence of the farm.
//
// One small file per licence server and product. A licence is no secret that opens anything: it is a certificate
// the server issued for this id, worthless with another one. Still only the owner may read the files.
//
// Without a folder (RdpLicenseStore.Default until the program names one) everything stays in memory and the id
// follows from the computer's name, which is good enough where that name never changes - not in a container.
public sealed class RdpLicenseStore
{
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _licenses = [];
    private readonly string? _folder;
    private byte[]? _deviceId;

    public RdpLicenseStore(string? folder = null)
    {
        _folder = string.IsNullOrWhiteSpace(folder) ? null : folder;
    }

    // What connections use that name no store of their own. The program sets it once when it starts.
    public static RdpLicenseStore Default { get; set; } = new();

    public Action<string>? Log { get; set; }

    private sealed record Entry(uint Version, byte[] License);

    // The licence for this product, of the version asked for or a later one.
    internal byte[]? Find(string issuer, string company, string product, uint version)
    {
        var name = Name(issuer, company, product);
        lock (_gate)
        {
            if (!_licenses.TryGetValue(name, out var entry) && _folder is not null)
            {
                try
                {
                    var path = Path.Combine(_folder, name);
                    entry = File.Exists(path) ? Read(File.ReadAllBytes(path)) : null;
                    if (entry is not null)
                    {
                        _licenses[name] = entry;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or FormatException or InvalidOperationException)
                {
                    Log?.Invoke("a stored Remote Desktop licence could not be read: " + exception.Message);
                }
            }

            // Its length has to fit into the message.
            return entry is { License.Length: > 0 and <= 0x7000 } && entry.Version >= version ? entry.License : null;
        }
    }

    private static Entry? Read(byte[] json) =>
        JsonNode.Parse(json) is JsonObject file && file["version"] is { } version && file["license"] is { } license
            ? new Entry(version.GetValue<uint>(), Convert.FromBase64String(license.GetValue<string>()))
            : null;

    internal void Save(string issuer, string company, string product, uint version, ReadOnlySpan<byte> license)
    {
        var name = Name(issuer, company, product);
        var entry = new Entry(version, license.ToArray());
        lock (_gate)
        {
            _licenses[name] = entry;
            // Company and product are there for whoever looks into the folder.
            var json = new JsonObject
            {
                ["company"] = company,
                ["product"] = product,
                ["version"] = version,
                ["license"] = Convert.ToBase64String(license),
            };
            Write(name, Encoding.UTF8.GetBytes(json.ToJsonString()), true);
        }
    }

    internal void Remove(string issuer, string company, string product)
    {
        var name = Name(issuer, company, product);
        lock (_gate)
        {
            _licenses.Remove(name);
            if (_folder is null)
            {
                return;
            }

            try
            {
                File.Delete(Path.Combine(_folder, name));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                Log?.Invoke("a stored Remote Desktop licence could not be deleted: " + exception.Message);
            }
        }
    }

    // 16 bytes that stay the same for this computer: random ones, made once and kept in the folder.
    internal byte[] DeviceId()
    {
        lock (_gate)
        {
            if (_deviceId is not null)
            {
                return _deviceId;
            }

            const string DeviceFile = "device-id";
            if (_folder is not null && ReadDeviceId(DeviceFile) is null)
            {
                Write(DeviceFile, Encoding.ASCII.GetBytes(Convert.ToHexString(RandomNumberGenerator.GetBytes(16))), false);
            }

            // Read back rather than kept: another process may have been first.
            _deviceId = (_folder is null ? null : ReadDeviceId(DeviceFile))
                ?? SHA256.HashData(Encoding.UTF8.GetBytes("MatGate RDP device\0" + Environment.MachineName))[..16];
            return _deviceId;
        }
    }

    private byte[]? ReadDeviceId(string name)
    {
        try
        {
            var path = Path.Combine(_folder!, name);
            var id = File.Exists(path) ? Convert.FromHexString(File.ReadAllText(path).Trim()) : null;
            return id is { Length: 16 } ? id : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or FormatException)
        {
            Log?.Invoke("the device id for Remote Desktop licences could not be read: " + exception.Message);
            return null;
        }
    }

    // Under another name first, so nobody ever reads half a file.
    private void Write(string name, byte[] content, bool replace)
    {
        if (_folder is null)
        {
            return;
        }

        var path = Path.Combine(_folder, name);
        var draft = path + "." + Guid.NewGuid().ToString("N");
        try
        {
            Directory.CreateDirectory(_folder);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }

            using (var stream = new FileStream(draft, options))
            {
                stream.Write(content);
            }

            File.Move(draft, path, replace);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log?.Invoke("a file for Remote Desktop licences could not be written: " + exception.Message);
            try
            {
                File.Delete(draft);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static string Name(string issuer, string company, string product) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(issuer + "\0" + company + "\0" + product)))[..32] + ".json";
}
