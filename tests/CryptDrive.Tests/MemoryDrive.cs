using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CryptDrive.Google;
using CryptDrive.Vault;
using DokanNet;
using Xunit;

namespace CryptDrive.Tests;

/// <summary>
/// A Google Drive (API v3) in memory, for what a vault's storage asks of it: listing a folder (by name too), getting an
/// item, making folders, renaming and moving (addParents / removeParents), trashing, small uploads (multipart) and
/// resumable uploads (POST and PATCH), and the change feed. Like Drive, a folder may hold several items of one name.
/// Rejects PATCH upload metadata carrying "parents" with HTTP 403 fieldNotWritable to enforce real Drive v3 parity.
/// </summary>
internal sealed partial class MemoryDrive : HttpMessageHandler
{
    public sealed class Item
    {
        public required string Id;
        public required string Name;
        public required bool IsFolder;
        public string? Parent;
        public byte[] Content = [];
        public DateTime Modified = DateTime.UtcNow;
        public bool Trashed;
        /// <summary>Drive's version: up by one with every change of the item.</summary>
        public long Version = 1;
        /// <summary>The revisions of a file's content Drive still keeps (headRevisionId → bytes), and the newest.</summary>
        public readonly Dictionary<string, byte[]> Revisions = new(StringComparer.Ordinal);
        /// <summary>Client-supplied modifiedTime of each revision (used by Drive v3 revisions.list ascending order).</summary>
        public readonly Dictionary<string, DateTime> RevisionModified = new(StringComparer.Ordinal);
        public string? Head;
    }

    private sealed class ResumableSession
    {
        public string? ExistingId, Parent, Name;
        public DateTime? Modified;
        public long Total;
        public readonly MemoryStream Received = new();
        public Item? Done;
        public bool Cancelled;
    }

    /// <summary>Trash requests (trashed=true), by item id.</summary>
    public readonly List<string> Destructive = [];
    /// <summary>files.delete requests (a deletion for good, which CryptDrive never sends: contract B), by id.</summary>
    public readonly List<string> PermanentDeletes = [];
    /// <summary>Standard Drive v3 PATCH /upload/drive/v3/files/{id} overwrites.</summary>
    public int PatchUploads;
    /// <summary>Resumable upload sessions cancelled via DELETE on the session URL.</summary>
    public int CancelledUploads;

    /// <summary>
    /// Asked for every request about one item by its id (a look, a change), with the request's body: an answer of its own
    /// instead of Drive's (a lost answer, a 404, an error), or null for Drive's. Another PC can act here too.
    /// </summary>
    public Func<HttpRequestMessage, string, string?, HttpResponseMessage?>? Intercept;
    /// <summary>What a Drive leaves out of its answers (contract C): the revision of a file's content, its version, its checksum.</summary>
    public bool OmitRevisions, OmitVersions, OmitChecksums;

    /// <summary>An answer that is a lost connection (DriveApi tries again a few times, then gives up).</summary>
    public static HttpResponseMessage Dropped() => throw new HttpRequestException("the connection dropped (test)");

    /// <summary>Drive's 404 for an item.</summary>
    public static HttpResponseMessage NotFound() => Error(HttpStatusCode.NotFound, "notFound");

    /// <summary>A server error (Drive's 500).</summary>
    public static HttpResponseMessage ServerError() => Error(HttpStatusCode.InternalServerError, "backendError");

    private int _revision;
    private int _nextSession;
    private readonly Dictionary<string, ResumableSession> _sessions = new(StringComparer.Ordinal);

    /// <summary>A new revision of a file's content (its head from now on).</summary>
    private void NewRevision(Item item)
    {
        var revision = "rev" + Interlocked.Increment(ref _revision);
        item.Revisions[revision] = item.Content.ToArray();
        item.RevisionModified[revision] = item.Modified;
        item.Head = revision;
    }

    /// <summary>Drive lets old revisions of a file go: only its newest stays readable.</summary>
    public void PurgeRevisions(string id)
    {
        lock (Items)
        {
            var item = Items[id];
            foreach (var revision in item.Revisions.Keys.Where(revision => revision != item.Head).ToArray())
            {
                item.Revisions.Remove(revision);
                item.RevisionModified.Remove(revision);
            }
        }
    }

    /// <summary>Another program writes new content into the file in place (as Drive's web or another sync client may).</summary>
    public void Overwrite(string id, byte[] content, DateTime? modified = null)
    {
        lock (Items)
        {
            var item = Items[id];
            item.Content = content;
            item.Modified = modified ?? DateTime.UtcNow;
            item.Version++;
            NewRevision(item);
            Changes.Add(id);
        }
    }

    public const string RootId = "root-folder";
    public readonly Dictionary<string, Item> Items = new(StringComparer.Ordinal);
    public readonly List<string> Changes = [];
    /// <summary>File bytes uploaded to Drive, and read from it.</summary>
    public long ContentBytesSent, ContentBytesRead;
    /// <summary>Files Drive copied on its side (files.copy): no byte of them was sent or read.</summary>
    public int Copies;
    public int Requests;
    /// <summary>files.list requests (each page counts), and downloads of file contents (alt=media).</summary>
    public int ListRequests, MediaRequests;
    /// <summary>The most items one page of files.list answers with (Drive's pageSize; smaller to test the pages).</summary>
    public int PageSize = 1000;
    /// <summary>The page token Drive no longer accepts (410 Gone), like one a week old.</summary>
    public string? ExpiredToken;
    private int _next;

    public MemoryDrive() => Items[RootId] = new Item { Id = RootId, Name = "vault", IsFolder = true, Parent = "my-drive" };

    public DriveApi Api() => new(_ => Task.FromResult("token"), this) { RetryDelay = TimeSpan.FromMilliseconds(1) };

    public Item Add(string parent, string name, bool folder, byte[]? content = null, DateTime? modified = null)
    {
        var item = new Item { Id = "id" + Interlocked.Increment(ref _next), Name = name, IsFolder = folder, Parent = parent, Content = content ?? [], Modified = modified ?? DateTime.UtcNow };
        if (!folder) NewRevision(item);
        Items[item.Id] = item;
        Changes.Add(item.Id);
        return item;
    }

    public IEnumerable<Item> Children(string parent) => Items.Values.Where(item => item.Parent == parent && !item.Trashed);

    private JsonObject Json(Item item) => new()
    {
        ["id"] = item.Id, ["name"] = item.Name, ["mimeType"] = item.IsFolder ? DriveApi.FolderType : "application/octet-stream",
        ["size"] = item.IsFolder ? null : item.Content.Length.ToString(), ["modifiedTime"] = item.Modified.ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
        ["parents"] = item.Parent is null ? null : new JsonArray(item.Parent), ["trashed"] = item.Trashed,
        // (as Drive: its checksum of a file's bytes, none for a folder)
        ["md5Checksum"] = item.IsFolder || OmitChecksums ? null : Convert.ToHexString(System.Security.Cryptography.MD5.HashData(item.Content)).ToLowerInvariant(),
        ["version"] = OmitVersions ? null : item.Version.ToString(),
        ["headRevisionId"] = item.IsFolder || OmitRevisions ? null : item.Head
    };

    private static DateTime? ParseModified(JsonNode metadata) =>
        (string?)metadata["modifiedTime"] is { } time ? DateTime.Parse(time, null, System.Globalization.DateTimeStyles.AdjustToUniversal) : null;

    private static HttpResponseMessage Answer(JsonNode json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json.ToJsonString(), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string reason) =>
        Answer(new JsonObject { ["error"] = new JsonObject { ["message"] = reason, ["errors"] = new JsonArray(new JsonObject { ["reason"] = reason }) } }, status);

    /// <summary>A folder a files.list query asks about ("'id' in parents"; several joined by "or" for many folders at once).</summary>
    [GeneratedRegex("'(?<parent>[^']+)' in parents")]
    private static partial Regex ParentQuery();

    [GeneratedRegex(" and name = '(?<name>(?:[^'\\\\]|\\\\.)*)'")]
    private static partial Regex NameQuery();

    /// <summary>Awaited before any request is looked at (another PC acts in between).</summary>
    public Func<HttpRequestMessage, Task>? Before;

    private HttpResponseMessage CommitUploadLocked(string? existingId, JsonNode metadata, byte[] content)
    {
        if (existingId is not null)
        {
            // Google Drive API v3 rejects "parents" in PATCH files.update bodies with 403 fieldNotWritable.
            if (metadata["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
            if (!Items.TryGetValue(existingId, out var existing) || existing.IsFolder) return Error(HttpStatusCode.NotFound, "notFound");
            PatchUploads++;
            existing.Content = content;
            if (ParseModified(metadata) is { } modified) existing.Modified = modified;
            existing.Version++;
            NewRevision(existing);
            Changes.Add(existing.Id);
            return Answer(Json(existing));
        }
        var added = Add((string)metadata["parents"]![0]!, (string)metadata["name"]!, false, content, ParseModified(metadata));
        return Answer(Json(added));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref Requests);
        if (Before is { } before) await before(request);
        var uri = request.RequestUri!;
        var path = uri.AbsolutePath;
        var query = System.Web.HttpUtility.ParseQueryString(uri.Query);
        lock (Items)
        {
            if (path.EndsWith("/changes/startPageToken")) return Answer(new JsonObject { ["startPageToken"] = Changes.Count.ToString() });
            if (path.EndsWith("/changes"))
            {
                var token = query["pageToken"]!;
                if (token == ExpiredToken) return Error(HttpStatusCode.Gone, "invalid page token");
                var from = int.Parse(token);
                var changes = new JsonArray(Changes.Skip(from).Select(id => (JsonNode)new JsonObject
                {
                    ["fileId"] = id, ["removed"] = !Items.ContainsKey(id), ["file"] = Items.TryGetValue(id, out var item) ? Json(item) : null
                }).ToArray());
                return Answer(new JsonObject { ["changes"] = changes, ["newStartPageToken"] = Changes.Count.ToString() });
            }
        }
        if (path.StartsWith("/upload/", StringComparison.Ordinal))
        {
            if (query["upload_id"] is { } sessionId)
            {
                if (request.Method == HttpMethod.Delete)
                {
                    lock (Items)
                    {
                        if (_sessions.TryGetValue(sessionId, out var cancelled)) cancelled.Cancelled = true;
                        CancelledUploads++;
                        return new HttpResponseMessage((HttpStatusCode)499) { Content = new StringContent("") };
                    }
                }
                var chunkBytes = request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken);
                var range = request.Content?.Headers.ContentRange;
                lock (Items)
                {
                    if (!_sessions.TryGetValue(sessionId, out var session) || session.Cancelled) return Error(HttpStatusCode.NotFound, "notFound");
                    if (session.Done is { } done) return Answer(Json(done));
                    if (range?.From is { } from && chunkBytes.Length > 0)
                    {
                        if (from != session.Received.Length) return Error(HttpStatusCode.BadRequest, "badRange");
                        session.Received.Write(chunkBytes, 0, chunkBytes.Length);
                        Interlocked.Add(ref ContentBytesSent, chunkBytes.Length);
                    }
                    if (range?.Length is { } declaredTotal) session.Total = declaredTotal;
                    if (session.Total < 0 || session.Received.Length < session.Total)
                    {
                        var more = new HttpResponseMessage((HttpStatusCode)308) { Content = new StringContent("") };
                        if (session.Received.Length > 0) more.Headers.TryAddWithoutValidation("Range", $"bytes=0-{session.Received.Length - 1}");
                        return more;
                    }
                    var finalMetadata = new JsonObject();
                    if (session.ExistingId is null)
                    {
                        finalMetadata["name"] = session.Name;
                        if (session.Parent is not null) finalMetadata["parents"] = new JsonArray(session.Parent);
                    }
                    if (session.Modified is { } modified) finalMetadata["modifiedTime"] = modified.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
                    var committed = CommitUploadLocked(session.ExistingId, finalMetadata, session.Received.ToArray());
                    if (committed.IsSuccessStatusCode)
                    {
                        var committedId = (string)JsonNode.Parse(committed.Content.ReadAsStringAsync(CancellationToken.None).Result)!["id"]!;
                        session.Done = Items[committedId];
                    }
                    return committed;
                }
            }

            var existingId = path.EndsWith("/files", StringComparison.Ordinal) ? null : Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
            if (query["uploadType"] == "resumable")
            {
                var metaText = await request.Content!.ReadAsStringAsync(cancellationToken);
                var metadata = JsonNode.Parse(metaText)!;
                if (Intercept is { } interceptStart && existingId is not null && interceptStart(request, existingId, metaText) is { } startAnswer) return startAnswer;
                lock (Items)
                {
                    if (request.Method == HttpMethod.Patch && metadata["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
                    if (existingId is not null && !Items.ContainsKey(existingId)) return Error(HttpStatusCode.NotFound, "notFound");
                    var id = "u" + Interlocked.Increment(ref _nextSession);
                    _sessions[id] = new ResumableSession
                    {
                        ExistingId = existingId,
                        Parent = (string?)metadata["parents"]?[0],
                        Name = (string?)metadata["name"],
                        Modified = ParseModified(metadata),
                        Total = request.Headers.TryGetValues("X-Upload-Content-Length", out var totalValues)
                            ? long.Parse(totalValues.First())
                            : -1
                    };
                    var response = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("") };
                    response.Headers.Location = new Uri($"https://www.googleapis.com/upload/drive/v3/files?uploadType=resumable&upload_id={id}");
                    return response;
                }
            }

            var parts = ((MultipartContent)request.Content!).ToList();
            var metadataText = await parts[0].ReadAsStringAsync(cancellationToken);
            var multipartMeta = JsonNode.Parse(metadataText)!;
            var content = await parts[1].ReadAsByteArrayAsync(cancellationToken);
            if (Intercept is { } interceptUpload && interceptUpload(request, existingId ?? "", metadataText) is { } uploadAnswer) return uploadAnswer;
            Interlocked.Add(ref ContentBytesSent, content.Length);
            lock (Items)
            {
                if (request.Method == HttpMethod.Patch && multipartMeta["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
                return CommitUploadLocked(request.Method == HttpMethod.Patch ? existingId : null, multipartMeta, content);
            }
        }
        var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
        var itemId = Uri.UnescapeDataString((path.IndexOf("/revisions/", StringComparison.Ordinal) is var revisions and > 0 ? path[..revisions] : path) is var bare ? bare[(bare.LastIndexOf('/') + 1)..] : "");
        if (request.Method == HttpMethod.Delete && !path.StartsWith("/upload/", StringComparison.Ordinal))
        {
            lock (Items) PermanentDeletes.Add(itemId);
            throw new InvalidOperationException("CryptDrive deleted a Drive item for good (files.delete, contract B).");
        }
        if (Intercept is { } intercept && !path.EndsWith("/files") && !path.EndsWith("/copy") && intercept(request, itemId, body) is { } answer) return answer;
        return Handle(request, path, query, body, uri);
    }

    private HttpResponseMessage Handle(HttpRequestMessage request, string path, System.Collections.Specialized.NameValueCollection query, string? body, Uri uri)
    {
        lock (Items)
        {
            if (path.EndsWith("/files") && request.Method == HttpMethod.Get)
            {
                Interlocked.Increment(ref ListRequests);
                var q = query["q"]!;
                var parents = ParentQuery().Matches(q).Select(match => match.Groups["parent"].Value).ToHashSet(StringComparer.Ordinal);
                var named = NameQuery().Match(q);
                var name = named.Success ? named.Groups["name"].Value.Replace("\\'", "'").Replace("\\\\", "\\") : null;
                var all = Items.Values.Where(item => item.Parent is { } parent && parents.Contains(parent) && !item.Trashed && (name is null || item.Name == name))
                    .OrderBy(item => item.Id, StringComparer.Ordinal).ToList();
                // (pages as Drive gives them: pageSize at most, and a nextPageToken while more are left)
                var size = Math.Min(PageSize, int.TryParse(query["pageSize"], out var asked) ? asked : 100);
                var from = int.TryParse(query["pageToken"], out var pageToken) ? pageToken : 0;
                var page = new JsonObject { ["files"] = new JsonArray(all.Skip(from).Take(size).Select(item => (JsonNode)Json(item)).ToArray()) };
                if (from + size < all.Count) page["nextPageToken"] = (from + size).ToString();
                return Answer(page);
            }
            if (path.EndsWith("/copy") && request.Method == HttpMethod.Post)
            {
                var sourceId = Uri.UnescapeDataString(path.Split('/')[^2]);
                if (!Items.TryGetValue(sourceId, out var source) || source.IsFolder) return Error(HttpStatusCode.NotFound, "notFound");
                var metadata = JsonNode.Parse(body!)!;
                var modified = ParseModified(metadata) ?? DateTime.UtcNow;
                Copies++;
                return Answer(Json(Add((string)metadata["parents"]![0]!, (string)metadata["name"]!, false, source.Content.ToArray(), modified)));
            }
            if (path.EndsWith("/files") && request.Method == HttpMethod.Post)
            {
                var metadata = JsonNode.Parse(body!)!;
                return Answer(Json(Add((string)metadata["parents"]![0]!, (string)metadata["name"]!, true)));
            }
            if (path.EndsWith("/revisions", StringComparison.Ordinal) && request.Method == HttpMethod.Get)
            {
                var revFileId = Uri.UnescapeDataString(path.Split('/')[^2]);
                if (!Items.TryGetValue(revFileId, out var revFile) || revFile.IsFolder) return Error(HttpStatusCode.NotFound, "notFound");
                if (OmitRevisions) return Error(HttpStatusCode.Forbidden, "forbidden");
                var revs = new JsonArray(revFile.Revisions
                    .OrderBy(pair => revFile.RevisionModified.GetValueOrDefault(pair.Key, revFile.Modified))
                    .Select(pair => (JsonNode)new JsonObject
                    {
                        ["id"] = pair.Key,
                        ["size"] = pair.Value.Length.ToString(),
                        ["modifiedTime"] = revFile.RevisionModified.GetValueOrDefault(pair.Key, revFile.Modified).ToString("yyyy-MM-ddTHH:mm:ss.fffZ"),
                        ["md5Checksum"] = OmitChecksums ? null : Convert.ToHexString(System.Security.Cryptography.MD5.HashData(pair.Value)).ToLowerInvariant()
                    }).ToArray());
                return Answer(new JsonObject { ["revisions"] = revs });
            }
            string? revision = null;
            if (path.IndexOf("/revisions/", StringComparison.Ordinal) is var at and > 0)
            {
                revision = Uri.UnescapeDataString(path[(at + "/revisions/".Length)..]);
                path = path[..at];
            }
            var id = Uri.UnescapeDataString(path[(path.LastIndexOf('/') + 1)..]);
            if (!Items.TryGetValue(id, out var found)) return Error(HttpStatusCode.NotFound, "notFound");
            if (request.Method == HttpMethod.Get && query["alt"] == "media")
            {
                Interlocked.Increment(ref MediaRequests);
                var content = found.Content;
                if (revision is not null && !found.Revisions.TryGetValue(revision, out content)) return Error(HttpStatusCode.NotFound, "revisionNotFound");
                if (request.Headers.Range is null)
                {
                    Interlocked.Add(ref ContentBytesRead, content!.Length);
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(content.ToArray()) };
                }
                var range = request.Headers.Range.Ranges.Single();
                var from = (int)range.From!.Value;
                if (from >= content!.Length) return new HttpResponseMessage(HttpStatusCode.RequestedRangeNotSatisfiable) { Content = new StringContent("{}") };
                var to = (int)Math.Min(range.To!.Value, content.Length - 1);
                var bytes = content[from..(to + 1)];
                Interlocked.Add(ref ContentBytesRead, bytes.Length);
                var partial = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(bytes) };
                partial.Content.Headers.ContentRange = new ContentRangeHeaderValue(from, to, content.Length);
                return partial;
            }
            if (request.Method == HttpMethod.Get) return Answer(Json(found));
            if (request.Method == HttpMethod.Patch)
            {
                var change = JsonNode.Parse(body!)!;
                if (change["parents"] is not null) return Error(HttpStatusCode.Forbidden, "fieldNotWritable");
                if ((bool?)change["trashed"] == true) { Destructive.Add(found.Id); found.Trashed = true; }
                if ((bool?)change["trashed"] == false) found.Trashed = false;
                if ((string?)change["name"] is { } newName) found.Name = newName;
                if (ParseModified(change) is { } mod) found.Modified = mod;
                if (query["addParents"] is { } to)
                {
                    if (query["removeParents"] != found.Parent) return Error(HttpStatusCode.BadRequest, "badParent");
                    found.Parent = to;
                }
                found.Version++;
                Changes.Add(found.Id);
                return Answer(Json(found));
            }
        }
        throw new InvalidOperationException($"Unexpected request {request.Method} {uri}");
    }
}

internal sealed class GateFakeDokanFileInfo(int processId = 1001) : IDokanFileInfo
{
    public object? Context { get; set; }
    public bool DeletePending { get; set; }
    public bool IsDirectory { get; set; }
    public bool NoCache { get; set; }
    public bool PagingIo { get; set; }
    public int ProcessId { get; } = processId;
    public bool SynchronousIo { get; set; }
    public bool WriteToEndOfFile { get; set; }
    public System.Security.Principal.WindowsIdentity GetRequestor() => throw new NotSupportedException();
    public bool TryResetTimeout(int milliseconds) => true;
}

internal class ForwardingVaultBackend(IVaultBackend inner) : IVaultBackend
{
    protected IVaultBackend Inner => inner;
    public virtual VaultIndex Index => inner.Index;
    public virtual Task<IReadOnlyList<VaultEntry>> ListChildrenAsync(string directory, CancellationToken ct = default) => inner.ListChildrenAsync(directory, ct);
    public virtual Task<IReadOnlyList<VaultEntry>> ListChildrenNowAsync(string directory, CancellationToken ct = default) => inner.ListChildrenNowAsync(directory, ct);
    public virtual Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, ct);
    public virtual Task<VaultReadHandle> OpenReadAsync(string vaultPath, long expectedSize, string? expectedVersion, CancellationToken ct = default) => inner.OpenReadAsync(vaultPath, expectedSize, expectedVersion, ct);
    public virtual Task ReadFileAsync(string vaultPath, Stream destination, CancellationToken ct = default) => inner.ReadFileAsync(vaultPath, destination, ct);
    public virtual Task<int> ReadRangeAsync(string vaultPath, long offset, Memory<byte> destination, CancellationToken ct = default) => inner.ReadRangeAsync(vaultPath, offset, destination, ct);
    public virtual Task PutFileAsync(string vaultPath, Stream plaintext, CancellationToken ct = default) => inner.PutFileAsync(vaultPath, plaintext, ct);
    public virtual Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, ct);
    public virtual Task PutVersionAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) => inner.PutVersionAsync(vaultPath, plaintext, expected, modifiedUtc, ct);
    public virtual Task<VaultEntry?> PutVersionEntryAsync(string vaultPath, Stream plaintext, VaultEntry? expected, DateTime? modifiedUtc, CancellationToken ct = default) => inner.PutVersionEntryAsync(vaultPath, plaintext, expected, modifiedUtc, ct);
    public virtual Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion = null, CancellationToken ct = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, null, ct);
    public virtual Task<VaultEntry?> SetModifiedTimeAsync(string vaultPath, DateTime modifiedUtc, string? expectedVersion, string? expectedObjectId, CancellationToken ct = default) => inner.SetModifiedTimeAsync(vaultPath, modifiedUtc, expectedVersion, expectedObjectId, ct);
    public virtual Task<bool> ReplaceAsync(string source, string target, string expectedVersion, CancellationToken ct = default) => inner.ReplaceAsync(source, target, expectedVersion, ct);
    public virtual Task AddDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.AddDirectoryAsync(vaultPath, ct);
    public virtual Task DeleteAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteAsync(vaultPath, ct);
    public virtual Task<bool> DeleteEmptyDirectoryAsync(string vaultPath, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(vaultPath, ct);
    public virtual Task<bool> DeleteVersionAsync(string vaultPath, string expectedVersion, CancellationToken ct = default) => inner.DeleteVersionAsync(vaultPath, expectedVersion, ct);
    public virtual Task<bool> MoveAsync(string oldPath, string newPath, CancellationToken ct = default) => inner.MoveAsync(oldPath, newPath, ct);
    public virtual Task<bool> CopyAsync(string sourcePath, string destinationPath, CancellationToken ct = default) => inner.CopyAsync(sourcePath, destinationPath, ct);
    public virtual Task<VaultEntry?> CurrentFileAsync(string vaultPath, CancellationToken ct = default) => inner.CurrentFileAsync(vaultPath, ct);
    public virtual Task<bool> CanWriteAsync(CancellationToken ct = default) => inner.CanWriteAsync(ct);
    public virtual void DropIdleReadAhead() => inner.DropIdleReadAhead();
    public virtual Task<IReadOnlyCollection<string>?> ChangedDirectoriesAsync(CancellationToken ct = default) => inner.ChangedDirectoriesAsync(ct);
    public virtual ValueTask DisposeAsync() => inner.DisposeAsync();
}

internal class ForwardingVaultStorage(IVaultStorage inner) : IVaultStorage
{
    protected IVaultStorage Inner => inner;
    public virtual string Location => inner.Location;
    public virtual bool IsRemote => inner.IsRemote;
    public virtual StorageEntry? Find(string path) => inner.Find(path);
    public virtual Task<StorageEntry?> FindAsync(string path, CancellationToken ct = default) => inner.FindAsync(path, ct);
    public virtual IReadOnlyList<StorageEntry> List(string directory) => inner.List(directory);
    public virtual Task<IReadOnlyList<StorageEntry>> ListAsync(string directory, CancellationToken ct = default) => inner.ListAsync(directory, ct);
    public virtual Task<bool> DirectoryExistsAsync(string path, CancellationToken ct = default) => inner.DirectoryExistsAsync(path, ct);
    public virtual byte[] ReadAllBytes(string path) => inner.ReadAllBytes(path);
    public virtual Task<byte[]> ReadAllBytesAsync(string path, CancellationToken ct = default) => inner.ReadAllBytesAsync(path, ct);
    public virtual Task<IStorageReadSession> OpenReadSessionAsync(string path, string? expectedVersion, CancellationToken ct) => inner.OpenReadSessionAsync(path, expectedVersion, ct);
    public virtual Task<MutationResult> MutateAsync(StorageTarget expected, StorageMutation change, CancellationToken ct) => inner.MutateAsync(expected, change, ct);
    public virtual void WriteAllBytes(string path, byte[] content) => inner.WriteAllBytes(path, content);
    public virtual Task WriteAsync(string path, long length, DateTime? modifiedUtc, Func<Stream, Task> write, CancellationToken ct) => inner.WriteAsync(path, length, modifiedUtc, write, ct);
    public virtual void CreateDirectory(string path) => inner.CreateDirectory(path);
    public virtual Task CreateDirectoryAsync(string path, CancellationToken ct = default) => inner.CreateDirectoryAsync(path, ct);
    public virtual void Forget(string path) => inner.Forget(path);
    public virtual void Delete(string path) => inner.Delete(path);
    public virtual Task DeleteAsync(string path, CancellationToken ct = default) => inner.DeleteAsync(path, ct);
    public virtual Task<bool> DeleteEmptyDirectoryAsync(string path, string? allowedFile = null, CancellationToken ct = default) => inner.DeleteEmptyDirectoryAsync(path, allowedFile, ct);
    public virtual void Move(string oldPath, string newPath) => inner.Move(oldPath, newPath);
    public virtual Task<bool> CanWriteAsync(CancellationToken ct = default) => inner.CanWriteAsync(ct);
    public virtual void Dispose() => inner.Dispose();
}

internal static class TestPaths
{
    internal static string FindRepoRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "CryptDrive.slnx"))) return dir.FullName;
        throw new InvalidOperationException("Repository root (CryptDrive.slnx) not found.");
    }

    internal static string FindUiVisualContractPath() =>
        Path.Combine(FindRepoRoot(), "tests", "CryptDrive.Tests", "Fixtures", "ui-visual-contract.json");

    internal static string FindGoldenVectorsPath()
    {
        var envPath = Environment.GetEnvironmentVariable("AIFACTORY_GOLDEN_VECTORS");
        if (envPath is not null)
        {
            Assert.True(!string.IsNullOrWhiteSpace(envPath) && File.Exists(envPath),
                $"AIFACTORY_GOLDEN_VECTORS is set to '{envPath}', but the file does not exist.");
            return envPath;
        }
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "CryptDrive.slnx")))
            {
                var bundled = Path.Combine(dir.FullName, "formal", "golden-vectors.json");
                if (File.Exists(bundled)) return bundled;
                var sibling = Path.Combine(dir.FullName, "..", "ai-factory", "formal", "golden-vectors.json");
                if (File.Exists(sibling)) return Path.GetFullPath(sibling);
                return bundled;
            }
        }
        return Path.Combine(AppContext.BaseDirectory, "formal", "golden-vectors.json");
    }
}
