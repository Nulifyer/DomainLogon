using Nulifyer.Kerberos.Smb;
using Nulifyer.Kerberos.Tests.Lab;

namespace Nulifyer.Kerberos.Tests.Contract;

/// <summary>An empty folder for one contract test, on a share or on the local disk.</summary>
public sealed class ContractFolder : IDisposable
{
    private readonly KerberosContext context = LabEnvironment.SignIn();
    private readonly IDisposable scope;
    private readonly bool isLocal;

    private ContractFolder(string root, char separator, bool isLocal)
    {
        Path = $"{root}{separator}contract-{Guid.NewGuid():N}";
        Separator = separator;
        this.isLocal = isLocal;
        scope = context.Use();
        SmbDirectory.CreateDirectory(Path);
    }

    public string Path { get; }

    public char Separator { get; }

    public static ContractFolder OnShare() => new($@"\\{LabEnvironment.FileServer}\data", '\\', isLocal: false);

    public static ContractFolder OnDisk() => new(System.IO.Path.GetTempPath().TrimEnd('/', '\\'), System.IO.Path.DirectorySeparatorChar, isLocal: true);

    /// <summary>The path of something in this folder, written with the separator of the target.</summary>
    public string this[string name] => Path + Separator + name.Replace('/', Separator);

    public void Dispose()
    {
        if (isLocal)
        {
            Directory.Delete(Path, recursive: true);
        }
        else
        {
            SmbDirectory.Delete(Path, recursive: true);
        }

        scope.Dispose();
        context.Dispose();
    }
}
