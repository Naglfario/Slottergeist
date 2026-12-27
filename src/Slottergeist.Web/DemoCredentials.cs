using System.Security.Cryptography;
using System.Text;

namespace Slottergeist.DemoIntegration;

// Only the two demo processes know the master credentials. Each new connection gets its own pair.
internal static class DemoCredentials
{
    static string Derive(string master, string purpose, Guid companyId) =>
        Convert.ToHexString(HMACSHA256.HashData(Encoding.UTF8.GetBytes(master),
            Encoding.UTF8.GetBytes($"Slottergeist.Demo.v1/{purpose}/{companyId:N}")));

    public static string ApiKey(string master, Guid companyId) => Derive(master, "cancel", companyId);
    public static string Secret(string master, Guid companyId) => Derive(master, "webhook", companyId);
}
