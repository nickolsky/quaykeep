using System.Net;
using Avalonia.Interactivity;
using Quaykeep.Core.Firewall;
using Quaykeep.Core.Forwarding;
using Quaykeep.Core.Models;
using Quaykeep.Core.Storage;

namespace Quaykeep.Views;

public partial class FirewallPathWindow : DialogWindow
{
    private readonly VaultService _vault;
    private readonly FirewallConfig? _draft;
    private readonly IReadOnlySet<Guid> _draftTargets;

    public FirewallPathWindow(VaultService vault, Guid? initialServer, FirewallRule? initialRule,
        FirewallConfig? draft, IReadOnlySet<Guid> draftTargets)
    {
        InitializeComponent();
        _vault = vault;
        _draft = draft;
        _draftTargets = draftTargets;
        var choices = vault.Read(d => d.Servers.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)
            .SelectMany(s => ForwardAddresses.Targets(s).Where(a => IPAddress.TryParse(a.Address, out _))
                .Select(a => ForwardTargetChoice.From(s, a, includeName: true))).ToList());
        SourceBox.ItemsSource = DestinationBox.ItemsSource = choices;
        if (initialServer != null)
            DestinationBox.SelectedItem = choices.FirstOrDefault(c => c.ServerId == initialServer);
        if (initialRule != null)
        {
            if (initialRule.Protocol == "udp") ProtocolBox.SelectedIndex = 1;
            var port = FirewallRules.NormalizePorts(initialRule.Ports);
            if (int.TryParse(port, out _)) PortBox.Text = port;
        }
        Opened += (_, _) => SourceBox.Focus();
    }

    private void OnAnalyze(object? sender, RoutedEventArgs e)
    {
        var from = (SourceBox.Text ?? "").Trim().Trim('[', ']');
        var to = (DestinationBox.Text ?? "").Trim().Trim('[', ']');
        if (!IPAddress.TryParse(from, out var source) || !IPAddress.TryParse(to, out var destination))
        {
            Report.Text = L.Get("FwPath.BadAddresses");
            return;
        }
        if (!int.TryParse(PortBox.Text, out var port) || port is < 1 or > 65535)
        {
            Report.Text = L.F("Fw.BadPort", PortBox.Text ?? "");
            return;
        }
        var protocol = ProtocolBox.SelectedIndex == 1 ? "udp" : "tcp";
        var serverId = DestinationBox.SelectedItem is ForwardTargetChoice option &&
            IPAddress.TryParse(option.Address, out var address) && address.Equals(destination) ? option.ServerId : null;
        try
        {
            var result = _vault.Read(d => FirewallPath.Analyze(d, source, destination, protocol, port, serverId,
                s => _draftTargets.Contains(s.Id) ? _draft : null));
            Report.Text = Format(result, protocol);
            Report.CaretIndex = 0;
        }
        catch (ArgumentException ex)
        {
            Report.Text = ex.Message;
        }
        catch (VaultLockedException ex)
        {
            Report.Text = ex.Message;
        }
    }

    private static string Format(FirewallPathResult result, string protocol)
    {
        var lines = new List<string> { result.End switch
        {
            FirewallPathEnd.Destination => L.Get("FwPath.Pass"),
            FirewallPathEnd.Blocked => L.F("FwPath.Stop", result.Hops[^1].Server.Name),
            FirewallPathEnd.UnknownSource => L.Get("FwPath.SourceUnknownVerdict"),
            FirewallPathEnd.UnknownDestination => L.F("FwPath.UnknownDestination", result.Address),
            FirewallPathEnd.AmbiguousForward => L.Get("FwPath.AmbiguousForward"),
            FirewallPathEnd.Loop => L.Get("FwPath.Loop"),
            _ => L.Get("FwPath.HopLimit"),
        } };
        for (var i = 0; i < result.Hops.Count; i++)
        {
            var hop = result.Hops[i];
            lines.Add("");
            var endpoint = PortForward.Endpoint(hop.Destination.ToString(), hop.Port.ToString());
            var source = hop.Source?.ToString() ?? L.Get("FwPath.SourceUnknown");
            lines.Add($"{hop.Server.Name}  ·  {protocol.ToUpperInvariant()} {endpoint}");
            lines.Add(L.F(i == 0 ? "FwPath.SeenSource" : "FwPath.EstimatedSource", source));
            lines.Add(L.F("FwPath.Snapshot", FirewallRules.StatusText(hop.Status)));
            if (hop.DecidingRule is { } decisive)
            {
                lines.Add(Describe(decisive));
                if (hop.Verdict != HopKind.Unknown) lines.Add(L.Get(hop.Verdict switch
                {
                    HopKind.Allowed => "FwPath.SourceListed",
                    _ when decisive.Rule.Action == FirewallAction.Block => "FwPath.SourceBlocked",
                    _ when decisive.Rule.WholeServer => "FwPath.ServerSourceMissing",
                    _ => "FwPath.PortSourceMissing",
                }));
            }
            else lines.Add(L.Get("FwPath.OpenHop"));
            if (hop.OverriddenAllows.Count > 0)
            {
                lines.Add(L.Get("FwPath.Overridden"));
                lines.AddRange(hop.OverriddenAllows.Select(Describe));
            }
            if (hop.Verdict is HopKind.Allowed or HopKind.Open && hop.Forward is { } forward)
                lines.Add(L.F("FwPath.Forward", PortForward.Endpoint(forward.TargetIp, forward.EffectiveTargetPort)));
        }
        return string.Join("\n", lines);
    }

    private static string Describe(FirewallPathRule rule)
    {
        var text = L.F("FwPath.Rule", rule.Position, FirewallRules.Describe(rule.Rule));
        return string.IsNullOrWhiteSpace(rule.Rule.Comment) ? text : $"{text} ({rule.Rule.Comment})";
    }
}
