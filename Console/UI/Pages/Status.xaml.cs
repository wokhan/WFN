using CommunityToolkit.Mvvm.Input;

using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

using Wokhan.WindowsFirewallNotifier.Common.Config;
using Wokhan.WindowsFirewallNotifier.Common.Logging;
using Wokhan.WindowsFirewallNotifier.Common.Net.WFP;
using Wokhan.WindowsFirewallNotifier.Common.Net.WFP.Lockout;
using CommonResources = Wokhan.WindowsFirewallNotifier.Common.Properties.Resources;
using Wokhan.WindowsFirewallNotifier.Common.Processes;
using Wokhan.WindowsFirewallNotifier.Console.UI.Windows;
using Wokhan.WindowsFirewallNotifier.Console.ViewModels;

namespace Wokhan.WindowsFirewallNotifier.Console.UI.Pages;

public partial class Status : Page
{
    /// <summary>
    /// Delay given to the user to confirm risky firewall settings before the previous ones are restored.
    /// </summary>
    private static readonly TimeSpan ConfirmationDelay = TimeSpan.FromSeconds(60);

    private const int MaxListedPrograms = 15;

    public ObservableCollection<string> Messages { get; } = [];

    public FirewallStatusWrapper StatusWrapper { get; private set; } = new();

    public Status()
    {
        InitializeComponent();
    }

    [RelayCommand]
    private void Save()
    {
        Settings.Default.Save();

        Messages.Add("=== Applying modifications ===");

        var previousPolicy = FirewallHelper.GetPolicySnapshot();

        LockoutRisk risk;
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            risk = LockoutRiskAnalyzer.Analyze(previousPolicy, StatusWrapper.ToPolicySnapshot());
        }
        finally
        {
            Mouse.OverrideCursor = null;
        }

        if (risk.IsRisky && !ConfirmRiskyChange(risk))
        {
            Messages.Add($"{DateTime.Now} - Cancelled: the firewall settings were not changed.");
            return;
        }

        if (!StatusWrapper.ApplyPolicies(RunAndLogResult))
        {
            StatusWrapper.Init();
            return;
        }

        // Risky change: keep it only if the user confirms it in time (a frozen remote session cannot answer).
        if (risk.IsRisky)
        {
            var confirmation = new ConfirmPolicyChange(ConfirmationDelay) { Owner = Window.GetWindow(this) };
            if (confirmation.ShowDialog() != true)
            {
                RunAndLogResult(() => { FirewallHelper.ApplyPolicySnapshot(previousPolicy); return true; }, "The new firewall settings were not confirmed: previous settings restored.", "Failed to restore the previous firewall settings!");
                StatusWrapper.Init();
                return;
            }

            Messages.Add($"{DateTime.Now} - New firewall settings confirmed.");
        }

        StatusWrapper.InstallOrUninstall(RunAndLogResult);
    }

    /// <summary>
    /// Warns the user that the new settings could cut the access to this computer and lets them create allow rules for the programs at risk.
    /// </summary>
    /// <returns>false if the user cancelled</returns>
    private bool ConfirmRiskyChange(LockoutRisk risk)
    {
        var message = new StringBuilder();
        message.AppendLine(CommonResources.LockoutGuard_Intro);
        if (risk.IsRemoteSession)
        {
            message.AppendLine(CommonResources.LockoutGuard_RemoteSession);
        }
        if (risk.VirtualMachine is not null)
        {
            message.AppendLine(string.Format(risk.VirtualMachine.IsCloud ? CommonResources.LockoutGuard_CloudVirtualMachine : CommonResources.LockoutGuard_VirtualMachine, risk.VirtualMachine.Platform));
        }
        if (risk.AtRiskPrograms.Count > 0)
        {
            message.AppendLine(CommonResources.LockoutGuard_ProgramsWithoutRule);
            foreach (var program in risk.AtRiskPrograms.Take(MaxListedPrograms))
            {
                message.AppendLine("    " + (program.IsInbound ? string.Format(CommonResources.LockoutGuard_InboundProgram, program.DisplayName, program.LocalPort) : string.Format(CommonResources.LockoutGuard_OutboundProgram, program.DisplayName)));
            }
            if (risk.AtRiskPrograms.Count > MaxListedPrograms)
            {
                message.AppendLine("    " + string.Format(CommonResources.LockoutGuard_MorePrograms, risk.AtRiskPrograms.Count - MaxListedPrograms));
            }
        }
        message.AppendLine();
        message.AppendLine(risk.AtRiskPrograms.Count > 0 ? CommonResources.LockoutGuard_ChoiceWithPrograms : CommonResources.LockoutGuard_ChoiceWithoutPrograms);
        message.AppendLine();
        message.Append(string.Format(CommonResources.LockoutGuard_AutoRevertNote, (int)ConfirmationDelay.TotalSeconds));

        var buttons = risk.AtRiskPrograms.Count > 0 ? MessageBoxButton.YesNoCancel : MessageBoxButton.OKCancel;
        var answer = MessageBox.Show(Window.GetWindow(this), message.ToString(), CommonResources.LockoutGuard_Title, buttons, MessageBoxImage.Warning, MessageBoxResult.Cancel);

        if (answer == MessageBoxResult.Cancel)
        {
            return false;
        }

        if (answer == MessageBoxResult.Yes)
        {
            var failed = LockoutRiskAnalyzer.CreateAllowRules(risk.AtRiskPrograms);
            var created = risk.AtRiskPrograms.Count - failed.Count;
            Messages.Add($"{DateTime.Now} - Created {created} allow rule(s) for the programs at risk.");
            if (failed.Count > 0)
            {
                Messages.Add($"{DateTime.Now} - Unable to create an allow rule for: {string.Join(", ", failed)}");
            }
        }

        return true;
    }

    [RelayCommand]
    private void Revert()
    {
        Messages.Add("=== Reverting modifications ===");

        //TODO: not implemented properly
        Settings.Default.IsInstalled = false;
        Settings.Default.Save();

        StatusWrapper.Init();
    }

    [RelayCommand]
    private void TestNotif()
    {
        // TODO: Does not show if mimimized to tray
        //ProcessHelper.StartOrRestoreToForeground(ProcessNames.Notifier);
        Process.Start(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, ProcessNames.Notifier.FileName));
    }

    private bool RunAndLogResult(Func<bool> func, string okMsg, string errorMsg)
    {
        try
        {
            bool success = func();
            var msg = success ? okMsg : errorMsg;
            Messages.Add($"{DateTime.Now} - {msg}");

            LogHelper.Debug($"{func.Method.Name}: {msg}");

            return success;
        }
        catch (Exception ex)
        {
            LogHelper.Error(ex.Message, ex);

            Messages.Add($"{DateTime.Now} - {errorMsg}: {ex.Message}");
            return false;
        }
    }
}
