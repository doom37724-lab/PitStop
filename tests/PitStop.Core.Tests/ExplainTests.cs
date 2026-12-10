using PitStop.Core;

namespace PitStop.Core.Tests;

public class ExplainTests
{
    const long MB = 1024L * 1024;

    [Theory]
    [InlineData(0L, "0 B")]
    [InlineData(999 * MB, "999 MB")]
    [InlineData(1024 * MB, "1.0 GB")]
    [InlineData(3_328_599_654L, "3.1 GB")]
    [InlineData(512L, "512 B")]
    [InlineData(1536L, "2 KB")]
    public void Bytes_formats_plainly(long bytes, string expected) =>
        Assert.Equal(expected, Explain.Bytes(bytes));

    [Fact]
    public void Memory_line_names_app_size_and_share()
    {
        var a = new AppUsage("Chrome", 0, 3_328_599_654L, 0, 0, 12);
        Assert.Equal("Chrome is using 3.1 GB of memory (19%)", Explain.MemoryLine(a, 16L * 1024 * MB));
    }

    [Fact]
    public void Cpu_disk_gpu_lines()
    {
        var a = new AppUsage("Steam", 8.4, 0, 12 * MB, 6.2, 1);
        Assert.Equal("Steam is using 8% of your CPU", Explain.CpuLine(a));
        Assert.Equal("Steam is reading/writing 12 MB/s", Explain.DiskLine(a));
        Assert.Equal("Steam is using 6% of your graphics card", Explain.GpuLine(a));
    }

    [Fact]
    public void Tiny_cpu_says_less_than_one()
    {
        var a = new AppUsage("Notepad", 0.3, 0, 0, 0, 1);
        Assert.Equal("Notepad is using less than 1% of your CPU", Explain.CpuLine(a));
    }
}
