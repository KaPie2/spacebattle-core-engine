namespace SpaceBattle.Lib;

public class Angle
{
    public int Degrees { get; }
    public int Denominator { get; }

    public Angle(int[] degrees)
    {
        if (degrees is null)
        {
            throw new ArgumentNullException(nameof(degrees));
        }

        if (degrees.Length != 2)
        {
            throw new ArgumentException("Угол должен задаваться двумя значениями: числителем и знаменателем.", nameof(degrees));
        }

        if (degrees[1] <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(degrees), "Знаменатель угла должен быть положительным.");
        }

        Denominator = degrees[1];
        Degrees = Normalize(degrees[0], Denominator);
    }

    public Angle(int degrees, int denominator)
        : this(new[] { degrees, denominator })
    {
    }

    private static int Normalize(long degrees, int denominator)
    {
        return (int)(((degrees % denominator) + denominator) % denominator);
    }

    public static Angle operator +(Angle a, Angle b)
    {
        if (a is null)
        {
            throw new ArgumentNullException(nameof(a));
        }

        if (b is null)
        {
            throw new ArgumentNullException(nameof(b));
        }

        if (a.Denominator != b.Denominator)
        {
            throw new ArgumentException("angles not compatible");
        }

        return new Angle(Normalize((long)a.Degrees + b.Degrees, a.Denominator), a.Denominator);
    }

    public override bool Equals(object? obj)
    {
        return obj is Angle other && Denominator == other.Denominator && Degrees == other.Degrees;
    }

    public static bool operator ==(Angle? a, Angle? b)
    {
        return ReferenceEquals(a, b) || (a is not null && a.Equals(b));
    }

    public static bool operator !=(Angle? a, Angle? b)
    {
        return !(a == b);
    }

    public override int GetHashCode()
    {
        return HashCode.Combine(Degrees, Denominator);
    }

    public double ToRadians() => 2.0 * Math.PI * Degrees / Denominator;

    public double Sin() => Math.Sin(ToRadians());

    public double Cos() => Math.Cos(ToRadians());

    public NVector ToVelocity(int speed)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(speed);
        int vx = (int)Math.Round(speed * Cos(), MidpointRounding.AwayFromZero);
        int vy = (int)Math.Round(speed * Sin(), MidpointRounding.AwayFromZero);
        return new NVector(vx, vy);
    }
}