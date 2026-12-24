using System.Text;

namespace Fleet;

public enum Phase { Ready, Running, Paused, Ended }
public record Row(string Name, long Total, long Recent, bool Online)
{
    public double Live => Recent / 30d;
    public double Average(long seconds) => Total / (double)Math.Max(seconds, 1);
}
public record Board(int Round, Phase State, long Seconds, Row[] Rows, long Version = 0);
public record Batch(int Round, long Seq, Hit[] Hits);

// Binary deltas refer to exactly one earlier frame. A missing base requires a fresh snapshot.
public static class Frames
{
    public static byte[] Pack(Board b, Board? prev)
    {
        if (prev?.Round != b.Round || prev.Rows.Length != b.Rows.Length) prev = null;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8);
        w.Write(b.Version); w.Write(prev?.Version ?? 0); w.Write(b.Round); w.Write((byte)b.State); w.Write(b.Seconds); w.Write(b.Rows.Length);
        for (int i = 0; i < b.Rows.Length; i++)
        {
            var x = b.Rows[i]; var old = prev?.Rows[i];
            if (old == x) continue;
            w.Write((byte)i);
            if (old == null) w.Write(x.Name);
            w.Write(x.Online); w.Write7BitEncodedInt64(x.Total - (old?.Total ?? 0)); w.Write7BitEncodedInt64(x.Recent);
        }
        return ms.ToArray();
    }
    public static Board Unpack(byte[] data, Board? prev)
    {
        using var r = new BinaryReader(new MemoryStream(data));
        long v = r.ReadInt64(), basis = r.ReadInt64();
        if (basis == 0) prev = null;
        else if (prev?.Version != basis) throw new InvalidDataException();
        int round = r.ReadInt32(); var state = (Phase)r.ReadByte(); long time = r.ReadInt64(); int n = r.ReadInt32();
        if (n < 0 || n > 256 || prev != null && prev.Rows.Length != n) throw new InvalidDataException();
        var rows = prev?.Rows.ToArray() ?? new Row[n];
        while (r.BaseStream.Position < data.Length)
        {
            int i = r.ReadByte(); var name = prev?.Rows[i].Name ?? r.ReadString();
            bool online = r.ReadBoolean(); long total = (prev?.Rows[i].Total ?? 0) + r.Read7BitEncodedInt64();
            rows[i] = new(name, total, r.Read7BitEncodedInt64(), online);
        }
        if (rows.Any(x => x == null)) throw new InvalidDataException();
        return new(round, state, time, rows, v);
    }
}
