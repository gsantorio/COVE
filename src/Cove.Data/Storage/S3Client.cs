using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;

namespace Cove.Data.Storage;

/// <summary>
/// The four S3 calls COVE needs (put, get, delete, bucket check), signed with AWS Signature Version 4 and addressed
/// path-style so it works with S3-compatible private stores. Payloads are always signed: the caller supplies the SHA-256.
/// </summary>
public sealed class S3Client : IDisposable
{
    private readonly HttpClient _http;
    private readonly Uri _endpoint;
    private readonly string _bucket, _accessKey, _secretKey, _region;
    private readonly TimeProvider _clock;

    public S3Client(string endpoint, string bucket, string accessKey, string secretKey, string region = "us-east-1", HttpMessageHandler? handler = null, TimeProvider? clock = null)
    {
        _endpoint = new Uri(endpoint.TrimEnd('/') + "/");
        if (_endpoint.Scheme is not ("https" or "http")) throw new ArgumentException("The S3 endpoint must be an http or https URL.", nameof(endpoint));
        if (bucket.Length is < 3 or > 63 || !bucket.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c is '-' or '.')) throw new ArgumentException("Invalid bucket name.", nameof(bucket));
        (_bucket, _accessKey, _secretKey, _region) = (bucket, accessKey, secretKey, region);
        _clock = clock ?? TimeProvider.System;
        _http = new HttpClient(handler ?? new SocketsHttpHandler { AllowAutoRedirect = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        _http.Timeout = TimeSpan.FromMinutes(5);
    }

    public static S3Client FromFiles(string endpoint, string bucket, string? accessKeyFile, string? secretKeyFile, string? region, HttpMessageHandler? handler = null)
    {
        if (string.IsNullOrWhiteSpace(accessKeyFile) || string.IsNullOrWhiteSpace(secretKeyFile)) throw new InvalidOperationException("Cove:EvidenceStore:S3AccessKeyFile and S3SecretKeyFile are required for the S3 store.");
        return new S3Client(endpoint, bucket, File.ReadAllText(accessKeyFile).Trim(), File.ReadAllText(secretKeyFile).Trim(), string.IsNullOrWhiteSpace(region) ? "us-east-1" : region, handler);
    }

    /// <param name="key">Server-generated key made of lowercase hex, letters, digits, '-', '.', '_' and '/' only.</param>
    public async Task PutAsync(string key, Stream content, long length, string sha256Hex, CancellationToken ct)
    {
        using var request = Create(HttpMethod.Put, key, sha256Hex);
        request.Content = new StreamContent(content);
        request.Content.Headers.ContentLength = length;
        using var response = await _http.SendAsync(Sign(request, sha256Hex), ct);
        await EnsureAsync(response, "put", ct);
    }

    /// <summary>The object, or null when it does not exist. The caller disposes the stream.</summary>
    public async Task<Stream?> GetAsync(string key, CancellationToken ct)
    {
        using var request = Create(HttpMethod.Get, key, EmptyHash);
        var response = await _http.SendAsync(Sign(request, EmptyHash), HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) { response.Dispose(); return null; }
        try { await EnsureAsync(response, "get", ct); }
        catch { response.Dispose(); throw; }
        return new ResponseStream(await response.Content.ReadAsStreamAsync(ct), response);
    }

    public async Task DeleteAsync(string key, CancellationToken ct)
    {
        using var request = Create(HttpMethod.Delete, key, EmptyHash);
        using var response = await _http.SendAsync(Sign(request, EmptyHash), ct);
        if (response.StatusCode != HttpStatusCode.NotFound) await EnsureAsync(response, "delete", ct);
    }

    public async Task<bool> BucketExistsAsync(CancellationToken ct)
    {
        try
        {
            using var request = Create(HttpMethod.Head, "", EmptyHash);
            using var response = await _http.SendAsync(Sign(request, EmptyHash), ct);
            return response.IsSuccessStatusCode;
        }
        catch (HttpRequestException) { return false; }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { return false; }
    }

    public void Dispose() => _http.Dispose();

    private const string EmptyHash = "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855";

    private HttpRequestMessage Create(HttpMethod method, string key, string payloadHash)
    {
        if (key.Length > 0 && (key.StartsWith('/') || key.Contains("..", StringComparison.Ordinal) || !key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '.' or '_' or '/')))
            throw new ArgumentException("Invalid object key.", nameof(key));
        var request = new HttpRequestMessage(method, new Uri(_endpoint, key.Length == 0 ? _bucket : _bucket + "/" + key));
        request.Headers.TryAddWithoutValidation("x-amz-content-sha256", payloadHash);
        return request;
    }

    private HttpRequestMessage Sign(HttpRequestMessage request, string payloadHash)
    {
        var now = _clock.GetUtcNow().UtcDateTime;
        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var day = now.ToString("yyyyMMdd", CultureInfo.InvariantCulture);
        request.Headers.TryAddWithoutValidation("x-amz-date", stamp);
        var uri = request.RequestUri!;
        var host = uri.IsDefaultPort ? uri.Host : uri.Host + ":" + uri.Port.ToString(CultureInfo.InvariantCulture);
        request.Headers.Host = host;
        // Keys are restricted to unreserved characters and '/', so the path needs no further encoding.
        var canonical = string.Join('\n', request.Method.Method, uri.AbsolutePath, "", "host:" + host, "x-amz-content-sha256:" + payloadHash, "x-amz-date:" + stamp, "", SignedHeaders, payloadHash);
        var scope = $"{day}/{_region}/s3/aws4_request";
        var toSign = string.Join('\n', "AWS4-HMAC-SHA256", stamp, scope, Hex(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))));
        var key = Hmac(Hmac(Hmac(Hmac(Encoding.UTF8.GetBytes("AWS4" + _secretKey), day), _region), "s3"), "aws4_request");
        request.Headers.TryAddWithoutValidation("Authorization", $"AWS4-HMAC-SHA256 Credential={_accessKey}/{scope}, SignedHeaders={SignedHeaders}, Signature={Hex(Hmac(key, toSign))}");
        return request;
    }

    private const string SignedHeaders = "host;x-amz-content-sha256;x-amz-date";
    private static byte[] Hmac(byte[] key, string data) => HMACSHA256.HashData(key, Encoding.UTF8.GetBytes(data));
    private static string Hex(byte[] bytes) => Convert.ToHexStringLower(bytes);

    /// <summary>Fails with the status and the store's error code only; response bodies and credentials are never put in the message.</summary>
    private static async Task EnsureAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode) return;
        var body = response.Content is null ? "" : await response.Content.ReadAsStringAsync(ct);
        var start = body.IndexOf("<Code>", StringComparison.Ordinal);
        var end = start < 0 ? -1 : body.IndexOf("</Code>", start, StringComparison.Ordinal);
        var code = end > start && end - start - 6 <= 64 ? body[(start + 6)..end] : "";
        throw new IOException($"Object store {operation} failed: {(int)response.StatusCode} {code}".TrimEnd());
    }

    private sealed class ResponseStream(Stream inner, HttpResponseMessage response) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        protected override void Dispose(bool disposing)
        {
            if (disposing) { inner.Dispose(); response.Dispose(); }
            base.Dispose(disposing);
        }
    }
}

/// <summary>
/// Evidence staging in a private S3-compatible bucket, so any replica can read what another accepted. Incoming bytes are
/// spooled to a private local temporary file first, because the signed upload needs the length and hash up front.
/// </summary>
public sealed class S3EvidenceStore(S3Client client, string? spoolDirectory = null) : IEvidenceStore
{
    private readonly string _spool = spoolDirectory ?? Path.GetTempPath();

    public async Task<StagedObject> StageAsync(Guid siteId, Stream content, long maxBytes, CancellationToken ct)
    {
        var reference = Guid.CreateVersion7().ToString("N");
        var path = Path.Combine(_spool, "cove-spool-" + reference);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.ReadWrite, Share = FileShare.None, Options = FileOptions.DeleteOnClose | FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        await using var file = new FileStream(path, options);
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await content.ReadAsync(buffer, ct)) > 0)
        {
            total += read;
            if (total > maxBytes) throw new UploadTooLargeException(maxBytes);
            sha.AppendData(buffer, 0, read);
            await file.WriteAsync(buffer.AsMemory(0, read), ct);
        }
        var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
        file.Position = 0;
        await client.PutAsync(KeyFor(siteId, reference), file, total, hash, ct);
        return new StagedObject(reference, hash, total);
    }

    public async Task<Stream> OpenStagedAsync(Guid siteId, string reference, CancellationToken ct) =>
        await client.GetAsync(KeyFor(siteId, reference), ct) ?? throw new FileNotFoundException("The staged object no longer exists.");

    public Task PurgeStagedAsync(Guid siteId, string reference, CancellationToken ct) => client.DeleteAsync(KeyFor(siteId, reference), ct);

    public Task<bool> IsAvailableAsync(CancellationToken ct) => client.BucketExistsAsync(ct);

    private static string KeyFor(Guid siteId, string reference)
    {
        if (reference.Length != 32 || !reference.All(Uri.IsHexDigit)) throw new ArgumentException("Invalid staged object reference.", nameof(reference));
        return $"transient/{siteId:N}/{reference}";
    }
}
