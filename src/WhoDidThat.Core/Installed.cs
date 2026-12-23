using System.Reflection;

namespace WhoDidThat.Core;

/// <summary>The programs of the start menu, by the names the user sees there.</summary>
public static class Installed
{
    /// <param name="Name">The name in the start menu, which notifications use too.</param>
    /// <param name="Program">Its file, when Windows tells it and the shortcut starts nothing but this program.</param>
    public sealed record App(string Name, string? Program)
    {
        /// <summary>A program can call itself something else than its shortcut does, so both names count.</summary>
        public IEnumerable<string> Names => Program != null && File.Exists(Program) ? new[] { Name, ProcessTable.NameOf(Program) }.Distinct(StringComparer.OrdinalIgnoreCase) : [Name];
    }

    /// <summary>Reading the start menu takes about a second, so it is done beside the window.</summary>
    public static Task<List<App>> AllSoon()
    {
        var done = new TaskCompletionSource<List<App>>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() => { try { done.SetResult(All()); } catch (Exception e) { done.SetException(e); } }) { IsBackground = true };
        // The shell of Windows wants a thread of this kind.
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        return done.Task;
    }

    public static List<App> All()
    {
        var found = new List<App>();
        try
        {
            object shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application")!)!;
            object? items = Call(Call(shell, "NameSpace", "shell:AppsFolder"), "Items");
            int count = Get(items, "Count") is int n ? n : 0;
            for (int i = 0; i < count; i++)
            {
                object? item = Call(items, "Item", i);
                if (Get(item, "Name") is not string { Length: > 0 } name) continue;
                string? target = Call(item, "ExtendedProperty", "System.Link.TargetParsingPath") as string;
                // Manuals, websites and uninstallers stand in the start menu too.
                if (target != null && !target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
                if (target != null && Path.GetFileName(target).StartsWith("unins", StringComparison.OrdinalIgnoreCase)) continue;
                if (target != null && Path.GetFileName(target).Equals("msiexec.exe", StringComparison.OrdinalIgnoreCase)) continue;
                // A web app starts the browser and a script starts Python: ticking it must not tick those as well.
                bool alone = Call(item, "ExtendedProperty", "System.Link.Arguments") is not string { Length: > 0 };
                found.Add(new(name, alone ? target : null));
            }
        }
        catch (Exception e) when (e is TargetInvocationException or System.Runtime.InteropServices.COMException or MissingMethodException or ArgumentException) { }
        return found.DistinctBy(a => a.Name, StringComparer.OrdinalIgnoreCase).OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    static object? Call(object? on, string what, params object[] with) => on?.GetType().InvokeMember(what, BindingFlags.InvokeMethod, null, on, with);
    static object? Get(object? on, string what) => on?.GetType().InvokeMember(what, BindingFlags.GetProperty, null, on, null);

    static readonly Dictionary<string, string?> Store = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The start menu name of an app from the Microsoft Store, found by its folder: Name_version_x64__publisher.</summary>
    public static string? StoreName(string? program)
    {
        const string apps = @"\WindowsApps\";
        int at = program?.IndexOf(apps, StringComparison.OrdinalIgnoreCase) ?? -1;
        if (at < 0) return null;
        string folder = program![(at + apps.Length)..].Split('\\')[0];
        if (Store.TryGetValue(folder, out var known)) return known;
        var parts = folder.Split('_');
        return Store[folder] = parts.Length < 5 ? null : NotificationLog.NameOf($"{parts[0]}_{parts[^1]}!App");
    }
}
