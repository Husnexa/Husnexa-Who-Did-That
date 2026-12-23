using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WhoDidThat.Core;
using static WhoDidThat.Core.Words;

namespace WhoDidThat;

/// <summary>Invented entries, so pictures of the app never show what happened on somebody's PC.</summary>
static class Examples
{
    static readonly string Win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly DateTime Now = DateTime.Now;

    public static List<Block> Blocked { get; } =
    [
        new() { Kind = BlockKind.CloseWindow, Name = "Paint", Title = "Check for updates" },
        new() { Kind = BlockKind.Sound, Name = "Notepad", On = false },
    ];

    public static List<Answer> List { get; set; } =
    [
        new(Now.AddSeconds(-4), "Paint", T("opened a window by itself, in front of the others"), T("The window was called \"{0}\".", "Check for updates"), T("{0} starts together with Windows. Switch it off on the startup page.", "Paint"), Win + @"\System32\mspaint.exe", "ms-settings:startupapps") { Kind = Kind.WindowOpened, Block = Blocked[0] },
        new(Now.AddSeconds(-38), "Notepad", T("made a sound"), "", T("Turn it down in the volume mixer, or look in the settings of {0}.", "Notepad"), Win + @"\System32\notepad.exe", "ms-settings:apps-volume", 3) { Kind = Kind.Sound, Block = Blocked[1] },
        new(Now.AddMinutes(-2), "Command Prompt", T("opened a window and closed it after less than a second"), T("It was started by a scheduled task of Windows."), T("Open Task Scheduler, look for the task that starts this program, and disable it."), Win + @"\System32\cmd.exe", "taskschd.msc") { Kind = Kind.WindowVanished },
        new(Now.AddMinutes(-5), "news.example.com", T("sent a notification through {0}", "Chrome"), "", T("In {0}, open Settings, search for Notifications, and block {1}.", "Chrome", "news.example.com"), null, null) { Kind = Kind.Notification },
        new(Now.AddMinutes(-7), "Windows", T("played a sound for some program"), T("Awake at that moment: {0}. If the sound comes again, the answer gets better.", "Mail, Calendar") + " " + Answers.NameAtOnce, "", null, "ms-settings:sound") { Kind = Kind.SystemSound, Certainty = Certainty.None },
    ];

    /// <summary>A sound of Windows whose exact name is known.</summary>
    public static Answer Ting { get; } = new(Now.AddSeconds(-3), "Example Mail", T("made Windows play a sound"), "", T("Look in the settings of {0}.", "Example Mail"), null, "ms-settings:sound") { Kind = Kind.SystemSound, Block = new() { Kind = BlockKind.WindowsSounds, Name = "Windows" } };

    /// <summary>Draws the card or the app into a file without opening it on the screen.</summary>
    public static void Picture(string file, string page, bool dark, bool large)
    {
        // Never the options of whoever draws the picture: they name the programs on that PC.
        var plain = new Options();
        foreach (var o in typeof(Options).GetProperties().Where(o => o.CanWrite && o.Name != nameof(Options.Language))) o.SetValue(App.Options, o.GetValue(plain));
        if (page is "empty" or "quiet") List = [];
        if (page == "unsure") List = [List[^1]];
        if (page == "ting") List = [Ting, List[^1]];
        if (page is "known" or "alert") (App.Options.ShowUnknown, App.Options.Known) = (true, ["Claude", "Google Chrome"]);
        if (page == "news") ((App)Application.Current).Newer = new(App.Version.Major, App.Version.Minor + 1, 0);
        // The card for one answer, the window for everything else.
        bool app = page is "list" or "quiet" or "known" or "blocked" or "options" or "app";
        Window w;
        System.Windows.Controls.Grid root;
        if (app)
        {
            var m = new MainWindow(null);
            (w, root) = (m, m.Root);
            m.ShowUpdate();
            if (large) m.Enlarge(2.25, new(0, 0, 1920, 1040));
            m.Turn(page switch { "known" => MainWindow.Page.Known, "blocked" => MainWindow.Page.Blocked, "options" or "app" => MainWindow.Page.Options, _ => MainWindow.Page.List });
            Lay();
            if (page == "list") m.Rows.SelectedIndex = 0;
            if (page == "app") m.OptionsPage.ScrollToEnd();
        }
        else
        {
            var c = new Card(null);
            (w, root) = (c, c.Root);
            if (large) c.Enlarge(2.25, new(0, 0, 1920, 1040));
            c.Say(null, page == "news" ? ((App)Application.Current).Newer : null);
            if (page == "stop") c.Explain();
            root.Background = new LinearGradientBrush(dark ? Color.FromRgb(38, 50, 78) : Color.FromRgb(95, 155, 216), dark ? Color.FromRgb(70, 84, 120) : Color.FromRgb(219, 234, 246), 70);
        }
        System.Windows.Documents.TextElement.SetFontFamily(root, w.FontFamily);
        System.Windows.Documents.TextElement.SetFontSize(root, w.FontSize);
        Lay();
        var image = new RenderTargetBitmap((int)w.Width * 2, (int)w.Height * 2, 192, 192, PixelFormats.Pbgra32);
        image.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var f = File.Create(file);
        png.Save(f);

        void Lay() { root.Measure(new(w.Width, w.Height)); root.Arrange(new(0, 0, w.Width, w.Height)); root.UpdateLayout(); }
    }
}
