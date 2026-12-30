using StartLine.Domain.Coaching;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Domain.Tests.Coaching;

public sealed class PrivateTrainingOutlookTests
{
    [Theory]
    [InlineData(50)]
    [InlineData(56)]
    [InlineData(90)]
    [InlineData(100)]
    public void Ultras_only_compare_similar_recent_full_results(double km)
    {
        var elapsed = (int)(km * 420);
        var comparable = Result(km * 1.01, elapsed, kind: PrivateBenchmarkKind.Race);
        var reference = PrivateTrainingOutlook.Assess(km, elapsed, Today, [comparable, Result()]);
        reference.CentralSeconds.ShouldBe(elapsed);
        reference.EvidenceCount.ShouldBe(1);
        reference.Confidence.ShouldBe("Low");
        reference.ProjectionOnly.ShouldBeTrue();
        reference.VerdictOn(TimeSpan.FromSeconds(elapsed)).ShouldBe(GoalVerdict.NotAssessed);
        PrivateTrainingOutlook.Assess(km, elapsed, Today,
            [Result(km * 0.95, elapsed), Result(km, elapsed, daysAgo: 43), Result(km, elapsed, effort: 5)])
            .CentralSeconds.ShouldBeNull();
    }

    private static readonly DateOnly Today = new(2026, 11, 2);

    private static PrivateBenchmarkResult Result(double km = 10, int seconds = 3000, int daysAgo = 1,
        int effort = 9, PrivateBenchmarkKind kind = PrivateBenchmarkKind.Benchmark) =>
        new(Guid.NewGuid(), Today.AddDays(-daysAgo), km, seconds, effort, kind);

    private static PrivateTrainingOutlook Assess(params PrivateBenchmarkResult[] results) =>
        PrivateTrainingOutlook.Assess(21.0975, 6300, Today, results);

    [Fact]
    public void A_goal_without_observations_never_becomes_a_forecast()
    {
        var outlook = Assess();

        outlook.Status.ShouldBe("InsufficientEvidence");
        outlook.GoalVerdict.ShouldBe(GoalVerdict.NotAssessed);
        outlook.GoalSeconds.ShouldBe(6300);
        outlook.LowerSeconds.ShouldBeNull();
        outlook.UpperSeconds.ShouldBeNull();
        outlook.CentralSeconds.ShouldBeNull();
        outlook.LatestResultDate.ShouldBeNull();
        outlook.EvidenceCount.ShouldBe(0);
        outlook.Confidence.ShouldBe("Unknown");
        outlook.Summary.ShouldBe("No current race-time estimate yet.");
    }

    [Fact]
    public void A_marathon_can_project_from_five_kilometres_but_never_from_easy_or_short_interval_results()
    {
        var empty = PrivateTrainingOutlook.Assess(42.195, 15000, Today, []);
        empty.EvidenceRequirement.ShouldContain("at least 5 km");
        empty.EvidenceRequirement.ShouldContain("42 days");
        empty.EvidenceRequirement.ShouldContain("8–10/10");
        var shortResult = PrivateTrainingOutlook.Assess(42.195, 15000, Today, [Result(km: 5, seconds: 1600)]);
        shortResult.Status.ShouldBe("Estimate");
        shortResult.ProjectionOnly.ShouldBeTrue();
        shortResult.Confidence.ShouldBe("Low");
        shortResult.EvidenceRequirement.ShouldBe(empty.EvidenceRequirement);
        var valid = PrivateTrainingOutlook.Assess(42.195, 15000, Today, [Result()]);
        valid.Status.ShouldBe("Estimate");
        valid.EvidenceRequirement.ShouldBe(empty.EvidenceRequirement);
        PrivateTrainingOutlook.Assess(42.195, 15000, Today, [Result(effort: 3)]).CentralSeconds.ShouldBeNull();
        PrivateTrainingOutlook.Assess(42.195, 15000, Today, [Result(km: 1, seconds: 300)]).CentralSeconds.ShouldBeNull();
    }

    [Fact]
    public void The_same_goal_and_different_observations_produce_different_forecasts()
    {
        var quicker = Assess(Result(seconds: 2700));
        var slower = Assess(Result(seconds: 3600));

        quicker.GoalSeconds.ShouldBe(slower.GoalSeconds);
        quicker.CentralSeconds.ShouldNotBeNull().ShouldBeLessThan(slower.CentralSeconds.ShouldNotBeNull());
        quicker.LowerSeconds.ShouldNotBeNull().ShouldBeLessThan(slower.LowerSeconds.ShouldNotBeNull());
        quicker.UpperSeconds.ShouldNotBeNull().ShouldBeLessThan(slower.UpperSeconds.ShouldNotBeNull());
    }

    [Fact]
    public void Changing_the_goal_never_changes_the_estimate_or_its_uncertainty()
    {
        var results = new[] { Result(), Result(seconds: 3030, daysAgo: 4) };
        var ambitious = PrivateTrainingOutlook.Assess(21.0975, 5000, Today, results);
        var relaxed = PrivateTrainingOutlook.Assess(21.0975, 8000, Today, results);
        var missingGoal = PrivateTrainingOutlook.Assess(21.0975, 0, Today, results);

        foreach (var comparison in new[] { relaxed, missingGoal })
        {
            comparison.Status.ShouldBe("Estimate");
            comparison.CentralSeconds.ShouldBe(ambitious.CentralSeconds);
            comparison.LowerSeconds.ShouldBe(ambitious.LowerSeconds);
            comparison.UpperSeconds.ShouldBe(ambitious.UpperSeconds);
            comparison.Confidence.ShouldBe(ambitious.Confidence);
        }
        ambitious.GoalVerdict.ShouldBe(GoalVerdict.AtRisk);
        relaxed.GoalVerdict.ShouldBe(GoalVerdict.AheadOfGoal);
        missingGoal.GoalVerdict.ShouldBe(GoalVerdict.NotAssessed);
    }

    [Fact]
    public void A_valid_todays_result_is_evidence_but_tomorrows_is_not()
    {
        var outlook = Assess(Result(daysAgo: 0), Result(seconds: 2000, daysAgo: -1));

        outlook.Status.ShouldBe("Estimate");
        outlook.EvidenceCount.ShouldBe(1);
        outlook.LatestResultDate.ShouldBe(Today);
        outlook.CentralSeconds.ShouldBe(Assess(Result(daysAgo: 0)).CentralSeconds);
    }

    [Fact]
    public void The_six_week_window_includes_its_boundary_and_excludes_older_results()
    {
        Assess(Result(daysAgo: PrivateTrainingOutlook.EvidenceWindowDays)).EvidenceCount.ShouldBe(1);
        Assess(Result(daysAgo: PrivateTrainingOutlook.EvidenceWindowDays + 1)).Status.ShouldBe("InsufficientEvidence");
    }

    [Theory]
    [InlineData(5, 0)]
    [InlineData(5, -1)]
    [InlineData(5, int.MinValue)]
    [InlineData(5, int.MaxValue)]
    [InlineData(0, 1500)]
    [InlineData(-5, 1500)]
    [InlineData(double.NaN, 1500)]
    [InlineData(double.PositiveInfinity, 1500)]
    [InlineData(double.NegativeInfinity, 1500)]
    [InlineData(double.Epsilon, 1500)]
    [InlineData(double.MaxValue, 1500)]
    [InlineData(5, 1)]
    [InlineData(5, 599)]
    [InlineData(5, 6001)]
    [InlineData(43, 15000)]
    public void Invalid_or_implausible_measurements_do_not_produce_times(double km, int seconds)
    {
        var outlook = Assess(Result(km: km, seconds: seconds));

        outlook.Status.ShouldBe("InsufficientEvidence");
        outlook.CentralSeconds.ShouldBeNull();
        outlook.LowerSeconds.ShouldBeNull();
        outlook.UpperSeconds.ShouldBeNull();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(7)]
    [InlineData(11)]
    public void Easy_or_out_of_scale_effort_is_not_race_fitness_evidence(int effort) =>
        Assess(Result(effort: effort)).EvidenceCount.ShouldBe(0);

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    public void Hard_effort_bounds_are_inclusive(int effort) =>
        Assess(Result(effort: effort)).EvidenceCount.ShouldBe(1);

    [Fact]
    public void Both_explicit_race_and_benchmark_kinds_count_but_unknown_kinds_do_not()
    {
        Assess(Result(kind: PrivateBenchmarkKind.Race)).EvidenceCount.ShouldBe(1);
        Assess(Result(kind: PrivateBenchmarkKind.Benchmark)).EvidenceCount.ShouldBe(1);
        Assess(Result(kind: (PrivateBenchmarkKind)99)).EvidenceCount.ShouldBe(0);
    }

    [Fact]
    public void The_input_contract_requires_elapsed_time_and_has_no_moving_time_measurement()
    {
        var properties = typeof(PrivateBenchmarkResult).GetProperties();

        properties.Single(p => p.Name == nameof(PrivateBenchmarkResult.ElapsedSeconds)).PropertyType.ShouldBe(typeof(int));
        properties.ShouldNotContain(p => p.Name.Contains("Moving", StringComparison.OrdinalIgnoreCase));
        var fullElapsed = Result(seconds: 3300);
        var outlook = PrivateTrainingOutlook.Assess(10, 3000, Today, [fullElapsed]);
        outlook.CentralSeconds.ShouldBe(3300);
        outlook.Reasons.ShouldContain(r => r.Contains("moving-time averages do not establish race fitness", StringComparison.Ordinal));
    }

    [Fact]
    public void Short_results_only_project_where_the_distance_ratio_is_supported()
    {
        Assess(Result(km: 3, seconds: 900)).Status.ShouldBe("Estimate");
        Assess(Result(km: 3, seconds: 900)).ProjectionOnly.ShouldBeTrue();
        PrivateTrainingOutlook.Assess(42.195, 14400, Today, [Result(km: 4.9, seconds: 1470)]).Status.ShouldBe("InsufficientEvidence");
        var shortProjection = PrivateTrainingOutlook.Assess(42.195, 14400, Today, [Result(km: 5, seconds: 1500)]);
        var longerProjection = PrivateTrainingOutlook.Assess(42.195, 14400, Today, [Result()]);
        shortProjection.ProjectionOnly.ShouldBeTrue();
        longerProjection.ProjectionOnly.ShouldBeFalse();
        (shortProjection.UpperSeconds!.Value - shortProjection.LowerSeconds!.Value)
            .ShouldBeGreaterThan(longerProjection.UpperSeconds!.Value - longerProjection.LowerSeconds!.Value);
    }

    [Fact]
    public void Recent_results_have_more_weight_but_older_disagreement_remains_in_the_range()
    {
        var recent = Result(seconds: 3000);
        var older = Result(seconds: 3600, daysAgo: 35);
        var combined = PrivateTrainingOutlook.Assess(10, 3000, Today, [recent, older]);
        combined.CentralSeconds.ShouldBe(3000);
        combined.EvidenceCount.ShouldBe(2);
        combined.UpperSeconds.ShouldNotBeNull().ShouldBeGreaterThan(3600);
        combined.Confidence.ShouldBe("Low");
    }

    [Fact]
    public void Three_kilometres_is_the_shortest_result_for_a_supported_shorter_race()
    {
        PrivateTrainingOutlook.Assess(5, 1500, Today, [Result(km: 3, seconds: 900)]).EvidenceCount.ShouldBe(1);
        PrivateTrainingOutlook.Assess(5, 1500, Today, [Result(km: 2.99, seconds: 897)]).EvidenceCount.ShouldBe(0);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(double.MaxValue)]
    [InlineData(double.Epsilon)]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(4.99)]
    [InlineData(42.196)]
    [InlineData(90)]
    public void Unsupported_or_nonfinite_race_distances_do_not_throw_or_forecast(double km)
    {
        var outlook = PrivateTrainingOutlook.Assess(km, 6300, Today, [Result()]);

        outlook.Status.ShouldBe("InsufficientEvidence");
        outlook.CentralSeconds.ShouldBeNull();
    }

    [Fact]
    public void The_forecast_center_uses_riegel_and_the_range_is_explicitly_heuristic()
    {
        var outlook = Assess(Result());
        var expected = RaceTimePredictor.Predict(Distance.TenK, TimeSpan.FromSeconds(3000), Distance.HalfMarathon);

        outlook.CentralSeconds.ShouldBe((int)Math.Round(expected.TotalSeconds, MidpointRounding.AwayFromZero));
        outlook.LowerSeconds.ShouldNotBeNull().ShouldBeLessThan(outlook.CentralSeconds.ShouldNotBeNull());
        outlook.UpperSeconds.ShouldNotBeNull().ShouldBeGreaterThan(outlook.CentralSeconds.ShouldNotBeNull());
        outlook.Confidence.ShouldBe("Low");
        outlook.Reasons.ShouldContain(r => r.Contains("heuristic range", StringComparison.Ordinal));
    }

    [Fact]
    public void Multiple_results_use_the_median_rather_than_the_fastest_result()
    {
        var fastest = Assess(Result(seconds: 2400));
        var median = Assess(Result(seconds: 3000));
        var combined = Assess(Result(seconds: 2400), Result(seconds: 3000, daysAgo: 2), Result(seconds: 3060, daysAgo: 3));

        combined.EvidenceCount.ShouldBe(3);
        combined.CentralSeconds.ShouldBe(median.CentralSeconds);
        combined.CentralSeconds.ShouldNotBeNull().ShouldBeGreaterThan(fastest.CentralSeconds.ShouldNotBeNull());
    }

    [Fact]
    public void Two_results_center_between_both_instead_of_selecting_the_faster()
    {
        var combined = PrivateTrainingOutlook.Assess(10, 3000, Today,
            [Result(seconds: 2800), Result(seconds: 3200, daysAgo: 2)]);

        combined.CentralSeconds.ShouldBe(3000);
    }

    [Fact]
    public void Age_widens_uncertainty_without_inventing_automatic_fitness_decay()
    {
        var recent = Assess(Result(daysAgo: 0));
        var older = Assess(Result(daysAgo: PrivateTrainingOutlook.EvidenceWindowDays));

        older.CentralSeconds.ShouldBe(recent.CentralSeconds);
        older.LowerSeconds.ShouldNotBeNull().ShouldBeLessThan(recent.LowerSeconds.ShouldNotBeNull());
        older.UpperSeconds.ShouldNotBeNull().ShouldBeGreaterThan(recent.UpperSeconds.ShouldNotBeNull());
        older.Confidence.ShouldBe("Low");
    }

    [Fact]
    public void Consistent_recent_results_on_distinct_days_can_have_moderate_confidence()
    {
        var outlook = Assess(Result(daysAgo: 0), Result(seconds: 3030, daysAgo: 7));

        outlook.Confidence.ShouldBe("Moderate");
        outlook.LatestResultDate.ShouldBe(Today);
    }

    [Fact]
    public void Old_results_and_large_distance_projection_keep_confidence_low()
    {
        Assess(Result(daysAgo: 20), Result(daysAgo: 30)).Confidence.ShouldBe("Low");
        Assess(Result(km: 5, seconds: 1500), Result(km: 5, seconds: 1505, daysAgo: 2))
            .Confidence.ShouldBe("Low");
    }

    [Fact]
    public void Conflicting_results_keep_low_confidence_and_both_fit_inside_the_range()
    {
        var consistent = Assess(Result(), Result(seconds: 3030, daysAgo: 2));
        var conflicting = Assess(Result(seconds: 2700), Result(seconds: 3600, daysAgo: 2));
        var faster = Assess(Result(seconds: 2700));
        var slower = Assess(Result(seconds: 3600));

        conflicting.Confidence.ShouldBe("Low");
        conflicting.LowerSeconds.ShouldNotBeNull().ShouldBeLessThan(faster.CentralSeconds.ShouldNotBeNull());
        conflicting.UpperSeconds.ShouldNotBeNull().ShouldBeGreaterThan(slower.CentralSeconds.ShouldNotBeNull());
        (conflicting.UpperSeconds!.Value - conflicting.LowerSeconds!.Value)
            .ShouldBeGreaterThan(consistent.UpperSeconds!.Value - consistent.LowerSeconds!.Value);
        conflicting.Reasons.ShouldContain(r => r.Contains("disagreement", StringComparison.Ordinal));
    }

    [Fact]
    public void Repeated_ids_or_measurements_do_not_manufacture_evidence_or_confidence()
    {
        var original = Result();
        var copiedId = original with { Date = Today.AddDays(-2), ElapsedSeconds = 3010 };
        var copiedMeasurement = original with { Id = Guid.NewGuid() };
        var outlook = Assess(original, original, copiedId, copiedMeasurement);

        outlook.EvidenceCount.ShouldBe(1);
        outlook.Confidence.ShouldBe("Low");
    }

    [Fact]
    public void Multiple_results_on_one_day_do_not_imply_independent_consistent_evidence()
    {
        Assess(Result(), Result(seconds: 3020)).Confidence.ShouldBe("Low");
    }

    [Fact]
    public void Goal_verdict_compares_against_the_heuristic_range_boundaries()
    {
        var evidence = new[] { Result(), Result(seconds: 3030, daysAgo: 4) };
        var estimate = PrivateTrainingOutlook.Assess(21.0975, 6300, Today, evidence);
        var lower = estimate.LowerSeconds.ShouldNotBeNull();
        var central = estimate.CentralSeconds.ShouldNotBeNull();
        var upper = estimate.UpperSeconds.ShouldNotBeNull();

        Verdict(lower - 1).ShouldBe(GoalVerdict.AtRisk);
        Verdict(lower).ShouldBe(GoalVerdict.Stretch);
        Verdict(central - 1).ShouldBe(GoalVerdict.Stretch);
        Verdict(central).ShouldBe(GoalVerdict.OnTrack);
        Verdict(upper).ShouldBe(GoalVerdict.OnTrack);
        Verdict(upper + 1).ShouldBe(GoalVerdict.AheadOfGoal);

        GoalVerdict Verdict(int goal) => PrivateTrainingOutlook.Assess(21.0975, goal, Today, evidence).GoalVerdict;
    }

    [Fact]
    public void Invalid_results_do_not_hide_valid_evidence_or_change_its_forecast()
    {
        var valid = Result();
        var expected = Assess(valid);
        var mixed = Assess(Result(km: double.NaN), Result(effort: 3), Result(daysAgo: -1),
            Result(daysAgo: 43), Result(km: 2.9, seconds: 900), null!, valid);

        mixed.EvidenceCount.ShouldBe(1);
        mixed.CentralSeconds.ShouldBe(expected.CentralSeconds);
        mixed.LowerSeconds.ShouldBe(expected.LowerSeconds);
        mixed.UpperSeconds.ShouldBe(expected.UpperSeconds);
    }
}
