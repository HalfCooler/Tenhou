#include "network_protocol.hpp"
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
    void Check(const bool condition, const char *message) {
        if (!condition) throw std::runtime_error(message);
    }

    template<class F>
    void Reject(F f, const char *message) {
        try { f(); }
        catch (const std::runtime_error &) { return; }
        throw std::runtime_error(message);
    }

    tenhou::LobbySession MakeSelfHosted() {
        tenhou::LobbySession session;
        session.require_native = session.origin_lobby = session.interactive_games = session.match_games =
            session.recover_games = true;
        return session;
    }

    void EnterLobby(tenhou::LobbySession &session, const char *identity, const char *helo) {
        (void) session.Connected(identity, 'M');
        (void) session.Receive(tenhou::ParseNetworkMessage(helo));
        (void) session.Receive(tenhou::ParseNetworkMessage("<LN n=\"4,0,1,0\" j=\"0,0,0,1\" g=\"0,0,0,0\" />"));
        Check(session.snapshot.phase == tenhou::LobbyPhase::Lobby && session.snapshot.origin_lobby,
              "Origin login did not enter the ranked lobby");
        Check(session.snapshot.native_service && !session.snapshot.official, "Self-hosted lobby marked official");
        Check(!session.snapshot.catalog_ready, "Self-hosted lobby waited for a retired catalog");
    }

    void CheckGuestEligibility() {
        auto session = MakeSelfHosted();
        EnterLobby(session, "NoName",
                   "<HELO uname=\"NoName\" PF4=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" "
                   "PF3=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />");
        Check(!session.snapshot.origin_lobby->profile.ranked_allowed, "Guest remained ranked-eligible");
        Check(!session.snapshot.origin_lobby->Candidate(tenhou::RankedTier::General, 2).visible,
              "Guest ranked slot stayed enabled");
        Check(session.SubmitOriginLobby("join", "1").empty(), "Guest sent a ranked JOIN");
        std::cout << "PASS L01 guest ranked slots stay disabled\n";
    }

    void CheckCountsReservationsAndReturn() {
        auto session = MakeSelfHosted();
        EnterLobby(session, "ID1234ABCD-5678efgh",
                   "<HELO uname=\"ID1234ABCD-5678efgh\" PF4=\"11,445,1653.76,0,0,0,0,0,11,0,0,0,0,0\" "
                   "PF3=\"11,115,1515.30,0,0,0,0,0,42,0,0,0,0,0\" expire=\"20270527\" expiredays=\"90\" opt=\"0\" />");
        Check(session.snapshot.origin_lobby->profile.ranked_allowed, "Registered account lost ranked eligibility");
        Check(session.snapshot.origin_lobby->counts().totals[0] == 4 &&
                  session.snapshot.origin_lobby->counts().waiting[3] == 1,
              "Lobby counts did not come from LN");
        (void) session.Receive(tenhou::ParseNetworkMessage("<LN n=\"8,0,3,1\" j=\"2,0,0,0\" g=\"1,0,0,0\" />"));
        Check(session.snapshot.origin_lobby->counts().totals[0] == 8 &&
                  session.snapshot.origin_lobby->counts().waiting[0] == 2 &&
                  session.snapshot.origin_lobby->counts().playing[0] == 1,
              "Updated LN counts were ignored");

        const auto first = session.SubmitOriginLobby("join", "1");
        Check(first == std::vector<std::string>{"<JOIN t=\"0,1\" />"}, "Ranked JOIN was not origin t=0,type");
        Check(session.snapshot.origin_lobby->Reserved(1) && session.snapshot.phase == tenhou::LobbyPhase::Matching,
              "First reservation was not recorded");
        Check(session.SubmitOriginLobby("join", "1").empty(), "Repeat JOIN resent the same type");
        const auto second = session.SubmitOriginLobby("join", "9");
        Check(second == std::vector<std::string>{"<JOIN t=\"0,9\" />"} &&
                  session.snapshot.origin_lobby->reservations() == 2,
              "Cross-type reservation did not send a second origin JOIN");
        const auto cancel = session.SubmitOriginLobby("cancel", "");
        Check(cancel == std::vector<std::string>{"<JOIN />"} && !session.snapshot.origin_lobby->reservations() &&
                  session.snapshot.phase == tenhou::LobbyPhase::Lobby,
              "Cancel did not send origin JOIN without t");

        (void) session.SubmitOriginLobby("join", "1");
        (void) session.SubmitOriginLobby("join", "9");
        const auto gok = session.Receive(tenhou::ParseNetworkMessage(
            "<GO type=\"1\" lobby=\"0\" gpid=\"A1B2C3D4-E5F60718\" />"));
        Check(gok == std::vector<std::string>{"<GOK />"}, "Passive origin GO did not reply GOK");
        Check(!session.snapshot.origin_lobby->reservations(), "Table start left leftover reservations");
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<UN n0=\"Self\" n1=\"A\" n2=\"B\" n3=\"C\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage("<TAIKYOKU oya=\"0\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<INIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
            "hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<AGARI who=\"0\" fromWho=\"0\" machi=\"56\" sc=\"250,10,250,-4,250,-3,250,-3\" "
            "owari=\"260,12.0,246,-4.0,247,-3.0,247,-5.0\" />"));
        Check(session.snapshot.phase == tenhou::LobbyPhase::MatchComplete, "Owari did not complete the match");
        const auto returned = session.SubmitLobby(session.snapshot.lobby_revision, "return");
        Check(returned.size() == 1 && returned.front().rfind("<HELO ", 0) == 0 &&
                  returned.front().find("gpid=") == std::string::npos,
              "Match return did not send origin HELO without gpid");
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<HELO uname=\"ID1234ABCD-5678efgh\" PF4=\"11,445,1653.76,0,0,0,0,0,11,0,0,0,0,0\" "
            "PF3=\"11,115,1515.30,0,0,0,0,0,42,0,0,0,0,0\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage("<LN n=\"4,0,0,0\" j=\"0\" g=\"0\" />"));
        Check(session.snapshot.phase == tenhou::LobbyPhase::Lobby && session.snapshot.origin_lobby &&
                  !session.snapshot.origin_lobby->reservations(),
              "Return did not reopen the ranked lobby");
        const auto again = session.SubmitOriginLobby("join", "1");
        Check(again == std::vector<std::string>{"<JOIN t=\"0,1\" />"}, "Returned lobby could not queue again");
        std::cout << "PASS L01 counts, cross-type JOIN, cancel, GO clear, return and requeue\n";
    }

    void CheckPlatformCommandsRemoved() {
        auto session = MakeSelfHosted();
        EnterLobby(session, "ID1234ABCD-5678efgh",
                   "<HELO uname=\"ID1234ABCD-5678efgh\" PF4=\"11,445,1653.76,0,0,0,0,0,11,0,0,0,0,0\" "
                   "PF3=\"11,115,1515.30,0,0,0,0,0,42,0,0,0,0,0\" />");
        Reject([&] { (void) session.NativeRequest("create", 0); }, "ROOMCREATE remained available");
        Reject([&] { (void) session.ConfigureRoom(session.snapshot.lobby_revision, {{"rule", "riichi"}}); },
               "SETROOM remained available");
        Reject([&] { (void) session.Receive(tenhou::ParseNetworkMessage("<PANEL panel=\"practice\" />")); },
               "SWITCHPANEL/PANEL still changed the ranked lobby");
        Reject([&] { (void) session.Receive(tenhou::ParseNetworkMessage("<CATALOGBEGIN />")); },
               "Catalog frames still entered the ranked lobby");
        Reject([&] { (void) session.Receive(tenhou::ParseNetworkMessage(
                          "<HELO uname=\"TENHOU-PLATFORM\" version=\"1\" caps=\"origin-lobby\" />")); },
               "Platform HELO was accepted");
        Check(session.ExitGame() == std::vector<std::string>{}, "Ranked table exposed a vote/exit command");
        std::cout << "PASS L01 leftover platform room/vote commands rejected\n";
    }

    void CheckOfficialAndVariantKept() {
        tenhou::LobbySession official;
        official.official = official.origin_lobby = official.interactive_games = official.match_games = true;
        (void) official.Connected("ID00000000-00000000", 'M');
        (void) official.Receive(tenhou::ParseNetworkMessage(
            "<HELO uname=\"Fixture\" PF4=\"11,445,1653.76,-57.5,40,38,38,39,11,1317,294,194,474,228\" "
            "PF3=\"11,115,1515.30,-2157.3,85,101,123,0,42,2355,638,439,707,518\" expire=\"20270527\" "
            "expiredays=\"189\" opt=\"3\" />", true));
        (void) official.Receive(tenhou::ParseNetworkMessage("<LN n=\"A1A1A1A\" j=\"112A\" g=\"112A\" />", true));
        const auto join = official.SubmitOriginLobby("join", "1");
        Check(join == std::vector<std::string>{"<JOIN t=\"0,1\" />"}, "Official ranked JOIN was removed");
        const auto practice = official.SubmitOriginLobby("join", "1024");
        Check(practice == std::vector<std::string>{"<JOIN t=\"0,1024\" />"}, "Official practice JOIN was removed");

        auto variant = MakeSelfHosted();
        (void) variant.Connected("NoName", 'M');
        (void) variant.Receive(tenhou::ParseNetworkMessage(
            "<HELO uname=\"NoName\" PF4=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" PF3=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />"));
        const auto gok = variant.Receive(tenhou::ParseNetworkMessage("<VGO rule=\"sichuan-bloodbattle\" table=\"l01\" />"));
        Check(variant.snapshot.variant_active && gok == std::vector<std::string>{"<GOK/>"},
              "Sichuan/Guobiao variant entry was removed");
        std::cout << "PASS L01 official fixtures and variant entry kept\n";
    }
}

int main() {
    try {
        CheckGuestEligibility();
        CheckCountsReservationsAndReturn();
        CheckPlatformCommandsRemoved();
        CheckOfficialAndVariantKept();
        std::cout << "PASS L01 origin lobby checks\n";
        return 0;
    } catch (const std::exception &error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
