using System.Reflection;

namespace SpaceBattle.Lib;

internal static class AdapterRegistrationBuilder
{
    internal static ICommand Build(Type interfaceType)
    {
        var sourceCode = new AdapterCodeGenerator().Generate(interfaceType);
        var registrationSource = AdapterCodeGenerator.GenerateRegistration(interfaceType);
        var registrationClass = AdapterCodeGenerator.GetRegistrationClassName(interfaceType);
        var fullClassName = $"SpaceBattle.Lib.Generated.{registrationClass}";

        var registrationType = AdapterRegistrationCache.Shared.GetOrCompile(
            interfaceType,
            sourceCode,
            registrationSource,
            () => new AdapterCompiler().Compile(new[] { sourceCode, registrationSource }, fullClassName));

        return (ICommand)Activator.CreateInstance(registrationType, sourceCode, GetAttributeStrategies(interfaceType))!;
    }

    private static IReadOnlyList<(string Key, Func<object[], object> Strategy)> GetAttributeStrategies(Type interfaceType) =>
        AdapterCodeGenerator.GetAdapterProperties(interfaceType)
            .Select(property => property.GetCustomAttribute<AdapterAttribute>())
            .Where(attribute => attribute is { StrategyType: not null } && !string.IsNullOrEmpty(attribute.MethodName))
            .Select(attribute => new
            {
                attribute!.DependencyKey,
                Method = attribute.StrategyType.GetMethod(attribute.MethodName, BindingFlags.Public | BindingFlags.Static)
            })
            .Where(entry => entry.Method is not null)
            .Select(entry => (
                entry.DependencyKey,
                (Func<object[], object>)(args => entry.Method!.Invoke(null, new object[] { args })!)))
            .ToArray();
}
