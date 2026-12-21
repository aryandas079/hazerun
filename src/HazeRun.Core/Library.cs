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

    IntPtr db;
    readonly object gate = new();
    public string Root { get; }
    public Library(string root)
    {
        Root = Directory.CreateDirectory(root).FullName;
        Check(sqlite3_open16(Path.Combine(Root, "library.db"), out db));
        Run("PRAGMA busy_timeout=5000");
        Run("PRAGMA journal_mode=WAL");
        Transaction(() =>
        {
            var schema = int.Parse(Run("PRAGMA user_version").Single());
            if (schema > 1) throw new InvalidDataException("This library requires a newer HazeRun.");
            if (schema == 0)
            {
                Run("CREATE TABLE items(kind TEXT, id TEXT, data TEXT NOT NULL, PRIMARY KEY(kind,id))");
                Run("PRAGMA user_version=1");
            }
        });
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
    public T? Get<T>(string kind, string id) => Run("SELECT data FROM items WHERE kind=? AND id=?", kind, id)
        .Select(x => JsonSerializer.Deserialize<T>(x)).FirstOrDefault();
    public List<T> All<T>(string kind) => Run("SELECT data FROM items WHERE kind=? ORDER BY rowid DESC", kind)
        .Select(x => JsonSerializer.Deserialize<T>(x)!).ToList();
    public void Save<T>(string kind, string id, T item) =>
        Run("INSERT OR REPLACE INTO items VALUES(?,?,?)", kind, id, JsonSerializer.Serialize(item));
    public void Remove(string kind, string id) => Run("DELETE FROM items WHERE kind=? AND id=?", kind, id);
    public void Dispose() { lock (gate) { sqlite3_close(db); db = IntPtr.Zero; } }
}
