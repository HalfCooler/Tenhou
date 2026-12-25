using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;

namespace Tenhou.Server.Infrastructure;

public static class SqliteSchema
{
    public const int CurrentVersion = 2;
    public const string InitFileName = "001_init.sql";
    public const string RuntimeFileName = "002_runtime.sql";

    public static IReadOnlyList<SqliteMigration> Migrations { get; } =
    [
        new SqliteMigration(1, "001_init", LoadSql(InitFileName)),
        new SqliteMigration(2, "002_runtime", LoadSql(RuntimeFileName))
    ];

    public static string LoadSql(string fileName)
    {
        Assembly assembly = typeof(SqliteSchema).Assembly;
        string resource = "Tenhou.Server.Migrations." + fileName;
        using Stream? stream = assembly.GetManifestResourceStream(resource);
        if (stream is not null)
        {
            using StreamReader reader = new(stream);
            return reader.ReadToEnd();
        }
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "migrations", "sqlite", fileName),
            Path.Combine(AppContext.BaseDirectory, fileName)
        ];
        foreach (string path in candidates)
            if (File.Exists(path)) return File.ReadAllText(path);
        throw new InvalidDataException("Missing SQLite migration script: " + fileName);
    }
}
