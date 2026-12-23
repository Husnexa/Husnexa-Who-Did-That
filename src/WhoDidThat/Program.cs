using WhoDidThat.Core;

namespace WhoDidThat;

static class Program
{
    /// <summary>The copy that listens with administrator rights needs no window, so nothing of the app is loaded for it.</summary>
    [STAThread]
    static int Main(string[] args)
    {
        if (args.FirstOrDefault() == ExactNames.Argument) return args.Length == 2 ? ExactNames.Listen(args[1]) : 2;
        var app = new App();
        app.InitializeComponent();
        return app.Run();
    }
}
