using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using CryptDrive.Google;
using Xunit;

namespace CryptDrive.Tests;

public sealed class DriveApiTests
{
    /// <summary>
    /// Google's resumable upload, faked: it keeps what each chunk sends, and can drop a connection, keep only part of
    /// a chunk, or answer "busy", as a real network and Google sometimes do.
    /// </summary>
    private sealed class FakeDrive : HttpMessageHandler
    {
        public MemoryStream Received { get; } = new();
        public long Total;
        public int Puts;
        /// <summary>Called for each chunk with its number; returns what to do with it.</summary>
        public Func<int, string> Behaviour = _ => "ok";
        public int BusyAnswers;
        public int Requests;

        private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
            new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

        private HttpResponseMessage Partial()
        {
            var answer = new HttpResponseMessage((HttpStatusCode)308);
            if (Received.Length > 0) answer.Headers.TryAddWithoutValidation("Range", $"bytes=0-{Received.Length - 1}");
            return answer;
        }

        private HttpResponseMessage Done() => Json($$"""{"id":"file1","name":"x.c9r","mimeType":"application/octet-stream","size":"{{Received.Length}}","modifiedTime":"2026-10-27T00:00:00.000Z","parents":["folder"]}""");

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            if (BusyAnswers > 0) { BusyAnswers--; return Json("""{"error":{"message":"Rate Limit Exceeded"}}""", HttpStatusCode.TooManyRequests); }
            var url = request.RequestUri!.ToString();
            if (url.Contains("uploadType=multipart"))
            {
                // The metadata part, then the file's bytes.
                var parts = (MultipartContent)request.Content!;
                Received.Write(await parts.Last().ReadAsByteArrayAsync(cancellationToken));
                return Done();
            }
            if (url.Contains("uploadType=resumable"))
            {
                Total = long.Parse(request.Headers.GetValues("X-Upload-Content-Length").Single());
                var start = new HttpResponseMessage(HttpStatusCode.OK);
                start.Headers.Location = new Uri("https://fake.example/session");
                return start;
            }
            if (url.StartsWith("https://fake.example/session", StringComparison.Ordinal))
            {
                var range = request.Content!.Headers.ContentRange!;
                var body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
                if (range.From is null) return Received.Length == Total ? Done() : Partial(); // "how much do you have?"
                if (range.From != Received.Length) throw new InvalidOperationException($"sent from {range.From}, but {Received.Length} were received");
                var behaviour = Behaviour(Puts++);
                if (behaviour == "drop-half") { Received.Write(body, 0, body.Length / 2); throw new HttpRequestException("connection dropped"); }
                if (behaviour == "keep-third") { Received.Write(body, 0, body.Length / 3); return Partial(); }
                Received.Write(body);
                if (behaviour == "drop-after") throw new HttpRequestException("connection dropped after the data");
                return Received.Length == Total ? Done() : Partial();
            }
            if (url.Contains("/files?q="))
                return Json("""{"files":[{"id":"a","name":"one","mimeType":"application/vnd.google-apps.folder","parents":["p"]}]}""");
            throw new InvalidOperationException("Unexpected request " + url);
        }
    }

    private static DriveApi Api(FakeDrive fake) => new(_ => Task.FromResult("token"), fake) { RetryDelay = TimeSpan.FromMilliseconds(1), ChunkSize = 8 * 1024 * 1024 };

    private static async Task<byte[]> Upload(FakeDrive fake, int size)
    {
        var data = RandomNumberGenerator.GetBytes(size);
        var item = await Api(fake).UploadAsync("folder", "x.c9r", data.Length, null, async stream =>
        {
            // Written in odd pieces, as the encryption writes.
            for (var offset = 0; offset < data.Length; offset += 100_003)
                await stream.WriteAsync(data.AsMemory(offset, Math.Min(100_003, data.Length - offset)));
        }, CancellationToken.None);
        Assert.Equal(data.Length, item.Size);
        return data;
    }

    [Theory]
    [InlineData("drop-half")]   // the connection drops halfway through a chunk
    [InlineData("keep-third")]  // Google keeps only part of a chunk
    [InlineData("drop-after")]  // the connection drops after the data arrived
    public async Task AnInterruptedChunkIsSentOnFromWhereGoogleGot(string trouble)
    {
        var fake = new FakeDrive { Behaviour = chunk => chunk == 1 ? trouble : "ok" };
        var data = await Upload(fake, 20 * 1024 * 1024 + 12345);
        Assert.Equal(data, fake.Received.ToArray());
    }

    [Fact]
    public async Task TheLastChunkDroppedAfterItArrivedEndsTheUpload()
    {
        var fake = new FakeDrive { Behaviour = chunk => chunk == 2 ? "drop-after" : "ok" };
        var data = await Upload(fake, 17 * 1024 * 1024);
        Assert.Equal(data, fake.Received.ToArray());
    }

    [Fact]
    public async Task ASmallFileGoesUpInOneRequest()
    {
        var fake = new FakeDrive();
        var data = await Upload(fake, 300_000);
        Assert.Equal(data, fake.Received.ToArray());
        Assert.Equal(1, fake.Requests);
    }

    [Fact]
    public async Task BusyAnswersAreTriedAgain()
    {
        var fake = new FakeDrive { BusyAnswers = 3 };
        var items = await Api(fake).ListAsync("p", CancellationToken.None);
        Assert.Equal("one", Assert.Single(items).Name);
        Assert.Equal(4, fake.Requests);
    }

    /// <summary>Answers every request with the same error.</summary>
    private sealed class Refusing(HttpStatusCode status, string reason) : HttpMessageHandler
    {
        public int Requests;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(status)
            {
                Content = new StringContent($$$"""{"error":{"code":{{{(int)status}}},"message":"Limit","errors":[{"reason":"{{{reason}}}"}]}}""", Encoding.UTF8, "application/json")
            });
        }
    }

    [Theory]
    [InlineData("uploadLimitExceeded", "アップロード上限")]
    [InlineData("storageQuotaExceeded", "容量がいっぱい")]
    public async Task DrivesLimitsAreSaidInJapaneseAndNotTriedAgain(string reason, string said)
    {
        var refusing = new Refusing(HttpStatusCode.Forbidden, reason);
        var api = new DriveApi(_ => Task.FromResult("token"), refusing) { RetryDelay = TimeSpan.FromMilliseconds(1) };
        var error = await Assert.ThrowsAsync<DriveLimitException>(() => api.ListAsync("p", CancellationToken.None));
        Assert.Contains(said, error.Message);
        Assert.Equal(1, refusing.Requests);
    }

    [Fact]
    public async Task AnUploadOfAnotherSizeThanAnnouncedFails()
    {
        var fake = new FakeDrive();
        await Assert.ThrowsAsync<IOException>(() => Api(fake).UploadAsync("folder", "x.c9r", 1000, null,
            stream => stream.WriteAsync(new byte[999]).AsTask(), CancellationToken.None));
    }

    [Fact]
    public async Task UploadAsync_with_existingFileId_sends_small_PATCH_without_parents()
    {
        var drive = new MemoryDrive();
        var original = drive.Add(MemoryDrive.RootId, "doc.c9r", false, "before"u8.ToArray());
        var firstHead = original.Head;
        string? seenMeta = null;
        HttpMethod? seenMethod = null;
        var dropFirstResponse = true;
        drive.Intercept = (request, id, body) =>
        {
            if (!request.RequestUri!.AbsolutePath.StartsWith("/upload/", StringComparison.Ordinal)) return null;
            seenMethod = request.Method;
            seenMeta = body;
            Assert.Equal(original.Id, id);
            if (!dropFirstResponse) return null;
            dropFirstResponse = false;
            // Simulate response lost AFTER Drive already applied the PATCH: next lookup finds it landed.
            drive.Overwrite(original.Id, "after!"u8.ToArray());
            return MemoryDrive.Dropped();
        };

        var api = drive.Api();
        var updated = await api.UploadAsync(MemoryDrive.RootId, "doc.c9r", 6, DateTime.UtcNow,
            stream => stream.WriteAsync("after!"u8.ToArray()).AsTask(), CancellationToken.None, existingFileId: original.Id);

        Assert.Equal(HttpMethod.Patch, seenMethod);
        Assert.NotNull(seenMeta);
        Assert.DoesNotContain("\"parents\"", seenMeta, StringComparison.Ordinal);
        Assert.DoesNotContain("\"name\"", seenMeta, StringComparison.Ordinal);
        Assert.Equal(original.Id, updated.Id);
        Assert.NotEqual(firstHead, updated.HeadRevisionId);
        Assert.Single(drive.Children(MemoryDrive.RootId));
        Assert.True(original.Revisions.Count >= 2);
    }

    [Fact]
    public async Task UploadAsync_with_existingFileId_resumable_PATCH_cancel_leaves_existing_intact()
    {
        var drive = new MemoryDrive();
        var before = RandomNumberGenerator.GetBytes(256);
        var original = drive.Add(MemoryDrive.RootId, "movie.c9r", false, before);
        var originalHead = original.Head;
        var api = drive.Api();
        var bigLength = DriveApi.SmallUpload + 64 * 1024L;
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => api.UploadAsync(MemoryDrive.RootId, "movie.c9r", bigLength, null, async stream =>
        {
            await stream.WriteAsync(new byte[1024 * 1024], cts.Token);
            cts.Cancel();
            await stream.WriteAsync(new byte[1024 * 1024], cts.Token);
        }, cts.Token, existingFileId: original.Id));

        // Cancelled resumable PATCH must leave existing file content and head revision completely untouched.
        Assert.Equal(before, original.Content);
        Assert.Equal(originalHead, original.Head);
        Assert.Equal(1, drive.CancelledUploads);
        Assert.Empty(drive.PermanentDeletes);

        // Completing a resumable PATCH updates content and advances headRevisionId while keeping prior revision.
        var replacement = RandomNumberGenerator.GetBytes((int)bigLength);
        var done = await api.UploadAsync(MemoryDrive.RootId, "movie.c9r", replacement.Length, null,
            stream => stream.WriteAsync(replacement).AsTask(), CancellationToken.None, existingFileId: original.Id);

        Assert.Equal(original.Id, done.Id);
        Assert.Equal(replacement, original.Content);
        Assert.NotEqual(originalHead, done.HeadRevisionId);
        Assert.Equal(2, original.Revisions.Count);
        Assert.Equal(before, original.Revisions[originalHead!]);
    }

    [Fact]
    public async Task DriveApi_sets_HTTP2_on_explicit_requests_uses_16MiB_chunks_and_updates_modifiedTime()
    {
        Assert.Equal(16 * 1024 * 1024, DriveApi.UploadChunk);

        var drive = new MemoryDrive();
        var item = drive.Add(MemoryDrive.RootId, "meta.c9r", false, "hello"u8.ToArray());
        var seenVersions = new List<(HttpMethod Method, Version Version, HttpVersionPolicy Policy)>();
        drive.Intercept = (request, _, _) =>
        {
            seenVersions.Add((request.Method, request.Version, request.VersionPolicy));
            return null;
        };

        var api = drive.Api();
        var fetched = await api.GetAsync(item.Id, CancellationToken.None);
        Assert.NotNull(fetched);

        var targetUtc = new DateTime(2024, 5, 15, 12, 34, 56, 789, DateTimeKind.Utc);
        var updated = await api.SetModifiedTimeAsync(item.Id, targetUtc, CancellationToken.None);
        Assert.Equal(targetUtc, updated.ModifiedUtc);
        Assert.Equal(targetUtc, item.Modified);

        Assert.True(seenVersions.Count >= 2);
        Assert.All(seenVersions, v =>
        {
            Assert.Equal(HttpVersion.Version20, v.Version);
            Assert.Equal(HttpVersionPolicy.RequestVersionOrLower, v.Policy);
        });
    }
}
