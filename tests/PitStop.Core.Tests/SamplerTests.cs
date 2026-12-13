using System.Diagnostics;
using PitStop.Core;
using PitStop.Core.Native;

namespace PitStop.Core.Tests;

public class SamplerTests
{
    [Fact]
    public void Gpu_instances_add_up_like_task_manager()
    {
        var items = new[]
        {
            ("pid_10_luid_0x0_0xA_phys_0_eng_0_engtype_3D", 30.0),
            ("pid_20_luid_0x0_0xA_phys_0_eng_0_engtype_3D", 25.0),
            ("pid_10_luid_0x0_0xA_phys_0_eng_3_engtype_VideoDecode", 50.0),
            ("garbage", 99.0),
        };
        var (total, byPid) = Pdh.GpuFromInstances(items);
        Assert.Equal(55, total, 3);       // engine 0 = 30 + 25; engine 3 = 50 -> busiest = 55
        Assert.Equal(50, byPid[10], 3);   // pid 10's busiest engine
        Assert.Equal(25, byPid[20], 3);
        Assert.Equal(2, byPid.Count);
    }

    [Fact]
    public void No_gpu_instances_means_zero_not_crash()
    {
        var (total, byPid) = Pdh.GpuFromInstances([]);
        Assert.Equal(0, total);
        Assert.Empty(byPid);
    }

    [Fact]
    public void Real_reading_of_this_pc()
    {
        using var s = new Sampler();
        s.Sample();
        Thread.Sleep(500);
        var snap = s.Sample();
        Assert.True(snap.MemTotal > 0);
        Assert.InRange(snap.MemUsed!.Value, 1, snap.MemTotal!.Value);
        Assert.True(snap.Apps.Count > 10);
        Assert.NotNull(snap.CpuPercent);
        Assert.InRange(snap.CpuPercent!.Value, 0, 100);
        Assert.All(snap.Apps, a => Assert.InRange(a.CpuPercent, 0, 100));
        // The test runner itself must show up with memory.
        Assert.Contains(snap.Apps, a => a.ProcessCount > 0 && a.MemoryBytes > 0);
    }

    [Fact]
    public void Process_reader_sees_this_process()
    {
        var me = Environment.ProcessId;
        var mine = Assert.Single(ProcessReader.ReadAll(), p => p.Pid == me);
        Assert.True(mine.PrivateWorkingSet > 0);
        Assert.True(mine.CpuTime100ns > 0);
        Assert.Equal(Process.GetCurrentProcess().ProcessName, Path.GetFileNameWithoutExtension(mine.ExeName), ignoreCase: true);
    }

    [Theory]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_5_engtype_VideoEncode", true)]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_5_engtype_Video Codec 0", true)]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_0_engtype_3D", false)]
    [InlineData("pid_1_luid_0x0_0x1_phys_0_eng_2_engtype_Compute 0", false)]
    public void Video_parts_of_the_card_are_told_apart(string name, bool video) => Assert.Equal(video, Pdh.IsVideoEngine(name));
}
