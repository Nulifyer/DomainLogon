using DomainPass.Files;

namespace DomainPass.Tests.Smb;

public sealed class LocalFileTests : IDisposable
{
    private readonly string folder = Directory.CreateTempSubdirectory("domainpass-").FullName;

    public void Dispose() => Directory.Delete(folder, recursive: true);

    // A disposed context refuses to run local work, so anything that still succeeds would run as the wrong account on Windows.
    [Fact]
    public async Task Every_local_operation_goes_through_the_account()
    {
        var file = Path.Combine(folder, "a.txt");
        await File.WriteAllTextAsync(file, "a", TestContext.Current.CancellationToken);
        var context = new KerberosContext(KerberosCredential.FromPassword("corp.example", "svc-app", "secret"));
        var files = new DomainFileSystem(context);
        var listing = files.Directory.EnumerateFiles(folder);
        context.Dispose();

        Action[] operations =
        [
            () => files.File.ReadAllText(file),
            () => files.File.WriteAllText(file, "b"),
            () => files.File.Exists(file),
            () => files.File.SetAttributes(file, FileAttributes.ReadOnly),
            () => files.File.Copy(file, file + "2"),
            () => files.File.Move(file, file + "2"),
            () => files.File.Delete(file),
            () => files.GetFileInfo(file).Refresh(),
            () => files.Directory.CreateDirectory(Path.Combine(folder, "sub")),
            () => files.Directory.Move(folder, folder + "2"),
            () => files.Directory.Delete(folder, recursive: true),
            () => files.Directory.GetFiles(folder),
            () => _ = listing.Count()
        ];

        Assert.All(operations, operation => Assert.Throws<ObjectDisposedException>(operation));
        await Assert.ThrowsAsync<ObjectDisposedException>(() => files.File.CopyAsync(file, file + "2", cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal([file], Directory.GetFileSystemEntries(folder));
        Assert.Equal("a", await File.ReadAllTextAsync(file, TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Elsewhere_than_on_Windows_local_files_need_no_sign_in()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows opens local files as the account.");
        using var context = new KerberosContext(KerberosCredential.FromPassword("corp.example", "svc-app", "secret"));

        new DomainFileSystem(context).File.WriteAllText(Path.Combine(folder, "a.txt"), "a");

        Assert.Equal("a", File.ReadAllText(Path.Combine(folder, "a.txt")));
    }
}
