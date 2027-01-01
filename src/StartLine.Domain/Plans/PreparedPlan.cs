using System.Security.Cryptography;
using System.Text;
using StartLine.Domain.Common;

namespace StartLine.Domain.Plans;

/// <summary>
/// A private plan made for one runner, waiting in their account with a walkthrough that explains it. It changes nothing by
/// itself: they look at it, choose their days and accept it, or leave it. One at most for each runner.
/// </summary>
public sealed class PreparedPlan
{
    public const int MaxJsonLength = 512 * 1024;

    private PreparedPlan() { }
    public Guid Id { get; private set; }
    public Guid RunnerId { get; private set; }

    /// <summary>The same private import file a runner could choose themselves, as JSON.</summary>
    public string Plan { get; private set; } = "";

    /// <summary>The greeting and pages they see first, as JSON.</summary>
    public string Walkthrough { get; private set; } = "";
    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>The plan it became once they accepted it. The walkthrough can still be watched afterwards.</summary>
    public Guid? AcceptedPlanId { get; private set; }

    /// <summary>When the email that says it's waiting went out, if its walkthrough comes with one.</summary>
    public DateTimeOffset? EmailedAt { get; private set; }

    /// <summary>Changes with the plan, so one that was corrected while it was open is looked at again before it's accepted.</summary>
    public string PlanVersion => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Plan)));

    public static PreparedPlan Create(Guid runnerId, string plan, string walkthrough, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(plan) || string.IsNullOrWhiteSpace(walkthrough) || plan.Length > MaxJsonLength || walkthrough.Length > MaxJsonLength)
            throw new DomainException("A prepared plan needs its plan and its walkthrough.");
        return new() { Id = Guid.NewGuid(), RunnerId = runnerId, Plan = plan, Walkthrough = walkthrough, CreatedAt = now };
    }

    public void Accept(Guid planId) => AcceptedPlanId = planId;
}
