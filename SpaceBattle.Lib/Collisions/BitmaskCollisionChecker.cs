namespace SpaceBattle.Lib;

/// <summary>Narrow-phase проверка коллизий на основе предрасчитанных битовых масок форм и углов с защитой от туннелирования.</summary>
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
        if (movingObject1 is null)
        {
            throw new ArgumentNullException(nameof(movingObject1));
        }

        if (movingObject2 is null)
        {
            throw new ArgumentNullException(nameof(movingObject2));
        }

        var p1 = movingObject1.Position ?? throw new ArgumentNullException(nameof(movingObject1.Position));
        var v1 = movingObject1.Velocity ?? throw new ArgumentNullException(nameof(movingObject1.Velocity));
        var p2 = movingObject2.Position ?? throw new ArgumentNullException(nameof(movingObject2.Position));
        var v2 = movingObject2.Velocity ?? throw new ArgumentNullException(nameof(movingObject2.Velocity));

        if (p1.Size < MinVectorDimensions || p2.Size < MinVectorDimensions ||
            v1.Size < MinVectorDimensions || v2.Size < MinVectorDimensions)
        {
            throw new ArgumentException("Векторы позиции и скорости должны иметь не менее 2 измерений.");
        }

        int shape1 = _table.GetShapeId(ExtractShape(movingObject1));
        int shape2 = _table.GetShapeId(ExtractShape(movingObject2));
        int angle1 = _table.NormalizeAngleIndex(ExtractAngle(movingObject1));
        int angle2 = _table.NormalizeAngleIndex(ExtractAngle(movingObject2));

        int dx0 = p1[0] - p2[0];
        int dy0 = p1[1] - p2[1];
        int dvx = v1[0] - v2[0];
        int dvy = v1[1] - v2[1];
        int dx1 = dx0 + dvx;
        int dy1 = dy0 + dvy;

        int max = _table.MaxOffset;
        if ((dx0 < -max && dx1 < -max) || (dx0 > max && dx1 > max) ||
            (dy0 < -max && dy1 < -max) || (dy0 > max && dy1 > max))
        {
            return false;
        }

        int steps = Math.Max(1, Math.Max(Math.Abs(dvx), Math.Abs(dvy)));
        for (int step = 0; step <= steps; step++)
        {
            int dx = (int)Math.Round(dx0 + ((double)dvx * step / steps), MidpointRounding.AwayFromZero);
            int dy = (int)Math.Round(dy0 + ((double)dvy * step / steps), MidpointRounding.AwayFromZero);
            if (_table.Intersects(shape1, angle1, shape2, angle2, dx, dy))
            {
                return true;
            }
        }

        return false;
    }

    private static string ExtractShape(IMovingObject obj)
    {
        if (obj is IShapedObject shaped)
        {
            return shaped.Shape;
        }

        throw new ArgumentException("Объект должен реализовывать IShapedObject для проверки формы.", nameof(obj));
    }

    private Angle ExtractAngle(IMovingObject obj)
    {
        return obj is IRotatingObject rotating && rotating.Angle is not null
            ? rotating.Angle
            : _defaultAngle;
    }
}
