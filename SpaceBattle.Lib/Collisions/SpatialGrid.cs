namespace SpaceBattle.Lib;

public class SpatialGrid : ISpatialGrid
{
    public const int DefaultCellSize = 50;
    private const int MinVectorDimensions = 2;
    private const int NeighborOffsetMin = -1;
    private const int NeighborOffsetMax = 1;

    public int CellSize { get; }
    private readonly Dictionary<GridPoint, HashSet<IMovingObject>> _grid = new();
    private readonly Dictionary<IMovingObject, HashSet<GridPoint>> _objectCells = new(ReferenceEqualityComparer.Instance);

    public SpatialGrid(int cellSize = DefaultCellSize)
    {
        Guard.Require(cellSize > 0, () => new ArgumentException("Cell size must be positive", nameof(cellSize)));
        CellSize = cellSize;
    }

    public GridPoint GetCell(NVector? position)
    {
        ArgumentNullException.ThrowIfNull(position);
        Guard.Require(position.Size >= MinVectorDimensions, () => new ArgumentException("Position must have at least 2 dimensions", nameof(position)));

        int cellX = (int)Math.Floor((double)position[0] / CellSize);
        int cellY = (int)Math.Floor((double)position[1] / CellSize);
        return new GridPoint(cellX, cellY);
    }

    public IEnumerable<GridPoint> GetRayCells(NVector? start, NVector? velocity)
    {
        ArgumentNullException.ThrowIfNull(start);
        ArgumentNullException.ThrowIfNull(velocity);
        Guard.Require(
            start.Size >= MinVectorDimensions && velocity.Size >= MinVectorDimensions,
            () => new ArgumentException("Vectors must have at least 2 dimensions"));

        var x0 = start[0];
        var y0 = start[1];
        var x1 = x0 + velocity[0];
        var y1 = y0 + velocity[1];

        var startCellX = (int)Math.Floor((double)x0 / CellSize);
        var startCellY = (int)Math.Floor((double)y0 / CellSize);
        var endCellX = (int)Math.Floor((double)x1 / CellSize);
        var endCellY = (int)Math.Floor((double)y1 / CellSize);

        var cells = new HashSet<GridPoint>
        {
            new(startCellX, startCellY),
            new(endCellX, endCellY)
        };

        int dx = Math.Abs(endCellX - startCellX);
        int dy = Math.Abs(endCellY - startCellY);
        int sx = startCellX < endCellX ? 1 : -1;
        int sy = startCellY < endCellY ? 1 : -1;
        int err = dx - dy;

        int curX = startCellX;
        int curY = startCellY;

        while (curX != endCellX || curY != endCellY)
        {
            int e2 = 2 * err;
            int stepX = e2 > -dy ? 1 : 0;
            int stepY = e2 < dx ? 1 : 0;
            err += (stepY * dx) - (stepX * dy);
            curX += stepX * sx;
            curY += stepY * sy;
            cells.Add(new GridPoint(curX, curY));
        }

        return cells;
    }

    public void Add(IMovingObject? obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        Remove(obj);

        var cells = GetRayCells(obj.Position, obj.Velocity).ToHashSet();
        _objectCells[obj] = cells;

        foreach (var cell in cells)
        {
            var list = GetOrCreateBucket(cell);
            list.Add(obj);
        }
    }

    private HashSet<IMovingObject> GetOrCreateBucket(GridPoint cell)
    {
        return _grid.TryGetValue(cell, out var existing)
            ? existing
            : (_grid[cell] = new HashSet<IMovingObject>(ReferenceEqualityComparer.Instance));
    }

    public void Remove(IMovingObject? obj)
    {
        ArgumentNullException.ThrowIfNull(obj);
        Guard.When(_objectCells.TryGetValue(obj, out var cells), () => RemoveFromCells(obj, cells!));
    }

    private void RemoveFromCells(IMovingObject obj, HashSet<GridPoint> cells)
    {
        foreach (var cell in cells)
        {
            Guard.When(_grid.TryGetValue(cell, out var list), () =>
            {
                list!.Remove(obj);
                Guard.When(list.Count == 0, () => _grid.Remove(cell));
            });
        }
        _objectCells.Remove(obj);
    }

    public IReadOnlyCollection<IMovingObject> GetCandidates(IMovingObject? obj)
    {
        ArgumentNullException.ThrowIfNull(obj);

        var candidates = new HashSet<IMovingObject>(ReferenceEqualityComparer.Instance);
        var neighborOffsets =
            from cell in GetRayCells(obj.Position, obj.Velocity)
            from dx in Enumerable.Range(NeighborOffsetMin, NeighborOffsetMax - NeighborOffsetMin + 1)
            from dy in Enumerable.Range(NeighborOffsetMin, NeighborOffsetMax - NeighborOffsetMin + 1)
            select new GridPoint(cell.X + dx, cell.Y + dy);

        foreach (var neighbor in neighborOffsets)
        {
            Guard.When(_grid.TryGetValue(neighbor, out var list), () =>
            {
                foreach (var other in list!.Where(other => !ReferenceEquals(other, obj)))
                {
                    candidates.Add(other);
                }
            });
        }

        return candidates;
    }
}
