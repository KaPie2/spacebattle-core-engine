namespace SpaceBattle.Lib;

public interface IFuelMovePolicy
{
    int NextFuelLevel(Ship ship);
}

public sealed class BurnFuelMovePolicy : IFuelMovePolicy
{
    public int NextFuelLevel(Ship ship) => ship.BurnFuelForMove();
}

public sealed class FreeFuelMovePolicy : IFuelMovePolicy
{
    public int NextFuelLevel(Ship ship) => ship.FuelLevel;
}

public interface IMotionRulePolicy
{
    void ValidateMove(NVector from, NVector velocity, NVector to);
}

public sealed class UnboundedMotionPolicy : IMotionRulePolicy
{
    public void ValidateMove(NVector from, NVector velocity, NVector to) { }
}

public sealed class CompositeMotionPolicy(params IMotionRulePolicy[] policies) : IMotionRulePolicy
{
    public void ValidateMove(NVector from, NVector velocity, NVector to)
    {
        foreach (var policy in policies)
            policy.ValidateMove(from, velocity, to);
    }
}

public sealed class MaxStepMotionPolicy(int maxStep) : IMotionRulePolicy
{
    public void ValidateMove(NVector from, NVector velocity, NVector to) =>
        Guard.Require(
            Enumerable.Range(0, velocity.Size).All(i => Math.Abs(velocity[i]) <= maxStep),
            () => new CommandException($"Шаг перемещения превышает допустимый предел {maxStep}."));
}

public sealed class FieldBoundsMotionPolicy(int minX, int maxX, int minY, int maxY) : IMotionRulePolicy
{
    public void ValidateMove(NVector from, NVector velocity, NVector to)
    {
        Guard.Require(to.Size >= 2, () => new CommandException("Для проверки границ поля требуется 2D-позиция."));
        Guard.Require(
            to[0] >= minX && to[0] <= maxX && to[1] >= minY && to[1] <= maxY,
            () => new CommandException($"Позиция [{to[0]}, {to[1]}] выходит за границы поля [{minX}..{maxX}, {minY}..{maxY}]."));
    }
}

public static class ShipHeadingMath
{
    public static double Magnitude(NVector velocity)
    {
        double squared = 0;
        for (var i = 0; i < velocity.Size; i++)
            squared += (double)velocity[i] * velocity[i];
        return Math.Sqrt(squared);
    }

    // Keep legacy transfer payloads identical when the vector already encodes the exact speed.
    public static double? SpeedForSnapshot(NVector velocity, double speed) =>
        speed == Magnitude(velocity) ? null : speed;

    public static NVector AlongHeading(Ship ship, Angle heading)
    {
        Guard.Require(ship.Velocity.Size == 2, () => new ArgumentException("Following the heading requires a 2D velocity."));
        return VectorForSpeed(ship.Speed, heading);
    }

    public static NVector VectorForSpeed(double speed, Angle heading)
    {
        var radians = Math.Tau * heading.Degrees / heading.Denominator;
        return new NVector(
            checked((int)Math.Round(speed * Math.Cos(radians))),
            checked((int)Math.Round(speed * Math.Sin(radians))));
    }

    public static (Ship? HitTarget, int[] Endpoint) FindBeamTarget(
        Ship shooter,
        IEnumerable<Ship> candidates,
        int range,
        double hitRadius = 1.5)
    {
        Guard.Require(shooter.Position.Size >= 2, () => new ArgumentException("Firing requires at least 2D coordinates."));

        var radians = Math.Tau * shooter.Angle.Degrees / shooter.Angle.Denominator;
        var dirX = Math.Cos(radians);
        var dirY = Math.Sin(radians);
        var sx = shooter.Position[0];
        var sy = shooter.Position[1];
        var radiusSq = hitRadius * hitRadius;

        var bestTarget = candidates
            .Where(target => !ReferenceEquals(target, shooter) && target.Health > 0 && target.Position.Size >= 2)
            .Select(target =>
            {
                var dx = (double)target.Position[0] - sx;
                var dy = (double)target.Position[1] - sy;
                var proj = dx * dirX + dy * dirY;
                var perpX = dx - proj * dirX;
                var perpY = dy - proj * dirY;
                return (Target: target, Proj: proj, PerpSq: perpX * perpX + perpY * perpY);
            })
            .Where(hit => hit.Proj >= 0 && hit.Proj <= range && hit.PerpSq <= radiusSq)
            .OrderBy(hit => hit.Proj)
            .Select(hit => hit.Target)
            .FirstOrDefault();

        var endPoint = bestTarget is not null
            ? new[] { bestTarget.Position[0], bestTarget.Position[1] }
            : new[]
            {
                checked((int)Math.Round(sx + range * dirX)),
                checked((int)Math.Round(sy + range * dirY))
            };

        return (bestTarget, endPoint);
    }
}
