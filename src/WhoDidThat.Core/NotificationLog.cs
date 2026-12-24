using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace WhoDidThat.Core;

public sealed record Note(string App, DateTime Time, string? Site);

/// <summary>
/// Reads which app sent a notification and when, from the list Windows keeps for this user.
/// The text of notifications is never asked for. With the website option on, one more field is read: the address a
/// browser notes for the click. It is cut out inside the database, so the title and message never reach this program, and
/// neither does that field of any other app.
/// </summary>
public static partial class NotificationLog
{
    const string After = "substr(CAST(n.Payload AS TEXT), instr(CAST(n.Payload AS TEXT), 'launch=\"') + 8)";
    const string Click = "CASE WHEN instr(CAST(n.Payload AS TEXT), 'launch=\"') > 0 THEN substr(" + After + ", 1, instr(" + After + ", '\"') - 1) END";

    static readonly string[] Browsers = ["chrome", "msedge", "edge", "brave", "opera", "vivaldi", "firefox"];
    static readonly string IsBrowser = string.Join(" OR ", Browsers.Select(b => $"instr(lower(h.PrimaryId), '{b}') > 0"));

    static string Query(bool site) => $"SELECT h.PrimaryId, n.ArrivalTime, {(site ? $"CASE WHEN {IsBrowser} THEN {Click} END" : "NULL")} FROM Notification n " +
        "JOIN NotificationHandler h ON h.RecordId = n.HandlerId WHERE n.Type = 'toast' AND n.ArrivalTime >= ?1 ORDER BY n.ArrivalTime";

    [GeneratedRegex(@"https?://([^/|:&\s]+)", RegexOptions.IgnoreCase)] private static partial Regex Address();

    /// <summary>Only the name of the site, never the rest of its address.</summary>
    public static string? SiteIn(string app, string? click)
    {
        if (click == null || !Browsers.Any(b => app.Contains(b, StringComparison.OrdinalIgnoreCase))) return null;
        var m = Address().Match(click);
        if (m.Success) return m.Groups[1].Value.ToLowerInvariant();
        return click.Contains("-extension://", StringComparison.OrdinalIgnoreCase) ? "(browser extension)" : null;
    }

    public static string FilePath { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        @"Microsoft\Windows\Notifications\wpndatabase.db");

    /// <summary>When Windows last wrote to the list. Asked through an open file, because the folder shows an older time.</summary>
    public static DateTime? LastWrite()
    {
        foreach (string file in new[] { FilePath + "-wal", FilePath })
            try
            {
                using var f = File.OpenHandle(file, share: FileShare.ReadWrite | FileShare.Delete);
                return File.GetLastWriteTimeUtc(f);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return null;
    }

    /// <summary>"Do not disturb" is on. When Windows does not say, it counts as off.</summary>
    public static bool DoNotDisturb()
    {
        ulong name = 0xD83063EA3BF1C75; // the state behind the bell beside the clock
        int size = 4;
        try { return NtQueryWnfStateData(ref name, 0, 0, out _, out int mode, ref size) == 0 && size == 4 && mode != 0; }
        catch (EntryPointNotFoundException) { return false; }
    }

    [DllImport("ntdll")] static extern int NtQueryWnfStateData(ref ulong name, nint type, nint scope, out int stamp, out int data, ref int size);

    public static List<Note> Since(DateTime from, out string? error, bool site = false)
    {
        var result = new List<Note>();
        error = null;
        nint db = 0, st = 0;
        try
        {
            if (sqlite3_open_v2(FilePath, out db, 1, 0) != 0) { error = "open: " + Message(db); return result; }
            sqlite3_busy_timeout(db, 200);
            if (sqlite3_prepare_v2(db, Query(site), -1, out st, 0) != 0) { error = "query: " + Message(db); return result; }
            sqlite3_bind_int64(st, 1, from.ToFileTime());
            int step;
            while ((step = sqlite3_step(st)) == 100)
            {
                string app = Marshal.PtrToStringUTF8(sqlite3_column_text(st, 0)) ?? "";
                result.Add(new(app, DateTime.FromFileTime(sqlite3_column_int64(st, 1)), SiteIn(app, Marshal.PtrToStringUTF8(sqlite3_column_text(st, 2)))));
            }
            if (step != 101) error = "read: " + Message(db);
        }
        finally
        {
            if (st != 0) sqlite3_finalize(st);
            if (db != 0) sqlite3_close(db);
        }
        return result;
    }

    /// <summary>The name the Start menu shows for an app id. Parts of an app, as in "Family!Part", get the name of their app.</summary>
    public static string NameOf(string appId)
    {
        if (StartName(appId) is { } name) return name;
        int part = appId.IndexOf('!');
        if (part < 0) return appId;
        string family = appId[..part];
        return StartName(family + "!App") ?? family.Split('_')[0];
    }

    static string? StartName(string appId)
    {
        var iid = typeof(IShellItem).GUID;
        if (SHCreateItemFromParsingName(@"shell:AppsFolder\" + appId, 0, ref iid, out var item) != 0 || item.GetDisplayName(0, out nint p) != 0) return null;
        string? s = Marshal.PtrToStringUni(p);
        Marshal.FreeCoTaskMem(p);
        return string.IsNullOrWhiteSpace(s) ? null : s;
    }

    static string Message(nint db) => db == 0 ? "?" : Marshal.PtrToStringUTF8(sqlite3_errmsg(db)) ?? "?";

    [ComImport, Guid("43826D1E-E718-42EE-BC55-A1E261C37BFE"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellItem
    {
        void BindToHandler(nint a, ref Guid b, ref Guid c, out nint d);
        void GetParent(out nint p);
        [PreserveSig] int GetDisplayName(uint kind, out nint name);
    }

    [DllImport("shell32", CharSet = CharSet.Unicode)] static extern int SHCreateItemFromParsingName(string name, nint ctx, ref Guid iid, out IShellItem item);
    [DllImport("winsqlite3")] static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out nint db, int flags, nint vfs);
    [DllImport("winsqlite3")] static extern int sqlite3_busy_timeout(nint db, int ms);
    [DllImport("winsqlite3")] static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int n, out nint st, nint tail);
    [DllImport("winsqlite3")] static extern int sqlite3_bind_int64(nint st, int i, long v);
    [DllImport("winsqlite3")] static extern int sqlite3_step(nint st);
    [DllImport("winsqlite3")] static extern nint sqlite3_column_text(nint st, int i);
    [DllImport("winsqlite3")] static extern long sqlite3_column_int64(nint st, int i);
    [DllImport("winsqlite3")] static extern int sqlite3_finalize(nint st);
    [DllImport("winsqlite3")] static extern int sqlite3_close(nint db);
    [DllImport("winsqlite3")] static extern nint sqlite3_errmsg(nint db);
}
