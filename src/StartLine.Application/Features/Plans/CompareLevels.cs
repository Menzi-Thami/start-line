using FluentValidation;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Features.Races;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.Plans;

/// <summary>One level, with what this runner's own plan would really ask for at its biggest.</summary>
/// <param name="SameAs">The easiest level below it that comes out the same size for this runner, or null when none does.</param>
public sealed record LevelChoiceDto(TrainingLevel Level, PlanEffort Effort, IReadOnlyList<PlanWarningDto> Warnings, TrainingLevel? SameAs = null)
{
    // Closer than this, a runner wouldn't notice the difference.
    private const double SameWeekShare = 0.03;
    private const double SameLongRunKm = 0.5;

    public static LevelChoiceDto Of(TrainingLevel level, PlanEffort effort, TrainingPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return new(level, effort, [.. plan.Warnings.Select(w => new PlanWarningDto(w.Code, w.Message))]);
    }

    /// <summary>The levels, easiest first, each saying which easier one it's no bigger than.</summary>
    public static IReadOnlyList<LevelChoiceDto> Compared(IReadOnlyList<LevelChoiceDto> levels)
    {
        ArgumentNullException.ThrowIfNull(levels);
        return [.. levels.Select(level => level with { SameAs = levels.FirstOrDefault(easier => easier.Level < level.Level && IsSameSize(easier.Effort, level.Effort))?.Level })];
    }

    private static bool IsSameSize(PlanEffort easier, PlanEffort harder) =>
        Math.Abs(harder.BiggestWeekKm - easier.BiggestWeekKm) <= easier.BiggestWeekKm * SameWeekShare + 0.001
        && Math.Abs(harder.LongestRunKm - easier.LongestRunKm) <= SameLongRunKm + 0.001;
}

/// <param name="Suggested">The level that fits what the runner does now, or null when there's too little to say. The runner decides.</param>
public sealed record LevelChoicesDto(TrainingLevel? Suggested, string? Reason, IReadOnlyList<LevelChoiceDto> Levels);

/// <summary>
/// The three levels for these answers, before a plan is built for one: each generated for real, so the numbers are the
/// runner's own. Nothing is stored.
/// </summary>
public sealed record CompareLevelsQuery(GeneratePlanQuery Plan) : IRequest<LevelChoicesDto>;

internal sealed class CompareLevelsValidator : AbstractValidator<CompareLevelsQuery>
{
    public CompareLevelsValidator(IRaceCatalogue catalogue, TimeProvider timeProvider) =>
        RuleFor(q => q.Plan).NotNull().SetValidator(new GeneratePlanValidator(catalogue, timeProvider));
}

internal sealed class CompareLevelsHandler(PlanBuilder builder) : IRequestHandler<CompareLevelsQuery, LevelChoicesDto>
{
    public Task<LevelChoicesDto> Handle(CompareLevelsQuery request, CancellationToken cancellationToken)
    {
        // Compared as whole plans, so not from where an earlier plan last changed level.
        var asked = request.Plan with { Version = TrainingPlanGenerator.LevelsVersion, LevelFrom = null, LevelFromKm = null, LevelFromLongKm = null };
        var suggestion = TrainingPlanGenerator.SuggestLevel(builder.ParametersOf(asked));
        return Task.FromResult(new LevelChoicesDto(suggestion?.Level, suggestion?.Reason, LevelChoiceDto.Compared([.. Enum.GetValues<TrainingLevel>().Select(level =>
        {
            var plan = builder.BuildPlan(asked with { Level = level }, breaks: PlanBuilder.HolidaysOf(asked));
            return LevelChoiceDto.Of(level, PlanEffort.Of(plan), plan);
        })])));
    }
}
