using System.Net;
using System.Net.Sockets;
using Quaykeep.Core.Forwarding;
using Quaykeep.Core.Models;

namespace Quaykeep.Core.Firewall;

public enum FirewallPathEnd { Destination, Blocked, UnknownSource, UnknownDestination, AmbiguousForward, Loop, HopLimit }

public sealed record FirewallPathRule(int Position, FirewallRule Rule);

public sealed record FirewallPathHop(ServerEntry Server, IPAddress? Source, IPAddress Destination, int Port,
    FirewallStatus Status, HopKind Verdict, FirewallPathRule? DecidingRule, IReadOnlyList<FirewallPathRule> OverriddenAllows,
    PortForward? Forward);

public sealed record FirewallPathResult(IReadOnlyList<FirewallPathHop> Hops, FirewallPathEnd End, IPAddress Address, int Port);

/// <summary>Explains saved rules for a new TCP or UDP connection and follows the known Quaykeep forwards.</summary>
public static class FirewallPath
{
    public static FirewallPathResult Analyze(VaultData data, IPAddress source, IPAddress destination, string protocol, int port,
        Guid? destinationServerId = null, Func<ServerEntry, FirewallConfig?>? draft = null)
    {
        if (source.IsIPv4MappedToIPv6) source = source.MapToIPv4();
        if (destination.IsIPv4MappedToIPv6) destination = destination.MapToIPv4();
        if (source.AddressFamily != destination.AddressFamily) throw new ArgumentException(L.Get("FwPath.DifferentFamilies"));
        if (protocol is not ("tcp" or "udp")) throw new ArgumentException(L.Get("Fw.BadProtocol"));
        if (port is < 1 or > 65535) throw new ArgumentException(L.F("Fw.BadPort", port));

        var book = new AddressBook(data.Servers);
        IPAddress? sender = source;
        var server = data.Servers.FirstOrDefault(s => s.Id == destinationServerId) ?? book.Find(destination.ToString(), book.Find(source.ToString()));
        var visited = new HashSet<(Guid, IPAddress, int)>();
        var hops = new List<FirewallPathHop>();
        FirewallPathResult End(FirewallPathEnd reason) => new(hops, reason, destination, port);

        while (hops.Count < 16)
        {
            if (server == null) return End(FirewallPathEnd.UnknownDestination);
            if (!visited.Add((server.Id, destination, port))) return End(FirewallPathEnd.Loop);
            var config = FirewallSets.Effective(draft?.Invoke(server) ?? server.Firewall, data.FirewallPresets);
            var portText = port.ToString();
            var loopback = sender != null && IPAddress.IsLoopback(sender) && IPAddress.IsLoopback(destination);
            var verdict = loopback ? new HopVerdict(HopKind.Open, null) : FirewallCheck.Check(config, protocol, portText, sender);
            FirewallPathRule Rule(FirewallRule r) => new(config.Rules.IndexOf(r) + 1, r);
            var overridden = sender != null && verdict.Kind == HopKind.Blocked
                ? config.Rules.Where(r => r.Enabled && r.Action == FirewallAction.AllowOnly &&
                    FirewallCheck.Affects(r, protocol, portText) && FirewallCheck.ListsSource(r, sender)).Select(Rule).Take(4).ToList()
                : [];

            var candidates = (server.Facts?.Forwards ?? []).Where(f =>
                    (f.Protocol == protocol || f.Protocol == "all") && ForwardChains.AcceptsAddress(f, destination.ToString()) &&
                    (!loopback || f.IsRelay) &&
                    (f.ListenPort.Length == 0 || ForwardChains.Covers(f.ListenPort, portText))).Take(2).ToList();
            var forward = candidates is [var only] && only.Managed && string.IsNullOrEmpty(only.InInterface) ? only : null;
            hops.Add(new FirewallPathHop(server, sender, destination, port,
                FirewallRules.Status(config, server.Facts?.Firewall), verdict.Kind,
                verdict.Rule == null ? null : Rule(verdict.Rule), overridden, forward));
            if (verdict.Kind == HopKind.Blocked) return End(FirewallPathEnd.Blocked);
            if (verdict.Kind == HopKind.Unknown) return End(FirewallPathEnd.UnknownSource);
            if (candidates.Count == 0) return End(FirewallPathEnd.Destination);
            if (forward == null || !IPAddress.TryParse(forward.TargetIp, out var next))
                return End(FirewallPathEnd.AmbiguousForward);
            var nextPort = port;
            if (forward.TargetPort.Length > 0 && !int.TryParse(forward.TargetPort, out nextPort))
                return End(FirewallPathEnd.AmbiguousForward);

            sender = IPAddress.IsLoopback(next)
                ? (next.AddressFamily == AddressFamily.InterNetworkV6 ? IPAddress.IPv6Loopback : IPAddress.Loopback)
                : AddressBook.SourceToward(server, forward.TargetIp);
            server = IPAddress.IsLoopback(next) ? server : book.Find(next.ToString(), server);
            destination = next;
            port = nextPort;
        }
        return End(FirewallPathEnd.HopLimit);
    }
}
