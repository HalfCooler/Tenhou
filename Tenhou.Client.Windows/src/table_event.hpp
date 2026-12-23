#pragma once
#include "replay.hpp"
#include <array>
#include <cstdint>
#include <optional>
#include <string>
#include <vector>

namespace tenhou {
    enum class TableEventKind {
        MatchAssigned,
        MatchPlayers,
        MatchIntroStarted,
        RoundStarted,
        TileDrawn,
        TileDiscarded,
        RiichiDeclared,
        RiichiAccepted,
        MeldResolved,
        DoraIndicatorRevealed,
        WinningHandSettled,
        DrawSettled,
        MatchEnded,
        ActionWindowOpened,
        ActionClockChanged,
        MatchPaused,
        MatchSnapshot
    };

    struct StructuredMeld {
        MeldKind kind = MeldKind::Chi;
        std::string kind_name;
        int seat = -1;
        int from_seat = -1;
        int called_tile_id = -1;
        int added_tile_id = -1;
        std::vector<int> tile_ids;
    };

    struct StructuredPlayer {
        int seat = 0;
        bool present = false;
        std::string name;
        char gender = 'C';
        int rank = 0;
        double rating = 1500.0;
        bool connected = false;
    };

    struct StructuredMatchAssigned {
        std::string match_id;
        int viewer_seat = 0;
        int player_count = 4;
        unsigned seat_mask = 15;
        unsigned display_flags = 0;
        bool open_hands = false;
        std::vector<int> red_tiles{16, 52, 88};
        std::string length;
        unsigned local_time_ms = 0;
        bool ranked = false;
        bool exit_allowed = true;
        std::string lobby;
        unsigned reservation_type = 0;
    };

    struct StructuredRiverTile {
        int tile_id = -1;
        bool claimed = false;
        bool riichi = false;
        bool from_draw = false;
    };

    struct StructuredFinalStanding {
        int seat = 0;
        int score = 0;
        double match_points = 0.0;
    };

    struct StructuredActionOption {
        std::string kind;
        std::vector<int> tile_ids;
    };

    struct StructuredActionWindow {
        std::string match_id;
        std::uint64_t window_id = 0;
        int event_seq = 0;
        std::vector<StructuredActionOption> actions;
    };

    struct StructuredClock {
        std::string match_id;
        unsigned total_ms = 0;
        unsigned base_ms = 0;
    };

    struct StructuredWinSettlement {
        int winner_seat = -1;
        int from_seat = -1;
        int winning_tile_id = -1;
        std::vector<int> hand_tile_ids;
        std::vector<StructuredMeld> melds;
        std::vector<int> nuki_tile_ids;
        int fu = 0;
        int hand_points = 0;
        int limit_level = 0;
        int honba = 0;
        int riichi_sticks_awarded = 0;
        std::vector<int> dora_indicators;
        std::vector<int> ura_dora_indicators;
        std::vector<SettlementYaku> yaku;
        std::vector<int> yakuman;
        std::array<int, 4> score_before{};
        std::array<int, 4> score_delta{};
        std::vector<StructuredFinalStanding> final_standings;
    };

    struct StructuredRevealedHand {
        int seat = -1;
        std::vector<int> tile_ids;
    };

    struct StructuredDrawSettlement {
        std::string reason;
        std::vector<StructuredRevealedHand> revealed_hands;
        std::array<int, 4> score_before{};
        std::array<int, 4> score_delta{};
        std::vector<StructuredFinalStanding> final_standings;
    };

    struct StructuredSeatSnapshot {
        int seat = 0;
        int score = 0;
        std::vector<int> hand_tile_ids;
        std::vector<int> deal_hand_tile_ids;
        int hidden_count = 0;
        int drawn_tile_id = -1;
        bool draw_pending = false;
        int riichi_state = 0;
        std::vector<StructuredRiverTile> discards;
        std::vector<StructuredMeld> melds;
        std::vector<int> nuki_tile_ids;
    };

    struct StructuredRoundSnapshot {
        int round_index = 0;
        int honba = 0;
        int riichi_sticks = 0;
        std::array<int, 2> dice{0, 0};
        int dealer = 0;
        int turn = -1;
        int last_discard_seat = -1;
        std::vector<int> dora_indicators;
        int normal_draws = 0;
        int replacements = 0;
        bool pending_replacement = false;
        bool ended = false;
        bool complete = false;
        std::array<StructuredSeatSnapshot, 4> seats;
        std::vector<StructuredWinSettlement> winning_settlements;
        std::optional<StructuredDrawSettlement> draw_settlement;
        std::vector<StructuredFinalStanding> final_standings;
    };

    struct StructuredMatchSnapshot {
        std::string match_id;
        std::string stage;
        int event_seq = 0;
        StructuredMatchAssigned assigned;
        std::array<StructuredPlayer, 4> players;
        std::optional<int> dealer;
        std::optional<StructuredRoundSnapshot> round;
        bool paused = false;
        std::vector<int> offline_seats;
        std::optional<StructuredActionWindow> action_window;
        std::optional<StructuredClock> clock;
    };

    struct TableEvent {
        TableEventKind kind = TableEventKind::MatchAssigned;
        std::string type;
        std::string match_id;
        int event_seq = 0;

        StructuredMatchAssigned assigned;
        std::array<StructuredPlayer, 4> players;
        int dealer = 0;

        // RoundStarted
        int round_index = 0;
        int honba = 0;
        int riichi_sticks = 0;
        std::array<int, 2> dice{0, 0};
        std::vector<int> dora_indicators;
        std::array<int, 4> scores{};
        std::vector<int> hand;
        std::optional<std::array<std::vector<int>, 4>> open_hands;

        // Draw / Discard / Riichi / Dora
        int seat = -1;
        std::optional<int> tile_id;
        bool replacement = false;
        bool from_draw = false;
        bool riichi = false;

        // Meld
        StructuredMeld meld;

        // Settlements & Match End
        StructuredWinSettlement win;
        StructuredDrawSettlement draw;
        std::vector<StructuredFinalStanding> final_standings;

        // Action window / Clock / Pause / Snapshot
        StructuredActionWindow action_window;
        StructuredClock clock;
        bool paused = false;
        std::vector<int> offline_seats;
        std::optional<StructuredMatchSnapshot> snapshot;
    };
} // namespace tenhou
