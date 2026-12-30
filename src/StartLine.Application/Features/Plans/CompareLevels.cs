using FluentValidation;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Features.Races;
using StartLine.Domain.Plans;

namespace StartLine.Application.Features.Plans;

/// <summary>One level, with what this runner's own plan would really ask for at its biggest.</summary>
public sealed record LevelChoiceDto(TrainingLevel Level, PlanEffort Effort, IReadOnlyList<PlanWarningDto> Warnings);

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
        return Task.FromResult(new LevelChoicesDto(suggestion?.Level, suggestion?.Reason, [.. Enum.GetValues<TrainingLevel>().Select(level =>
        {
            var plan = builder.BuildPlan(asked with { Level = level }, breaks: PlanBuilder.HolidaysOf(asked));
            return new LevelChoiceDto(level, PlanEffort.Of(plan), [.. plan.Warnings.Select(w => new PlanWarningDto(w.Code, w.Message))]);
        })]));
    }
}
