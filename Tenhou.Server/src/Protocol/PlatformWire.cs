using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Tenhou.Server.Protocol;

internal sealed record PlatformFrame(int Version, string Type, JsonElement Data);
internal sealed record PlatformStringFrame(int Version, string Type, Dictionary<string, string> Data);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow)]
[JsonSerializable(typeof(PlatformFrame))]
[JsonSerializable(typeof(PlatformStringFrame))]
internal sealed partial class PlatformJsonContext : JsonSerializerContext;

internal static class PlatformWire
{
    private static readonly PlatformJsonContext Json = new(new JsonSerializerOptions
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        MaxDepth = 12
    });

    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["Z"] = "Heartbeat",
        ["HEALTH"] = "ServiceHealth",
        ["ERR"] = "RequestError",
        ["SESSION"] = "SessionEstablished",
        ["PANEL"] = "LobbyPanelChanged",
        ["SWITCHPANEL"] = "SwitchLobbyPanel",
        ["LOGOUT"] = "Logout",
        ["LOGGEDOUT"] = "LoggedOut",
        ["RESUMEREJECTED"] = "SessionResumeRejected",
        ["CATALOG"] = "RequestCatalog",
        ["CATALOGBEGIN"] = "CatalogStarted",
        ["CATALOGEND"] = "CatalogCompleted",
        ["RULE"] = "RuleDefined",
        ["RULEFIELD"] = "RuleSettingDefined",
        ["RULECHOICE"] = "RuleChoiceDefined",
        ["QUEUEDEF"] = "QueueDefined",
        ["PROFILE"] = "PlayerProfile",
        ["CSREG"] = "RegisterForContest",
        ["LN"] = "LobbyCountsChanged",
        ["RESERVATIONS"] = "ReservationsChanged",
        ["ROOMCREATE"] = "CreateFriendRoom",
        ["ROOMJOIN"] = "JoinFriendRoom",
        ["ROOMLEAVE"] = "LeaveFriendRoom",
        ["ROOMCLOSE"] = "CloseFriendRoom",
        ["SETROOM"] = "UpdateRoomRules",
        ["ROOM"] = "FriendRoomSnapshot",
        ["ACCEPT"] = "RoomRequestAccepted",
        ["REJECT"] = "RoomRequestRejected",
        ["QUEUED"] = "QueueJoined",
        ["QUEUEREJECT"] = "QueueJoinRejected",
        ["UN"] = "MatchPlayers",
        ["GO"] = "RiichiMatchAssigned",
        ["VGO"] = "VariantMatchAssigned",
        ["GOK"] = "AcknowledgeMatchAssignment",
        ["PREPARE"] = "PrepareMatchPresentation",
        ["STARTREADY"] = "AcknowledgeMatchPresentation",
        ["START"] = "MatchPresentationReady",
        ["NEXTREADY"] = "RequestNextRound",
        ["READYACK"] = "ReadinessAccepted",
        ["READYREQUEST"] = "RequestReadiness",
        ["INIT"] = "RiichiRoundStarted",
        ["REACH"] = "RiichiDeclaration",
        ["DORA"] = "DoraIndicatorRevealed",
        ["AGARI"] = "WinningHandSettled",
        ["RYUUKYOKU"] = "DrawSettled",
        ["PROF"] = "MatchScoringFinished",
        ["VSTATE"] = "VariantMatchSnapshot",
        ["VACT"] = "SubmitVariantAction",
        ["CLOCK"] = "ActionClockChanged",
        ["PAUSED"] = "MatchPaused",
        ["TABLEERROR"] = "MatchError",
        ["RESTORE"] = "MatchRestoreStarted",
        ["RESTORED"] = "MatchRestored",
        ["EXIT"] = "RequestMatchExit",
        ["EXITVOTE"] = "ExitVote",
        ["TABLEEND"] = "MatchExited",
        ["BYE"] = "AcknowledgeMatchResult",
        ["DRAINING"] = "ServiceDraining",
        ["GETREPLAY"] = "RequestReplay",
        ["REPLAYBEGIN"] = "ReplayStarted",
        ["REPLAYCHUNK"] = "ReplayChunk",
        ["REPLAYEND"] = "ReplayCompleted",
        ["REPLAYERROR"] = "ReplayUnavailable",
    };
    private static readonly Dictionary<string, string> Tags = Names.ToDictionary(entry => entry.Value, entry => entry.Key,
        StringComparer.Ordinal);
    private static readonly Dictionary<string, string> Calls = new(StringComparer.Ordinal)
    {
        ["PassCall"] = "",
        ["CallPon"] = "1",
        ["DeclareOpenKan"] = "2",
        ["CallChi"] = "3",
        ["DeclareConcealedKan"] = "4",
        ["DeclareAddedKan"] = "5", ["ClaimRon"] = "6",
        ["ClaimTsumo"] = "7", ["AbortForNineTerminals"] = "9", ["ExtractNorth"] = "10"
    };

    public static string Encode(string type, Dictionary<string, string> data) =>
        JsonSerializer.Serialize(new PlatformStringFrame(2, type, data), Json.PlatformStringFrame);

    public static PlatformFrame Read(string text)
    {
        var frame = JsonSerializer.Deserialize(text, Json.PlatformFrame);
        if (frame is null || frame.Version != 2 || string.IsNullOrEmpty(frame.Type) || frame.Type.Length > 64 ||
            frame.Data.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Invalid platform message");
        int count = 0;
        foreach (JsonProperty prop in frame.Data.EnumerateObject())
        {
            if (prop.Name.Length > 96 || ++count > 256)
                throw new ArgumentException("Invalid platform message");
        }
        return frame;
    }

    public static Dictionary<string, string> ReadStringMap(JsonElement data)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (JsonProperty prop in data.EnumerateObject())
        {
            if (prop.Value.ValueKind != JsonValueKind.String)
                throw new ArgumentException("Invalid platform field: " + prop.Name);
            result.Add(prop.Name, prop.Value.GetString() ?? "");
        }
        return result;
    }

    public static WireMessage ToCommand(PlatformFrame frame)
    {
        var fields = ReadStringMap(frame.Data);

        switch (frame.Type)
        {
            case "EnterLobby":
            case "ConfirmCurrentLobby":
                var target = Take("room_number");
                if (!int.TryParse(target, NumberStyles.None, CultureInfo.InvariantCulture, out int roomNumber)
                    || roomNumber is not (0 or (>= 1000 and <= 9999)))
                    throw new ArgumentException("Invalid lobby room number");
                fields.Add("text", "%2Flobby%20" + roomNumber.ToString(CultureInfo.InvariantCulture));
                return new WireMessage("CHAT", fields);
            case "EnterContest":
                fields.Add("target", Take("contest_id"));
                return new WireMessage("CS", fields);
            case "ReserveMatch":
                if (!fields.ContainsKey("lobby")) throw new ArgumentException("Missing lobby");
                if (fields.Remove("room_number", out string? room))
                    fields.Add("t", room + "," + Take("rule_type"));
                else fields.Add("type", Take("rule_type"));
                return new WireMessage("JOIN", fields);
            case "StartPractice":
                fields.Add("t", "0," + Take("queue_id"));
                return new WireMessage("JOIN", fields);
            case "JoinFriendRoomQueue":
                fields.Add("t", Take("room_number") + ",0");
                return new WireMessage("JOIN", fields);
            case "CancelReservations":
            case "CancelQueue":
                return new WireMessage("JOIN", fields);
            case "DiscardTile":
                fields.Add("p", Take("tile_id"));
                return new WireMessage("D", fields);
            case "DeclareRiichi":
                fields.Add("hai", Take("tile_id"));
                return new WireMessage("REACH", fields);
        }
        if (Calls.TryGetValue(frame.Type, out string? call))
        {
            if (call.Length != 0) fields.Add("type", call);
            if (fields.Remove("tile_id", out string? tile)) fields.Add("hai", tile);
            if (fields.Remove("first_hand_tile_id", out string? first)) fields.Add("hai0", first);
            if (fields.Remove("second_hand_tile_id", out string? second)) fields.Add("hai1", second);
            return new WireMessage("N", fields);
        }
        if (!Tags.TryGetValue(frame.Type, out string? tag)) throw new ArgumentException("Unknown platform command");
        return new WireMessage(tag, fields);

        string Take(string key)
        {
            if (!fields.Remove(key, out var value)) throw new ArgumentException("Missing field: " + key);
            return value;
        }
    }

    public static string FromEvent(string text)
    {
        var message = Wire.Parse(text);
        if (message.Tag == "CHAT") return Encode("LobbyEntered", message.Attributes);
        if (message.Tag == "CS")
            return Encode(message.Attributes.ContainsKey("players") ? "ContestSnapshot" : "PracticeLobbySnapshot", message.Attributes);
        if (Names.TryGetValue(message.Tag, out string? name)) return Encode(name, message.Attributes);
        var tag = message.Tag;
        int seat = tag.Length > 0 ? "TUVW".IndexOf(char.ToUpperInvariant(tag[0])) : -1;
        bool draw = seat >= 0;
        if (!draw && tag.Length > 1) seat = "DEFG".IndexOf(char.ToUpperInvariant(tag[0]));
        if (seat >= 0)
        {
            if (tag.Length > 1) message.Attributes.Add("tile_id", tag[1..]);
            message.Attributes.Add("seat", seat.ToString(CultureInfo.InvariantCulture));
            if (!draw) message.Attributes.Add("from_draw", char.IsLower(tag[0]) ? "1" : "0");
            return Encode(draw ? "TileDrawn" : "TileDiscarded", message.Attributes);
        }
        if (tag == "N") return Encode("RiichiMeldResolved", message.Attributes);
        // The transitional projection is confined to the wire adapter.
        message.Attributes.Add("event_tag", tag);
        return Encode("LegacyMatchEvent", message.Attributes);
    }
}
