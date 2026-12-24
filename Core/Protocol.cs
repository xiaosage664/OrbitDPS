using System.Text;

namespace Fleet;

public enum Phase { Ready, Running, Paused, Ended }
public record Row(string Name, long Total, long Recent, bool Online, long Repairs = 0, long RecentRepairs = 0)
{
    public double Live => Recent / 30d;
    public double Average(long seconds) => Total / (double)Math.Max(seconds, 1);
}
public record Board(int Round, Phase State, long Seconds, Row[] Rows, long Version = 0, long RetiredDamage = 0, long RetiredRepairs = 0);
public record Batch(int Round, long Seq, Hit[] Hits, long Stamp = 0);

// Binary deltas refer to exactly one earlier frame. A missing base requires a fresh snapshot.
public static class Frames
{
    public static byte[] Pack(Board b, Board? prev)
    {
        if (prev?.Round != b.Round || prev.Rows.Length > b.Rows.Length) prev = null;
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms, Encoding.UTF8);
        w.Write(b.Version); w.Write(prev?.Version ?? 0); w.Write(b.Round); w.Write((byte)b.State); w.Write(b.Seconds); bool retired = b.RetiredDamage != 0 || b.RetiredRepairs != 0;
        w.Write(retired ? ~b.Rows.Length : b.Rows.Length);
        if (retired) { w.Write(b.RetiredDamage); w.Write(b.RetiredRepairs); }
        for (int i = 0; i < b.Rows.Length; i++)
        {
            var x = b.Rows[i]; var old = i < (prev?.Rows.Length ?? 0) ? prev!.Rows[i] : null;
            if (old != null && old.Name != x.Name) return Pack(b, null);
            if (old == x) continue;
            w.Write((byte)i);
            if (old == null) w.Write(x.Name);
            // Most new points advance both the total and the window equally.
            // Only encode an absolute window when older points have expired or scoring paused.
            long d = x.Total - (old?.Total ?? 0), h = x.Repairs - (old?.Repairs ?? 0);
            bool writeD = x.Recent != (old?.Recent ?? 0) + d;
            bool writeH = x.RecentRepairs != (old?.RecentRepairs ?? 0) + h;
            w.Write((byte)((x.Online ? 1 : 0) | (d != 0 ? 2 : 0) | (h != 0 ? 4 : 0)
                | (writeD ? 8 : 0) | (writeH ? 16 : 0)));
            if (d != 0) w.Write7BitEncodedInt64(d);
            if (h != 0) w.Write7BitEncodedInt64(h);
            if (writeD) w.Write7BitEncodedInt64(x.Recent);
            if (writeH) w.Write7BitEncodedInt64(x.RecentRepairs);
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
        long damage = 0, repairs = 0;
        if (n < 0) { n = ~n; damage = r.ReadInt64(); repairs = r.ReadInt64(); }
        if (damage is < 0 or > long.MaxValue / 2 || repairs is < 0 or > long.MaxValue / 2 ||
            !Enum.IsDefined(state) || time is < 0 or > 31536000) throw new InvalidDataException();
        if (n < 0 || n > 256 || prev != null && prev.Rows.Length > n) throw new InvalidDataException();
        var rows = new Row[n];
        prev?.Rows.CopyTo(rows, 0);
        while (r.BaseStream.Position < data.Length)
        {
            int i = r.ReadByte();
            if (i >= n) throw new InvalidDataException();
            var old = rows[i];
            var name = old?.Name ?? r.ReadString();
            byte flags = r.ReadByte();
            if (flags > 31) throw new InvalidDataException();
            long d = (flags & 2) != 0 ? r.Read7BitEncodedInt64() : 0;
            long h = (flags & 4) != 0 ? r.Read7BitEncodedInt64() : 0;
            long recent = (flags & 8) != 0 ? r.Read7BitEncodedInt64() : (old?.Recent ?? 0) + d;
            long latest = (flags & 16) != 0 ? r.Read7BitEncodedInt64() : (old?.RecentRepairs ?? 0) + h;
            rows[i] = new(name, (old?.Total ?? 0) + d, recent, (flags & 1) != 0, (old?.Repairs ?? 0) + h, latest);
        }
        const long max = long.MaxValue / 512;
        if (rows.Any(x => x == null || x.Name.Length is 0 or > 48 ||
            x.Total is < 0 or > max || x.Recent < 0 || x.Recent > x.Total ||
            x.Repairs is < 0 or > max || x.RecentRepairs < 0 || x.RecentRepairs > x.Repairs))
            throw new InvalidDataException();
        return new(round, state, time, rows, v, damage, repairs);
    }
}
