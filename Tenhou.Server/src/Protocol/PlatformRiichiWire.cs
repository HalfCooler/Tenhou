using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using Tenhou.Server.Rules;
using Tenhou.Server.Rules.Riichi;

namespace Tenhou.Server.Protocol;

internal sealed record PlatformTypedEnvelope<T>(
    [property: JsonPropertyName("version")] int Version,
    [property: JsonPropertyName("type")] string Type,
    [property: JsonPropertyName("data")] T Data);

internal sealed record MatchPlayerDto(
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("present")] bool Present,
    [property: JsonPropertyName("name")] string Name,
    [property: JsonPropertyName("gender")] string Gender,
    [property: JsonPropertyName("rank")] int Rank,
    [property: JsonPropertyName("rating")] double Rating,
    [property: JsonPropertyName("connected")] bool Connected);

internal sealed record MatchAssignedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("viewer_seat")] int ViewerSeat,
    [property: JsonPropertyName("player_count")] int PlayerCount,
    [property: JsonPropertyName("seat_mask")] int SeatMask,
    [property: JsonPropertyName("display_flags")] int DisplayFlags,
    [property: JsonPropertyName("open_hands")] bool OpenHands,
    [property: JsonPropertyName("red_tiles")] int[] RedTiles,
    [property: JsonPropertyName("length")] string Length,
    [property: JsonPropertyName("local_time_ms")] int LocalTimeMs,
    [property: JsonPropertyName("ranked")] bool Ranked,
    [property: JsonPropertyName("exit_allowed")] bool ExitAllowed,
    [property: JsonPropertyName("lobby")] string Lobby,
    [property: JsonPropertyName("reservation_type")] int ReservationType);

internal sealed record MatchPlayersDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("players")] MatchPlayerDto[] Players);

internal sealed record MatchIntroStartedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("dealer")] int Dealer);

internal sealed record RoundStartedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("round_index")] int RoundIndex,
    [property: JsonPropertyName("honba")] int Honba,
    [property: JsonPropertyName("riichi_sticks")] int RiichiSticks,
    [property: JsonPropertyName("dice")] int[] Dice,
    [property: JsonPropertyName("dealer")] int Dealer,
    [property: JsonPropertyName("dora_indicators")] int[] DoraIndicators,
    [property: JsonPropertyName("scores")] int[] Scores,
    [property: JsonPropertyName("hand")] int[] Hand,
    [property: JsonPropertyName("open_hands")] int[][]? OpenHands);

internal sealed record TileDrawnDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("tile_id")] int? TileId,
    [property: JsonPropertyName("replacement")] bool Replacement);

internal sealed record TileDiscardedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("tile_id")] int TileId,
    [property: JsonPropertyName("from_draw")] bool FromDraw,
    [property: JsonPropertyName("riichi")] bool Riichi);

internal sealed record RiichiDeclaredDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("seat")] int Seat);

internal sealed record RiichiAcceptedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("scores")] int[] Scores,
    [property: JsonPropertyName("riichi_sticks")] int RiichiSticks);

internal sealed record ClaimedMeldDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("from_seat")] int FromSeat,
    [property: JsonPropertyName("claimed_tile_id")] int ClaimedTileId,
    [property: JsonPropertyName("meld_tile_ids")] int[] MeldTileIds);

internal sealed record ConcealedKanDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("meld_tile_ids")] int[] MeldTileIds);

internal sealed record AddedKanDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("from_seat")] int FromSeat,
    [property: JsonPropertyName("called_tile_id")] int CalledTileId,
    [property: JsonPropertyName("added_tile_id")] int AddedTileId,
    [property: JsonPropertyName("meld_tile_ids")] int[] MeldTileIds);

internal sealed record NorthExtractedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("tile_id")] int TileId);

internal sealed record DoraIndicatorRevealedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("tile_id")] int TileId);

internal sealed record MeldDto(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("from_seat")] int FromSeat,
    [property: JsonPropertyName("called_tile_id")] int CalledTileId,
    [property: JsonPropertyName("added_tile_id")] int AddedTileId,
    [property: JsonPropertyName("tile_ids")] int[] TileIds);

internal sealed record YakuDto(
    [property: JsonPropertyName("id")] int Id,
    [property: JsonPropertyName("han")] int Han);

internal sealed record RevealedHandDto(
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("tile_ids")] int[] TileIds);

internal sealed record FinalStandingDto(
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("match_points")] double MatchPoints);

internal sealed record WinningHandSettledDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("winner_seat")] int WinnerSeat,
    [property: JsonPropertyName("from_seat")] int FromSeat,
    [property: JsonPropertyName("winning_tile_id")] int WinningTileId,
    [property: JsonPropertyName("hand_tile_ids")] int[] HandTileIds,
    [property: JsonPropertyName("melds")] MeldDto[] Melds,
    [property: JsonPropertyName("nuki_tile_ids")] int[] NukiTileIds,
    [property: JsonPropertyName("fu")] int Fu,
    [property: JsonPropertyName("hand_points")] int HandPoints,
    [property: JsonPropertyName("limit_level")] int LimitLevel,
    [property: JsonPropertyName("honba")] int Honba,
    [property: JsonPropertyName("riichi_sticks_awarded")] int RiichiSticksAwarded,
    [property: JsonPropertyName("dora_indicators")] int[] DoraIndicators,
    [property: JsonPropertyName("ura_dora_indicators")] int[] UraDoraIndicators,
    [property: JsonPropertyName("yaku")] YakuDto[] Yaku,
    [property: JsonPropertyName("yakuman")] int[] Yakuman,
    [property: JsonPropertyName("score_before")] int[] ScoreBefore,
    [property: JsonPropertyName("score_delta")] int[] ScoreDelta,
    [property: JsonPropertyName("final_standings")] FinalStandingDto[]? FinalStandings);

internal sealed record DrawSettledDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("reason")] string Reason,
    [property: JsonPropertyName("revealed_hands")] RevealedHandDto[] RevealedHands,
    [property: JsonPropertyName("score_before")] int[] ScoreBefore,
    [property: JsonPropertyName("score_delta")] int[] ScoreDelta,
    [property: JsonPropertyName("final_standings")] FinalStandingDto[]? FinalStandings);

internal sealed record MatchEndedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("final_standings")] FinalStandingDto[] FinalStandings);

internal sealed record ActionOptionDto(
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("tile_ids")] int[] TileIds);

internal sealed record ActionWindowOpenedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("window_id")] int WindowId,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("actions")] ActionOptionDto[] Actions);

internal sealed record ActionClockChangedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("total_ms")] int TotalMs,
    [property: JsonPropertyName("base_ms")] int BaseMs);

internal sealed record MatchPausedDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("paused")] bool Paused,
    [property: JsonPropertyName("offline_seats")] int[] OfflineSeats);

internal sealed record RiverTileDto(
    [property: JsonPropertyName("tile_id")] int TileId,
    [property: JsonPropertyName("claimed")] bool Claimed,
    [property: JsonPropertyName("riichi")] bool Riichi,
    [property: JsonPropertyName("from_draw")] bool FromDraw);

internal sealed record SeatSnapshotDto(
    [property: JsonPropertyName("seat")] int Seat,
    [property: JsonPropertyName("score")] int Score,
    [property: JsonPropertyName("hand_tile_ids")] int[] HandTileIds,
    [property: JsonPropertyName("deal_hand_tile_ids")] int[] DealHandTileIds,
    [property: JsonPropertyName("hidden_count")] int HiddenCount,
    [property: JsonPropertyName("drawn_tile_id")] int DrawnTileId,
    [property: JsonPropertyName("draw_pending")] bool DrawPending,
    [property: JsonPropertyName("riichi_state")] int RiichiState,
    [property: JsonPropertyName("discards")] RiverTileDto[] Discards,
    [property: JsonPropertyName("melds")] MeldDto[] Melds,
    [property: JsonPropertyName("nuki_tile_ids")] int[] NukiTileIds);

internal sealed record RoundSnapshotDto(
    [property: JsonPropertyName("round_index")] int RoundIndex,
    [property: JsonPropertyName("honba")] int Honba,
    [property: JsonPropertyName("riichi_sticks")] int RiichiSticks,
    [property: JsonPropertyName("dice")] int[] Dice,
    [property: JsonPropertyName("dealer")] int Dealer,
    [property: JsonPropertyName("turn")] int Turn,
    [property: JsonPropertyName("last_discard_seat")] int LastDiscardSeat,
    [property: JsonPropertyName("dora_indicators")] int[] DoraIndicators,
    [property: JsonPropertyName("normal_draws")] int NormalDraws,
    [property: JsonPropertyName("replacements")] int Replacements,
    [property: JsonPropertyName("pending_replacement")] bool PendingReplacement,
    [property: JsonPropertyName("ended")] bool Ended,
    [property: JsonPropertyName("complete")] bool Complete,
    [property: JsonPropertyName("seats")] SeatSnapshotDto[] Seats,
    [property: JsonPropertyName("winning_settlements")] WinningHandSettledDto[] WinningSettlements,
    [property: JsonPropertyName("draw_settlement")] DrawSettledDto? DrawSettlement,
    [property: JsonPropertyName("final_standings")] FinalStandingDto[]? FinalStandings);

internal sealed record MatchSnapshotDto(
    [property: JsonPropertyName("match_id")] string MatchId,
    [property: JsonPropertyName("stage")] string Stage,
    [property: JsonPropertyName("event_seq")] int EventSeq,
    [property: JsonPropertyName("assigned")] MatchAssignedDto Assigned,
    [property: JsonPropertyName("players")] MatchPlayerDto[] Players,
    [property: JsonPropertyName("dealer")] int? Dealer,
    [property: JsonPropertyName("round")] RoundSnapshotDto? Round,
    [property: JsonPropertyName("paused")] bool Paused,
    [property: JsonPropertyName("offline_seats")] int[] OfflineSeats,
    [property: JsonPropertyName("action_window")] ActionWindowOpenedDto? ActionWindow,
    [property: JsonPropertyName("clock")] ActionClockChangedDto? Clock);

internal sealed record RiichiActionRequestDto(
    [property: JsonPropertyName("match_id")] string? MatchId,
    [property: JsonPropertyName("window_id")] int? WindowId,
    [property: JsonPropertyName("tile_id")] int? TileId,
    [property: JsonPropertyName("hand_tile_ids")] int[]? HandTileIds,
    [property: JsonPropertyName("tile_ids")] int[]? TileIds,
    [property: JsonPropertyName("request_id")] string? RequestId);

[JsonSourceGenerationOptions(DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(PlatformTypedEnvelope<MatchAssignedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<MatchPlayersDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<MatchIntroStartedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<RoundStartedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<TileDrawnDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<TileDiscardedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<RiichiDeclaredDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<RiichiAcceptedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<ClaimedMeldDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<ConcealedKanDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<AddedKanDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<NorthExtractedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<DoraIndicatorRevealedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<WinningHandSettledDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<DrawSettledDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<MatchEndedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<ActionWindowOpenedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<ActionClockChangedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<MatchPausedDto>))]
[JsonSerializable(typeof(PlatformTypedEnvelope<MatchSnapshotDto>))]
[JsonSerializable(typeof(RiichiActionRequestDto))]
internal sealed partial class PlatformRiichiJsonContext : JsonSerializerContext;

internal static class PlatformRiichiWire
{
    private static readonly PlatformRiichiJsonContext Json = new(new JsonSerializerOptions
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        MaxDepth = 12
    });

    public static string EncodeAssigned(MatchAssignedDto dto)
        => JsonSerializer.Serialize(new PlatformTypedEnvelope<MatchAssignedDto>(2, "MatchAssigned", dto), Json.PlatformTypedEnvelopeMatchAssignedDto);

    public static string EncodePlayers(MatchPlayersDto dto)
        => JsonSerializer.Serialize(new PlatformTypedEnvelope<MatchPlayersDto>(2, "MatchPlayers", dto), Json.PlatformTypedEnvelopeMatchPlayersDto);

    public static string EncodeIntroStarted(MatchIntroStartedDto dto)
        => JsonSerializer.Serialize(new PlatformTypedEnvelope<MatchIntroStartedDto>(2, "MatchIntroStarted", dto), Json.PlatformTypedEnvelopeMatchIntroStartedDto);

    public static string EncodeActionWindow(ActionWindowOpenedDto dto)
        => JsonSerializer.Serialize(new PlatformTypedEnvelope<ActionWindowOpenedDto>(2, "ActionWindowOpened", dto), Json.PlatformTypedEnvelopeActionWindowOpenedDto);

    public static string EncodeClock(ActionClockChangedDto dto)
        => JsonSerializer.Serialize(new PlatformTypedEnvelope<ActionClockChangedDto>(2, "ActionClockChanged", dto), Json.PlatformTypedEnvelopeActionClockChangedDto);

    public static string EncodePaused(MatchPausedDto dto)
        => JsonSerializer.Serialize(new PlatformTypedEnvelope<MatchPausedDto>(2, "MatchPaused", dto), Json.PlatformTypedEnvelopeMatchPausedDto);

    public static string EncodeSnapshot(MatchSnapshotDto dto)
        => JsonSerializer.Serialize(new PlatformTypedEnvelope<MatchSnapshotDto>(2, "MatchSnapshot", dto), Json.PlatformTypedEnvelopeMatchSnapshotDto);

    public static MeldDto ToMeldDto(RiichiMeldSnapshot m)
        => new(m.Kind, m.Seat, m.FromSeat, m.CalledTileId, m.AddedTileId, m.TileIds);

    public static FinalStandingDto[]? ToFinalStandings(RiichiFinalStanding[]? standings)
        => standings?.Select(s => new FinalStandingDto(s.Seat, s.Score, s.MatchPoints)).ToArray();

    public static WinningHandSettledDto ToWinningDto(string matchId, int eventSeq, WinningHandSettledEvent win)
        => new(
            matchId,
            eventSeq,
            win.WinnerSeat,
            win.FromSeat,
            win.WinningTileId,
            win.HandTileIds,
            win.Melds.Select(ToMeldDto).ToArray(),
            win.NukiTileIds,
            win.Fu,
            win.HandPoints,
            win.LimitLevel,
            win.Honba,
            win.RiichiSticksAwarded,
            win.DoraIndicators,
            win.UraDoraIndicators,
            win.Yaku.Select(y => new YakuDto(y.Id, y.Han)).ToArray(),
            win.Yakuman,
            win.ScoreBefore,
            win.ScoreDelta,
            ToFinalStandings(win.FinalStandings));

    public static DrawSettledDto ToDrawDto(string matchId, int eventSeq, DrawSettledEvent draw)
        => new(
            matchId,
            eventSeq,
            draw.Reason,
            draw.RevealedHands.Select(h => new RevealedHandDto(h.Seat, h.TileIds)).ToArray(),
            draw.ScoreBefore,
            draw.ScoreDelta,
            ToFinalStandings(draw.FinalStandings));

    public static string ProjectEvent(string matchId, int eventSeq, MatchEvent e, int viewer, bool openHands)
    {
        switch (e.Payload)
        {
            case RoundStartedEvent rs:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<RoundStartedDto>(2, "RoundStarted", new RoundStartedDto(
                    matchId, eventSeq, rs.RoundIndex, rs.Honba, rs.RiichiSticks, rs.Dice, rs.Dealer,
                    rs.DoraIndicators, rs.Scores, rs.Hands[viewer], openHands ? rs.Hands : null)),
                    Json.PlatformTypedEnvelopeRoundStartedDto);
            case TileDrawnEvent drawn:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<TileDrawnDto>(2, "TileDrawn", new TileDrawnDto(
                    matchId, eventSeq, drawn.Seat, drawn.Seat == viewer || openHands ? drawn.TileId : null, drawn.Replacement)),
                    Json.PlatformTypedEnvelopeTileDrawnDto);
            case TileDiscardedEvent discarded:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<TileDiscardedDto>(2, "TileDiscarded", new TileDiscardedDto(
                    matchId, eventSeq, discarded.Seat, discarded.TileId, discarded.FromDraw, discarded.Riichi)),
                    Json.PlatformTypedEnvelopeTileDiscardedDto);
            case RiichiDeclaredEvent declared:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<RiichiDeclaredDto>(2, "RiichiDeclared", new RiichiDeclaredDto(
                    matchId, eventSeq, declared.Seat)),
                    Json.PlatformTypedEnvelopeRiichiDeclaredDto);
            case RiichiAcceptedEvent accepted:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<RiichiAcceptedDto>(2, "RiichiAccepted", new RiichiAcceptedDto(
                    matchId, eventSeq, accepted.Seat, accepted.Scores, accepted.RiichiSticks)),
                    Json.PlatformTypedEnvelopeRiichiAcceptedDto);
            case MeldResolvedEvent meld:
                return meld.Kind switch
                {
                    "chi" => JsonSerializer.Serialize(new PlatformTypedEnvelope<ClaimedMeldDto>(2, "ChiCalled",
                        new ClaimedMeldDto(matchId, eventSeq, meld.Seat, meld.FromSeat, meld.CalledTileId, meld.TileIds)),
                        Json.PlatformTypedEnvelopeClaimedMeldDto),
                    "pon" => JsonSerializer.Serialize(new PlatformTypedEnvelope<ClaimedMeldDto>(2, "PonCalled",
                        new ClaimedMeldDto(matchId, eventSeq, meld.Seat, meld.FromSeat, meld.CalledTileId, meld.TileIds)),
                        Json.PlatformTypedEnvelopeClaimedMeldDto),
                    "open_kan" => JsonSerializer.Serialize(new PlatformTypedEnvelope<ClaimedMeldDto>(2, "OpenKanCalled",
                        new ClaimedMeldDto(matchId, eventSeq, meld.Seat, meld.FromSeat, meld.CalledTileId, meld.TileIds)),
                        Json.PlatformTypedEnvelopeClaimedMeldDto),
                    "closed_kan" => JsonSerializer.Serialize(new PlatformTypedEnvelope<ConcealedKanDto>(2, "ConcealedKanDeclared",
                        new ConcealedKanDto(matchId, eventSeq, meld.Seat, meld.TileIds)),
                        Json.PlatformTypedEnvelopeConcealedKanDto),
                    "added_kan" => JsonSerializer.Serialize(new PlatformTypedEnvelope<AddedKanDto>(2, "AddedKanDeclared",
                        new AddedKanDto(matchId, eventSeq, meld.Seat, meld.FromSeat, meld.CalledTileId, meld.AddedTileId, meld.TileIds)),
                        Json.PlatformTypedEnvelopeAddedKanDto),
                    "nuki" => JsonSerializer.Serialize(new PlatformTypedEnvelope<NorthExtractedDto>(2, "NorthExtracted",
                        new NorthExtractedDto(matchId, eventSeq, meld.Seat, meld.TileIds[0])),
                        Json.PlatformTypedEnvelopeNorthExtractedDto),
                    _ => throw new InvalidOperationException("Unsupported meld kind: " + meld.Kind)
                };
            case DoraIndicatorRevealedEvent dora:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<DoraIndicatorRevealedDto>(2, "DoraIndicatorRevealed",
                    new DoraIndicatorRevealedDto(matchId, eventSeq, dora.TileId)),
                    Json.PlatformTypedEnvelopeDoraIndicatorRevealedDto);
            case WinningHandSettledEvent win:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<WinningHandSettledDto>(2, "WinningHandSettled",
                    ToWinningDto(matchId, eventSeq, win)),
                    Json.PlatformTypedEnvelopeWinningHandSettledDto);
            case DrawSettledEvent draw:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<DrawSettledDto>(2, "DrawSettled",
                    ToDrawDto(matchId, eventSeq, draw)),
                    Json.PlatformTypedEnvelopeDrawSettledDto);
            case MatchEndedEvent ended:
                return JsonSerializer.Serialize(new PlatformTypedEnvelope<MatchEndedDto>(2, "MatchEnded",
                    new MatchEndedDto(matchId, eventSeq, ToFinalStandings(ended.FinalStandings)!)),
                    Json.PlatformTypedEnvelopeMatchEndedDto);
            default:
                throw new InvalidOperationException("Unsupported riichi domain event: " + e.Kind);
        }
    }

    public static bool IsStructuredAction(string type) => type is
        "DiscardTile" or "DeclareRiichi" or "CallChi" or "CallPon" or "DeclareOpenKan" or
        "DeclareConcealedKan" or "DeclareAddedKan" or "ExtractNorth" or "ClaimRon" or
        "ClaimTsumo" or "AbortForNineTerminals" or "PassCall";

    public static (string MatchId, int WindowId, MatchAction Action) DecodeStructuredAction(
        string type, JsonElement data, IReadOnlyList<MatchAction> options)
    {
        var req = data.Deserialize(Json.RiichiActionRequestDto)
            ?? throw new ArgumentException("Invalid riichi action payload");
        int windowId = req.WindowId ?? throw new ArgumentException("Missing window_id");
        if (windowId < 1) throw new ArgumentException("Invalid window_id");
        string matchId = req.MatchId ?? "";
        static int ValidTile(int? tile)
        {
            if (tile is null || tile < 0 || tile > 135) throw new ArgumentException("Invalid tile_id");
            return tile.Value;
        }
        MatchAction action = type switch
        {
            "DiscardTile" => new MatchAction("discard", [ValidTile(req.TileId)]),
            "DeclareRiichi" => new MatchAction("riichi", [ValidTile(req.TileId)]),
            "PassCall" => new MatchAction("skip"),
            "ClaimRon" => new MatchAction("ron"),
            "ClaimTsumo" => new MatchAction("tsumo"),
            "AbortForNineTerminals" => new MatchAction("draw"),
            "DeclareOpenKan" => options.FirstOrDefault(a => a.Kind == "open_kan")
                ?? throw new ArgumentException("Unavailable open kan"),
            "CallChi" or "CallPon" => DecodePairCall(type == "CallChi" ? "chi" : "pon", req.HandTileIds),
            "DeclareConcealedKan" => DecodeConcealedKan(req, options),
            "DeclareAddedKan" => options.FirstOrDefault(a => a.Kind == "added_kan" && a.Tiles.Contains(ValidTile(req.TileId)))
                ?? throw new ArgumentException("Unavailable added kan"),
            "ExtractNorth" => options.FirstOrDefault(a => a.Kind == "nuki" && a.Tiles.Contains(ValidTile(req.TileId)))
                ?? throw new ArgumentException("Unavailable north extraction"),
            _ => throw new ArgumentException("Unknown riichi action: " + type)
        };
        return (matchId, windowId, action);
    }

    private static MatchAction DecodePairCall(string kind, int[]? tiles)
    {
        if (tiles is null || tiles.Length != 2 || tiles[0] < 0 || tiles[0] > 135 || tiles[1] < 0 || tiles[1] > 135 || tiles[0] == tiles[1])
            throw new ArgumentException("Invalid hand_tile_ids");
        return new MatchAction(kind, tiles.Order().ToArray());
    }

    private static MatchAction DecodeConcealedKan(RiichiActionRequestDto req, IReadOnlyList<MatchAction> options)
    {
        if (req.TileIds is { Length: 4 } ids)
        {
            if (ids.Any(t => t < 0 || t > 135)) throw new ArgumentException("Invalid tile_ids");
            int[] ordered = ids.Order().ToArray();
            return options.FirstOrDefault(a => a.Kind == "closed_kan" && a.Tiles.SequenceEqual(ordered))
                ?? throw new ArgumentException("Unavailable concealed kan");
        }
        if (req.TileId is int tile and >= 0 and <= 135)
        {
            return options.FirstOrDefault(a => a.Kind == "closed_kan" && a.Tiles.Contains(tile))
                ?? throw new ArgumentException("Unavailable concealed kan");
        }
        throw new ArgumentException("Missing concealed kan tiles");
    }
}
