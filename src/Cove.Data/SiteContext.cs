namespace Cove.Data;

/// <summary>
/// The security boundary of the current unit of work. Set by the API from the authenticated principal's
/// memberships, or by a worker from the job it claimed. Never set from a client-supplied site ID.
/// </summary>
public interface ISiteContext
{
    Guid? SiteId { get; }
    string Actor { get; }
    string ActorKind { get; }
}

public sealed class SiteContext : ISiteContext
{
    public Guid? SiteId { get; private set; }
    public string Actor { get; private set; } = "system";
    public string ActorKind { get; private set; } = "system";

    public void Set(Guid? siteId, string actor, string actorKind)
    {
        SiteId = siteId;
        Actor = actor;
        ActorKind = actorKind;
    }
}
