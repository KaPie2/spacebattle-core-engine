namespace SpaceBattle.Lib.Server;

public static class SubmissionReasons
{
    public const string ChangingGame = "Game transition in progress.";
    public const string Migrating = "Game is being transferred.";
    public const string DeliveryUncertain = "Remote delivery is uncertain.";
    public const string UnknownGame = "Unknown game.";
    public const string QueueFull = "QueueFull";
    public const string ServerStopped = "ServerStopped";
    public const string UnknownCommand = "UnknownCommand";
    public const string InvalidArguments = "InvalidArguments";
    public const string StaleGeneration = "StaleGeneration";
    public const string ResultChannelUnavailable = "Result channel unavailable.";
    public const string ResultChannelFull = "Result channel full.";
}
