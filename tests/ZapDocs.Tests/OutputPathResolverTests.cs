using ZapDocs.Core;

namespace ZapDocs.Tests;

public class OutputPathResolverTests
{
    [Fact]
    public void Without_output_folder_the_result_is_next_to_the_input()
    {
        using var dir = new TempDir();
        var input = dir.Combine("report.pdf");

        var result = OutputPathResolver.GetUniquePath(input, null, ".docx");

        Assert.Equal(System.IO.Path.GetFullPath(dir.Combine("report.docx")), result);
    }

    [Fact]
    public void With_output_folder_the_result_is_inside_that_folder()
    {
        using var dir = new TempDir();
        var input = dir.Combine("report.pdf");
        var outputFolder = dir.Combine("out");

        var result = OutputPathResolver.GetUniquePath(input, outputFolder, ".docx");

        Assert.Equal(System.IO.Path.Combine(outputFolder, "report.docx"), result);
    }

    [Fact]
    public void Existing_file_gets_suffix_1()
    {
        using var dir = new TempDir();
        var input = dir.Combine("report.pdf");
        TestHelpers.CreateFile(dir.Combine("report.docx"));

        var result = OutputPathResolver.GetUniquePath(input, null, ".docx");

        Assert.Equal(System.IO.Path.GetFullPath(dir.Combine("report (1).docx")), result);
    }

    [Fact]
    public void Existing_files_with_suffix_1_and_plain_name_get_suffix_2()
    {
        using var dir = new TempDir();
        var input = dir.Combine("report.pdf");
        TestHelpers.CreateFile(dir.Combine("report.docx"));
        TestHelpers.CreateFile(dir.Combine("report (1).docx"));

        var result = OutputPathResolver.GetUniquePath(input, null, ".docx");

        Assert.Equal(System.IO.Path.GetFullPath(dir.Combine("report (2).docx")), result);
    }

    [Fact]
    public void Reserved_paths_within_a_batch_are_not_handed_out_twice()
    {
        using var dir = new TempDir();
        var input = dir.Combine("report.pdf");
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        var first = OutputPathResolver.GetUniquePath(input, dir.Root, ".docx", reserved);
        var second = OutputPathResolver.GetUniquePath(input, dir.Root, ".docx", reserved);

        Assert.Equal(System.IO.Path.Combine(dir.Root, "report.docx"), first);
        Assert.Equal(System.IO.Path.Combine(dir.Root, "report (1).docx"), second);
        Assert.Contains(first, reserved);
        Assert.Contains(second, reserved);
    }

    [Fact]
    public void Reserved_check_ignores_case()
    {
        using var dir = new TempDir();
        var input = dir.Combine("report.pdf");
        var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            System.IO.Path.Combine(dir.Root, "REPORT.DOCX"),
        };

        var result = OutputPathResolver.GetUniquePath(input, dir.Root, ".docx", reserved);

        Assert.Equal(System.IO.Path.Combine(dir.Root, "report (1).docx"), result);
    }
}
