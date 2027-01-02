using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Domain.Common;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.PrivatePlans;

/// <summary>The little animation a page plays.</summary>
public enum WalkthroughScene
{
    Hello,
    Program,
    Reasons,
    Easy,
    LongRun,
    Strong,
    Goal,
    TimeTrial,
    Hills,
    Rest,
    Race,
}

public sealed record WalkthroughFact(string Label, string Value);
public sealed record WalkthroughPage(WalkthroughScene Scene, string Title, IReadOnlyList<string> Lines, IReadOnlyList<WalkthroughFact>? Facts = null);

/// <summary>One piece of the email: a plain paragraph, or a titled point.</summary>
public sealed record WalkthroughEmailPart(string Text, string? Title = null);
public sealed record WalkthroughEmail(string Subject, IReadOnlyList<WalkthroughEmailPart> Parts);

/// <param name="Greeting">The one line that says the plan is there: on Home, and on the phone of a runner who turned notifications on.</param>
/// <param name="Email">Sent once to the runner when the plan is ready, if there is one.</param>
public sealed record PlanWalkthrough(string Greeting, IReadOnlyList<WalkthroughPage> Pages, WalkthroughEmail? Email = null)
{
    public const int MaxGreeting = 90;
    public const int MaxPages = 16;

    /// <summary>Short enough to read on a phone while the animation plays.</summary>
    public void Validate()
    {
        static bool Text(string? value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max;
        if (!Text(Greeting, MaxGreeting) || Pages is not { Count: > 0 and <= MaxPages }
            || Pages.Any(p => p is null || !Enum.IsDefined(p.Scene) || !Text(p.Title, 60)
                || p.Lines is not { Count: > 0 and <= 4 } || p.Lines.Any(l => !Text(l, 220))
                || p.Facts is { } facts && (facts.Count > 4 || facts.Any(f => f is null || !Text(f.Label, 24) || !Text(f.Value, 40)))))
            throw new DomainException($"A walkthrough has a short greeting and 1 to {MaxPages} pages, each with a title, up to four short lines and up to four facts.");
        if (Email is { } email && (!Text(email.Subject, 90) || email.Parts is not { Count: > 0 and <= 20 }
            || email.Parts.Any(p => p is null || !Text(p.Text, 600) || p.Title is { } title && !Text(title, 90))))
            throw new DomainException("A walkthrough's email has a short subject and 1 to 20 short parts.");
    }
}

/// <summary>The one strict reader for private plan files and their walkthroughs.</summary>
public static class PrivatePlanFiles
{
    public static JsonSerializerOptions Strict { get; } = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 16,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) },
    };

    internal static PrivateImportRequest? Plan(PreparedPlan prepared)
    {
        try { return JsonSerializer.Deserialize<PrivateImportRequest>(prepared.Plan, Strict); }
        catch (JsonException) { return null; }
    }

    internal static PlanWalkthrough? Walkthrough(PreparedPlan prepared)
    {
        try
        {
            var walkthrough = JsonSerializer.Deserialize<PlanWalkthrough>(prepared.Walkthrough, Strict);
            walkthrough?.Validate();
            return walkthrough;
        }
        catch (Exception e) when (e is JsonException or DomainException) { return null; }
    }
}

/// <param name="RaceKm">The distance of the race in this week, if there is one.</param>
public sealed record WalkthroughWeek(double Km, double? RaceKm);
/// <param name="Weeks">The plan's weeks as made, for the picture of it: also once it's accepted, or when it can't be opened right now.</param>
public sealed record PreparedPlanDto(Guid Id, string Greeting, IReadOnlyList<WalkthroughPage> Pages, IReadOnlyList<WalkthroughWeek> Weeks, bool Accepted);
public sealed record GetPreparedPlanQuery : IRequest<PreparedPlanDto?>;
public sealed record PreviewPreparedPlanCommand(Guid Id, PrivateDays? Days) : IRequest<PrivateImportPreviewDto>;
public sealed record PreviewPreparedPlanRequest(PrivateDays? Days = null);

internal sealed partial class GetPreparedPlanHandler(IApplicationDbContext db, CurrentRunner current, ILogger<GetPreparedPlanHandler> logger)
    : IRequestHandler<GetPreparedPlanQuery, PreparedPlanDto?>
{
    public async Task<PreparedPlanDto?> Handle(GetPreparedPlanQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireConsentedAsync(cancellationToken);
        if (!runner.PrivatePrescriptionsEnabled) return null;
        var prepared = await db.PreparedPlans.AsNoTracking().SingleOrDefaultAsync(p => p.RunnerId == runner.Id, cancellationToken);
        if (prepared is null) return null;
        if (PrivatePlanFiles.Walkthrough(prepared) is not { } walkthrough)
        {
            LogUnreadable(logger, prepared.Id);
            return null;
        }

        return new(prepared.Id, walkthrough.Greeting, walkthrough.Pages, Weeks(prepared), prepared.AcceptedPlanId is not null);
    }

    private static List<WalkthroughWeek> Weeks(PreparedPlan prepared) =>
        [.. (PrivatePlanFiles.Plan(prepared)?.Prescription?.Sessions ?? []).Where(s => s is { Steps: not null } && s.Type != SessionType.Strength)
            .GroupBy(s => s.Date.AddDays(-(((int)s.Date.DayOfWeek + 6) % 7))).OrderBy(w => w.Key)
            .Select(w => new WalkthroughWeek(Math.Round(w.Sum(s => s.DistanceKm), 1),
                w.Where(s => s.Event == true || s.Type == SessionType.Race).Select(s => (double?)Math.Round(s.DistanceKm, 1)).Max()))];

    [LoggerMessage(Level = LogLevel.Error, Message = "The walkthrough of prepared plan {PreparedPlanId} can't be read, so it isn't shown")]
    private static partial void LogUnreadable(ILogger logger, Guid preparedPlanId);
}

/// <summary>The plan never travels to the browser as a file: the same preview and the same consent as an import, from the copy kept here.</summary>
internal sealed class PreviewPreparedPlanHandler(IApplicationDbContext db, CurrentRunner current, IDispatcher dispatcher)
    : IRequestHandler<PreviewPreparedPlanCommand, PrivateImportPreviewDto>
{
    public async Task<PrivateImportPreviewDto> Handle(PreviewPreparedPlanCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireConsentedAsync(cancellationToken);
        var prepared = runner.PrivatePrescriptionsEnabled
            ? await db.PreparedPlans.AsNoTracking().SingleOrDefaultAsync(p => p.Id == request.Id && p.RunnerId == runner.Id && p.AcceptedPlanId == null, cancellationToken)
            : null;
        if (prepared is null) throw new NotFoundException("Prepared plan", request.Id.ToString());
        var import = PrivatePlanFiles.Plan(prepared) ?? throw new DomainException("This plan can't be read. Your current plan is unchanged.");
        return await dispatcher.Send(new PreviewPrivateImportCommand(request.Days is null ? import : import with { Days = request.Days }, prepared), cancellationToken);
    }
}
