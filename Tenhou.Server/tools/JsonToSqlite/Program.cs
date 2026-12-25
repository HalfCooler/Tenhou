using System;

namespace Tenhou.Server.Migration;

public static class Program
{
    public static int Main(string[] args)
    {
        try
        {
            return MigrationEngine.RunCli(args);
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }
}
