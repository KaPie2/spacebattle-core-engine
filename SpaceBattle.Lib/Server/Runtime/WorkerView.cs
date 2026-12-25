namespace SpaceBattle.Lib.Server;

public sealed record GameView(string GameId, string WorkerId, int Pending, bool Running, bool Accepting);

public sealed record WorkerView(string WorkerId, int Generation, bool Faulted, int Pending, int Capacity,
    int Executors, int BusyExecutors, IReadOnlyList<GameView> Games)
{
    public int AvailableExecutors => Faulted ? 0 : Executors - BusyExecutors;
}
