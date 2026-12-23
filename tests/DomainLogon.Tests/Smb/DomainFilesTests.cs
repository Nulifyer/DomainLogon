using System.Reflection;
using DomainLogon.Files;
using DomainLogon.Files.Backends;

namespace DomainLogon.Tests.Smb;

public sealed class DomainFilesTests
{
    // They need features of the local operating system, or a file handle.
    private static readonly string[] NotOffered =
    [
        "CreateSymbolicLink", "ResolveLinkTarget", "OpenHandle", "Encrypt", "Decrypt", "Replace", "GetUnixFileMode", "SetUnixFileMode",
        "CreateTempSubdirectory", "GetCurrentDirectory", "SetCurrentDirectory", "GetDirectoryRoot", "GetLogicalDrives", "GetParent",
        "GetCreationTime", "GetCreationTimeUtc", "SetCreationTime", "SetCreationTimeUtc",
        "GetLastAccessTime", "GetLastAccessTimeUtc", "SetLastAccessTime", "SetLastAccessTimeUtc",
        "GetLastWriteTime", "GetLastWriteTimeUtc", "SetLastWriteTime", "SetLastWriteTimeUtc",
        // New in .NET 11
        "CreateHardLink", "OpenNullHandle"
    ];

    [Theory]
    [InlineData(typeof(File), typeof(DomainFile))]
    [InlineData(typeof(Directory), typeof(DomainDirectory))]
    public void Every_operation_of_System_IO_is_offered(Type original, Type ours) =>
        Assert.Empty(Names(original).Except(Names(ours)).Except(NotOffered));

    [Theory]
    [InlineData(typeof(DomainFiles), typeof(DomainFile))]
    [InlineData(typeof(DomainDirectories), typeof(DomainDirectory))]
    public void The_injected_and_the_static_form_are_the_same(Type injected, Type statics) =>
        Assert.Equal(Signatures(injected, BindingFlags.Instance), Signatures(statics, BindingFlags.Static));

    [Theory]
    [InlineData("*.csv", "*.csv")]
    [InlineData("orders*", "orders*")]
    [InlineData("a.csv", "a.csv")]
    [InlineData("*.*", "*")]
    [InlineData("?.csv", "*")]
    [InlineData("*a*", "*")]
    [InlineData("*.", "*")]
    [InlineData("", "*")]
    public void Only_simple_patterns_go_to_the_server(string pattern, string expected) =>
        Assert.Equal(expected, ShareBackend.GetServerPattern(pattern, new EnumerationOptions()));

    [Fact]
    public void A_share_path_that_lost_a_backslash_is_reported()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), @"On Windows, \files1 is a folder on the current drive.");
        using var context = new KerberosContext(KerberosCredential.FromPassword("corp.example", "svc-app", "secret"));

        var error = Assert.Throws<ArgumentException>(() => new DomainFileSystem(context).File.ReadAllText(@"\files1\data\a.txt"));

        Assert.Contains("starts with one backslash", error.Message);
    }

    private static IEnumerable<string> Names(Type type) =>
        type.GetMethods(BindingFlags.Public | BindingFlags.Static).Select(m => m.Name).Distinct();

    private static IEnumerable<string> Signatures(Type type, BindingFlags kind) => type
        .GetMethods(BindingFlags.Public | BindingFlags.DeclaredOnly | kind)
        .Select(m => $"{m.ReturnType} {m.Name}({string.Join(", ", m.GetParameters().Select(p => $"{p.ParameterType} {p.Name} {p.HasDefaultValue}"))})")
        .Order();
}
