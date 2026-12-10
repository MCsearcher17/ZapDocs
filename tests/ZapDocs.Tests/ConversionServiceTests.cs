using ZapDocs.Core;

namespace ZapDocs.Tests;

public class ConversionServiceTests
{
    private static ConversionService CreateService(EnginePreference preference, params IConverter[] converters) =>
        new(new ConverterRegistry(converters), () => preference);

    [Fact]
    public async Task Successful_conversion_writes_output_and_reports_engine()
    {
        using var dir = new TempDir();
        var input = TestHelpers.CreateFile(dir.Combine("report.pdf"));
        var fake = new FakeConverter("pdf-docx-fake", target: Formats.Docx, inputs: new[] { ".pdf" });
        var service = CreateService(EnginePreference.Auto, fake);

        var result = await service.ConvertAsync(new ConversionRequest(input, Formats.Docx, null));

        Assert.Equal(ConversionStatus.Completed, result.Status);
        Assert.Equal(fake.EngineName, result.EngineName);
        Assert.NotNull(result.OutputPath);
        Assert.EndsWith(".docx", result.OutputPath!, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(result.OutputPath!), "The converter output should exist on disk.");
        Assert.Single(fake.Calls);
    }

    [Fact]
    public async Task Missing_input_fails_with_InputNotFound()
    {
        using var dir = new TempDir();
        var fake = new FakeConverter("pdf-docx-fake", target: Formats.Docx, inputs: new[] { ".pdf" });
        var service = CreateService(EnginePreference.Auto, fake);

        var result = await service.ConvertAsync(new ConversionRequest(dir.Combine("missing.pdf"), Formats.Docx, null));

        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Equal(ConversionErrorCode.InputNotFound, result.ErrorCode);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task Unsupported_target_fails_with_UnsupportedConversion()
    {
        using var dir = new TempDir();
        var input = TestHelpers.CreateFile(dir.Combine("report.pdf"));
        var fake = new FakeConverter("pdf-docx-fake", target: Formats.Docx, inputs: new[] { ".pdf" });
        var service = CreateService(EnginePreference.Auto, fake);

        var result = await service.ConvertAsync(new ConversionRequest(input, Formats.Txt, null));

        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Equal(ConversionErrorCode.UnsupportedConversion, result.ErrorCode);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task No_available_engine_fails_with_NoEngineAvailable()
    {
        using var dir = new TempDir();
        var input = TestHelpers.CreateFile(dir.Combine("report.pdf"));
        var fake = new FakeConverter("pdf-docx-fake", target: Formats.Docx, inputs: new[] { ".pdf" }, available: false);
        var service = CreateService(EnginePreference.Auto, fake);

        var result = await service.ConvertAsync(new ConversionRequest(input, Formats.Docx, null));

        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Equal(ConversionErrorCode.NoEngineAvailable, result.ErrorCode);
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task Auto_falls_back_to_next_engine_and_deletes_partial_output()
    {
        using var dir = new TempDir();
        var input = TestHelpers.CreateFile(dir.Combine("report.pdf"));
        var partialStillThere = false;

        var first = new FakeConverter("first", engine: EngineKind.Word, target: Formats.Docx, inputs: new[] { ".pdf" }, priority: 100,
            behaviour: async (_, output) =>
            {
                await File.WriteAllTextAsync(output, "partial");
                throw new InvalidOperationException("engine crashed");
            });
        var second = new FakeConverter("second", engine: EngineKind.BuiltIn, target: Formats.Docx, inputs: new[] { ".pdf" }, priority: 10,
            behaviour: (_, output) =>
            {
                partialStillThere = File.Exists(output);
                File.WriteAllText(output, "good");
                return Task.CompletedTask;
            });
        var service = CreateService(EnginePreference.Auto, first, second);

        var result = await service.ConvertAsync(new ConversionRequest(input, Formats.Docx, null));

        Assert.Equal(ConversionStatus.Completed, result.Status);
        Assert.Equal(second.EngineName, result.EngineName);
        Assert.False(partialStillThere, "The partial output of the failed engine should have been deleted.");
        Assert.Equal("good", File.ReadAllText(result.OutputPath!));
        Assert.Single(first.Calls);
        Assert.Single(second.Calls);
    }

    [Fact]
    public async Task Encrypted_pdf_error_does_not_fall_back_to_next_engine()
    {
        using var dir = new TempDir();
        var input = TestHelpers.CreateFile(dir.Combine("secret.pdf"));
        var first = new FakeConverter("first", engine: EngineKind.Word, target: Formats.Docx, inputs: new[] { ".pdf" }, priority: 100,
            behaviour: (_, _) => throw new ConversionException(ConversionErrorCode.EncryptedPdf, "password protected"));
        var second = new FakeConverter("second", engine: EngineKind.BuiltIn, target: Formats.Docx, inputs: new[] { ".pdf" }, priority: 10);
        var service = CreateService(EnginePreference.Auto, first, second);

        var result = await service.ConvertAsync(new ConversionRequest(input, Formats.Docx, null));

        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Equal(ConversionErrorCode.EncryptedPdf, result.ErrorCode);
        Assert.Single(first.Calls);
        Assert.Empty(second.Calls);
    }

    [Fact]
    public async Task Non_Auto_preference_does_not_fall_back()
    {
        using var dir = new TempDir();
        var input = TestHelpers.CreateFile(dir.Combine("report.pdf"));
        var first = new FakeConverter("first", engine: EngineKind.BuiltIn, target: Formats.Docx, inputs: new[] { ".pdf" }, priority: 20,
            behaviour: (_, _) => throw new InvalidOperationException("engine crashed"));
        var second = new FakeConverter("second", engine: EngineKind.BuiltIn, target: Formats.Docx, inputs: new[] { ".pdf" }, priority: 10);
        var service = CreateService(EnginePreference.BuiltInOnly, first, second);

        var result = await service.ConvertAsync(new ConversionRequest(input, Formats.Docx, null));

        Assert.Equal(ConversionStatus.Failed, result.Status);
        Assert.Equal(ConversionErrorCode.EngineFailed, result.ErrorCode);
        Assert.Single(first.Calls);
        Assert.Empty(second.Calls);
    }

    [Fact]
    public async Task Cancellation_before_start_marks_all_remaining_items_Canceled()
    {
        using var dir = new TempDir();
        var inputs = new[]
        {
            TestHelpers.CreateFile(dir.Combine("a.pdf")),
            TestHelpers.CreateFile(dir.Combine("b.pdf")),
            TestHelpers.CreateFile(dir.Combine("c.pdf")),
        };
        var fake = new FakeConverter("pdf-docx-fake", target: Formats.Docx, inputs: new[] { ".pdf" });
        var service = CreateService(EnginePreference.Auto, fake);
        var requests = inputs.Select(p => new ConversionRequest(p, Formats.Docx, null)).ToArray();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var results = await service.ConvertManyAsync(requests, cancellationToken: cts.Token);

        Assert.Equal(3, results.Count);
        Assert.All(results, r => Assert.Equal(ConversionStatus.Canceled, r.Status));
        Assert.Empty(fake.Calls);
    }

    [Fact]
    public async Task Batch_aware_converter_gets_one_begin_and_one_end_for_a_three_file_batch()
    {
        using var dir = new TempDir();
        var inputs = new[]
        {
            TestHelpers.CreateFile(dir.Combine("a.pdf")),
            TestHelpers.CreateFile(dir.Combine("b.pdf")),
            TestHelpers.CreateFile(dir.Combine("c.pdf")),
        };
        var batch = new FakeBatchConverter("batch-fake", target: Formats.Docx, inputs: new[] { ".pdf" });
        var service = CreateService(EnginePreference.Auto, batch);
        var requests = inputs.Select(p => new ConversionRequest(p, Formats.Docx, null)).ToArray();

        var results = await service.ConvertManyAsync(requests, cancellationToken: CancellationToken.None);

        Assert.All(results, r => Assert.Equal(ConversionStatus.Completed, r.Status));
        Assert.Equal(3, batch.Calls.Count);
        Assert.Equal(1, batch.BeginCount);
        Assert.Equal(1, batch.EndCount);
    }

    [Fact]
    public async Task EndBatchAsync_is_called_when_a_conversion_fails()
    {
        using var dir = new TempDir();
        var inputs = new[]
        {
            TestHelpers.CreateFile(dir.Combine("a.pdf")),
            TestHelpers.CreateFile(dir.Combine("b.pdf")),
            TestHelpers.CreateFile(dir.Combine("c.pdf")),
        };
        var batch = new FakeBatchConverter("batch-fake", target: Formats.Docx, inputs: new[] { ".pdf" },
            behaviour: (_, _) => throw new InvalidOperationException("engine crashed"));
        var service = CreateService(EnginePreference.Auto, batch);
        var requests = inputs.Select(p => new ConversionRequest(p, Formats.Docx, null)).ToArray();

        var results = await service.ConvertManyAsync(requests, cancellationToken: CancellationToken.None);

        Assert.All(results, r => Assert.Equal(ConversionStatus.Failed, r.Status));
        Assert.Equal(1, batch.BeginCount);
        Assert.Equal(1, batch.EndCount);
    }

    [Fact]
    public async Task Item_started_and_completed_callbacks_are_invoked_once_per_item()
    {
        using var dir = new TempDir();
        var inputs = new[]
        {
            TestHelpers.CreateFile(dir.Combine("a.pdf")),
            TestHelpers.CreateFile(dir.Combine("b.pdf")),
            TestHelpers.CreateFile(dir.Combine("c.pdf")),
        };
        var fake = new FakeConverter("pdf-docx-fake", target: Formats.Docx, inputs: new[] { ".pdf" });
        var service = CreateService(EnginePreference.Auto, fake);
        var requests = inputs.Select(p => new ConversionRequest(p, Formats.Docx, null)).ToArray();
        var started = new List<int>();
        var completed = new List<int>();

        await service.ConvertManyAsync(
            requests,
            onItemStarted: i => { started.Add(i); },
            onItemCompleted: (i, _) => { completed.Add(i); },
            cancellationToken: CancellationToken.None);

        Assert.Equal(new[] { 0, 1, 2 }, started);
        Assert.Equal(new[] { 0, 1, 2 }, completed);
    }

    [Fact]
    public async Task Same_file_name_in_one_batch_gets_distinct_output_paths()
    {
        using var dir = new TempDir();
        var first = TestHelpers.CreateFile(dir.Combine("a/report.pdf"));
        var second = TestHelpers.CreateFile(dir.Combine("b/report.pdf"));
        var outputFolder = dir.Combine("out");
        var fake = new FakeConverter("pdf-docx-fake", target: Formats.Docx, inputs: new[] { ".pdf" });
        var service = CreateService(EnginePreference.Auto, fake);
        var requests = new[]
        {
            new ConversionRequest(first, Formats.Docx, outputFolder),
            new ConversionRequest(second, Formats.Docx, outputFolder),
        };

        var results = await service.ConvertManyAsync(requests, cancellationToken: CancellationToken.None);

        Assert.All(results, r => Assert.Equal(ConversionStatus.Completed, r.Status));
        Assert.NotNull(results[0].OutputPath);
        Assert.NotNull(results[1].OutputPath);
        Assert.NotEqual(results[0].OutputPath, results[1].OutputPath);
        Assert.Equal(System.IO.Path.Combine(outputFolder, "report.docx"), results[0].OutputPath);
        Assert.Equal(System.IO.Path.Combine(outputFolder, "report (1).docx"), results[1].OutputPath);
    }
}
