using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Deckhand.Core.Apps;
using Deckhand.Core.Control;
using Deckhand.Core.Monitoring;
using Deckhand.Core.Network;
using Microsoft.Win32;

namespace Deckhand.Agent;

/// <summary>
/// The Windows side of the Deckhand window. Firewall and network settings are only read, never changed.
/// </summary>
internal sealed class WindowsControlPlatform(AppIconService icons, Action restart) : IControlPlatform
{
    private const int InboundDirection = 1;
    private const int BlockAction = 0;
    private const int TcpProtocol = 6;
    private const int AnyProtocol = 256;
    private const int PublicCategory = 0;

    public string ExecutablePath => Environment.ProcessPath!;

    public string? ServerError { get; set; }

    public FirewallState GetFirewallState(int port)
    {
        try
        {
            var type = Type.GetTypeFromProgID("HNetCfg.FwPolicy2");
            if (type is null)
            {
                return FirewallState.Unknown;
            }

            dynamic policy = Activator.CreateInstance(type)!;
            int current = policy.CurrentProfileTypes;
            var enabled = new[] { 1, 2, 4 }.Any(profile =>
                (current & profile) != 0 && (bool)policy.FirewallEnabled[profile]);
            if (!enabled)
            {
                return FirewallState.Allowed;
            }

            var allowed = false;
            foreach (dynamic rule in policy.Rules)
            {
                if ((int)rule.Direction != InboundDirection || !(bool)rule.Enabled
                    || ((int)rule.Profiles & current) == 0
                    || (int)rule.Protocol is not (TcpProtocol or AnyProtocol))
                {
                    continue;
                }

                string? program = rule.ApplicationName;
                string? ports = (int)rule.Protocol == TcpProtocol ? rule.LocalPorts : null;
                var sameProgram = program is not null && string.Equals(
                    Environment.ExpandEnvironmentVariables(program),
                    ExecutablePath,
                    StringComparison.OrdinalIgnoreCase);
                // A rule for another program says nothing about Deckhand.
                var samePort = program is null && string.IsNullOrEmpty((string?)rule.serviceName)
                    && (ports?.Split(',').Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture)) ?? false);
                if (!sameProgram && !samePort)
                {
                    continue;
                }

                if ((int)rule.Action == BlockAction)
                {
                    return FirewallState.Blocked;
                }

                allowed |= !sameProgram || ports is null or "*"
                    || ports.Split(',').Contains(port.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }

            return allowed ? FirewallState.Allowed : FirewallState.NoRule;
        }
        catch (Exception)
        {
            // Windows COM APIs fail in many ways, and a status check must never take the agent down.
            return FirewallState.Unknown;
        }
    }

    /// <summary>The category of the networks that reach a gateway; virtual adapters are ignored.</summary>
    public NetworkProfileState GetNetworkProfile()
    {
        try
        {
            var adapters = NetworkInterface.GetAllNetworkInterfaces()
                .Where(adapter => adapter.OperationalStatus == OperationalStatus.Up
                    && adapter.GetIPProperties().GatewayAddresses.Any(gateway =>
                        gateway.Address.AddressFamily == AddressFamily.InterNetwork))
                .Select(adapter => Guid.Parse(adapter.Id))
                .ToHashSet();
            var type = Type.GetTypeFromCLSID(new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B"));
            dynamic manager = Activator.CreateInstance(type!)!;
            var categories = new List<int>();
            foreach (dynamic connection in manager.GetNetworkConnections())
            {
                // A GUID does not survive the late-bound call, so this one goes through the interface.
                if (adapters.Contains(((INetworkConnection)(object)connection).GetAdapterId()))
                {
                    categories.Add((int)connection.GetNetwork().GetCategory());
                }
            }

            return categories.Count == 0 ? NetworkProfileState.Unknown
                : categories.Contains(PublicCategory) ? NetworkProfileState.Public
                : NetworkProfileState.Private;
        }
        catch (Exception)
        {
            // Windows COM APIs fail in many ways, and a status check must never take the agent down.
            return NetworkProfileState.Unknown;
        }
    }

    public async Task<SensorState> GetSensorStateAsync(CancellationToken cancellationToken)
    {
        if (await new SensorPipeClient().ReadAsync(cancellationToken).ConfigureAwait(false) is { } snapshot)
        {
            return snapshot.DriverInstalled ? SensorState.Connected : SensorState.DriverMissing;
        }

        using var service = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services\DeckhandSensors");
        return service is null ? SensorState.NotInstalled : SensorState.Stopped;
    }

    public IReadOnlyList<string> GetAddresses(int port) =>
        NetworkAddresses.GetLanEndpoints(port).Select(endpoint => endpoint.Url).ToList();

    public IReadOnlyList<InstalledApp> ScanApps() => InstalledAppScanner.Scan();

    public AppDefinition? ResolveFile(string path) => InstalledAppScanner.Resolve(path);

    public byte[]? GetIconPng(AppDefinition app) => icons.Get(app)?.Png;

    public string ImportIcon(string path) => icons.Import(path);

    public bool GetStartWithWindows() => StartupRegistration.IsEnabled();

    public void SetStartWithWindows(bool enabled) => StartupRegistration.SetEnabled(enabled);

    public void Restart() => restart();

    [ComImport]
    [Guid("DCB00005-570F-4A9B-8D69-199FDBA5723B")]
    [InterfaceType(ComInterfaceType.InterfaceIsDual)]
    private interface INetworkConnection
    {
        [return: MarshalAs(UnmanagedType.IDispatch)]
        object GetNetwork();

        bool IsConnectedToInternet { [return: MarshalAs(UnmanagedType.VariantBool)] get; }

        bool IsConnected { [return: MarshalAs(UnmanagedType.VariantBool)] get; }

        int GetConnectivity();

        Guid GetConnectionId();

        Guid GetAdapterId();
    }
}
