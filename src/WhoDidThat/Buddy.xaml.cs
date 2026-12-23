using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;

namespace WhoDidThat;

/// <summary>The little detective. It sleeps while nothing happens.</summary>
public partial class Buddy : UserControl
{
    public Buddy()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => Move();
        Loaded += (_, _) =>
        {
            // In the app he keeps still while the user works elsewhere.
            if (Window.GetWindow(this) is not MainWindow w || w == _in) return;
            _in = w;
            w.Activated += (_, _) => Move();
            w.Deactivated += (_, _) => Move();
            Move();
        };
    }

    MainWindow? _in;

    public void Sleep(bool asleep)
    {
        Eyes.Visibility = Glass.Visibility = asleep ? Visibility.Collapsed : Visibility.Visible;
        Sleeping.Visibility = asleep ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Blinks and looks around, only while it can be seen and only when Windows allows animations.</summary>
    void Move()
    {
        bool on = IsVisible && _in is not { IsActive: false } && SystemParameters.ClientAreaAnimation;
        Blink.BeginAnimation(System.Windows.Media.ScaleTransform.ScaleYProperty, on ? Frames(4.2, (0, 1), (3.0, 1), (3.08, 0.08), (3.18, 1)) : null);
        Gaze.BeginAnimation(System.Windows.Media.TranslateTransform.XProperty, on ? Frames(7, (0, 0), (2.0, 0), (2.2, -5), (3.6, -5), (3.8, 0)) : null);
    }

    static DoubleAnimationUsingKeyFrames Frames(double length, params (double At, double Value)[] steps)
    {
        var a = new DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromSeconds(length), RepeatBehavior = RepeatBehavior.Forever };
        foreach (var (at, value) in steps) a.KeyFrames.Add(new LinearDoubleKeyFrame(value, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(at))));
        Timeline.SetDesiredFrameRate(a, 20);
        return a;
    }
}
