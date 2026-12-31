using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using StartLine.Domain.Plans;
using StartLine.Domain.Running;

namespace StartLine.Infrastructure.Persistence;

/// <summary>How past sessions are stored: names rather than numbers for every kind, so a new one never renames an old session.</summary>
internal static class PastTrainingJson
{
    private static readonly JsonSerializerOptions Options = new()
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        IgnoreReadOnlyProperties = false,
        Converters = { new JsonStringEnumConverter(), new PaceConverter(), new StepsConverter() },
    };

    public static void Property(PropertyBuilder<PastTraining?> property) => property.HasColumnType("nvarchar(max)").HasConversion(
        value => value == null ? null : Write(value),
        json => json == null ? null : Read(json))
        .Metadata.SetValueComparer(new ValueComparer<PastTraining?>(
            (a, b) => (a == null ? null : Write(a)) == (b == null ? null : Write(b)),
            value => value == null ? 0 : value.Until.GetHashCode(),
            value => value));

    public static void Property(PropertyBuilder<IReadOnlyList<RunOnAnotherDay>> property) => property.HasColumnType("nvarchar(max)").HasConversion(
        value => JsonSerializer.Serialize(value, Options),
        json => JsonSerializer.Deserialize<IReadOnlyList<RunOnAnotherDay>>(json, Options)!)
        .Metadata.SetValueComparer(new ValueComparer<IReadOnlyList<RunOnAnotherDay>>(
            (a, b) => JsonSerializer.Serialize(a, Options) == JsonSerializer.Serialize(b, Options),
            value => value.Count,
            value => value));

    public static string Write(PastTraining value) => JsonSerializer.Serialize(value, Options);

    public static PastTraining Read(string json) => JsonSerializer.Deserialize<PastTraining>(json, Options)!;

    private sealed class PaceConverter : JsonConverter<Pace>
    {
        public override Pace Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => Pace.FromSecondsPerKilometre(reader.GetDouble());
        public override void Write(Utf8JsonWriter writer, Pace value, JsonSerializerOptions options) => writer.WriteNumberValue(value.SecondsPerKilometre);
    }

    private sealed class StepsConverter : JsonConverter<SessionSteps>
    {
        public override SessionSteps Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) => new(JsonSerializer.Deserialize<SessionStep[]>(ref reader, options)!);
        public override void Write(Utf8JsonWriter writer, SessionSteps value, JsonSerializerOptions options) => JsonSerializer.Serialize(writer, value.ToArray(), options);
    }
}
