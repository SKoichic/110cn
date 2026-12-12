using Microsoft.Extensions.Configuration;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>Standalone local-account storage. Cloud and direct admission keep MySQL.</summary>
internal sealed record SqliteRuntimeConfiguration(string DatabasePath, Guid DatabaseId)
{
    internal static readonly Guid StandaloneDatabaseId = Guid.Parse("6b9c0e3a-5c1f-4a72-9d3e-2f8a7c1b0d44");

    public static bool IsEnabled(IConfiguration settings)
        => string.Equals(settings["Storage:Provider"], "Sqlite", StringComparison.OrdinalIgnoreCase);

    public static SqliteRuntimeConfiguration Load(IConfiguration settings, string root)
    {
        if (!IsEnabled(settings))
            throw new InvalidOperationException("Set Storage:Provider to Sqlite.");
        if (settings["Storage:Database"] is not null || settings["Storage:TestDatabase"] is not null)
            throw new InvalidOperationException("SQLite storage uses Storage:Sqlite:Path, not the legacy Storage:Database keys.");
        string relative = settings["Storage:Sqlite:Path"] ?? "saves/standalone.sqlite";
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative))
            throw new InvalidOperationException("Storage:Sqlite:Path must be a relative path under the server root.");
        string path = Path.GetFullPath(relative, root);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string owned = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(owned, comparison))
            throw new InvalidOperationException("Storage:Sqlite:Path must stay under the server root.");
        Guid databaseId = StandaloneDatabaseId;
        if (!string.IsNullOrWhiteSpace(settings["Storage:Sqlite:DatabaseId"]) &&
            (!Guid.TryParseExact(settings["Storage:Sqlite:DatabaseId"], "D", out databaseId) || databaseId == Guid.Empty))
            throw new InvalidOperationException("Storage:Sqlite:DatabaseId must be a non-empty GUID.");
        return new(path, databaseId);
    }

    public static void RequireStandalone(bool cloudEnabled, bool directEnabled, LocalEntryOptions gameplay,
        TestModuleOptions testModules, bool storageProof, bool activationMarker)
    {
        if (!gameplay.LocalAccountEnabled)
            throw new InvalidOperationException("SQLite standalone storage requires local account admission.");
        if (cloudEnabled || directEnabled)
            throw new InvalidOperationException("Cloud and direct admission require MySQL storage.");
        if (testModules.CounterEnabled || testModules.SharedBoundaryEnabled)
            throw new InvalidOperationException("SQLite standalone storage does not host MySQL test modules.");
        if (storageProof || activationMarker)
            throw new InvalidOperationException("SQLite standalone storage does not accept MySQL first-writer proofs.");
    }
}
