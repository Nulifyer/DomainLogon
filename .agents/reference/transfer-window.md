# Transfer window (proposed, not built)

How much a stream asks for or sends before it waits for an answer. Today this is fixed: 256 KiB for stream calls, 8 x 1 MiB inside a large call, 2 x 4 MiB for `CopyToAsync`. The proposal replaces all three with one rule. A prototype was measured on 2026-12-22 on top of commit bc01418; it has no tests.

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

## Prototype

Median of 3 in MB/s. "Now" is from findings.md, with 1 GB files; the prototype used 512 MiB files, or 1 GiB when encrypted.

| Work | No delay, now | Prototype | 1 ms, now | Prototype | 10 ms, now | Prototype | Encrypted, now | Prototype |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| `File.Copy` to the share | 373 | 635 | 145 | 586 | 24 | 576 | 768 | 1140 |
| `File.Copy` from the share | 675 | 653 | 553 | 605 | 228 | 584 | 1737 | 1498 |
| 80 KB writes | 368 | 670 | 145 | 602 | 23 | 621 | 857 | 1462 |
| 80 KB reads | 423 | 666 | 155 | 615 | 24 | 592 | 1014 | 1730 |
| 16 MiB writes | 776 | 687 | 714 | 587 | 412 | 617 | 1870 | |
| 16 MiB reads | 764 | 680 | 707 | 607 | 394 | 610 | 2046 | |

Memory added by slow receivers (10 MB/s each) with `CopyToAsync`: 64 at once 574 MiB now, 79 with the prototype; 128 at once 1095 now, 63 with the prototype. In a 128 MB container, 16 at once ends with "Out of memory" now; the prototype did 128. One upload at 10 ms added up to 34 MiB.

Upper limit against speed at 10 ms, upload and download: 1 MiB 88 and 90, 2 MiB 149 and 156, 4 MiB 267 and 292, 8 MiB 479 and 500, 16 MiB 628 and 561, 32 MiB 636 and 569.

Tried and rejected:
- The rule with a lower limit of 256 KiB for everyone: with no delay it fell to 1 request in flight, and encrypted copies from the share to 758 MB/s.
- Shrinking as soon as the caller was slower: the window jumped between two sizes.
