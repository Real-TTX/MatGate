using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text.Json;
using FluentFTP.Exceptions;
using Mat.Desk.Server;
using Matgate.Files;
using Matgate.Models;
using Matgate.Services;
using Renci.SshNet.Common;

namespace Matgate.Web;

// The files of a connection (SFTP, FTP, SMB, WebDAV) for an app (MatGate on iPhone and iPad), the way the browser has them - the login stays on
// MatGate:
//
// /app/api/files/{id}/… are the file manager's own endpoints (EndpointMapping.cs) for the device token instead of the cookie: list, download, upload,
// mkdir, rename, move, copy, delete. Who may do what is decided by the same RequireFileServerAsync - the folder somebody is confined to, "Nur lesen" -
// and a connection has to be one of the app's library with at least "Connect" (AppLibrary.CanUse).
//
// What an app gets differently, because no person stands before it who sees the listing while deciding:
// - "list" says `readOnly` too.
// - Nothing is written over something that is there: 409 `exists`. Uploading and copying take `overwrite` ("true"); a folder and a file never replace
//   each other. What a request names is looked at before the first change.
// - A failure has a code where it is clear (AppFileFailure): 404 `notFound`, 403 `readOnly`, 409 `exists`, 400 `signIn` and `unreachable` for the server
//   behind the connection. 401 is the device's own token and nothing else.
// - A download is passed on as it comes, with its length, instead of being held in memory first.
public static partial class EndpointMapping
{
    public static void MapAppFileEndpoints(this WebApplication app)
    {
        app.MapGet("/app/api/files/{id:guid}/list", (Guid id, string? path, HttpContext context, JsonDataStore store, AppDeviceStore devices, IFileGatewayService files) =>
            AppFilesAsync(id, null, context, store, devices, () => ListFilesAsync(id, AppPath(context, path), context, store, files)));
        app.MapGet("/app/api/files/{id:guid}/download", (Guid id, string? path, HttpContext context, JsonDataStore store, AppDeviceStore devices, IFileGatewayService files) =>
            AppFilesAsync(id, null, context, store, devices, () => DownloadFileAsync(id, AppPath(context, path), context, store, files)));
        app.MapPost("/app/api/files/{id:guid}/upload", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, IFileGatewayService files) =>
            AppFilesAsync(id, "upload", context, store, devices, () => UploadFileAsync(id, context, store, files)));
        app.MapPost("/app/api/files/{id:guid}/mkdir", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, IFileGatewayService files) =>
            AppFilesAsync(id, "mkdir", context, store, devices, () => CreateDirectoryAsync(id, context, store, files)));
        app.MapPost("/app/api/files/{id:guid}/rename", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, IFileGatewayService files) =>
            AppFilesAsync(id, "rename", context, store, devices, () => RenameFileAsync(id, context, store, files)));
        app.MapPost("/app/api/files/{id:guid}/move", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, IFileGatewayService files) =>
            AppFilesAsync(id, "move", context, store, devices, () => MoveFilesAsync(id, context, store, files)));
        app.MapPost("/app/api/files/{id:guid}/copy", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, IFileGatewayService files) =>
            AppFilesAsync(id, "copy", context, store, devices, () => CopyFilesAsync(id, context, store, files)));
        app.MapPost("/app/api/files/{id:guid}/delete", (Guid id, HttpContext context, JsonDataStore store, AppDeviceStore devices, IFileGatewayService files) =>
            AppFilesAsync(id, "delete", context, store, devices, () => DeleteFilesAsync(id, context, store, files)));
    }

    // `write`: the name of a request that changes something, for the log; null for one that reads.
    private static async Task<IResult> AppFilesAsync(Guid id, string? write, HttpContext context, JsonDataStore store, AppDeviceStore devices, Func<Task<IResult>> work)
    {
        var (user, device) = await AppUserAsync(context, store, devices);
        if (user is null || device is null)
        {
            return Results.Unauthorized();
        }

        context.Items[AppDataUserKey] = user;
        context.Response.Headers.CacheControl = "no-store";
        var stored = await store.FindServerByIdAsync(id, context.RequestAborted);
        if (stored is null || !AppLibrary.CanUse(user, stored))
        {
            return AppFileNotShared(context);
        }

        if (write is not null)
        {
            AppLog(context).LogInformation("App files {Action}: {User} ({App} on {Device}) on {Server}.", write, user.UserName, device.App, device.Name, stored.Name);
        }

        try
        {
            return await work();
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            return Results.Empty;
        }
        catch (Exception exception) when (!context.Response.HasStarted)
        {
            // SFTP, FTP and WebDAV have exceptions of their own that the handlers let pass; a body that is not what it should be ends here too.
            context.Response.Clear();
            context.Response.Headers.CacheControl = "no-store";
            return AppFileFailure(context, exception);
        }
    }

    private static IResult AppFileProblem(int status, string? code, string words) => code is null
        ? Results.Json(new { error = words }, statusCode: status)
        : Results.Json(new { code, error = words }, statusCode: status);

    private static IResult AppFileNotShared(HttpContext context) =>
        AppFileProblem(StatusCodes.Status404NotFound, "notFound", HtmlViews.Translate(context, "This server is not shared with you."));

    private static IResult AppFileMissing(HttpContext context, string? name = null)
    {
        var german = HtmlViews.Language(context) == "de";
        return AppFileProblem(StatusCodes.Status404NotFound, "notFound", name is null
            ? (german ? "Das gibt es auf dem Server nicht." : "This is not on the server.")
            : german ? $"„{name}“ gibt es auf dem Server nicht." : $"“{name}” is not on the server.");
    }

    private static IResult AppFileExists(HttpContext context, string? name = null)
    {
        var german = HtmlViews.Language(context) == "de";
        return AppFileProblem(StatusCodes.Status409Conflict, "exists", name is null
            ? (german ? "Hier gibt es schon etwas mit diesem Namen." : "Something with this name is already here.")
            : german ? $"„{name}“ gibt es hier schon." : $"“{name}” is already here.");
    }

    // A failure in the app's terms. The server's own words stay with it where they say more than ours.
    private static IResult AppFileFailure(HttpContext context, Exception exception)
    {
        var german = HtmlViews.Language(context) == "de";
        // Libraries wrap what happened ("Error while uploading the file"), so the whole chain counts.
        var chain = new List<Exception>();
        for (var inner = exception; inner is not null; inner = inner.InnerException)
        {
            chain.Add(inner);
        }

        bool Any<T>(Func<T, bool>? which = null) => chain.OfType<T>().Any(which ?? (_ => true));
        bool Is(RemoteFileFailure failure) => Any<RemoteFileException>(remote => remote.Failure == failure);
        bool Ftp550(params string[] words) => Any<FtpCommandException>(ftp =>
            ftp.CompletionCode == "550" && words.Any(word => ftp.Message.Contains(word, StringComparison.OrdinalIgnoreCase)));

        AppLog(context).LogWarning("App files: {Path} failed: {Kind}: {Message}", context.Request.Path, exception.GetType().Name, exception.Message);

        if (Any<JsonException>() || Any<BadHttpRequestException>() || Any<InvalidDataException>())
        {
            return AppFileProblem(StatusCodes.Status400BadRequest, null, HtmlViews.Translate(context, "Invalid request"));
        }

        if (Is(RemoteFileFailure.NotFound) || Any<SftpPathNotFoundException>() || Any<FileNotFoundException>() || Any<DirectoryNotFoundException>()
            || Any<FtpMissingObjectException>() || Ftp550("no such file", "not found", "cannot find", "failed to open file", "does not exist"))
        {
            return AppFileMissing(context);
        }

        if (Is(RemoteFileFailure.Exists))
        {
            return AppFileExists(context);
        }

        if (Is(RemoteFileFailure.SignIn) || Any<SshAuthenticationException>() || Any<SshPassPhraseNullOrEmptyException>() || Any<FtpAuthenticationException>())
        {
            return AppFileProblem(StatusCodes.Status400BadRequest, "signIn",
                (german ? "Der Server hat die Anmeldung abgelehnt: " : "The server refused the sign-in: ") + exception.Message);
        }

        // Before "unreachable": a certificate that is not trusted comes as a failed request as well, and the server is very much there.
        if (Any<AuthenticationException>() || Any<FtpInvalidCertificateException>())
        {
            return AppFileProblem(StatusCodes.Status400BadRequest, null, german ? "Dem Zertifikat des Servers wird nicht vertraut." : "The server's certificate is not trusted.");
        }

        if (Is(RemoteFileFailure.Unreachable) || Any<SocketException>() || Any<HttpRequestException>() || Any<SshConnectionException>()
            || Any<SshOperationTimeoutException>() || Any<TimeoutException>() || Any<OperationCanceledException>())
        {
            return AppFileProblem(StatusCodes.Status400BadRequest, "unreachable",
                (german ? "Der Server ist nicht erreichbar: " : "The server cannot be reached: ") + exception.Message);
        }

        if (Is(RemoteFileFailure.Denied) || Any<SftpPermissionDeniedException>() || Any<UnauthorizedAccessException>() || Ftp550("permission denied", "access is denied"))
        {
            return AppFileProblem(StatusCodes.Status400BadRequest, null, german ? "Das Konto auf dem Server darf das nicht." : "The account on the server may not do that.");
        }

        return AppFileProblem(StatusCodes.Status400BadRequest, null, exception.Message);
    }

    // The path an app named, normalized. MatGate's paths drop spaces around a name and take a backslash for a slash, so such a name would lead to another
    // entry than the one the app means: refused, before the wrong file is deleted.
    private static string AppPath(HttpContext context, string? path)
    {
        var parts = (path ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        return parts.All(IsAppFileName) ? "/" + string.Join('/', parts) : throw new RemoteFileException(RemoteFileFailure.Other, AppNameWords(context));
    }

    private static bool IsAppFileName(string? name) =>
        !string.IsNullOrWhiteSpace(name) && name == name.Trim() && name is not ("." or "..") && !name.Contains('/') && !name.Contains('\\') && !name.Any(char.IsControl);

    private static string AppNameWords(HttpContext context) => HtmlViews.Language(context) == "de"
        ? "Mit diesem Namen kann MatGate nicht umgehen (leer, mit Schrägstrich oder Leerzeichen am Rand)."
        : "MatGate cannot work with this name (empty, with a slash, or with spaces around it).";

    // The paths of a request: from the browser as always; from an app every one, as it is written - "a" and "A" are two files on many servers.
    private static IReadOnlyList<string> FilePathList(HttpContext context, IEnumerable<string?>? paths) => AppDataUser(context) is null
        ? CleanPathList(paths)
        : paths?.Select(path => AppPath(context, path)).Where(path => path != "/").Distinct(StringComparer.Ordinal).ToList() ?? [];

    // What is there, asked of the server before anything is changed. Every folder is listed once.
    private sealed class AppFolders(ServerEndpoint server, IFileGatewayService files, CancellationToken cancellationToken)
    {
        private readonly Dictionary<string, IReadOnlyList<FileGatewayEntry>> _listings = new(StringComparer.Ordinal);

        public async Task<FileGatewayEntry?> FindAsync(string path)
        {
            var entries = await ListAsync(ParentVirtualPathForEndpoint(path));
            return entries.FirstOrDefault(entry => entry.Path == path)
                ?? (server.Protocol == ServerProtocol.Smb ? entries.FirstOrDefault(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase)) : null);
        }

        // As FindAsync, for a name something new shall get: also what the listing cannot tell. A server that does not tell capitals apart (Windows)
        // has "A.txt" when "a.txt" is listed, and FTP servers leave names with a dot in front out; so in these cases the name itself is asked for.
        public async Task<FileGatewayEntry?> TakenAsync(string path)
        {
            if (await FindAsync(path) is { } found)
            {
                return found;
            }

            var alike = (await ListAsync(ParentVirtualPathForEndpoint(path))).FirstOrDefault(entry => string.Equals(entry.Path, path, StringComparison.OrdinalIgnoreCase));
            var name = FileNameFromVirtualPath(path);
            if (alike is null && !name.StartsWith('.'))
            {
                return null;
            }

            try
            {
                var file = await files.GetFileInfoAsync(server, path, cancellationToken);
                return alike ?? new FileGatewayEntry(name, path, false, file.Length < 0 ? null : file.Length, null);
            }
            catch (Exception ex) when (ex is InvalidOperationException or IOException or SshException or FtpException)
            {
                return await TryListFilesAsync(server, files, path, cancellationToken) is null ? null : alike ?? new FileGatewayEntry(name, path, true, null, null);
            }
        }

        private async Task<IReadOnlyList<FileGatewayEntry>> ListAsync(string folder)
        {
            if (!_listings.TryGetValue(folder, out var entries))
            {
                entries = (await files.ListAsync(server, folder, cancellationToken)).Entries;
                _listings[folder] = entries;
            }

            return entries;
        }
    }

    private static async Task<IResult?> AppUploadProblemAsync(
        HttpContext context, ServerEndpoint server, IFileGatewayService files, string? folder, IReadOnlyList<string> names, bool overwrite)
    {
        var target = AppPath(context, folder);
        var folders = new AppFolders(server, files, context.RequestAborted);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (!IsAppFileName(name))
            {
                return AppFileProblem(StatusCodes.Status400BadRequest, null, AppNameWords(context));
            }

            var there = await folders.TakenAsync(CombineVirtualPathForEndpoint(target, name));
            if (!seen.Add(name) || (there is not null && (!overwrite || there.IsDirectory)))
            {
                return AppFileExists(context, name);
            }
        }

        return null;
    }

    private static async Task<IResult?> AppNameProblemAsync(HttpContext context, ServerEndpoint server, IFileGatewayService files, string? folder, string name)
    {
        var target = AppPath(context, folder);
        if (!IsAppFileName(name))
        {
            return AppFileProblem(StatusCodes.Status400BadRequest, null, AppNameWords(context));
        }

        return await new AppFolders(server, files, context.RequestAborted).TakenAsync(CombineVirtualPathForEndpoint(target, name)) is null
            ? null
            : AppFileExists(context, name);
    }

    private static async Task<IResult?> AppRenameProblemAsync(HttpContext context, ServerEndpoint server, IFileGatewayService files, string path, string name)
    {
        if (!IsAppFileName(name))
        {
            return AppFileProblem(StatusCodes.Status400BadRequest, null, AppNameWords(context));
        }

        var folders = new AppFolders(server, files, context.RequestAborted);
        if (await folders.FindAsync(path) is not { } source)
        {
            return AppFileMissing(context, FileNameFromVirtualPath(path));
        }

        // Only other capitals: what is found under the new name may be the entry itself.
        var there = await folders.TakenAsync(CombineVirtualPathForEndpoint(ParentVirtualPathForEndpoint(path), name));
        return there is null || there.Path == source.Path ? null : AppFileExists(context, name);
    }

    private static async Task<IResult?> AppTransferProblemAsync(
        HttpContext context, ServerEndpoint server, IFileGatewayService files, IReadOnlyList<string> paths, string? destination, bool overwrite, bool move)
    {
        var german = HtmlViews.Language(context) == "de";
        var target = AppPath(context, destination);
        var folders = new AppFolders(server, files, context.RequestAborted);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            var name = FileNameFromVirtualPath(path);
            if (await folders.FindAsync(path) is not { } source)
            {
                return AppFileMissing(context, name);
            }

            var place = CombineVirtualPathForEndpoint(target, name);
            if (place.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase))
            {
                return AppFileProblem(StatusCodes.Status400BadRequest, null, german ? "Ein Ordner kann nicht in sich selbst liegen." : "A folder cannot be put into itself.");
            }

            if (move && place == path)
            {
                continue; // It is there already.
            }

            var there = await folders.TakenAsync(place);
            if (!seen.Add(name)
                || string.Equals(place, path, StringComparison.OrdinalIgnoreCase)
                || (there is not null && (!overwrite || there.IsDirectory != source.IsDirectory)))
            {
                return AppFileExists(context, name);
            }
        }

        return null;
    }

    private static async Task<IResult?> AppMissingAsync(HttpContext context, ServerEndpoint server, IFileGatewayService files, IReadOnlyList<string> paths)
    {
        var folders = new AppFolders(server, files, context.RequestAborted);
        foreach (var path in paths)
        {
            if (await folders.FindAsync(path) is null)
            {
                return AppFileMissing(context, FileNameFromVirtualPath(path));
            }
        }

        return null;
    }

    private static async Task<IResult> AppDownloadAsync(HttpContext context, ServerEndpoint server, IFileGatewayService files, string? path)
    {
        var file = path ?? "/";
        var entry = file == "/" ? null : await new AppFolders(server, files, context.RequestAborted).FindAsync(file);
        if (file == "/" || entry is { IsDirectory: true })
        {
            return AppFileProblem(StatusCodes.Status400BadRequest, null, HtmlViews.Language(context) == "de" ? "Das ist ein Ordner." : "This is a folder.");
        }

        if (entry is null)
        {
            return AppFileMissing(context, FileNameFromVirtualPath(file));
        }

        // WebDAV hands its answer on as it comes, and does not always say how long it is.
        if (server.Protocol != ServerProtocol.WebDav)
        {
            FileGatewayFileInfo? info = null;
            try
            {
                info = await files.GetFileInfoAsync(server, file, context.RequestAborted);
            }
            catch (Exception ex) when (ex is InvalidOperationException && server.Protocol == ServerProtocol.Ftp)
            {
                // An FTP server without SIZE: without the length then.
            }

            if (info is not null)
            {
                context.Response.ContentType = info.ContentType;
                context.Response.ContentLength = info.Length;
                context.Response.Headers.XContentTypeOptions = "nosniff";
                // A connection that breaks on the way leaves fewer bytes than announced: the app's request fails instead of ending early unnoticed.
                await files.CopyRangeAsync(server, file, context.Response.Body, 0, info.Length, context.RequestAborted);
                return Results.Empty;
            }
        }

        var download = await files.DownloadAsync(server, file, context.RequestAborted);
        return Results.File(download.Content, download.ContentType, download.FileName);
    }
}
