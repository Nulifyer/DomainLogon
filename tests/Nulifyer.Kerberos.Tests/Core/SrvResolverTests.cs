using System.Net;

namespace Nulifyer.Kerberos.Tests.Core;

public sealed class SrvResolverTests
{
    private static readonly byte[] Query = SrvResolver.BuildQuery(0x1234, "_kerberos._tcp.corp.example");

    // A pointer to "corp.example" inside the question.
    private static readonly byte[] Domain = [0xC0, 12 + 15];

    [Fact]
    public void Parse_reads_compressed_names_and_orders_by_priority()
    {
        var answer = Answer(
            Record(priority: 10, weight: 100, port: 88, [3, .. "dc2"u8, .. Domain]),
            Record(priority: 0, weight: 100, port: 1088, [3, .. "dc1"u8, .. Domain]));

        var targets = SrvResolver.Parse(answer, Query.Length);

        Assert.Equal([("dc1.corp.example", 1088), ("dc2.corp.example", 88)], targets.Select(t => (t.Host, t.Port)));
    }

    [Fact]
    public void Parse_skips_other_record_types()
    {
        var alias = Record(0, 0, 88, [3, .. "dc1"u8, .. Domain]);
        alias[3] = 5;

        Assert.Empty(SrvResolver.Parse(Answer(alias), Query.Length));
    }

    [Fact]
    public void Parse_rejects_a_name_that_points_to_itself()
    {
        var self = (byte)(Query.Length + 12 + 6);

        Assert.Throws<InvalidDataException>(() => SrvResolver.Parse(Answer(Record(0, 0, 88, [0xC0, self])), Query.Length));
    }

    [Fact]
    public void Parse_rejects_every_truncated_answer()
    {
        var answer = Answer(Record(0, 0, 88, [3, .. "dc1"u8, .. Domain]));

        for (var length = Query.Length; length < answer.Length; length++)
        {
            Assert.Throws<InvalidDataException>(() => SrvResolver.Parse(answer.AsSpan(0, length), Query.Length));
        }
    }

    [Fact]
    public void ReadServers_reads_resolv_conf()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "# comment\nsearch corp.example\nnameserver 10.0.0.1\nnameserver\t2001:db8::1 \noptions ndots:0\n");

            Assert.Equal([IPAddress.Parse("10.0.0.1"), IPAddress.Parse("2001:db8::1")], SrvResolver.ReadServers(path).Select(s => s.Address));
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static byte[] Answer(params byte[][] records)
    {
        byte[] message = [.. Query, .. records.SelectMany(r => r)];
        message[2] |= 0x80;
        message[7] = (byte)records.Length;
        return message;
    }

    private static byte[] Record(byte priority, byte weight, ushort port, byte[] target) =>
    [
        0xC0, 12, // the name in the question
        0, 33, 0, 1, // SRV, internet
        0, 0, 1, 0, // time to live
        0, (byte)(6 + target.Length + (target[0] < 0xC0 && target[^2] < 0xC0 ? 1 : 0)),
        0, priority, 0, weight, (byte)(port >> 8), (byte)port,
        .. target
    ];
}
