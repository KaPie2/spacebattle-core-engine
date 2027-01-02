using App;

namespace SpaceBattle.Lib;

public class CheckCollisionCommand : ICommand
{
    private readonly IMovingObject _obj;
    private readonly IMovingObject _trajectory;
    private readonly ISpatialGrid _grid;
    private readonly ICollisionChecker _checker;

    public CheckCollisionCommand(
        IMovingObject obj,
        ISpatialGrid grid,
        ICollisionChecker checker,
        IMovingObject? trajectory = null)
    {
        _obj = obj ?? throw new ArgumentNullException(nameof(obj));
        _trajectory = trajectory ?? obj;
        _grid = grid ?? throw new ArgumentNullException(nameof(grid));
        _checker = checker ?? throw new ArgumentNullException(nameof(checker));
    }

    public void Execute()
    {
        var candidates = _grid.GetCandidates(_trajectory);
        foreach (var candidate in candidates)
        {
            // The grid holds live objects, while the query may describe a completed step.
            if (!ReferenceEquals(candidate, _obj) && _checker.HaveCollided(_trajectory, candidate))
            {
                Ioc.Resolve<ICommand>("Commands.CollisionHandler", _obj, candidate).Execute();
            }
        }
    }
}
