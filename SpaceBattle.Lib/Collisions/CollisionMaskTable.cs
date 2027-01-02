namespace SpaceBattle.Lib;

public interface IShapedObject
{
    string Shape { get; }
    Angle? CollisionAngle => (this as IRotatingObject)?.Angle;
}

public sealed class ShapeMask
{
    public string Name { get; }
    public IReadOnlyList<(int X, int Y)> Cells { get; }

    public ShapeMask(string name, IEnumerable<(int X, int Y)> cells)
    {
        Guard.Reject(string.IsNullOrWhiteSpace(name), () => new ArgumentException("Имя формы не может быть пустым.", nameof(name)));
        ArgumentNullException.ThrowIfNull(cells);
        var list = cells.Distinct().ToArray();
        Guard.Require(list.Length > 0, () => new ArgumentException("Форма должна содержать хотя бы одну ячейку.", nameof(cells)));

        Name = name;
        Cells = Array.AsReadOnly(list);
    }
}

/// <summary>Предрассчитанная таблица пересечений дискретных форм под разными углами и смещениями (O(1) lookup).</summary>
public sealed class CollisionMaskTable
{
    private readonly Dictionary<string, int> _shapeIds = new(StringComparer.Ordinal);
    private readonly int _shapeCount;
    private readonly int _angleSteps;
    private readonly int _maxOffset;
    private readonly int _offsetSpan;
    private readonly bool[] _table;

    public int AngleSteps => _angleSteps;
    public int MaxOffset => _maxOffset;

    public CollisionMaskTable(IEnumerable<ShapeMask> shapes, int angleSteps = 8, int maxOffset = 4)
    {
        ArgumentNullException.ThrowIfNull(shapes);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(angleSteps);
        ArgumentOutOfRangeException.ThrowIfNegative(maxOffset);

        var shapeList = shapes.ToArray();
        Guard.Require(shapeList.Length > 0, () => new ArgumentException("Необходимо задать хотя бы одну форму.", nameof(shapes)));

        _shapeCount = shapeList.Length;
        _angleSteps = angleSteps;
        _maxOffset = maxOffset;
        // Bound the dense table to 4096² boolean entries before allocating any masks.
        Guard.Reject(
            (Int128)_shapeCount * angleSteps * (2L * maxOffset + 1) > 4096,
            () => new ArgumentOutOfRangeException(nameof(shapes), "Collision table exceeds 16 Mi entries."));
        _offsetSpan = (maxOffset * 2) + 1;

        var rotated = new HashSet<(int X, int Y)>[_shapeCount, _angleSteps];
        for (int s = 0; s < _shapeCount; s++)
        {
            var shape = shapeList[s] ?? throw new ArgumentNullException(nameof(shapes));
            Guard.Require(_shapeIds.TryAdd(shape.Name, s), () => new ArgumentException($"Форма '{shape.Name}' уже зарегистрирована.", nameof(shapes)));

            for (int a = 0; a < _angleSteps; a++)
            {
                rotated[s, a] = RotateCells(shape.Cells, a, _angleSteps);
            }
        }

        int totalEntries = _shapeCount * _angleSteps * _shapeCount * _angleSteps * _offsetSpan * _offsetSpan;
        _table = new bool[totalEntries];

        var pairs =
            from s1 in Enumerable.Range(0, _shapeCount)
            from a1 in Enumerable.Range(0, _angleSteps)
            from s2 in Enumerable.Range(0, _shapeCount)
            from a2 in Enumerable.Range(0, _angleSteps)
            from cell1 in rotated[s1, a1]
            from cell2 in rotated[s2, a2]
            select (s1, a1, s2, a2, dx: (long)cell2.X - cell1.X, dy: (long)cell2.Y - cell1.Y);

        foreach (var (s1, a1, s2, a2, dx, dy) in pairs)
        {
            Guard.Reject(
                Math.Abs(dx) > maxOffset || Math.Abs(dy) > maxOffset,
                () => new ArgumentOutOfRangeException(nameof(maxOffset), "Offset range truncates the rotated masks."));
            _table[GetIndex(s1, a1, s2, a2, (int)dx, (int)dy)] = true;
        }
    }

    public int GetShapeId(string shapeName)
    {
        Guard.Require(
            !string.IsNullOrWhiteSpace(shapeName) && _shapeIds.TryGetValue(shapeName, out var id),
            () => new KeyNotFoundException($"Форма '{shapeName}' не зарегистрирована в таблице коллизий."));

        return _shapeIds[shapeName];
    }

    public int NormalizeAngleIndex(Angle angle)
    {
        ArgumentNullException.ThrowIfNull(angle);
        int index = (int)Math.Round((double)angle.Degrees * _angleSteps / angle.Denominator, MidpointRounding.AwayFromZero);
        return ((index % _angleSteps) + _angleSteps) % _angleSteps;
    }

    public bool Intersects(string shape1, Angle angle1, string shape2, Angle angle2, int dx, int dy) =>
        Intersects(
            GetShapeId(shape1),
            NormalizeAngleIndex(angle1),
            GetShapeId(shape2),
            NormalizeAngleIndex(angle2),
            dx,
            dy);

    public bool Intersects(int shapeId1, int angleIndex1, int shapeId2, int angleIndex2, int dx, int dy)
    {
        Guard.Reject(
            (uint)shapeId1 >= (uint)_shapeCount || (uint)shapeId2 >= (uint)_shapeCount ||
            (uint)angleIndex1 >= (uint)_angleSteps || (uint)angleIndex2 >= (uint)_angleSteps,
            () => new ArgumentOutOfRangeException(nameof(shapeId1), "Индекс формы или угла вне диапазона таблицы."));

        bool withinBounds = dx >= -_maxOffset && dx <= _maxOffset && dy >= -_maxOffset && dy <= _maxOffset;
        return withinBounds && _table[GetIndex(shapeId1, angleIndex1, shapeId2, angleIndex2, dx, dy)];
    }

    private int GetIndex(int s1, int a1, int s2, int a2, int dx, int dy)
    {
        int pair = (((((s1 * _angleSteps) + a1) * _shapeCount) + s2) * _angleSteps) + a2;
        return (((pair * _offsetSpan) + (dx + _maxOffset)) * _offsetSpan) + (dy + _maxOffset);
    }

    private static HashSet<(int X, int Y)> RotateCells(IReadOnlyList<(int X, int Y)> cells, int angleIndex, int angleSteps)
    {
        double rad = 2.0 * Math.PI * angleIndex / angleSteps;
        double cos = Math.Cos(rad);
        double sin = Math.Sin(rad);

        var result = new HashSet<(int X, int Y)>(cells.Count);
        foreach (var (x, y) in cells)
        {
            int rx = checked((int)Math.Round((x * cos) - (y * sin), MidpointRounding.AwayFromZero));
            int ry = checked((int)Math.Round((x * sin) + (y * cos), MidpointRounding.AwayFromZero));
            result.Add((rx, ry));
        }

        return result;
    }
}
