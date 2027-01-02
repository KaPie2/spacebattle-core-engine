using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Emit;

namespace SpaceBattle.Lib;

public class AdapterCompiler
{
    private static readonly IReadOnlyDictionary<bool, Action<EmitResult>> EmitOutcomeHandlers =
        new Dictionary<bool, Action<EmitResult>>
        {
            [true] = _ => { },
            [false] = result =>
            {
                var errors = string.Join("\n", result.Diagnostics
                    .Where(d => d.Severity == DiagnosticSeverity.Error)
                    .Select(d => d.GetMessage()));
                throw new InvalidOperationException($"Ошибка компиляции адаптера:\n{errors}");
            }
        };

    public Type Compile(string sourceCode, string className)
    {
        return Compile(new[] { sourceCode }, className);
    }

    internal Type Compile(IEnumerable<string> sources, string className)
    {
        var syntaxTrees = sources.Select(source => CSharpSyntaxTree.ParseText(source));

        var references = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !string.IsNullOrWhiteSpace(a.Location))
            .Select(a => MetadataReference.CreateFromFile(a.Location))
            .Cast<MetadataReference>();

        var compilation = CSharpCompilation.Create(
            $"DynamicAdapter_{Guid.NewGuid()}",
            syntaxTrees,
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, optimizationLevel: OptimizationLevel.Release));

        using var ms = new MemoryStream();
        var result = compilation.Emit(ms);
        EmitOutcomeHandlers[result.Success](result);

        ms.Seek(0, SeekOrigin.Begin);
        var assembly = Assembly.Load(ms.ToArray());
        return assembly.GetType(className) ?? throw new TypeLoadException($"Тип {className} не найден в сгенерированной сборке.");
    }
}
