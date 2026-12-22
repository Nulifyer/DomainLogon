namespace Nulifyer.Kerberos.Tests.Core;

public sealed class KerberosCredentialTests
{
    [Theory]
    [InlineData("svc-app", "svc-app@CORP.EXAMPLE")]
    [InlineData("svc-app@corp.example", "svc-app@CORP.EXAMPLE")]
    [InlineData("CORP\\svc-app", "svc-app@CORP.EXAMPLE")]
    [InlineData(" svc-app ", "svc-app@CORP.EXAMPLE")]
    [InlineData("svc-app@mail.example", "svc-app@mail.example@CORP.EXAMPLE")]
    public void FromPassword_accepts_the_usual_ways_to_write_an_account(string username, string expected)
    {
        var credential = KerberosCredential.FromPassword("corp.example", username, "secret");

        Assert.Equal(expected, credential.Load().Account);
        Assert.Equal("CORP.EXAMPLE", credential.Load().Realm);
    }

    [Fact]
    public void FromPassword_rejects_a_short_domain_name()
    {
        var error = Assert.Throws<ArgumentException>(() => KerberosCredential.FromPassword("CORP", "svc-app", "secret"));

        Assert.Contains("corp.example", error.Message);
    }

    [Fact]
    public void ToString_does_not_show_the_password() =>
        Assert.DoesNotContain("secret", KerberosCredential.FromPassword("corp.example", "svc-app", "secret").ToString());

    [Theory]
    [InlineData(null, null, null)]
    [InlineData("", " ", "")]
    public void FromSettings_with_nothing_set_is_the_process_identity(string? domain, string? username, string? password) =>
        Assert.Same(KerberosCredential.Process, KerberosCredential.FromSettings(domain, username, password));

    [Theory]
    [InlineData("corp.example", "svc-app", null, "password")]
    [InlineData("corp.example", null, "secret", "username")]
    [InlineData(null, "svc-app", "secret", "domain")]
    [InlineData("corp.example", null, null, "username and password")]
    public void FromSettings_half_filled_is_an_error(string? domain, string? username, string? password, string missing)
    {
        var error = Assert.Throws<ArgumentException>(() => KerberosCredential.FromSettings(domain, username, password));

        Assert.Contains(missing + " missing", error.Message);
    }

    [Fact]
    public async Task A_missing_keytab_is_reported_with_its_path()
    {
        using var context = new KerberosContext(KerberosCredential.FromKeytab("/no/such/file.keytab"));

        var error = await Assert.ThrowsAsync<KerberosException>(() => context.SignInAsync(TestContext.Current.CancellationToken));

        Assert.Contains("/no/such/file.keytab", error.Message);
    }
}
