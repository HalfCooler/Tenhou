#pragma once
#include "online_game.hpp"
#include <cstdint>
#include <string>
#include <vector>

namespace tenhou {
    struct StructuredActionWindow;

    struct OnlineAction {
        std::string kind, label;
        std::vector<int> tiles;
        std::vector<std::string> messages;
        int suit = -1; // dingque parameter; never a physical tile ID.
    };

    struct ActionSnapshot {
        bool enabled = false;
        std::uint64_t revision = 0;
        std::string pending;
        std::vector<OnlineAction> choices;
    };

    // A request controller, never an authority for scores, yaku or hidden tiles.
    class OnlineActions {
    public:
        ActionSnapshot snapshot;
        bool official = false;

        void Receive(const NetworkMessage &message, const OnlineState &before, const OnlineState &after);
        void ReceiveStructured(const TableEvent &event, const OnlineState &after);

        std::vector<std::string> Submit(std::uint64_t revision, std::size_t index);

    private:
        OnlineAction pending_;

        void Offer(const OnlineState &state, unsigned hint);
        void OfferStructured(const StructuredActionWindow &window);
    };

    std::string ActionStateJson(const ActionSnapshot &state);
} // namespace tenhou
