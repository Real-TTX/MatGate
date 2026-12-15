using System.Text.Json;
using Matgate.Models;

namespace Matgate.Services;

// Where step 16 E keeps the designs and the permanent links, in the data folder beside the other files of the desk side (DeskJsonStore):
//
//   desk-branding.json        the designs and the links (DeskBrandingData), written whole
//   desk-logos/<design>.png   the logo of a design: the PNG the server drew (DeskLogoImages), never the upload
//
// Read once, then kept; every change is written at once (beside and moved into place). A file that cannot be read holds nothing; one that cannot be written stays in memory until
// the next restart, like the rest of the desk side.
public sealed class DeskBrandingStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private readonly object _gate = new();
    private readonly string _path;
    private readonly string _logos;
    private DeskBrandingData? _data;

    public DeskBrandingStore(JsonDataStore store)
        : this(store.DataDirectory)
    {
    }

    public DeskBrandingStore(string dataDirectory)
    {
        _path = Path.Combine(dataDirectory, "desk-branding.json");
        _logos = Path.Combine(dataDirectory, "desk-logos");
    }

    // A copy of what is kept (a caller may not change it).
    public DeskBrandingData Read()
    {
        lock (_gate)
        {
            return Copy(Data());
        }
    }

    // Changes what is kept and writes it; the result of the change is given back.
    public T Update<T>(Func<DeskBrandingData, T> change)
    {
        lock (_gate)
        {
            var data = Data();
            var result = change(data);
            Write(data);
            return result;
        }
    }

    public byte[]? ReadLogo(string designId)
    {
        if (LogoPath(designId) is not { } path)
        {
            return null;
        }

        try
        {
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public void WriteLogo(string designId, byte[] png)
    {
        if (LogoPath(designId) is not { } path)
        {
            return;
        }

        Directory.CreateDirectory(_logos);
        var temporary = path + ".tmp";
        File.WriteAllBytes(temporary, png);
        File.Move(temporary, path, overwrite: true);
    }

    public void DeleteLogo(string designId)
    {
        if (LogoPath(designId) is { } path && File.Exists(path))
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                // The design says it has none; the file is left over.
            }
        }
    }

    // Only a design id of ours is a file name (32 hex characters).
    private string? LogoPath(string designId) =>
        Guid.TryParseExact(designId, "N", out var id) ? Path.Combine(_logos, id.ToString("N") + ".png") : null;

    private DeskBrandingData Data()
    {
        if (_data is null)
        {
            try
            {
                _data = File.Exists(_path) ? JsonSerializer.Deserialize<DeskBrandingData>(File.ReadAllText(_path), JsonOptions) : null;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
            {
                _data = null;
            }

            _data ??= new DeskBrandingData();
        }

        return _data;
    }

    private void Write(DeskBrandingData data)
    {
        try
        {
            var directory = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temporary = _path + ".tmp";
            File.WriteAllText(temporary, JsonSerializer.Serialize(data, JsonOptions));
            File.Move(temporary, _path, overwrite: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Kept in memory until the next restart.
        }
    }

    private static DeskBrandingData Copy(DeskBrandingData data) =>
        JsonSerializer.Deserialize<DeskBrandingData>(JsonSerializer.Serialize(data, JsonOptions), JsonOptions) ?? new DeskBrandingData();
}
