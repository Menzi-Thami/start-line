using Dynastream.Fit;
using StartLine.Application.Features.Workouts;
using StartLine.Domain.Plans;
using FitDateTime = Dynastream.Fit.DateTime;
using FitFile = Dynastream.Fit.File;

namespace StartLine.Infrastructure.Workouts;

/// <summary>
/// Writes a <see cref="StructuredWorkout"/> as a FIT workout file (FileId type Workout, a Workout message and its
/// WorkoutStep messages) with Garmin's FIT SDK, on the server only, as its licence asks. Follows Garmin's "encoding
/// workout files" cookbook: a repeat is a step after its block that points back to the block's first step, and a pace
/// range is a custom speed target in metres a second.
/// </summary>
internal sealed class FitWorkoutFileWriter : IWorkoutFileWriter
{
    /// <summary>The FIT name fields are short on watches; longer names are cut, never the steps.</summary>
    private const int MaxNameLength = 15;

    public byte[] Write(StructuredWorkout workout, DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(workout);
        var steps = new List<WorkoutStepMesg>();
        foreach (var node in workout.Nodes)
        {
            if (node.IsRepeat)
            {
                var first = (uint)steps.Count;
                foreach (var stage in node.Block!) steps.Add(Step(stage, steps.Count));
                var repeat = new WorkoutStepMesg();
                repeat.SetMessageIndex((ushort)steps.Count);
                repeat.SetDurationType(WktStepDuration.RepeatUntilStepsCmplt);
                repeat.SetDurationStep(first);
                repeat.SetTargetType(WktStepTarget.Open);
                repeat.SetRepeatSteps((uint)node.Times);
                steps.Add(repeat);
            }
            else
            {
                steps.Add(Step(node.Stage!, steps.Count));
            }
        }

        var fileId = new FileIdMesg();
        fileId.SetType(FitFile.Workout);
        fileId.SetManufacturer(Manufacturer.Development);
        fileId.SetProduct(0);
        fileId.SetSerialNumber(1);
        fileId.SetTimeCreated(new FitDateTime(createdAt.UtcDateTime));

        var message = new WorkoutMesg();
        message.SetWktName(Name(workout.Name));
        message.SetSport(Sport.Running);
        message.SetSubSport(SubSport.Generic);
        message.SetNumValidSteps((ushort)steps.Count);

        using var stream = new MemoryStream();
        var encoder = new Encode(ProtocolVersion.V20);
        encoder.Open(stream);
        encoder.Write(fileId);
        encoder.Write(message);
        foreach (var step in steps) encoder.Write(step);
        encoder.Close();
        return stream.ToArray();
    }

    private static WorkoutStepMesg Step(WorkoutStage stage, int index)
    {
        var step = new WorkoutStepMesg();
        step.SetMessageIndex((ushort)index);
        step.SetWktStepName(Name(stage.Name));
        step.SetIntensity(stage.Intensity switch
        {
            WorkoutIntensity.WarmUp => Intensity.Warmup,
            WorkoutIntensity.CoolDown => Intensity.Cooldown,
            WorkoutIntensity.Recovery => Intensity.Recovery,
            WorkoutIntensity.Interval => Intensity.Interval,
            _ => Intensity.Active,
        });
        switch (stage.DurationKind)
        {
            case WorkoutDurationKind.Time:
                step.SetDurationType(WktStepDuration.Time);
                step.SetDurationTime((float)stage.DurationValue!.Value);
                break;
            case WorkoutDurationKind.Distance:
                step.SetDurationType(WktStepDuration.Distance);
                step.SetDurationDistance((float)stage.DurationValue!.Value);
                break;
            default:
                step.SetDurationType(WktStepDuration.Open);
                break;
        }

        if (stage.Target is { } target)
        {
            step.SetTargetType(WktStepTarget.Speed);
            step.SetTargetValue(0);
            step.SetCustomTargetSpeedLow((float)target.Low);
            step.SetCustomTargetSpeedHigh((float)target.High);
        }
        else
        {
            step.SetTargetType(WktStepTarget.Open);
        }

        if (stage.Note is { Length: > 0 } note) step.SetNotes(note);
        return step;
    }

    private static string Name(string name) => name.Length <= MaxNameLength ? name : name[..MaxNameLength].TrimEnd();
}
