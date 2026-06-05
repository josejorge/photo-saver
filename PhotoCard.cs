using SkiaSharp;

namespace PhotoSaver;

public enum CardState { Flying, Resting, FadingOut }

public sealed class PhotoCard
{
    public SKBitmap Photo { get; init; } = null!;

    // Current animated state
    public float X        { get; set; }
    public float Y        { get; set; }
    public float Rotation { get; set; }
    public float Scale    { get; set; } = 1f;
    public float Alpha    { get; set; } = 1f;

    // Animation source
    public float StartX        { get; init; }
    public float StartY        { get; init; }
    public float StartRotation { get; init; }

    // Animation target
    public float TargetX        { get; init; }
    public float TargetY        { get; init; }
    public float TargetRotation { get; init; }

    public DateTime LaunchTime     { get; init; }
    public double   FlightDuration { get; init; }

    public int       ZOrder        { get; init; }
    public CardState State         { get; set; } = CardState.Flying;
    public DateTime  FadeStartTime { get; set; } = DateTime.MinValue;
}
