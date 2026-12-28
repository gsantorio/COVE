using System.Security.Cryptography;
using Cove.Domain.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.Data.Storage;

/// <summary>A complete file in the database.</summary>
public sealed record StoredFileInfo(string Reference, string Sha256, long Length);

/// <summary>
/// Files as rows of COVE's own database, under the site policy like every other row. A file is written and read in pieces of 1 MiB, each with a
/// short use of a connection: no file is in memory as a whole, and a slow sender holds neither a connection nor a transaction. The digest and the length
/// come last, so a file that was cut off cannot be opened. If the process ends in the middle, its pieces stay behind until
/// <see cref="Retention.RetentionPurge.LeftoverFilesAsync"/> removes them.
/// </summary>
public sealed class DatabaseFiles(IServiceScopeFactory scopes, TimeProvider clock)
{
    public const int PieceBytes = 1 << 20;

    public async Task<StoredFileInfo> SaveAsync(Guid siteId, string area, string reference, Stream content, long maxBytes, CancellationToken ct, string? expectedSha256 = null)
    {
        var id = IdOf(reference);
        await using var scope = Scope(scopes, siteId, out var db);
        db.StoredFiles.Add(new StoredFile { Id = id, Area = area, CreatedAt = clock.GetUtcNow() });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[PieceBytes];
            long total = 0;
            var number = 0;
            for (; ; number++)
            {
                var read = await content.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, ct);
                if (read == 0) break;
                total += read;
                if (total > maxBytes) throw new UploadTooLargeException(maxBytes);
                sha.AppendData(buffer, 0, read);
                var piece = read == buffer.Length ? buffer : buffer[..read];
                await db.Database.ExecuteSqlAsync($"""INSERT INTO "StoredFilePieces" ("SiteId", "FileId", "Number", "Content") VALUES ({siteId}, {id}, {number}, {piece})""", ct);
                if (read < buffer.Length) { number++; break; }
            }
            var hash = Convert.ToHexStringLower(sha.GetHashAndReset());
            if (expectedSha256 is not null && !string.Equals(hash, expectedSha256, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The content does not have the recorded digest.");
            // Complete only with every piece: when a standby took over meanwhile, the last ones before that may not have reached it.
            if (await db.StoredFiles.Where(f => f.Id == id && db.StoredFilePieces.Count(p => p.FileId == id) == number && db.StoredFilePieces.Where(p => p.FileId == id).Sum(p => (long)p.Content.Length) == total)
                .ExecuteUpdateAsync(u => u.SetProperty(f => f.Sha256, hash).SetProperty(f => f.Length, total), ct) != 1)
                throw new IOException("The stored file, or a part of it, was lost while it was written.");
            return new StoredFileInfo(reference, hash, total);
        }
        catch
        {
            // The reason it failed matters more than a remainder that nothing refers to.
            try { await DeleteAsync(siteId, area, reference, CancellationToken.None); } catch (Exception) { }
            throw;
        }
    }

    /// <summary>The file, or null when it is not there, not complete, or belongs to another site.</summary>
    public async Task<StoredFileInfo?> FindAsync(Guid siteId, string area, string reference, CancellationToken ct)
    {
        var id = IdOf(reference);
        await using var scope = Scope(scopes, siteId, out var db);
        var file = await db.StoredFiles.AsNoTracking().FirstOrDefaultAsync(f => f.Id == id && f.Area == area && f.Sha256 != null, ct);
        return file is null ? null : new StoredFileInfo(reference, file.Sha256!, file.Length!.Value);
    }

    /// <summary>Reads piece by piece. Fails, instead of ending early, when the file is removed meanwhile.</summary>
    public Stream Open(Guid siteId, StoredFileInfo file) => new PieceStream(scopes, siteId, IdOf(file.Reference), file.Length);

    /// <summary>Removes the file with all its pieces, complete or not.</summary>
    public async Task DeleteAsync(Guid siteId, string area, string reference, CancellationToken ct)
    {
        var id = IdOf(reference);
        await using var scope = Scope(scopes, siteId, out var db);
        await db.StoredFiles.Where(f => f.Id == id && f.Area == area).ExecuteDeleteAsync(ct);
    }

    /// <summary>One question without a retry: a health probe has to answer at once, also when the database does not.</summary>
    public async Task<bool> IsAvailableAsync(CancellationToken ct)
    {
        try
        {
            return await scopes.AskAsync(DatabaseVersion.Limit, async (db, token) =>
            {
                await db.Database.GetService<IRelationalConnection>().OpenAsync(token); // db.Database.OpenConnectionAsync would try again and again
                await using var command = db.Database.GetDbConnection().CreateCommand();
                command.CommandText = """SELECT count(*) FROM (SELECT 1 FROM "StoredFiles" LIMIT 1) AS f""";
                await command.ExecuteScalarAsync(token);
                return true;
            }, ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return false; }
    }

    private static Guid IdOf(string reference) => Guid.TryParseExact(reference, "N", out var id) ? id : throw new ArgumentException("Invalid file reference.", nameof(reference));

    private static AsyncServiceScope Scope(IServiceScopeFactory scopes, Guid? siteId, out CoveDbContext db)
    {
        var scope = scopes.CreateAsyncScope();
        scope.ServiceProvider.GetRequiredService<SiteContext>().Set(siteId, "files", "system");
        db = scope.ServiceProvider.GetRequiredService<CoveDbContext>();
        return scope;
    }

    private sealed class PieceStream(IServiceScopeFactory scopes, Guid siteId, Guid id, long length) : Stream
    {
        private byte[] _piece = [];
        private int _at, _next;
        private long _fetched;

        private bool NeedsPiece => _at == _piece.Length && _fetched < length;

        private static IQueryable<byte[]> Piece(CoveDbContext db, Guid id, int number) => db.StoredFilePieces.Where(p => p.FileId == id && p.Number == number).Select(p => p.Content);

        private void Take(byte[]? piece)
        {
            if (piece is not { Length: > 0 } || _fetched + piece.Length > length) throw new IOException("The stored file is no longer complete.");
            (_piece, _at) = (piece, 0);
            _fetched += piece.Length;
            _next++;
        }

        private int Give(Span<byte> to)
        {
            var count = Math.Min(to.Length, _piece.Length - _at);
            _piece.AsSpan(_at, count).CopyTo(to);
            _at += count;
            return count;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (NeedsPiece && buffer.Length > 0)
            {
                await using var scope = Scope(scopes, siteId, out var db);
                Take(await Piece(db, id, _next).FirstOrDefaultAsync(cancellationToken));
            }
            return Give(buffer.Span);
        }

        public override int Read(Span<byte> buffer)
        {
            if (NeedsPiece && buffer.Length > 0)
            {
                using var scope = Scope(scopes, siteId, out var db);
                Take(Piece(db, id, _next).FirstOrDefault());
            }
            return Give(buffer);
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}

/// <summary>Uploads waiting to be read, as rows of COVE's own database, so the worker of any machine can read what another machine accepted.</summary>
public sealed class DatabaseEvidenceStore(DatabaseFiles files) : IEvidenceStore
{
    public async Task<StagedObject> StageAsync(Guid siteId, Stream content, long maxBytes, CancellationToken ct)
    {
        var saved = await files.SaveAsync(siteId, StoredFile.Staged, Guid.CreateVersion7().ToString("N"), content, maxBytes, ct);
        return new StagedObject(saved.Reference, saved.Sha256, saved.Length);
    }

    public async Task<Stream> OpenStagedAsync(Guid siteId, string reference, CancellationToken ct) =>
        files.Open(siteId, await files.FindAsync(siteId, StoredFile.Staged, reference, ct) ?? throw new FileNotFoundException("The staged object no longer exists."));

    public Task PurgeStagedAsync(Guid siteId, string reference, CancellationToken ct) => files.DeleteAsync(siteId, StoredFile.Staged, reference, ct);

    public Task<bool> IsAvailableAsync(CancellationToken ct) => files.IsAvailableAsync(ct);
}
