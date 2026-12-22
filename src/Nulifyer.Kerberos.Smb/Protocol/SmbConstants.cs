namespace Nulifyer.Kerberos.Smb.Protocol;

// Names and values come from MS-SMB2 and MS-FSCC.

internal enum SmbCommand : ushort
{
    Negotiate = 0,
    SessionSetup = 1,
    Logoff = 2,
    TreeConnect = 3,
    TreeDisconnect = 4,
    Create = 5,
    Close = 6,
    Flush = 7,
    Read = 8,
    Write = 9,
    IoControl = 11,
    Cancel = 12,
    QueryDirectory = 14,
    QueryInfo = 16,
    SetInfo = 17
}

[Flags]
internal enum SmbHeaderFlags : uint
{
    ServerToClient = 0x1,
    Async = 0x2,
    Signed = 0x8,
    Dfs = 0x10000000
}

internal enum SmbDialect : ushort
{
    Smb300 = 0x0300,
    Smb302 = 0x0302,
    Smb311 = 0x0311
}

internal enum SmbCipher : ushort
{
    None = 0,
    Aes128Ccm = 1,
    Aes128Gcm = 2,
    Aes256Ccm = 3,
    Aes256Gcm = 4
}

[Flags]
internal enum SmbCapabilities : uint
{
    Dfs = 0x1,
    LargeMtu = 0x4,
    Encryption = 0x40
}

[Flags]
internal enum SmbAccess : uint
{
    ReadData = 0x1,
    WriteData = 0x2,
    AppendData = 0x4,
    ReadAttributes = 0x80,
    WriteAttributes = 0x100,
    Delete = 0x10000,
    Synchronize = 0x100000,
    GenericWrite = 0x40000000,
    GenericRead = 0x80000000
}

internal enum SmbDisposition : uint
{
    Supersede = 0,
    Open = 1,
    Create = 2,
    OpenOrCreate = 3,
    Overwrite = 4,
    OverwriteOrCreate = 5
}

[Flags]
internal enum SmbCreateOptions : uint
{
    None = 0,
    Directory = 0x1,
    WriteThrough = 0x2,
    SequentialOnly = 0x4,
    NonDirectory = 0x40,
    RandomAccess = 0x800,
    DeleteOnClose = 0x1000,
    OpenReparsePoint = 0x200000
}

/// <summary>Kinds of file information, from MS-FSCC section 2.4.</summary>
internal enum SmbFileInformation : byte
{
    FullDirectory = 2,
    Basic = 4,
    Rename = 10,
    Disposition = 13,
    EndOfFile = 20
}
