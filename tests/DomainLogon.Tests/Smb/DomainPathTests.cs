using DomainLogon.Files;

namespace DomainLogon.Tests.Smb;

public sealed class DomainPathTests
{
    [Theory]
    [InlineData(@"\\files1\data\in\a.csv", @"\\files1\data\in\a.csv")]
    [InlineData("//files1/data/in/a.csv", @"\\files1\data\in\a.csv")]
    [InlineData(@"\\files1\data\", @"\\files1\data")]
    [InlineData(@"\\files1\data\\in\.\x\..\a.csv", @"\\files1\data\in\a.csv")]
    [InlineData(@"\\files1\data\..\..\a.csv", @"\\files1\data\a.csv")]
    [InlineData(@"\\?\UNC\files1\data\a.csv", @"\\files1\data\a.csv")]
    [InlineData(@"\\files1\data\a.csv. . ", @"\\files1\data\a.csv")]
    public void Parse_reads_every_form_of_a_share_path(string path, string expected) =>
        Assert.Equal(expected, DomainPath.Parse(path).ToString());

    [Theory]
    [InlineData(@"\\files1")]
    [InlineData(@"\\files1\")]
    [InlineData(@"\\files1\..\data")]
    [InlineData(@"\\?\C:\data")]
    [InlineData("\\\\files1\\data\\a\0b")]
    public void Parse_rejects_paths_without_a_share(string path) =>
        Assert.Throws<ArgumentException>(() => DomainPath.Parse(path));

    [Theory]
    [InlineData(@"\\files1\data\in\a.b.csv", "a.b.csv", ".csv", "a.b", @"\\files1\data\in")]
    [InlineData("//files1/data/a", "a", "", "a", "//files1/data")]
    [InlineData(@"\\files1\data\in\", "", "", "", @"\\files1\data\in")]
    [InlineData(@"\\files1\data", "data", "", "data", null)]
    public void Parts_are_found_on_every_platform(string path, string name, string extension, string bareName, string? directory)
    {
        Assert.Equal(name, DomainPath.GetFileName(path));
        Assert.Equal(extension, DomainPath.GetExtension(path));
        Assert.Equal(bareName, DomainPath.GetFileNameWithoutExtension(path));
        Assert.Equal(directory, DomainPath.GetDirectoryName(path));
    }

    [Fact]
    public void Combine_joins_with_a_backslash()
    {
        Assert.Equal(@"\\files1\data\in\a.csv", DomainPath.Combine(@"\\files1\data", "in", "a.csv"));
        Assert.Equal(@"\\files1\data\a.csv", DomainPath.Combine(@"\\files1\data\", "", "a.csv"));
        Assert.Equal(@"\\other\share", DomainPath.Combine(@"\\files1\data", @"\\other\share"));
        Assert.Equal(Path.Combine("local", "a.csv"), DomainPath.Combine("local", "a.csv"));
        Assert.Throws<ArgumentException>(() => DomainPath.Combine(@"\\files1\data", @"\in"));
    }

    [Fact]
    public void ChangeExtension_keeps_the_rest() =>
        Assert.Equal(@"\\files1\data.old\a.done", DomainPath.ChangeExtension(@"\\files1\data.old\a.csv", ".done"));
}
