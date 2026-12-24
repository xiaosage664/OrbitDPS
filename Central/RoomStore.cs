using System.Text.Json;
using Fleet;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;

sealed record StoredRoom(string Id, long Created, long Seen, string Owner, string? Agent,
    bool PendingTransfer, long Saved, Room.Frame Data);

sealed class RoomStore : IDisposable
{
    readonly FileStream lease;
    readonly SqliteConnection db;
    readonly IDataProtector protector;
    public RoomStore(string path)
    {
        var dir = Directory.CreateDirectory(Path.GetFullPath(path));
        lease = new FileStream(Path.Combine(dir.FullName, "instance.lock"), FileMode.OpenOrCreate,
            FileAccess.ReadWrite, FileShare.None);
        var keys = dir.CreateSubdirectory("keys");
        protector = DataProtectionProvider.Create(keys, b =>
        {
            b.SetApplicationName("OrbitServer");
            if (OperatingSystem.IsWindows()) b.ProtectKeysWithDpapi();
        }).CreateProtector("Orbit.Rooms.v1");
        string file = Path.Combine(dir.FullName, "rooms.sqlite3");
        bool existing = File.Exists(file);
        if (existing && new FileInfo(file).Length == 0) throw new InvalidDataException("Empty room database");
        db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Pooling = false
        }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        if (existing)
        {
            cmd.CommandText = "PRAGMA user_version";
            if (Convert.ToInt32(cmd.ExecuteScalar()) != 1) throw new InvalidDataException("Unknown database version");
            cmd.CommandText = "SELECT room,seq,payload FROM frames LIMIT 0";
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = """
            PRAGMA journal_mode=WAL;
            PRAGMA synchronous=FULL;
            """;
        cmd.ExecuteNonQuery();
        if (!existing)
        {
            cmd.CommandText = """
            BEGIN IMMEDIATE;
            CREATE TABLE frames(
                room TEXT NOT NULL, seq INTEGER PRIMARY KEY, payload BLOB NOT NULL);
            CREATE INDEX by_room ON frames(room,seq);
            PRAGMA user_version=1;
            COMMIT;
            """;
            cmd.ExecuteNonQuery();
        }
        cmd.CommandText = "PRAGMA quick_check";
        if ((string?)cmd.ExecuteScalar() != "ok") throw new InvalidDataException("SQLite check failed");
    }

    public IEnumerable<StoredRoom> Load()
    {
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT room,payload FROM frames ORDER BY room,seq";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var data = protector.Unprotect((byte[])reader[1]);
            var item = JsonSerializer.Deserialize<StoredRoom>(data);
            if (item == null || item.Id != reader.GetString(0)) throw new InvalidDataException("Invalid room");
            yield return item;
        }
    }

    public readonly WriteMetrics Metrics = new();
    public void Commit(IEnumerable<StoredRoom> updates, string? remove = null)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        List<int>? sizes = null;
        using var tx = db.BeginTransaction();
        using var cmd = db.CreateCommand();
        cmd.Transaction = tx;
        var id = cmd.Parameters.Add("$id", SqliteType.Text);
        void Delete(string key)
        {
            id.Value = key;
            cmd.CommandText = "DELETE FROM frames WHERE room=$id";
            cmd.ExecuteNonQuery();
        }
        if (remove != null) Delete(remove);
        var payload = cmd.Parameters.Add("$data", SqliteType.Blob);
        foreach (var item in updates)
        {
            if (item.Data.Base != null) Delete(item.Id);
            id.Value = item.Id;
            var bytes = protector.Protect(JsonSerializer.SerializeToUtf8Bytes(item));
            if (item.Data.Base != null) (sizes ??= []).Add(bytes.Length);
            payload.Value = bytes;
            cmd.CommandText = "INSERT INTO frames(room,payload) VALUES ($id,$data)";
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
        Metrics.Record(System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds, sizes);
    }

    public void Dispose()
    {
        db.Dispose();
        lease.Dispose();
    }
}
