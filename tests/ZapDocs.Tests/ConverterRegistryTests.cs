using ZapDocs.Core;

namespace ZapDocs.Tests;

public class ConverterRegistryTests
{
    [Fact]
    public void GetTargetFormats_returns_docx_pdf_txt_in_stable_order()
    {
        var registry = new ConverterRegistry(new IConverter[]
        {
            new FakeConverter("docx-txt", target: Formats.Txt, inputs: new[] { ".docx" }),
            new FakeConverter("docx-docx", target: Formats.Docx, inputs: new[] { ".docx" }),
            new FakeConverter("docx-pdf", target: Formats.Pdf, inputs: new[] { ".docx" }),
        });

        var targets = registry.GetTargetFormats("report.docx");

        Assert.Equal(new[] { "docx", "pdf", "txt" }, targets);
    }

    [Fact]
    public void GetTargetFormats_ignores_converters_for_other_inputs()
    {
        var registry = new ConverterRegistry(new IConverter[]
        {
            new FakeConverter("pdf-docx", target: Formats.Docx, inputs: new[] { ".pdf" }),
            new FakeConverter("docx-txt", target: Formats.Txt, inputs: new[] { ".docx" }),
        });

        var targets = registry.GetTargetFormats("report.docx");

        Assert.Equal(new[] { "txt" }, targets);
    }

    [Fact]
    public void GetDefaultTargetFormat_prefers_docx_for_pdf_input()
    {
        var registry = new ConverterRegistry(new IConverter[]
        {
            new FakeConverter("pdf-txt", target: Formats.Txt, inputs: new[] { ".pdf" }),
            new FakeConverter("pdf-docx", target: Formats.Docx, inputs: new[] { ".pdf" }),
        });

        Assert.Equal("docx", registry.GetDefaultTargetFormat("scan.pdf"));
    }

    [Fact]
    public void GetDefaultTargetFormat_prefers_pdf_for_docx_input()
    {
        var registry = new ConverterRegistry(new IConverter[]
        {
            new FakeConverter("docx-txt", target: Formats.Txt, inputs: new[] { ".docx" }),
            new FakeConverter("docx-pdf", target: Formats.Pdf, inputs: new[] { ".docx" }),
        });

        Assert.Equal("pdf", registry.GetDefaultTargetFormat("letter.docx"));
    }

    [Fact]
    public void GetDefaultTargetFormat_falls_back_to_first_offered_format()
    {
        var registry = new ConverterRegistry(new IConverter[]
        {
            new FakeConverter("docx-txt", target: Formats.Txt, inputs: new[] { ".docx" }),
        });

        Assert.Equal("txt", registry.GetDefaultTargetFormat("letter.docx"));
    }

    [Fact]
    public void GetDefaultTargetFormat_returns_null_without_converters()
    {
        var registry = new ConverterRegistry(Array.Empty<IConverter>());

        Assert.Null(registry.GetDefaultTargetFormat("letter.docx"));
    }

    [Fact]
    public void Resolve_orders_candidates_by_priority_best_first()
    {
        var low = new FakeConverter("low", priority: 10, inputs: new[] { ".pdf" });
        var high = new FakeConverter("high", priority: 100, inputs: new[] { ".pdf" });
        var registry = new ConverterRegistry(new IConverter[] { low, high });

        var result = registry.Resolve("sample.pdf", Formats.Docx, EnginePreference.Auto);

        Assert.Equal(new[] { "high", "low" }, result.Select(c => c.Id));
    }

    [Fact]
    public void Resolve_WordOnly_returns_only_word_engines()
    {
        var word = new FakeConverter("word", engine: EngineKind.Word, priority: 100, inputs: new[] { ".pdf" });
        var builtIn = new FakeConverter("builtin", engine: EngineKind.BuiltIn, priority: 10, inputs: new[] { ".pdf" });
        var registry = new ConverterRegistry(new IConverter[] { word, builtIn });

        var result = registry.Resolve("sample.pdf", Formats.Docx, EnginePreference.WordOnly);

        Assert.Equal(new[] { "word" }, result.Select(c => c.Id));
    }

    [Fact]
    public void Resolve_BuiltInOnly_returns_only_built_in_engines()
    {
        var word = new FakeConverter("word", engine: EngineKind.Word, priority: 100, inputs: new[] { ".pdf" });
        var builtIn = new FakeConverter("builtin", engine: EngineKind.BuiltIn, priority: 10, inputs: new[] { ".pdf" });
        var registry = new ConverterRegistry(new IConverter[] { word, builtIn });

        var result = registry.Resolve("sample.pdf", Formats.Docx, EnginePreference.BuiltInOnly);

        Assert.Equal(new[] { "builtin" }, result.Select(c => c.Id));
    }

    [Fact]
    public void Resolve_Auto_returns_word_before_built_in()
    {
        var word = new FakeConverter("word", engine: EngineKind.Word, priority: 100, inputs: new[] { ".pdf" });
        var builtIn = new FakeConverter("builtin", engine: EngineKind.BuiltIn, priority: 10, inputs: new[] { ".pdf" });
        var registry = new ConverterRegistry(new IConverter[] { builtIn, word });

        var result = registry.Resolve("sample.pdf", Formats.Docx, EnginePreference.Auto);

        Assert.Equal(new[] { "word", "builtin" }, result.Select(c => c.Id));
    }

    [Fact]
    public void Resolve_excludes_unavailable_converters()
    {
        var word = new FakeConverter("word", engine: EngineKind.Word, priority: 100, inputs: new[] { ".pdf" }, available: false);
        var builtIn = new FakeConverter("builtin", engine: EngineKind.BuiltIn, priority: 10, inputs: new[] { ".pdf" });
        var registry = new ConverterRegistry(new IConverter[] { word, builtIn });

        var result = registry.Resolve("sample.pdf", Formats.Docx, EnginePreference.Auto);

        Assert.Equal(new[] { "builtin" }, result.Select(c => c.Id));
    }

    [Fact]
    public void Resolve_excludes_converter_whose_IsAvailable_throws()
    {
        var broken = new FakeConverter("broken", priority: 100, inputs: new[] { ".pdf" })
        {
            Availability = () => throw new InvalidOperationException("probe failed"),
        };
        var healthy = new FakeConverter("healthy", priority: 10, inputs: new[] { ".pdf" });
        var registry = new ConverterRegistry(new IConverter[] { broken, healthy });

        var result = registry.Resolve("sample.pdf", Formats.Docx, EnginePreference.Auto);

        Assert.Equal(new[] { "healthy" }, result.Select(c => c.Id));
    }
}
