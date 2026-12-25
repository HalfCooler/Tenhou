#pragma once
#include <filesystem>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace tenhou {
    struct LocalLoginRecord {
        std::string host, identity;
        unsigned port = 0;
        bool official = false;
    };

    bool ValidOriginLoginId(std::string_view identity);
    std::vector<LocalLoginRecord> ReadLocalLoginRecords(const std::filesystem::path &config);
    std::optional<LocalLoginRecord> FindLocalLoginRecord(const std::filesystem::path &config,
                                                         std::string_view host, unsigned port, bool official);
    void SaveLocalLoginRecord(const std::filesystem::path &config, const LocalLoginRecord &record);
    void RemoveLocalLoginRecord(const std::filesystem::path &config, std::string_view host, unsigned port,
                                std::string_view identity, bool official);
}
