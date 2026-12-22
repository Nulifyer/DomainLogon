using System.Collections;

namespace Nulifyer.Kerberos.Smb.Files;

/// <summary>
/// A synchronous view of an asynchronous listing. The caller already started it, to report errors at once.
/// The first loop continues from there, and any later loop starts over.
/// </summary>
internal sealed class OneTimeListing<T>(IAsyncEnumerator<T> started, bool hasFirst, IAsyncEnumerable<T> source) : IEnumerable<T>
{
    private IAsyncEnumerator<T>? started = started;

    public IEnumerator<T> GetEnumerator() =>
        Interlocked.Exchange(ref started, null) is { } first ? Walk(first, hasFirst) : Walk(source.GetAsyncEnumerator(), null);

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private static IEnumerator<T> Walk(IAsyncEnumerator<T> items, bool? hasCurrent)
    {
        try
        {
            while (hasCurrent ?? Blocking.Run(() => items.MoveNextAsync().AsTask()))
            {
                yield return items.Current;
                hasCurrent = null;
            }
        }
        finally
        {
            Blocking.Run(() => items.DisposeAsync().AsTask());
        }
    }
}
