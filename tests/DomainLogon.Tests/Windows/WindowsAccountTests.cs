using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using DomainLogon.Files;

namespace DomainLogon.Tests.Windows;

/// <summary>
/// Local files on a Windows computer that is joined to the domain. Set DOMAINLOGON_DOMAIN, DOMAINLOGON_USERNAME and DOMAINLOGON_PASSWORD
/// to a normal account that is not the one running the tests.
/// </summary>
[Trait("Category", "Windows")]
[SupportedOSPlatform("windows")]
public sealed class WindowsAccountTests : IDisposable
{
    private static readonly string? Domain = Environment.GetEnvironmentVariable("DOMAINLOGON_DOMAIN");
    private static readonly string? Username = Environment.GetEnvironmentVariable("DOMAINLOGON_USERNAME");
    private static readonly string? Password = Environment.GetEnvironmentVariable("DOMAINLOGON_PASSWORD");

    private readonly DirectoryInfo folder;
    private readonly KerberosContext context;
    private readonly SecurityIdentifier account;
    private readonly SecurityIdentifier process;

    public WindowsAccountTests()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows() && Domain is not null && Username is not null && Password is not null, "Needs a domain-joined Windows computer.");
        folder = Directory.CreateTempSubdirectory("domainlogon-");
        context = SignIn();
        account = (SecurityIdentifier)new NTAccount($"{Username}@{Domain}").Translate(typeof(SecurityIdentifier));
        process = WindowsIdentity.GetCurrent().User!;
    }

    public void Dispose()
    {
        context.Dispose();
        folder.Delete(recursive: true);
    }

    [Fact]
    public async Task Files_are_opened_as_the_account_and_plain_File_as_the_process()
    {
        AllowOnly(folder, account, process);
        var (ours, plain) = (Path.Combine(folder.FullName, "ours.txt"), Path.Combine(folder.FullName, "plain.txt"));

        using (context.Use())
        {
            await DomainFile.WriteAllTextAsync(ours, "a", TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(plain, "a", TestContext.Current.CancellationToken);
        }

        Assert.Equal(account, Owner(ours));
        Assert.NotEqual(account, Owner(plain));
    }

    [Fact]
    public void A_file_closed_to_the_account_is_refused()
    {
        var file = Path.Combine(folder.FullName, "a.txt");
        File.WriteAllText(file, "a");
        AllowOnly(folder, process);

        Assert.Throws<UnauthorizedAccessException>(() => new DomainFileSystem(context).File.ReadAllText(file));
        using var asProcess = SignIn(new() { LocalFilesAsProcess = true });
        Assert.Equal("a", new DomainFileSystem(asProcess).File.ReadAllText(file));
    }

    [Fact]
    public void Subfolders_are_searched_as_the_account()
    {
        var open = folder.CreateSubdirectory("open");
        var closed = folder.CreateSubdirectory("closed");
        File.WriteAllText(Path.Combine(open.FullName, "a.txt"), "a");
        File.WriteAllText(Path.Combine(closed.FullName, "b.txt"), "b");
        AllowOnly(closed, process);
        AllowOnly(open, account, process);
        AllowOnly(folder, account, process);

        var found = new DomainFileSystem(context).Directory.GetFiles(folder.FullName, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });

        Assert.Equal([Path.Combine(open.FullName, "a.txt")], found);
    }

    [Fact]
    public void An_open_file_outlives_the_context()
    {
        AllowOnly(folder, account, process);
        var stream = new DomainFileSystem(context).File.Create(Path.Combine(folder.FullName, "a.txt"));

        context.Dispose();

        stream.WriteByte(1);
        stream.Dispose();
    }

    private static KerberosContext SignIn(KerberosOptions? options = null) =>
        new(KerberosCredential.FromPassword(Domain!, Username!, Password!), options);

    private static IdentityReference? Owner(string path) => new FileInfo(path).GetAccessControl().GetOwner(typeof(SecurityIdentifier));

    private static void AllowOnly(DirectoryInfo folder, params SecurityIdentifier[] accounts)
    {
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var allowed in accounts)
        {
            security.AddAccessRule(new(allowed, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        }

        folder.SetAccessControl(security);
    }
}
