using System;
using System.Reflection;
using Moq;
using SpaceBattle.Lib;

namespace SpaceBattle.Lib.Tests;

public class AngleTests
{
    [Fact]
    public void EquivalentStepsAreOneDictionaryKey()
    {
        var angle = new Angle([-1, 360]);
        var map = new Dictionary<Angle, string> { [angle] = "north" };
        Assert.Equal(359, angle.Degrees);
        Assert.True(angle == new Angle([719, 360]));
        Assert.Equal("north", map[new Angle([359, 360])]);
        Assert.True(angle != null);
        Assert.False(null == angle);
        Assert.NotEqual(angle, new Angle([-1, 8]));
        Assert.Throws<ArgumentException>(() => { _ = angle! + new Angle([1, 8]); });
    }

    [Fact]
    public void InvalidAngleFailsAtConstruction()
    {
        Assert.Throws<ArgumentNullException>(() => new Angle(null!));
        Assert.Throws<ArgumentException>(() => new Angle([1]));
        Assert.Throws<ArgumentException>(() => new Angle([1, 2, 3]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Angle([1, 0]));
        Assert.Throws<ArgumentOutOfRangeException>(() => new Angle([1, -8]));
    }

    [Fact]
    public void LargeStepsWrapWithoutIntegerOverflow()
    {
        var step = new Angle([int.MinValue, int.MaxValue]);
        Assert.Equal(int.MaxValue - 2, (step + step).Degrees);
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
    public void EqualsReturnsTrueIfAnglesAreEqual()
    {
        var angle1 = new Angle(new int[] { 15, 8 });
        var angle2 = new Angle(new int[] { 23, 8 });

        Assert.True(angle1.Equals(angle2));
    }

    [Fact]
    public void EqualsReturnsFalseIfAnglesNotEqual()
    {
        var angle1 = new Angle(new int[] { 1, 8 });
        var angle2 = new Angle(new int[] { 2, 8 });

        Assert.False(angle1.Equals(angle2));
    }

    [Fact]
    public void EqualsOperatorReturnsTrueIfAnglesNotEqual()
    {
        var angle1 = new Angle(new int[] { 1, 8 });
        var angle2 = new Angle(new int[] { 2, 8 });

        Assert.True(angle1 != angle2);
    }

    [Fact]
    public void EqualsOperatorReturnsTrueIfAnglesEqual()
    {
        var angle1 = new Angle(new int[] { 15, 8 });
        var angle2 = new Angle(new int[] { 23, 8 });

        Assert.True(angle1 == angle2);
    }
}
