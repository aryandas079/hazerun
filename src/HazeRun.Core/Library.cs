using System.Runtime.InteropServices;
using System.Text.Json;

namespace HazeRun.Core;

// Use Windows' system SQLite (libsqlite3 on CI). No extension loading or SQL from providers.
public sealed class Library : IDisposable
{
    const string Native = "hazerun_sqlite";
    static Library() => NativeLibrary.SetDllImportResolver(typeof(Library).Assembly,
        (name, _, _) => name == Native ? NativeLibrary.Load(OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "winsqlite3.dll")
            : OperatingSystem.IsMacOS() ? "libsqlite3.dylib" : "libsqlite3.so.0") : IntPtr.Zero);

    [DllImport(Native)] static extern int sqlite3_open16([MarshalAs(UnmanagedType.LPWStr)] string path, out IntPtr db);
    [DllImport(Native)] static extern int sqlite3_close(IntPtr db);
    [DllImport(Native)] static extern IntPtr sqlite3_errmsg16(IntPtr db);
    [DllImport(Native)] static extern int sqlite3_prepare16_v2(IntPtr db, [MarshalAs(UnmanagedType.LPWStr)] string sql, int n, out IntPtr stmt, IntPtr tail);
    [DllImport(Native)] static extern int sqlite3_bind_text16(IntPtr stmt, int index, [MarshalAs(UnmanagedType.LPWStr)] string s, int n, IntPtr destroy);
    [DllImport(Native)] static extern int sqlite3_step(IntPtr stmt);
    [DllImport(Native)] static extern IntPtr sqlite3_column_text16(IntPtr stmt, int col);
    [DllImport(Native)] static extern int sqlite3_finalize(IntPtr stmt);

    [DllImport(Native)] static extern IntPtr sqlite3_backup_init(IntPtr target, string destination, IntPtr source, string database);
    [DllImport(Native)] static extern int sqlite3_backup_step(IntPtr handle, int pages);
    [DllImport(Native)] static extern int sqlite3_backup_finish(IntPtr handle);
    public bool HasInvalidRows { get; private set; }
    IntPtr db;
    readonly object gate = new();
    public string Root { get; }
    public Library(string root)
    {
        Root = Directory.CreateDirectory(root).FullName;
        try
        {
            Check(sqlite3_open16(Path.Combine(Root, "library.db"), out db));
            Run("PRAGMA busy_timeout=1500");
            int Version() => int.Parse(Run("PRAGMA user_version").Single());
            if (Version() is > 2 or < 0) throw new InvalidDataException("This library requires a newer HazeRun.");
            if (Version() == 1) Backup();
            Run("PRAGMA journal_mode=WAL");
            Transaction(() =>
            {
                switch (Version())
                {
                    case 0:
                        Run("CREATE TABLE items(kind TEXT, id TEXT, data TEXT NOT NULL, payload INTEGER DEFAULT 1, PRIMARY KEY(kind,id))");
                        break;
                    case 1:
                        Run("ALTER TABLE items ADD COLUMN payload INTEGER DEFAULT 1");
                        break;
                    case 2: return;
                    default: throw new InvalidDataException("Unsupported library version.");
                }
                if (OperatingSystem.IsWindows())
                    foreach (var id in Run("SELECT id FROM items WHERE kind='pair'"))
                        if (Get<Pairing>("pair", id) is { Key.Length: 64 } pair && pair.Key.All(Uri.IsHexDigit))
                            Save("pair", id, pair.Seal());
                Run("PRAGMA user_version=2");
            });
        }
        catch { Dispose(); throw; }
    }

    public string Backup()
    {
        lock (gate)
        {
            var folder = Directory.CreateDirectory(Path.Combine(Root, "Backups", Guid.NewGuid().ToString("N"))).FullName;
            var file = Path.Combine(folder, "library.db");
            Run("BEGIN");
            try
            {
                var disks = All<Machine>("vm").Select(m => new { m.Id, m.Folder, m.Iso }).ToArray();
                var hyper = All<HyperMachine>("hyper");
                var rc = sqlite3_open16(file, out var target);
                try
                {
                    Check(rc);
                    var handle = sqlite3_backup_init(target, "main", db, "main");
                    if (handle == IntPtr.Zero) throw new IOException("Cannot initialize backup.");
                    try { if (sqlite3_backup_step(handle, -1) != 101) throw new IOException("Library backup incomplete."); }
                    finally { Check(sqlite3_backup_finish(handle)); }
                }
                finally { sqlite3_close(target); }
                File.WriteAllText(Path.Combine(folder, "disks.json"), JsonSerializer.Serialize(new { disks, hyper }));
                return folder;
            }
            finally { Run("ROLLBACK"); }
        }
    }

    void Check(int code)
    {
        if (code != 0) throw new IOException(Marshal.PtrToStringUni(sqlite3_errmsg16(db)));
    }

    List<string> Run(string sql, params string[] args)
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(db == IntPtr.Zero, this);
            Check(sqlite3_prepare16_v2(db, sql, -1, out var stmt, IntPtr.Zero));
            try
            {
                for (int i = 0; i < args.Length; i++)
                    Check(sqlite3_bind_text16(stmt, i + 1, args[i], checked(args[i].Length * 2), new IntPtr(-1)));
                List<string> rows = [];
                int rc;
                while ((rc = sqlite3_step(stmt)) == 100)
                    rows.Add(Marshal.PtrToStringUni(sqlite3_column_text16(stmt, 0))!);
                if (rc != 101) Check(rc);
                return rows;
            }
            finally { sqlite3_finalize(stmt); }
        }
    }

    public void Transaction(Action action)
    {
        lock (gate)
        {
            Run("BEGIN IMMEDIATE");
            try { action(); Run("COMMIT"); }
            catch { Run("ROLLBACK"); throw; }
        }
    }
    IEnumerable<T> Decode<T>(List<string> rows)
    {
        foreach (var row in rows)
        {
            T? value;
            try
            {
                value = JsonSerializer.Deserialize<T>(row);
                if (value is null || !Valid(value)) throw new JsonException();
            }
            catch (Exception e) when (e is JsonException or ArgumentException or InvalidDataException or IOException or NotSupportedException)
            {
                HasInvalidRows = true;
                continue;
            }
            yield return value;
        }
    }
    static bool Valid(object value) => value switch
    {
        Preferences p => p.Cap is { Ram: >= 256, Cores: > 0, Disk: > 0 } && p.Runtime != null && p.Sdk != null && p.Viewer != null && Absolute(p.Storage),
        Machine m => m.Id is { Length: > 0 } && m.Name != null && Absolute(m.Folder) && m.Resources is { Ram: >= 256, Cores: > 0, Disk: > 0 },
        HyperMachine h => h.Id != null && h.Name != null && Absolute(h.Folder),
        AppEntry a => a.Name != null && a.Source != null && !string.IsNullOrEmpty(a.Id) && !string.IsNullOrEmpty(a.Target),
        Pairing p => p.Key != null && p.Port is >= 1024 and <= 65535,
        Transfer t => t.Image != null && Absolute(t.Path) && Transfers.Destination(t.Image, Path.GetDirectoryName(t.Path)!) == t.Path,
        string[] a => a.All(s => s != null),
        _ => true
    };
    static bool Absolute(string? path) => !string.IsNullOrEmpty(path) && Path.IsPathFullyQualified(path) && Path.GetFullPath(path) == path;
    public T? Get<T>(string kind, string id) => Decode<T>(Run("SELECT data FROM items WHERE kind=? AND id=?", kind, id)).FirstOrDefault();
    public List<string> Ids(string kind) => Run("SELECT id FROM items WHERE kind=? ORDER BY rowid DESC", kind).ToList();
    public List<T> All<T>(string kind) => Decode<T>(Run("SELECT data FROM items WHERE kind=? ORDER BY rowid DESC", kind)).ToList();
    public void Save<T>(string kind, string id, T item) =>
        Run("INSERT OR REPLACE INTO items(kind,id,data,payload) VALUES(?,?,?,2)", kind, id, JsonSerializer.Serialize(item));
    public void Remove(string kind, string id) => Run("DELETE FROM items WHERE kind=? AND id=?", kind, id);
    public void Dispose() { lock (gate) { if (db != IntPtr.Zero) sqlite3_close(db); db = IntPtr.Zero; } }
}
