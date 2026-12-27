namespace Cove.Data.Retention;

/// <param name="SourceInstanceId">The source whose data is held. Null holds everything in the site.</param>
public sealed record LegalHold(Guid Id, Guid? SourceInstanceId);

/// <summary>
/// The legal holds of the site in scope. Purging asks for them inside the transaction that deletes, after taking
/// <see cref="RetentionPurge.HoldLock"/>. Placing a hold must take the same lock, so a hold and a deletion can never miss each other.
/// </summary>
public interface ILegalHoldRegister
{
    /// <summary>False when this release cannot say what is held. Nothing is deleted then.</summary>
    bool Available { get; }
    Task<IReadOnlyList<LegalHold>> ActiveAsync(CancellationToken ct);
}

/// <summary>COVE has no table of legal holds yet, so it cannot know that a record is free to delete.</summary>
public sealed class NoLegalHoldRegister : ILegalHoldRegister
{
    public bool Available => false;
    public Task<IReadOnlyList<LegalHold>> ActiveAsync(CancellationToken ct) => throw new InvalidOperationException("No legal hold register is available.");
}
