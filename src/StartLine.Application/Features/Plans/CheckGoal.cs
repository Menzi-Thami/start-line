using FluentValidation;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Features.Races;

namespace StartLine.Application.Features.Plans;

/// <summary>How big an ask a goal is, before a plan is built for it: exactly what the plan itself would say. Nothing is stored.</summary>
public sealed record CheckGoalQuery(GeneratePlanQuery Plan) : IRequest<GoalOutlookDto>;

internal sealed class CheckGoalValidator : AbstractValidator<CheckGoalQuery>
{
    public CheckGoalValidator(IRaceCatalogue catalogue, TimeProvider timeProvider) =>
        RuleFor(q => q.Plan).NotNull().SetValidator(new GeneratePlanValidator(catalogue, timeProvider));
}

internal sealed class CheckGoalHandler(PlanBuilder builder) : IRequestHandler<CheckGoalQuery, GoalOutlookDto>
{
    public Task<GoalOutlookDto> Handle(CheckGoalQuery request, CancellationToken cancellationToken) =>
        Task.FromResult(builder.Build(request.Plan).Outlook!);
}
