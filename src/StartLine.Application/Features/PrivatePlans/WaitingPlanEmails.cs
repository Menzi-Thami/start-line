using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StartLine.Application.Common;
using StartLine.Application.Features.Insights;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.PrivatePlans;

/// <summary>
/// Emails a runner once that a plan made for them is waiting, when its walkthrough comes with an email. It's claimed before
/// it's sent, so it goes once however many instances run; one that couldn't be sent is tried again the next time this runs.
/// Nothing about the runner is logged.
/// </summary>
internal sealed partial class WaitingPlanEmails(IApplicationDbContext db, IEmailSender email, TimeProvider time, ILogger<WaitingPlanEmails> logger)
{
    private static readonly TimeSpan Fresh = TimeSpan.FromDays(7);

    public async Task SendAsync(CancellationToken cancellationToken)
    {
        if (!email.Configured) return;
        var now = time.GetUtcNow();
        var due = await (from plan in db.PreparedPlans.AsNoTracking()
                         join runner in db.Runners.AsNoTracking() on plan.RunnerId equals runner.Id
                         where plan.EmailedAt == null && plan.AcceptedPlanId == null && plan.CreatedAt > now - Fresh
                             && runner.PrivatePrescriptionsEnabled && runner.Email != null && runner.Email != ""
                         select new { Plan = plan, runner.Email }).ToListAsync(cancellationToken);
        foreach (var waiting in due)
        {
            if (PrivatePlanFiles.Walkthrough(waiting.Plan)?.Email is not { } words) continue;
            var row = db.PreparedPlans.Where(p => p.Id == waiting.Plan.Id);
            if (await row.Where(p => p.EmailedAt == null).ExecuteUpdateAsync(p => p.SetProperty(x => x.EmailedAt, now), cancellationToken) == 0) continue;
            try
            {
                await email.SendAsync(Compose(waiting.Email!, words), cancellationToken);
            }
            catch (OperationCanceledException e) when (!cancellationToken.IsCancellationRequested)
            {
                // The mail service was too slow to answer. It may have sent it, so it isn't tried again.
                LogFailed(logger, waiting.Plan.Id, e);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await row.ExecuteUpdateAsync(p => p.SetProperty(x => x.EmailedAt, (DateTimeOffset?)null), cancellationToken);
                LogFailed(logger, waiting.Plan.Id, e);
            }
        }
    }

    internal static EmailMessage Compose(string to, WalkthroughEmail words)
    {
        var body = new StringBuilder();
        var text = new StringBuilder();
        foreach (var part in words.Parts)
        {
            body.Append(part.Title is null ? EmailLayout.Paragraph(part.Text) : EmailLayout.Item(part.Title, part.Text));
            text.Append(part.Title is null ? "" : part.Title + ": ").Append(part.Text).Append("\n\n");
        }

        const string open = EmailLayout.Site + "/?view=home";
        var html = EmailLayout.Wrap(
            preheader: "Open Taperday to see it. Nothing changes until you accept it.",
            kicker: "Your plan",
            title: words.Subject,
            body: body.ToString(),
            buttonText: "See my plan",
            buttonUrl: open,
            footer: "You're getting this because a plan was made for you on Taperday.",
            unsubscribeUrl: null);
        return new(to, words.Subject, html, text.Append("See my plan: ").Append(open).Append('\n').ToString());
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "The email for waiting plan {PreparedPlanId} couldn't be sent")]
    private static partial void LogFailed(ILogger logger, Guid preparedPlanId, Exception exception);
}
