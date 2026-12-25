using System.Security.Cryptography;
using System.Text;

namespace StartLine.Domain.Plans;

/// <summary>
/// A private session the runner downloaded to their watch, and what it looked like then. Kept apart from the plan, so a
/// download never changes the plan's version. A coach change to that session says the watch copy is out of date.
/// </summary>
public sealed class WatchExport
{
    private WatchExport()
    {
    }

    public Guid Id { get; private set; }

    public Guid SavedPlanId { get; private set; }

    public Guid SessionId { get; private set; }

    public DateTimeOffset ExportedAt { get; private set; }

    /// <summary>A hash of the session as downloaded: if the session no longer matches it, the watch has an old copy.</summary>
    public string Fingerprint { get; private set; } = "";

    public static WatchExport Record(Guid savedPlanId, PrivateSession session, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(session);
        return new WatchExport { Id = Guid.NewGuid(), SavedPlanId = savedPlanId, SessionId = session.Id, ExportedAt = now, Fingerprint = Of(session) };
    }

    public void Refresh(PrivateSession session, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(session);
        ExportedAt = now;
        Fingerprint = Of(session);
    }

    public bool Matches(PrivateSession session) => Fingerprint == Of(session);

    public static string Of(PrivateSession session)
    {
        ArgumentNullException.ThrowIfNull(session);
        var planned = session.ToPlanned();
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{planned.Date:yyyy-MM-dd}|{planned.Type}|{planned.Title}|{planned.Detail}")))[..32];
    }
}
