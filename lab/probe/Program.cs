using Kerberos.NET; using System.Buffers; using System.Buffers.Binary; using System.Diagnostics; using System.Net; using System.Net.Sockets; using System.Text;
using Kerberos.NET.Client; using Kerberos.NET.Configuration; using Kerberos.NET.Credentials; using Kerberos.NET.Crypto; using Kerberos.NET.Dns; using Kerberos.NET.Entities;
using Microsoft.Data.SqlClient; using SMBLibrary; using SMBLibrary.Client; using SMBLibrary.Client.Authentication;

DnsQuery.RegisterImplementation(new TinyDns());
if (args.Contains("clearenv")) Environment.SetEnvironmentVariable("DOTNET_SYSTEM_GLOBALIZATION_INVARIANT", null);
const string Sql = "Server=sql1.corp.test;Database=master;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=15";
KerberosCredential Pw() => new KerberosPasswordCredential("appuser", "App!Passw0rd", "CORP.TEST");
KerberosCredential Kt() => new KeytabCredential("appuser", new KeyTable(File.ReadAllBytes("/keytabs/appuser.keytab")), "CORP.TEST");
KerberosClient Client(TimeSpan? life = null) { var c = Krb5Config.Default(); c.Defaults.DefaultRealm = "CORP.TEST"; c.Defaults.DnsCanonicalizeHostname = DnsCanonicalization.False; if (life is { } l) c.Defaults.TicketLifetime = l; return new KerberosClient(c); }

async Task Step(string name, Func<Task<string>> f) { var sw = Stopwatch.StartNew(); try { Console.WriteLine($"PASS {name}: {await f()} ({sw.ElapsedMilliseconds} ms)"); } catch (Exception e) { var b = e.GetBaseException(); Console.WriteLine($"FAIL {name}: {b.GetType().Name}: {b.Message.Split('\n')[0]}"); } }
async Task<string> Scalar(SqlConnection c, string q) { using var cmd = new SqlCommand(q, c); return (await cmd.ExecuteScalarAsync())?.ToString() ?? "null"; }
const string Who = "SELECT SUSER_SNAME() + ' via ' + CAST(CONNECTIONPROPERTY('auth_scheme') AS nvarchar(20)) + ' ' + CAST('é' AS varchar(5))";

await Step("culture", () => Task.FromResult(System.Globalization.CultureInfo.GetCultureInfo("en-US").EnglishName));
await Step("sql baseline, no provider", async () => { using var c = new SqlConnection(Sql + ";Pooling=false"); await c.OpenAsync(); return await Scalar(c, Who); });
foreach (var (n, cred) in new (string, Func<KerberosCredential>)[] { ("password", Pw), ("keytab", Kt) })
{
    await Step($"tgt {n}", async () => { using var k = Client(); await k.Authenticate(cred()); return k.UserPrincipalName ?? "ok"; });
    await Step($"sql {n}", async () => { using var k = Client(); await k.Authenticate(cred()); using var c = new SqlConnection(Sql + ";Pooling=false") { SspiContextProvider = new Provider(k) }; await c.OpenAsync(); return await Scalar(c, Who); });
}
await Step("sql pooled 40 concurrent, one provider", async () => {
    using var k = Client(); await k.Authenticate(Kt()); var p = new Provider(k);
    var spids = await Task.WhenAll(Enumerable.Range(0, 40).Select(async _ => { using var c = new SqlConnection(Sql + ";Max Pool Size=10") { SspiContextProvider = p }; await c.OpenAsync(); await Scalar(c, "WAITFOR DELAY '00:00:00.050'; SELECT 1"); return await Scalar(c, "SELECT @@SPID"); }));
    return $"{spids.Distinct().Count()} physical connections, {p.Calls} token requests"; });

foreach (var (share, body) in new[] { ("data", "signed"), ("secure", "encrypted") })
    await Step($"smb {share} ({body})", async () => { using var k = Client(); await k.Authenticate(Kt()); var s = await SmbOpen(k); var fs = s.TreeConnect(share, out var st); Ok(st); WriteRead(fs, body); s.Logoff(); s.Disconnect(); return "3.1.1 write+read ok"; });

if (args.Contains("expiry"))
{
    var life = TimeSpan.FromSeconds(150);
    using var k = Client(life); await k.Authenticate(Kt()); 
    var c = new SqlConnection(Sql + ";Pooling=false") { SspiContextProvider = new Provider(k) }; await c.OpenAsync();
    var s = await SmbOpen(k); var fs = s.TreeConnect("data", out var st0); Ok(st0);
    await Step("t+0 sql", () => Scalar(c, "SELECT 'alive'")); await Step("t+0 smb", () => { WriteRead(fs, "x"); return Task.FromResult("ok"); });
    await Task.Delay(life + TimeSpan.FromSeconds(20));
    await Step("after ticket expiry: open sql session", () => Scalar(c, "SELECT 'alive'"));
    await Step("after ticket expiry: open smb session", () => { WriteRead(fs, "y"); return Task.FromResult("ok"); });
    await Step("after expiry: new sql connection, same client", async () => { using var c2 = new SqlConnection(Sql + ";Pooling=false") { SspiContextProvider = new Provider(k) }; await c2.OpenAsync(); return await Scalar(c2, Who); });
}

async Task<SMB2Client> SmbOpen(KerberosClient k) { var auth = new SmbAuth(await k.GetServiceTicket(new RequestServiceTicket { ServicePrincipalName = "cifs/files1.corp.test" })); var s = new SMB2Client(true); if (!s.Connect(Dns.GetHostAddresses("files1.corp.test")[0], SMBTransportType.DirectTCPTransport)) throw new Exception("connect failed"); Ok(s.Login(auth)); return s; }
void Ok(NTStatus s) { if (s != NTStatus.STATUS_SUCCESS) throw new Exception(s.ToString()); }
void WriteRead(ISMBFileStore fs, string text)
{
    Ok(fs.CreateFile(out var h, out _, $"p{Random.Shared.Next()}.txt", AccessMask.GENERIC_READ | AccessMask.GENERIC_WRITE | AccessMask.DELETE | AccessMask.SYNCHRONIZE, 0, ShareAccess.None, CreateDisposition.FILE_CREATE, CreateOptions.FILE_NON_DIRECTORY_FILE | CreateOptions.FILE_SYNCHRONOUS_IO_ALERT | CreateOptions.FILE_DELETE_ON_CLOSE, null));
    Ok(fs.WriteFile(out _, h, 0, Encoding.UTF8.GetBytes(text))); Ok(fs.ReadFile(out var d, h, 0, 1000)); if (Encoding.UTF8.GetString(d) != text) throw new Exception("mismatch"); Ok(fs.CloseFile(h));
}

sealed class Provider(KerberosClient k) : SspiContextProvider
{
    public int Calls;
    protected override bool GenerateContext(ReadOnlySpan<byte> incoming, IBufferWriter<byte> output, SspiAuthenticationParameters p)
    {
        Interlocked.Increment(ref Calls);
        if (!incoming.IsEmpty) return true;
        var t = k.GetServiceTicket(new RequestServiceTicket { ServicePrincipalName = p.Resource }).GetAwaiter().GetResult();
        output.Write(t.ApReq.EncodeGssApi().Span); return true;
    }
}
sealed class SmbAuth(ApplicationSessionContext t) : IAuthenticationClient
{
    public byte[]? InitializeSecurityContext(byte[] blob) => t.ApReq.EncodeGssApi().ToArray();
    public byte[] GetSessionKey() => t.SessionKey.KeyValue.ToArray()[..16];
    public void ResetSecurityContext(string spn) { }
}
sealed class TinyDns : IKerberosDnsQuery
{
   
    public async Task<IReadOnlyCollection<DnsRecord>> Query(string name, DnsRecordType type)
    {
        var ns = File.ReadLines("/etc/resolv.conf").First(l => l.StartsWith("nameserver")).Split(' ', StringSplitOptions.RemoveEmptyEntries)[1];
        var q = new List<byte> { 0x12, 0x34, 1, 0, 0, 1, 0, 0, 0, 0, 0, 0 };
        foreach (var l in name.TrimEnd('.').Split('.')) { q.Add((byte)l.Length); q.AddRange(Encoding.ASCII.GetBytes(l)); }
        q.AddRange([0, 0, 33, 0, 1]);
        using var u = new UdpClient(ns, 53); await u.SendAsync(q.ToArray()); var r = (await u.ReceiveAsync().WaitAsync(TimeSpan.FromSeconds(3))).Buffer;
        int n = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(6)), pos = q.Count; var list = new List<DnsRecord>();
        for (int i = 0; i < n; i++) { Name(r, ref pos); int ty = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(pos)); int len = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(pos + 8)); pos += 10; int d = pos; if (ty == 33) { int tp = d + 6; list.Add(new DnsRecord { Name = name, Type = type, TimeToLive = 60, Priority = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(d)), Weight = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(d + 2)), Port = BinaryPrimitives.ReadUInt16BigEndian(r.AsSpan(d + 4)), Target = Name(r, ref tp) }); } pos = d + len; }
        return list;
    }
    static string Name(byte[] r, ref int pos) { var s = new StringBuilder(); int p = pos; bool j = false; while (r[p] != 0) { if ((r[p] & 0xC0) == 0xC0) { if (!j) pos = p + 2; j = true; p = ((r[p] & 0x3F) << 8) | r[p + 1]; continue; } if (s.Length > 0) s.Append('.'); s.Append(Encoding.ASCII.GetString(r, p + 1, r[p])); p += r[p] + 1; } if (!j) pos = p + 1; return s.ToString(); }
}
