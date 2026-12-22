using System.Collections.Generic;

namespace Wokhan.WindowsFirewallNotifier.Common.Net.WFP.Lockout;

/// <summary>
/// A program giving access to this computer (server with incoming connections, remote control tool, VPN client, cloud agent)
/// with established connections that no allow rule covers: they would be cut by the pending policy change.
/// </summary>
/// <param name="Path">Executable path ("System" for the kernel).</param>
/// <param name="ServiceName">Windows service hosted by the process, if any.</param>
/// <param name="AppPkgId">Store application package id, if any.</param>
/// <param name="LocalUserOwner">Process owner (SID), used along with <paramref name="AppPkgId"/>.</param>
/// <param name="IsInbound">True for connections accepted on a listening port (e.g. Remote Desktop), false for outgoing ones.</param>
/// <param name="LocalPort">Listening port, for inbound connections only.</param>
/// <param name="RemoteEndpoints">Remote endpoints of the affected connections ("address:port").</param>
public sealed record AtRiskProgram(string Path, string? ServiceName, string? AppPkgId, string? LocalUserOwner, bool IsInbound, int? LocalPort, IReadOnlyList<string> RemoteEndpoints)
{
    public string DisplayName => string.IsNullOrEmpty(ServiceName) ? System.IO.Path.GetFileName(Path) : $"{System.IO.Path.GetFileName(Path)} ({ServiceName})";
}

/// <summary>
/// Result of <see cref="LockoutRiskAnalyzer.Analyze"/>.
/// </summary>
public sealed record LockoutRisk(bool BlocksMoreInbound, bool BlocksMoreOutbound, bool IsRemoteSession, VirtualMachineInfo? VirtualMachine, IReadOnlyList<AtRiskProgram> AtRiskPrograms)
{
    public static readonly LockoutRisk None = new(false, false, false, null, []);

    /// <summary>
    /// True if the change could cut the access to this machine (the user should be warned, and the change reverted automatically unless confirmed).
    /// </summary>
    public bool IsRisky => (BlocksMoreInbound || BlocksMoreOutbound) && (IsRemoteSession || VirtualMachine is not null || AtRiskPrograms.Count > 0);
}
