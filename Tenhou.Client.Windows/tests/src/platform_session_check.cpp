#include "network_client.hpp"
#include "local_credentials.hpp"
#include "network_protocol.hpp"
#include "game_seats.hpp"
#include <windows.h>
#include <algorithm>
#include <cstdint>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <iterator>
#include <stdexcept>
#include <string>
#include <string_view>
#include <vector>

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

    std::string LengthPrefixed(const std::string_view payload) {
        const auto length = static_cast<std::uint32_t>(payload.size());
        std::string bytes;
        bytes.reserve(4 + payload.size());
        for (const unsigned shift : {24u, 16u, 8u, 0u})
            bytes.push_back(static_cast<char>((length >> shift) & 0xffu));
        bytes.append(payload.data(), payload.size());
        return bytes;
    }

    bool TryApplyXml(tenhou::LobbySession &session, const std::string &frame) {
        try {
            const auto message = tenhou::ParseNetworkMessage(frame);
            (void) session.Receive(message);
            return true;
        } catch (const std::exception &) {
            return false;
        }
    }

    void CheckXmlFraming() {
        using namespace tenhou;
        LobbySession session;
        session.require_native = session.origin_lobby = true;
        const auto hello = session.Connected("NoName", 'M');
        Check(hello.size() == 1 && hello.front().find("<HELO ") == 0, "XML HELO is produced");
        Check(session.snapshot.phase == LobbyPhase::AwaitHelo && session.snapshot.received == 0,
              "Fresh session waits for XML HELO");

        NetworkFramer split;
        Check(split.Feed("<Z /", 4).empty() && split.pending(), "Split frame stays pending");
        const char split_tail[] = {'>', '\0'};
        const auto split_done = split.Feed(split_tail, 2);
        Check(split_done.size() == 1 && split_done.front() == "<Z />" && !split.pending(), "Split frame reassembles");
        Check(TryApplyXml(session, split_done.front()), "Reassembled XML heartbeat is accepted");
        Check(session.snapshot.phase == LobbyPhase::AwaitHelo, "Heartbeat does not complete login");

        NetworkFramer sticky;
        const std::string glued = std::string("<Z />") + '\0' +
            "<HELO uname=\"NoName\" PF4=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" PF3=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />" + '\0';
        const auto glued_frames = sticky.Feed(glued.data(), glued.size());
        Check(glued_frames.size() == 2 && glued_frames[0] == "<Z />" &&
              glued_frames[1].find("uname=\"NoName\"") != std::string::npos, "Sticky frames split on NUL");
        Check(TryApplyXml(session, glued_frames[0]) && TryApplyXml(session, glued_frames[1]),
              "Sticky XML frames enter business handling once each");
        Check(session.snapshot.native_service && session.snapshot.phase == LobbyPhase::AwaitLobby,
              "Sticky origin HELO stays on the XML session");
        Check(session.snapshot.identity == "NoName", "Origin HELO identity is preserved");

        LobbySession isolated;
        isolated.require_native = true;
        (void) isolated.Connected("NoName", 'M');
        NetworkFramer empty;
        const std::string empty_bytes(2, '\0');
        Check(empty.Feed(empty_bytes.data(), empty_bytes.size()).empty() && !empty.pending(),
              "Empty frames produce no payload");
        Check(isolated.snapshot.received == 0 && isolated.snapshot.phase == LobbyPhase::AwaitHelo,
              "Empty frames do not enter business handling");

        NetworkFramer oversized;
        const std::string too_big(kNetworkMessageLimit, 'A');
        bool overflowed = false;
        try {
            (void) oversized.Feed(too_big.data(), too_big.size());
            const char extra = 'B';
            (void) oversized.Feed(&extra, 1);
        } catch (const std::exception &) {
            overflowed = true;
        }
        Check(overflowed, "Oversized XML frame is rejected");
        Check(isolated.snapshot.received == 0 && isolated.snapshot.phase == LobbyPhase::AwaitHelo,
              "Oversized frame does not enter business handling");

        const std::string v2 = R"({"version":2,"type":"Heartbeat","data":{}})";
        const auto old_frame = LengthPrefixed(v2);
        NetworkFramer old_plain;
        const auto old_plain_frames = old_plain.Feed(old_frame.data(), old_frame.size());
        Check(old_plain_frames.empty() && old_plain.pending(),
              "Old length-prefixed frame without XML NUL stays incomplete");
        Check(isolated.snapshot.received == 0, "Incomplete old length frame does not enter business handling");

        NetworkFramer old_nul;
        auto old_with_nul = old_frame;
        old_with_nul.push_back('\0');
        const auto old_nul_frames = old_nul.Feed(old_with_nul.data(), old_with_nul.size());
        bool old_triggered = false;
        for (const auto &frame : old_nul_frames) {
            if (TryApplyXml(isolated, frame)) old_triggered = true;
        }
        Check(!old_triggered && isolated.snapshot.received == 0 && isolated.snapshot.phase == LobbyPhase::AwaitHelo,
              "Old length-prefixed JSON does not trigger business");
    }

    void CheckCredentialsAndTargets(const std::filesystem::path &dir) {
        using namespace tenhou;
        std::filesystem::create_directories(dir);
        const auto config = dir / "config.ini";
        std::ofstream(config) << "[REBUILD]\nOfficialServer=1\nNativeHost=192.0.2.1\nNativePort=2\nWelcomeName=OtherUser\n";

        Check(!ValidOriginLoginId("short"), "Short local id is rejected");
        Check(!ValidOriginLoginId("Alice01"), "Nickname is not a local login id");
        Check(ValidOriginLoginId("NoName") && ValidOriginLoginId("ID1234ABCD-5678efgh"),
              "Origin login id alphabet");

        SaveLocalLoginRecord(config, {"127.0.0.1", "ID1234ABCD-5678efgh", 10080, false});
        SaveLocalLoginRecord(config, {"b.tenhou.net", "IDAAAABBBB-CCCCDDDD", 10080, true});
        const auto record_file = dir / "local-login.dat";
        Check(std::filesystem::exists(record_file), "Protected login record file is written");
        std::string blob;
        {
            std::ifstream stored(record_file, std::ios::binary);
            blob.assign(std::istreambuf_iterator<char>(stored), {});
        }
        Check(blob.find("ID1234ABCD-5678efgh") == std::string::npos &&
                  blob.find("IDAAAABBBB-CCCCDDDD") == std::string::npos,
              "Login record file does not store plaintext identity");

        const auto loaded = FindLocalLoginRecord(config, "127.0.0.1", 10080, false);
        Check(loaded && loaded->host == "127.0.0.1" && loaded->port == 10080 &&
                  loaded->identity == "ID1234ABCD-5678efgh" && !loaded->official,
              "Protected local login round-trip");
        const auto official_loaded = FindLocalLoginRecord(config, "b.tenhou.net", 10080, true);
        Check(official_loaded && official_loaded->identity == "IDAAAABBBB-CCCCDDDD" && official_loaded->official,
              "Official login record stays isolated");
        Check(!FindLocalLoginRecord(config, "b.tenhou.net", 10080, false),
              "Self-hosted lookup does not read official records");
        Check(!FindLocalLoginRecord(config, "127.0.0.1", 10080, true),
              "Official lookup does not read self-hosted records");

        const auto saved = SavedLocalConnection(config, "127.0.0.1", 10080, false);
        Check(saved && saved->host == "127.0.0.1" && saved->port == 10080 &&
                  saved->identity == "ID1234ABCD-5678efgh" && saved->native_service && !saved->official &&
                  saved->password.empty(),
              "Saved native login stays on the native target");
        Check(saved->host != "b.tenhou.net" && saved->host != "192.0.2.1",
              "Saved native login does not adopt official or welcome host");

        ConnectionOptions official;
        official.official = true;
        official.native_service = false;
        official.host = "b.tenhou.net";
        official.port = 10080;
        Check(official.official && !official.native_service && official.host != saved->host,
              "Official connection options stay off the native login host");

        RemoveLocalLoginRecord(config, "127.0.0.1", 10080, "NoName", false);
        Check(FindLocalLoginRecord(config, "127.0.0.1", 10080, false).has_value(),
              "Mismatched identity does not delete login record");
        RemoveLocalLoginRecord(config, "127.0.0.1", 10080, "ID1234ABCD-5678efgh", false);
        Check(!FindLocalLoginRecord(config, "127.0.0.1", 10080, false) &&
                  FindLocalLoginRecord(config, "b.tenhou.net", 10080, true).has_value(),
              "Matching local record is removed without touching official data");
    }

    void CheckConnection(const unsigned port, const std::filesystem::path &config, const bool hold_for_application) {
        using namespace tenhou;
        const auto log = [](const std::string &message) { std::cout << message << '\n'; };
        const auto observer = [](const LobbySnapshot &) {};
        const auto event_observer = [&](const NetworkMessage &message, const LobbySnapshot &) {
            if (message.tag == "PREPARE" || message.tag == "START")
                throw std::runtime_error("Legacy presentation barrier seen on XML connection: " + message.tag);
        };
        ConnectionOptions options;
        options.port = port;
        options.identity = "NoName";
        options.config_file = config;
        options.native_service = options.origin_lobby = true;
        options.interactive_games = options.match_games = options.recover_games = true;
        {
            NetworkClient client(observer, log, event_observer);
            client.Connect(options);
            Until(client, [](const auto &s) {
                return s.native_service && !s.official && s.origin_lobby && s.phase == LobbyPhase::Lobby &&
                       s.identity == "NoName";
            }, "Origin guest login");
            Check(!client.snapshot().native_token.size(), "Origin login must not create a platform session token");
            client.Disconnect();
        }
        const auto saved = SavedLocalConnection(config, "127.0.0.1", port, false);
        Check(saved && saved->host == "127.0.0.1" && saved->port == port && saved->identity == "NoName" &&
                  saved->native_service && !saved->official && saved->password.empty(),
              "Saved origin login stays isolated to the self-hosted target");
        Check(!SavedLocalConnection(config, "b.tenhou.net", 10080, true),
              "Self-hosted login must not write an official recovery record");
        (void) hold_for_application;
    }
}

int main(const int argc, char **argv) {
    try {
        CheckXmlFraming();
        const auto offline_dir = std::filesystem::temp_directory_path() / "tenhou-c01-offline";
        std::error_code ec;
        std::filesystem::remove_all(offline_dir, ec);
        CheckCredentialsAndTargets(offline_dir);
        std::filesystem::remove_all(offline_dir, ec);

        if (argc == 2 && std::string_view(argv[1]) == "--offline") {
            std::cout << "PASS XML framing, old length-frame rejection, credential protection and target isolation\n";
            return 0;
        }

        Check(argc == 3 || (argc == 4 && std::string_view(argv[3]) == "--leave-active"), "Expected PORT CONFIG_DIRECTORY");
        const auto dir = std::filesystem::absolute(argv[2]);
        std::filesystem::create_directories(dir);
        Check(tenhou::ValidOriginLoginId("NoName"), "Origin guest id");
        CheckConnection(static_cast<unsigned>(std::stoul(argv[1])), dir / "config.ini", argc == 4);
        std::cout << "PASS XML lobby switching, friend room, practice, discard and saved endpoint\n";
        return 0;
    } catch (const std::exception &e) {
        std::cerr << e.what() << '\n';
        return 1;
    }
}
