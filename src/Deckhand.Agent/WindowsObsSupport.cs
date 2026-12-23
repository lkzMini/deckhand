using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Deckhand.Core.Obs;

namespace Deckhand.Agent;

/// <summary>DPAPI protection bound to the current Windows user.</summary>
internal sealed class DpapiSecretProtector : ISecretProtector
{
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("Deckhand.Agent.Secret.v1");

    public byte[] Protect(byte[] plaintext) =>
        ProtectedData.Protect(plaintext, Entropy, DataProtectionScope.CurrentUser);

    public byte[] Unprotect(byte[] protectedData) =>
        ProtectedData.Unprotect(protectedData, Entropy, DataProtectionScope.CurrentUser);
}

internal sealed class WindowsObsProcessProbe : IObsProcessProbe
{
    public bool IsRunning()
    {
        var processes = Process.GetProcessesByName("obs64");
        foreach (var process in processes)
        {
            process.Dispose();
        }

        return processes.Length > 0;
    }
}
