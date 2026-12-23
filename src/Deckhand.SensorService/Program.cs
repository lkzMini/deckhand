using System.Security.Principal;
using System.ServiceProcess;
using Deckhand.Core.Monitoring;

namespace Deckhand.SensorService;

/// <summary>
/// Elevated companion of the Deckhand agent. It only publishes temperatures that need administrator
/// rights. Its single argument, set by the administrator at installation, is the user who may read them.
/// </summary>
internal static class Program
{
    private const string UserSidOption = "--user-sid";

    private static int Main(string[] args)
    {
        SecurityIdentifier reader;
        try
        {
            if (args.Length != 2 || args[0] != UserSidOption)
            {
                throw new ArgumentException("Missing user.");
            }

            reader = new SecurityIdentifier(args[1]);
            if (!reader.IsAccountSid())
            {
                throw new ArgumentException("Groups are not accepted.");
            }
        }
        catch (ArgumentException)
        {
            Console.Error.WriteLine($"Usage: Deckhand.SensorService {UserSidOption} <SID of one user account>");
            Console.Error.WriteLine("This program runs as a Windows service. See README.md.");
            return 1;
        }

        ServiceBase.Run(new SensorWindowsService(reader));
        return 0;
    }
}

internal sealed class SensorWindowsService : ServiceBase
{
    private readonly SecurityIdentifier _reader;
    private readonly CancellationTokenSource _stopping = new();
    private readonly ElevatedSensorReader _sensors = new();
    private Task _server = Task.CompletedTask;

    public SensorWindowsService(SecurityIdentifier reader)
    {
        _reader = reader;
        ServiceName = "DeckhandSensors";
        CanStop = true;
        CanShutdown = true;
    }

    protected override void OnStart(string[] args)
    {
        var server = new SensorPipeServer(
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
            _reader,
            _sensors.Read);
        _server = Task.Run(async () =>
        {
            try
            {
                await server.RunAsync(_stopping.Token);
            }
            catch (Exception)
            {
                // Without its pipe the service is useless; exit so that Windows records the failure.
                Environment.Exit(1);
            }
        });
    }

    protected override void OnStop()
    {
        _stopping.Cancel();
        _server.Wait(TimeSpan.FromSeconds(5));
        _sensors.Dispose();
    }

    protected override void OnShutdown() => OnStop();
}
