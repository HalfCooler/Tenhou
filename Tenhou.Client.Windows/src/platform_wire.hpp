#pragma once
#include "network_protocol.hpp"
#include "table_event.hpp"
#include <filesystem>
#include <optional>
#include <string_view>

namespace tenhou {
    class PlatformFramer {
    public:
        std::vector<std::string> Feed(std::string_view bytes);
        bool pending() const { return prefix_size_ != 0; }

    private:
        unsigned prefix_size_ = 0;
        std::uint32_t length_ = 0;
        std::string buffer_;
    };

    struct DecodedPlatformFrame {
        std::string type;
        std::optional<TableEvent> table_event;
        NetworkMessage message;
    };

    std::string FramePlatformJson(std::string_view payload);
    std::string EncodePlatformFrame(const NetworkMessage &message);
    std::string EncodePlatformBarrier(std::string_view type, std::string_view match_id);
    std::string EncodePlatformStructuredAction(std::string_view match_id, std::uint64_t window_id,
                                               std::string_view kind, const std::vector<int> &tiles);
    NetworkMessage DecodePlatformFrame(std::string_view payload);
    DecodedPlatformFrame DecodePlatformPayload(std::string_view payload);
    NetworkMessage PlatformCommand(NetworkMessage message);
    NetworkMessage PlatformEvent(NetworkMessage message);

    struct PlatformResume {
        std::string host, identity, token;
        unsigned port = 0;
    };
    bool ValidResumeToken(std::string_view token);
    std::optional<PlatformResume> ReadPlatformResume(const std::filesystem::path &config);
    void SavePlatformResume(const std::filesystem::path &config, const PlatformResume &saved);
    void RemovePlatformResume(const std::filesystem::path &config, std::string_view token);
}
