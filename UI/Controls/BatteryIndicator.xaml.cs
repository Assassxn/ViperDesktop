using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using MediaBrush = System.Windows.Media.Brush;

namespace ViperDesktop.UI.Controls;

public partial class BatteryIndicator : System.Windows.Controls.UserControl
{
    private const double MaxFillWidth = 29.0;
    private double _currentFillWidth = 0;

    public BatteryIndicator()
    {
        InitializeComponent();
    }

    public void UpdateBattery(int percent, bool isCharging, bool isConnected, string? statusOverride = null)
    {
        if (!isConnected || percent < 0)
        {
            AnimateFillWidth(0);
            ChargingBolt.Visibility = Visibility.Collapsed;
            PercentLabel.Text = statusOverride ?? "--%";
            StatusSuffix.Visibility = Visibility.Collapsed;
            OuterCapsule.Opacity = 0.45;
            return;
        }

        OuterCapsule.Opacity = 1.0;
        int clamped = Math.Clamp(percent, 0, 100);
        double targetWidth = Math.Max(clamped > 0 ? 3.5 : 0, MaxFillWidth * clamped / 100.0);

        string brushKey = clamped <= 15
            ? "BatteryAlarmBrush"
            : clamped <= 25 && !isCharging
                ? "BatteryMediumBrush"
                : "BatteryNormalBrush";

        if (System.Windows.Application.Current?.TryFindResource(brushKey) is MediaBrush fillBrush)
            FillBar.Background = fillBrush;

        AnimateFillWidth(targetWidth);

        ChargingBolt.Visibility = isCharging ? Visibility.Visible : Visibility.Collapsed;
        PercentLabel.Text = $"{clamped}%";

        if (isCharging)
        {
            StatusSuffix.Text = clamped >= 100 ? "· Full" : "· Charging";
            StatusSuffix.Visibility = Visibility.Visible;
        }
        else
        {
            StatusSuffix.Visibility = Visibility.Collapsed;
        }
    }

    private void AnimateFillWidth(double target)
    {
        if (Math.Abs(_currentFillWidth - target) < 0.2)
        {
            FillBar.Width = target;
            _currentFillWidth = target;
            return;
        }

        var anim = new DoubleAnimation
        {
            From = _currentFillWidth,
            To = target,
            Duration = TimeSpan.FromMilliseconds(320),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        FillBar.BeginAnimation(WidthProperty, anim);
        _currentFillWidth = target;
    }
}
