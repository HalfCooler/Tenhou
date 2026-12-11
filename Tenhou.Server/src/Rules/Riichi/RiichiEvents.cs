using System.Collections.Generic;

namespace Tenhou.Server.Rules.Riichi;

public abstract record RiichiEvent;

public sealed record RiichiMeldSnapshot(
    string Kind,
    int Seat,
    int FromSeat,
    int CalledTileId,
    int AddedTileId,
    int[] TileIds);

public sealed record RiichiYakuEntry(int Id, int Han);

public sealed record RiichiRevealedHand(int Seat, int[] TileIds);

public sealed record RiichiFinalStanding(int Seat, int Score, double MatchPoints);

public sealed record RoundStartedEvent(
    int RoundIndex,
    int Honba,
    int RiichiSticks,
    int[] Dice,
    int Dealer,
    int[] DoraIndicators,
    int[] Scores,
    int[][] Hands) : RiichiEvent;

public sealed record TileDrawnEvent(
    int Seat,
    int TileId,
    bool Replacement) : RiichiEvent;

public sealed record TileDiscardedEvent(
    int Seat,
    int TileId,
    bool FromDraw,
    bool Riichi) : RiichiEvent;

public sealed record RiichiDeclaredEvent(int Seat) : RiichiEvent;

public sealed record RiichiAcceptedEvent(
    int Seat,
    int[] Scores,
    int RiichiSticks) : RiichiEvent;

public sealed record MeldResolvedEvent(
    string Kind,
    int Seat,
    int FromSeat,
    int CalledTileId,
    int AddedTileId,
    int[] TileIds) : RiichiEvent;

public sealed record DoraIndicatorRevealedEvent(int TileId) : RiichiEvent;

public sealed record WinningHandSettledEvent(
    int WinnerSeat,
    int FromSeat,
    int WinningTileId,
    int[] HandTileIds,
    RiichiMeldSnapshot[] Melds,
    int[] NukiTileIds,
    int Fu,
    int HandPoints,
    int LimitLevel,
    int Honba,
    int RiichiSticksAwarded,
    int[] DoraIndicators,
    int[] UraDoraIndicators,
    RiichiYakuEntry[] Yaku,
    int[] Yakuman,
    int[] ScoreBefore,
    int[] ScoreDelta,
    RiichiFinalStanding[]? FinalStandings = null) : RiichiEvent;

public sealed record DrawSettledEvent(
    string Reason,
    RiichiRevealedHand[] RevealedHands,
    int[] ScoreBefore,
    int[] ScoreDelta,
    RiichiFinalStanding[]? FinalStandings = null) : RiichiEvent;

public sealed record MatchEndedEvent(RiichiFinalStanding[] FinalStandings) : RiichiEvent;

public sealed record RiverTile(int TileId, bool Claimed, bool Riichi, bool FromDraw);

public sealed record RiichiSeatSnapshot(
    int Seat,
    int Score,
    int[] HandTileIds,
    int[] DealHandTileIds,
    int DrawnTileId,
    bool DrawPending,
    int RiichiState,
    RiverTile[] Discards,
    RiichiMeldSnapshot[] Melds,
    int[] NukiTileIds);

public sealed record RiichiRoundSnapshot(
    int RoundIndex,
    int Honba,
    int RiichiSticks,
    int[] Dice,
    int Dealer,
    int Turn,
    int LastDiscardSeat,
    int[] DoraIndicators,
    int NormalDraws,
    int Replacements,
    bool PendingReplacement,
    bool Ended,
    bool Complete,
    RiichiSeatSnapshot[] Seats,
    IReadOnlyList<RiichiEvent> Settlements,
    RiichiFinalStanding[]? FinalStandings);
