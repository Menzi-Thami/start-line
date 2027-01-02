using System.Collections.Concurrent;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using StartLine.Application.Features.Insights;

namespace StartLine.Integration.Tests;

/// <summary>An app whose emails land in a list instead of Brevo, and can be made to fail for one address.</summary>
public sealed class RecapFactory : StartLineApiFactory
{
    public Outbox Mail { get; } = new();

    protected override void ConfigureServices(IServiceCollection services)
    {
        services.RemoveAll<IEmailSender>();
        services.AddSingleton<IEmailSender>(Mail);
    }

    public sealed class Outbox : IEmailSender
    {
        public ConcurrentBag<EmailMessage> Sent { get; } = [];

        public ConcurrentDictionary<string, int> FailuresFor { get; } = new();

        /// <summary>Failures are the mail service not answering in time, instead of saying no.</summary>
        public bool TimesOut { get; set; }

        public bool Configured => true;

        public Task SendAsync(EmailMessage message, CancellationToken cancellationToken)
        {
            if (FailuresFor.TryGetValue(message.To, out var left) && left > 0)
            {
                FailuresFor[message.To] = left - 1;
                throw TimesOut ? new TaskCanceledException("Brevo took too long.") : new HttpRequestException("Brevo said no.");
            }

            Sent.Add(message);
            return Task.CompletedTask;
        }

        public List<EmailMessage> To(string address) => [.. Sent.Where(m => m.To == address)];
    }
}

/// <summary>
/// The weekly recap: 07:00 to 08:00 on each runner's own Monday, about the previous completed week, once per runner and week whatever runs it,
/// retried after a failure, and with a link that stops the recap and nothing else.
/// </summary>
public sealed class WeeklyRecapTests
{
    private static Uri Url(string path) => new(path, UriKind.Relative);

    private static async Task<JsonElement> Json(HttpResponseMessage response)
    { var body = await response.Content.ReadAsStringAsync(); response.IsSuccessStatusCode.ShouldBeTrue(body); return JsonDocument.Parse(body).RootElement; }

    private static async Task<(HttpClient Client, string Email)> Runner(RecapFactory factory, string timeZone, bool weekly = true)
    {
        var email = $"{Guid.NewGuid():N}@example.com";
        var client = factory.CreateClient().As(Guid.NewGuid().ToString(), email);
        await Json(await client.PutAsJsonAsync(Url("/api/v1/me"), new { displayName = "Naledi", timeZone, units = "Kilometres", weeklyEmails = weekly, acceptPrivacyNotice = true }));
        return (client, email);
    }

    private static async Task<int> SendDue(RecapFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<IWeeklyRecaps>().SendDueAsync(factory.Time.GetUtcNow(), CancellationToken.None);
    }

    [Fact]
    public async Task Each_runner_gets_it_once_at_seven_on_their_own_Monday_morning_with_the_weeks_running_and_the_week_ahead()
    {
        await using var factory = new RecapFactory();
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 4, 18, 0, 0, TimeSpan.Zero));
        var (joburg, joburgEmail) = await Runner(factory, "Africa/Johannesburg");
        var (_, londonEmail) = await Runner(factory, "Europe/London");
        var (_, optedOut) = await Runner(factory, "Africa/Johannesburg", weekly: false);
        var plan = await Json(await joburg.PostAsJsonAsync(Url("/api/v1/me/plans"), new { plan = new { raceName = "Flexible 10K", distanceKm = 10, raceDate = "2026-12-20", goalTime = "00:52:00", runDays = new[] { "Monday", "Wednesday", "Friday", "Sunday" }, longRunDay = "Sunday", currentWeeklyKm = 30, planFrom = "2026-10-19", version = 2 } }));
        await Json(await joburg.PutAsJsonAsync(Url($"/api/v1/me/plans/{plan.GetProperty("id").GetGuid()}/check-ins/additional/{Guid.NewGuid()}/2026-11-04/Easy"), new { status = "Done", actualSessionType = "Easy", distanceKm = 10, duration = "01:00:00" }));

        // Sunday evening: no one is due until Monday morning.
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 8, 17, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        factory.Mail.To(joburgEmail).ShouldBeEmpty();

        // Monday 07:30 Johannesburg, 05:30 London.
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 9, 5, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        await SendDue(factory);
        var recap = factory.Mail.To(joburgEmail).ShouldHaveSingleItem();
        factory.Mail.To(londonEmail).ShouldBeEmpty();
        recap.Subject.ShouldBe("Your Taperday week");
        recap.Html.ShouldContain("10 km over 1 run.");
        recap.Html.ShouldContain("2 Nov – 8 Nov");
        recap.Html.ShouldContain("Part of your weekly emails from Taperday: this recap on Mondays and a coaching tip on Thursdays.");
        recap.Html.ShouldContain("The week ahead");
        recap.Text.ShouldContain("Mon 9 Nov");

        // 07:05 in London: their turn, Johannesburg has passed its sending hour.
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 9, 7, 5, 0, TimeSpan.Zero));
        await SendDue(factory);
        factory.Mail.To(londonEmail).ShouldHaveSingleItem().Html.ShouldContain("A quiet week.");
        factory.Mail.To(joburgEmail).Count.ShouldBe(1);
        factory.Mail.To(optedOut).ShouldBeEmpty();
    }

    [Fact]
    public async Task A_failed_send_is_tried_again_and_then_left_alone()
    {
        await using var factory = new RecapFactory();
        var (_, email) = await Runner(factory, "Africa/Johannesburg");
        factory.Mail.FailuresFor[email] = 1;
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 9, 5, 30, 0, TimeSpan.Zero));

        await SendDue(factory);
        factory.Mail.To(email).ShouldBeEmpty();
        await SendDue(factory);
        factory.Mail.To(email).ShouldHaveSingleItem();
        await SendDue(factory);
        factory.Mail.To(email).Count.ShouldBe(1);
    }

    [Fact]
    public async Task The_recaps_link_stops_the_recap_and_leaves_update_emails_on()
    {
        await using var factory = new RecapFactory();
        var (client, email) = await Runner(factory, "Africa/Johannesburg");
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 9, 5, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        var links = factory.Mail.To(email).ShouldHaveSingleItem().Unsubscribe.ShouldNotBeNull();
        links.Page.Query.ShouldContain("list=weekly");

        var token = Uri.UnescapeDataString(links.OneClick.Query.Split("t=")[1]);
        (await factory.CreateClient().PostAsJsonAsync(Url("/api/v1/unsubscribe"), new { token })).EnsureSuccessStatusCode();
        var me = await Json(await client.GetAsync(Url("/api/v1/me")));
        me.GetProperty("weeklyEmails").GetBoolean().ShouldBeFalse();
        me.GetProperty("updateEmails").GetBoolean().ShouldBeTrue();

        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 16, 5, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        factory.Mail.To(email).Count.ShouldBe(1);
    }
    [Fact]
    public async Task An_hour_missed_is_skipped_never_sent_late()
    {
        await using var factory = new RecapFactory();
        var (_, email) = await Runner(factory, "Africa/Johannesburg");

        // Monday 08:30 in Johannesburg: the sending hour has passed.
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 9, 6, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        factory.Mail.To(email).ShouldBeEmpty();
    }

    [Fact]
    public async Task Every_Monday_sends_the_previous_week_without_a_repeat()
    {
        await using var factory = new RecapFactory();
        var (_, email) = await Runner(factory, "Africa/Johannesburg");

        // Sunday 1 November: never send on Sunday.
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 1, 17, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        factory.Mail.To(email).ShouldBeEmpty();

        // Monday 2 November from 07:00: the week before, once.
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 2, 5, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 2, 6, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        factory.Mail.To(email).ShouldHaveSingleItem().Html.ShouldContain("26 Oct – 1 Nov");

        // Monday 9 November 07:30: the next completed week.
        factory.Time.SetUtcNow(new DateTimeOffset(2026, 11, 9, 5, 30, 0, TimeSpan.Zero));
        await SendDue(factory);
        factory.Mail.To(email).Count.ShouldBe(2);
        factory.Mail.To(email).ShouldContain(m => m.Html.Contains("2 Nov – 8 Nov"));
    }
}
