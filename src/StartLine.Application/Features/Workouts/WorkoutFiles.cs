using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;
using StartLine.Application.Features.Coaching;
using StartLine.Application.Features.Plans;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.Workouts;

/// <summary>Writes a workout as a file a watch can load. Lives in Infrastructure, next to the FIT SDK.</summary>
public interface IWorkoutFileWriter
{
    byte[] Write(StructuredWorkout workout, DateTimeOffset createdAt);
}

/// <summary>A workout file to download.</summary>
public sealed record WorkoutFileDto(string FileName, string ContentType, byte[] Content)
{
    /// <summary>The media type Garmin's FIT files are served as.</summary>
    public const string FitContentType = "application/vnd.ant.fit";
}

/// <summary>
/// One of the runner's own planned runs as a .FIT workout. The server rebuilds the run from the saved plan exactly as
/// opening it would (coach's calls, moves, replans, a private prescription's exact steps), so nothing the client sends
/// can change what's in the file, and someone else's plan is "not found". Downloading never marks a run done.
/// </summary>
public sealed record GetWorkoutFileQuery(Guid PlanId, DateOnly Date, SessionType Type) : IRequest<WorkoutFileDto>;

internal sealed class GetWorkoutFileHandler(IApplicationDbContext db, CurrentRunner current, PlanBuilder builder, TimeProvider time, IWorkoutFileWriter writer)
    : IRequestHandler<GetWorkoutFileQuery, WorkoutFileDto>
{
    public async Task<WorkoutFileDto> Handle(GetWorkoutFileQuery request, CancellationToken cancellationToken)
    {
        var runner = await current.FindAsync(cancellationToken);
        var saved = runner is null
            ? null
            : await db.SavedPlans.AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == request.PlanId && p.RunnerId == runner.Id, cancellationToken);
        if (saved is null)
        {
            throw new NotFoundException("Saved plan", request.PlanId.ToString());
        }

        var calls = await CoachCalls.ForAsync(db, saved.Id, cancellationToken);
        var plan = builder.BuildPlan(saved, calls, saved.Adjustments, CoachCalls.LocalToday(runner!, time));
        var session = plan.Weeks.SelectMany(w => w.Sessions).SingleOrDefault(s => s.Date == request.Date && s.Type == request.Type)
            ?? throw new NotFoundException("Planned session", $"{request.Date:yyyy-MM-dd} {request.Type}");

        var conversion = StructuredWorkout.From(session);
        if (conversion.Workout is not { } workout)
        {
            throw new ValidationException(new Dictionary<string, string[]> { ["session"] = [conversion.Reason!] });
        }

        await RememberExportAsync(saved, request, cancellationToken);
        var name = $"taperday-{session.Date:yyyy-MM-dd}-{session.Type.ToString().ToLowerInvariant()}.fit";
        return new WorkoutFileDto(name, WorkoutFileDto.FitContentType, writer.Write(workout, time.GetUtcNow()));
    }

    /// <summary>
    /// Notes that a private session is now on the runner's watch, so a later coach change can say the watch copy is old.
    /// Best effort: a download never fails because this couldn't be saved.
    /// </summary>
    private async Task RememberExportAsync(SavedPlan saved, GetWorkoutFileQuery request, CancellationToken cancellationToken)
    {
        // Found on the day it's really on, which a move may have changed, and remembered as the plan writes it: that's what a coach change is compared with.
        if (saved.PrescriptionAsRun?.Sessions.FirstOrDefault(s => s.Date == request.Date && s.Type == request.Type && s.Type != SessionType.Strength) is not { } shown
            || saved.Prescription?.Sessions.SingleOrDefault(s => s.Id == shown.Id) is not { } session) return;
        try
        {
            var existing = await db.WatchExports.SingleOrDefaultAsync(e => e.SavedPlanId == saved.Id && e.SessionId == session.Id, cancellationToken);
            if (existing is null) db.WatchExports.Add(WatchExport.Record(saved.Id, session, time.GetUtcNow()));
            else existing.Refresh(session, time.GetUtcNow());
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException)
        {
            // Two downloads at once: the other one recorded it.
        }
    }
}
