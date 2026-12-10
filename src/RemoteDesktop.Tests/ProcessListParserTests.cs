using RemoteDesktop.Controller.SystemOps;

namespace RemoteDesktop.Tests;

public sealed class ProcessListParserTests
{
    [Fact]
    public void Parse_QuotedThousandsSeparatorAndMemoryUnit()
    {
        IReadOnlyList<RemoteProcess> processes =
            ProcessListParser.Parse("\"notepad.exe\",\"1234\",\"Console\",\"1\",\"12,345 K\"\r\n");

        RemoteProcess process = Assert.Single(processes);
        Assert.Equal("notepad.exe", process.Name);
        Assert.Equal(1234, process.ProcessId);
        Assert.Equal(12345m / 1024m, process.MemoryMegabytes);
    }

    [Fact]
    public void Parse_HandlesCommaAndEscapedQuoteInName()
    {
        IReadOnlyList<RemoteProcess> processes =
            ProcessListParser.Parse("\"app, \"\"test\"\".exe\",\"12\",\"Console\",\"1\",\"2 MB\"");

        RemoteProcess process = Assert.Single(processes);
        Assert.Equal("app, \"test\".exe", process.Name);
        Assert.Equal(2m, process.MemoryMegabytes);
    }

    [Fact]
    public void Parse_MapsUnavailableMemoryToNull()
    {
        IReadOnlyList<RemoteProcess> processes =
            ProcessListParser.Parse("\"idle.exe\",\"0\",\"Services\",\"0\",\"N/A\"");

        Assert.Null(Assert.Single(processes).MemoryMegabytes);
    }

    [Fact]
    public void Parse_EmptyOutput_ReturnsEmptyList()
    {
        Assert.Empty(ProcessListParser.Parse(string.Empty));
        Assert.Empty(ProcessListParser.Parse(" \r\n"));
    }

    [Theory]
    [InlineData("\"app.exe\",\"not-a-pid\",\"Console\",\"1\",\"1,000 K\"")]
    [InlineData("\"app.exe\",\"1\",\"Console\",\"1\",\"memory unknown\"")]
    [InlineData("\"app.exe\",\"1\",\"Console\",\"1\"")]
    [InlineData("\"app.exe\",\"1\",\"Console\",\"1\",\"1 MB")]
    public void Parse_InvalidRows_ThrowsFormatException(string csv)
    {
        Assert.Throws<FormatException>(() => ProcessListParser.Parse(csv));
    }
}
