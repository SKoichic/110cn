using System.Security.Cryptography;

namespace Serve100.Host;

/// <summary>Local ticket key for the SQLite standalone launcher. Not a cloud gateway secret.</summary>
internal static class StandaloneNativeTicket
{
    public const string FileName = "standalone-ticket.key";

    public static byte[] LoadOrCreate(string root)
    {
        string path = Path.Combine(root, "config", FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            string created = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            File.WriteAllText(path, created);
        }
        return CloudTunnelTicket.ReadKey(File.ReadAllText(path).Trim());
    }
}
