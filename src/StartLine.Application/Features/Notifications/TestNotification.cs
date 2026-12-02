using System.Security.Cryptography;
using FluentValidation;
using Microsoft.EntityFrameworkCore;
using StartLine.Application.Common;
using StartLine.Application.Common.Dispatcher;
using StartLine.Application.Common.Exceptions;
using StartLine.Application.Features.Account;

namespace StartLine.Application.Features.Notifications;

public enum TestNotificationStatus { Accepted, SubscriptionExpired, PushUnavailable, ConnectionBroken }

/// <summary>Acceptance by the push service never establishes display on the phone.</summary>
public sealed record TestNotificationDto(TestNotificationStatus Status);

public sealed record TestNotificationRequest(string DeviceKey);

public sealed record SendTestNotificationCommand(Guid Id, string DeviceKey) : IRequest<TestNotificationDto>;

internal sealed class SendTestNotificationValidator : AbstractValidator<SendTestNotificationCommand>
{
    public SendTestNotificationValidator() => RuleFor(c => c.DeviceKey).NotEmpty().Matches("^[a-f0-9]{64}$");
}

internal sealed class SendTestNotificationHandler(IApplicationDbContext db, CurrentRunner current, IPushSettings settings,
    IPushAddressProtector protector, IPushSender sender, TimeProvider time)
    : IRequestHandler<SendTestNotificationCommand, TestNotificationDto>
{
    public async Task<TestNotificationDto> Handle(SendTestNotificationCommand request, CancellationToken cancellationToken)
    {
        if (!settings.IsEnabled) throw new ConflictException("reminders_unavailable", "Notification delivery is not available yet.");
        var runner = await current.RequireConsentedAsync(cancellationToken);
        var device = await db.PushSubscriptions.SingleOrDefaultAsync(d => d.Id == request.Id && d.RunnerId == runner.Id
            && d.DeviceKey == request.DeviceKey, cancellationToken)
            ?? throw new ConflictException("reminders_expired", "This device is no longer registered. Repair its notification connection first.");
        if (!device.TryClaimManualTest(time.GetUtcNow())) throw Cooldown();
        // Claim before sending, across processes and restarts. A lost response is never automatically replayed.
        try { await db.SaveChangesAsync(cancellationToken); }
        catch (DbUpdateConcurrencyException) { throw Cooldown(); }

        try
        {
            var address = new PushAddress(protector.Unprotect(device.Endpoint), protector.Unprotect(device.P256dh), protector.Unprotect(device.Auth));
            // A deliberate test bypasses quiet hours and categories, and does not need a plan or a run.
            var accepted = await sender.SendAsync(address, new("Taperday test notification",
                "Your notification connection is working. Tap to return to Account.", "/?view=account&settings=notifications", "taperday-device-test"), cancellationToken);
            if (accepted) return new(TestNotificationStatus.Accepted);
            // Do not delete a concurrent repair of this device's address.
            await db.PushSubscriptions.Where(d => d.Id == device.Id && d.Version == device.Version).ExecuteDeleteAsync(cancellationToken);
            return new(TestNotificationStatus.SubscriptionExpired);
        }
        catch (PushUnavailableException) { return new(TestNotificationStatus.PushUnavailable); }
        catch (CryptographicException) { return new(TestNotificationStatus.ConnectionBroken); }
    }

    private static ConflictException Cooldown() => new("notification_test_cooldown", "Wait one minute before sending another test notification.");
}
