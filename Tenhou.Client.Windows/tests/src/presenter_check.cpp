#include "hand_projection.hpp"
#include "settlement_sequencer.hpp"
#include "table_render_frame.hpp"
#include "table_sequencer.hpp"
#include "tile_geometry.hpp"
#include <algorithm>
#include <filesystem>
#include <iostream>
#include <optional>
#include <stdexcept>
#include <vector>

namespace {
    void Check(const bool ok, const char *message) {
        if (!ok) throw std::runtime_error(message);
    }

    void CheckTileGeometryAndHandProjection(const std::filesystem::path &resources) {
        using namespace tenhou;
        TileGeometryCatalog geometry;
        geometry.Load(resources, 1440);
        Check(geometry.loaded() && geometry.width() == 1440, "TileGeometryCatalog failed to load HD packs");

        // Flower, standing hand, sideways meld, and 18-stack wall geometry without GDI+.
        const auto hand0 = geometry.Bounds({'t', 0, 16, 0}, true);
        const auto flower = geometry.Bounds({'n', 0, 136, 0, 0, 0, false, false, "flower"}, true);
        Check(hand0.width > 40 && hand0.height > 60 && flower.width > 30 && flower.height > 30,
              "Unexpected tile sprite bounds");
        Check(geometry.OpaqueAt({'t', 0, 16, 0}, true, hand0.width / 2, hand0.height / 2),
              "Center of standing hand tile must be opaque");

        // Suit ordering (FUN_00488220) + manual insertion gap remapping (FUN_00488650).
        OnlineState online;
        online.started = online.initialized = true;
        online.events = 1;
        online.last_event = "INIT";
        // Hold only man (0, 4) and sou (72, 76) -> absent pin (suit 1) moves to back of suit_order.
        online.players[0].known_hand = {72, 0, 76, 4};
        online.players[0].drawn_tile = -1;

        HandProjection projection;
        auto state = projection.Project(online);
        Check(state.players[0].hand == std::vector({0, 4, 72, 76}),
              "Initial two-suit hand order mismatch");

        // Draw a pin tile (36): suit_order now has all 3 suits so pin stays at the rightmost suit group after sort.
        online.events = 2;
        online.last_event = "T36";
        online.players[0].known_hand.push_back(36);
        online.players[0].drawn_tile = 36;
        state = projection.Project(online);
        Check(state.players[0].hand == std::vector({0, 4, 72, 76, 36}) &&
                  state.players[0].drawn_tile == 36,
              "Separated drawn tile must stay at the end");

        // Manual drag: move drawn tile 36 before 72 -> disables auto_sort and remaps drawn gap to new back (76).
        ReplayState before, after;
        Check(projection.MoveHandTile(36, 72, online, &before, &after) && !projection.auto_sort(),
              "Manual tile move did not disable auto_sort");
        Check(after.players[0].hand == std::vector({0, 4, 36, 72, 76}) &&
                  after.players[0].drawn_tile == 76,
              "Manual insertion did not remap display drawn slot to back");

        // Re-enabling auto_sort restores sorted order (man, sou, pin because pin was previously absent) + separated draw.
        Check(projection.SetAutoSort(true, online, &before, &after) && projection.auto_sort(),
              "Re-enabling auto_sort failed");
        Check(after.players[0].hand == std::vector({0, 4, 72, 76, 36}) &&
                  after.players[0].drawn_tile == 36,
              "Suit order after absent-suit promotion did not keep pin behind sou");

        // Hit-testing in non-integer fitted viewport, including raised selection offset.
        const CanvasRect viewport{13, 9, 13 + 1197, 9 + 897};
        const auto fitted = FitNativeCanvasBounds(viewport, 1440);
        const auto origin0 = geometry.Origin({'t', 0, 0, 0}, true);
        const int center_x = fitted.left + (origin0.first + hand0.width / 2) * (fitted.right - fitted.left) / 1440;
        const int center_y = fitted.top + (origin0.second + hand0.height / 2) * (fitted.bottom - fitted.top) / 1080;
        Check(projection.HitTile(viewport, online, geometry, center_x, center_y) == 0,
              "Headless HitTile missed first hand tile");
        Check(projection.HitTile(viewport, online, geometry, 2, 2) == -1,
              "Headless HitTile matched outside fitted canvas");

        // HandColor classification checks for Riichi and Variant exchange.
        const TableTile first_tile{'t', 0, 0, 0};
        Check(HandProjection::ClassifyTile(first_tile, true, false, false, 0, {4}, {}, false, true) ==
                  HandColor::UnavailableHover,
              "Restricted unplayable hovered tile should be UnavailableHover");
        Check(HandProjection::ClassifyTile(first_tile, true, false, true, 0, {0, 4}, {0}, true, false) ==
                  HandColor::Exchange,
              "Selected variant exchange tile should use Exchange highlight");
    }

    void CheckSettlementSequencer() {
        using namespace tenhou;

        // 1. Riichi win with ura dora (id 53 -> 1200ms pause before ura reveal) + mid-flight cancel stop_sound.
        {
            SettlementSequencer seq;
            seq.SetSoundEnabled(true, 1000);
            seq.SetAnimationEnabled(true, 1000);
            SettlementState state;
            SettlementReceipt win;
            win.who = 0;
            win.has_yaku = true;
            win.dora = {16};
            win.ura = {20};
            win.yaku = {{1, 1}, {52, 1}, {53, 1}};
            state.receipts = {win};
            state.has_final = true;

            SettlementEffects init_fx;
            Check(seq.SetState(state, {"A", "B", "C", "D"}, true, 1000, init_fx), "SetState rejected new state");
            auto open_fx = seq.SetVisible(true, 1000);
            Check(seq.Animating() && open_fx.sounds == std::vector<unsigned>{101} &&
                      open_fx.presentation_timer_ms == std::optional{10u},
                  "Riichi settlement did not emit opening sound 101 and 10ms timer");

            // 30 frames to reveal yaku[0] (id 1), then 54 frames to hit ura pause before id 53!
            // Wait: display yaku has {1, 52, 53} (3 items):
            // tick 30 -> reveals yaku[0] (1), next is yaku[1] (52) -> presentation_frames = 55.
            for (int i = 0; i < 29; ++i) Check(seq.PresentationTick(1010).sounds.empty(), "Early yaku 0 sound");
            auto y0 = seq.PresentationTick(1300);
            Check(seq.shown_yaku() == 1 && y0.sounds == std::vector<unsigned>{109}, "First yaku sound mismatch");

            // Next 55 ticks -> reveals yaku[1] (52), next is yaku[2] (53) -> presentation_frames = 54!
            for (int i = 0; i < 54; ++i) seq.PresentationTick(1400);
            auto y1 = seq.PresentationTick(1850);
            Check(seq.shown_yaku() == 2 && y1.sounds == std::vector<unsigned>{109} && seq.UraPending(),
                  "Dora row revealed ura prematurely");

            // Next 54 ticks -> hits `next_ura && !ura_pause_done_` and requests 1200ms timer!
            for (int i = 0; i < 53; ++i) seq.PresentationTick(2000);
            auto ura_wait = seq.PresentationTick(2400);
            Check(ura_wait.presentation_timer_ms == std::optional{1200u} &&
                      ura_wait.sounds.empty() && seq.UraPending(),
                  "Missing 1200ms native pause before ura dora row");

            // Next tick after 1200ms reveals ura row (id 53) and flips ura!
            auto y2 = seq.PresentationTick(3600);
            Check(seq.shown_yaku() == 3 && !seq.UraPending() && y2.sounds == std::vector<unsigned>{109},
                  "Ura row did not reveal after 1200ms pause");

            // Final 12 frames settle totals and emit notify_presentation_done.
            for (int i = 0; i < 11; ++i) seq.PresentationTick(3700);
            auto done = seq.PresentationTick(3800);
            Check(!seq.Animating() && seq.Complete() && done.notify_presentation_done &&
                      done.presentation_timer_ms == std::optional{0u} && seq.EnterFinalLabel(),
                  "Riichi receipt did not complete cleanly or set END label");

            // Confirm advances to FinalPage -> plays SE_GAMEEND (115) and notifies BGM_GAME9.
            auto to_final = seq.Confirm(4000);
            Check(seq.FinalPage() && to_final.sounds == std::vector<unsigned>{115} && to_final.notify_bgm_changed,
                  "Entering final page did not play 115 or notify BGM");
        }

        // 2. Yakuman sound (111 + 109) & mid-animation cancel stop_sound.
        {
            SettlementSequencer seq;
            seq.SetSoundEnabled(true, 0);
            SettlementState state;
            SettlementReceipt yakuman;
            yakuman.who = 0;
            yakuman.yakuman = {47};
            state.receipts = {yakuman};
            SettlementEffects fx;
            seq.SetState(state, {}, true, 0, fx);
            auto open_fx = seq.SetVisible(true, 0);
            Check(open_fx.sounds.empty(), "Yakuman must not play normal opening sound 101");
            for (int i = 0; i < 29; ++i) seq.PresentationTick(10);
            auto reveal = seq.PresentationTick(300);
            Check(reveal.sounds == std::vector<unsigned>({111, 109}), "Yakuman did not play 111 + 109");
            auto cancel = seq.SetVisible(false, 310);
            Check(cancel.stop_sound, "Hiding active settlement presentation must stop active audio");
        }

        // 3. Audio-only reveal when animation=false & sound=true, then 5s countdown pause shift & 102 ticks.
        {
            SettlementSequencer seq;
            seq.SetAnimationEnabled(false, 0);
            seq.SetSoundEnabled(true, 0);
            seq.SetContinuation(true, 0);
            SettlementState state;
            SettlementReceipt win;
            win.generic = true;
            win.who = 0;
            win.entries = {{"清一色"}};
            state.receipts = {win};
            SettlementEffects fx;
            seq.SetState(state, {}, false, 1000, fx);
            auto open_fx = seq.SetVisible(true, 1000);
            Check(seq.Animating() && open_fx.sounds == std::vector<unsigned>{101} && seq.confirm_deadline() == 0,
                  "Audio-enabled win receipt must finish sound reveal before starting 5s countdown");
            for (int i = 0; i < 29; ++i) seq.PresentationTick(1010);
            Check(seq.PresentationTick(1300).sounds == std::vector<unsigned>{109}, "Generic pattern sound 109 missing");
            for (int i = 0; i < 11; ++i) seq.PresentationTick(1400);
            auto ready_fx = seq.PresentationTick(1500);
            Check(!seq.Animating() && seq.confirm_seconds() == 5 && seq.confirm_deadline() == 6500 &&
                      ready_fx.sounds == std::vector<unsigned>{102},
                  "Initial 5s countdown or sound 102 missing after audio reveal");

            // Pause at t=2000 for 3500ms -> deadline shifts from 6500 to 10000, ticks while paused do nothing.
            seq.SetPaused(true, 2000);
            Check(seq.ConfirmTick(7000).sounds.empty() && !seq.ConfirmTick(7000).confirm_finished,
                  "Paused countdown fired early");
            seq.SetPaused(false, 5500);
            Check(seq.confirm_deadline() == 10000, "Pause duration did not shift confirm deadline");

            auto tick4 = seq.ConfirmTick(6001);
            Check(seq.confirm_seconds() == 4 && tick4.sounds == std::vector<unsigned>{102},
                  "Countdown decrement to 4s did not play 102");
            auto finish = seq.ConfirmTick(10000);
            Check(finish.confirm_finished && seq.confirm_deadline() == 0,
                  "Expired countdown did not finish confirmation");
        }
    }

    void CheckReplayAndOnlineSequencers(const std::filesystem::path &resources) {
        using namespace tenhou;
        TileGeometryCatalog geometry;
        geometry.Load(resources, 1440);

        // 1. Headless ReplayTableSequencer: INIT -> match intro -> opening -> draw flight -> 28-tick RYUUKYOKU flip.
        {
            ReplayTableSequencer seq;
            seq.set_sound_enabled(true);
            seq.set_animation_enabled(true);
            const char *xml =
                "<mjloggm ver=\"2.3\">"
                "<GO type=\"9\" />"
                "<INIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
                "hai0=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" "
                "hai1=\"1,5,9,13,17,21,25,29,33,37,41,45,49\" "
                "hai2=\"2,6,10,14,18,22,26,30,34,38,42,46,50\" "
                "hai3=\"3,7,11,15,19,23,27,31,35,39,43,47,51\" />"
                "<T56 />"
                "<D56 />"
                "<RYUUKYOKU sc=\"250,15,250,-5,250,-5,250,-5\" hai0=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" />"
                "</mjloggm>";
            seq.SetSession(std::make_unique<ReplaySession>(ReplayLog::Parse(xml)), {1});
            ReplaySequencerEffects start_fx;
            Check(seq.Start(500, 1000, true, start_fx) && seq.playing(), "ReplayTableSequencer failed to start");

            // Step GO (0) then INIT (1) via PlaybackTick -> triggers match intro + opening!
            auto go_fx = seq.PlaybackTick(500, 1440, true, 1500, 1500.0, false, false, false, [&] { return &geometry; });
            Check(go_fx.update_ui && !go_fx.begin_match_intro, "GO should not start match intro");
            auto init_fx = seq.PlaybackTick(500, 1440, true, 2000, 2000.0, false, false, false, [&] { return &geometry; });
            Check(init_fx.begin_match_intro && init_fx.intro_type == 9 && seq.opening().Active() &&
                      init_fx.play_sounds.empty(),
                  "Replay INIT while playing should defer 112 until match intro finishes");

            auto intro_done = seq.OnMatchIntroFinished(2500.0);
            Check(intro_done.play_sounds == std::vector<unsigned>{112}, "Match intro completion did not play 112");
            for (int tick = 1; tick <= 400 && seq.opening().Active(); ++tick)
                seq.OpeningTick(2500.0 + tick * kTableTickMs, false);
            Check(!seq.opening().Active(), "Headless replay opening did not complete");

            // Advance T56 -> starts draw flight!
            auto draw_fx = seq.Advance(500, 1440, true, 3000, 3000.0, [&] { return &geometry; });
            Check(seq.presentation().Active() && draw_fx.dirty_table == false,
                  "Replay draw transition did not start");

            // Advance D56 then RYUUKYOKU -> 28-tick draw-end slot reveal!
            seq.Advance(500, 1440, true, 3250, 3250.0, [&] { return &geometry; });
            auto draw_end_fx = seq.Advance(500, 1440, true, 3500, 3500.0, [&] { return &geometry; });
            Check(seq.draw_end_ticks() == 28 && !seq.show_results(), "RYUUKYOKU did not arm 28-tick tenpai flip");
            ReplaySequencerEffects flip_acc;
            for (int i = 0; i < 28; ++i) flip_acc.Merge(seq.EffectsTick());
            Check(seq.draw_end_ticks() == 0 && seq.show_results() && seq.consume_result_pending() &&
                      !flip_acc.play_sounds.empty() && flip_acc.play_sounds.front() == 104,
                  "28-tick RYUUKYOKU flip did not play 104 or reveal results at completion");
        }

        // 2. Headless OnlineTableSequencer: packet burst queueing, 41-tick opponent draw wait,
        //    1000ms auto-tsumogiri, 2s clock warning (108), and 134-tick + 2000ms AGARI delay.
        {
            OnlineTableSequencer seq;
            seq.set_sound_enabled(true);
            seq.set_animation_enabled(false);
            bool table_animating = false;
            bool settlement_scores_presented = false;
            unsigned draw_end_slots = 14;
            OnlineMotionCallbacks motion;
            motion.animating = [&] { return table_animating; };
            motion.set_draw_end_slots = [&](const unsigned slots) { draw_end_slots = slots; };
            motion.present_settlement = [&] { settlement_scores_presented = true; };

            LobbySession session;
            session.official = session.interactive_games = true;
            session.Connected("ID00000000-00000000", 'M');
            OnlineSequencerContext ctx;
            ctx.tick_ms = 1000;
            ctx.anim_ms = 1000.0;
            ctx.window_visible = true;

            auto feed = [&](const char *wire) {
                const auto msg = ParseNetworkMessage(wire, true);
                (void) session.Receive(msg);
                auto fx = seq.OnGameEvent(msg, session.snapshot, session.snapshot, ctx, motion);
                if (fx.intro.kind != OnlineIntroRequest::Kind::None) ctx.intro_active = true;
                fx.Merge(seq.SyncSnapshot(session.snapshot, session.snapshot, ctx, motion));
                return fx;
            };

            feed("<HELO uname=\"Player\" PF4=\"9,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />");
            feed("<LN n=\"A1A1A1A\" j=\"112A\" g=\"112A\" />");
            feed("<GO type=\"9\" lobby=\"0\" />");
            feed("<UN n0=\"A\" n1=\"B\" n2=\"C\" n3=\"D\" />");
            auto taikyoku = feed("<TAIKYOKU oya=\"0\" />");
            Check(ctx.intro_active && seq.start_barrier(), "TAIKYOKU did not enter intro barrier");
            auto intro_done = seq.OnMatchIntroFinished(session.snapshot, ctx, motion);
            ctx.intro_active = false;
            Check(!seq.start_barrier() && intro_done.confirm_match_start,
                  "Finishing official match intro did not clear barrier or confirm start");

            feed("<INIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
                 "hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" />");
            seq.opening().Cancel();

            // Self draw T56 + automatic tsumogiri enabled -> waits 1000ms before auto-submitting!
            seq.set_automatic(2, true); // tsumogiri
            auto self_draw = feed("<T56 />");
            Check(self_draw.auto_discard_timer_ms == std::optional{1000u},
                  "Self draw did not arm 1000ms automatic discard timer");
            ctx.tick_ms = 1999;
            Check(!seq.AutomaticAction(session.snapshot, ctx, false).submit_action.has_value(),
                  "Automatic tsumogiri fired before 1000ms");
            ctx.tick_ms = 2000;
            auto auto_sub = seq.AutomaticAction(session.snapshot, ctx, false);
            Check(auto_sub.submit_action.has_value(), "Automatic tsumogiri did not fire at 1000ms");
            session.SubmitAction(auto_sub.submit_action->first, auto_sub.submit_action->second);

            // Action clock warning at <= 2s plays sound 108 once per second!
            seq.set_automatic(2, false);
            feed("<D56 />");
            while (seq.QueueTimerNeeded()) seq.PresentationTick(session.snapshot, ctx, motion);

            // Queue burst: opponent draw <U /> immediately followed by opponent discard <e60 />!
            const auto u_msg = ParseNetworkMessage("<U />", true);
            (void) session.Receive(u_msg);
            const auto u_snap = session.snapshot;
            const auto e_msg = ParseNetworkMessage("<e60 />", true);
            (void) session.Receive(e_msg);
            const auto e_snap = session.snapshot;

            seq.OnGameEvent(u_msg, u_snap, e_snap, ctx, motion);
            seq.OnGameEvent(e_msg, e_snap, e_snap, ctx, motion);
            Check(seq.displaying() && seq.displayed().game.events == u_snap.game.events && seq.queue().size() == 1,
                  "Opponent draw/discard burst was not queued behind visible draw");
            for (int i = 0; i < 41; ++i) seq.PresentationTick(e_snap, ctx, motion);
            Check(seq.displayed().game.events == u_snap.game.events, "Opponent draw did not hold 41 think ticks");
            seq.PresentationTick(e_snap, ctx, motion);
            Check(seq.displayed().game.events == e_snap.game.events && seq.queue().empty(),
                  "Opponent discard did not pop after 41 think ticks");
            while (seq.QueueTimerNeeded()) seq.PresentationTick(e_snap, ctx, motion);
            Check(!seq.QueueTimerNeeded(), "Empty presentation queue did not disarm queue timer");

            // Feed V, f64, W, g68, then T72 + CLOCK ms=2500 -> check 2s warning sound 108!
            for (const char *step: {"<V />", "<f64 />", "<W />", "<g68 />"}) {
                feed(step);
                while (seq.QueueTimerNeeded()) seq.PresentationTick(session.snapshot, ctx, motion);
            }
            ctx.tick_ms = 5000;
            feed("<T72 />");
            while (seq.QueueTimerNeeded()) seq.PresentationTick(session.snapshot, ctx, motion);
            NetworkMessage clock_msg{"CLOCK", {{"ms", "2500"}, {"base_ms", "2500"}}};
            seq.OnGameEvent(clock_msg, session.snapshot, session.snapshot, ctx, motion);
            Check(seq.ClockTimerNeeded() && seq.FormatCountdown(session.snapshot, 5000) == "3+0",
                  "CLOCK 2500ms did not format as 3+0");
            ctx.tick_ms = 5600; // remaining 1900ms -> second == 2 -> plays 108!
            auto warn2 = seq.ActionClockTick(session.snapshot, ctx);
            Check(warn2.play_sounds == std::vector<unsigned>{108}, "Action clock at 2s did not play 108");
            Check(seq.ActionClockTick(session.snapshot, ctx).play_sounds.empty(),
                  "Action clock repeated 108 within the same second");

            // AGARI -> 2000ms result_timer_ms (FUN_004aad30) + pause shift!
            ctx.tick_ms = 6000;
            auto agari = feed("<AGARI who=\"0\" fromWho=\"0\" hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48,72\" "
                              "machi=\"72\" ten=\"30,4000,1\" yaku=\"0,1\" doraHai=\"52\" "
                              "sc=\"250,40,250,-20,250,-10,250,-10\" />");
            Check(seq.pause_ticks() == 0 && agari.result_timer_ms == std::optional{2000u} &&
                      seq.result_deadline() == 8000 && !seq.show_results(),
                  "AGARI did not set 2000ms result timer");

            // Table pause for 1500ms shifts result_deadline from 8000 to 9500!
            auto paused_snap = session.snapshot;
            paused_snap.table_paused = true;
            ctx.tick_ms = 6500;
            seq.SyncSnapshot(paused_snap, paused_snap, ctx, motion);
            ctx.tick_ms = 8000;
            paused_snap.table_paused = false;
            auto unpaused = seq.SyncSnapshot(paused_snap, paused_snap, ctx, motion);
            Check(seq.result_deadline() == 9500 && unpaused.result_timer_ms == std::optional{1500u},
                  "Table pause did not shift AGARI settlement deadline");
            ctx.tick_ms = 9500;
            auto expired = seq.ResultTimerExpired(session.snapshot, ctx, motion);
            Check(seq.show_results() && expired.settlement_sync.valid && expired.settlement_sync.show &&
                      settlement_scores_presented,
                  "AGARI result timer expiration did not show settlement and update table scores");

            // 3. Headless TableRenderFrame construction for online & replay scenes.
            HandProjection proj;
            TablePresentation pres;
            TableInteraction inter;
            inter.selected = {0, 4};
            inter.hovered = 8;
            inter.playable = {0, 4, 8};
            const auto online_frame = BuildOnlineTableRenderFrame(
                1440, {0, 0, 1200, 900}, session.snapshot.game, proj, geometry, pres,
                nullptr, &inter, &seq.captions(), false, true, true, true, 0.0, 96);
            Check(!online_frame.tiles.empty() && online_frame.tiles.size() == online_frame.tile_colors.size() &&
                      online_frame.state.relative_scores,
                  "BuildOnlineTableRenderFrame produced mismatched tiles/colors or lost relative_scores");
            (void) draw_end_slots;
        }
    }

    void CheckOriginDiscardClock() {
        using namespace tenhou;
        // 4. Origin client-side WC_ITEM_COUNT (0xfb8) timer:
        //    - Normal (5+10) draw: hidden for first 1s, shows 4+10..0+0, plays 108 at <=2s, auto-discards drawn tile.
        //    - Self meld (Pon/Chi, drawn_tile == -1): auto-discards rightmost legal hand tile on timeout.
        //    - Opponent discard call prompt ("skip" present): auto-passes on timeout.
        //    - Soku/fast (3+5) mode & +1s reserve bank replenishment on fast self-draw discard.
        OnlineMotionCallbacks motion;
        motion.animating = [] { return false; };

        auto make_session = [&](const int game_type, OnlineTableSequencer &seq, LobbySession &session,
                                OnlineSequencerContext &ctx) {
            seq.set_sound_enabled(true);
            seq.set_animation_enabled(false);
            session.official = session.interactive_games = true;
            session.Connected("ID00000000-00000000", 'M');
            ctx.tick_ms = 1000;
            ctx.anim_ms = 1000.0;
            ctx.window_visible = true;
            auto feed = [&](const std::string &wire) {
                const auto msg = ParseNetworkMessage(wire, true);
                (void) session.Receive(msg);
                auto fx = seq.OnGameEvent(msg, session.snapshot, session.snapshot, ctx, motion);
                if (fx.intro.kind != OnlineIntroRequest::Kind::None) ctx.intro_active = true;
                fx.Merge(seq.SyncSnapshot(session.snapshot, session.snapshot, ctx, motion));
                return fx;
            };
            feed("<HELO uname=\"Player\" PF4=\"9,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />");
            feed("<LN n=\"A1A1A1A\" j=\"112A\" g=\"112A\" />");
            feed("<GO type=\"" + std::to_string(game_type) + "\" lobby=\"0\" />");
            feed("<UN n0=\"A\" n1=\"B\" n2=\"C\" n3=\"D\" />");
            feed("<TAIKYOKU oya=\"0\" />");
            seq.OnMatchIntroFinished(session.snapshot, ctx, motion);
            ctx.intro_active = false;
            feed("<INIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
                 "hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" />");
            seq.opening().Cancel();
            return feed;
        };

        // 4a. Normal 5+10 self draw -> hidden <1s, 4+10..0+0, sound 108 at 0+2/0+1/0+0, timeout auto-discards drawn tile.
        {
            OnlineTableSequencer seq;
            LobbySession session;
            OnlineSequencerContext ctx;
            auto feed = make_session(9, seq, session, ctx);

            ctx.tick_ms = 2000;
            feed("<T72 />");
            while (seq.QueueTimerNeeded()) seq.PresentationTick(session.snapshot, ctx, motion);
            Check(seq.ClockTimerNeeded(), "Origin draw timer did not arm");
            Check(seq.FormatCountdown(session.snapshot, ctx.tick_ms).empty(),
                  "Origin draw timer should remain hidden before first 1000ms tick");

            // Tick 1..12 (4+10 .. 0+3): visible, dirty_board set, no warning sound yet.
            const char *expected_early[]{
                "4+10", "3+10", "2+10", "1+10", "0+10",
                "0+9", "0+8", "0+7", "0+6", "0+5", "0+4", "0+3"
            };
            for (const char *exp: expected_early) {
                ctx.tick_ms += 1000;
                const auto fx = seq.ActionClockTick(session.snapshot, ctx);
                Check(seq.FormatCountdown(session.snapshot, ctx.tick_ms) == exp,
                      (std::string("Unexpected Origin countdown text, expected ") + exp).c_str());
                Check(fx.dirty_board, "Origin countdown tick did not request board repaint");
                Check(fx.play_sounds.empty(), "Origin countdown played warning sound before 2s remaining");
                Check(!fx.submit_action.has_value(), "Origin countdown timed out prematurely");
            }

            // Tick 13..15 (0+2, 0+1, 0+0): plays sound 108 once per second.
            for (const char *exp: {"0+2", "0+1", "0+0"}) {
                ctx.tick_ms += 1000;
                const auto fx = seq.ActionClockTick(session.snapshot, ctx);
                Check(seq.FormatCountdown(session.snapshot, ctx.tick_ms) == exp,
                      (std::string("Unexpected warning countdown text, expected ") + exp).c_str());
                Check(fx.play_sounds == std::vector<unsigned>{108},
                      (std::string("Origin countdown did not play sound 108 at ") + exp).c_str());
                Check(!fx.submit_action.has_value(), "Origin countdown timed out before 0+0 elapsed");
            }

            // Tick 16 (total = -1000ms): timeout auto-discards drawn tile 72!
            ctx.tick_ms += 1000;
            const auto timeout_fx = seq.ActionClockTick(session.snapshot, ctx);
            Check(timeout_fx.submit_action.has_value(), "Origin draw timer did not auto-discard on timeout");
            const auto &choice = session.snapshot.actions.choices.at(timeout_fx.submit_action->second);
            Check(choice.kind == "discard" && choice.tiles == std::vector{72},
                  "Origin draw timer timeout did not discard the drawn tile (72)");
            Check(!seq.ClockTimerNeeded(), "Origin timer remained active after timeout");
        }

        // 4b. Soku/fast (3+5, type 0x40=64+1=65): reserve consumption, +1s replenishment on fast draw discard,
        //     and post-meld timeout auto-discarding rightmost hand tile (drawn_tile == -1).
        {
            OnlineTableSequencer seq;
            LobbySession session;
            OnlineSequencerContext ctx;
            auto feed = make_session(65, seq, session, ctx); // 0x40 Soku -> 3+5

            ctx.tick_ms = 2000;
            feed("<T72 />");
            while (seq.QueueTimerNeeded()) seq.PresentationTick(session.snapshot, ctx, motion);
            ctx.tick_ms = 3000;
            seq.ActionClockTick(session.snapshot, ctx);
            Check(seq.FormatCountdown(session.snapshot, ctx.tick_ms) == "2+5",
                  "Soku (type=65) timer did not start at 2+5 after 1s");

            // Burn 4 more seconds: 1+5, 0+5, 0+4, 0+3 -> reserve bank is now 3000ms.
            for (int i = 0; i < 4; ++i) {
                ctx.tick_ms += 1000;
                seq.ActionClockTick(session.snapshot, ctx);
            }
            Check(seq.origin_clock_reserve_ms() == 3000, "Soku reserve bank did not decrement to 3000ms");

            // Player manually discards 72 -> closes timer (acted after 1s, so no +1s replenishment).
            std::size_t discard72 = 0;
            for (std::size_t i = 0; i < session.snapshot.actions.choices.size(); ++i)
                if (session.snapshot.actions.choices[i].kind == "discard" &&
                    session.snapshot.actions.choices[i].tiles == std::vector{72})
                    discard72 = i;
            seq.Submit(discard72, session.snapshot, ctx, false);
            session.SubmitAction(session.snapshot.actions.revision, discard72);
            Check(seq.origin_clock_reserve_ms() == 3000, "Late discard should not replenish reserve bank");

            // Next turn: quick draw & discard within 500ms -> replenishes +1000ms (3000 -> 4000)!
            feed("<D72 />");
            for (const char *step: {"<U />", "<e60 />", "<V />", "<f64 />", "<W />", "<g68 />"}) {
                feed(step);
                while (seq.QueueTimerNeeded()) seq.PresentationTick(session.snapshot, ctx, motion);
            }
            ctx.tick_ms = 10000;
            feed("<T76 />");
            while (seq.QueueTimerNeeded()) seq.PresentationTick(session.snapshot, ctx, motion);
            ctx.tick_ms = 10500;
            std::size_t discard76 = 0;
            for (std::size_t i = 0; i < session.snapshot.actions.choices.size(); ++i)
                if (session.snapshot.actions.choices[i].kind == "discard" &&
                    session.snapshot.actions.choices[i].tiles == std::vector{76})
                    discard76 = i;
            seq.Submit(discard76, session.snapshot, ctx, false);
            session.SubmitAction(session.snapshot.actions.revision, discard76);
            Check(seq.origin_clock_reserve_ms() == 4000,
                  "Fast self-draw discard (<1s) did not replenish +1000ms reserve bank");

            // Simulate post-meld discard turn (drawn_tile == -1, hand 0..48, rightmost tile is 48) -> timeout discards 48!
            auto meld_snap = session.snapshot;
            meld_snap.game.players[0].drawn_tile = -1;
            meld_snap.game.players[0].known_hand = {0, 4, 8, 12, 16, 20, 24, 28, 32, 48};
            meld_snap.actions.revision += 10;
            meld_snap.actions.enabled = true;
            meld_snap.actions.pending.clear();
            meld_snap.actions.choices.clear();
            for (const int t: meld_snap.game.players[0].known_hand) {
                OnlineAction action;
                action.kind = "discard";
                action.tiles = {t};
                meld_snap.actions.choices.push_back(std::move(action));
            }
            ctx.tick_ms = 20000;
            seq.SyncSnapshot(meld_snap, meld_snap, ctx, motion);
            Check(seq.ClockTimerNeeded(), "Post-meld discard turn did not arm Origin timer");
            // 3s base + 4s reserve = 7s; ticks 1..7 show 2+4..0+0, tick 8 times out!
            OnlineSequencerEffects meld_timeout;
            for (int i = 0; i < 8; ++i) {
                ctx.tick_ms += 1000;
                meld_timeout = seq.ActionClockTick(meld_snap, ctx);
            }
            Check(meld_timeout.submit_action.has_value(), "Post-meld timer did not auto-discard on timeout");
            const auto &meld_choice = meld_snap.actions.choices.at(meld_timeout.submit_action->second);
            Check(meld_choice.kind == "discard" && meld_choice.tiles == std::vector{48},
                  "Post-meld timeout did not discard the rightmost hand tile (48)");

            // Call prompt with "skip" -> timeout auto-submits "skip"!
            auto call_snap = meld_snap;
            call_snap.actions.revision += 1;
            call_snap.actions.choices.clear();
            {
                OnlineAction pon;
                pon.kind = "pon";
                pon.tiles = {4, 5};
                call_snap.actions.choices.push_back(std::move(pon));
                OnlineAction skip;
                skip.kind = "skip";
                call_snap.actions.choices.push_back(std::move(skip));
            }
            ctx.tick_ms = 40000;
            seq.SyncSnapshot(call_snap, call_snap, ctx, motion);
            OnlineSequencerEffects call_timeout;
            // Reserve bank is now 0ms, base is 3000ms -> ticks 1..3 show 2+0..0+0, tick 4 times out!
            for (int i = 0; i < 4; ++i) {
                ctx.tick_ms += 1000;
                call_timeout = seq.ActionClockTick(call_snap, ctx);
            }
            Check(call_timeout.submit_action.has_value(), "Call prompt timer did not auto-pass on timeout");
            Check(call_snap.actions.choices.at(call_timeout.submit_action->second).kind == "skip",
                  "Call prompt timeout did not submit skip");
        }
    }

    void CheckXmlPresentationPath() {
        using namespace tenhou;
        // Fixed XML sequence: compare accepted animation tags/counts, REINIT restore,
        // silent recovery, hidden window, CLOCK, settlement, and the next INIT.
        OnlineTableSequencer seq;
        seq.set_sound_enabled(true);
        seq.set_animation_enabled(false);
        OnlineMotionCallbacks motion;
        motion.animating = [] { return false; };
        std::vector<std::string> accepted;
        motion.accept = [&](const OnlineState &, const ReplayEvent &event, bool, double) {
            accepted.push_back(event.tag);
        };

        LobbySession session;
        session.official = session.interactive_games = session.recover_games = true;
        session.Connected("ID00000000-00000000", 'M');
        OnlineSequencerContext ctx;
        ctx.tick_ms = 1000;
        ctx.anim_ms = 1000.0;
        ctx.window_visible = true;

        auto drain = [&] {
            while (seq.QueueTimerNeeded()) seq.PresentationTick(session.snapshot, ctx, motion);
        };
        auto feed = [&](const char *wire) {
            const auto msg = ParseNetworkMessage(wire, true);
            (void) session.Receive(msg);
            auto fx = seq.OnGameEvent(msg, session.snapshot, session.snapshot, ctx, motion);
            if (fx.intro.kind != OnlineIntroRequest::Kind::None) ctx.intro_active = true;
            fx.Merge(seq.SyncSnapshot(session.snapshot, session.snapshot, ctx, motion));
            drain();
            return fx;
        };
        auto nonempty = [&] {
            std::vector<std::string> tags;
            for (const auto &tag: accepted)
                if (!tag.empty()) tags.push_back(tag);
            return tags;
        };

        feed("<HELO uname=\"Player\" PF4=\"9,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />");
        feed("<LN n=\"A1A1A1A\" j=\"112A\" g=\"112A\" />");
        feed("<GO type=\"9\" lobby=\"0\" />");
        feed("<UN n0=\"A\" n1=\"B\" n2=\"C\" n3=\"D\" />");
        auto taikyoku = feed("<TAIKYOKU oya=\"0\" />");
        Check(ctx.intro_active && seq.start_barrier(), "XML TAIKYOKU did not enter the match intro barrier");
        auto intro_done = seq.OnMatchIntroFinished(session.snapshot, ctx, motion);
        ctx.intro_active = false;
        Check(!seq.start_barrier() && intro_done.confirm_match_start,
              "Finishing XML match intro did not confirm start");

        auto init = feed("<INIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
                         "hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" />");
        Check(seq.opening().Active(), "Visible INIT was silenced and skipped the opening animation");
        Check(nonempty() == std::vector<std::string>{"INIT"}, "INIT accept count/order mismatch");
        Check(std::find(init.play_sounds.begin(), init.play_sounds.end(), 112u) != init.play_sounds.end(),
              "Visible East-1 INIT did not play opening sound 112");
        seq.opening().Cancel();

        auto draw = feed("<T56 />");
        Check(nonempty() == std::vector<std::string>({"INIT", "T56"}), "Self draw accept order mismatch");
        Check(std::find(draw.play_sounds.begin(), draw.play_sounds.end(), 0x69u) != draw.play_sounds.end(),
              "Self draw did not play SE_KACHI2");
        const auto discard_index = [&] {
            for (std::size_t i = 0; i < session.snapshot.actions.choices.size(); ++i)
                if (session.snapshot.actions.choices[i].kind == "discard" &&
                    session.snapshot.actions.choices[i].tiles == std::vector{56})
                    return i;
            throw std::runtime_error("Missing discard choice 56");
        }();
        auto submitted = seq.Submit(discard_index, session.snapshot, ctx, false);
        Check(submitted.submit_action.has_value(), "Local discard submit was dropped");
        const auto wire = session.SubmitAction(submitted.submit_action->first, submitted.submit_action->second);
        Check(wire == std::vector<std::string>{"<D p=\"56\" />"}, "Discard did not send one XML D");
        auto receipt = feed("<D56 />");
        Check(nonempty() == std::vector<std::string>({"INIT", "T56", "D56"}), "Discard receipt accept order mismatch");
        Check(std::find(receipt.play_sounds.begin(), receipt.play_sounds.end(), 0x67u) != receipt.play_sounds.end(),
              "Discard receipt did not play SE_DA");

        const auto u_msg = ParseNetworkMessage("<U />", true);
        (void) session.Receive(u_msg);
        const auto u_snap = session.snapshot;
        const auto e_msg = ParseNetworkMessage("<e60 />", true);
        (void) session.Receive(e_msg);
        const auto e_snap = session.snapshot;
        seq.OnGameEvent(u_msg, u_snap, e_snap, ctx, motion);
        seq.OnGameEvent(e_msg, e_snap, e_snap, ctx, motion);
        Check(seq.displaying() && seq.displayed().game.events == u_snap.game.events && seq.queue().size() == 1,
              "XML opponent draw/discard burst was not queued");
        Check(nonempty() == std::vector<std::string>({"INIT", "T56", "D56", "U"}),
              "Queued opponent discard replaced the visible draw");
        for (int i = 0; i < 41; ++i) seq.PresentationTick(e_snap, ctx, motion);
        Check(seq.displayed().game.events == u_snap.game.events, "XML opponent draw lost its 41-tick wait");
        seq.PresentationTick(e_snap, ctx, motion);
        Check(nonempty() == std::vector<std::string>({"INIT", "T56", "D56", "U", "e60"}),
              "Queued opponent discard never presented");
        drain();

        for (const char *step: {"<V />", "<f64 />", "<W />", "<g68 />"}) feed(step);
        ctx.tick_ms = 5000;
        feed("<T72 />");
        Check(nonempty() == std::vector<std::string>({"INIT", "T56", "D56", "U", "e60", "V", "f64", "W", "g68", "T72"}),
              "Fixed XML sequence accept order/count mismatch");

        NetworkMessage clock_msg{"CLOCK", {{"ms", "2500"}, {"base_ms", "2500"}}};
        seq.OnGameEvent(clock_msg, session.snapshot, session.snapshot, ctx, motion);
        Check(seq.ClockTimerNeeded() && seq.FormatCountdown(session.snapshot, 5000) == "3+0",
              "XML CLOCK 2500ms did not format as 3+0");
        ctx.tick_ms = 5600;
        auto warn = seq.ActionClockTick(session.snapshot, ctx);
        Check(warn.play_sounds == std::vector<unsigned>{108}, "XML action clock at 2s did not play 108");

        const auto before_reinit = accepted.size();
        auto reinit = feed("<REINIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
                           "hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" kawa0=\"56\" kawa1=\"60\" />");
        Check(!reinit.submit_action.has_value(), "REINIT resubmitted a confirmed action");
        Check(session.snapshot.actions.pending.empty(), "REINIT left a pending action");
        std::size_t replayed = 0;
        for (std::size_t i = before_reinit; i < accepted.size(); ++i)
            if (!accepted[i].empty()) ++replayed;
        Check(replayed == 0, "REINIT replayed historical draw/discard animations");
        Check(accepted.size() == before_reinit + 1 && accepted.back().empty(),
              "REINIT did not restore the board with a single non-animated accept");
        Check(!seq.opening().Active() && seq.queue().empty(), "REINIT restarted opening or kept the event queue");

        auto hidden = session.snapshot;
        ctx.window_visible = false;
        const auto hidden_before = accepted.size();
        const auto t_hidden = ParseNetworkMessage("<T80 />", true);
        // Keep the live session on the restored hand; only the sequencer sees a hidden window.
        auto hidden_fx = seq.OnGameEvent(t_hidden, hidden, hidden, ctx, motion);
        Check(accepted.size() == hidden_before && hidden_fx.play_sounds.empty() && seq.queue().empty(),
              "Hidden window still animated or sounded a live draw");
        ctx.window_visible = true;

        auto silent = session.snapshot;
        silent.recovering = silent.silent_recovery = true;
        const auto silent_before = accepted.size();
        auto silent_fx = seq.OnGameEvent(ParseNetworkMessage("<T80 />", true), silent, silent, ctx, motion);
        Check(accepted.size() == silent_before && silent_fx.play_sounds.empty() && !silent_fx.submit_action.has_value(),
              "Silent recovery presented or resubmitted a live event");

        auto live_draw = feed("<T72 />");
        Check(nonempty().back() == "T72", "Post-REINIT live draw was silenced");
        (void) live_draw;
        const auto discard72 = [&] {
            for (std::size_t i = 0; i < session.snapshot.actions.choices.size(); ++i)
                if (session.snapshot.actions.choices[i].kind == "discard" &&
                    session.snapshot.actions.choices[i].tiles == std::vector{72})
                    return i;
            throw std::runtime_error("Missing discard choice 72");
        }();
        seq.Submit(discard72, session.snapshot, ctx, false);
        session.SubmitAction(session.snapshot.actions.revision, discard72);
        feed("<D72 />");

        ctx.tick_ms = 8000;
        const auto ryuukyoku = ParseNetworkMessage("<RYUUKYOKU sc=\"250,0,250,0,250,0,250,0\" />", true);
        (void) session.Receive(ryuukyoku);
        auto draw_end = seq.OnGameEvent(ryuukyoku, session.snapshot, session.snapshot, ctx, motion);
        draw_end.Merge(seq.SyncSnapshot(session.snapshot, session.snapshot, ctx, motion));
        while (seq.QueueTimerNeeded() && seq.draw_end_ticks() == 0)
            seq.PresentationTick(session.snapshot, ctx, motion);
        Check(seq.draw_end_ticks() == 28 && draw_end.result_timer_ms != std::optional{2000u},
              "RYUUKYOKU did not arm the 28-tick draw-end reveal");
        for (int i = 0; i < 28; ++i) seq.PresentationTick(session.snapshot, ctx, motion);
        Check(seq.draw_end_ticks() == 0, "RYUUKYOKU draw-end reveal did not finish");

        auto next_init = feed("<INIT seed=\"1,0,0,1,1,56\" ten=\"250,250,250,250\" oya=\"0\" "
                              "hai=\"1,5,9,13,17,21,25,29,33,37,41,45,49\" />");
        Check(seq.opening().Active() && nonempty().back() == "INIT",
              "Next-hand INIT was silenced or skipped opening");
        Check(std::find(next_init.play_sounds.begin(), next_init.play_sounds.end(), 112u) == next_init.play_sounds.end(),
              "South-1 INIT replayed the East-1 opening sound");
        seq.opening().Cancel();

        ctx.tick_ms = 12000;
        feed("<T76 />");
        auto agari = feed("<AGARI who=\"0\" fromWho=\"0\" hai=\"1,5,9,13,17,21,25,29,33,37,41,45,49,76\" "
                          "machi=\"76\" ten=\"30,4000,1\" yaku=\"0,1\" doraHai=\"56\" "
                          "sc=\"250,40,250,-20,250,-10,250,-10\" />");
        Check(agari.result_timer_ms == std::optional{2000u} && seq.result_deadline() == 14000 && !seq.show_results(),
              "XML AGARI did not set the 2000ms result wait");
        Check(nonempty().back() == "AGARI", "AGARI was not accepted as a presentation event");
    }
} // namespace

int main(const int argc, char **argv) {
    try {
        if (argc != 2) throw std::runtime_error("Usage: tenhou_presenter_check RESOURCES");
        CheckTileGeometryAndHandProjection(argv[1]);
        CheckSettlementSequencer();
        CheckReplayAndOnlineSequencers(argv[1]);
        CheckOriginDiscardClock();
        CheckXmlPresentationPath();
        std::cout << "PASS headless presenter: TileGeometryCatalog, HandProjection, SettlementSequencer, ReplayTableSequencer, OnlineTableSequencer, OriginDiscardClock, XmlPresentationPath\n";
        return 0;
    } catch (const std::exception &error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
