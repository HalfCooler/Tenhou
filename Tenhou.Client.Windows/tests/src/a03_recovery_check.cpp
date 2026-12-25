#include "network_protocol.hpp"
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
    void Check(const bool condition, const char *message) {
        if (!condition) throw std::runtime_error(message);
    }

    tenhou::LobbySession MakeSelfHosted() {
        tenhou::LobbySession session;
        session.require_native = session.origin_lobby = session.interactive_games = session.match_games =
            session.recover_games = true;
        return session;
    }

    void CheckHeloGpidAndDirectGo() {
        auto session = MakeSelfHosted();
        session.resume_connection = true;
        session.official_game_id = "A1B2C3D4-E5F60718";
        const auto hello = session.Connected("ID1234ABCD-5678efgh", 'M');
        Check(hello.size() == 1 && hello[0].find("gpid=\"A1B2C3D4-E5F60718\"") != std::string::npos,
              "Self-hosted recovery HELO missing gpid");
        Check(session.snapshot.native_service && session.snapshot.recovering, "Recovery HELO not marked recovering");
        const auto gok = session.Receive(tenhou::ParseNetworkMessage(
            "<GO type=\"1\" lobby=\"L0000\" gpid=\"A1B2C3D4-E5F60718\" table=\"abc\" ranked=\"1\" exit=\"0\" "
            "reservation=\"1\" />"));
        Check(gok.size() == 1 && gok[0] == "<GOK />", "Recovery GO must reply GOK only");
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<UN n0=\"A\" n1=\"B\" n2=\"C\" n3=\"D\" dan=\"0,0,0,0\" rate=\"1500,1500,1500,1500\" sx=\"M,M,M,M\" />"));
        const auto saikai = session.Receive(tenhou::ParseNetworkMessage(
            "<SAIKAI ba=\"0,0\" oya=\"0\" sc=\"250,0,250,0,250,0,250,0\" />"));
        Check(saikai.empty(), "SAIKAI must not send NEXTREADY or REINIT");
        Check(session.snapshot.phase == tenhou::LobbyPhase::AwaitRecovery, "SAIKAI should wait for REINIT");
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<REINIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
            "hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" />"));
        Check(session.snapshot.phase == tenhou::LobbyPhase::Game && !session.snapshot.recovering,
              "REINIT did not finish self-hosted recovery");
        Check(session.snapshot.game.players[1].known_hand.empty(), "REINIT exposed an opponent hand");
        std::cout << "PASS A03 self-hosted HELO(gpid) GO SAIKAI REINIT\n";
    }

    void CheckStaleHeloClearsRecovery() {
        auto session = MakeSelfHosted();
        session.resume_connection = true;
        session.official_game_id = "FFFFFFFF-00000000";
        (void) session.Connected("ID1234ABCD-5678efgh", 'M');
        const auto replies = session.Receive(tenhou::ParseNetworkMessage(
            "<HELO uname=\"ID1234ABCD-5678efgh\" PF4=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" "
            "PF3=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />"));
        Check(!session.snapshot.recovering && session.official_game_id.empty(),
              "Stale gpid HELO did not clear recovery");
        Check(!replies.empty(), "Stale gpid HELO did not continue origin login");
        std::cout << "PASS A03 stale gpid returns to origin login\n";
    }

    void CheckReachTailAfterReinit() {
        auto session = MakeSelfHosted();
        session.resume_connection = true;
        session.official_game_id = "A1B2C3D4-E5F60718";
        (void) session.Connected("NoName", 'M');
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<GO type=\"1\" lobby=\"L0000\" gpid=\"A1B2C3D4-E5F60718\" table=\"abc\" ranked=\"1\" exit=\"0\" "
            "reservation=\"1\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<UN n0=\"A\" n1=\"B\" n2=\"C\" n3=\"D\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage("<SAIKAI oya=\"0\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<REINIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
            "hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage("<T56 t=\"32\" />"));
        (void) session.Receive(tenhou::ParseNetworkMessage("<REACH who=\"0\" step=\"1\" />"));
        Check(session.snapshot.game.players[0].reach == 1, "REACH tail did not restore declaration");
        Check(session.snapshot.game.players[0].score == 25000, "REACH declaration deducted sticks");
        Check(!session.snapshot.actions.choices.empty(), "REACH restore left no discard choice");
        std::cout << "PASS A03 REACH tail after REINIT keeps declaration without stick deduction\n";
    }
}

int main() {
    try {
        CheckHeloGpidAndDirectGo();
        CheckStaleHeloClearsRecovery();
        CheckReachTailAfterReinit();
        return 0;
    } catch (const std::exception &error) {
        std::cerr << error.what() << '\n';
        return 1;
    }
}
