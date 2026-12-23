using DomainLogon.Files.Protocol;

namespace DomainLogon.Tests.Smb;

public sealed class SmbCreditWindowTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Numbers_have_no_gap_when_charges_differ()
    {
        var window = new SmbCreditWindow();
        window.Grant(9);

        Assert.Equal(new SmbCredit(0, 4), await TakeAsync(window, 4, Cancellation));
        Assert.Equal(new SmbCredit(4, 1), await TakeAsync(window, 1, Cancellation));
        Assert.Equal(new SmbCredit(5, 5), await TakeAsync(window, 16, Cancellation));
    }

    [Fact]
    public async Task A_cancelled_wait_leaves_no_gap()
    {
        var window = new SmbCreditWindow();
        await TakeAsync(window, 1, Cancellation);
        using var cancellation = new CancellationTokenSource();
        var cancelled = TakeAsync(window, 3, cancellation.Token);
        var next = TakeAsync(window, 1, Cancellation);

        await cancellation.CancelAsync();
        window.Grant(2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(new SmbCredit(1, 1), await next);
    }

    [Fact]
    public async Task Work_that_nobody_waits_for_takes_only_what_is_free()
    {
        var window = new SmbCreditWindow();
        window.Grant(4);

        Assert.True(window.TryTake(3, out var first));
        Assert.True(window.TryTake(3, out var second));
        Assert.False(window.TryTake(1, out _));
        Assert.Equal((new SmbCredit(0, 3), new SmbCredit(3, 2)), (first, second));

        var waiting = TakeAsync(window, 1, Cancellation);
        window.Grant(1);
        Assert.Equal(new SmbCredit(5, 1), await waiting);
    }

    [Fact]
    public async Task Closing_fails_everyone_who_waits()
    {
        var window = new SmbCreditWindow();
        await TakeAsync(window, 1, Cancellation);
        var waiting = TakeAsync(window, 1, Cancellation);

        window.Close(new IOException("gone"));

        Assert.Equal("gone", (await Assert.ThrowsAsync<IOException>(() => waiting)).Message);
        await Assert.ThrowsAsync<IOException>(() => TakeAsync(window, 1, Cancellation));
    }

    [Fact]
    public async Task Whoever_grants_credit_uses_it_for_those_who_wait()
    {
        // The callers may need a free thread to go on, and until then nobody else could use the credit.
        var window = new SmbCreditWindow();
        await TakeAsync(window, 1, Cancellation);
        var used = new List<(SmbCredit Credit, int Thread)>();
        var waiting = Enumerable.Range(0, 3).Select(_ => window.TakeAsync(2, credit =>
        {
            used.Add((credit, Environment.CurrentManagedThreadId));
            return credit;
        }, Cancellation).AsTask()).ToList();

        window.Grant(4);

        var thread = Environment.CurrentManagedThreadId;
        Assert.Equal([(new SmbCredit(1, 2), thread), (new SmbCredit(3, 2), thread)], used);
        window.Grant(1);
        Assert.Equal(new SmbCredit(5, 1), (await Task.WhenAll(waiting))[2]);
    }

    private static Task<SmbCredit> TakeAsync(SmbCreditWindow window, int wanted, CancellationToken cancellationToken) =>
        window.TakeAsync(wanted, static credit => credit, cancellationToken).AsTask();
}
