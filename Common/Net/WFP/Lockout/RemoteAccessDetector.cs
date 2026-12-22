using System;
using System.Linq;
using System.Management;
using System.ServiceProcess;

using Windows.Win32;
using Windows.Win32.UI.WindowsAndMessaging;

using Wokhan.WindowsFirewallNotifier.Common.Logging;

namespace Wokhan.WindowsFirewallNotifier.Common.Net.WFP.Lockout;

/// <summary>
/// Virtual machine platform the system runs on. <see cref="IsCloud"/> means the machine is most likely only reachable remotely.
/// </summary>
public sealed record VirtualMachineInfo(string Platform, bool IsCloud);

/// <summary>
/// Detects situations where changing the firewall policy could cut the user's access to the machine.
/// </summary>
public static class RemoteAccessDetector
{
    // Services installed by cloud providers' guest agents (they need outgoing access to the provider's infrastructure).
    private static readonly (string ServiceName, string Platform)[] CloudAgentServices =
    [
        ("WindowsAzureGuestAgent", "Microsoft Azure"),
        ("RdAgent", "Microsoft Azure"),
        ("AmazonSSMAgent", "Amazon Web Services"),
        ("EC2Launch", "Amazon Web Services"),
        ("Ec2Config", "Amazon Web Services"),
        ("GCEAgent", "Google Cloud"),
    ];

    // Win32_ComputerSystem manufacturer / model signatures (case-insensitive "contains").
    private static readonly (string Signature, string Platform, bool IsCloud)[] HardwareSignatures =
    [
        ("Amazon EC2", "Amazon Web Services", true),
        ("Google Compute Engine", "Google Cloud", true),
        ("VMware", "VMware", false),
        ("VirtualBox", "VirtualBox", false),
        ("innotek", "VirtualBox", false),
        ("QEMU", "QEMU/KVM", false),
        ("KVM", "QEMU/KVM", false),
        ("Xen", "Xen", false),
        ("Parallels", "Parallels", false),
    ];

    /// <summary>
    /// True if the current session is a Remote Desktop session or is being remotely controlled (shadowed).
    /// Third-party remote control tools (TeamViewer, AnyDesk...) run in the console session and are not detected here:
    /// the best known ones are detected from their connections instead (see <see cref="LockoutRiskAnalyzer"/>).
    /// </summary>
    public static bool IsRemoteSession()
    {
        try
        {
            return NativeMethods.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_REMOTESESSION) != 0
                || NativeMethods.GetSystemMetrics(SYSTEM_METRICS_INDEX.SM_REMOTECONTROL) != 0;
        }
        catch (Exception e)
        {
            LogHelper.Error("Unable to check whether the session is a remote one.", e);
            return false;
        }
    }

    /// <summary>
    /// Returns the virtual machine platform, or null if the system seems to run on physical hardware.
    /// Note: Win32_ComputerSystem.HypervisorPresent is not used on purpose, since it is also true on physical machines using Hyper-V or virtualization-based security.
    /// </summary>
    public static VirtualMachineInfo? DetectVirtualMachine()
    {
        var cloudPlatform = DetectCloudAgent();
        if (cloudPlatform is not null)
        {
            return new VirtualMachineInfo(cloudPlatform, true);
        }

        var (manufacturer, model) = GetComputerSystemInfo();

        if (manufacturer.Contains("Microsoft", StringComparison.OrdinalIgnoreCase) && model.Contains("Virtual Machine", StringComparison.OrdinalIgnoreCase))
        {
            return new VirtualMachineInfo("Hyper-V", false);
        }

        foreach (var (signature, platform, isCloud) in HardwareSignatures)
        {
            if (manufacturer.Contains(signature, StringComparison.OrdinalIgnoreCase) || model.Contains(signature, StringComparison.OrdinalIgnoreCase))
            {
                return new VirtualMachineInfo(platform, isCloud);
            }
        }

        return null;
    }

    private static string? DetectCloudAgent()
    {
        try
        {
            var services = ServiceController.GetServices();
            try
            {
                foreach (var (serviceName, platform) in CloudAgentServices)
                {
                    if (services.Any(s => s.ServiceName.Equals(serviceName, StringComparison.OrdinalIgnoreCase)))
                    {
                        return platform;
                    }
                }
            }
            finally
            {
                foreach (var service in services)
                {
                    service.Dispose();
                }
            }
        }
        catch (Exception e)
        {
            LogHelper.Error("Unable to list the services to detect cloud agents.", e);
        }

        return null;
    }

    private static (string Manufacturer, string Model) GetComputerSystemInfo()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Manufacturer, Model FROM Win32_ComputerSystem");
            using var results = searcher.Get();
            foreach (var result in results.Cast<ManagementObject>())
            {
                using (result)
                {
                    return ((result["Manufacturer"] as string) ?? string.Empty, (result["Model"] as string) ?? string.Empty);
                }
            }
        }
        catch (Exception e)
        {
            LogHelper.Error("Unable to read the computer system information.", e);
        }

        return (string.Empty, string.Empty);
    }
}
