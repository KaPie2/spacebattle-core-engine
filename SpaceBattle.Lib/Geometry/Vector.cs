namespace SpaceBattle.Lib;

public class NVector
{
    private readonly int[] _coords;

    public int Size => _coords.Length;

    public int this[int index] => _coords[index];

    public NVector(params int[] coords)
    {
        ArgumentNullException.ThrowIfNull(coords);
        _coords = (int[])coords.Clone();
    }

    public static NVector operator +(NVector a, NVector b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.Size != b.Size)
            throw new ArgumentException("Dimensions are not compatible");

        int[] res = new int[a.Size];
        for (int i = 0; i < a.Size; i++)
        {
            res[i] = a[i] + b[i];
        }

        return new NVector(res);
    }

    public static bool operator ==(NVector? a, NVector? b) =>
        ReferenceEquals(a, b) || (a is not null && b is not null && a.Equals(b));

    public static bool operator !=(NVector? a, NVector? b) => !(a == b);

    public override bool Equals(object? obj) =>
        obj is NVector other && Size == other.Size && _coords.SequenceEqual(other._coords);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (var coord in _coords)
        {
            hash.Add(coord);
        }
        return hash.ToHashCode();
    }
}
