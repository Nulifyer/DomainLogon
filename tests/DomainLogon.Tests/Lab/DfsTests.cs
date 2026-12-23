using DomainLogon.Files;

namespace DomainLogon.Tests.Lab;

/// <summary>Paths that lead to another server. The namespace <c>dfs</c> is on the domain controller, its targets are on the file server.</summary>
[Trait("Category", LabEnvironment.Category)]
public sealed class DfsTests : IDisposable
{
    private const string Namespace = @"\\dc1.corp.test\dfs";
    private const string Target = @"\\" + LabEnvironment.FileServer + @"\data";

    private readonly KerberosContext context = LabEnvironment.SignIn();
    private readonly DomainFileSystem shares;
    private readonly string name = $"{Guid.NewGuid():N}";

    public DfsTests() => shares = new DomainFileSystem(context);

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public void Dispose()
    {
        if (shares.Directory.Exists($@"{Target}\{name}"))
        {
            shares.Directory.Delete($@"{Target}\{name}", recursive: true);
        }

        context.Dispose();
    }

    [LabTheory]
    [InlineData(@"\data")]
    [InlineData(@"\DATA")]
    [InlineData(@"\replicated")]
    public async Task Files_behind_a_link_work_like_any_other(string link)
    {
        var folder = $@"{Namespace}{link}\{name}";

        await shares.Directory.CreateDirectoryAsync($@"{folder}\sub", Cancellation);
        await shares.File.WriteAllTextAsync($@"{folder}\a.txt", "behind a link", Cancellation);
        shares.File.Move($@"{folder}\a.txt", $@"{folder}\sub\b.txt");
        shares.File.Copy($@"{folder}\sub\b.txt", $@"{folder}\c.txt");

        Assert.Equal("behind a link", await shares.File.ReadAllTextAsync($@"{Target}\{name}\sub\b.txt", Cancellation));
        Assert.Equal([$@"{folder}\c.txt", $@"{folder}\sub\b.txt"], shares.Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Order());
        Assert.False(shares.File.Exists($@"{folder}\missing.txt"));

        shares.Directory.Delete(folder, recursive: true);
        Assert.False(shares.Directory.Exists($@"{Target}\{name}"));
    }

    [LabFact]
    public void A_link_can_name_its_server_without_the_domain()
    {
        var file = $@"{Namespace}\folder\secure\{name}.txt";

        shares.File.WriteAllText(file, "short name");

        Assert.Equal("short name", shares.File.ReadAllText($@"\\{LabEnvironment.FileServer}\secure\{name}.txt"));
        shares.File.Delete(file);
    }

    [LabFact]
    public void Files_move_between_links()
    {
        var folder = $@"{Namespace}\data\{name}";
        shares.Directory.CreateDirectory(folder);
        shares.File.WriteAllText($@"{folder}\a.txt", "a");

        // The first goes to another share, the second to the same share through another link.
        shares.File.Move($@"{folder}\a.txt", $@"{Namespace}\folder\secure\{name}.txt");
        shares.File.Move($@"{Namespace}\folder\secure\{name}.txt", $@"{folder}\b.txt");
        shares.File.Move($@"{folder}\b.txt", $@"{Namespace}\replicated\{name}\c.txt");
        shares.Directory.Move(folder, $@"{Namespace}\replicated\{name}-moved");

        Assert.Equal("a", shares.File.ReadAllText($@"{Target}\{name}-moved\c.txt"));
        shares.Directory.Delete($@"{Target}\{name}-moved", recursive: true);
    }

    [LabFact]
    public void A_namespace_lists_its_links_and_searches_behind_them()
    {
        var file = $@"{Namespace}\folder\secure\{name}.txt";
        shares.File.WriteAllText(file, "a");

        Assert.Contains($@"{Namespace}\data", shares.Directory.GetDirectories(Namespace));
        Assert.Contains($@"{Namespace}\folder\secure", shares.Directory.GetDirectories($@"{Namespace}\folder"));
        // The namespace also has broken links, so the search starts at a folder without them.
        Assert.Equal([file], shares.Directory.GetFiles($@"{Namespace}\folder", $"{name}*", SearchOption.AllDirectories));

        shares.File.Delete(file);
    }

    [LabFact]
    public void Deleting_a_folder_never_empties_the_share_behind_a_link_in_it()
    {
        shares.File.WriteAllText($@"\\{LabEnvironment.FileServer}\secure\{name}.txt", "keep");

        var error = Assert.Throws<IOException>(() => shares.Directory.Delete($@"{Namespace}\folder", recursive: true));

        Assert.Contains("is a DFS link", error.Message);
        Assert.True(shares.File.Exists($@"\\{LabEnvironment.FileServer}\secure\{name}.txt"));
        shares.File.Delete($@"\\{LabEnvironment.FileServer}\secure\{name}.txt");
    }

    [LabFact]
    public void Links_that_lead_nowhere_are_reported()
    {
        Assert.Contains("gone.corp.test", Assert.Throws<IOException>(() => shares.File.Exists($@"{Namespace}\broken\a.txt")).Message);
        Assert.Throws<IOException>(() => shares.File.Exists($@"{Namespace}\loop\a.txt"));
    }

    [LabTheory]
    [InlineData("corp.test")]
    [InlineData("CORP")]
    public void A_path_can_start_with_the_domain(string domain)
    {
        Assert.Contains($@"\\{domain}\sysvol\corp.test", shares.Directory.GetDirectories($@"\\{domain}\sysvol"));
        Assert.True(shares.Directory.Exists($@"\\{domain}\sysvol\corp.test\Policies"));
    }

    [LabTheory]
    [InlineData("corp.test")]
    [InlineData("CORP")]
    public void A_namespace_of_the_domain_leads_to_its_shares(string domain)
    {
        Assert.SkipUnless(LabEnvironment.IsWindowsServer, "Samba cannot host a namespace of the domain.");
        var folder = $@"\\{domain}\public\data\{name}";

        shares.Directory.CreateDirectory(folder);
        shares.File.WriteAllText($@"{folder}\a.txt", "a");

        Assert.Equal("a", shares.File.ReadAllText($@"{Target}\{name}\a.txt"));
        Assert.Contains($@"\\{domain}\public\data", shares.Directory.GetDirectories($@"\\{domain}\public"));
        // Other tests delete their folders meanwhile, and such a folder refuses access for a moment.
        var everything = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = 0 };
        Assert.Contains($@"{folder}\a.txt", shares.Directory.GetFiles($@"\\{domain}\public", "a.txt", everything));
    }

    [LabFact]
    public void An_unknown_namespace_of_the_domain_is_reported()
    {
        var error = Assert.Throws<IOException>(() => shares.File.Exists(@"\\corp.test\nothing\a.txt"));

        Assert.Contains("no DFS namespace", error.Message);
    }
}
