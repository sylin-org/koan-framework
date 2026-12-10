using Xunit;

namespace Koan.Classification.Tests.Unit;

/// <summary>A test process keeps its temp directory inside the checkout's git-ignored .ignored folder, never the machine's.</summary>
public sealed class TestScratchSpec
{
    [Fact(DisplayName = "the process temp directory lies under .ignored/test-temp")]
    public void The_process_temp_directory_lies_under_ignored_test_temp()
    {
        var temp = Path.GetFullPath(Path.GetTempPath()).Replace('\\', '/');

        Assert.Contains("/.ignored/test-temp/", temp, StringComparison.OrdinalIgnoreCase);
        Assert.True(Directory.Exists(temp));
    }
}
