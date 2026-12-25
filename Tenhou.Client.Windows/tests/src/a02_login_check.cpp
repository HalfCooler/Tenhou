#include "local_credentials.hpp"
#include "network_client.hpp"
#include "network_protocol.hpp"
#include "welcome_view_model.hpp"
#include <windows.h>
#include <filesystem>
#include <fstream>
#include <iostream>
#include <stdexcept>
#include <string>

namespace {
    void Check(const bool condition, const char *message) {
        if (!condition) throw std::runtime_error(message);
    }

    template<typename Condition>
    void Until(const tenhou::NetworkClient &client, Condition done, const char *message) {
        const auto deadline = GetTickCount64() + 15000;
        while (!done(client.snapshot())) {
            if (client.snapshot().phase == tenhou::LobbyPhase::Error) throw std::runtime_error(client.snapshot().error);
            if (GetTickCount64() >= deadline) throw std::runtime_error(message);
            MSG event{};
            while (PeekMessageW(&event, nullptr, 0, 0, PM_REMOVE)) DispatchMessageW(&event);
            Sleep(5);
        }
    }

    void CheckOfflineLogin() {
        using namespace tenhou;
        LobbySession guest;
        guest.require_native = guest.origin_lobby = true;
        const auto hello = guest.Connected("NoName", 'M');
        Check(hello.size() == 1 && hello.front().find("tid=\"w0\"") != std::string::npos, "Guest HELO uses tid=w0");
        const auto replies = guest.Receive(ParseNetworkMessage(
            "<HELO uname=\"NoName\" PF4=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" "
            "PF3=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />"));
        Check(replies.size() == 1 && replies.front() == "<PXR V=\"1\" />", "Guest login requests monthly profile");
        Check(guest.snapshot.native_service && !guest.snapshot.official, "Self-hosted login is not marked official");
        guest.Receive(ParseNetworkMessage("<LN n=\"0\" j=\"0\" g=\"0\" />"));
        guest.Receive(ParseNetworkMessage("<RANKING v2=\"2,0,0,0,104,,0,945,0,837,0,0,0,0,25098\" />"));
        Check(guest.snapshot.phase == LobbyPhase::Lobby && guest.snapshot.origin_lobby, "Guest entered origin lobby");
        Check(guest.snapshot.origin_lobby->profile.monthly.at(1).games == 2, "Monthly ranking updated");

        LobbySession registered;
        registered.require_native = registered.origin_lobby = true;
        registered.preferred_monthly_profile = 17;
        (void) registered.Connected("ID1234ABCD-5678efgh", 'F');
        const auto auth = registered.Receive(ParseNetworkMessage(
            "<HELO uname=\"ID1234ABCD-5678efgh\" auth=\"20261124-00000000\" "
            "PF4=\"11,445,1653.76,0,0,0,0,0,11,0,0,0,0,0\" "
            "PF3=\"11,115,1515.30,0,0,0,0,0,42,0,0,0,0,0\" />"));
        Check(auth.size() == 2 && auth[0].find("<AUTH ") == 0 && auth[1] == "<PXR V=\"17\" />",
              "Registered login sends AUTH then PXR");
        registered.Receive(ParseNetworkMessage("<LN n=\"0\" j=\"0\" g=\"0\" />"));
        Check(registered.snapshot.identity == "ID1234ABCD-5678efgh" &&
                  registered.snapshot.origin_lobby->profile.four.rating == 1653 &&
                  registered.snapshot.origin_lobby->profile.lifetime[0].points == 445,
              "Lifetime profile came from origin HELO");

        LobbySession reject;
        reject.require_native = true;
        (void) reject.Connected("NoName", 'M');
        bool caps_rejected = false;
        try {
            (void) reject.Receive(ParseNetworkMessage(
                "<HELO uname=\"TENHOU-PLATFORM\" version=\"1\" caps=\"origin-lobby\" />"));
        } catch (const std::runtime_error &) {
            caps_rejected = true;
        }
        Check(caps_rejected && !reject.snapshot.native_token.size(), "Platform HELO must not trigger CAPS fallback");

        bool nickname_rejected = false;
        try {
            LobbySession nickname;
            nickname.require_native = true;
            (void) nickname.Connected("Alice01", 'M');
        } catch (const std::runtime_error &) {
            nickname_rejected = true;
        }
        Check(nickname_rejected, "Nickname is not a login subject");

        LobbySession official;
        official.official = official.origin_lobby = true;
        (void) official.Connected("ID00000000-00000000", 'M');
        const auto official_replies = official.Receive(ParseNetworkMessage(
            "<HELO uname=\"Fixture\" PF4=\"11,445,1653.76,-57.5,40,38,38,39,11,1317,294,194,474,228\" "
            "PF3=\"11,115,1515.30,-2157.3,85,101,123,0,42,2355,638,439,707,518\" expire=\"20270527\" "
            "expiredays=\"189\" opt=\"3\" />", true));
        Check(official.snapshot.official && !official.snapshot.native_service, "Official fixture stays official");
        Check(official_replies.size() == 1 && official_replies.front() == "<PXR V=\"1\" />",
              "Official fixture still requests PXR");
        std::cout << "PASS A02 offline origin login, profile, rejection and official fixture\n";
    }

    void CheckRecordIsolation(const std::filesystem::path &dir) {
        using namespace tenhou;
        std::filesystem::create_directories(dir);
        const auto config = dir / "config.ini";
        std::ofstream(config) << "[REBUILD]\nOfficialServer=0\nNativeHost=127.0.0.1\nNativePort=10080\n"
                                 "WelcomeName=ID1234ABCD-5678efgh\n[STATUS]\nUNAME=IDAAAABBBB-CCCCDDDD\n";
        SaveLocalLoginRecord(config, {"127.0.0.1", "ID1234ABCD-5678efgh", 10080, false});
        SaveLocalLoginRecord(config, {"b.tenhou.net", "IDAAAABBBB-CCCCDDDD", 10080, true});
        Check(FindLocalLoginRecord(config, "127.0.0.1", 10080, false)->identity == "ID1234ABCD-5678efgh",
              "Reopen restores self-hosted id for the same server");
        Check(FindLocalLoginRecord(config, "b.tenhou.net", 10080, true)->identity == "IDAAAABBBB-CCCCDDDD",
              "Official id remains isolated");
        Check(!FindLocalLoginRecord(config, "127.0.0.1", 10081, false), "Different port does not reuse another record");
        WelcomeViewModel vm;
        vm.LoadPreferences(config);
        Check(vm.EffectiveIdentity() == "ID1234ABCD-5678efgh" && vm.TrimmedOfficialIdentity() == "IDAAAABBBB-CCCCDDDD",
              "Welcome preferences keep official and local ids apart");
        std::cout << "PASS A02 record isolation and reopen preferences\n";
    }

    void CheckLive(const unsigned port, const std::string &issued) {
        using namespace tenhou;
        const auto log = [](const std::string &message) { std::cout << message << '\n'; };
        const auto observer = [](const LobbySnapshot &) {};
        ConnectionOptions guest;
        guest.port = port;
        guest.identity = "NoName";
        guest.native_service = guest.origin_lobby = true;
        guest.interactive_games = guest.match_games = true;
        NetworkClient guest_client(observer, log);
        guest_client.Connect(guest);
        Until(guest_client, [](const auto &s) {
            return s.phase == LobbyPhase::Lobby && s.identity == "NoName" && s.native_service && !s.official;
        }, "Live guest origin login");
        Check(guest_client.snapshot().server.find("PF4") != guest_client.snapshot().server.end(),
              "Live guest HELO carried lifetime profile");
        guest_client.Disconnect();

        ConnectionOptions bad;
        bad.port = port;
        bad.identity = "ID00000000-00000000";
        bad.native_service = bad.origin_lobby = true;
        bad.interactive_games = true;
        NetworkClient bad_client(observer, log);
        bad_client.Connect(bad);
        Until(bad_client, [](const auto &s) { return s.phase == LobbyPhase::Error; }, "Invalid id must fail");

        if (!issued.empty()) {
            ConnectionOptions registered;
            registered.port = port;
            registered.identity = issued;
            registered.native_service = registered.origin_lobby = true;
            registered.interactive_games = registered.match_games = true;
            NetworkClient first(observer, log);
            first.Connect(registered);
            Until(first, [&](const auto &s) {
                return s.phase == LobbyPhase::Lobby && s.identity == issued;
            }, "Live registered origin login");
            NetworkClient duplicate(observer, log);
            duplicate.Connect(registered);
            Until(duplicate, [](const auto &s) { return s.phase == LobbyPhase::Error; }, "Duplicate login must fail");
            first.Disconnect();
        }
        std::cout << "PASS A02 live guest, rejection and duplicate login\n";
    }
}

int main(const int argc, char **argv) {
    try {
        CheckOfflineLogin();
        const auto dir = std::filesystem::temp_directory_path() / "tenhou-a02-login";
        std::error_code ec;
        std::filesystem::remove_all(dir, ec);
        CheckRecordIsolation(dir);
        std::filesystem::remove_all(dir, ec);
        if (argc == 2 && std::string(argv[1]) == "--offline") return 0;
        if (argc >= 2) {
            CheckLive(static_cast<unsigned>(std::stoul(argv[1])), argc >= 3 ? argv[2] : "");
            return 0;
        }
        return 0;
    } catch (const std::exception &error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
