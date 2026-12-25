using System;

namespace Tenhou.Server.Tests;

internal static class JsonToSqliteRunner
{
    public static int Main()
    {
        try
        {
            JsonToSqliteChecks.Run();
            Console.WriteLine("All checks passed.");
            return 0;
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
