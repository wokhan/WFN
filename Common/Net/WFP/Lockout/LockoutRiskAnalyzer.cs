using NetFwTypeLib;

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

using Wokhan.WindowsFirewallNotifier.Common.Logging;
using Wokhan.WindowsFirewallNotifier.Common.Net.IP;
using Wokhan.WindowsFirewallNotifier.Common.Net.WFP.Rules;
using Wokhan.WindowsFirewallNotifier.Common.Processes;
using Wokhan.WindowsFirewallNotifier.Common.Properties;
using Wokhan.WindowsFirewallNotifier.Common.UAP;

namespace Wokhan.WindowsFirewallNotifier.Common.Net.WFP.Lockout;

/// <summary>
/// Checks whether applying a new firewall policy could cut the access to this machine (remote session, virtual machine,
/// or established connections that no allow rule covers), so that the user can be warned before applying it.
/// </summary>
public static class LockoutRiskAnalyzer
{
    private const string SYSTEM_PATH = "System";

    /// <summary>
    /// Programs that give access to this computer through outgoing connections (remote control tools, VPN clients, cloud guest agents).
    /// Other programs with outgoing connections are not considered: getting notified about them is the purpose of blocking outgoing connections.
    /// Incoming connections (servers such as Remote Desktop, SSH or VNC) are always considered.
    /// </summary>
    private static readonly HashSet<string> RemoteAccessPrograms = new(StringComparer.OrdinalIgnoreCase)
    {
        // Remote control
        "TeamViewer.exe", "TeamViewer_Service.exe", "AnyDesk.exe", "rustdesk.exe", "remoting_host.exe", "QuickAssist.exe", "msra.exe",
        "ScreenConnect.ClientService.exe", "ScreenConnect.WindowsClient.exe", "SRService.exe", "SRServer.exe", "LogMeIn.exe", "parsecd.exe",
        // VPN clients
        "openvpn.exe", "tailscaled.exe", "zerotier-one_x64.exe", "zerotier-one_x86.exe", "vpnagent.exe",
        // Cloud guest agents
        "WindowsAzureGuestAgent.exe", "WaAppAgent.exe", "amazon-ssm-agent.exe", "GCEWindowsAgent.exe",
    };

    public static LockoutRisk Analyze(FirewallPolicySnapshot current, FirewallPolicySnapshot target)
    {
        var activeProfiles = FirewallHelper.GetCurrentProfile();

        bool blocksMoreInbound = false;
        bool blocksMoreOutbound = false;
        foreach (var profile in FirewallPolicySnapshot.Profiles.Where(p => (activeProfiles & (int)p) != 0))
        {
            blocksMoreInbound |= target[profile].EffectivelyBlocksInbound && !current[profile].EffectivelyBlocksInbound;
            blocksMoreOutbound |= target[profile].EffectivelyBlocksOutbound && !current[profile].EffectivelyBlocksOutbound;
        }

        if (!blocksMoreInbound && !blocksMoreOutbound)
        {
            return LockoutRisk.None;
        }

        var risk = new LockoutRisk(blocksMoreInbound, blocksMoreOutbound,
                                   RemoteAccessDetector.IsRemoteSession(),
                                   RemoteAccessDetector.DetectVirtualMachine(),
                                   FindAtRiskPrograms(blocksMoreInbound, blocksMoreOutbound, activeProfiles));

        LogHelper.Info($"Lockout risk analysis: inbound={blocksMoreInbound}, outbound={blocksMoreOutbound}, remote session={risk.IsRemoteSession}, VM={risk.VirtualMachine?.Platform ?? "none"}, unprotected programs={string.Join(", ", risk.AtRiskPrograms.Select(p => p.DisplayName))}");

        return risk;
    }

    /// <summary>
    /// Creates allow rules for the given programs (outgoing rules for the program, incoming rules for its listening port), for the active profiles.
    /// </summary>
    /// <returns>The names of the programs for which a rule could not be created.</returns>
    public static IList<string> CreateAllowRules(IEnumerable<AtRiskProgram> programs)
    {
        var failed = new List<string>();
        var profiles = FirewallHelper.GetCurrentProfile();
        foreach (var program in programs)
        {
            // Never create a rule without a program path: it would allow every program.
            if (string.IsNullOrEmpty(program.Path))
            {
                failed.Add(program.DisplayName);
                continue;
            }

            var rule = new CustomRule(string.Format(Resources.RULE_NAME_FORMAT, $"{program.DisplayName} (lockout guard)"),
                                      program.Path, program.AppPkgId, program.LocalUserOwner, program.ServiceName,
                                      program.IsInbound ? WFP.Protocol.TCP : WFP.Protocol.ANY,
                                      target: null, targetPort: null,
                                      localport: program.IsInbound ? program.LocalPort?.ToString() : null,
                                      profiles, CustomRule.CustomRuleAction.Allow,
                                      program.IsInbound ? NET_FW_RULE_DIRECTION_.NET_FW_RULE_DIR_IN : NET_FW_RULE_DIRECTION_.NET_FW_RULE_DIR_OUT);

            if (!FirewallHelper.AddRule(rule.GetPreparedRule(false)))
            {
                failed.Add(program.DisplayName);
            }
        }

        return failed;
    }

    private sealed record ProcessInfo(string Path, string? ServiceName, string? AppPkgId, string? LocalUserOwner);

    private static IReadOnlyList<AtRiskProgram> FindAtRiskPrograms(bool checkInbound, bool checkOutbound, int activeProfiles)
    {
        try
        {
            // Only TCP: established UDP "connections" cannot be told apart from listening sockets.
            var connections = IPHelper.GetAllConnections(tcpOnly: true).ToList();
            var listeningPorts = connections.Where(c => c.State == ConnectionStatus.LISTENING)
                                            .Select(c => (c.OwningPid, c.LocalPort))
                                            .ToHashSet();

            // Rules are read once (reading them through COM is slow).
            var allowRules = FirewallHelper.GetRules().Where(r => r.Action == NET_FW_ACTION_.NET_FW_ACTION_ALLOW).ToList();

            var processes = new Dictionary<uint, ProcessInfo>();
            var atRisk = new Dictionary<(string Path, string? Service, bool Inbound, int? LocalPort), (ProcessInfo Process, List<string> Endpoints)>();

            foreach (var connection in connections.Where(c => c.State == ConnectionStatus.ESTABLISHED && !c.IsLoopback))
            {
                var isInbound = listeningPorts.Contains((connection.OwningPid, connection.LocalPort));
                if (isInbound ? !checkInbound : !checkOutbound)
                {
                    continue;
                }

                if (!processes.TryGetValue(connection.OwningPid, out var process))
                {
                    process = GetProcessInfo(connection.OwningPid);
                    processes[connection.OwningPid] = process;
                }

                if (!isInbound && !RemoteAccessPrograms.Contains(System.IO.Path.GetFileName(process.Path)))
                {
                    continue;
                }

                var direction = isInbound ? NET_FW_RULE_DIRECTION_.NET_FW_RULE_DIR_IN : NET_FW_RULE_DIRECTION_.NET_FW_RULE_DIR_OUT;
                var isAllowed = allowRules.Any(r => r.Direction == direction
                                                 && r.Matches(process.Path, process.ServiceName ?? string.Empty, WFP.Protocol.TCP, connection.LocalPort.ToString(),
                                                              connection.RemoteAddress.ToString(), connection.RemotePort.ToString(),
                                                              process.AppPkgId ?? string.Empty, process.LocalUserOwner ?? string.Empty, activeProfiles));
                if (isAllowed)
                {
                    continue;
                }

                var key = (process.Path, process.ServiceName, isInbound, isInbound ? connection.LocalPort : (int?)null);
                if (!atRisk.TryGetValue(key, out var entry))
                {
                    entry = (process, []);
                    atRisk[key] = entry;
                }
                entry.Endpoints.Add($"{connection.RemoteAddress}:{connection.RemotePort}");
            }

            return atRisk.Select(kv => new AtRiskProgram(kv.Key.Path, kv.Key.Service, kv.Value.Process.AppPkgId, kv.Value.Process.LocalUserOwner, kv.Key.Inbound, kv.Key.LocalPort, kv.Value.Endpoints))
                         .OrderBy(p => p.DisplayName, StringComparer.OrdinalIgnoreCase)
                         .ToList();
        }
        catch (Exception e)
        {
            LogHelper.Error("Unable to check the current connections against the firewall rules.", e);
            return [];
        }
    }

    private static ProcessInfo GetProcessInfo(uint pid)
    {
        if (pid == 4)
        {
            return new ProcessInfo(SYSTEM_PATH, null, null, null);
        }

        string path;
        try
        {
            using var process = Process.GetProcessById((int)pid);
            path = process.MainModule?.FileName ?? string.Empty;
        }
        catch (Exception)
        {
            // Access denied for protected processes: fall back to WMI.
            path = ProcessHelper.GetProcessOwnerWMI(pid)?.Path ?? string.Empty;
        }

        var serviceName = ServiceNameResolver.GetServicName(pid);
        string? appPkgId = null;
        string? owner = null;
        try
        {
            appPkgId = StorePackageHelper.GetAppPkgId(pid);
            owner = string.IsNullOrEmpty(appPkgId) ? null : ProcessHelper.GetLocalUserOwner(pid);
        }
        catch (Exception e)
        {
            LogHelper.Debug($"Unable to get the package information for pid {pid}: {e.Message}");
        }

        return new ProcessInfo(path, serviceName == "-" ? null : serviceName, string.IsNullOrEmpty(appPkgId) ? null : appPkgId, owner);
    }
}
