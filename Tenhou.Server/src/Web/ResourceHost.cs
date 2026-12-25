using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.AspNetCore.StaticFiles;

namespace Tenhou.Server.Web;

internal static class ResourceHost
{
    public static async Task RunAsync(Protocol.TcpHost host, string url, bool http, bool webSocket, CancellationToken shutdown)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.WebHost.UseUrls(url);
        await using var app = builder.Build();
        var root = Path.Combine(AppContext.BaseDirectory, "wwwroot");
        if (http)
        {
            app.MapGet("/", () => Results.Redirect("/4/"));
            app.MapGet("/play/", () => Results.Redirect("/4/"));
        }
        if (webSocket)
        {
            app.UseWebSockets();
            app.MapGet("/4/game", async (HttpContext context) =>
            {
                if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
                if (context.Request.Headers.Origin.ToString() != $"{context.Request.Scheme}://{context.Request.Host}")
                { context.Response.StatusCode = 403; return; }
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                await host.AttachAsync(socket, app.Lifetime.ApplicationStopping);
            });
        }
        if (File.Exists(Path.Combine(root, "snapshot", "1141.js"))) MapDesktop(app, root, http, webSocket);
        else if (http)
        {
            app.Logger.LogWarning("Desktop 4K 1141 snapshot missing from {Root}", root);
            app.MapGet("/4/", () => Results.Text("缺少 Desktop 4K 1141 快照，请按 docs/Tenhou.Server/WEB.md 准备资源后重新发布。", statusCode: 503));
        }
        await app.StartAsync(shutdown);
        await app.WaitForShutdownAsync(shutdown);
    }

    private static void MapDesktop(WebApplication app, string root, bool http, bool webSocket)
    {
        var snapshot = Path.Combine(root, "snapshot");
        var assets = Path.Combine(root, "assets");
        var resources = new Dictionary<string, (string Path, long Size)>();
        var widths = new List<int>();
        for (int w = 800; w <= 2640; w += 20)
        {
            int h = w * 3 / 4;
            var group = new[] { ("2", "obj1", "packs"), ("3", "sdw0", "shadows"), ("9", "obj0", "packs") };
            var files = group.Select(x => (
                Key: $"{x.Item1}/_{x.Item2}_{w:D5}x{h:D5}",
                File: new FileInfo(Path.Combine(assets, x.Item3, $"_{x.Item2}_{w}x{h}.dat")))).ToArray();
            if (!files.All(x => x.File.Exists && x.File.Length > 0)) continue;
            widths.Add(w);
            foreach (var item in files)
                resources.Add(item.Key, (item.File.FullName, item.File.Length));
        }
        if (widths.Count == 0) throw new InvalidOperationException($"No complete resource sets under {assets}");
        app.Logger.LogInformation("Available resource widths: {Widths}", string.Join(", ", widths));

        const string common = "0/_res0_01440x01080";
        var res = Path.Combine(assets, "packs", "_res2.dat");
        using (var gzip = new GZipStream(File.OpenRead(res), CompressionMode.Decompress))
        using (var buffer = new MemoryStream())
        {
            gzip.CopyTo(buffer);
            resources.Add(common, (res, buffer.Length));
        }

        string ReplaceChecked(string source, string original, string replacement)
        {
            if (!source.Contains(original, StringComparison.Ordinal))
                throw new InvalidDataException($"Desktop 4K 1141 marker missing: {original}");
            return source.Replace(original, replacement, StringComparison.Ordinal);
        }

        if (http)
        {
            var html = File.ReadAllText(Path.Combine(snapshot, "index.html"));
            html = ReplaceChecked(html, "//cdn.tenhou.net/", "/");
            html = ReplaceChecked(html, """if (location.protocol=="http:") location.replace(location.href.replace(/http:/, "https:"));""", "");
            var js = File.ReadAllText(Path.Combine(snapshot, "1141.js"));
            js = ReplaceChecked(js, "https://cdn.tenhou.net/", "/");
            js = ReplaceChecked(js, "https://tenhou.net/4/err.cgi", "/4/err.cgi");
            // Game frames use same-origin /4/game. Remaining official socket is the resource stream /ws.
            js = ReplaceChecked(js, """g=ua(new WebSocket("wss://b-wk.mjv.jp"),""", """g=ua(new WebSocket((location.protocol==="https:"?"wss://":"ws://")+location.host+"/4/game"),""");
            js = ReplaceChecked(js, "\"wss://b-wk.mjv.jp\"", """(location.protocol==="https:"?"wss://":"ws://")+location.host+"/ws" """);
            // Preserve the original display rectangle. Only the backing canvas and its packs use a supported size.
            js = ReplaceChecked(js, "var h=b/k,a=", $$"""
                var originalWidth=k;
                k=[{{string.Join(",", widths)}}].find(function(width){return width>=k})||{{widths[^1]}};
                m=k*3/4;
                var h=b/k,a=
                """);

            js = ReplaceChecked(js, "Ha.style.fontSize=k/cb/50", "Ha.style.fontSize=Math.min(originalWidth,b)/cb/50");
            // A later animation callback can remove the sprite after Tb has batched its offset.
            js = ReplaceChecked(js, "b=b[5]||n.ra;", "b=b[5]||n.ra;if(!n.c)continue;");
            js = ReplaceChecked(js, "Nb.REINIT=Nb.INIT;", "Nb.REINIT=Nb.INIT;");
            // 1141 sends raw <Z/> but has no inbound Z handler. Current server echoes Z.
            js = ReplaceChecked(js, "Nb.KANSEN=Nb.SAIKAI=Nb.TAIKYOKU;", "Nb.KANSEN=Nb.SAIKAI=Nb.TAIKYOKU;Nb.Z=function(){return 1};");
            // The LAN sanma engine reserves eight replacement tiles, four more than 1141.
            js = ReplaceChecked(js, "122-e[0]-Mb.Ob", "122-e[0]-Mb.Ob-(U.a==1&&(U.I&t.l)?4:0)");
            // Match the resize handler when the view is smaller than the selected pack.
            js = ReplaceChecked(js, """var p="TAIKYOKU"==h.tag""",
                """a.parentNode.style.transform="scale("+(T.la.offsetWidth/a.parentNode.offsetWidth)+")";var p="TAIKYOKU"==h.tag""");
            js = ReplaceChecked(js, "https://tenhou.net/0/wg/", "/4/wg/");
            app.MapGet("/4/wg/{id}.js", () => Results.Text("wg([]);", "text/javascript"));
            app.MapGet("/favicon.ico", () => Results.NoContent());
            app.MapGet("/4/", () => Results.Text(html, "text/html"));
            app.MapGet("/4/latest.js", () => Results.Text(js, "text/javascript"));
            // No local event ad catalog. Use the client's built-in no-event branch.
            app.MapGet("/ads/eventinfo.js", () => Results.Text("var info='';", "text/javascript"));
            var mime = new FileExtensionContentTypeProvider();
            foreach (var path in new[] {
                "4/inflate_min.js", "3/res/img/bglogow_0921x0651.png",
                "4/res/img/bg_lobby0.png", "4/res/img/bg_lobby1.png", "4/res/img/bg_lobby2.png",
                "4/res/img/1/_bg9_1024x0768_080000.png", "4/res/img/3/_bg0_1024x0768_000100100.jpg",
                "4/res/lang/string20220614_en.json", "4/res/lang/string20220614_ja.json", "4/res/lang/string20220614_zh.json",
                "3/res/font/icons_20200502.ttf", "3/res/font/cwTeXQKaiT-Medium_20200430.ttf" })
            {
                var file = Path.Combine(snapshot, Path.GetFileName(path));
                if (!File.Exists(file)) throw new FileNotFoundException("Missing snapshot file", file);
                mime.TryGetContentType(file, out var contentType);
                app.MapGet("/" + path, () => Results.File(file, contentType));
            }

            app.MapGet("/4/res/{group}/{name}.dat", (HttpContext context, string group, string name) =>
            {
                var key = group + "/" + name;
                if (!resources.TryGetValue(key, out var entry)) return Results.NotFound();
                if (key == common) context.Response.Headers.ContentEncoding = "gzip";
                return Results.File(entry.Path, "application/octet-stream");
            });
        }
        if (webSocket)
        {
            app.MapGet("/ws", async (HttpContext context) =>
            {
                if (!context.WebSockets.IsWebSocketRequest) { context.Response.StatusCode = 400; return; }
                using var socket = await context.WebSockets.AcceptWebSocketAsync();
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(context.RequestAborted, app.Lifetime.ApplicationStopping);
                var token = linked.Token;
                var buffer = new byte[2048];
                try
                {
                    while (socket.State == WebSocketState.Open)
                    {
                        int length = 0;
                        ValueWebSocketReceiveResult frame;
                        do
                        {
                            frame = await socket.ReceiveAsync(buffer.AsMemory(length), token);
                            if (frame.MessageType == WebSocketMessageType.Close)
                            {
                                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, token);
                                return;
                            }
                            length += frame.Count;
                            if (frame.MessageType != WebSocketMessageType.Text || length == buffer.Length)
                            {
                                await socket.CloseOutputAsync(WebSocketCloseStatus.InvalidMessageType, "Expected a short text GET", token);
                                return;
                            }
                        } while (!frame.EndOfMessage);

                        var text = Encoding.UTF8.GetString(buffer, 0, length);
                        XElement? request = null;
                        if (text.StartsWith("<GET ", StringComparison.Ordinal))
                        {
                            try { request = XElement.Parse(text); }
                            catch (System.Xml.XmlException) { }
                        }
                        var name = (string?)request?.Attribute("file");
                        if (request?.Name != "GET" || name is null || !name.EndsWith(".ini", StringComparison.Ordinal)
                            || !resources.TryGetValue(name[..^4], out var entry))
                        {
                            await socket.CloseOutputAsync(WebSocketCloseStatus.PolicyViolation, "Only known resource GETs are supported", token);
                            return;
                        }
                        var content = Convert.ToBase64String(Encoding.ASCII.GetBytes($"local\nn={entry.Size}\n"));
                        var reply = JsonSerializer.SerializeToUtf8Bytes(new { tag = "FILE", name, content });
                        await socket.SendAsync(reply.AsMemory(), WebSocketMessageType.Text, true, token);
                    }
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (WebSocketException ex) when (ex.WebSocketErrorCode == WebSocketError.ConnectionClosedPrematurely) { }
            });
        }
    }
}
