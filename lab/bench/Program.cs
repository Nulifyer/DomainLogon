// Measures one thing in one process, so that the memory figures belong to it alone.
//   bench <folder> <scenario> [size in MiB or count]
//   bench relay <server> <one-way delay in ms>
// The folder is a share or, to compare, a local folder, which is then used with plain System.IO speed through the same API.
using System.Diagnostics;
using System.Globalization;
using DomainLogon;
using DomainLogon.Files;

const int MiB = 1024 * 1024;
if (args[0] == "relay")
{
    Relay.Run(args[1], double.Parse(args[2], CultureInfo.InvariantCulture));
    return;
}

var (root, scenario) = (args[0], args[1]);
var atStart = Memory("VmRSS");
var amount = args.Length > 2 ? int.Parse(args[2], CultureInfo.InvariantCulture) : 1024;
var options = new KerberosOptions { LocalFilesAsProcess = true };
using var account = new KerberosContext(KerberosCredential.FromPassword("corp.test", "appuser", "App!Passw0rd"), options);
// With BENCH_PROCESS set, Windows uses its own SMB client. It would read what it wrote itself from memory, so the other one prepares the files.
using var process = Environment.GetEnvironmentVariable("BENCH_PROCESS") is null ? null : new KerberosContext(KerberosCredential.FromSettings(null, null, null), options);
var preparing = new DomainFileSystem(account);
var files = process is null ? preparing : new DomainFileSystem(process);
var folder = DomainPath.Combine(root, "bench-" + Guid.NewGuid().ToString("N")[..8]);
var name = DomainPath.Combine(folder, "file.bin");
files.Directory.CreateDirectory(folder);
await files.File.WriteAllTextAsync(DomainPath.Combine(folder, "warm.txt"), "warm");
await files.File.ReadAllTextAsync(DomainPath.Combine(folder, "warm.txt"));

if (scenario == "start")
{
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"empty app {atStart:0} MiB, after the first write and read on a share {Memory("VmRSS"):0} MiB"));
}

var parts = scenario.Split(':');
var option = parts.Length > 1 ? int.Parse(parts[1], CultureInfo.InvariantCulture) : 0;
try
{
    switch (parts[0])
    {
        case "copy-up":
            Fill(Local("source.bin"), amount);
            await MeasureAsync(amount, "MB/s", () => files.File.CopyAsync(Local("source.bin"), name, true));
            break;
        case "copy-down":
            await FillShareAsync(name, amount);
            await MeasureAsync(amount, "MB/s", () => files.File.CopyAsync(name, Local("target.bin"), true));
            break;
        case "write": // write:<bytes in each call>
            await MeasureAsync(amount, "MB/s", () => WriteAsync(name, amount, option));
            break;
        case "read":
            await FillShareAsync(name, amount);
            await MeasureAsync(amount, "MB/s", () => ReadAsync(name, option));
            break;
        case "copy-to": // CopyToAsync, for example into an HTTP response
            await FillShareAsync(name, amount);
            await MeasureAsync(amount, "MB/s", async () =>
            {
                await using var stream = files.File.OpenRead(name);
                await stream.CopyToAsync(Stream.Null);
            });
            break;
        case "many-up": // many-up:<files at once>
            await MeasureAsync(amount, "MB/s", () => Task.WhenAll(Enumerable.Range(0, option).Select(i => Task.Run(() => WriteAsync(name + i, amount / option, 4 * MiB)))));
            break;
        case "many-down":
            for (var i = 0; i < option; i++)
            {
                await FillShareAsync(name + i, amount / option);
            }

            await MeasureAsync(amount, "MB/s", () => Task.WhenAll(Enumerable.Range(0, option).Select(i => Task.Run(() => ReadAsync(name + i, 4 * MiB)))));
            break;
        case "many-copy-up": // many-copy-up:<files at once>
            Fill(Local("source.bin"), amount / option);
            await MeasureAsync(amount, "MB/s", () => Task.WhenAll(Enumerable.Range(0, option).Select(i => Task.Run(() => files.File.CopyAsync(Local("source.bin"), name + i, true)))));
            break;
        case "many-copy-to": // One file to many receivers at once, as a web app would send it
        case "many-slow": // The same, with receivers that take 10 MB/s each
            await FillShareAsync(name, amount / option);
            await MeasureAsync(amount, "MB/s", () => Task.WhenAll(Enumerable.Range(0, option).Select(_ => Task.Run(async () =>
            {
                await using var stream = files.File.OpenRead(name);
                await using var target = parts[0] == "many-slow" ? new SlowStream() : Stream.Null;
                await stream.CopyToAsync(target);
            }))));
            break;
        case "many-slow-read": // The same as many-slow, with a loop of 64 KiB reads, which is how ASP.NET Core sends a FileStreamResult
            await FillShareAsync(name, amount / option);
            await MeasureAsync(amount, "MB/s", () => Task.WhenAll(Enumerable.Range(0, option).Select(_ => Task.Run(async () =>
            {
                await using var stream = files.File.OpenRead(name);
                await using var target = new SlowStream();
                var data = new byte[64 * 1024];
                while (await stream.ReadAsync(data) is > 0 and var count)
                {
                    await target.WriteAsync(data.AsMemory(0, count));
                }
            }))));
            break;
        case "many-sync": // Synchronous calls from many thread pool tasks at once: each writes a file, flushes and reads it back
            await MeasureAsync(amount, "MB/s", () => Task.WhenAll(Enumerable.Range(0, option).Select(i => Task.Run(() =>
            {
                var data = new byte[64 * 1024];
                var size = (long)amount * MiB / option;
                using (var stream = files.File.Create(name + i))
                {
                    for (var rest = size; rest > 0; rest -= data.Length)
                    {
                        stream.Write(data, 0, (int)Math.Min(data.Length, rest));
                    }

                    stream.Flush();
                }

                using var source = files.File.OpenRead(name + i);
                long total = 0;
                while (source.Read(data) is > 0 and var count)
                {
                    total += count;
                }

                if (total != size)
                {
                    throw new InvalidDataException($"Read {total} bytes instead of {size}.");
                }
            }))));
            break;
        case "read-all":
            await FillShareAsync(name, amount);
            await MeasureAsync(amount, "MB/s", () => files.File.ReadAllBytesAsync(name));
            break;
        case "lines":
            await using (var writer = files.File.CreateText(name))
            {
                for (var i = 0; i < amount * (MiB / 64); i++)
                {
                    await writer.WriteAsync("0123456789;0123456789;0123456789;0123456789;0123456789;01234567\n");
                }
            }

            await MeasureAsync(amount, "MB/s", async () =>
            {
                await foreach (var line in files.File.ReadLinesAsync(name))
                {
                    _ = line;
                }
            });
            break;
        case "random": // 4 KiB reads at random places, <option> at once
            await FillShareAsync(name, 256);
            await MeasureAsync(amount, "reads/s", () => Task.WhenAll(Enumerable.Range(0, option).Select(_ => Task.Run(async () =>
            {
                await using var stream = files.File.Open(name, new FileStreamOptions { Options = FileOptions.RandomAccess | FileOptions.Asynchronous, BufferSize = 0 });
                var buffer = new byte[4096];
                for (var i = 0; i < amount / option; i++)
                {
                    stream.Position = Random.Shared.Next(256 * MiB / 4096) * 4096L;
                    await stream.ReadExactlyAsync(buffer);
                }
            }))));
            break;
        case "small-write":
            await MeasureAsync(amount, "files/s", () => SmallAsync(amount, option, path => files.File.WriteAllBytesAsync(path, new byte[4096])));
            break;
        case "small-read":
            await SmallAsync(amount, 32, path => preparing.File.WriteAllBytesAsync(path, new byte[4096]));
            await MeasureAsync(amount, "files/s", () => SmallAsync(amount, option, path => files.File.ReadAllBytesAsync(path)));
            break;
        case "list":
            await SmallAsync(amount, 32, path => preparing.File.WriteAllBytesAsync(path, []));
            await MeasureAsync(amount, "files/s", () => Task.FromResult(files.Directory.EnumerateFiles(folder).Count()));
            break;
        case "start":
            break;
        default:
            throw new ArgumentException($"Unknown scenario {scenario}.");
    }
}
finally
{
    files.Directory.Delete(folder, true);
}

async Task WriteAsync(string path, int size, int step, DomainFileSystem? system = null)
{
    var data = new byte[step];
    Random.Shared.NextBytes(data);
    await using var stream = (system ?? files).File.Create(path);
    for (var rest = (long)size * MiB; rest > 0; rest -= step)
    {
        await stream.WriteAsync(data.AsMemory(0, (int)Math.Min(step, rest)));
    }
}

async Task ReadAsync(string path, int step)
{
    var data = new byte[step];
    await using var stream = files.File.OpenRead(path);
    while (await stream.ReadAsync(data) > 0)
    {
    }
}

Task FillShareAsync(string path, int size) => WriteAsync(path, size, 4 * MiB, preparing);

Task SmallAsync(int count, int parallel, Func<string, Task> action) =>
    Parallel.ForAsync(0, count, new ParallelOptions { MaxDegreeOfParallelism = parallel }, async (i, _) => await action(DomainPath.Combine(folder, $"s{i}.bin")));

static string Local(string file) => Path.Combine(Path.GetTempPath(), "bench-" + file);

static void Fill(string path, int size)
{
    var data = new byte[MiB];
    Random.Shared.NextBytes(data);
    using var stream = File.Create(path);
    for (var i = 0; i < size; i++)
    {
        stream.Write(data);
    }
}

async Task MeasureAsync(int size, string unit, Func<Task> action)
{
    // Preparing filled the buffer pool. Emptying it takes a few collections, because it keeps what was used recently.
    for (var i = 0; i < 4; i++)
    {
        GC.Collect(2, GCCollectionMode.Aggressive, true, true);
        await Task.Delay(50);
    }

    if (OperatingSystem.IsLinux())
    {
        // Starts the peak again from here. Windows cannot, so there it includes the preparation.
        File.WriteAllText("/proc/self/clear_refs", "5");
    }

    var (before, allocated, processor) = (Memory("VmRSS"), GC.GetTotalAllocatedBytes(true), Environment.CpuUsage.TotalTime);
    var watch = Stopwatch.StartNew();
    await action();
    var seconds = watch.Elapsed.TotalSeconds;
    var used = Environment.CpuUsage.TotalTime - processor;
    var (peak, after) = (Memory("VmHWM"), Memory("VmRSS"));
    allocated = GC.GetTotalAllocatedBytes(true) - allocated;
    // Megabytes are millions, as network speeds are given.
    var rate = unit == "MB/s" ? size * 1.048576 / seconds : size / seconds;
    Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
        $"{root[(root.LastIndexOf('\\') + 1)..],-7} {scenario,-16} {rate,8:0} {unit,-8} cpu {used.TotalSeconds / seconds,4:0.0} cores  base {before,4:0} MiB  peak +{peak - before,4:0} MiB  after +{after - before,4:0} MiB  allocated {allocated / (double)MiB,7:0.0} MiB  gen2 {GC.CollectionCount(2)}"));
}

static double Memory(string field)
{
    if (OperatingSystem.IsWindows())
    {
        using var self = Process.GetCurrentProcess();
        return (field == "VmHWM" ? self.PeakWorkingSet64 : self.WorkingSet64) / 1048576.0;
    }

    return long.Parse(File.ReadLines("/proc/self/status").First(l => l.StartsWith(field + ":", StringComparison.Ordinal)).Split(' ', StringSplitOptions.RemoveEmptyEntries)[^2].Trim(), CultureInfo.InvariantCulture) / 1024.0;
}

/// <summary>Takes 10 MB/s, like the response to a client with a slow connection.</summary>
internal sealed class SlowStream : MemoryStream
{
    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        await Task.Delay(TimeSpan.FromSeconds(buffer.Length / 10e6), cancellationToken);
}
