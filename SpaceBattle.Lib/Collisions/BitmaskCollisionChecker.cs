namespace SpaceBattle.Lib;

/// <summary>Narrow-phase проверка коллизий на основе предрассчитанных битовых масок форм и углов с защитой от туннелирования.</summary>
public sealed class BitmaskCollisionChecker : ICollisionChecker
{
    private const int MinVectorDimensions = 2;
    private readonly CollisionMaskTable _table;
    private readonly Angle _defaultAngle;

    public BitmaskCollisionChecker(CollisionMaskTable table, Angle? defaultAngle = null)
    {
        _table = table ?? throw new ArgumentNullException(nameof(table));
        _defaultAngle = defaultAngle ?? new Angle(new[] { 0, table.AngleSteps });
    }

    public bool HaveCollided(IMovingObject? movingObject1, IMovingObject? movingObject2)
    {
        ArgumentNullException.ThrowIfNull(movingObject1);
        ArgumentNullException.ThrowIfNull(movingObject2);

        var p1 = movingObject1.Position ?? throw new ArgumentNullException(nameof(movingObject1.Position));
        var v1 = movingObject1.Velocity ?? throw new ArgumentNullException(nameof(movingObject1.Velocity));
        var p2 = movingObject2.Position ?? throw new ArgumentNullException(nameof(movingObject2.Position));
        var v2 = movingObject2.Velocity ?? throw new ArgumentNullException(nameof(movingObject2.Velocity));

        Guard.Require(
            p1.Size >= MinVectorDimensions && p2.Size >= MinVectorDimensions &&
            v1.Size >= MinVectorDimensions && v2.Size >= MinVectorDimensions,
            () => new ArgumentException("Векторы позиции и скорости должны иметь не менее 2 измерений."));

        var (shape1, angle1) = ResolveMask(movingObject1);
        var (shape2, angle2) = ResolveMask(movingObject2);
        long dx = (long)p1[0] - p2[0];
        long dy = (long)p1[1] - p2[1];
        long vx = (long)v1[0] - v2[0];
        long vy = (long)v1[1] - v2[1];

        // The dominant coordinate advances by exactly one cell per sample.
        // Clip to the lookup window before iterating, even for extreme velocities.
        bool horizontal = Math.Abs(vx) >= Math.Abs(vy);
        long dominant = horizontal ? vx : vy;
        long steps = Math.Abs(dominant);
        long origin = (horizontal ? dx : dy) * Math.Sign(dominant);
        long first = Math.Max(0, -_table.MaxOffset - origin);
        long last = Math.Min(steps, _table.MaxOffset - origin);

        return last >= first && Enumerable.Range(0, checked((int)(last - first + 1)))
            .Any(offset =>
            {
                long step = first + offset;
                long x = Sample(dx, vx, step, steps);
                long y = Sample(dy, vy, step, steps);
                return Math.Abs(x) <= _table.MaxOffset && Math.Abs(y) <= _table.MaxOffset &&
                    _table.Intersects(shape1, angle1, shape2, angle2, (int)x, (int)y);
            });
    }

    private static long Sample(long start, long delta, long step, long steps) =>
        steps == 0
            ? start
            : SampleInterpolated(start, delta, step, steps);

    private static long SampleInterpolated(long start, long delta, long step, long steps)
    {
        // Round the absolute offset to nearest, with ties away from zero.
        Int128 numerator = (Int128)start * steps + (Int128)delta * step;
        return (long)((numerator + Int128.Sign(numerator) * (steps / 2)) / steps);
    }

    private (int Shape, int Angle) ResolveMask(IMovingObject obj)
    {
        var shaped = obj as IShapedObject
            ?? throw new ArgumentException("Объект должен реализовывать IShapedObject для проверки формы.", nameof(obj));

        return (_table.GetShapeId(shaped.Shape), _table.NormalizeAngleIndex(shaped.CollisionAngle ?? _defaultAngle));
    }
}
