using System.Text;
using DomainLogon.Tests.Lab;
using Directory = DomainLogon.Files.DomainDirectory;
using DirectoryInfo = DomainLogon.Files.DomainDirectoryInfo;
using File = DomainLogon.Files.DomainFile;
using FileInfo = DomainLogon.Files.DomainFileInfo;
using Path = DomainLogon.Files.DomainPath;

namespace DomainLogon.Tests.Contract;

/// <summary>
/// Written as code for System.IO, and compiled twice: here against shares, and by the project file against System.IO itself.
/// A test that passes in both shows that the two behave the same.
/// </summary>
[Trait("Category", LabEnvironment.Category)]
public sealed class ShareContractTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static ContractFolder CreateFolder() => ContractFolder.OnShare();

    // --- Whole files ---

    [LabFact]
    public async Task Text_survives_a_round_trip()
    {
        using var folder = CreateFolder();
        const string Text = "first\r\nzweite Zeile äöü €\n日本語 🎉\n";

        File.WriteAllText(folder["a.txt"], Text);
        await File.WriteAllTextAsync(folder["b.txt"], Text, Cancellation);

        Assert.Equal(Text, File.ReadAllText(folder["a.txt"]));
        Assert.Equal(Text, await File.ReadAllTextAsync(folder["b.txt"], Cancellation));
        Assert.Equal(Encoding.UTF8.GetBytes(Text), File.ReadAllBytes(folder["a.txt"]));
    }

    [LabTheory]
    [InlineData("utf-8")]
    [InlineData("utf-16")]
    [InlineData("utf-32")]
    [InlineData("us-ascii")]
    public void An_encoding_is_written_and_detected(string name)
    {
        using var folder = CreateFolder();
        var encoding = Encoding.GetEncoding(name);

        File.WriteAllText(folder["a.txt"], "hello", encoding);

        Assert.Equal([.. encoding.GetPreamble(), .. encoding.GetBytes("hello")], File.ReadAllBytes(folder["a.txt"]));
        Assert.Equal("hello", File.ReadAllText(folder["a.txt"]));
    }

    [LabTheory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(65_536)]
    [InlineData(5_000_003)]
    public async Task Bytes_survive_a_round_trip(int length)
    {
        using var folder = CreateFolder();
        var expected = new byte[length];
        new Random(length).NextBytes(expected);

        await File.WriteAllBytesAsync(folder["a.bin"], expected, Cancellation);

        Assert.Equal(expected, await File.ReadAllBytesAsync(folder["a.bin"], Cancellation));
        Assert.Equal(expected, File.ReadAllBytes(folder["a.bin"]));
        Assert.Equal(length, new FileInfo(folder["a.bin"]).Length);
    }

    [LabFact]
    public void Lines_can_be_written_appended_and_read()
    {
        using var folder = CreateFolder();

        File.WriteAllLines(folder["a.txt"], ["one", "two"]);
        File.AppendAllLines(folder["a.txt"], ["three"]);
        File.AppendAllText(folder["a.txt"], "four");
        File.AppendAllText(folder["new.txt"], "created");

        Assert.Equal(["one", "two", "three", "four"], File.ReadAllLines(folder["a.txt"]));
        Assert.Equal(["one", "two", "three", "four"], File.ReadLines(folder["a.txt"]));
        Assert.Equal("created", File.ReadAllText(folder["new.txt"]));
    }

    [LabFact]
    public async Task Lines_can_be_read_one_at_a_time()
    {
        using var folder = CreateFolder();
        await File.WriteAllLinesAsync(folder["a.txt"], Enumerable.Range(0, 50_000).Select(i => $"line {i}"), Cancellation);

        var count = 0;
        await foreach (var line in File.ReadLinesAsync(folder["a.txt"], Cancellation))
        {
            Assert.Equal($"line {count++}", line);
        }

        Assert.Equal(50_000, count);
    }

    [LabFact]
    public void Writing_replaces_the_old_content()
    {
        using var folder = CreateFolder();
        File.WriteAllText(folder["a.txt"], "a long text");

        File.WriteAllText(folder["a.txt"], "short");

        Assert.Equal("short", File.ReadAllText(folder["a.txt"]));
    }

    // --- Missing things ---

    [LabFact]
    public void Reading_a_missing_file_fails()
    {
        using var folder = CreateFolder();

        Assert.Equal(folder["no.txt"], Assert.Throws<FileNotFoundException>(() => File.ReadAllText(folder["no.txt"])).FileName);
        Assert.Throws<FileNotFoundException>(() => File.OpenRead(folder["no.txt"]));
        Assert.Throws<FileNotFoundException>(() => File.ReadLines(folder["no.txt"]));
        Assert.Throws<FileNotFoundException>(() => File.Open(folder["no.txt"], FileMode.Truncate, FileAccess.Write));
        Assert.Throws<FileNotFoundException>(() => File.GetAttributes(folder["no.txt"]));
        Assert.Throws<FileNotFoundException>(() => File.Move(folder["no.txt"], folder["b.txt"]));
        Assert.Throws<FileNotFoundException>(() => File.Copy(folder["no.txt"], folder["b.txt"]));
        Assert.Throws<FileNotFoundException>(() => new FileInfo(folder["no.txt"]).Length);
    }

    [LabFact]
    public void Using_a_missing_folder_fails()
    {
        using var folder = CreateFolder();

        Assert.Throws<DirectoryNotFoundException>(() => File.ReadAllText(folder["no/a.txt"]));
        Assert.Throws<DirectoryNotFoundException>(() => File.WriteAllText(folder["no/a.txt"], ""));
        Assert.Throws<DirectoryNotFoundException>(() => File.Delete(folder["no/a.txt"]));
        Assert.Throws<DirectoryNotFoundException>(() => File.GetAttributes(folder["no/a.txt"]));
        Assert.Throws<DirectoryNotFoundException>(() => Directory.Delete(folder["no"]));
        Assert.Throws<DirectoryNotFoundException>(() => Directory.GetFiles(folder["no"]));
        Assert.Throws<DirectoryNotFoundException>(() => Directory.EnumerateFiles(folder["no"]));
        Assert.Throws<DirectoryNotFoundException>(() => Directory.Move(folder["no"], folder["b"]));
        File.WriteAllText(folder["a.txt"], "");
        Assert.Throws<DirectoryNotFoundException>(() => File.Move(folder["a.txt"], folder["no/a.txt"]));
    }

    [LabFact]
    public void Missing_things_have_the_year_1601_and_no_attributes()
    {
        using var folder = CreateFolder();

        Assert.Equal(1601, File.GetLastWriteTimeUtc(folder["no.txt"]).Year);
        Assert.Equal((FileAttributes)(-1), new FileInfo(folder["no.txt"]).Attributes);
        Assert.False(new FileInfo(folder["no.txt"]).Exists);
        Assert.False(new DirectoryInfo(folder["no"]).Exists);
    }

    [LabFact]
    public void Exists_tells_files_from_folders()
    {
        using var folder = CreateFolder();
        File.WriteAllText(folder["a.txt"], "");
        Directory.CreateDirectory(folder["sub"]);

        Assert.True(File.Exists(folder["a.txt"]));
        Assert.False(File.Exists(folder["a.txt"] + folder.Separator));
        Assert.False(File.Exists(folder["sub"]));
        Assert.False(File.Exists(folder["no.txt"]));
        Assert.False(File.Exists(folder["no/no.txt"]));
        Assert.False(File.Exists(null));
        Assert.False(File.Exists(""));
        Assert.True(Directory.Exists(folder["sub"]));
        Assert.True(Directory.Exists(folder["sub"] + folder.Separator));
        Assert.False(Directory.Exists(folder["a.txt"]));
        Assert.False(Directory.Exists(folder["no"]));
        Assert.False(Directory.Exists(null));
    }

    [LabFact]
    public void A_folder_cannot_be_used_as_a_file()
    {
        using var folder = CreateFolder();
        Directory.CreateDirectory(folder["sub"]);

        Assert.Throws<UnauthorizedAccessException>(() => File.ReadAllText(folder["sub"]));
        Assert.Throws<UnauthorizedAccessException>(() => File.WriteAllText(folder["sub"], ""));
        Assert.Throws<UnauthorizedAccessException>(() => File.Delete(folder["sub"]));
        Assert.Throws<FileNotFoundException>(() => File.Move(folder["sub"], folder["b"]));
    }

    // --- Copying, moving and deleting ---

    [LabFact]
    public void Deleting_a_missing_file_is_not_an_error()
    {
        using var folder = CreateFolder();
        File.WriteAllText(folder["a.txt"], "");

        File.Delete(folder["a.txt"]);
        File.Delete(folder["a.txt"]);

        Assert.False(File.Exists(folder["a.txt"]));
    }

    [LabFact]
    public void Move_renames_and_replaces_only_when_asked()
    {
        using var folder = CreateFolder();
        Directory.CreateDirectory(folder["sub"]);
        File.WriteAllText(folder["a.txt"], "a");
        File.WriteAllText(folder["b.txt"], "b");

        File.Move(folder["a.txt"], folder["sub/a.txt"]);
        Assert.Throws<IOException>(() => File.Move(folder["b.txt"], folder["sub/a.txt"]));
        Assert.Equal("a", File.ReadAllText(folder["sub/a.txt"]));
        File.Move(folder["b.txt"], folder["sub/a.txt"], overwrite: true);

        Assert.Equal("b", File.ReadAllText(folder["sub/a.txt"]));
        Assert.Empty(Directory.GetFiles(folder.Path));
    }

    [LabFact]
    public void Copy_keeps_the_time_and_replaces_only_when_asked()
    {
        using var folder = CreateFolder();
        var time = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.WriteAllText(folder["a.txt"], "a");
        File.SetLastWriteTimeUtc(folder["a.txt"], time);
        File.WriteAllText(folder["b.txt"], "b");

        File.Copy(folder["a.txt"], folder["c.txt"]);
        Assert.Throws<IOException>(() => File.Copy(folder["a.txt"], folder["b.txt"]));
        Assert.Equal("b", File.ReadAllText(folder["b.txt"]));
        File.Copy(folder["a.txt"], folder["b.txt"], overwrite: true);

        Assert.Equal("a", File.ReadAllText(folder["b.txt"]));
        Assert.Equal("a", File.ReadAllText(folder["c.txt"]));
        Assert.Equal(time, File.GetLastWriteTimeUtc(folder["c.txt"]));
    }

    [LabFact]
    public void Folders_can_be_moved()
    {
        using var folder = CreateFolder();
        Directory.CreateDirectory(folder["a/b"]);
        File.WriteAllText(folder["a/b/c.txt"], "c");
        Directory.CreateDirectory(folder["taken/full"]);

        Assert.Throws<IOException>(() => Directory.Move(folder["a"], folder["taken"]));
        Directory.Move(folder["a"], folder["z"]);

        Assert.Equal("c", File.ReadAllText(folder["z/b/c.txt"]));
        Assert.False(Directory.Exists(folder["a"]));
    }

    [LabFact]
    public void A_full_folder_is_deleted_only_when_asked()
    {
        using var folder = CreateFolder();
        Directory.CreateDirectory(folder["a/b/c"]);
        File.WriteAllText(folder["a/b/c.txt"], "c");

        Assert.Throws<IOException>(() => Directory.Delete(folder["a"]));
        Assert.True(File.Exists(folder["a/b/c.txt"]));
        Directory.Delete(folder["a"], recursive: true);

        Assert.False(Directory.Exists(folder["a"]));
    }

    [LabFact]
    public void CreateDirectory_makes_parents_and_accepts_what_exists()
    {
        using var folder = CreateFolder();

        var created = Directory.CreateDirectory(folder["a/b/c"]);
        Directory.CreateDirectory(folder["a/b/c"]);

        Assert.True(Directory.Exists(folder["a/b/c"]));
        Assert.True(created.Exists);
        Assert.Equal("c", created.Name);
        File.WriteAllText(folder["file"], "");
        Assert.Throws<IOException>(() => Directory.CreateDirectory(folder["file"]));
    }

    // --- Listing ---

    [LabFact]
    public void Listings_filter_by_kind_and_pattern()
    {
        using var folder = CreateFolder();
        foreach (var name in new[] { "a.csv", "b.csv", "b.csvx", "c.txt", "noextension", ".hidden" })
        {
            File.WriteAllText(folder[name], "");
        }

        Directory.CreateDirectory(folder["d.csv"]);

        Assert.Equal([folder["a.csv"], folder["b.csv"]], Directory.GetFiles(folder.Path, "*.csv").Order());
        Assert.Equal([folder["b.csv"], folder["b.csvx"]], Directory.GetFiles(folder.Path, "b*").Order());
        Assert.Equal([folder["a.csv"], folder["b.csv"]], Directory.GetFiles(folder.Path, "?.csv").Order());
        Assert.Equal([folder["b.csv"]], Directory.GetFiles(folder.Path, "b.csv"));
        Assert.Equal(6, Directory.GetFiles(folder.Path).Length);
        Assert.Equal(6, Directory.GetFiles(folder.Path, "*.*").Length);
        Assert.Equal([folder["d.csv"]], Directory.GetDirectories(folder.Path));
        Assert.Equal(7, Directory.GetFileSystemEntries(folder.Path).Length);
        Assert.Empty(Directory.GetFiles(folder.Path, "*.zip"));
        Assert.Empty(Directory.GetFiles(folder["d.csv"]));
        Assert.Empty(Directory.GetFiles(folder["d.csv"], "*.zip"));
    }

    [LabFact]
    public void Listings_can_include_subfolders()
    {
        using var folder = CreateFolder();
        Directory.CreateDirectory(folder["a/b"]);
        File.WriteAllText(folder["1.txt"], "");
        File.WriteAllText(folder["a/2.txt"], "");
        File.WriteAllText(folder["a/b/3.txt"], "");

        Assert.Equal([folder["1.txt"], folder["a/2.txt"], folder["a/b/3.txt"]], Directory.GetFiles(folder.Path, "*.txt", SearchOption.AllDirectories).Order());
        Assert.Equal([folder["1.txt"], folder["a/2.txt"]], Directory.GetFiles(folder.Path, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 }).Order());
        Assert.Equal([folder["a/2.txt"]], Directory.GetFiles(folder.Path, $"a{folder.Separator}*.txt"));
        Assert.Equal([folder["a"], folder["a/b"]], Directory.GetDirectories(folder.Path, "*", SearchOption.AllDirectories).Order());
    }

    [LabFact]
    public void A_listing_can_be_read_twice_and_abandoned()
    {
        using var folder = CreateFolder();
        File.WriteAllText(folder["a.txt"], "");
        File.WriteAllText(folder["b.txt"], "");

        var files = Directory.EnumerateFiles(folder.Path);

        Assert.NotEmpty(files.First());
        Assert.Equal(2, files.Count());
        Assert.Equal(2, files.Count());
    }

    [LabFact]
    public void A_large_folder_is_listed_completely()
    {
        using var folder = CreateFolder();
        Parallel.For(0, 1500, i => File.WriteAllText(folder[$"a rather long file name to fill the page {i}.txt"], ""));

        Assert.Equal(1500, Directory.EnumerateFiles(folder.Path, "*.txt").Distinct().Count());
    }

    [LabFact]
    public void Files_can_be_moved_away_while_they_are_listed()
    {
        using var folder = CreateFolder();
        Directory.CreateDirectory(folder["in"]);
        Directory.CreateDirectory(folder["done"]);
        for (var i = 0; i < 50; i++)
        {
            File.WriteAllText(folder[$"in/{i}.csv"], $"{i}");
        }

        foreach (var path in Directory.EnumerateFiles(folder["in"], "*.csv"))
        {
            File.Move(path, Path.Combine(folder["done"], Path.GetFileName(path)));
        }

        Assert.Empty(Directory.GetFiles(folder["in"]));
        Assert.Equal(50, Directory.GetFiles(folder["done"]).Length);
    }

    // --- Attributes, times and info objects ---

    [LabFact]
    public void Times_can_be_read_and_set()
    {
        using var folder = CreateFolder();
        var utc = new DateTime(2021, 6, 7, 8, 9, 10, DateTimeKind.Utc);
        var before = DateTime.UtcNow.AddMinutes(-5);
        File.WriteAllText(folder["a.txt"], "");
        Assert.InRange(File.GetLastWriteTimeUtc(folder["a.txt"]), before, DateTime.UtcNow.AddMinutes(5));

        File.SetLastWriteTimeUtc(folder["a.txt"], utc);
        Assert.Equal(utc, File.GetLastWriteTimeUtc(folder["a.txt"]));
        Assert.Equal(utc.ToLocalTime(), File.GetLastWriteTime(folder["a.txt"]));
        File.SetLastWriteTime(folder["a.txt"], utc.AddDays(1).ToLocalTime());
        Assert.Equal(utc.AddDays(1), File.GetLastWriteTimeUtc(folder["a.txt"]));
        File.SetLastAccessTimeUtc(folder["a.txt"], utc);
        Assert.Equal(utc, File.GetLastAccessTimeUtc(folder["a.txt"]));
    }

    [LabFact]
    public void Info_objects_describe_a_file()
    {
        using var folder = CreateFolder();
        File.WriteAllText(folder["report.csv"], "12345");

        var file = new FileInfo(folder["report.csv"]);

        Assert.True(file.Exists);
        Assert.Equal((folder["report.csv"], "report.csv", ".csv", 5L), (file.FullName, file.Name, file.Extension, file.Length));
        Assert.Equal(folder.Path, file.DirectoryName);
        Assert.Equal(folder.Path, file.Directory!.FullName);
        file.Delete();
        file.Refresh();
        Assert.False(file.Exists);
    }

    [LabFact]
    public void Info_objects_list_a_folder()
    {
        using var folder = CreateFolder();
        Directory.CreateDirectory(folder["sub"]);
        File.WriteAllText(folder["old.csv"], "1");
        File.WriteAllText(folder["new.csv"], "22");
        File.SetLastWriteTimeUtc(folder["old.csv"], new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc));

        var directory = new DirectoryInfo(folder.Path);
        var newest = directory.EnumerateFiles("*.csv").OrderByDescending(f => f.LastWriteTimeUtc).First();

        Assert.Equal(("new.csv", 2L), (newest.Name, newest.Length));
        Assert.Equal(["sub"], directory.GetDirectories().Select(d => d.Name));
        newest.MoveTo(folder["sub/moved.csv"]);
        Assert.Equal(folder["sub/moved.csv"], newest.FullName);
        Assert.Equal("22", File.ReadAllText(folder["sub/moved.csv"]));
    }

    // --- Streams ---

    [LabFact]
    public void CreateNew_refuses_an_existing_file()
    {
        using var folder = CreateFolder();
        File.Create(folder["a.txt"]).Dispose();

        Assert.Throws<IOException>(() => File.Open(folder["a.txt"], FileMode.CreateNew));
    }

    [LabTheory]
    [InlineData(FileMode.Create, FileAccess.Read)]
    [InlineData(FileMode.Truncate, FileAccess.Read)]
    [InlineData(FileMode.Append, FileAccess.ReadWrite)]
    public void Contradicting_options_are_rejected(FileMode mode, FileAccess access)
    {
        using var folder = CreateFolder();
        File.Create(folder["a.txt"]).Dispose();

        Assert.ThrowsAny<ArgumentException>(() => File.Open(folder["a.txt"], mode, access));
    }

    [LabFact]
    public void A_file_that_is_open_for_one_program_is_closed_to_others()
    {
        using var folder = CreateFolder();
        using var stream = File.Open(folder["a.txt"], FileMode.Create, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(typeof(IOException), Record.Exception(() => File.OpenRead(folder["a.txt"]))?.GetType());
        Assert.True(File.Exists(folder["a.txt"]));
    }

    [LabFact]
    public void Several_programs_can_read_together()
    {
        using var folder = CreateFolder();
        File.WriteAllText(folder["a.txt"], "a");

        using var first = File.OpenRead(folder["a.txt"]);
        using var second = File.OpenRead(folder["a.txt"]);

        Assert.Equal('a', first.ReadByte());
        Assert.Equal('a', second.ReadByte());
        Assert.Equal(-1, second.ReadByte());
    }

    [LabTheory]
    [InlineData(0, FileOptions.None, 400_000)]
    [InlineData(4096, FileOptions.None, 400_000)]
    [InlineData(4096, FileOptions.None, 5_000_000)]
    [InlineData(4096, FileOptions.RandomAccess, 400_000)]
    [InlineData(1_000_000, FileOptions.RandomAccess, 400_000)]
    public void A_stream_behaves_like_an_array(int bufferSize, FileOptions options, int largest)
    {
        using var folder = CreateFolder();
        var random = new Random(bufferSize);
        var model = new MemoryStream();
        using (var stream = File.Open(folder["a.bin"], new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.ReadWrite, BufferSize = bufferSize, Options = options }))
        {
            for (var step = 0; step < 400; step++)
            {
                switch (random.Next(5))
                {
                    case 0:
                        var target = random.Next((int)model.Length + 1000);
                        Assert.Equal(model.Seek(target, SeekOrigin.Begin), stream.Seek(target, SeekOrigin.Begin));
                        break;
                    case 1:
                    case 2:
                        var data = new byte[random.Next(random.Next(2) == 0 ? 100 : largest)];
                        random.NextBytes(data);
                        model.Write(data);
                        stream.Write(data);
                        break;
                    case 3:
                        var expected = new byte[random.Next(random.Next(2) == 0 ? 100 : largest)];
                        var actual = new byte[expected.Length];
                        Assert.Equal(model.ReadAtLeast(expected, expected.Length, throwOnEndOfStream: false), stream.ReadAtLeast(actual, actual.Length, throwOnEndOfStream: false));
                        Assert.Equal(expected, actual);
                        break;
                    default:
                        if (random.Next(10) == 0)
                        {
                            var length = random.Next((int)model.Length + 1000);
                            model.SetLength(length);
                            stream.SetLength(length);
                        }

                        break;
                }

                Assert.Equal(model.Length, stream.Length);
                Assert.Equal(model.Position, stream.Position);
            }
        }

        Assert.Equal(model.ToArray(), File.ReadAllBytes(folder["a.bin"]));
    }

    [LabFact]
    public async Task Streams_work_with_readers_writers_and_copying()
    {
        using var folder = CreateFolder();
        await using (var writer = File.CreateText(folder["a.txt"]))
        {
            for (var i = 0; i < 100_000; i++)
            {
                await writer.WriteLineAsync($"line {i}");
            }
        }

        await using (var source = File.OpenRead(folder["a.txt"]))
        await using (var target = File.Create(folder["b.txt"]))
        {
            source.Position = $"line 0{Environment.NewLine}".Length;
            await source.CopyToAsync(target, Cancellation);
            Assert.Equal(source.Length, source.Position);
        }

        using var reader = File.OpenText(folder["b.txt"]);
        Assert.Equal("line 1", await reader.ReadLineAsync(Cancellation));
        Assert.Equal(new FileInfo(folder["a.txt"]).Length - $"line 0{Environment.NewLine}".Length, new FileInfo(folder["b.txt"]).Length);
    }

    [LabTheory]
    [InlineData(1000)]
    [InlineData(81_920)]
    [InlineData(7_000_000)]
    public async Task A_large_file_survives_calls_of_any_size(int size)
    {
        using var folder = CreateFolder();
        var expected = new byte[30_000_001];
        new Random(size).NextBytes(expected);

        await using (var stream = File.Create(folder["a.bin"]))
        {
            foreach (var part in expected.Chunk(size))
            {
                await stream.WriteAsync(part, Cancellation);
            }

            Assert.Equal(expected.Length, stream.Length);
        }

        using (var stream = File.OpenRead(folder["a.bin"]))
        {
            var actual = new byte[expected.Length];
            var total = 0;
            while (stream.Read(actual, total, Math.Min(size, actual.Length - total)) is > 0 and var count)
            {
                total += count;
            }

            Assert.Equal(-1, stream.ReadByte());
            Assert.True(expected.AsSpan().SequenceEqual(actual));
        }

        File.Copy(folder["a.bin"], folder["b.bin"]);
        var copy = await File.ReadAllBytesAsync(folder["b.bin"], Cancellation);
        Assert.True(expected.AsSpan().SequenceEqual(copy));
    }

    [LabFact]
    public async Task A_reader_sees_what_others_append()
    {
        using var folder = CreateFolder();
        await using var writer = File.Open(folder["a.log"], FileMode.Create, FileAccess.Write, FileShare.ReadWrite);
        await using var reader = File.Open(folder["a.log"], FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var buffer = new byte[100];
        for (var i = 0; i < 5; i++)
        {
            Assert.Equal(0, await reader.ReadAsync(buffer, Cancellation));
            await writer.WriteAsync(new byte[] { 1, 2, 3 }, Cancellation);
            await writer.FlushAsync(Cancellation);
            Assert.Equal(3, await reader.ReadAsync(buffer, Cancellation));
        }

        reader.Position = 0;
        var copy = new MemoryStream();
        await reader.CopyToAsync(copy, Cancellation);
        Assert.Equal(15, copy.Length);
    }

    [LabFact]
    public void Append_starts_at_the_end_and_keeps_the_old_content()
    {
        using var folder = CreateFolder();
        File.WriteAllText(folder["a.txt"], "old");

        using (var stream = File.Open(folder["a.txt"], FileMode.Append))
        {
            Assert.Equal(3, stream.Position);
            Assert.False(stream.CanRead);
            Assert.Throws<IOException>(() => stream.Seek(0, SeekOrigin.Begin));
            stream.Write("new"u8);
        }

        Assert.Equal("oldnew", File.ReadAllText(folder["a.txt"]));
    }

    [LabFact]
    public void A_closed_or_one_way_stream_refuses_work()
    {
        using var folder = CreateFolder();
        File.WriteAllText(folder["a.txt"], "a");

        var stream = File.OpenRead(folder["a.txt"]);
        Assert.False(stream.CanWrite);
        Assert.Throws<NotSupportedException>(() => stream.WriteByte(1));
        Assert.Throws<IOException>(() => stream.Seek(-1, SeekOrigin.Begin));
        stream.Dispose();
        stream.Dispose();

        Assert.False(stream.CanRead);
        Assert.Throws<ObjectDisposedException>(() => stream.ReadByte());
    }

    [LabFact]
    public void DeleteOnClose_removes_the_file()
    {
        using var folder = CreateFolder();

        using (File.Open(folder["a.txt"], new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Options = FileOptions.DeleteOnClose }))
        {
            Assert.True(File.Exists(folder["a.txt"]));
        }

        Assert.False(File.Exists(folder["a.txt"]));
    }

    [LabFact]
    public void Paths_with_dots_and_double_separators_are_resolved()
    {
        using var folder = CreateFolder();
        Directory.CreateDirectory(folder["sub"]);
        File.WriteAllText(folder["a.txt"], "a");

        Assert.Equal("a", File.ReadAllText(folder["sub/../a.txt"]));
        Assert.Equal("a", File.ReadAllText(folder["./a.txt"]));
        Assert.Equal("a", File.ReadAllText(folder["/a.txt"]));
    }

    [LabFact]
    public void Unusual_names_work()
    {
        using var folder = CreateFolder();
        foreach (var name in new[] { "with space.txt", "ümläut €.txt", "日本語.txt", "emoji 🎉.txt", "a%20b#[1]{2}~!@$&'()+,;=.txt", new string('x', 200) + ".txt" })
        {
            File.WriteAllText(folder[name], name);

            Assert.Equal(name, File.ReadAllText(folder[name]));
            Assert.Contains(folder[name], Directory.GetFiles(folder.Path));
        }
    }
}
