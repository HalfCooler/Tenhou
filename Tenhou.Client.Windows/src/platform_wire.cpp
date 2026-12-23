#include "platform_wire.hpp"
#include <nlohmann/json.hpp>
#include <windows.h>
#include <wincrypt.h>
#include <algorithm>
#include <fstream>
#include <memory>
#include <stdexcept>

namespace tenhou {
    namespace {
        using Json = nlohmann::json;
        constexpr std::uint32_t kMaximumFrameBytes = 65536;
        constexpr std::uintmax_t kMaximumResumeBytes = 16384;
        using Name = std::pair<std::string_view, std::string_view>;
        constexpr Name kMessages[]{
            {"Z", "Heartbeat"},
            {"HEALTH", "ServiceHealth"},
            {"ERR", "RequestError"},
            {"SESSION", "SessionEstablished"},
            {"PANEL", "LobbyPanelChanged"},
            {"SWITCHPANEL", "SwitchLobbyPanel"},
            {"LOGOUT", "Logout"},
            {"LOGGEDOUT", "LoggedOut"},
            {"RESUMEREJECTED", "SessionResumeRejected"},
            {"CATALOG", "RequestCatalog"},
            {"CATALOGBEGIN", "CatalogStarted"},
            {"CATALOGEND", "CatalogCompleted"},
            {"RULE", "RuleDefined"},
            {"RULEFIELD", "RuleSettingDefined"},
            {"RULECHOICE", "RuleChoiceDefined"},
            {"QUEUEDEF", "QueueDefined"},
            {"PROFILE", "PlayerProfile"},
            {"CSREG", "RegisterForContest"},
            {"LN", "LobbyCountsChanged"},
            {"RESERVATIONS", "ReservationsChanged"},
            {"ROOMCREATE", "CreateFriendRoom"},
            {"ROOMJOIN", "JoinFriendRoom"},
            {"ROOMLEAVE", "LeaveFriendRoom"},
            {"ROOMCLOSE", "CloseFriendRoom"},
            {"SETROOM", "UpdateRoomRules"},
            {"ROOM", "FriendRoomSnapshot"},
            {"ACCEPT", "RoomRequestAccepted"},
            {"REJECT", "RoomRequestRejected"},
            {"QUEUED", "QueueJoined"},
            {"QUEUEREJECT", "QueueJoinRejected"},
            {"UN", "MatchPlayers"},
            {"GO", "RiichiMatchAssigned"},
            {"VGO", "VariantMatchAssigned"},
            {"GOK", "AcknowledgeMatchAssignment"},
            {"PREPARE", "PrepareMatchPresentation"},
            {"STARTREADY", "AcknowledgeMatchPresentation"},
            {"START", "MatchPresentationReady"},
            {"NEXTREADY", "RequestNextRound"},
            {"READYACK", "ReadinessAccepted"},
            {"READYREQUEST", "RequestReadiness"},
            {"INIT", "RiichiRoundStarted"},
            {"REACH", "RiichiDeclaration"},
            {"DORA", "DoraIndicatorRevealed"},
            {"AGARI", "WinningHandSettled"},
            {"RYUUKYOKU", "DrawSettled"},
            {"PROF", "MatchScoringFinished"},
            {"VSTATE", "VariantMatchSnapshot"},
            {"VACT", "SubmitVariantAction"},
            {"CLOCK", "ActionClockChanged"},
            {"PAUSED", "MatchPaused"},
            {"TABLEERROR", "MatchError"},
            {"RESTORE", "MatchRestoreStarted"},
            {"RESTORED", "MatchRestored"},
            {"EXIT", "RequestMatchExit"},
            {"EXITVOTE", "ExitVote"},
            {"TABLEEND", "MatchExited"},
            {"BYE", "AcknowledgeMatchResult"},
            {"DRAINING", "ServiceDraining"},
            {"GETREPLAY", "RequestReplay"},
            {"REPLAYBEGIN", "ReplayStarted"},
            {"REPLAYCHUNK", "ReplayChunk"},
            {"REPLAYEND", "ReplayCompleted"},
            {"REPLAYERROR", "ReplayUnavailable"},
        };
        constexpr Name kCalls[]{
            {"", "PassCall"}, {"1", "CallPon"}, {"2", "DeclareOpenKan"}, {"3", "CallChi"},
            {"4", "DeclareConcealedKan"}, {"5", "DeclareAddedKan"}, {"6", "ClaimRon"},
            {"7", "ClaimTsumo"}, {"9", "AbortForNineTerminals"}, {"10", "ExtractNorth"}
        };

        std::string Take(std::map<std::string, std::string> &data, const std::string &key) {
            auto entry = data.extract(key);
            if (entry.empty()) throw std::runtime_error("Missing platform field: " + key);
            return std::move(entry.mapped());
        }

        void Rename(std::map<std::string, std::string> &data, const std::string &from, const std::string &to) {
            auto entry = data.extract(from);
            if (!entry.empty()) {
                entry.key() = to;
                data.insert(std::move(entry));
            }
        }

        std::filesystem::path ResumeFile(const std::filesystem::path &config) {
            return config.parent_path() / L"platform-resume.dat";
        }

        struct LocalFreeBuffer {
            void operator()(BYTE *data) const noexcept { LocalFree(data); }
        };
        std::string DumpJson(const Json &envelope) {
            auto payload = envelope.dump();
            if (payload.empty() || payload.size() > kMaximumFrameBytes)
                throw std::runtime_error("Platform message exceeds frame limit");
            return payload;
        }

        MeldKind ParseMeldKind(const std::string &kind) {
            if (kind == "chi") return MeldKind::Chi;
            if (kind == "pon") return MeldKind::Pon;
            if (kind == "open_kan") return MeldKind::OpenKan;
            if (kind == "closed_kan") return MeldKind::ClosedKan;
            if (kind == "added_kan") return MeldKind::AddedKan;
            if (kind == "nuki") return MeldKind::Nuki;
            throw std::runtime_error("Unknown structured meld kind: " + kind);
        }

        std::array<int, 4> ParseInt4(const Json &value) {
            if (!value.is_array() || value.size() != 4)
                throw std::runtime_error("Expected 4-element integer array");
            std::array<int, 4> out{};
            for (std::size_t i = 0; i < 4; ++i) out[i] = value.at(i).get<int>();
            return out;
        }

        std::array<int, 2> ParseInt2(const Json &value) {
            if (!value.is_array() || value.size() != 2)
                throw std::runtime_error("Expected 2-element integer array");
            return {value.at(0).get<int>(), value.at(1).get<int>()};
        }

        StructuredMeld ParseMeldDto(const Json &j) {
            StructuredMeld m;
            m.kind_name = j.at("kind").get<std::string>();
            m.kind = ParseMeldKind(m.kind_name);
            m.seat = j.at("seat").get<int>();
            m.from_seat = j.at("from_seat").get<int>();
            m.called_tile_id = j.at("called_tile_id").get<int>();
            m.added_tile_id = j.at("added_tile_id").get<int>();
            m.tile_ids = j.at("tile_ids").get<std::vector<int>>();
            return m;
        }

        std::vector<StructuredFinalStanding> ParseFinalStandings(const Json &j) {
            std::vector<StructuredFinalStanding> result;
            if (!j.is_array()) return result;
            for (const auto &item: j) {
                result.push_back({
                    item.at("seat").get<int>(),
                    item.at("score").get<int>(),
                    item.at("match_points").get<double>()
                });
            }
            return result;
        }

        StructuredMatchAssigned ParseAssigned(const Json &j) {
            StructuredMatchAssigned a;
            a.match_id = j.at("match_id").get<std::string>();
            a.viewer_seat = j.at("viewer_seat").get<int>();
            a.player_count = j.at("player_count").get<int>();
            a.seat_mask = j.at("seat_mask").get<unsigned>();
            a.display_flags = j.at("display_flags").get<unsigned>();
            a.open_hands = j.at("open_hands").get<bool>();
            a.red_tiles = j.at("red_tiles").get<std::vector<int>>();
            a.length = j.at("length").get<std::string>();
            a.local_time_ms = j.at("local_time_ms").get<unsigned>();
            a.ranked = j.at("ranked").get<bool>();
            a.exit_allowed = j.at("exit_allowed").get<bool>();
            a.lobby = j.value("lobby", std::string{});
            a.reservation_type = j.value("reservation_type", 0u);
            return a;
        }

        std::array<StructuredPlayer, 4> ParsePlayers(const Json &arr) {
            if (!arr.is_array() || arr.size() != 4)
                throw std::runtime_error("Expected 4 players");
            std::array<StructuredPlayer, 4> out{};
            for (std::size_t i = 0; i < 4; ++i) {
                const auto &p = arr.at(i);
                StructuredPlayer sp;
                sp.seat = p.at("seat").get<int>();
                sp.present = p.at("present").get<bool>();
                sp.name = p.at("name").get<std::string>();
                const auto gender = p.at("gender").get<std::string>();
                sp.gender = gender.empty() ? 'C' : gender.front();
                sp.rank = p.at("rank").get<int>();
                sp.rating = p.at("rating").get<double>();
                sp.connected = p.at("connected").get<bool>();
                out[i] = std::move(sp);
            }
            return out;
        }

        StructuredActionWindow ParseActionWindow(const Json &j) {
            StructuredActionWindow w;
            w.match_id = j.at("match_id").get<std::string>();
            w.window_id = j.at("window_id").get<std::uint64_t>();
            w.event_seq = j.at("event_seq").get<int>();
            for (const auto &a: j.at("actions")) {
                w.actions.push_back({
                    a.at("kind").get<std::string>(),
                    a.at("tile_ids").get<std::vector<int>>()
                });
            }
            return w;
        }

        StructuredClock ParseClock(const Json &j) {
            return {
                j.at("match_id").get<std::string>(),
                j.at("total_ms").get<unsigned>(),
                j.at("base_ms").get<unsigned>()
            };
        }

        StructuredWinSettlement ParseWin(const Json &j) {
            StructuredWinSettlement w;
            w.winner_seat = j.at("winner_seat").get<int>();
            w.from_seat = j.at("from_seat").get<int>();
            w.winning_tile_id = j.at("winning_tile_id").get<int>();
            w.hand_tile_ids = j.at("hand_tile_ids").get<std::vector<int>>();
            for (const auto &m: j.at("melds")) w.melds.push_back(ParseMeldDto(m));
            w.nuki_tile_ids = j.at("nuki_tile_ids").get<std::vector<int>>();
            w.fu = j.at("fu").get<int>();
            w.hand_points = j.at("hand_points").get<int>();
            w.limit_level = j.at("limit_level").get<int>();
            w.honba = j.at("honba").get<int>();
            w.riichi_sticks_awarded = j.at("riichi_sticks_awarded").get<int>();
            w.dora_indicators = j.at("dora_indicators").get<std::vector<int>>();
            w.ura_dora_indicators = j.at("ura_dora_indicators").get<std::vector<int>>();
            for (const auto &y: j.at("yaku")) w.yaku.push_back({y.at("id").get<int>(), y.at("han").get<int>()});
            w.yakuman = j.at("yakuman").get<std::vector<int>>();
            w.score_before = ParseInt4(j.at("score_before"));
            w.score_delta = ParseInt4(j.at("score_delta"));
            if (j.contains("final_standings") && !j.at("final_standings").is_null())
                w.final_standings = ParseFinalStandings(j.at("final_standings"));
            return w;
        }

        StructuredDrawSettlement ParseDraw(const Json &j) {
            StructuredDrawSettlement d;
            d.reason = j.at("reason").get<std::string>();
            for (const auto &rh: j.at("revealed_hands")) {
                d.revealed_hands.push_back({rh.at("seat").get<int>(), rh.at("tile_ids").get<std::vector<int>>()});
            }
            d.score_before = ParseInt4(j.at("score_before"));
            d.score_delta = ParseInt4(j.at("score_delta"));
            if (j.contains("final_standings") && !j.at("final_standings").is_null())
                d.final_standings = ParseFinalStandings(j.at("final_standings"));
            return d;
        }

        StructuredRoundSnapshot ParseRoundSnapshot(const Json &j) {
            StructuredRoundSnapshot r;
            r.round_index = j.at("round_index").get<int>();
            r.honba = j.at("honba").get<int>();
            r.riichi_sticks = j.at("riichi_sticks").get<int>();
            r.dice = ParseInt2(j.at("dice"));
            r.dealer = j.at("dealer").get<int>();
            r.turn = j.at("turn").get<int>();
            r.last_discard_seat = j.at("last_discard_seat").get<int>();
            r.dora_indicators = j.at("dora_indicators").get<std::vector<int>>();
            r.normal_draws = j.at("normal_draws").get<int>();
            r.replacements = j.at("replacements").get<int>();
            r.pending_replacement = j.at("pending_replacement").get<bool>();
            r.ended = j.at("ended").get<bool>();
            r.complete = j.at("complete").get<bool>();
            const auto &seats = j.at("seats");
            if (!seats.is_array() || seats.size() != 4) throw std::runtime_error("Expected 4 seats in snapshot");
            for (std::size_t i = 0; i < 4; ++i) {
                const auto &sj = seats.at(i);
                StructuredSeatSnapshot ss;
                ss.seat = sj.at("seat").get<int>();
                ss.score = sj.at("score").get<int>();
                ss.hand_tile_ids = sj.at("hand_tile_ids").get<std::vector<int>>();
                ss.deal_hand_tile_ids = sj.at("deal_hand_tile_ids").get<std::vector<int>>();
                ss.hidden_count = sj.at("hidden_count").get<int>();
                ss.drawn_tile_id = sj.at("drawn_tile_id").get<int>();
                ss.draw_pending = sj.at("draw_pending").get<bool>();
                ss.riichi_state = sj.at("riichi_state").get<int>();
                for (const auto &dj: sj.at("discards")) {
                    ss.discards.push_back({
                        dj.at("tile_id").get<int>(),
                        dj.at("claimed").get<bool>(),
                        dj.at("riichi").get<bool>(),
                        dj.at("from_draw").get<bool>()
                    });
                }
                for (const auto &mj: sj.at("melds")) ss.melds.push_back(ParseMeldDto(mj));
                ss.nuki_tile_ids = sj.at("nuki_tile_ids").get<std::vector<int>>();
                r.seats[i] = std::move(ss);
            }
            for (const auto &wj: j.at("winning_settlements")) r.winning_settlements.push_back(ParseWin(wj));
            if (j.contains("draw_settlement") && !j.at("draw_settlement").is_null())
                r.draw_settlement = ParseDraw(j.at("draw_settlement"));
            if (j.contains("final_standings") && !j.at("final_standings").is_null())
                r.final_standings = ParseFinalStandings(j.at("final_standings"));
            return r;
        }

        std::optional<TableEvent> TryDecodeStructuredEvent(const std::string &type, const Json &data) {
            TableEvent ev;
            ev.type = type;
            if (type == "MatchAssigned") {
                ev.kind = TableEventKind::MatchAssigned;
                ev.assigned = ParseAssigned(data);
                ev.match_id = ev.assigned.match_id;
                return ev;
            }
            if (type == "MatchPlayers" && data.contains("players")) {
                ev.kind = TableEventKind::MatchPlayers;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.players = ParsePlayers(data.at("players"));
                return ev;
            }
            if (type == "MatchIntroStarted") {
                ev.kind = TableEventKind::MatchIntroStarted;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.dealer = data.at("dealer").get<int>();
                return ev;
            }
            if (type == "RoundStarted") {
                ev.kind = TableEventKind::RoundStarted;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.round_index = data.at("round_index").get<int>();
                ev.honba = data.at("honba").get<int>();
                ev.riichi_sticks = data.at("riichi_sticks").get<int>();
                ev.dice = ParseInt2(data.at("dice"));
                ev.dealer = data.at("dealer").get<int>();
                ev.dora_indicators = data.at("dora_indicators").get<std::vector<int>>();
                ev.scores = ParseInt4(data.at("scores"));
                ev.hand = data.at("hand").get<std::vector<int>>();
                if (data.contains("open_hands") && data.at("open_hands").is_array() && data.at("open_hands").size() == 4) {
                    std::array<std::vector<int>, 4> hands;
                    for (std::size_t i = 0; i < 4; ++i) hands[i] = data.at("open_hands").at(i).get<std::vector<int>>();
                    ev.open_hands = std::move(hands);
                }
                return ev;
            }
            if (type == "TileDrawn" && data.contains("event_seq")) {
                ev.kind = TableEventKind::TileDrawn;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.seat = data.at("seat").get<int>();
                if (data.contains("tile_id") && !data.at("tile_id").is_null())
                    ev.tile_id = data.at("tile_id").get<int>();
                ev.replacement = data.value("replacement", false);
                return ev;
            }
            if (type == "TileDiscarded" && data.contains("event_seq")) {
                ev.kind = TableEventKind::TileDiscarded;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.seat = data.at("seat").get<int>();
                ev.tile_id = data.at("tile_id").get<int>();
                ev.from_draw = data.at("from_draw").get<bool>();
                ev.riichi = data.value("riichi", false);
                return ev;
            }
            if (type == "RiichiDeclared") {
                ev.kind = TableEventKind::RiichiDeclared;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.seat = data.at("seat").get<int>();
                return ev;
            }
            if (type == "RiichiAccepted") {
                ev.kind = TableEventKind::RiichiAccepted;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.seat = data.at("seat").get<int>();
                ev.scores = ParseInt4(data.at("scores"));
                ev.riichi_sticks = data.at("riichi_sticks").get<int>();
                return ev;
            }
            if (type == "ChiCalled" || type == "PonCalled" || type == "OpenKanCalled") {
                ev.kind = TableEventKind::MeldResolved;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.meld.kind_name = type == "ChiCalled" ? "chi" : type == "PonCalled" ? "pon" : "open_kan";
                ev.meld.kind = ParseMeldKind(ev.meld.kind_name);
                ev.meld.seat = data.at("seat").get<int>();
                ev.meld.from_seat = data.at("from_seat").get<int>();
                ev.meld.called_tile_id = data.at("claimed_tile_id").get<int>();
                ev.meld.tile_ids = data.at("meld_tile_ids").get<std::vector<int>>();
                ev.seat = ev.meld.seat;
                return ev;
            }
            if (type == "ConcealedKanDeclared") {
                ev.kind = TableEventKind::MeldResolved;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.meld.kind_name = "closed_kan";
                ev.meld.kind = MeldKind::ClosedKan;
                ev.meld.seat = data.at("seat").get<int>();
                ev.meld.from_seat = ev.meld.seat;
                ev.meld.tile_ids = data.at("meld_tile_ids").get<std::vector<int>>();
                ev.seat = ev.meld.seat;
                return ev;
            }
            if (type == "AddedKanDeclared") {
                ev.kind = TableEventKind::MeldResolved;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.meld.kind_name = "added_kan";
                ev.meld.kind = MeldKind::AddedKan;
                ev.meld.seat = data.at("seat").get<int>();
                ev.meld.from_seat = data.at("from_seat").get<int>();
                ev.meld.called_tile_id = data.at("called_tile_id").get<int>();
                ev.meld.added_tile_id = data.at("added_tile_id").get<int>();
                ev.meld.tile_ids = data.at("meld_tile_ids").get<std::vector<int>>();
                ev.seat = ev.meld.seat;
                return ev;
            }
            if (type == "NorthExtracted") {
                ev.kind = TableEventKind::MeldResolved;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.meld.kind_name = "nuki";
                ev.meld.kind = MeldKind::Nuki;
                ev.meld.seat = data.at("seat").get<int>();
                ev.meld.from_seat = ev.meld.seat;
                ev.meld.tile_ids = {data.at("tile_id").get<int>()};
                ev.seat = ev.meld.seat;
                return ev;
            }
            if (type == "DoraIndicatorRevealed" && data.contains("tile_id")) {
                ev.kind = TableEventKind::DoraIndicatorRevealed;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.tile_id = data.at("tile_id").get<int>();
                return ev;
            }
            if (type == "WinningHandSettled" && data.contains("winner_seat")) {
                ev.kind = TableEventKind::WinningHandSettled;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.win = ParseWin(data);
                return ev;
            }
            if (type == "DrawSettled" && data.contains("score_before")) {
                ev.kind = TableEventKind::DrawSettled;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.draw = ParseDraw(data);
                return ev;
            }
            if (type == "MatchEnded") {
                ev.kind = TableEventKind::MatchEnded;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.event_seq = data.at("event_seq").get<int>();
                ev.final_standings = ParseFinalStandings(data.at("final_standings"));
                return ev;
            }
            if (type == "ActionWindowOpened") {
                ev.kind = TableEventKind::ActionWindowOpened;
                ev.action_window = ParseActionWindow(data);
                ev.match_id = ev.action_window.match_id;
                ev.event_seq = ev.action_window.event_seq;
                return ev;
            }
            if (type == "ActionClockChanged" && data.contains("total_ms")) {
                ev.kind = TableEventKind::ActionClockChanged;
                ev.clock = ParseClock(data);
                ev.match_id = ev.clock.match_id;
                return ev;
            }
            if (type == "MatchPaused" && data.contains("paused")) {
                ev.kind = TableEventKind::MatchPaused;
                ev.match_id = data.at("match_id").get<std::string>();
                ev.paused = data.at("paused").get<bool>();
                ev.offline_seats = data.at("offline_seats").get<std::vector<int>>();
                return ev;
            }
            if (type == "MatchSnapshot") {
                ev.kind = TableEventKind::MatchSnapshot;
                StructuredMatchSnapshot snap;
                snap.match_id = data.at("match_id").get<std::string>();
                snap.stage = data.at("stage").get<std::string>();
                snap.event_seq = data.at("event_seq").get<int>();
                snap.assigned = ParseAssigned(data.at("assigned"));
                snap.players = ParsePlayers(data.at("players"));
                if (data.contains("dealer") && !data.at("dealer").is_null())
                    snap.dealer = data.at("dealer").get<int>();
                if (data.contains("round") && !data.at("round").is_null())
                    snap.round = ParseRoundSnapshot(data.at("round"));
                snap.paused = data.at("paused").get<bool>();
                snap.offline_seats = data.at("offline_seats").get<std::vector<int>>();
                if (data.contains("action_window") && !data.at("action_window").is_null())
                    snap.action_window = ParseActionWindow(data.at("action_window"));
                if (data.contains("clock") && !data.at("clock").is_null())
                    snap.clock = ParseClock(data.at("clock"));
                ev.match_id = snap.match_id;
                ev.event_seq = snap.event_seq;
                ev.snapshot = std::move(snap);
                return ev;
            }
            return std::nullopt;
        }
    }

    std::vector<std::string> PlatformFramer::Feed(const std::string_view bytes) {
        std::vector<std::string> messages;
        for (const unsigned char byte: bytes) {
            if (prefix_size_ < 4) {
                length_ = (length_ << 8) | byte;
                if (++prefix_size_ == 4 && (length_ == 0 || length_ > kMaximumFrameBytes))
                    throw std::runtime_error("Invalid platform frame length");
                continue;
            }
            buffer_.push_back(static_cast<char>(byte));
            if (buffer_.size() == length_) {
                messages.push_back(std::move(buffer_));
                buffer_.clear();
                prefix_size_ = 0;
                length_ = 0;
            }
        }
        return messages;
    }

    std::string FramePlatformJson(const std::string_view payload) {
        if (payload.empty() || payload.size() > kMaximumFrameBytes)
            throw std::runtime_error("Platform message exceeds frame limit");
        const auto length = static_cast<std::uint32_t>(payload.size());
        std::string bytes;
        bytes.reserve(4 + payload.size());
        for (const unsigned shift: {24u, 16u, 8u, 0u})
            bytes.push_back(static_cast<char>((length >> shift) & 0xffu));
        bytes.append(payload.data(), payload.size());
        return bytes;
    }

    std::string EncodePlatformFrame(const NetworkMessage &message) {
        return FramePlatformJson(DumpJson(Json{{"version", 2}, {"type", message.tag}, {"data", message.attributes}}));
    }

    std::string EncodePlatformBarrier(const std::string_view type, const std::string_view match_id) {
        Json data = Json::object();
        if (!match_id.empty()) data["match_id"] = std::string(match_id);
        return DumpJson(Json{{"version", 2}, {"type", std::string(type)}, {"data", std::move(data)}});
    }

    std::string EncodePlatformStructuredAction(const std::string_view match_id, const std::uint64_t window_id,
                                               const std::string_view kind, const std::vector<int> &tiles) {
        Json data = {{"match_id", std::string(match_id)}, {"window_id", window_id}};
        std::string type;
        if (kind == "discard") {
            type = "DiscardTile";
            data["tile_id"] = tiles.at(0);
        } else if (kind == "riichi") {
            type = "DeclareRiichi";
            data["tile_id"] = tiles.at(0);
        } else if (kind == "chi") {
            type = "CallChi";
            data["hand_tile_ids"] = tiles;
        } else if (kind == "pon") {
            type = "CallPon";
            data["hand_tile_ids"] = tiles;
        } else if (kind == "open_kan") {
            type = "DeclareOpenKan";
        } else if (kind == "closed_kan") {
            type = "DeclareConcealedKan";
            data["tile_ids"] = tiles;
        } else if (kind == "added_kan") {
            type = "DeclareAddedKan";
            data["tile_id"] = tiles.at(0);
        } else if (kind == "nuki") {
            type = "ExtractNorth";
            data["tile_id"] = tiles.at(0);
        } else if (kind == "ron") {
            type = "ClaimRon";
        } else if (kind == "tsumo") {
            type = "ClaimTsumo";
        } else if (kind == "draw") {
            type = "AbortForNineTerminals";
        } else if (kind == "skip") {
            type = "PassCall";
        } else {
            throw std::runtime_error("Unsupported structured riichi action: " + std::string(kind));
        }
        return DumpJson(Json{{"version", 2}, {"type", std::move(type)}, {"data", std::move(data)}});
    }

    NetworkMessage DecodePlatformFrame(const std::string_view payload) {
        const auto value = Json::parse(payload.begin(), payload.end(),
            [](int depth, Json::parse_event_t, Json &) {
                if (depth > 12) throw std::runtime_error("Platform message nesting exceeds limit");
                return true;
            });
        if (!value.is_object() || value.size() != 3 || value.at("version") != 2 || !value.at("data").is_object() ||
            value.at("data").size() > 256) throw std::runtime_error("Invalid platform message");
        auto type = value.at("type").get<std::string>();
        if (type.empty() || type.size() > 64) throw std::runtime_error("Invalid platform message type");
        return {std::move(type), value.at("data").get<std::map<std::string, std::string>>()};
    }

    DecodedPlatformFrame DecodePlatformPayload(const std::string_view payload) {
        const auto value = Json::parse(payload.begin(), payload.end(),
            [](int depth, Json::parse_event_t, Json &) {
                if (depth > 12) throw std::runtime_error("Platform message nesting exceeds limit");
                return true;
            });
        if (!value.is_object() || value.size() != 3 || value.at("version") != 2 || !value.at("data").is_object() ||
            value.at("data").size() > 256) throw std::runtime_error("Invalid platform message");
        auto type = value.at("type").get<std::string>();
        if (type.empty() || type.size() > 64) throw std::runtime_error("Invalid platform message type");
        const auto &data = value.at("data");
        if (auto structured = TryDecodeStructuredEvent(type, data)) {
            return {type, std::move(structured), {}};
        }
        return {type, std::nullopt, {type, data.get<std::map<std::string, std::string>>()}};
    }

    NetworkMessage PlatformCommand(NetworkMessage message) {
        auto &data = message.attributes;
        if (message.tag == "CHAT") {
            constexpr std::string_view prefix = "%2Flobby%20";
            const auto text = Take(data, "text");
            if (text.compare(0, prefix.size(), prefix) != 0) throw std::runtime_error("Invalid lobby navigation");
            message.tag = data.count("epoch") ? "EnterLobby" : "ConfirmCurrentLobby";
            data.emplace("room_number", text.substr(prefix.size()));
            return message;
        }
        if (message.tag == "CS") {
            message.tag = "EnterContest";
            Rename(data, "target", "contest_id");
            return message;
        }
        if (message.tag == "JOIN") {
            const auto fields = data.extract("t");
            if (fields.empty()) {
                if (data.count("type")) {
                    message.tag = "ReserveMatch";
                    Rename(data, "type", "rule_type");
                } else message.tag = data.count("lobby") ? "CancelReservations" : "CancelQueue";
                return message;
            }
            const auto &value = fields.mapped();
            const auto comma = value.find(',');
            if (comma == std::string::npos) throw std::runtime_error("Invalid queue request");
            const auto room = value.substr(0, comma);
            const auto type = value.substr(comma + 1);
            if (data.count("lobby")) {
                message.tag = "ReserveMatch";
                data.emplace("room_number", room);
                data.emplace("rule_type", type);
            } else if (room == "0") {
                message.tag = "StartPractice";
                data.emplace("queue_id", type);
            } else {
                message.tag = "JoinFriendRoomQueue";
                data.emplace("room_number", room);
            }
            return message;
        }
        if (message.tag == "D" || message.tag == "REACH") {
            const bool discard = message.tag == "D";
            message.tag = discard ? "DiscardTile" : "DeclareRiichi";
            Rename(data, discard ? "p" : "hai", "tile_id");
            return message;
        }
        if (message.tag == "N") {
            const auto type = data.extract("type");
            const std::string_view code = type.empty() ? std::string_view{} : type.mapped();
            const auto it = std::find_if(std::begin(kCalls), std::end(kCalls),
                [&](const Name &pair) { return pair.first == code; });
            if (it == std::end(kCalls)) throw std::runtime_error("Unknown platform call");
            message.tag = it->second;
            Rename(data, "hai", "tile_id");
            Rename(data, "hai0", "first_hand_tile_id");
            Rename(data, "hai1", "second_hand_tile_id");
            return message;
        }
        for (const auto &[tag, name]: kMessages) {
            if (tag == message.tag) {
                message.tag = name;
                return message;
            }
        }
        throw std::runtime_error("Unknown platform request");
    }

    NetworkMessage PlatformEvent(NetworkMessage message) {
        if (message.tag == "LobbyEntered") {
            message.tag = "CHAT";
            return message;
        }
        if (message.tag == "ContestSnapshot" || message.tag == "PracticeLobbySnapshot") {
            message.tag = "CS";
            return message;
        }
        if (message.tag == "TileDrawn" || message.tag == "TileDiscarded") {
            const auto seat = Take(message.attributes, "seat");
            if (seat.size() != 1 || seat.front() < '0' || seat.front() > '3')
                throw std::runtime_error("Invalid platform seat");
            const auto index = static_cast<unsigned>(seat.front() - '0');
            const bool draw = message.tag == "TileDrawn";
            const bool from_draw = !draw && Take(message.attributes, "from_draw") == "1";
            message.tag.assign(1, (draw ? "TUVW" : from_draw ? "defg" : "DEFG")[index]);
            if (message.attributes.count("tile_id")) message.tag += Take(message.attributes, "tile_id");
            return message;
        }
        if (message.tag == "RiichiMeldResolved") {
            message.tag = "N";
            return message;
        }
        if (message.tag == "LegacyMatchEvent") {
            message.tag = Take(message.attributes, "event_tag");
            return message;
        }
        for (const auto &[tag, name]: kMessages) {
            if (name == message.tag) {
                message.tag = tag;
                return message;
            }
        }
        throw std::runtime_error("Unknown platform event");
    }

    bool ValidResumeToken(const std::string_view token) {
        return token.size() == 64 && std::all_of(token.begin(), token.end(), [](const char c) {
            return (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f');
        });
    }

    std::optional<PlatformResume> ReadPlatformResume(const std::filesystem::path &config) {
        const auto file = ResumeFile(config);
        std::error_code ec;
        const auto size = std::filesystem::file_size(file, ec);
        if (ec || size == 0 || size > kMaximumResumeBytes) return std::nullopt;
        std::ifstream input(file, std::ios::binary);
        std::vector<BYTE> encrypted(static_cast<std::size_t>(size));
        if (!input.read(reinterpret_cast<char *>(encrypted.data()), static_cast<std::streamsize>(encrypted.size())))
            return std::nullopt;
        DATA_BLOB source{static_cast<DWORD>(encrypted.size()), encrypted.data()}, clear{};
        if (!CryptUnprotectData(&source, nullptr, nullptr, nullptr, nullptr, CRYPTPROTECT_UI_FORBIDDEN, &clear))
            return std::nullopt;
        std::unique_ptr<BYTE, LocalFreeBuffer> release(clear.pbData);
        try {
            const auto document = Json::parse(clear.pbData, clear.pbData + clear.cbData);
            const auto port = document.at("port").get<int>();
            PlatformResume saved{document.at("host").get<std::string>(), document.at("identity").get<std::string>(),
                                 document.at("resume_token").get<std::string>(), static_cast<unsigned>(port)};
            if (document.at("version") == 1 && port >= 1 && port <= 65535 && !saved.host.empty() &&
                saved.host.size() <= 253 && !saved.identity.empty() && ValidResumeToken(saved.token)) return saved;
        } catch (const Json::exception &) { }
        return std::nullopt;
    }

    void SavePlatformResume(const std::filesystem::path &config, const PlatformResume &saved) {
        auto text = Json{{"version", 1}, {"host", saved.host}, {"port", saved.port},
                         {"identity", saved.identity}, {"resume_token", saved.token}}.dump();
        DATA_BLOB source{static_cast<DWORD>(text.size()), reinterpret_cast<BYTE *>(text.data())}, encrypted{};
        if (!CryptProtectData(&source, nullptr, nullptr, nullptr, nullptr, CRYPTPROTECT_UI_FORBIDDEN, &encrypted))
            throw std::runtime_error("Cannot protect saved platform credential");
        std::unique_ptr<BYTE, LocalFreeBuffer> release(encrypted.pbData);
        const auto file = ResumeFile(config);
        auto temporary = file;
        temporary += L".tmp";
        {
            std::ofstream output(temporary, std::ios::binary | std::ios::trunc);
            output.write(reinterpret_cast<const char *>(encrypted.pbData), encrypted.cbData);
            output.close();
            if (!output) throw std::runtime_error("Cannot write saved platform session");
        }
        if (!MoveFileExW(temporary.c_str(), file.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
            throw std::runtime_error("Cannot replace saved platform session");
    }

    void RemovePlatformResume(const std::filesystem::path &config, const std::string_view token) {
        if (config.empty() || !ValidResumeToken(token)) return;
        const auto saved = ReadPlatformResume(config);
        if (saved && saved->token == token) std::filesystem::remove(ResumeFile(config));
    }
}
