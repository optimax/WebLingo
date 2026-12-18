using System.Runtime.InteropServices;
using System.Text;

namespace WebLingo.Data.Native;

/// <summary>
/// Dynamic C bindings to native SQLite (<c>e_sqlite3.dll</c> or <c>sqlite3.dll</c>) via <c>LoadLibraryW</c> and
/// <c>GetProcAddress</c>, using blittable unmanaged function pointers so both Native C# (<c>ncs</c>) and .NET 10
/// share the exact same zero-managed-dependency SQLite driver.
/// </summary>
internal static unsafe class NativeSqlite
{
    public const int SQLITE_OK = 0;
    public const int SQLITE_ROW = 100;
    public const int SQLITE_DONE = 101;

    public const int SQLITE_INTEGER = 1;
    public const int SQLITE_FLOAT = 2;
    public const int SQLITE_TEXT = 3;
    public const int SQLITE_BLOB = 4;
    public const int SQLITE_NULL = 5;

    public const int SQLITE_OPEN_READONLY = 0x00000001;
    public const int SQLITE_OPEN_READWRITE = 0x00000002;
    public const int SQLITE_OPEN_CREATE = 0x00000004;
    public const int SQLITE_OPEN_URI = 0x00000040;
    public const int SQLITE_OPEN_MEMORY = 0x00000080;
    public const int SQLITE_OPEN_FULLMUTEX = 0x00010000;
    public const int SQLITE_OPEN_SHAREDCACHE = 0x00020000;
    public const int SQLITE_OPEN_PRIVATECACHE = 0x00040000;

    public static readonly nint SQLITE_TRANSIENT = (nint)(-1);

    private static readonly object s_loadLock = new();
    private static bool s_loaded;
    private static nint s_module;

    private static delegate* unmanaged[Cdecl]<byte*, nint*, int, byte*, int> s_open_v2;
    private static delegate* unmanaged[Cdecl]<nint, int> s_close_v2;
    private static delegate* unmanaged[Cdecl]<nint, int, int> s_busy_timeout;
    private static delegate* unmanaged[Cdecl]<byte*> s_libversion;
    private static delegate* unmanaged[Cdecl]<nint, byte*> s_errmsg;
    private static delegate* unmanaged[Cdecl]<nint, int> s_changes;
    private static delegate* unmanaged[Cdecl]<nint, byte*, int, nint*, byte**, int> s_prepare_v2;
    private static delegate* unmanaged[Cdecl]<nint, int> s_step;
    private static delegate* unmanaged[Cdecl]<nint, int> s_finalize;
    private static delegate* unmanaged[Cdecl]<nint, int> s_column_count;
    private static delegate* unmanaged[Cdecl]<nint, int, byte*> s_column_name;
    private static delegate* unmanaged[Cdecl]<nint, int, byte*> s_column_decltype;
    private static delegate* unmanaged[Cdecl]<nint, int, int> s_column_type;
    private static delegate* unmanaged[Cdecl]<nint, int, long> s_column_int64;
    private static delegate* unmanaged[Cdecl]<nint, int, double> s_column_double;
    private static delegate* unmanaged[Cdecl]<nint, int, byte*> s_column_text;
    private static delegate* unmanaged[Cdecl]<nint, int, void*> s_column_blob;
    private static delegate* unmanaged[Cdecl]<nint, int, int> s_column_bytes;
    private static delegate* unmanaged[Cdecl]<nint, byte*, int> s_bind_parameter_index;
    private static delegate* unmanaged[Cdecl]<nint, int, int> s_bind_null;
    private static delegate* unmanaged[Cdecl]<nint, int, long, int> s_bind_int64;
    private static delegate* unmanaged[Cdecl]<nint, int, double, int> s_bind_double;
    private static delegate* unmanaged[Cdecl]<nint, int, byte*, int, nint, int> s_bind_text;
    private static delegate* unmanaged[Cdecl]<nint, int, byte*, int, nint, int> s_bind_blob;

#if UNIX
    private const int RtldNow = 2;
#if MACOS
    private const int RtldLocal = 4;
    private const string LibDl = "libSystem.B.dylib";
#else
    private const int RtldLocal = 0;
    private const string LibDl = "libdl";
#endif

    [DllImport(LibDl)]
    private static extern nint dlopen(byte* path, int mode);

    [DllImport(LibDl)]
    private static extern nint dlsym(nint handle, byte* symbol);
#else
    [DllImport("kernel32.dll")]
    private static extern nint LoadLibraryW(char* fileName);

    [DllImport("kernel32.dll")]
    private static extern nint GetProcAddress(nint module, byte* procName);
#endif

    public static void EnsureLoaded()
    {
        if (Volatile.Read(ref s_loaded)) return;
        lock (s_loadLock)
        {
            if (s_loaded) return;
            string baseDir = AppContext.BaseDirectory;
            string[] candidates =
#if MACOS
            [
                Path.Combine(baseDir, "libe_sqlite3.dylib"),
                Path.Combine(baseDir, "libsqlite3.dylib"),
                "/usr/lib/libsqlite3.dylib",
                "libsqlite3.dylib"
            ];
#elif LINUX
            [
                Path.Combine(baseDir, "libe_sqlite3.so"),
                Path.Combine(baseDir, "libsqlite3.so.0"),
                Path.Combine(baseDir, "libsqlite3.so"),
                "libsqlite3.so.0",
                "libsqlite3.so",
                "/usr/lib/x86_64-linux-gnu/libsqlite3.so.0",
                "/usr/lib/aarch64-linux-gnu/libsqlite3.so.0",
                "/usr/lib64/libsqlite3.so.0"
            ];
#else
            [
                Path.Combine(baseDir, "e_sqlite3.dll"),
#if WIN32
                Path.Combine(baseDir, "runtimes", "win-x86", "native", "e_sqlite3.dll"),
#elif ARM64
                Path.Combine(baseDir, "runtimes", "win-arm64", "native", "e_sqlite3.dll"),
#else
                Path.Combine(baseDir, "runtimes", "win-x64", "native", "e_sqlite3.dll"),
#endif
                Path.Combine(baseDir, "sqlite3.dll"),
                "e_sqlite3.dll",
                "sqlite3.dll"
            ];
#endif
            nint mod = 0;
            foreach (var candidate in candidates)
            {
                mod = LoadDll(candidate);
                if (mod != 0) break;
            }
            if (mod == 0)
            {
                throw new InvalidOperationException(
#if MACOS
                    "Native SQLite library (libsqlite3.dylib or libe_sqlite3.dylib) was not found.");
#elif LINUX
                    "Native SQLite library (libsqlite3.so.0, libsqlite3.so, or libe_sqlite3.so) was not found.");
#else
                    "Native SQLite library (e_sqlite3.dll or sqlite3.dll) was not found beside the executable or on PATH.");
#endif
            }
            s_module = mod;
            s_open_v2 = (delegate* unmanaged[Cdecl]<byte*, nint*, int, byte*, int>)Resolve(mod, "sqlite3_open_v2");
            s_close_v2 = (delegate* unmanaged[Cdecl]<nint, int>)Resolve(mod, "sqlite3_close_v2");
            s_busy_timeout = (delegate* unmanaged[Cdecl]<nint, int, int>)Resolve(mod, "sqlite3_busy_timeout");
            s_libversion = (delegate* unmanaged[Cdecl]<byte*>)Resolve(mod, "sqlite3_libversion");
            s_errmsg = (delegate* unmanaged[Cdecl]<nint, byte*>)Resolve(mod, "sqlite3_errmsg");
            s_changes = (delegate* unmanaged[Cdecl]<nint, int>)Resolve(mod, "sqlite3_changes");
            s_prepare_v2 = (delegate* unmanaged[Cdecl]<nint, byte*, int, nint*, byte**, int>)Resolve(mod, "sqlite3_prepare_v2");
            s_step = (delegate* unmanaged[Cdecl]<nint, int>)Resolve(mod, "sqlite3_step");
            s_finalize = (delegate* unmanaged[Cdecl]<nint, int>)Resolve(mod, "sqlite3_finalize");
            s_column_count = (delegate* unmanaged[Cdecl]<nint, int>)Resolve(mod, "sqlite3_column_count");
            s_column_name = (delegate* unmanaged[Cdecl]<nint, int, byte*>)Resolve(mod, "sqlite3_column_name");
            s_column_decltype = (delegate* unmanaged[Cdecl]<nint, int, byte*>)Resolve(mod, "sqlite3_column_decltype");
            s_column_type = (delegate* unmanaged[Cdecl]<nint, int, int>)Resolve(mod, "sqlite3_column_type");
            s_column_int64 = (delegate* unmanaged[Cdecl]<nint, int, long>)Resolve(mod, "sqlite3_column_int64");
            s_column_double = (delegate* unmanaged[Cdecl]<nint, int, double>)Resolve(mod, "sqlite3_column_double");
            s_column_text = (delegate* unmanaged[Cdecl]<nint, int, byte*>)Resolve(mod, "sqlite3_column_text");
            s_column_blob = (delegate* unmanaged[Cdecl]<nint, int, void*>)Resolve(mod, "sqlite3_column_blob");
            s_column_bytes = (delegate* unmanaged[Cdecl]<nint, int, int>)Resolve(mod, "sqlite3_column_bytes");
            s_bind_parameter_index = (delegate* unmanaged[Cdecl]<nint, byte*, int>)Resolve(mod, "sqlite3_bind_parameter_index");
            s_bind_null = (delegate* unmanaged[Cdecl]<nint, int, int>)Resolve(mod, "sqlite3_bind_null");
            s_bind_int64 = (delegate* unmanaged[Cdecl]<nint, int, long, int>)Resolve(mod, "sqlite3_bind_int64");
            s_bind_double = (delegate* unmanaged[Cdecl]<nint, int, double, int>)Resolve(mod, "sqlite3_bind_double");
            s_bind_text = (delegate* unmanaged[Cdecl]<nint, int, byte*, int, nint, int>)Resolve(mod, "sqlite3_bind_text");
            s_bind_blob = (delegate* unmanaged[Cdecl]<nint, int, byte*, int, nint, int>)Resolve(mod, "sqlite3_bind_blob");
            Volatile.Write(ref s_loaded, true);
        }
    }

    private static nint LoadDll(string path)
    {
#if UNIX
        byte[] utf8 = ToUtf8Null(path);
        fixed (byte* p = utf8) return dlopen(p, RtldNow | RtldLocal);
#else
        fixed (char* p = path) return LoadLibraryW(p);
#endif
    }

    private static nint Resolve(nint module, string export)
    {
        byte[] ascii = ToUtf8Null(export);
        nint proc;
#if UNIX
        fixed (byte* p = ascii) proc = dlsym(module, p);
#else
        fixed (byte* p = ascii) proc = GetProcAddress(module, p);
#endif
        if (proc == 0) throw new EntryPointNotFoundException($"SQLite export '{export}' not found.");
        return proc;
    }

    public static byte[] ToUtf8Null(string text)
    {
        int count = Encoding.UTF8.GetByteCount(text);
        var buf = new byte[count + 1];
        Encoding.UTF8.GetBytes(text, 0, text.Length, buf, 0);
        buf[count] = 0;
        return buf;
    }

    public static string FromUtf8Null(byte* ptr)
    {
        if (ptr == null) return "";
        int len = 0;
        while (ptr[len] != 0) len++;
        return len == 0 ? "" : Encoding.UTF8.GetString(ptr, len);
    }

    public static int OpenV2(string filename, out nint db, int flags)
    {
        EnsureLoaded();
        byte[] utf8 = ToUtf8Null(filename);
        nint handle = 0;
        int rc;
        fixed (byte* p = utf8) rc = s_open_v2(p, &handle, flags, null);
        db = handle;
        return rc;
    }

    public static int CloseV2(nint db) => s_close_v2(db);
    public static int BusyTimeout(nint db, int ms) => s_busy_timeout(db, ms);
    public static string LibVersion() { EnsureLoaded(); return FromUtf8Null(s_libversion()); }
    public static string ErrMsg(nint db) => db == 0 ? "unknown error" : FromUtf8Null(s_errmsg(db));
    public static int Changes(nint db) => s_changes(db);

    public static int PrepareV2(nint db, byte* sql, int byteLen, out nint stmt, out byte* tail)
    {
        nint s = 0;
        byte* t = null;
        int rc = s_prepare_v2(db, sql, byteLen, &s, &t);
        stmt = s;
        tail = t;
        return rc;
    }

    public static int Step(nint stmt) => s_step(stmt);
    public static int Finalize(nint stmt) => s_finalize(stmt);
    public static int ColumnCount(nint stmt) => s_column_count(stmt);
    public static string ColumnName(nint stmt, int col) => FromUtf8Null(s_column_name(stmt, col));
    public static string ColumnDeclType(nint stmt, int col) => FromUtf8Null(s_column_decltype(stmt, col));
    public static int ColumnType(nint stmt, int col) => s_column_type(stmt, col);
    public static long ColumnInt64(nint stmt, int col) => s_column_int64(stmt, col);
    public static double ColumnDouble(nint stmt, int col) => s_column_double(stmt, col);

    public static string ColumnText(nint stmt, int col)
    {
        byte* ptr = s_column_text(stmt, col);
        if (ptr == null) return "";
        int len = s_column_bytes(stmt, col);
        return len <= 0 ? "" : Encoding.UTF8.GetString(ptr, len);
    }

    public static byte[] ColumnBlob(nint stmt, int col)
    {
        int len = s_column_bytes(stmt, col);
        if (len <= 0) return [];
        void* ptr = s_column_blob(stmt, col);
        if (ptr == null) return [];
        var copy = new byte[len];
        new ReadOnlySpan<byte>(ptr, len).CopyTo(copy);
        return copy;
    }

    public static int BindParameterIndex(nint stmt, string name)
    {
        byte[] utf8 = ToUtf8Null(name);
        fixed (byte* p = utf8) return s_bind_parameter_index(stmt, p);
    }

    public static int BindNull(nint stmt, int index) => s_bind_null(stmt, index);
    public static int BindInt64(nint stmt, int index, long value) => s_bind_int64(stmt, index, value);
    public static int BindDouble(nint stmt, int index, double value) => s_bind_double(stmt, index, value);

    public static int BindText(nint stmt, int index, string value)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(value);
        if (utf8.Length == 0)
        {
            byte zero = 0;
            return s_bind_text(stmt, index, &zero, 0, SQLITE_TRANSIENT);
        }
        fixed (byte* p = utf8) return s_bind_text(stmt, index, p, utf8.Length, SQLITE_TRANSIENT);
    }

    public static int BindBlob(nint stmt, int index, byte[] value)
    {
        if (value.Length == 0)
        {
            byte zero = 0;
            return s_bind_blob(stmt, index, &zero, 0, SQLITE_TRANSIENT);
        }
        fixed (byte* p = value) return s_bind_blob(stmt, index, p, value.Length, SQLITE_TRANSIENT);
    }
}
