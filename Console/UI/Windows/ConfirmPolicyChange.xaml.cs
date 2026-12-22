using System.Windows;
using System.Windows.Threading;

using CommonResources = Wokhan.WindowsFirewallNotifier.Common.Properties.Resources;

namespace Wokhan.WindowsFirewallNotifier.Console.UI.Windows;

/// <summary>
/// Asks the user to confirm new firewall settings that could have cut the access to this computer.
/// Without an answer before the delay ends (e.g. because a remote session froze), the dialog result is false and the caller restores the previous settings.
/// </summary>
public partial class ConfirmPolicyChange : Window
{
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private int remainingSeconds;

    public ConfirmPolicyChange(TimeSpan delay)
    {
        InitializeComponent();

        remainingSeconds = (int)delay.TotalSeconds;
        UpdateCountdown();

        timer.Tick += Timer_Tick;
        Loaded += (_, _) => { timer.Start(); btnKeep.Focus(); };
        Closed += (_, _) => timer.Stop();
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        remainingSeconds--;
        if (remainingSeconds <= 0)
        {
            timer.Stop();
            DialogResult = false;
            return;
        }

        UpdateCountdown();
    }

    private void UpdateCountdown()
    {
        txtCountdown.Text = string.Format(CommonResources.ConfirmPolicy_Countdown, remainingSeconds);
    }

    private void btnKeep_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
    }
}
