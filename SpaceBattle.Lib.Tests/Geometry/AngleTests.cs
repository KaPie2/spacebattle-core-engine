using System;
using SpaceBattle.Lib;

namespace SpaceBattle.Lib.Tests;

public class AngleTests
{
    [Fact]
    public void Constructor_ValidatesArrayAndDenominator()
    {
        Assert.Throws<ArgumentNullException>(() => new Angle(null!));
        Assert.Throws<ArgumentException>(() => new Angle(new[] { 1 }));
        Assert.Throws<ArgumentException>(() => new Angle(new[] { 1, 2, 3 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Angle(new[] { 1, 0 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Angle(new[] { 1, -8 }));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Angle(1, 0));
    }

    [Fact]
    public void Constructor_NormalizesPositiveAndNegativeDegrees()
    {
        var negative = new Angle(-1, 8);
        var wrapped = new Angle(15, 8);

        Assert.Equal(7, negative.Degrees);
        Assert.Equal(7, wrapped.Degrees);
        Assert.Equal(negative, wrapped);
        Assert.Equal(negative.GetHashCode(), wrapped.GetHashCode());
    }

    [Fact]
    public void AddingAnglesReturnsCorrectAnswer()
    {
        var angle1 = new Angle(new int[] { 5, 8 });
        var angle2 = new Angle(new int[] { 7, 8 });

        Angle res = angle1 + angle2;
        Assert.Equal(new int[] { 4, 8 }, new int[] { res.Degrees, res.Denominator });
    }

    [Fact]
    public void AddingAngles_ValidatesNullAndIncompatibleDenominators()
    {
        var angle = new Angle(1, 8);

        Assert.Throws<ArgumentNullException>(() => angle + null!);
        Assert.Throws<ArgumentNullException>(() => null! + angle);
        Assert.Throws<ArgumentException>(() => angle + new Angle(1, 16));
    }

    [Fact]
    public void EqualsReturnsTrueIfAnglesAreEqual()
    {
        var angle1 = new Angle(new int[] { 15, 8 });
        var angle2 = new Angle(new int[] { 23, 8 });

        Assert.True(angle1.Equals(angle2));
        Assert.Equal(angle1.GetHashCode(), angle2.GetHashCode());
    }

    [Fact]
    public void EqualsReturnsFalseIfAnglesNotEqual()
    {
        var angle1 = new Angle(new int[] { 1, 8 });
        var angle2 = new Angle(new int[] { 2, 8 });

        Assert.False(angle1.Equals(angle2));
        Assert.False(angle1.Equals(null));
        Assert.False(angle1.Equals("not-an-angle"));
        Assert.False(angle1.Equals(new Angle(1, 16)));
    }

    [Fact]
    public void EqualsAndNotEqualsOperators_HandleNullSafely()
    {
        var angle1 = new Angle(1, 8);
        var angle2 = new Angle(2, 8);
        Angle? nullAngle = null;

        Assert.True(angle1 != angle2);
        Assert.True(nullAngle == null);
        Assert.False(angle1 == nullAngle);
        Assert.False(nullAngle == angle1);
        Assert.True(angle1 != nullAngle);
        Assert.True(nullAngle != angle1);
    }

    [Fact]
    public void EqualsOperatorReturnsTrueIfAnglesEqual()
    {
        var angle1 = new Angle(new int[] { 15, 8 });
        var angle2 = new Angle(new int[] { 23, 8 });

        Assert.True(angle1 == angle2);
    }

    [Fact]
    public void HashCode_AllowsUsingAngleAsDictionaryKey()
    {
        var map = new Dictionary<Angle, string>
        {
            [new Angle(15, 8)] = "seven-eighths"
        };

        Assert.Equal("seven-eighths", map[new Angle(-1, 8)]);
    }

    [Fact]
    public void TrigonometryAndToVelocity_ReturnExpectedValues_WithoutCumulativeDrift()
    {
        var zero = new Angle(0, 8);
        var quarter = new Angle(2, 8);
        var half = new Angle(4, 8);
        var threeQuarters = new Angle(6, 8);

        Assert.Equal(0.0, zero.ToRadians(), 10);
        Assert.Equal(Math.PI / 2.0, quarter.ToRadians(), 10);
        Assert.Equal(1.0, quarter.Sin(), 10);
        Assert.Equal(0.0, quarter.Cos(), 10);

        Assert.Equal(new NVector(10, 0), zero.ToVelocity(10));
        Assert.Equal(new NVector(0, 10), quarter.ToVelocity(10));
        Assert.Equal(new NVector(-10, 0), half.ToVelocity(10));
        Assert.Equal(new NVector(0, -10), threeQuarters.ToVelocity(10));
        Assert.Throws<ArgumentOutOfRangeException>(() => zero.ToVelocity(-1));

        // Проверка отсутствия накопительного дрейфа при 100 полных оборотах
        var step = new Angle(1, 8);
        var current = zero;
        for (int i = 0; i < 800; i++)
        {
            current += step;
        }

        Assert.Equal(zero, current);
        Assert.Equal(new NVector(10, 0), current.ToVelocity(10));
    }
}