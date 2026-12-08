using System.Net;
using Quaykeep.Core.Firewall;
using Quaykeep.Core.Models;

namespace Quaykeep.Tests;

public class FirewallPathTests
{
    private static FirewallRule Allow(string port, string source) =>
        new() { Action = FirewallAction.AllowOnly, Protocol = "udp", Ports = port, Sources = [source] };

    [Fact]
    public void Reports_a_port_drop_and_the_whole_server_allow_that_cannot_override_it()
    {
        var port = Allow("443", "0.0.0.0/0");
        var whole = Allow("", "2001:db8:1::/48");
        var config = new FirewallConfig { Rules = [whole, port] };
        var destination = new ServerEntry { Host = "2001:db8:2::1", Firewall = config };
        destination.Facts = new ServerFacts { Firewall = new FirewallState { Installed = true, Hash = FirewallRules.Hash(config) } };
        var data = new VaultData { Servers = [destination] };

        var blocked = FirewallPath.Analyze(data, IPAddress.Parse("2001:db8:1::7"), IPAddress.Parse(destination.Host), "udp", 443);
        Assert.Equal(FirewallPathEnd.Blocked, blocked.End);
        var hop = Assert.Single(blocked.Hops);
        Assert.Equal(FirewallStatus.Applied, hop.Status);
        Assert.Equal(port.Id, hop.DecidingRule!.Rule.Id);
        Assert.Equal(2, hop.DecidingRule.Position);
        Assert.Equal(whole.Id, Assert.Single(hop.OverriddenAllows).Rule.Id);
    }

    [Fact]
    public void Reordering_overlapping_port_lists_changes_the_verdict_and_reports_the_unapplied_change()
    {
        var ipv4 = Allow("440:445", "0.0.0.0/0");
        var ipv6 = Allow("443", "2001:db8:1::1");
        var config = new FirewallConfig { Rules = [ipv4, ipv6] };
        var server = new ServerEntry { Host = "2001:db8:2::1", Firewall = config };
        server.Facts = new ServerFacts { Firewall = new FirewallState { Installed = true, Hash = FirewallRules.Hash(config) } };
        var data = new VaultData { Servers = [server] };
        var source = IPAddress.Parse("2001:db8:1::1");
        var destination = IPAddress.Parse(server.Host);
        Assert.Equal(FirewallPathEnd.Blocked, FirewallPath.Analyze(data, source, destination, "udp", 443).End);

        (config.Rules[0], config.Rules[1]) = (config.Rules[1], config.Rules[0]);
        var allowed = FirewallPath.Analyze(data, source, destination, "udp", 443);
        Assert.Equal(FirewallPathEnd.Destination, allowed.End);
        var hop = Assert.Single(allowed.Hops);
        Assert.Equal(FirewallStatus.Changed, hop.Status);
        Assert.Equal(ipv6.Id, hop.DecidingRule!.Rule.Id);
    }

    [Fact]
    public void Follows_a_cross_family_forward_and_checks_the_next_hop_using_outbound_ipv6()
    {
        var relay = new ServerEntry
        {
            Host = "192.0.2.1",
            AutoDetectPublicIps = false,
            ManualPublicIpv6 = "2001:db8:1::7",
            Facts = new ServerFacts
            {
                Forwards = [new PortForward
                {
                    RelayId = "test", Protocol = "udp", ListenIp = "0.0.0.0", ListenPort = "443",
                    TargetIp = "2001:db8:2::1", TargetPort = "8443",
                }],
            },
        };
        var destination = new ServerEntry { Host = "2001:db8:2::1", Firewall = new FirewallConfig { Rules = [Allow("8443", "2001:db8:1::8")] } };
        var route = FirewallPath.Analyze(new VaultData { Servers = [relay, destination] },
            IPAddress.Parse("198.51.100.5"), IPAddress.Parse(relay.Host), "udp", 443);
        Assert.Equal(FirewallPathEnd.Blocked, route.End);
        Assert.Equal(2, route.Hops.Count);
        Assert.Equal(destination.Id, route.Hops[1].Server.Id);
        Assert.Equal(IPAddress.Parse("2001:db8:1::7"), route.Hops[1].Source);
        Assert.Equal(8443, route.Hops[1].Port);
    }
}
