using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace Tenhou.Server.Infrastructure;

// Runtime entry for the online SQLite database. JsonStore remains available
// only to the offline importer. This type never writes user JSON directories.
public static class RuntimeStore
{
    public const string DatabaseFileName = "tenhou.sqlite";

    public static string DatabasePath(string dataDirectory) =>
        Path.Combine(Path.GetFullPath(dataDirectory), DatabaseFileName);

    public static SqliteStore Open(string dataDirectory)
    {
        string directory = Path.GetFullPath(dataDirectory);
        Directory.CreateDirectory(directory);
        string database = Path.Combine(directory, DatabaseFileName);
        string legacy = Path.Combine(directory, "state.json");
        if (!File.Exists(database) && File.Exists(legacy))
            throw new InvalidDataException("JSON data directory requires offline import before SQLite start");
        if (File.Exists(database) && new FileInfo(database).Length == 0)
            throw new InvalidDataException("Empty SQLite database");
        return SqliteStore.Open(database);
    }

    public static void WriteAtomic(string path, string value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temporary = path + ".tmp";
        byte[] bytes = Encoding.UTF8.GetBytes(value);
        using (FileStream file = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            file.Write(bytes);
            file.Flush(true);
        }
        File.Move(temporary, path, true);
    }

    public static string Sha256File(string path)
    {
        using FileStream stream = File.OpenRead(path);
        return Convert.ToHexStringLower(SHA256.HashData(stream));
    }
}
