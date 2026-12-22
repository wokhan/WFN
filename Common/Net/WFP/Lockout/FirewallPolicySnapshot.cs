using System;

using NetFwTypeLib;

namespace Wokhan.WindowsFirewallNotifier.Common.Net.WFP.Lockout;

/// <summary>
/// Default policy of one Windows Firewall profile.
/// </summary>
public sealed record ProfilePolicy(bool Enabled, bool BlockInbound, bool BlockOutbound, bool NotificationsDisabled)
{
    public bool EffectivelyBlocksInbound => Enabled && BlockInbound;
    public bool EffectivelyBlocksOutbound => Enabled && BlockOutbound;
}

/// <summary>
/// Default policies of the three Windows Firewall profiles, used to compare a pending change with the current state and to restore it.
/// </summary>
public sealed record FirewallPolicySnapshot(ProfilePolicy Private, ProfilePolicy Public, ProfilePolicy Domain)
{
    public ProfilePolicy this[NET_FW_PROFILE_TYPE2_ profile] => profile switch
    {
        NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_PRIVATE => Private,
        NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_PUBLIC => Public,
        NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_DOMAIN => Domain,
        _ => throw new ArgumentOutOfRangeException(nameof(profile))
    };

    public static readonly NET_FW_PROFILE_TYPE2_[] Profiles = [NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_PRIVATE, NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_PUBLIC, NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_DOMAIN];
}
