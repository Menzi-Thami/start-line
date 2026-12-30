using System.Globalization;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.MyPlans;
using StartLine.Application.Features.Plans;
using StartLine.Application.Features.Races;
using StartLine.Domain.Activities;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Application.Features.Activities;

/// <summary>
/// Reads a watch's activity file into a recording. Implementations throw <see cref="ValidationException"/> (key
/// <c>file</c>) for anything they can't read, and never keep the file or any GPS positions.
/// </summary>
public interface IActivityFileReader
{
    ActivityRecording Read(Stream file);
}

public static class ActivityUpload
{
    /// <summary>A marathon recorded every second is 1–2 MB, a 100 km ultra about 5 MB.</summary>
    public const int MaxFileBytes = 10 * 1024 * 1024;

    /// <summary>The file plus the multipart envelope around it.</summary>
    public const int MaxRequestBytes = MaxFileBytes + (64 * 1024);
}

/// <summary>Imports one run from a Garmin .FIT file (or the .zip Garmin Connect's "Export Original" gives you).</summary>
public sealed record ImportActivityCommand(Stream File, string? FileName = null) : IRequest<ActivityDto>;

internal sealed class ImportActivityValidator : AbstractValidator<ImportActivityCommand>
{
    public ImportActivityValidator()
    {
        RuleFor(c => c.File)
            .NotNull()
            .Must(f => f is { CanRead: true, CanSeek: true, Length: > 0 }).WithMessage("Choose a run file to upload (.fit, .gpx or .tcx).")
            .Must(f => f is { CanSeek: true } && f.Length <= ActivityUpload.MaxFileBytes)
            .WithMessage($"That file is too big. Activity files are up to {ActivityUpload.MaxFileBytes / 1024 / 1024} MB.")
            .OverridePropertyName("file");
    }
}

internal sealed class ImportActivityHandler(IApplicationDbContext db, CurrentRunner current, ActivityImporter importer, PersonalBests personalBests, Shoes.ShoeKeeper shoes, TimeProvider time)
    : IRequestHandler<ImportActivityCommand, ActivityDto>
{
    public async Task<ActivityDto> Handle(ImportActivityCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.RequireConsentedAsync(cancellationToken);
        var activity = await importer.ImportAsync(runner, request.File, cancellationToken, request.FileName);
        await shoes.RemindAsync(runner.Id, cancellationToken);
        var bests = await personalBests.ForRunnerAsync(runner.Id, cancellationToken);
        var worn = await Shoes.ShoeViews.WornInAsync(db, runner.Id, [activity.Id], cancellationToken);
        var result = ActivityDto.From(activity, bests.FromRunsOtherThan(activity.Id), runner.MaxHeartRate, runner.HeartRateConsent, worn.GetValueOrDefault(activity.Id));
        return await WorkoutEvidenceVisibility.FilterAsync(db, activity, result, time.GetUtcNow(), cancellationToken);
    }
}

/// <summary>Every best effort the runner has stored, so each run can be measured against the others.</summary>
internal sealed class PersonalBests(IApplicationDbContext db, TimeProvider time)
{
    public async Task<RunnerBests> ForRunnerAsync(Guid runnerId, CancellationToken cancellationToken)
    {
        var efforts = await db.Activities.AsNoTracking()
            .Visible(time.GetUtcNow())
            .Where(a => a.RunnerId == runnerId)
            .SelectMany(a => a.BestEfforts.Select(e => new { ActivityId = a.Id, e.DistanceMetres, e.Elapsed }))
            .ToListAsync(cancellationToken);
        return new RunnerBests([.. efforts.Select(e => (e.ActivityId, e.DistanceMetres, e.Elapsed))]);
    }
}

internal sealed class RunnerBests(IReadOnlyList<(Guid ActivityId, double DistanceMetres, TimeSpan Elapsed)> efforts)
{
    /// <summary>The fastest time per distance from every run but this one: what this run's efforts are measured against.</summary>
    public IReadOnlyDictionary<double, TimeSpan> FromRunsOtherThan(Guid activityId) => efforts
        .Where(e => e.ActivityId != activityId)
        .GroupBy(e => e.DistanceMetres)
        .ToDictionary(g => g.Key, g => g.Min(e => e.Elapsed));
}

/// <summary>The runner's runs, newest first. At most <see cref="Activity.MaxPerRunner"/>, so no paging yet.</summary>
public sealed record ListMyActivitiesQuery : IRequest<IReadOnlyList<ActivitySummaryDto>>;

internal sealed class ListMyActivitiesHandler(IApplicationDbContext db, CurrentRunner current, TimeProvider time)
    : IRequestHandler<ListMyActivitiesQuery, IReadOnlyList<ActivitySummaryDto>>
{
    public async Task<IReadOnlyList<ActivitySummaryDto>> Handle(ListMyActivitiesQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        if (runner is null)
        {
            return [];
        }

        var activities = await db.Activities.AsNoTracking()
            .Visible(time.GetUtcNow())
            .Where(a => a.RunnerId == runner.Id)
            .OrderByDescending(a => a.StartedAt)
            .Take(Activity.MaxPerRunner)
            .ToListAsync(cancellationToken);
        var worn = await Shoes.ShoeViews.WornInAsync(db, runner.Id, [.. activities.Select(a => a.Id)], cancellationToken);
        var today = CoachCalls.LocalToday(runner, time);
        var samples = await RunnerHistory.SamplesAsync(db, runner.Id, today, activities, cancellationToken);
        var ambiguousDays = activities.GroupBy(a => a.LocalDate).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
        return [.. activities.Select(a =>
        {
            var summary = ActivitySummaryDto.From(a, worn.GetValueOrDefault(a.Id), runner.MaxHeartRate, runner.HeartRateConsent) with { Detected = DetectedRunDto.From(a, activities, a.LocalDate >= today.AddDays(-RunDetection.WindowDays) && a.LocalDate <= today ? samples : [], runner.HeartRateConsent ? runner.MaxHeartRate : null) };
            return ambiguousDays.Contains(a.LocalDate)
                ? summary with { SessionAssessment = SessionAssessment.Assess(a, allowWindows: false), RatingLevel = RunRatingLevel.NotRated } : summary;
        })];
    }
}

public sealed record GetMyActivityQuery(Guid Id) : IRequest<ActivityDto>;

internal sealed class GetMyActivityHandler(IApplicationDbContext db, CurrentRunner current, PersonalBests personalBests, TimeProvider time)
    : IRequestHandler<GetMyActivityQuery, ActivityDto>
{
    public async Task<ActivityDto> Handle(GetMyActivityQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        // Someone else's run is "not found", never "forbidden": the API must not confirm it exists.
        var activity = runner is null
            ? null
            : await db.Activities.AsNoTracking()
                .Visible(time.GetUtcNow())
                .SingleOrDefaultAsync(a => a.Id == request.Id && a.RunnerId == runner.Id, cancellationToken);
        if (activity is null)
        {
            throw new NotFoundException("Activity", request.Id.ToString());
        }

        var bests = await personalBests.ForRunnerAsync(runner!.Id, cancellationToken);
        var worn = await Shoes.ShoeViews.WornInAsync(db, runner.Id, [activity.Id], cancellationToken);
        var from = activity.LocalDate.AddDays(-RunDetection.WindowDays);
        var to = activity.LocalDate.AddDays(RunDetection.WindowDays);
        var around = await db.Activities.AsNoTracking().Visible(time.GetUtcNow())
            .Where(a => a.RunnerId == runner.Id && a.LocalDate >= from && a.LocalDate <= to).ToListAsync(cancellationToken);
        var today = CoachCalls.LocalToday(runner, time);
        var samples = await RunnerHistory.SamplesAsync(db, runner.Id, today, around, cancellationToken);
        var result = ActivityDto.From(activity, bests.FromRunsOtherThan(activity.Id), runner.MaxHeartRate, runner.HeartRateConsent, worn.GetValueOrDefault(activity.Id))
            with
        { Detected = DetectedRunDto.From(activity, around, activity.LocalDate >= today.AddDays(-RunDetection.WindowDays) && activity.LocalDate <= today ? samples : [], runner.HeartRateConsent ? runner.MaxHeartRate : null) };
        return await WorkoutEvidenceVisibility.FilterAsync(db, activity, result, time.GetUtcNow(), cancellationToken);
    }
}

public sealed record DeleteMyActivityCommand(Guid Id) : IRequest<bool>;

internal sealed class DeleteMyActivityHandler(IApplicationDbContext db, CurrentRunner current) : IRequestHandler<DeleteMyActivityCommand, bool>
{
    public async Task<bool> Handle(DeleteMyActivityCommand request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        var activity = runner is null
            ? null
            : await db.Activities.SingleOrDefaultAsync(a => a.Id == request.Id && a.RunnerId == runner.Id, cancellationToken);
        if (activity is null)
        {
            throw new NotFoundException("Activity", request.Id.ToString());
        }

        db.Activities.Remove(activity);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }
}

/// <summary>The runner's fastest time at each standard distance, across every run they can see (uploads and synced).</summary>
public sealed record ListMyBestsQuery : IRequest<IReadOnlyList<PersonalBestDto>>;

internal sealed class ListMyBestsHandler(IApplicationDbContext db, CurrentRunner current, TimeProvider time)
    : IRequestHandler<ListMyBestsQuery, IReadOnlyList<PersonalBestDto>>
{
    public async Task<IReadOnlyList<PersonalBestDto>> Handle(ListMyBestsQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        if (runner is null)
        {
            return [];
        }

        var efforts = await db.Activities.AsNoTracking()
            .Visible(time.GetUtcNow())
            .Where(a => a.RunnerId == runner.Id)
            .SelectMany(a => a.BestEfforts.Select(e => new { ActivityId = a.Id, a.LocalDate, a.Source, e.DistanceMetres, e.Elapsed }))
            .ToListAsync(cancellationToken);

        // The earliest run wins a tie: that's when the best was set.
        return [.. efforts
            .GroupBy(e => e.DistanceMetres)
            .Select(g => g.OrderBy(e => e.Elapsed).ThenBy(e => e.LocalDate).First())
            .OrderBy(e => e.DistanceMetres)
            .Select(e => new PersonalBestDto(
                StandardDistance.Find(e.DistanceMetres)?.Name ?? string.Create(CultureInfo.InvariantCulture, $"{e.DistanceMetres:0} m"),
                e.DistanceMetres,
                ActivitySummaryDto.Round(e.Elapsed.TotalSeconds, 1),
                ActivitySummaryDto.Round(e.Elapsed.TotalSeconds / (e.DistanceMetres / 1000), 1),
                e.ActivityId,
                e.LocalDate,
                e.Source))];
    }
}

internal static class WorkoutEvidenceVisibility
{
    internal static async Task<ActivityDto> FilterAsync(IApplicationDbContext db, Activity activity, ActivityDto result, DateTimeOffset now, CancellationToken cancellationToken)
    {
        if (result.SessionAssessment is null) return result;
        var anotherRun = await db.Activities.Visible(now).AnyAsync(other => other.RunnerId == activity.RunnerId
            && other.LocalDate == activity.LocalDate && other.Id != activity.Id, cancellationToken);
        if (!anotherRun) return result;
        var unassessed = SessionAssessment.Assess(activity, allowWindows: false);
        return result with { WorkoutExecution = null, SessionAssessment = unassessed, Rating = RunRating.Rate(activity, unassessed, null) };
    }
}
