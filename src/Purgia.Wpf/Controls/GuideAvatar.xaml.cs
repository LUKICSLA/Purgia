using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Purgia.Wpf.Controls;

public enum GuideMood { Idle, Hello, Point, Happy, Think, Worry }

/// <summary>Purgi, the guide. Blinks now and then and waves when she says hello; nothing moves while she is not visible or when animations are turned off in Windows</summary>
public partial class GuideAvatar : UserControl
{
    public static readonly DependencyProperty MoodProperty = DependencyProperty.Register(nameof(Mood), typeof(GuideMood), typeof(GuideAvatar),
        new PropertyMetadata(GuideMood.Idle, (d, _) => ((GuideAvatar)d).ShowMood()));

    private readonly DispatcherTimer _blink = new(DispatcherPriority.Background);

    public GuideAvatar()
    {
        InitializeComponent();
        _blink.Tick += (_, _) => Blink();
        IsVisibleChanged += (_, _) => Wake();
        Unloaded += (_, _) => _blink.Stop();
        ShowMood();
    }

    public GuideMood Mood { get => (GuideMood)GetValue(MoodProperty); set => SetValue(MoodProperty, value); }

    private bool HasOpenEyes => Mood is not GuideMood.Happy;

    private void Wake()
    {
        _blink.Stop();
        ShowMood();
        if (!IsVisible || !SystemParameters.ClientAreaAnimation) return;
        _blink.Interval = TimeSpan.FromSeconds(3);
        _blink.Start();
    }

    private void ShowMood()
    {
        static void Show(UIElement e, bool visible) => e.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        var m = Mood;
        Show(EyesOpen, HasOpenEyes);
        Show(EyesClosed, false);
        Show(EyesHappy, !HasOpenEyes);
        Show(Brows, m == GuideMood.Worry);
        Show(BrowsCalm, m != GuideMood.Worry);
        Show(MouthSmile, m is GuideMood.Idle or GuideMood.Point);
        Show(MouthOpen, m is GuideMood.Hello or GuideMood.Happy);
        Show(MouthFlat, m == GuideMood.Think);
        Show(MouthSad, m == GuideMood.Worry);
        Show(ArmWave, m is GuideMood.Hello or GuideMood.Happy);
        Show(ArmPoint, m == GuideMood.Point);
        Show(ArmRest, m is GuideMood.Idle or GuideMood.Think or GuideMood.Worry);
        Pupils.RenderTransform = m switch
        {
            GuideMood.Think => new TranslateTransform(0.4, -1.4),
            GuideMood.Point => new TranslateTransform(1, 0),
            _ => Transform.Identity,
        };

        WaveAngle.BeginAnimation(RotateTransform.AngleProperty, null);
        if (m == GuideMood.Hello && IsVisible && SystemParameters.ClientAreaAnimation)
            WaveAngle.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(-7, 7, TimeSpan.FromMilliseconds(260))
            {
                AutoReverse = true, RepeatBehavior = new RepeatBehavior(3), FillBehavior = FillBehavior.Stop,
            });
    }

    private void Blink()
    {
        bool closed = EyesClosed.Visibility == Visibility.Visible;
        if (!HasOpenEyes) return;
        EyesClosed.Visibility = closed ? Visibility.Collapsed : Visibility.Visible;
        EyesOpen.Visibility = closed ? Visibility.Visible : Visibility.Collapsed;
        _blink.Interval = closed ? TimeSpan.FromSeconds(3 + Random.Shared.NextDouble() * 4) : TimeSpan.FromMilliseconds(130);
    }
}
