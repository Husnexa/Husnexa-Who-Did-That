using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace WhoDidThat.Core;

/// <summary>
/// Looks on the releases page of the app for a newer version and puts it in place when the user wants that. Asking means
/// opening one public address; nothing about the PC or its user is added.
/// </summary>
public sealed class Updates(string site = "https://github.com/Husnexa/Who-Did-That")
{
    const long Largest = 300L << 20;

    static HttpClient Client(int seconds)
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(seconds) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("WhoDidThat");
        return c;
    }

    /// <summary>The newest finished version. The page "latest" leads to an address that ends in its number.</summary>
    public async Task<Version?> Newest()
    {
        using var web = Client(20);
        using var answer = await web.SendAsync(new(HttpMethod.Head, site + "/releases/latest"), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false);
        return answer.IsSuccessStatusCode ? VersionIn(answer.RequestMessage?.RequestUri?.AbsolutePath ?? "") : null;
    }

    public static Version? VersionIn(string address) =>
        Regex.Match(address, @"/releases/tag/v(\d{1,5}\.\d{1,5}\.\d{1,5})$") is { Success: true } m ? Version.Parse(m.Groups[1].Value) : null;

    /// <summary>The card tells once about each new version, and again after a week when it was left alone.</summary>
    public static bool ShouldTell(Options o, Version newer, DateTime now) => o.Updates && (o.ToldVersion != newer.ToString() || (now - o.ToldOn).Duration() > TimeSpan.FromDays(7));

    /// <summary>The setup leaves its uninstaller beside the app. Without one it is the portable file.</summary>
    public static bool IsInstalled(string exe) => File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, "unins000.exe"));

    /// <summary>Installed where only an administrator may write. The setup then has to be told, or it would install a second copy for this user.</summary>
    public static bool IsForAll(string exe) => new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 }
        .Any(f => exe.StartsWith(Environment.GetFolderPath(f) + @"\", StringComparison.OrdinalIgnoreCase));

    /// <summary>Fetches the file that fits this copy of the app and compares it with the checksum of the release.</summary>
    public async Task<string> Fetch(Version version, bool installed, IProgress<int>? percent = null)
    {
        string name = $"WhoDidThat-{(installed ? "Setup" : "Portable")}-{version}.exe", from = $"{site}/releases/download/v{version}/";
        using var web = Client(900);
        string sums = await web.GetStringAsync(from + "SHA256SUMS.txt").ConfigureAwait(false);
        string wanted = sums.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).FirstOrDefault(p => p.Length == 2 && p[1] == name)?[0]
            ?? throw new InvalidDataException("The release has no checksum for " + name);
        string folder = Directory.CreateTempSubdirectory("WhoDidThat-").FullName, file = Path.Combine(folder, name);
        try
        {
            using (var answer = await web.GetAsync(from + name, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
            {
                answer.EnsureSuccessStatusCode();
                using var body = await answer.Content.ReadAsStreamAsync().ConfigureAwait(false);
                using var to = File.Create(file);
                var part = new byte[81920];
                int told = 0;
                for (int n; (n = await body.ReadAsync(part).ConfigureAwait(false)) > 0;)
                {
                    if (to.Length + n > Largest) throw new InvalidDataException("The file is too large.");
                    to.Write(part, 0, n);
                    if (answer.Content.Headers.ContentLength is > 0 and long whole && (int)(to.Length * 100 / whole) is var now && now > told) percent?.Report(told = Math.Min(now, 100));
                }
            }
            using (var done = File.OpenRead(file))
                if (!Convert.ToHexString(SHA256.HashData(done)).Equals(wanted, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The file did not arrive whole.");
            return file;
        }
        catch { Directory.Delete(folder, true); throw; }
    }

    /// <summary>
    /// Starts the new version. A setup closes the running app, replaces it and opens it again. The portable file changes places
    /// with the old one, which can be renamed while it runs and is deleted at the next start.
    /// </summary>
    /// <param name="withWindows">Whether the app starts with Windows now. The setup would otherwise bring back its first answer.</param>
    /// <returns>The running setup, or null when the portable file has changed places.</returns>
    public static Process? Install(string file, string exe, bool withWindows, bool open)
    {
        if (IsInstalled(exe))
            return Process.Start(new ProcessStartInfo(file, $"{(IsForAll(exe) ? "/ALLUSERS" : "/CURRENTUSER")} /SILENT /SUPPRESSMSGBOXES /NORESTART /RELAUNCH={(open ? "open" : "1")} /MERGETASKS=\"{(withWindows ? "" : "!")}startup\"") { UseShellExecute = true });
        string old = exe + ".old";
        File.Delete(old);
        File.Move(exe, old);
        try { File.Copy(file, exe); }
        catch { File.Delete(exe); File.Move(old, exe); throw; }
        Process.Start(new ProcessStartInfo(exe, $"--after {Environment.ProcessId}{(open ? "" : " --quiet")}") { UseShellExecute = true })?.Dispose();
        return null;
    }

    /// <summary>Clears away what an update left behind.</summary>
    public static void Tidy(string exe)
    {
        try
        {
            File.Delete(exe + ".old");
            foreach (string d in Directory.GetDirectories(Path.GetTempPath(), "WhoDidThat-*"))
                if (Directory.GetFiles(d) is { Length: <= 1 } f && f.All(x => Regex.IsMatch(Path.GetFileName(x), @"^WhoDidThat-(Setup|Portable)-[\d.]+\.exe$")) && Directory.GetDirectories(d).Length == 0) Directory.Delete(d, true);
            // The portable file unpacks a few parts of .NET for each version, and nobody clears away those of the versions before.
            string parts = Path.Combine(Path.GetTempPath(), ".net");
            if (Directory.Exists(parts))
                foreach (string d in Directory.GetDirectories(parts, "WhoDidThat-Portable-*"))
                    if (Regex.IsMatch(Path.GetFileName(d), @"^WhoDidThat-Portable-[\d.]+$") && !Path.GetFileName(d).Equals(Path.GetFileNameWithoutExtension(exe), StringComparison.OrdinalIgnoreCase)) Directory.Delete(d, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
