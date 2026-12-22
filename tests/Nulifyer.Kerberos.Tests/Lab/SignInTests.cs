using System.Diagnostics;

namespace Nulifyer.Kerberos.Tests.Lab;

[Trait("Category", LabEnvironment.Category)]
public sealed class SignInTests
{
    private const string Service = "cifs/" + LabEnvironment.FileServer;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [LabFact]
    public async Task A_password_gets_a_service_ticket()
    {
        using var context = LabEnvironment.SignIn();

        var ticket = await context.GetTicketAsync(Service, Cancellation);

        Assert.Equal(Service, ticket.Service);
        Assert.Equal(32, ticket.SessionKey.Length);
        Assert.InRange(ticket.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.FromHours(9), TimeSpan.FromHours(11));
        Assert.True(ticket.RenewAt < ticket.ExpiresAt);
    }

    [LabFact]
    public async Task Each_ticket_is_a_new_proof()
    {
        using var context = LabEnvironment.SignIn();

        var first = await context.GetTicketAsync(Service, Cancellation);
        var second = await context.GetTicketAsync(Service, Cancellation);

        Assert.False(first.Token.Span.SequenceEqual(second.Token.Span));
    }

    [LabFact]
    public async Task A_keytab_gets_a_service_ticket()
    {
        using var context = new KerberosContext(KerberosCredential.FromKeytab(LabEnvironment.Keytab));

        Assert.NotEmpty((await context.GetTicketAsync(Service, Cancellation)).Token.ToArray());
    }

    [LabFact]
    public async Task A_ticket_cache_from_kinit_gets_a_service_ticket()
    {
        using var context = new KerberosContext(KerberosCredential.FromTicketCache("FILE:" + LabEnvironment.TicketCache));

        Assert.NotEmpty((await context.GetTicketAsync(Service, Cancellation)).Token.ToArray());
    }

    [LabFact]
    public async Task Many_callers_share_one_sign_in()
    {
        using var context = LabEnvironment.SignIn();

        var tickets = await Task.WhenAll(Enumerable.Range(0, 50).Select(_ => context.GetTicketAsync(Service, Cancellation)));

        Assert.Single(tickets.Select(t => t.ExpiresAt).Distinct());
    }

    [LabFact]
    public async Task A_wrong_password_is_reported_and_not_tried_again()
    {
        using var context = new KerberosContext(KerberosCredential.FromPassword(LabEnvironment.Domain, LabEnvironment.Username, "wrong"));

        var first = await Assert.ThrowsAsync<KerberosException>(() => context.SignInAsync(Cancellation));
        var second = await Assert.ThrowsAsync<KerberosException>(() => context.SignInAsync(Cancellation));

        Assert.Equal(KerberosFailure.WrongPassword, first.Failure);
        Assert.Equal(KerberosFailure.WrongPassword, second.Failure);
        Assert.Contains("not tried again until", second.Message);
    }

    [LabFact]
    public Task An_unknown_account_is_reported() => AssertFails("nobody", KerberosFailure.UnknownAccount);

    [LabFact]
    public Task A_disabled_account_is_reported() => AssertFails("disabled", KerberosFailure.AccountDisabled);

    [LabFact]
    public Task A_password_that_must_change_is_reported() => AssertFails("mustchange", KerberosFailure.PasswordExpired);

    [LabFact]
    public async Task An_unknown_service_is_reported_with_its_name()
    {
        using var context = LabEnvironment.SignIn();

        var error = await Assert.ThrowsAsync<KerberosException>(() => context.GetTicketAsync("cifs/alias.corp.test", Cancellation));

        Assert.Equal(KerberosFailure.UnknownService, error.Failure);
        Assert.Contains("cifs/alias.corp.test", error.Message);
    }

    [LabFact]
    public async Task A_domain_that_does_not_exist_is_reported()
    {
        using var context = new KerberosContext(KerberosCredential.FromPassword("nowhere.test", "appuser", "x"));

        var error = await Assert.ThrowsAsync<KerberosException>(() => context.SignInAsync(Cancellation));

        Assert.Equal(KerberosFailure.NoDomainController, error.Failure);
        Assert.Contains("NOWHERE.TEST", error.Message);
    }

    [LabFact]
    public async Task An_unreachable_controller_is_skipped()
    {
        using var context = LabEnvironment.SignIn(new() { DomainControllers = ["10.89.77.99", "dc1.corp.test"] });

        var watch = Stopwatch.StartNew();
        await context.SignInAsync(Cancellation);

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [LabFact]
    public async Task Only_unreachable_controllers_is_reported()
    {
        using var context = LabEnvironment.SignIn(new() { DomainControllers = ["10.89.77.99"] });

        var error = await Assert.ThrowsAsync<KerberosException>(() => context.SignInAsync(Cancellation));

        Assert.Equal(KerberosFailure.NoDomainController, error.Failure);
    }

    [LabFact]
    [Trait("Speed", "Slow")]
    public async Task Tickets_are_replaced_before_they_expire()
    {
        using var context = LabEnvironment.SignIn(new() { TicketLifetime = LabEnvironment.ShortestLifetime });
        var first = await context.GetTicketAsync(Service, Cancellation);

        await Task.Delay(first.RenewAt - DateTimeOffset.UtcNow + TimeSpan.FromSeconds(1), Cancellation);
        var second = await context.GetTicketAsync(Service, Cancellation);

        Assert.InRange(first.ExpiresAt - DateTimeOffset.UtcNow, TimeSpan.Zero, LabEnvironment.ShortestLifetime);
        Assert.True(second.ExpiresAt > first.ExpiresAt);
    }

    private static async Task AssertFails(string username, KerberosFailure expected)
    {
        using var context = new KerberosContext(KerberosCredential.FromPassword(LabEnvironment.Domain, username, LabEnvironment.Password));

        var error = await Assert.ThrowsAsync<KerberosException>(() => context.SignInAsync(Cancellation));

        Assert.Equal(expected, error.Failure);
    }
}
