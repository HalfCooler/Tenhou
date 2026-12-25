using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Tenhou.Server.Application;
using Tenhou.Server.Infrastructure;
using Tenhou.Server.Protocol;
using Tenhou.Server.Rules;
using Tenhou.Server.Rules.Riichi;
using Tenhou.Server.Rules.Sichuan;
using Tenhou.Server.Rules.Guobiao;

namespace Tenhou.Server;

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            string config = Path.Combine(AppContext.BaseDirectory, "server.json");
            string? webIp = null;
            bool stop = false;
            for (int i = 0; i < args.Length; ++i)
            {
                if (args[i] == "--config" && i + 1 < args.Length) config = args[++i];
                else if (args[i] == "--web-ip" && i + 1 < args.Length) webIp = args[++i];
                else if (args[i] == "--stop") stop = true;
                else throw new ArgumentException("Usage: Tenhou.Server [--config server.json] [--web-ip IPv4] [--stop]");
            }
            ServerSettings settings = ServerSettings.Load(config);
            if (stop) { await ControlEndpoint.StopAsync(settings); Console.WriteLine("Shutdown requested."); return 0; }
            if (webIp is not null)
            {
                if (!System.Net.IPAddress.TryParse(webIp, out var address) ||
                    address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork ||
                    address.Equals(System.Net.IPAddress.Any) || settings.WebUrl is null)
                    throw new ArgumentException("Specify a local IPv4 address and configure webUrl");
                var uri = new UriBuilder(settings.WebUrl) { Host = address.ToString() };
                settings = settings with { WebUrl = uri.Uri.GetLeftPart(UriPartial.Authority) };
                Console.WriteLine($"Open {settings.WebUrl}/4/ on the host and phones");
            }
            RuleRegistry rules = new(); rules.Register(new RiichiRuleSet()); rules.Register(new SichuanRuleSet()); rules.Register(new GuobiaoRuleSet());
            PresentationRegistry presentations = new(); presentations.Register("riichi-v1", values => new RiichiPresentation(values));
            presentations.Register("mahjong-v1", values => new VariantPresentation(values));
            using SqliteStore store = RuntimeStore.Open(settings.DataDirectory);
            Platform platform = new(settings, store, rules, presentations);
            using CancellationTokenSource shutdown = new();
            ConsoleCancelEventHandler cancel = (_, e) => { e.Cancel = true; shutdown.Cancel(); };
            Console.CancelKeyPress += cancel;
            using PosixSignalRegistration? termination = OperatingSystem.IsWindows() ? null : PosixSignalRegistration.Create(PosixSignal.SIGTERM,
                context => { context.Cancel = true; shutdown.Cancel(); });
            List<Task> services = [ControlEndpoint.ListenAsync(settings, shutdown)];
            var host = new TcpHost(settings, platform);
            services.Add(host.RunAsync(shutdown.Token));
            if (settings.WebUrl is string url && (settings.HttpEnabled || settings.WebSocketEnabled))
                services.Add(Web.ResourceHost.RunAsync(host, url, settings.HttpEnabled, settings.WebSocketEnabled, shutdown.Token));
            try
            {
                Task completed = await Task.WhenAny(services); await completed;
            }
            finally
            {
                await shutdown.CancelAsync();
                Console.CancelKeyPress -= cancel;
                await Task.WhenAll(services);
            }
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine("Tenhou server failed: " + error.Message); return 1; }
    }
}
