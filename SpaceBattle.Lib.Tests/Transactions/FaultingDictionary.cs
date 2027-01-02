namespace SpaceBattle.Lib.Tests;

internal sealed class FaultingDictionary : Dictionary<string, object>, IDictionary<string, object>
{
    public Action<string>? BeforeWrite { get; set; }
    public Action<string>? AfterWrite { get; set; }

    object IDictionary<string, object>.this[string key]
    {
        get => this[key];
        set
        {
            BeforeWrite?.Invoke(key);
            this[key] = value;
            AfterWrite?.Invoke(key);
        }
    }
}
