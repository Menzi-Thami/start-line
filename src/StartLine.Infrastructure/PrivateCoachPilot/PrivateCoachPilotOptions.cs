using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Options;
using StartLine.Application.Features.PrivateCoachPilot;

namespace StartLine.Infrastructure.PrivateCoachPilot;

public sealed class PrivateCoachPilotOptions
{
    public const string SectionName = "PrivateCoachPilot";
    public bool Enabled { get; set; }
    public Guid? RunnerId { get; set; }
    public Guid? GarminAssistantRunnerId { get; set; }
}

internal sealed class PrivateCoachPilotSettings(IOptions<PrivateCoachPilotOptions> options) : IPrivateCoachPilotSettings
{
    public bool Enabled => options.Value.Enabled && options.Value.RunnerId is { } id && id != Guid.Empty;
    public Guid? RunnerId => options.Value.RunnerId;
    public Guid? GarminAssistantRunnerId => options.Value.GarminAssistantRunnerId;
}

internal sealed class DataProtectionPrivateCoachPilotProofs(IDataProtectionProvider provider) : IPrivateCoachPilotProofs
{
    private readonly IDataProtector protector = provider.CreateProtector("StartLine.PrivateCoachPilot.Preview.v1");
    public string Protect(string payload) => protector.Protect(payload);
    public string Unprotect(string token) => protector.Unprotect(token);
}
