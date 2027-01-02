namespace SpaceBattle.Lib;

/// <summary>A turn has Denominator discrete steps. Only a 360-step scale uses degrees.</summary>
public sealed class Angle : IEquatable<Angle>
{
    public int Degrees { get; }
    public int Denominator { get; }

    // Angular velocity uses the same units, but its signed increment must round-trip.
    internal int SignedSteps { get; }

    public Angle(int[] degrees)
    {
        ArgumentNullException.ThrowIfNull(degrees);
        if (degrees.Length != 2)
            throw new ArgumentException("Expected [steps, stepsPerTurn].", nameof(degrees));
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(degrees[1], nameof(degrees));

        Denominator = degrees[1];
        SignedSteps = degrees[0];
        var remainder = SignedSteps % Denominator;
        Degrees = remainder < 0 ? remainder + Denominator : remainder;
    }

    public static Angle operator +(Angle a, Angle b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Denominator != b.Denominator)
            throw new ArgumentException("angles not compatible");

        var steps = (int)(((long)a.Degrees + b.Degrees) % a.Denominator);
        return new Angle([steps, a.Denominator]);
    }

    public bool Equals(Angle? other) =>
        other is not null && Degrees == other.Degrees && Denominator == other.Denominator;

    public override bool Equals(object? obj) => obj is Angle angle && Equals(angle);
    public override int GetHashCode() => HashCode.Combine(Degrees, Denominator);
    public static bool operator ==(Angle? a, Angle? b) => Equals(a, b);
    public static bool operator !=(Angle? a, Angle? b) => !(a == b);
}
