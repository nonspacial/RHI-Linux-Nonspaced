using System.IO.Compression;
using System.Text.Json.Nodes;
using RHI.Platform.Linux.Backup;

namespace RHI.Core.Tests;

/// <summary>
/// Council r2 (Astra 10): manifests a backup's own reader must refuse as damaged (a game that's null, a game without its
/// key, components or settings files, a component without its id), put into a real backup in place of its own manifest.
/// </summary>
internal static class DamagedManifest
{
    private const string Game = """{"Name":"G","Store":"Steam","Key":"steam:1","InstallPath":"","Components":[{"Id":"ReShade"}],"ConfigFiles":[],"ConfigFolder":"games/0"}""";

    public static TheoryData<string> Shapes => new()
    {
        "null-game", "null-components", "null-key", "null-name", "null-store", "null-config-files", "null-config-folder", "null-component", "null-component-id",
    };

    private static JsonNode GamesFor(string shape)
    {
        var game = JsonNode.Parse(Game)!.AsObject();
        switch (shape)
        {
            case "null-game": return new JsonArray(null, game);
            case "null-components": game["Components"] = null; break;
            case "null-key": game["Key"] = null; break;
            case "null-name": game["Name"] = null; break;
            case "null-store": game["Store"] = null; break;
            case "null-config-files": game["ConfigFiles"] = null; break;
            case "null-config-folder": game["ConfigFolder"] = null; break;
            case "null-component": game["Components"] = new JsonArray((JsonNode?)null); break;
            case "null-component-id": game["Components"]![0]!["Id"] = null; break;
            default: throw new ArgumentException(shape);
        }
        return new JsonArray(game);
    }

    /// <summary>Replaces <paramref name="zip"/>'s manifest with its own, its games list put in <paramref name="shape"/>.</summary>
    public static void Apply(string zip, string shape)
    {
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Update);
        var entry = archive.GetEntry(BackupArchive.ManifestEntry)!;
        JsonObject manifest;
        using (var reader = new StreamReader(entry.Open())) manifest = JsonNode.Parse(reader.ReadToEnd())!.AsObject();
        manifest["Games"] = GamesFor(shape);
        entry.Delete();
        using var writer = new StreamWriter(archive.CreateEntry(BackupArchive.ManifestEntry).Open());
        writer.Write(manifest.ToJsonString());
    }
}
