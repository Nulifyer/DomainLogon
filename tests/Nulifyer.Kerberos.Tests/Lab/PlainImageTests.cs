using System.Globalization;
using Nulifyer.Kerberos.Sql;

namespace Nulifyer.Kerberos.Tests.Lab;

/// <summary>Runs in Microsoft's plain Alpine image, which has no ICU libraries. File shares must work there; SQL cannot.</summary>
[Trait("Category", LabEnvironment.Category)]
public sealed class PlainImageTests
{
    [Fact]
    public void Sql_names_the_image_to_use()
    {
        Assert.SkipWhen(!IsInvariant(), "This image has the ICU libraries.");
        using var context = LabEnvironment.SignIn();

        var error = Assert.Throws<PlatformNotSupportedException>(() => new KerberosSqlConnectionFactory("Server=sql1.corp.test", context));

        Assert.Contains("-extra", error.Message);
    }

    private static bool IsInvariant() => Environment.GetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT") == "true"
        || CultureInfo.GetCultures(CultureTypes.AllCultures).Length < 10;
}
