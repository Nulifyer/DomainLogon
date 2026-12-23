using System.Security.Cryptography;
using DomainLogon.Files;
using DomainLogon.Tests.Contract;

namespace DomainLogon.Tests.Lab;

/// <summary>What the contract tests cannot cover, because a local Linux disk behaves differently or has no counterpart.</summary>
[Trait("Category", LabEnvironment.Category)]
public sealed class ShareTests
{
    private const string DataShare = @"\\" + LabEnvironment.FileServer + @"\data";
    private const string SecureShare = @"\\" + LabEnvironment.FileServer + @"\secure";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [LabFact]
    public void Errors_have_the_codes_of_Windows()
    {
        using var folder = ContractFolder.OnShare();
        DomainFile.WriteAllText(folder["a.txt"], "a");
        DomainDirectory.CreateDirectory(folder["full/sub"]);

        using (DomainFile.Open(folder["a.txt"], FileMode.Open, FileAccess.Read, FileShare.None))
        {
            AssertCode(32, () => DomainFile.ReadAllText(folder["a.txt"]));
            AssertCode(32, () => DomainFile.Delete(folder["a.txt"]));
        }

        AssertCode(80, () => DomainFile.Open(folder["a.txt"], FileMode.CreateNew));
        AssertCode(145, () => DomainDirectory.Delete(folder["full"]));
        AssertCode(67, () => DomainFile.ReadAllText($@"\\{LabEnvironment.FileServer}\nosuchshare\a.txt"));
        AssertCode(123, () => DomainFile.ReadAllText(folder["a?.txt"]));
    }

    [LabFact]
    public void Names_ignore_case()
    {
        using var folder = ContractFolder.OnShare();
        DomainFile.WriteAllText(folder["Report.CSV"], "a");

        Assert.Equal("a", DomainFile.ReadAllText(folder["REPORT.csv"]));
        Assert.Equal([folder["Report.CSV"]], DomainDirectory.GetFiles(folder.Path, "report*"));
        Assert.Equal([folder["Report.CSV"]], DomainDirectory.GetFiles(folder.Path, "*.csv"));
    }

    [LabFact]
    public void A_read_only_file_cannot_be_deleted_or_changed()
    {
        using var folder = ContractFolder.OnShare();
        DomainFile.WriteAllText(folder["a.txt"], "a");
        DomainFile.SetAttributes(folder["a.txt"], FileAttributes.ReadOnly);

        Assert.True(new DomainFileInfo(folder["a.txt"]).IsReadOnly);
        Assert.Throws<UnauthorizedAccessException>(() => DomainFile.Delete(folder["a.txt"]));
        Assert.Throws<UnauthorizedAccessException>(() => DomainFile.WriteAllText(folder["a.txt"], "b"));

        DomainFile.SetAttributes(folder["a.txt"], FileAttributes.Normal);
        DomainFile.Delete(folder["a.txt"]);
    }

    [LabFact]
    public async Task Files_move_between_the_disk_and_shares()
    {
        using var disk = ContractFolder.OnDisk();
        using var context = LabEnvironment.SignIn();
        var shares = new DomainFileSystem(context);
        var expected = RandomNumberGenerator.GetBytes(20_000_000);
        var secret = DomainPath.Combine(SecureShare, $"{Guid.NewGuid():N}.bin");
        var data = DomainPath.Combine(DataShare, $"{Guid.NewGuid():N}.bin");
        await File.WriteAllBytesAsync(disk["a.bin"], expected, Cancellation);

        await shares.File.CopyAsync(disk["a.bin"], secret, cancellationToken: Cancellation);
        await shares.File.MoveAsync(secret, data, cancellationToken: Cancellation);
        shares.File.Move(data, disk["b.bin"]);

        Assert.Equal(expected, await File.ReadAllBytesAsync(disk["b.bin"], Cancellation));
        Assert.Equal(File.GetLastWriteTimeUtc(disk["a.bin"]), File.GetLastWriteTimeUtc(disk["b.bin"]), TimeSpan.FromMilliseconds(1));
        Assert.False(shares.File.Exists(secret));
        Assert.False(shares.File.Exists(data));
    }

    [LabFact]
    public async Task A_cancelled_copy_leaves_nothing_behind()
    {
        using var folder = ContractFolder.OnShare();
        await DomainFile.WriteAllBytesAsync(folder["a.bin"], new byte[50_000_000], Cancellation);
        using var cancellation = new CancellationTokenSource();

        var copy = DomainFile.CopyAsync(folder["a.bin"], folder["b.bin"], cancellationToken: cancellation.Token);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => copy);
        Assert.False(DomainFile.Exists(folder["b.bin"]));
    }

    [LabFact]
    public void A_failed_sign_in_is_not_reported_as_a_missing_file()
    {
        using var context = new KerberosContext(KerberosCredential.FromPassword(LabEnvironment.Domain, LabEnvironment.Username, "wrong"));
        var shares = new DomainFileSystem(context);

        var error = Assert.Throws<IOException>(() => shares.File.Exists(DataShare + @"\hello.txt"));

        Assert.Equal(KerberosFailure.WrongPassword, Assert.IsType<KerberosException>(error.InnerException).Failure);
        Assert.Contains("rejected the password", error.Message);
    }

    [LabFact]
    public void An_unknown_server_is_reported()
    {
        using var context = LabEnvironment.SignIn();

        var error = Assert.Throws<IOException>(() => new DomainFileSystem(context).File.Exists(@"\\nowhere.corp.test\data\a.txt"));

        Assert.Contains("nowhere.corp.test", error.Message);
    }

    [LabFact]
    public void Without_an_account_the_error_says_how_to_set_one()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Windows signs in as the account that runs the tests.");
        var error = Assert.Throws<IOException>(() => DomainFile.ReadAllText(DataShare + @"\hello.txt"));

        Assert.Contains("KRB5_CLIENT_KTNAME", error.Message);
    }

    [LabFact]
    public void Shares_can_be_read_directly()
    {
        using var context = LabEnvironment.SignIn();
        var shares = new DomainFileSystem(context);

        Assert.True(shares.Directory.Exists(DataShare));
        Assert.Contains(DataShare + @"\hello.txt", shares.Directory.GetFiles(DataShare));
        Assert.Contains("hello.txt", shares.GetDirectoryInfo(DataShare).GetFiles().Select(f => f.Name));
        Assert.Equal("hello from samba\n", shares.File.ReadAllText("//" + LabEnvironment.FileServer + "/data/hello.txt"));
    }

    [LabFact]
    public void A_stream_outlives_the_block_that_opened_it()
    {
        using var context = LabEnvironment.SignIn();
        Stream stream;
        using (context.Use())
        {
            stream = DomainFile.OpenRead(DataShare + @"\hello.txt");
        }

        using (stream)
        {
            Assert.Equal('h', stream.ReadByte());
        }
    }

    [LabFact]
    public async Task Disposing_the_context_closes_its_connections()
    {
        var context = LabEnvironment.SignIn();
        await using var stream = await new DomainFileSystem(context).File.OpenReadAsync(DataShare + @"\hello.txt", Cancellation);

        context.Dispose();
        await Task.Delay(500, Cancellation);

        await Assert.ThrowsAsync<IOException>(() => stream.ReadExactlyAsync(new byte[1], Cancellation).AsTask());
        Assert.Throws<ObjectDisposedException>(() => new DomainFileSystem(context).File.Exists(DataShare));
    }

    private static void AssertCode(int win32, Action action) =>
        Assert.Equal(win32, Assert.Throws<IOException>(action).HResult & 0xFFFF);
}
