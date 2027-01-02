using System.Reflection;
using System.Text;
using App;

namespace SpaceBattle.Lib;

public class AdapterCodeGenerator
{
    private static readonly IReadOnlyList<(Func<Type, bool> Fails, Func<Type, Exception> CreateError)> InterfaceRules =
        new List<(Func<Type, bool>, Func<Type, Exception>)>
        {
            (type => type is null, _ => new ArgumentNullException("interfaceType")),
            (type => !type.IsInterface, _ => new ArgumentException("Целевой тип обязан быть интерфейсом.", "interfaceType")),
            (type => type.IsGenericTypeDefinition, type => new NotSupportedException($"Открытый generic-интерфейс '{type.Name}' не поддерживается.")),
            (type => SelfAndParents(type).Any(t => t.GetEvents().Length > 0), type => new NotSupportedException($"События интерфейса '{type.Name}' не поддерживаются генератором адаптеров.")),
            (type => GetAdapterProperties(type).Any(p => p.GetIndexParameters().Length > 0), type => new NotSupportedException($"Индексаторы интерфейса '{type.Name}' не поддерживаются генератором адаптеров.")),
            (type => GetAdapterProperties(type).Any(HasInitOnlySetter), type => new NotSupportedException($"Init-свойства интерфейса '{type.Name}' не поддерживаются генератором адаптеров.")),
            (type => SelfAndParents(type).SelectMany(t => t.GetMethods()).Any(m => !m.IsSpecialName), type => new NotSupportedException($"Методы интерфейса '{type.Name}' не поддерживаются генератором адаптеров: допустимы только свойства без параметров."))
        };

    private static readonly IReadOnlyList<(Func<PropertyInfo, bool> Matches, Func<Type, PropertyInfo, string, string, string> Emit)> AccessorEmitters =
        new List<(Func<PropertyInfo, bool>, Func<Type, PropertyInfo, string, string, string>)>
        {
            (
                prop => prop.CanRead,
                (interfaceType, prop, getterTemplate, _) =>
                {
                    var key = prop.GetCustomAttribute<AdapterAttribute>()?.DependencyKey ?? $"{interfaceType.Name}.{prop.Name}.Get";
                    return getterTemplate
                        .Replace("{{PropertyType}}", FormatTypeName(prop.PropertyType))
                        .Replace("{{DependencyKey}}", key);
                }
            ),
            (
                prop => prop.CanWrite,
                (interfaceType, prop, _, setterTemplate) =>
                    setterTemplate.Replace("{{DependencyKey}}", $"{interfaceType.Name}.{prop.Name}.Set")
            )
        };

    private static readonly IReadOnlyDictionary<bool, Func<string, string>> FactoryPlaceholderHandlers =
        new Dictionary<bool, Func<string, string>>
        {
            [true] = template => template.Replace("{{Factory}}", ReadTemplate("AdapterFactoryTemplate.txt").TrimEnd()),
            [false] = template => template
        };

    private static readonly IReadOnlyDictionary<bool, Action> PropertyMarkerValidation =
        new Dictionary<bool, Action>
        {
            [true] = () => { },
            [false] = () => throw new InvalidDataException("В AdapterPropertyTemplate.txt должны быть секции GetterTemplate и SetterTemplate в указанном порядке.")
        };

    private readonly string? _template;

    public AdapterCodeGenerator(string? template = null)
    {
        _template = template;
    }

    private string GetAdapterTemplate()
    {
        Func<string?>[] providers =
        {
            () => _template,
            TryResolveIoCTemplate,
            () => ReadTemplate("AdapterTemplate.txt")
        };

        return providers
            .Select(provider => provider())
            .First(template => !string.IsNullOrWhiteSpace(template))!;
    }

    private static string? TryResolveIoCTemplate()
    {
        try
        {
            return Ioc.Resolve<string>("Adapters.Template");
        }
        catch
        {
            return null;
        }
    }

    private static string ReadTemplate(string fileName)
    {
        var relativePath = Path.Combine("Templates", fileName);
        var outputPath = Path.Combine(AppContext.BaseDirectory, relativePath);
        var templatePath = File.Exists(outputPath) ? outputPath : Path.GetFullPath(relativePath);
        return File.ReadAllText(templatePath);
    }

    private static (string Property, string Getter, string Setter) ReadPropertyTemplates()
    {
        const string getterMarker = "{{GetterTemplate}}";
        const string setterMarker = "{{SetterTemplate}}";
        var template = ReadTemplate("AdapterPropertyTemplate.txt");
        var getterStart = template.IndexOf(getterMarker, StringComparison.Ordinal);
        var setterStart = template.IndexOf(setterMarker, StringComparison.Ordinal);
        PropertyMarkerValidation[getterStart >= 0 && setterStart >= getterStart + getterMarker.Length]();

        return (
            template[..getterStart].TrimEnd(),
            template[(getterStart + getterMarker.Length)..setterStart].Trim('\r', '\n'),
            template[(setterStart + setterMarker.Length)..].Trim('\r', '\n')
        );
    }

    private static IEnumerable<Type> SelfAndParents(Type interfaceType) =>
        new[] { interfaceType }.Concat(interfaceType.GetInterfaces());

    private static bool HasInitOnlySetter(PropertyInfo property) =>
        property.SetMethod?.ReturnParameter
            .GetRequiredCustomModifiers()
            .Any(modifier => modifier.FullName == "System.Runtime.CompilerServices.IsExternalInit") == true;

    private static string FormatTypeName(Type type) =>
        type switch
        {
            { IsArray: true } => $"{FormatTypeName(type.GetElementType()!)}[{new string(',', type.GetArrayRank() - 1)}]",
            { IsGenericType: true, IsGenericTypeDefinition: false } =>
                FormatClosedGeneric(type),
            _ => (type.FullName ?? type.Name).Replace('+', '.')
        };

    private static string FormatClosedGeneric(Type type)
    {
        var raw = (type.GetGenericTypeDefinition().FullName ?? type.Name).Replace('+', '.');
        var tickIndex = raw.IndexOf('`');
        var prefix = tickIndex >= 0 ? raw[..tickIndex] : raw;
        var args = string.Join(", ", type.GetGenericArguments().Select(FormatTypeName));
        return $"{prefix}<{args}>";
    }

    private static string GetAdapterClassName(Type interfaceType)
    {
        var name = interfaceType.Name;
        return name.StartsWith('I') ? $"{name[1..]}Adapter" : $"{name}Adapter";
    }

    internal static string GetRegistrationClassName(Type interfaceType) =>
        $"{GetAdapterClassName(interfaceType)}RegistrationCommand";

    internal static string GenerateRegistration(Type interfaceType)
    {
        ValidateInterface(interfaceType);
        return ReadTemplate("AdapterRegistrationTemplate.txt")
            .Replace("{{RegistrationClassName}}", GetRegistrationClassName(interfaceType))
            .Replace("{{FactoryClassName}}", $"{GetAdapterClassName(interfaceType)}Factory")
            .Replace("{{InterfaceName}}", FormatTypeName(interfaceType))
            .Replace("{{InterfaceShortName}}", interfaceType.Name);
    }

    internal static IEnumerable<PropertyInfo> GetAdapterProperties(Type interfaceType) =>
        SelfAndParents(interfaceType)
            .SelectMany(type => type.GetProperties())
            .DistinctBy(property => property.Name);

    private static void ValidateInterface(Type interfaceType)
    {
        foreach (var rule in InterfaceRules.Where(rule => rule.Fails(interfaceType)))
        {
            throw rule.CreateError(interfaceType);
        }
    }

    public string Generate(Type interfaceType)
    {
        ValidateInterface(interfaceType);

        var interfaceName = FormatTypeName(interfaceType);
        var adapterClassName = GetAdapterClassName(interfaceType);
        var factoryClassName = $"{adapterClassName}Factory";

        var (propertyTemplate, getterTemplate, setterTemplate) = ReadPropertyTemplates();
        var generatedProperties = new StringBuilder();
        foreach (var prop in GetAdapterProperties(interfaceType))
        {
            var accessors = string.Join(
                Environment.NewLine,
                AccessorEmitters
                    .Where(emitter => emitter.Matches(prop))
                    .Select(emitter => emitter.Emit(interfaceType, prop, getterTemplate, setterTemplate)));

            generatedProperties.AppendLine(propertyTemplate
                .Replace("{{PropertyType}}", FormatTypeName(prop.PropertyType))
                .Replace("{{PropertyName}}", prop.Name)
                .Replace("{{Accessors}}", accessors.TrimEnd()));
            generatedProperties.AppendLine();
        }

        var rawTemplate = GetAdapterTemplate();
        var adapterTemplate = FactoryPlaceholderHandlers[rawTemplate.Contains("{{Factory}}", StringComparison.Ordinal)](rawTemplate);

        var code = adapterTemplate
            .Replace("{{AdapterClassName}}", adapterClassName)
            .Replace("{{InterfaceName}}", interfaceName)
            .Replace("{{FactoryClassName}}", factoryClassName)
            .Replace("{{Properties}}", generatedProperties.ToString().TrimEnd());

        return code.TrimEnd() + Environment.NewLine;
    }

    // генерация и сохранение исходного кода адаптера в файл
    public string GenerateToFile(Type interfaceType, string filePath)
    {
        var code = Generate(interfaceType);

        foreach (var directory in new[] { Path.GetDirectoryName(filePath) }.Where(d => !string.IsNullOrEmpty(d)))
        {
            Directory.CreateDirectory(directory!);
        }

        File.WriteAllText(filePath, code);
        return code;
    }
}
