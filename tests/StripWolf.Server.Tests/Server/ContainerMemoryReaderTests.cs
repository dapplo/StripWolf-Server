using StripWolf.Server.Tests.Core;

namespace StripWolf.Server.Tests.Server;

/// <summary>The container's memory as Docker and Synology count it, split into the process's own memory and the file cache</summary>
public sealed class ContainerMemoryReaderTests
{
    private static void Write(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    [Fact]
    public void Reads_cgroup_v1_as_on_synology_with_the_group_mounted_at_the_root()
    {
        using var temp = new TempFolder();
        // DSM 7: cgroup v1 with the host's namespace; inside the container the group's own files are at the mount point
        Write(temp.File("cgroup"), "12:pids:/docker/abc\n4:memory:/docker/abc\n1:name=systemd:/docker/abc\n0::/\n");
        var memory = Path.Join(temp.Path, "fs", "memory");
        Write(Path.Join(memory, "memory.usage_in_bytes"), "1100000000\n");
        Write(Path.Join(memory, "memory.limit_in_bytes"), "9223372036854771712\n");
        Write(Path.Join(memory, "memory.stat"),
            "cache 10\nrss 20\nactive_file 1\ninactive_file 2\nhierarchical_memory_limit 9223372036854771712\n"
            + "total_cache 700000000\ntotal_rss 380000000\ntotal_active_file 500000000\ntotal_inactive_file 200000000\n");

        var result = ContainerMemoryReader.Read(temp.File("cgroup"), Path.Join(temp.Path, "fs"));

        Assert.NotNull(result);
        Assert.Equal(1, result.CgroupVersion);
        Assert.Equal(1_100_000_000, result.UsageBytes);
        Assert.Null(result.LimitBytes);
        Assert.Equal(380_000_000, result.ProcessBytes);
        Assert.Equal(700_000_000, result.FileCacheBytes);
        Assert.Equal(500_000_000, result.ActiveFileCacheBytes);
        Assert.Equal(200_000_000, result.InactiveFileCacheBytes);
    }

    [Fact]
    public void Prefers_the_groups_own_folder_and_takes_the_smaller_v1_limit()
    {
        using var temp = new TempFolder();
        Write(temp.File("cgroup"), "4:memory:/system.slice/stripwolf.service\n");
        var root = Path.Join(temp.Path, "fs", "memory");
        Write(Path.Join(root, "memory.usage_in_bytes"), "999999999999\n");
        var group = Path.Join(root, "system.slice", "stripwolf.service");
        Write(Path.Join(group, "memory.usage_in_bytes"), "300\n");
        Write(Path.Join(group, "memory.limit_in_bytes"), "9223372036854771712\n");
        Write(Path.Join(group, "memory.stat"), "cache 100\nrss 200\nhierarchical_memory_limit 1073741824\n");

        var result = ContainerMemoryReader.Read(temp.File("cgroup"), Path.Join(temp.Path, "fs"));

        Assert.NotNull(result);
        Assert.Equal(300, result.UsageBytes);
        Assert.Equal(1_073_741_824, result.LimitBytes);
        Assert.Equal(200, result.ProcessBytes);
        Assert.Equal(100, result.FileCacheBytes);
    }

    [Fact]
    public void Reads_cgroup_v2()
    {
        using var temp = new TempFolder();
        Write(temp.File("cgroup"), "0::/\n");
        var root = Path.Join(temp.Path, "fs");
        Write(Path.Join(root, "memory.current"), "500\n");
        Write(Path.Join(root, "memory.max"), "1073741824\n");
        Write(Path.Join(root, "memory.stat"), "anon 120\nfile 300\nkernel 80\nactive_file 100\ninactive_file 200\n");

        var result = ContainerMemoryReader.Read(temp.File("cgroup"), root);

        Assert.NotNull(result);
        Assert.Equal(2, result.CgroupVersion);
        Assert.Equal(500, result.UsageBytes);
        Assert.Equal(1_073_741_824, result.LimitBytes);
        Assert.Equal(120, result.ProcessBytes);
        Assert.Equal(300, result.FileCacheBytes);
        Assert.Equal(100, result.ActiveFileCacheBytes);
        Assert.Equal(200, result.InactiveFileCacheBytes);

        Write(Path.Join(root, "memory.max"), "max\n");
        Assert.Null(ContainerMemoryReader.Read(temp.File("cgroup"), root)!.LimitBytes);
    }

    [Fact]
    public void Nothing_to_read_is_null()
    {
        using var temp = new TempFolder();
        Assert.Null(ContainerMemoryReader.Read(temp.File("missing"), temp.Path));
        Write(temp.File("cgroup"), "0::/\n");
        Assert.Null(ContainerMemoryReader.Read(temp.File("cgroup"), temp.Path));
    }
}
