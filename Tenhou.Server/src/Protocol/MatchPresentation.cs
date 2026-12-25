using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using Tenhou.Server.Rules;
using Tenhou.Server.Rules.Riichi;

namespace Tenhou.Server.Protocol;

// A ruleset's game messages are adapted independently of room/session hosting.
// A different client renderer can provide another presentation for the same rules.
public interface IMatchPresentation
{
    string GameTag => "GO";
    bool SupportsAnimation => true;
    string ReplayExtension => "xml";
    int DisplayFlags { get; }
    string RankCategory { get; }
    Dictionary<string, string> GameInfo { get; }
    string Project(MatchEvent e, int viewer, int window);
    MatchAction Decode(WireMessage message, IReadOnlyList<MatchAction> options, int declared);
    string Replay(IMatch match, string[] names);
}

public sealed class VariantPresentation : IMatchPresentation
{
    private readonly IReadOnlyDictionary<string, string> options;
    public VariantPresentation(IReadOnlyDictionary<string, string> options) => this.options = options;
    public string GameTag => "VGO";
    public bool SupportsAnimation => true;
    public string ReplayExtension => "json";
    public int DisplayFlags => 0;
    public string RankCategory => "";
    public Dictionary<string, string> GameInfo => new() { ["rule"] = options["rule"], ["players"] = "4" };
    public string Project(MatchEvent e, int viewer, int window)
    {
        Dictionary<string, string> data = new(e.Data);
        data["events"] = string.Join(';', data["events"].Split(';', StringSplitOptions.RemoveEmptyEntries).Select(item =>
        {
            string[] fields = item.Split(':');
            if (fields[1] == "draw" && fields[2] != viewer.ToString(CultureInfo.InvariantCulture)) fields[3] = "-1";
            return string.Join(':', fields);
        }));
        for (int s = 0; s < 4; ++s)
        {
            data["hidden" + s] = data["hand" + s].Split(',', StringSplitOptions.RemoveEmptyEntries).Length.ToString(CultureInfo.InvariantCulture);
            if (s != viewer && options.GetValueOrDefault("open_hands") != "1") {
                data.Remove("hand" + s); data.Remove("deal" + s);
            }
            if (s != viewer) data.Remove("drawn" + s);
            if (s != viewer)
                data["melds" + s] = string.Join(';', data["melds" + s].Split(';').Select(m => m.StartsWith("closed_kan:", StringComparison.Ordinal) ? "closed_kan:?" : m));
            data.Remove("actions" + s);
            // Dingque selections remain private until everyone has committed.
            if (s != viewer && data["phase"] == "missing") data["missing" + s] = "-1";
        }
        data["actions"] = e.Data["actions" + viewer];
        data["seat"] = viewer.ToString(CultureInfo.InvariantCulture); data["window"] = window.ToString(CultureInfo.InvariantCulture);
        return Wire.Encode("VSTATE", data);
    }
    public MatchAction Decode(WireMessage message, IReadOnlyList<MatchAction> actions, int declared)
    {
        if (message.Tag != "VACT" || message.Attributes.Keys.Any(k => k is not ("kind" or "tiles" or "table"))) throw new ArgumentException("Invalid variant action");
        return new MatchAction(message.Get("kind"), message.Get("tiles").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToArray());
    }
    public string Replay(IMatch match, string[] names) => System.Text.Json.JsonSerializer.Serialize(new
    { version = 1, rule = options["rule"], options, names, scores = match.Scores, events = match.Events }, Infrastructure.ServerSettings.Json);
}

public sealed class RiichiPresentation : IMatchPresentation
{
    private readonly RiichiOptions options;
    public RiichiPresentation(IReadOnlyDictionary<string, string> values) => options = RiichiOptions.From(values);
    public int DisplayFlags => options.DisplayFlags;
    public string RankCategory => "riichi/" + options.Players;
    public Dictionary<string, string> GameInfo => new()
    {
        ["type"] = DisplayFlags.ToString(CultureInfo.InvariantCulture), ["open_hands"] = options.OpenHands ? "1" : "0",
        ["red_tiles"] = string.Join(',', options.RedTiles), ["room_length"] = options.Length,
        ["local_time"] = (options.Time.Split('+').Sum(int.Parse) * 1000).ToString(CultureInfo.InvariantCulture),
        ["csrule"] = CsRule(options)
    };
    private static string CsRule(RiichiOptions options)
    {
        int total = options.Time.Split('+').Sum(int.Parse), bas = options.Fast ? 3 : 5;
        int[] rule = new int[45];
        foreach (int index in new[] { 36, 39, 42 }) { rule[index] = bas; rule[index + 1] = Math.Max(0, total - bas); }
        return string.Join(',', rule);
    }
    public string Project(MatchEvent e, int viewer, int window)
    {
        WireMessage message = Wire.ProjectMessage(e, viewer, options.OpenHands, window);
        message.Attributes.Remove("window");
        return Wire.Encode(message);
    }
    public MatchAction Decode(WireMessage message, IReadOnlyList<MatchAction> actions, int declared) => Wire.Decode(message, actions, declared);
    public string Replay(IMatch match, string[] names)
    {
        StringBuilder text = new("<mjloggm ver=\"2.3\">\n");
        text.AppendLine(Wire.Encode("GO", ("type", DisplayFlags), ("red_tiles", string.Join(',', options.RedTiles))));
        text.AppendLine(Wire.Encode("UN", Enumerable.Range(0, 4).ToDictionary(s => "n" + s, s => Uri.EscapeDataString(names[s]))));
        foreach (MatchEvent e in match.Events)
        {
            (string tag, Dictionary<string, string> data) = Wire.ToLegacyRiichi(e);
            if (tag != "PROF") text.AppendLine(Wire.Encode(tag, data));
        }
        return text.AppendLine("</mjloggm>").ToString();
    }
}

// Restore projection stays on the presentation side so REINIT and pending tails
// remain seat-relative and never leak another player's concealed tiles.
internal static class RiichiRestoreProjection
{
    public static List<MatchEvent> Tails(RiichiMatch match, int viewer)
    {
        List<MatchEvent> tails = [];
        if (match.HandEnded || match.IsComplete) return tails;
        MatchEvent? last = Wire.CurrentRoundEvents(match).LastOrDefault();
        if (last?.Payload is TileDrawnEvent drawn && drawn.Seat == viewer) tails.Add(last);
        else if (last?.Payload is TileDiscardedEvent discarded && discarded.Seat != viewer
            && match.GetActions(viewer).Count > 0) tails.Add(last);
        else if (last?.Payload is RiichiDeclaredEvent declared && declared.Seat == viewer) tails.Add(last);
        else if (last?.Payload is MeldResolvedEvent && match.GetActions(viewer).Count > 0) tails.Add(last);
        else if (Wire.RestoreTail(match, viewer) is MatchEvent fallback) tails.Add(fallback);
        return tails;
    }
}

public sealed class PresentationRegistry
{
    private readonly Dictionary<string, Func<IReadOnlyDictionary<string, string>, IMatchPresentation>> factories = [];
    public void Register(string id, Func<IReadOnlyDictionary<string, string>, IMatchPresentation> factory) => factories.Add(id, factory);
    public IMatchPresentation Create(RuleDescriptor descriptor, IReadOnlyDictionary<string, string> options)
        => factories.TryGetValue(descriptor.Presentation, out Func<IReadOnlyDictionary<string, string>, IMatchPresentation>? factory)
            ? factory(options) : throw new ArgumentException("Unsupported presentation: " + descriptor.Presentation);
}
