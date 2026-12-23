# Transfer window

How much a stream asks for or sends before it waits for an answer. Code: `Protocol/TransferWindow.cs`, `SmbReadAhead.cs` and `SmbWriteBehind.cs`. Built and measured on 2026-12-23. Before, this was fixed: 256 KiB for stream calls, 8 x 1 MiB inside a large call, 2 x 4 MiB for `CopyToAsync`.

## Rule

`window = 2 x measured rate x lowest recent answer time`, recalculated after each window of data. TCP receive buffers and .NET's HTTP/2 client (`Http2StreamWindowManager`) use the same idea, but .NET's never shrinks.

- Start at 512 KiB. Change by at most a factor of 2 at a time.
- Lower limit: 1 MiB. For reads, 256 KiB once the data was ready before the caller asked for 3 windows in a row, which means that the receiver is slow.
- Upper limit for each open file: a setting, 16 MiB by default.
- Limit for all files of one context together: a setting, by default 1/8 of the memory .NET may use. A transfer grows only while there is room. When the total is over the limit, those above an equal share halve. Each keeps its 256 KiB, so none can block.
- The lowest answer time belongs to the connection, separately for reads and writes, over the last 10 to 20 seconds. Only requests of 64 KiB or more count.
- Request size follows the window: between 1/8 and 1/4 of it, from 256 KiB to 1 MiB, minus 64 KiB so that it fits a pooled buffer with its header. It is not a setting.

## Behavior to keep

- Read ahead only when the share mode keeps other writers out, as `OpenRead` and `File.Copy` do. Otherwise the caller could get old data.
- Read ahead only for sequential reads. `FileOptions.RandomAccess` turns it off, and a seek drops what was fetched.
- A failed write appears at a later write, `Flush` or `Dispose`. This already happens with today's 256 KiB buffer; the window makes the amount larger. `Flush` waits for every answer.
- After a failed write the stream stays failed. Later blocks may already be in the file, so it can have a gap. `File.Copy` deletes the file.
- Keep written data until it is answered: an expired session needs it again.
- A cancelled read stays on its way for the next call, and a call that has some data returns it. Otherwise a caller with short timeouts never finishes on a slow network. In a file that others may write to, the read is asked for again.
- Read responses go to the caller without a second buffer.

## Request size against requests in flight

Signed, MB/s, one stream. The product decides; above 256 KiB the request size hardly matters.

| Reads | 1 in flight | 2 | 4 | 8 | 16 | 32 |
| --- | --- | --- | --- | --- | --- | --- |
| 256 KiB, no delay | 410 | 660 | 708 | 715 | 715 | 712 |
| 1 MiB, no delay | 433 | 686 | 719 | 733 | 729 | 729 |
| 256 KiB, 10 ms round trip | 24 | 46 | 94 | 187 | 351 | 565 |
| 1 MiB, 10 ms | 79 | 158 | 301 | 510 | 615 | 607 |
| 8 MiB, 10 ms | 247 | 424 | 455 | | | |

## Results

Old (commit bc01418) against new, signed unless noted. Median of 3 runs in MB/s, old and new alternating. The files were 512 MiB, or 1 GiB when encrypted.

| Work | No delay, old | New | 1 ms, old | New | 10 ms, old | New | Encrypted, old | New |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `File.Copy` to the share | 347 | 738 | 146 | 701 | 24 | 631 | 706 | 1963 |
| `File.Copy` from the share | 653 | 716 | 515 | 653 | 244 | 583 | 1619 | 1658 |
| 80 KB writes | 380 | 765 | 143 | 706 | 23 | 698 | 778 | 1801 |
| 80 KB reads | 408 | 726 | 152 | 653 | 24 | 597 | 1028 | 1781 |
| 16 MiB writes | 745 | 756 | 663 | 681 | 449 | 650 | 1884 | 1988 |
| 16 MiB reads | 763 | 752 | 708 | 691 | 425 | 655 | 1989 | 1646 |

| Many at once, no delay | Speed, old | New | MiB added, old | New |
| --- | --- | --- | --- | --- |
| 64 receivers of 10 MB/s, `CopyToAsync` | 467 | 627 | 574 | 87 |
| 128 receivers of 10 MB/s, `CopyToAsync` | 276 | 737 | 1115 | 53 |
| 64 receivers of 10 MB/s, 64 KiB reads | 516 | 639 | 45 | 87 |
| 256 downloads of 1 MiB | 8 | 624 | 292 | 79 |
| 64, 128, 256 uploads with `File.Copy` | 760, 774, 694 | 773, 744, 709 | 51, 93, 175 | 96, 179, 345 |
| 32 uploads with 4 MiB writes | 780 | 750 | 412 | 177 |
| 32 downloads with 4 MiB reads | 741 | 710 | 161 | 141 |
| 1500 synchronous writers and readers | 284 | 292 | 65 | 84 |

- The gain for 128 receivers and 256 downloads is mostly from commit 2ee1bb1, which removed a stall between synchronous and asynchronous callers. See the decision `sync-calls`.
- Large transfers use more processor time, up to 1.7 times as much for the same speed.
- Encrypted reads into 16 MiB buffers are 17 % slower than before.
- In a container with 128 MB, 128 slow downloads at once worked (old: out of memory at 16). For uploads the limit stayed the same: 64 at once worked, 128 did not.

## Memory

- Data to write goes straight into the request that carries it (`SmbWriteBlock`), which is signed in place. Before that, a signed copy waited beside the data, and 64 and 256 uploads added 156 and 593 MiB instead of 96 and 345.
- Encrypting goes into a second pooled buffer only while the sending thread works on it. The plain request must stay, because an expired session needs it again.
- Every upload keeps 1 MiB on its way, even when many share the connection. A smaller share by the number of open files was left out: it would slow the one busy stream of a program that keeps many files open. `MaxTotalFileBufferSize` lowers it.
- Small objects are left to .NET: a 4 KiB read makes about 2.7 KB of them, all short-lived. Pooled async state (`PoolingAsyncValueTaskMethodBuilder`) was not tried, because it cannot lower the memory in use.

Upper limit against speed at 10 ms, upload and download, measured with a prototype: 1 MiB 88 and 90, 2 MiB 149 and 156, 4 MiB 267 and 292, 8 MiB 479 and 500, 16 MiB 628 and 561, 32 MiB 636 and 569.

Tried and rejected:
- The rule with a lower limit of 256 KiB for everyone: with no delay it fell to 1 request in flight, and encrypted copies from the share to 758 MB/s.
- Shrinking as soon as the caller was slower: the window jumped between two sizes.
