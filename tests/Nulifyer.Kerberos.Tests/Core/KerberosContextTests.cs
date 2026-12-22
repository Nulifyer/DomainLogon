namespace Nulifyer.Kerberos.Tests.Core;

public sealed class KerberosContextTests
{
    private static KerberosContext Create(string username) =>
        new(KerberosCredential.FromPassword("corp.example", username, "secret"));

    [Fact]
    public async Task Use_selects_the_innermost_context_and_follows_await()
    {
        using var outer = Create("outer");
        using var inner = Create("inner");
        var before = KerberosContext.Current;

        using (outer.Use())
        {
            using (inner.Use())
            {
                await Task.Yield();
                Assert.Same(inner, KerberosContext.Current);
            }

            Assert.Same(outer, KerberosContext.Current);
        }

        Assert.Same(before, KerberosContext.Current);
    }

    [Fact]
    public async Task Use_does_not_affect_other_tasks()
    {
        using var context = Create("one");
        var other = Task.Run(async () =>
        {
            await Task.Delay(50, TestContext.Current.CancellationToken);
            return KerberosContext.Current;
        }, TestContext.Current.CancellationToken);

        using (context.Use())
        {
            Assert.NotSame(context, await other);
        }
    }

    [Fact]
    public async Task A_disposed_context_refuses_work()
    {
        var context = Create("one");
        context.Dispose();
        context.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => context.GetTicketAsync("cifs/files", TestContext.Current.CancellationToken));
        Assert.Throws<ObjectDisposedException>(() => context.Use());
    }

    [Theory]
    [InlineData(600, 590)]
    [InlineData(10, 5)]
    public void Tickets_are_renewed_ten_minutes_early_or_halfway(int lifetimeMinutes, int expectedMinutes)
    {
        var issuedAt = DateTimeOffset.UnixEpoch;

        Assert.Equal(issuedAt.AddMinutes(expectedMinutes), SignedInSession.GetRenewTime(issuedAt, issuedAt.AddMinutes(lifetimeMinutes)));
    }
}
