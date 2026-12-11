#include "network_client.hpp"
#include "platform_wire.hpp"
#include <windows.h>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>

namespace {
    using tenhou::LobbyPhase;
    using tenhou::LobbySnapshot;

    void Check(const bool condition, const char *message) {
        if (!condition) throw std::runtime_error(message);
    }

    template<typename Condition>
    void Until(const tenhou::NetworkClient &client, Condition done, const char *message) {
        const auto deadline = GetTickCount64() + 15000;
        while (!done(client.snapshot())) {
            if (client.snapshot().phase == LobbyPhase::Error) throw std::runtime_error(client.snapshot().error);
            if (GetTickCount64() >= deadline) throw std::runtime_error(message);
            MSG event{};
            while (PeekMessageW(&event, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&event);
            Sleep(5);
        }
    }

    void PlayToComplete(tenhou::NetworkClient &client, const char *label) {
        using namespace tenhou;
        const auto deadline = GetTickCount64() + 45000;
        std::uint64_t submitted_revision = 0;
        while (client.snapshot().phase != LobbyPhase::MatchComplete) {
            const auto &s = client.snapshot();
            if (s.phase == LobbyPhase::Error) throw std::runtime_error(std::string(label) + ": " + s.error);
            if (GetTickCount64() >= deadline) throw std::runtime_error(std::string(label) + " timed out");
            if (s.phase == LobbyPhase::Game && !s.recovering && s.actions.pending.empty() &&
                !s.actions.choices.empty() && s.actions.revision != submitted_revision) {
                auto rank = [](const OnlineAction &a) {
                    return a.kind == "next" ? 0 : a.kind == "tsumo" || a.kind == "ron" ? 1 :
                           a.kind == "nuki" ? 2 : a.kind == "skip" ? 3 : a.kind == "discard" ? 4 : 5;
                };
                const auto best = std::min_element(s.actions.choices.begin(), s.actions.choices.end(),
                    [&](const auto &a, const auto &b) { return rank(a) < rank(b); });
                submitted_revision = s.actions.revision;
                client.SubmitAction(s.actions.revision, static_cast<std::size_t>(best - s.actions.choices.begin()));
            }
            MSG event{};
            while (PeekMessageW(&event, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&event);
            Sleep(5);
        }
    }

    void CheckConnection(const unsigned port, const std::filesystem::path &config, const bool hold_for_application) {
        using namespace tenhou;
        const auto log = [](const std::string &message) { std::cout << message << '\n'; };
        const auto observer = [](const LobbySnapshot &) {};
        bool saw_structured = false;
        const auto event_observer = [&](const NetworkMessage &message, const LobbySnapshot &) {
            if (message.structured) saw_structured = true;
            if (message.tag == "PREPARE" || message.tag == "START" || message.tag == "INIT" || message.tag == "N")
                throw std::runtime_error("Legacy XML game event seen on modern JSON connection: " + message.tag);
        };
        ConnectionOptions options;
        options.port = port;
        options.identity = "platform_json_check";
        options.password = "fixture-testing-password";
        options.nickname = "JSON check";
        options.config_file = config;
        options.register_account = true;
        options.platform_json = options.native_service = options.origin_lobby = true;
        options.interactive_games = options.match_games = options.recover_games = true;
        std::string table;
        {
            NetworkClient client(observer, log, event_observer);
            client.Connect(options);
            Until(client, [](const auto &s) { return s.origin_lobby && s.phase == LobbyPhase::Lobby; }, "Ranked lobby");
            client.SwitchLobbyPanel(true);
            Until(client, [](const auto &s) { return !s.origin_lobby && s.catalog_ready && s.phase == LobbyPhase::Lobby; },
                  "Practice panel");
            client.NativeRequest("create", 0, {{"rule", "riichi"}});
            Until(client, [](const auto &s) { return !s.room_settings.empty() && s.native_pending.empty(); }, "Friend room");
            client.NativeRequest("leave", 0);
            Until(client, [](const auto &s) { return s.room_settings.empty() && s.native_pending.empty(); }, "Leave room");
            client.SwitchLobbyPanel(false);
            Until(client, [](const auto &s) { return s.origin_lobby && s.phase == LobbyPhase::Lobby; }, "Return to ranked");
            client.SwitchLobbyPanel(true);
            Until(client, [](const auto &s) { return !s.origin_lobby && s.catalog_ready && s.phase == LobbyPhase::Lobby; },
                  "Return to practice");

            if (!hold_for_application) {
                // Full 3-player structured match from entry to return-to-lobby.
                client.SubmitLobby(client.snapshot().lobby_revision, "match", 103);
                Until(client, [](const auto &s) { return s.structured_riichi && s.game.initialized && !s.actions.choices.empty(); },
                      "3-player riichi start");
                Check(SeatCount(client.snapshot().game.seat_mask) == 3, "Expected 3 active seats in sanma");
                PlayToComplete(client, "3-player full match");
                client.SubmitLobby(client.snapshot().lobby_revision, "return");
                Until(client, [](const auto &s) { return s.phase == LobbyPhase::Lobby && !s.game.started && !s.structured_riichi; },
                      "3-player return to lobby");
            }

            // 4-player structured match: discard then disconnect for resume test.
            client.SubmitLobby(client.snapshot().lobby_revision, "match", 101);
            Until(client, [](const auto &s) { return s.structured_riichi && s.game.initialized && !s.actions.choices.empty(); },
                  "4-player riichi start");
            Check(SeatCount(client.snapshot().game.seat_mask) == 4, "Expected 4 active seats in yonma");
            table = client.snapshot().exit_table;
            auto action = client.snapshot().actions.choices.begin();
            while (action != client.snapshot().actions.choices.end() && action->kind != "discard") ++action;
            Check(action != client.snapshot().actions.choices.end(), "Practice has no discard");
            client.SubmitAction(client.snapshot().actions.revision,
                                static_cast<std::size_t>(action - client.snapshot().actions.choices.begin()));
            Until(client, [](const auto &s) { return !s.game.players[0].discards.empty(); },
                  "Discard result");
        }
        // The saved endpoint must win even when the welcome preferences select official and point elsewhere.
        std::ofstream(config) << "[REBUILD]\nOfficialServer=1\nNativeHost=192.0.2.1\nNativePort=2\nWelcomeName=OtherUser\n";
        const auto saved = SavedPlatformConnection(config);
        Check(saved && saved->host == "127.0.0.1" && saved->port == port && saved->identity == options.identity &&
              saved->password.empty() && ValidResumeToken(saved->resume_token), "Saved recovery options");
        if (hold_for_application) return;
        NetworkClient resumed(observer, log, event_observer);
        auto resume_opts = *saved;
        resume_opts.presentation = false;
        resumed.Connect(resume_opts);
        Until(resumed, [&](const auto &s) {
            return s.phase == LobbyPhase::Game && !s.recovering && s.structured_riichi &&
                   s.game.initialized && s.exit_table == table && !s.game.players[0].discards.empty();
        }, "Restored original table via MatchSnapshot");
        PlayToComplete(resumed, "4-player resumed full match");
        resumed.SubmitLobby(resumed.snapshot().lobby_revision, "return");
        Until(resumed, [](const auto &s) { return s.phase == LobbyPhase::Lobby && !s.game.started && !s.structured_riichi; },
              "4-player return to lobby");
        Check(saw_structured, "Expected structured table events");
    }
}

int main(const int argc, char **argv) {
    try {
        Check(argc == 3 || (argc == 4 && std::string_view(argv[3]) == "--leave-active"), "Expected PORT CONFIG_DIRECTORY");
        const auto dir = std::filesystem::absolute(argv[2]);
        std::filesystem::create_directories(dir);
        const auto encoded = tenhou::EncodePlatformFrame({"Heartbeat", {}});
        tenhou::PlatformFramer framer;
        Check(framer.Feed(encoded.substr(0, 2)).empty() && framer.pending(), "Split length not retained");
        const auto decoded = framer.Feed(encoded.substr(2) + encoded);
        Check(decoded.size() == 2 && !framer.pending(), "Coalesced messages not decoded");
        Check(tenhou::DecodePlatformFrame(decoded.front()).tag == "Heartbeat", "Invalid frame round trip");
        CheckConnection(static_cast<unsigned>(std::stoul(argv[1])), dir / "config.ini", argc == 4);
        std::cout << "PASS JSON lobby switching, friend room, practice, discard and saved endpoint\n";
        return 0;
    } catch (const std::exception &e) {
        std::cerr << e.what() << '\n';
        return 1;
    }
}
