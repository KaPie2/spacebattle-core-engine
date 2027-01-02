namespace SpaceBattle.Lib;

internal static class Guard
{
    private static readonly IReadOnlyDictionary<bool, Action<Func<Exception>>> RequireHandlers =
        new Dictionary<bool, Action<Func<Exception>>>
        {
            [true] = _ => { },
            [false] = createError => throw createError()
        };

    private static readonly IReadOnlyDictionary<bool, Action<Action>> ActionHandlers =
        new Dictionary<bool, Action<Action>>
        {
            [true] = action => action(),
            [false] = _ => { }
        };

    internal static void Require(bool condition, Func<Exception> createError) =>
        RequireHandlers[condition](createError);

    internal static void Reject(bool condition, Func<Exception> createError) =>
        RequireHandlers[!condition](createError);

    internal static void When(bool condition, Action action) =>
        ActionHandlers[condition](action);

    internal static T Match<T>(bool condition, Func<T> onTrue, Func<T> onFalse) =>
        condition ? onTrue() : onFalse();
}
