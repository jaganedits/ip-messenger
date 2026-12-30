using System.Text;

namespace IPMessenger;

/// <summary>Command numbers (low 8 bits) and option flags (high 24 bits) of the IPMsg protocol.</summary>
public static class Cmd
{
    public const uint BrEntry = 0x01, BrExit = 0x02, AnsEntry = 0x03, BrAbsence = 0x04;
    public const uint SendMsg = 0x20, RecvMsg = 0x21;
    public const uint ReadMsg = 0x30, AnsReadMsg = 0x32;
    public const uint GetInfo = 0x40, SendInfo = 0x41;
    public const uint GetAwayText = 0x50, SendAwayText = 0x51;
    public const uint GetFile = 0x60, ReleaseFiles = 0x61, GetFolder = 0x62;
    public const uint GetPubKey = 0x72, AnsPubKey = 0x73;

    // Our own, for profile pictures. Only sent to people whose SendInfo says they have one, so other apps never see them.
    public const uint GetPicture = 0xF0, SendPicture = 0xF1;

    // Flags for SendMsg
    public const uint SendCheck = 0x100, Sealed = 0x200, Broadcast = 0x400, Several = 0x800, AutoRet = 0x2000, NoAddList = 0x80000;
    // Flag for SendMsg (tell me when it is opened) and ReadMsg (confirm this notice)
    public const uint ReadCheck = 0x100000;
    // Flag for GetFile and GetFolder
    public const uint EncryptContent = 0x800;
    // Status in entry packets
    public const uint Away = 0x100;
    // Abilities announced in entry packets
    public const uint CapEncryptedFiles = 0x40000, CapEncryptedFileList = 0x4000000, CapPictures = 0x8000000;
    // Flags for any command
    public const uint FileAttach = 0x200000, Encrypt = 0x400000, Utf8 = 0x800000, CapUtf8 = 0x1000000;
}

/// <summary>One packet on the wire: "1:packetNo:user:host:command:body\0ext\0\nUN:..\nHN:..".</summary>
public record Packet(uint No, string User, string Host, uint Command, string Body = "", string Ext = "")
{
    static readonly Encoding Cp932 = CodePagesEncodingProvider.Instance.GetEncoding(932)!;

    public uint Mode => Command & 0xff;
    public Encoding Encoding => Has(Cmd.Utf8) ? Encoding.UTF8 : Cp932;
    public bool Has(uint flag) => (Command & flag) != 0;

    public byte[] ToBytes()
    {
        var main = $"1:{No}:{Clean(User)}:{Clean(Host)}:{Command}:{Body.ReplaceLineEndings("\n")}\0{Ext}";
        var bytes = Encoding.GetBytes(main);
        if (Mode is not (Cmd.BrEntry or Cmd.BrExit or Cmd.BrAbsence)) return bytes;

        // Entry packets must stay CP932 for old clients, so the UTF-8 names go in a trailing list.
        var names = $"\0\nUN:{Clean(User)}\nHN:{Clean(Host)}\nNN:{Body}\nGN:{Ext}";
        return [.. bytes, .. Encoding.UTF8.GetBytes(names)];
    }

    /// <summary>Returns null for anything that is not a valid version-1 packet; input is untrusted.</summary>
    public static Packet? Parse(ReadOnlySpan<byte> data)
    {
        // Header fields are found on raw bytes: ':' (0x3A) never occurs inside a CP932 or UTF-8 character.
        Span<int> sep = stackalloc int[5];
        for (int i = 0, from = 0; i < 5; i++)
        {
            var at = data[from..].IndexOf((byte)':');
            if (at < 0) return null;
            sep[i] = from + at;
            from = sep[i] + 1;
        }
        if (!data[..sep[0]].SequenceEqual("1"u8)) return null;
        if (!uint.TryParse(Encoding.ASCII.GetString(data[(sep[0] + 1)..sep[1]]), out var no)) return null;
        if (!uint.TryParse(Encoding.ASCII.GetString(data[(sep[3] + 1)..sep[4]]), out var command)) return null;

        var enc = (command & Cmd.Utf8) != 0 ? Encoding.UTF8 : Cp932;
        var user = enc.GetString(data[(sep[1] + 1)..sep[2]]);
        var host = enc.GetString(data[(sep[2] + 1)..sep[3]]);

        var rest = data[(sep[4] + 1)..];
        var body = enc.GetString(TakeZ(ref rest));
        var ext = "";
        if (rest.Length > 0 && rest[0] != '\n') ext = enc.GetString(TakeZ(ref rest));
        else if (rest.Length > 1 && rest[0] == 0) rest = rest[1..];

        if ((command & Cmd.CapUtf8) != 0 && rest.Length > 0 && rest[0] == '\n')
        {
            var entry = (command & 0xff) is Cmd.BrEntry or Cmd.BrAbsence;
            foreach (var line in Encoding.UTF8.GetString(TakeZ(ref rest)).Split('\n'))
            {
                if (line.StartsWith("UN:")) user = line[3..];
                else if (line.StartsWith("HN:")) host = line[3..];
                else if (entry && line.StartsWith("NN:")) body = line[3..];
                else if (entry && line.StartsWith("GN:")) ext = line[3..];
            }
        }
        return new Packet(no, user, host, command, body, ext);
    }

    static ReadOnlySpan<byte> TakeZ(ref ReadOnlySpan<byte> data)
    {
        var end = data.IndexOf((byte)0);
        var part = end < 0 ? data : data[..end];
        data = end < 0 ? default : data[(end + 1)..];
        return part;
    }

    static string Clean(string name) => name.Replace(':', ';');
}
