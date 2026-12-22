using Nulifyer.Kerberos.Smb;

namespace Nulifyer.Kerberos.Tests.Smb;

public sealed class SmbPathTests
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
        Assert.Equal(expected, SmbPath.Parse(path).ToString());

    [Theory]
    [InlineData(@"\\files1")]
    [InlineData(@"\\files1\")]
    [InlineData(@"\\files1\..\data")]
    [InlineData(@"\\?\C:\data")]
    [InlineData("\\\\files1\\data\\a\0b")]
    public void Parse_rejects_paths_without_a_share(string path) =>
        Assert.Throws<ArgumentException>(() => SmbPath.Parse(path));

    [Theory]
    [InlineData(@"\\files1\data\in\a.b.csv", "a.b.csv", ".csv", "a.b", @"\\files1\data\in")]
    [InlineData("//files1/data/a", "a", "", "a", "//files1/data")]
    [InlineData(@"\\files1\data\in\", "", "", "", @"\\files1\data\in")]
    [InlineData(@"\\files1\data", "data", "", "data", null)]
    public void Parts_are_found_on_every_platform(string path, string name, string extension, string bareName, string? directory)
    {
        Assert.Equal(name, SmbPath.GetFileName(path));
        Assert.Equal(extension, SmbPath.GetExtension(path));
        Assert.Equal(bareName, SmbPath.GetFileNameWithoutExtension(path));
        Assert.Equal(directory, SmbPath.GetDirectoryName(path));
    }

    [Fact]
    public void Combine_joins_with_a_backslash()
    {
        Assert.Equal(@"\\files1\data\in\a.csv", SmbPath.Combine(@"\\files1\data", "in", "a.csv"));
        Assert.Equal(@"\\files1\data\a.csv", SmbPath.Combine(@"\\files1\data\", "", "a.csv"));
        Assert.Equal(@"\\other\share", SmbPath.Combine(@"\\files1\data", @"\\other\share"));
        Assert.Equal(Path.Combine("local", "a.csv"), SmbPath.Combine("local", "a.csv"));
        Assert.Throws<ArgumentException>(() => SmbPath.Combine(@"\\files1\data", @"\in"));
    }

    [Fact]
    public void ChangeExtension_keeps_the_rest() =>
        Assert.Equal(@"\\files1\data.old\a.done", SmbPath.ChangeExtension(@"\\files1\data.old\a.csv", ".done"));
}
