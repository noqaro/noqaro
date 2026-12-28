using System.Collections.Immutable;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Noqaro.Extensibility.Generators.Emitters;
using Noqaro.Extensibility.Generators.Models;

namespace Noqaro.Extensibility.Generators.Models
{
    internal sealed record FluentTemplateModel(
        string Key,
        EquatableArray<string> Variables);
}

namespace Noqaro.Extensibility.Generators
{
    internal static class FtlTemplateProvider
    {
        public static IncrementalValueProvider<EquatableArray<FluentTemplateModel>> Create(
            IncrementalValuesProvider<AdditionalText> additionalTexts) =>
            additionalTexts
                .Where(static text => FluentSourceScanner.IsLocaleFtlPath(text.Path))
                .Select(static (text, ct) =>
                {
                    var locale = FluentSourceScanner.GetLocaleCodeFromPath(text.Path);
                    var content = text.GetText(ct)?.ToString();
                    return (Locale: locale, Templates: content is null
                        ? EquatableArray<FluentTemplateModel>.Empty
                        : new EquatableArray<FluentTemplateModel>(L10nKeysEmitter.ExtractTemplates(content)));
                })
                .Collect()
                .Select(static (batches, _) =>
                {
                    if (batches.IsDefaultOrEmpty)
                        return EquatableArray<FluentTemplateModel>.Empty;

                    foreach (var batch in batches)
                    {
                        if (string.Equals(batch.Locale, FluentSourceScanner.DefaultBaseLocale, StringComparison.OrdinalIgnoreCase) &&
                            !batch.Templates.IsEmpty)
                        {
                            return batch.Templates;
                        }
                    }

                    foreach (var batch in batches)
                    {
                        if (string.Equals(batch.Locale, FluentSourceScanner.LegacyBaseLocale, StringComparison.OrdinalIgnoreCase) &&
                            !batch.Templates.IsEmpty)
                        {
                            return batch.Templates;
                        }
                    }

                    var merged = new Dictionary<string, FluentTemplateModel>(StringComparer.Ordinal);
                    foreach (var batch in batches)
                        foreach (var tpl in batch.Templates)
                            if (!merged.ContainsKey(tpl.Key))
                                merged[tpl.Key] = tpl;

                    var sorted = merged.Values.OrderBy(static t => t.Key, StringComparer.Ordinal).ToImmutableArray();
                    return new EquatableArray<FluentTemplateModel>(sorted);
                });
    }

    [Generator(LanguageNames.CSharp)]
    public sealed class NoqaroL10nGenerator : IIncrementalGenerator
    {
        public void Initialize(IncrementalGeneratorInitializationContext context)
        {
            var rootNamespaceProvider = context.AnalyzerConfigOptionsProvider.Combine(context.CompilationProvider)
                .Select(static (pair, _) =>
                {
                    if (pair.Left.GlobalOptions.TryGetValue("build_property.RootNamespace", out var rootNs) &&
                        !string.IsNullOrWhiteSpace(rootNs))
                    {
                        return rootNs;
                    }

                    return pair.Right.AssemblyName ?? "Noqaro.Generated";
                });

            var templates = FtlTemplateProvider.Create(context.AdditionalTextsProvider);

            context.RegisterSourceOutput(
                rootNamespaceProvider.Combine(templates),
                static (spc, pair) =>
                {
                    var (rootNamespace, ftlTemplates) = pair;
                    if (L10nKeysEmitter.Emit(rootNamespace, ftlTemplates.Items) is { } l10nSource)
                        spc.AddSource("Noqaro.L10n.g.cs", SourceText.From(l10nSource, Encoding.UTF8));
                });
        }
    }
}
