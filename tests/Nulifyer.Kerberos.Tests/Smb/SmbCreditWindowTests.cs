using Nulifyer.Kerberos.Smb.Protocol;

namespace Nulifyer.Kerberos.Tests.Smb;

public sealed class SmbCreditWindowTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Numbers_have_no_gap_when_charges_differ()
    {
        var window = new SmbCreditWindow();
        window.Grant(9);

        Assert.Equal(new SmbCredit(0, 4), await window.TakeAsync(4, Cancellation));
        Assert.Equal(new SmbCredit(4, 1), await window.TakeAsync(1, Cancellation));
        Assert.Equal(new SmbCredit(5, 5), await window.TakeAsync(16, Cancellation));
    }

    [Fact]
    public async Task A_cancelled_wait_leaves_no_gap()
    {
        var window = new SmbCreditWindow();
        await window.TakeAsync(1, Cancellation);
        using var cancellation = new CancellationTokenSource();
        var cancelled = window.TakeAsync(3, cancellation.Token).AsTask();
        var next = window.TakeAsync(1, Cancellation).AsTask();

        await cancellation.CancelAsync();
        window.Grant(2);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(new SmbCredit(1, 1), await next);
    }

    [Fact]
    public async Task Closing_fails_everyone_who_waits()
    {
        var window = new SmbCreditWindow();
        await window.TakeAsync(1, Cancellation);
        var waiting = window.TakeAsync(1, Cancellation).AsTask();

        window.Close(new IOException("gone"));

        Assert.Equal("gone", (await Assert.ThrowsAsync<IOException>(() => waiting)).Message);
        await Assert.ThrowsAsync<IOException>(() => window.TakeAsync(1, Cancellation).AsTask());
    }
}
