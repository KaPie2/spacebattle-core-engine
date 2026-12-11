using App;
using Moq;

namespace SpaceBattle.Lib.Tests;

public class BitmaskCollisionCheckerTests : IDisposable
{
    private sealed class TestBody : IMovingObject, IRotatingObject, IShapedObject
    {
        public string Shape { get; set; } = "Point";
        public NVector Position { get; set; } = new(0, 0);
        public NVector Velocity { get; set; } = new(0, 0);
        public Angle Angle { get; set; } = new(new[] { 0, 8 });
        public Angle AngleVelocity { get; set; } = new(new[] { 0, 8 });
    }

    public BitmaskCollisionCheckerTests()
    {
        new App.Scopes.InitCommand().Execute();
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
    }

    public void Dispose()
    {
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Clear").Execute();
    }

    [Fact]
    public void CollisionMaskTable_ValidatesInputsAndBounds()
    {
        Assert.Throws<ArgumentException>(() => new ShapeMask(" ", [(0, 0)]));
        Assert.Throws<ArgumentNullException>(() => new ShapeMask("Point", null!));
        Assert.Throws<ArgumentException>(() => new ShapeMask("Point", Array.Empty<(int, int)>()));

        var point = new ShapeMask("Point", [(0, 0)]);
        Assert.Throws<ArgumentNullException>(() => new CollisionMaskTable(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CollisionMaskTable([point], angleSteps: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => new CollisionMaskTable([point], maxOffset: -1));
        Assert.Throws<ArgumentException>(() => new CollisionMaskTable(Array.Empty<ShapeMask>()));
        Assert.Throws<ArgumentNullException>(() => new CollisionMaskTable(new ShapeMask[] { null! }));
        Assert.Throws<ArgumentException>(() => new CollisionMaskTable([point, point]));

        var table = new CollisionMaskTable([point], angleSteps: 8, maxOffset: 3);
        Assert.Throws<KeyNotFoundException>(() => table.GetShapeId("Unknown"));
        Assert.Throws<KeyNotFoundException>(() => table.GetShapeId(""));
        Assert.Throws<ArgumentNullException>(() => table.NormalizeAngleIndex(null!));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Intersects(-1, 0, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Intersects(0, 8, 0, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Intersects(0, 0, 1, 0, 0, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => table.Intersects(0, 0, 0, -1, 0, 0));
    }

    [Fact]
    public void CollisionMaskTable_PrecomputesRotatedShapes_AndReturnsFalseOutsideMaxOffset()
    {
        var bar = new ShapeMask("Bar", [(-1, 0), (0, 0), (1, 0)]);
        var point = new ShapeMask("Point", [(0, 0)]);
        var table = new CollisionMaskTable([bar, point], angleSteps: 8, maxOffset: 3);

        var deg0 = new Angle(new[] { 0, 8 });
        var deg90 = new Angle(new[] { 2, 8 });

        // Горизонтальный Bar (0°) пересекается с Point по X (+1/-1), но не по Y (+1)
        Assert.True(table.Intersects("Bar", deg0, "Point", deg0, 0, 0));
        Assert.True(table.Intersects("Bar", deg0, "Point", deg0, -1, 0));
        Assert.True(table.Intersects("Bar", deg0, "Point", deg0, 1, 0));
        Assert.False(table.Intersects("Bar", deg0, "Point", deg0, 0, 1));

        // Повернутый на 90° (2/8) Bar пересекается по Y, но не по X
        Assert.True(table.Intersects("Bar", deg90, "Point", deg0, 0, 1));
        Assert.True(table.Intersects("Bar", deg90, "Point", deg0, 0, -1));
        Assert.False(table.Intersects("Bar", deg90, "Point", deg0, 1, 0));

        // Вне MaxOffset lookup сразу возвращает false
        Assert.False(table.Intersects("Bar", deg0, "Point", deg0, 4, 0));
        Assert.False(table.Intersects("Bar", deg0, "Point", deg0, -4, 0));
        Assert.False(table.Intersects("Bar", deg0, "Point", deg0, 0, 4));
        Assert.False(table.Intersects("Bar", deg0, "Point", deg0, 0, -4));
    }

    [Fact]
    public void BitmaskCollisionChecker_ValidatesArguments()
    {
        var point = new ShapeMask("Point", [(0, 0)]);
        var table = new CollisionMaskTable([point], angleSteps: 8, maxOffset: 2);
        Assert.Throws<ArgumentNullException>(() => new BitmaskCollisionChecker(null!));

        var checker = new BitmaskCollisionChecker(table);
        var valid = new TestBody();

        Assert.Throws<ArgumentNullException>(() => checker.HaveCollided(null, valid));
        Assert.Throws<ArgumentNullException>(() => checker.HaveCollided(valid, null));

        var missingPos = new Mock<IMovingObject>();
        missingPos.Setup(m => m.Position).Returns((NVector)null!);
        Assert.Throws<ArgumentNullException>(() => checker.HaveCollided(missingPos.Object, valid));

        var missingVel = new Mock<IMovingObject>();
        missingVel.Setup(m => m.Position).Returns(new NVector(0, 0));
        missingVel.Setup(m => m.Velocity).Returns((NVector)null!);
        Assert.Throws<ArgumentNullException>(() => checker.HaveCollided(missingVel.Object, valid));

        var missingPos2 = new Mock<IMovingObject>();
        missingPos2.Setup(m => m.Position).Returns((NVector)null!);
        Assert.Throws<ArgumentNullException>(() => checker.HaveCollided(valid, missingPos2.Object));

        var missingVel2 = new Mock<IMovingObject>();
        missingVel2.Setup(m => m.Position).Returns(new NVector(0, 0));
        missingVel2.Setup(m => m.Velocity).Returns((NVector)null!);
        Assert.Throws<ArgumentNullException>(() => checker.HaveCollided(valid, missingVel2.Object));

        var oneDim = new TestBody { Position = new NVector(0), Velocity = new NVector(0) };
        Assert.Throws<ArgumentException>(() => checker.HaveCollided(oneDim, valid));
        Assert.Throws<ArgumentException>(() => checker.HaveCollided(valid, oneDim));

        var unshaped = new Mock<IMovingObject>();
        unshaped.Setup(m => m.Position).Returns(new NVector(0, 0));
        unshaped.Setup(m => m.Velocity).Returns(new NVector(0, 0));
        Assert.Throws<ArgumentException>(() => checker.HaveCollided(unshaped.Object, valid));
    }

    [Fact]
    public void BitmaskCollisionChecker_DetectsTunneling_AndRejectsDistantPaths()
    {
        var point = new ShapeMask("Point", [(0, 0)]);
        var table = new CollisionMaskTable([point], angleSteps: 8, maxOffset: 2);
        var checker = new BitmaskCollisionChecker(table);

        // Туннелирование: в начале (dx = -10) и конце (dx = +10) далеко друг от друга, в середине совпадают (dx = 0)
        var fast = new TestBody { Shape = "Point", Position = new NVector(0, 0), Velocity = new NVector(20, 0) };
        var target = new TestBody { Shape = "Point", Position = new NVector(10, 0), Velocity = new NVector(0, 0) };
        Assert.True(checker.HaveCollided(fast, target));

        // Параллельный пролёт на безопасной дистанции (|dy| > MaxOffset на всём пути -> ранний отсев)
        var distantY = new TestBody { Shape = "Point", Position = new NVector(0, 5), Velocity = new NVector(20, 0) };
        Assert.False(checker.HaveCollided(fast, distantY));

        var negativeY = new TestBody { Shape = "Point", Position = new NVector(0, -5), Velocity = new NVector(20, 0) };
        Assert.False(checker.HaveCollided(fast, negativeY));

        var distantLeft = new TestBody { Shape = "Point", Position = new NVector(20, 0), Velocity = new NVector(10, 0) };
        Assert.False(checker.HaveCollided(fast, distantLeft));

        // Быстро пролетающий мимо поперёк в разное время: пути пересекаются в пространстве, но объекты не совпадают по времени
        var cross = new TestBody { Shape = "Point", Position = new NVector(18, -10), Velocity = new NVector(0, 2) };
        Assert.False(checker.HaveCollided(fast, cross));
    }

    [Fact]
    public void BitmaskCollisionChecker_IntegratesWithSpatialGridAndCheckCollisionCommand()
    {
        var scope = Ioc.Resolve<object>("IoC.Scope.Create");
        Ioc.Resolve<App.ICommand>("IoC.Scope.Current.Set", scope).Execute();

        var collisions = new List<(IMovingObject, IMovingObject)>();
        Ioc.Resolve<App.ICommand>(
            "IoC.Register",
            "Commands.CollisionHandler",
            (object[] args) => new ActionCommand(() => collisions.Add(((IMovingObject)args[0], (IMovingObject)args[1])))
        ).Execute();

        var cross = new ShapeMask("Cross", [(0, 0), (-1, 0), (1, 0), (0, -1), (0, 1)]);
        var table = new CollisionMaskTable([cross], angleSteps: 4, maxOffset: 3);
        var checker = new BitmaskCollisionChecker(table);
        var grid = new SpatialGrid(cellSize: 10);

        // Объекты только с IShapedObject (без IRotatingObject -> используется defaultAngle)
        var shapedOnly1 = new ShapedMovingStub { Shape = "Cross", Position = new NVector(0, 0), Velocity = new NVector(0, 0) };
        var shapedOnly2 = new ShapedMovingStub { Shape = "Cross", Position = new NVector(2, 0), Velocity = new NVector(0, 0) };
        var farObject = new ShapedMovingStub { Shape = "Cross", Position = new NVector(50, 50), Velocity = new NVector(0, 0) };

        grid.Add(shapedOnly1);
        grid.Add(shapedOnly2);
        grid.Add(farObject);

        new CheckCollisionCommand(shapedOnly1, grid, checker).Execute();

        Assert.Single(collisions);
        Assert.Same(shapedOnly2, collisions[0].Item2);
    }

    private sealed class ShapedMovingStub : IMovingObject, IShapedObject
    {
        public string Shape { get; set; } = "Cross";
        public NVector Position { get; set; } = new(0, 0);
        public NVector Velocity { get; set; } = new(0, 0);
    }
}
