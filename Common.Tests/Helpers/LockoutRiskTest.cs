using NetFwTypeLib;

using NUnit.Framework;

using Wokhan.WindowsFirewallNotifier.Common.Net.WFP.Lockout;
using Wokhan.WindowsFirewallNotifier.Console.Tests.NUnit;

namespace Wokhan.WindowsFirewallNotifier.Common.Helpers;

//
// Tests the pure logic of the lockout guard (no firewall access).
//
public class LockoutRiskTest : NUnitTestBase
{
    private static readonly AtRiskProgram RemoteDesktop = new(@"C:\Windows\System32\svchost.exe", "TermService", null, null, true, 3389, ["192.0.2.10:50000"]);

    [Test]
    public void TestNoAdditionalBlockingIsNeverRisky()
    {
        var risk = new LockoutRisk(false, false, true, new VirtualMachineInfo("Hyper-V", false), [RemoteDesktop]);
        Assert.That(risk.IsRisky, Is.False);
    }

    [Test]
    public void TestAdditionalBlockingWithoutReasonIsNotRisky()
    {
        Assert.That(new LockoutRisk(true, true, false, null, []).IsRisky, Is.False);
    }

    [Test]
    public void TestAdditionalBlockingWithAnyReasonIsRisky()
    {
        Assert.That(new LockoutRisk(false, true, true, null, []).IsRisky, Is.True);
        Assert.That(new LockoutRisk(false, true, false, new VirtualMachineInfo("Microsoft Azure", true), []).IsRisky, Is.True);
        Assert.That(new LockoutRisk(true, false, false, null, [RemoteDesktop]).IsRisky, Is.True);
    }

    [Test]
    public void TestDisabledProfileDoesNotBlock()
    {
        var policy = new ProfilePolicy(Enabled: false, BlockInbound: true, BlockOutbound: true, NotificationsDisabled: false);
        Assert.That(policy.EffectivelyBlocksInbound, Is.False);
        Assert.That(policy.EffectivelyBlocksOutbound, Is.False);
    }

    [Test]
    public void TestSnapshotIndexer()
    {
        var privatePolicy = new ProfilePolicy(true, true, true, false);
        var publicPolicy = new ProfilePolicy(true, true, false, false);
        var domainPolicy = new ProfilePolicy(false, false, false, true);
        var snapshot = new FirewallPolicySnapshot(privatePolicy, publicPolicy, domainPolicy);

        Assert.That(snapshot[NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_PRIVATE], Is.SameAs(privatePolicy));
        Assert.That(snapshot[NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_PUBLIC], Is.SameAs(publicPolicy));
        Assert.That(snapshot[NET_FW_PROFILE_TYPE2_.NET_FW_PROFILE2_DOMAIN], Is.SameAs(domainPolicy));
    }

    [Test]
    public void TestDisplayName()
    {
        Assert.That(RemoteDesktop.DisplayName, Is.EqualTo("svchost.exe (TermService)"));
        Assert.That((RemoteDesktop with { Path = @"C:\Program Files\TeamViewer\TeamViewer.exe", ServiceName = null }).DisplayName, Is.EqualTo("TeamViewer.exe"));
    }
}
