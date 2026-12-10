using ZapDocs.Converters;
using ZapDocs.Core;

namespace ZapDocs.Tests;

public class CatalogTests
{
    private static readonly string[] ExpectedIds =
    {
        "pdf-docx-word",
        "docx-pdf-word",
        "doc-txt-word",
        "pdf-docx-builtin",
        "docx-pdf-builtin",
        "docx-txt-builtin",
    };

    [Fact]
    public void Default_catalog_contains_exactly_the_six_documented_ids()
    {
        var ids = ConverterCatalog.CreateDefault()
            .Select(c => c.Id)
            .OrderBy(id => id, StringComparer.Ordinal)
            .ToArray();

        var expected = ExpectedIds.OrderBy(id => id, StringComparer.Ordinal).ToArray();
        Assert.Equal(expected, ids);
    }

    [Fact]
    public void Converter_ids_are_unique()
    {
        var converters = ConverterCatalog.CreateDefault();

        var distinct = converters.Select(c => c.Id).Distinct(StringComparer.Ordinal).Count();
        Assert.Equal(converters.Count, distinct);
    }

    [Fact]
    public void Every_output_extension_starts_with_a_dot_and_matches_the_target_format()
    {
        foreach (var converter in ConverterCatalog.CreateDefault())
        {
            Assert.StartsWith(".", converter.OutputExtension);
            Assert.Equal("." + converter.TargetFormat, converter.OutputExtension);
        }
    }

    [Fact]
    public void All_built_in_converters_report_available()
    {
        foreach (var converter in ConverterCatalog.CreateDefault().Where(c => c.Engine == EngineKind.BuiltIn))
        {
            Assert.True(converter.IsAvailable(), $"Built-in converter '{converter.Id}' should report IsAvailable() true.");
        }
    }

    [Theory]
    [InlineData("sample.pdf")]
    [InlineData("sample.docx")]
    public void Every_target_of_every_supported_input_has_a_built_in_engine(string fileName)
    {
        var registry = ConverterCatalog.CreateRegistry();

        var targets = registry.GetTargetFormats(fileName);
        Assert.NotEmpty(targets);

        foreach (var target in targets)
        {
            var engines = registry.Resolve(fileName, target, EnginePreference.BuiltInOnly);
            Assert.True(engines.Count > 0, $"No built-in engine for {fileName} → {target}.");
        }
    }
}
