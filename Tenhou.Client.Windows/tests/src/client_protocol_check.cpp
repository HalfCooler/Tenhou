#include <winsock2.h>
#include <ws2tcpip.h>
#include "network_protocol.hpp"
#include "game_seats.hpp"
#include <algorithm>
#include <iostream>
#include <stdexcept>
#include <string>
#include <vector>

namespace {
    void Require(const bool ok, const std::string &message) {
        if (!ok) throw std::runtime_error(message);
    }

    template<class F>
    void Reject(F f, const std::string &message) {
        try { f(); }
        catch (const std::runtime_error &) { return; }
        throw std::runtime_error(message);
    }

    bool XmlWire(const std::vector<std::string> &messages) {
        return std::all_of(messages.begin(), messages.end(), [](const std::string &wire) {
            return !wire.empty() && wire.front() == '<' && wire.find("\"version\"") == std::string::npos &&
                   wire.find("RequestNextRound") == std::string::npos &&
                   wire.find("AcknowledgeMatch") == std::string::npos;
        });
    }

    std::size_t ChoiceIndex(const tenhou::ActionSnapshot &actions, const std::string &kind, const std::vector<int> &tiles = {}) {
        for (std::size_t i = 0; i < actions.choices.size(); ++i) {
            if (actions.choices[i].kind == kind && (tiles.empty() || actions.choices[i].tiles == tiles)) return i;
        }
        throw std::runtime_error("Missing action choice: " + kind);
    }

    tenhou::LobbySession MakeOfficialGame() {
        tenhou::LobbySession session;
        session.official = true;
        session.origin_lobby = true;
        session.interactive_games = true;
        session.match_games = true;
        session.recover_games = true;
        session.preferred_monthly_profile = 17;
        (void) session.Connected("ID00000000-00000000", 'M');
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<HELO uname=\"Fixture\" PF4=\"11,445,1653.76,-57.5,40,38,38,39,11,1317,294,194,474,228\" "
            "PF3=\"11,115,1515.30,-2157.3,85,101,123,0,42,2355,638,439,707,518\" expire=\"20270527\" "
            "expiredays=\"189\" opt=\"3\" />", true));
        (void) session.Receive(tenhou::ParseNetworkMessage("<LN n=\"A1A1A1A\" j=\"112A\" g=\"112A\" />", true));
        return session;
    }

    std::vector<std::string> Recv(tenhou::LobbySession &session, const std::string &xml) {
        return session.Receive(tenhou::ParseNetworkMessage(xml, true));
    }

    void StartYonma(tenhou::LobbySession &session, const char *hai, const int dealer = 0) {
        const auto gok = Recv(session, "<GO type=\"9\" lobby=\"0\" />");
        Require(gok == std::vector<std::string>{"<GOK />"} && XmlWire(gok), "GO must reply with a single XML GOK");
        (void) Recv(session, "<UN n0=\"Self\" n1=\"A\" n2=\"B\" n3=\"C\" />");
        const auto ready = Recv(session, "<TAIKYOKU oya=\"" + std::to_string(dealer) + "\" />");
        Require(ready == std::vector<std::string>{"<NEXTREADY />"} && XmlWire(ready),
                "TAIKYOKU must reply with XML NEXTREADY");
        (void) Recv(session, std::string("<INIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"") +
            std::to_string(dealer) + "\" hai=\"" + hai + "\" />");
        Require(session.snapshot.phase == tenhou::LobbyPhase::Game && session.snapshot.game.initialized,
                "INIT did not enter a live hand");
    }

    void CheckJsonRejected() {
        Reject([] { (void) tenhou::ParseNetworkMessage("{\"version\":2,\"type\":\"MatchAssigned\",\"data\":{}}"); },
               "JSON v2 frame was accepted as a business message");
        Reject([] { (void) tenhou::ParseNetworkMessage("{\"version\":2,\"type\":\"RequestNextRound\",\"data\":{}}"); },
               "RequestNextRound JSON was accepted as a business message");
    }

    void CheckDrawDiscardOnce() {
        auto session = MakeOfficialGame();
        StartYonma(session, "0,4,8,12,16,20,24,28,32,36,40,44,48");
        (void) Recv(session, "<T56 t=\"0\" />");
        const auto before = session.snapshot.game.players[0].known_hand;
        Require(std::find(before.begin(), before.end(), 56) != before.end(), "Draw did not enter the local hand");
        const auto index = ChoiceIndex(session.snapshot.actions, "discard", {56});
        const auto first = session.SubmitAction(session.snapshot.actions.revision, index);
        Require(first == std::vector<std::string>{"<D p=\"56\" />"} && XmlWire(first),
                "Discard must send one XML D and no structured payload");
        Require(session.snapshot.game.players[0].known_hand == before && session.snapshot.game.players[0].discards.empty(),
                "Client fabricated a discard echo before the server receipt");
        Reject([&] { (void) session.SubmitAction(session.snapshot.actions.revision, 0); },
               "Pending discard accepted a second submit");
        Reject([&] { (void) Recv(session, "<D60 />"); }, "Mismatched discard receipt was accepted");
        Require(session.snapshot.actions.pending == "discard", "Failed receipt cleared the pending discard");
        (void) Recv(session, "<D56 />");
        Require(session.snapshot.actions.pending.empty() && session.snapshot.game.players[0].discards.size() == 1 &&
                    session.snapshot.game.players[0].discards.back().tile == 56,
                "Server discard receipt did not confirm the requested tile");
        std::cout << "PASS draw/discard once\n";
    }

    void CheckPon() {
        auto session = MakeOfficialGame();
        StartYonma(session, "4,8,12,16,17,18,20,24,32,36,40,44,48");
        (void) Recv(session, "<T56 t=\"0\" />");
        const auto discard = session.SubmitAction(session.snapshot.actions.revision,
                                                  ChoiceIndex(session.snapshot.actions, "discard", {56}));
        Require(discard == std::vector<std::string>{"<D p=\"56\" />"}, "Setup discard was not XML");
        (void) Recv(session, "<D56 />");
        (void) Recv(session, "<U />");
        (void) Recv(session, "<e19 t=\"1\" />");
        const auto before = session.snapshot.game.players[0].known_hand;
        const auto pon = session.SubmitAction(session.snapshot.actions.revision,
                                              ChoiceIndex(session.snapshot.actions, "pon", {16, 17}));
        Require(pon == std::vector<std::string>{"<N type=\"1\" hai0=\"16\" hai1=\"17\" />"} && XmlWire(pon),
                "Pon must send one XML N");
        Require(session.snapshot.game.players[0].known_hand == before && session.snapshot.game.players[0].melds.empty(),
                "Client fabricated a pon echo before the server receipt");
        (void) Recv(session, "<N who=\"0\" m=\"7241\" />");
        Require(session.snapshot.game.players[0].melds.size() == 1 &&
                    session.snapshot.game.players[0].melds.front().kind == tenhou::MeldKind::Pon,
                "Pon receipt did not create the meld");
        std::cout << "PASS pon\n";
    }

    void CheckNuki() {
        auto session = MakeOfficialGame();
        const auto gok = Recv(session, "<GO type=\"17\" lobby=\"0\" />");
        Require(gok == std::vector<std::string>{"<GOK />"}, "Sanma GO did not send GOK");
        (void) Recv(session, "<UN n0=\"Self\" n1=\"COM1\" n2=\"\" n3=\"COM3\" />");
        Require(Recv(session, "<TAIKYOKU oya=\"0\" />") == std::vector<std::string>{"<NEXTREADY />"},
                "Sanma TAIKYOKU did not send NEXTREADY");
        (void) Recv(session,
                    "<INIT seed=\"0,0,0,5,0,104\" ten=\"350,350,0,350\" oya=\"0\" "
                    "hai=\"36,46,51,53,58,61,71,84,88,90,91,120,123\" />");
        (void) Recv(session, "<T72 t=\"128\" />");
        const auto before = session.snapshot.game.players[0].known_hand;
        const auto nuki = session.SubmitAction(session.snapshot.actions.revision,
                                               ChoiceIndex(session.snapshot.actions, "nuki"));
        Require(nuki == std::vector<std::string>{"<N type=\"10\" />"} && XmlWire(nuki),
                "Official nuki must send <N type=\"10\" />");
        Require(session.snapshot.game.players[0].known_hand == before && session.snapshot.game.players[0].nuki.empty(),
                "Client fabricated a nuki echo before the server receipt");
        (void) Recv(session, "<N who=\"0\" m=\"30752\" />");
        Require(session.snapshot.game.players[0].nuki == std::vector<int>{120}, "Nuki receipt did not extract north");
        std::cout << "PASS nuki\n";
    }

    void CheckTwoStepRiichi() {
        auto session = MakeOfficialGame();
        StartYonma(session, "0,1,2,4,8,12,16,20,24,28,29,32,33");
        (void) Recv(session, "<T36 t=\"32\" />");
        const auto riichi = session.SubmitAction(session.snapshot.actions.revision,
                                                 ChoiceIndex(session.snapshot.actions, "riichi", {36}));
        Require(riichi == std::vector<std::string>{"<REACH hai=\"36\" />", "<D p=\"36\" />"} && XmlWire(riichi),
                "Riichi must send REACH then D for the same entity");
        Require(session.snapshot.game.players[0].reach == 0 && session.snapshot.game.players[0].discards.empty(),
                "Client fabricated riichi state before REACH/D receipts");
        (void) Recv(session, "<REACH who=\"0\" step=\"1\" />");
        Require(session.snapshot.game.players[0].reach == 1, "REACH step 1 was not applied");
        (void) Recv(session, "<D36 />");
        Require(session.snapshot.game.players[0].discards.size() == 1 &&
                    session.snapshot.game.players[0].discards.back().riichi,
                "Riichi discard receipt missing");
        (void) Recv(session, "<REACH who=\"0\" step=\"2\" ten=\"240,250,250,250\" />");
        Require(session.snapshot.game.players[0].reach == 2 && session.snapshot.game.sticks == 1 &&
                    session.snapshot.game.players[0].score == 24000,
                "REACH step 2 did not accept riichi");
        std::cout << "PASS two-step riichi\n";
    }

    void CheckWinAndMatchEnd() {
        auto session = MakeOfficialGame();
        StartYonma(session, "0,4,8,12,16,20,24,28,32,36,40,44,48");
        (void) Recv(session, "<T56 t=\"16\" />");
        const auto tsumo = session.SubmitAction(session.snapshot.actions.revision,
                                                ChoiceIndex(session.snapshot.actions, "tsumo"));
        Require(tsumo == std::vector<std::string>{"<N type=\"7\" />"} && XmlWire(tsumo), "Tsumo must send XML N");
        (void) Recv(session, "<AGARI who=\"0\" fromWho=\"0\" machi=\"56\" sc=\"250,10,250,-4,250,-3,250,-3\" "
                             "owari=\"260,12.0,246,-4.0,247,-3.0,247,-5.0\" />");
        Require(session.snapshot.game.ended && session.snapshot.game.complete &&
                    session.snapshot.phase == tenhou::LobbyPhase::MatchComplete,
                "Winning hand with owari did not complete the match");
        std::cout << "PASS win and match end\n";
    }

    void CheckDrawRoundAndNext() {
        auto session = MakeOfficialGame();
        StartYonma(session, "0,4,8,12,16,20,24,28,32,36,40,44,48");
        (void) Recv(session, "<RYUUKYOKU sc=\"250,0,250,0,250,0,250,0\" />");
        Require(session.snapshot.game.ended && !session.snapshot.game.complete, "Draw did not end the hand");
        const auto next = session.SubmitAction(session.snapshot.actions.revision,
                                               ChoiceIndex(session.snapshot.actions, "next"));
        Require(next == std::vector<std::string>{"<NEXTREADY />"} && XmlWire(next),
                "Next round must send XML NEXTREADY");
        Reject([&] { (void) session.SubmitAction(session.snapshot.actions.revision, 0); },
               "Pending NEXTREADY accepted a second submit");
        (void) Recv(session, "<INIT seed=\"1,0,0,1,1,56\" ten=\"250,250,250,250\" oya=\"1\" "
                             "hai=\"1,5,9,13,17,21,25,29,33,37,41,45,49\" />");
        Require(session.snapshot.game.initialized && !session.snapshot.game.ended &&
                    session.snapshot.actions.pending.empty(),
                "NEXTREADY was not confirmed by the next INIT");
        std::cout << "PASS draw round and next\n";
    }

    void CheckPendingRecovery() {
        auto session = MakeOfficialGame();
        StartYonma(session, "0,4,8,12,16,20,24,28,32,36,40,44,48");
        (void) Recv(session, "<T56 t=\"0\" />");
        const auto sent = session.SubmitAction(session.snapshot.actions.revision,
                                               ChoiceIndex(session.snapshot.actions, "discard", {56}));
        Require(sent.size() == 1 && session.snapshot.actions.pending == "discard", "Discard was not pending");
        (void) Recv(session,
                    "<REINIT seed=\"0,0,0,1,1,52\" ten=\"250,250,250,250\" oya=\"0\" "
                    "hai=\"0,4,8,12,16,20,24,28,32,36,40,44,48\" />");
        Require(session.snapshot.actions.pending.empty() && session.snapshot.phase == tenhou::LobbyPhase::Game,
                "REINIT left a pending action");
        Require(session.snapshot.game.players[0].discards.empty(), "REINIT invented a discard");
        (void) Recv(session, "<T56 t=\"0\" />");
        const auto again = session.SubmitAction(session.snapshot.actions.revision,
                                                ChoiceIndex(session.snapshot.actions, "discard", {56}));
        Require(again == sent, "Recovered discard did not send the same single XML action");
        std::cout << "PASS pending action recovery\n";
    }

    void CheckVariantEntry() {
        tenhou::LobbySession session;
        session.require_native = session.interactive_games = true;
        (void) session.Connected("NoName", 'M');
        (void) session.Receive(tenhou::ParseNetworkMessage(
            "<HELO uname=\"NoName\" PF4=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" PF3=\"0,0,1500,0,0,0,0,0,0,0,0,0,0,0\" />"));
        const auto gok = session.Receive(tenhou::ParseNetworkMessage("<VGO rule=\"sichuan-bloodbattle\" table=\"c02\" />"));
        Require(session.snapshot.variant_active && gok == std::vector<std::string>{"<GOK/>"},
                "Variant VGO entry was removed");
        std::cout << "PASS variant entry\n";
    }

    void CheckIllegalEvents() {
        auto session = MakeOfficialGame();
        StartYonma(session, "0,4,8,12,16,20,24,28,32,36,40,44,48");
        Reject([&] { (void) Recv(session, "<U />"); }, "Out-of-turn opponent draw was accepted");
        (void) Recv(session, "<T56 t=\"0\" />");
        Reject([&] { (void) Recv(session, "<E56 />"); }, "Out-of-turn discard was accepted");
        std::cout << "PASS illegal events rejected\n";
    }

    int RunOffline() {
        CheckJsonRejected();
        CheckDrawDiscardOnce();
        CheckPon();
        CheckNuki();
        CheckTwoStepRiichi();
        CheckWinAndMatchEnd();
        CheckDrawRoundAndNext();
        CheckPendingRecovery();
        CheckVariantEntry();
        CheckIllegalEvents();
        std::cout << "PASS C02 offline XML fixtures\n";
        return 0;
    }
}

int main(int argc, char **argv) {
    SOCKET socket = INVALID_SOCKET;
    try {
        if (argc == 2 && std::string(argv[1]) == "--offline") return RunOffline();
        const bool service = argc == 5 && std::string(argv[2]) == "--service";
        const bool service_return = argc == 4 && std::string(argv[2]) == "--service-return";
        if ((argc < 2 || argc > 3) && !service && !service_return)
            throw std::runtime_error("Usage: tenhou_protocol_check PORT [TYPE | --service ACCOUNT TYPE | --service-return ACCOUNT] | --offline");
        const unsigned ranked_type = argc == 3 ? static_cast<unsigned>(std::stoul(argv[2])) : 1u;
        if (argc == 3 && (ranked_type == 101u || ranked_type == 201u || ranked_type == 301u))
            throw std::runtime_error("Old public queues are retired; origin ranked JOIN is required");
        WSADATA data{};
        if (WSAStartup(MAKEWORD(2, 2), &data)) return 1;
        sockaddr_in address{};
        address.sin_family = AF_INET; address.sin_port = htons(static_cast<u_short>(std::stoi(argv[1])));
        InetPtonA(AF_INET, "127.0.0.1", &address.sin_addr);
        auto open_socket = [&] {
            socket = ::socket(AF_INET, SOCK_STREAM, IPPROTO_TCP);
            if (connect(socket, reinterpret_cast<sockaddr *>(&address), sizeof(address))) throw std::runtime_error("Cannot connect");
            DWORD timeout = 15000;
            setsockopt(socket, SOL_SOCKET, SO_RCVTIMEO, reinterpret_cast<const char *>(&timeout), sizeof(timeout));
        };
        open_socket();
        auto send = [&](const std::vector<std::string> &messages) {
            for (const auto &message: messages) {
                const auto bytes = message + '\0';
                std::size_t cursor = 0;
                while (cursor < bytes.size()) {
                    const int count = ::send(socket, bytes.data() + cursor, static_cast<int>(bytes.size() - cursor), 0);
                    if (count <= 0) throw std::runtime_error("Send failed");
                    cursor += count;
                }
            }
        };
        tenhou::LobbySession session;
        session.require_native = session.interactive_games = session.match_games = session.recover_games = true;
        session.origin_lobby = true;
        const std::string login_id = (service || service_return) ? argv[3] : "NoName";
        send(session.Connected(login_id, 'M'));
        tenhou::NetworkFramer framer;
        bool requested = false, returning = false, requeued = false;
        unsigned actions = 0;
        std::string last;
        const unsigned join_type = service ? static_cast<unsigned>(std::stoul(argv[4])) : ranked_type;
        while (true) {
            char buffer[8192]; const int count = recv(socket, buffer, sizeof(buffer), 0);
            if (count <= 0) throw std::runtime_error("Receive failed after " + last);
            for (const auto &frame: framer.Feed(buffer, static_cast<std::size_t>(count))) {
                const auto message = tenhou::ParseNetworkMessage(frame); last = message.tag;
                if (message.tag == "CAPS" || message.tag == "SESSION" || message.tag == "CATALOGBEGIN")
                    throw std::runtime_error("Origin login fell back to platform catalog/CAPS");
                try { send(session.Receive(message)); }
                catch (const std::exception &error) { throw std::runtime_error(last + ": " + error.what()); }
                const auto &s = session.snapshot;
                if (s.origin_lobby && s.phase == tenhou::LobbyPhase::Lobby && !requested && !returning) {
                    const auto join = session.SubmitOriginLobby("join", std::to_string(join_type));
                    if (join.empty()) throw std::runtime_error("Origin ranked JOIN was refused");
                    send(join);
                    requested = true;
                }
                if (service && s.game.initialized) {
                    const auto type = join_type;
                    if (s.match_type != type || s.game.type != (type & ~0xA0u) || !s.ranked ||
                        tenhou::SeatCount(s.game.seat_mask) != ((type & 16) ? 3 : 4) ||
                        s.game.players[0].name != argv[3] ||
                        std::any_of(s.game.players.begin(), s.game.players.end(), [](const auto &player) {
                            return player.name.rfind("人机", 0) == 0;
                        }) || s.game.players[0].known_hand.size() != 13 || s.origin_lobby->reservations())
                        throw std::runtime_error("Ranked handoff mismatch");
                    std::cout << "PASS native ranked handoff " << type << '\n';
                    closesocket(socket); WSACleanup(); return 0;
                }
                if (s.phase == tenhou::LobbyPhase::MatchComplete) {
                    if (s.recovering) continue;
                    if (service_return) {
                        if (returning) throw std::runtime_error("Unexpected second result");
                        // Match NetworkClient's END path: discard the old stream and log in afresh.
                        (void) session.SubmitLobby(s.lobby_revision, "return");
                        closesocket(socket);
                        open_socket();
                        framer = tenhou::NetworkFramer{};
                        returning = true;
                        requested = false;
                        send(session.Connected(login_id, 'M'));
                        break;
                    }
                    send(session.SubmitLobby(s.lobby_revision, "return"));
                    std::cout << "PASS native origin ranked match " << join_type << ": " << actions << " actions\n";
                    closesocket(socket); WSACleanup(); return 0;
                }
                if (returning && s.phase == tenhou::LobbyPhase::Lobby) {
                    if (!s.origin_lobby || s.game.started || s.origin_lobby->reservations())
                        throw std::runtime_error("Completed table did not return to the ranked lobby");
                    if (!requeued) {
                        const auto join = session.SubmitOriginLobby("join", "1");
                        if (join.empty()) throw std::runtime_error("Returned lobby could not queue again");
                        send(join);
                        requeued = true;
                    }
                }
                if (requeued && message.tag == "INIT") {
                    if (!s.game.initialized || !s.ranked || s.match_type != 1 ||
                        s.game.players[0].name != login_id || s.game.players[0].known_hand.size() != 13 ||
                        !s.origin_lobby || s.origin_lobby->reservations())
                        throw std::runtime_error("Second table handoff mismatch");
                    std::cout << "PASS native fresh connection, second ranked GO and INIT\n";
                    closesocket(socket); WSACleanup(); return 0;
                }
                if (s.phase != tenhou::LobbyPhase::Game || !s.actions.pending.empty() || s.actions.choices.empty()) continue;
                const auto &choices = s.actions.choices;
                auto rank = [](const tenhou::OnlineAction &a) {
                    return a.kind == "tsumo" || a.kind == "ron" ? 0 : a.kind == "skip" ? 1 : a.kind == "discard" ? 2 : 3;
                };
                const auto best = std::min_element(choices.begin(), choices.end(), [&](const auto &a, const auto &b) { return rank(a) < rank(b); });
                auto replies = session.SubmitAction(s.actions.revision, static_cast<std::size_t>(best - choices.begin()));
                send(replies); ++actions;
                if (actions > 10000) throw std::runtime_error("Too many actions");
            }
        }
    } catch (const std::exception &error) {
        std::cerr << error.what() << '\n'; if (socket != INVALID_SOCKET) closesocket(socket); WSACleanup(); return 1;
    }
}
