#include "local_credentials.hpp"
#include <nlohmann/json.hpp>
#include <windows.h>
#include <wincrypt.h>
#include <algorithm>
#include <fstream>
#include <memory>
#include <stdexcept>
#include <vector>

namespace tenhou {
    namespace {
        using Json = nlohmann::json;
        constexpr std::uintmax_t kMaximumRecordBytes = 16384;

        std::filesystem::path RecordFile(const std::filesystem::path &config) {
            return config.parent_path() / L"local-login.dat";
        }

        std::filesystem::path LegacyResumeFile(const std::filesystem::path &config) {
            return config.parent_path() / L"platform-resume.dat";
        }

        struct LocalFreeBuffer {
            void operator()(BYTE *data) const noexcept { LocalFree(data); }
        };

        std::string NormalizeHost(std::string host) {
            if (host == "localhost") return "127.0.0.1";
            return host;
        }

        bool SameTarget(const LocalLoginRecord &record, const std::string_view host, const unsigned port,
                        const bool official) {
            return record.official == official && record.port == port &&
                   NormalizeHost(record.host) == NormalizeHost(std::string(host));
        }

        std::optional<Json> ReadProtectedJson(const std::filesystem::path &file) {
            std::error_code ec;
            const auto size = std::filesystem::file_size(file, ec);
            if (ec || size == 0 || size > kMaximumRecordBytes) return std::nullopt;
            std::ifstream input(file, std::ios::binary);
            std::vector<BYTE> encrypted(static_cast<std::size_t>(size));
            if (!input.read(reinterpret_cast<char *>(encrypted.data()), static_cast<std::streamsize>(encrypted.size())))
                return std::nullopt;
            DATA_BLOB source{static_cast<DWORD>(encrypted.size()), encrypted.data()}, clear{};
            if (!CryptUnprotectData(&source, nullptr, nullptr, nullptr, nullptr, CRYPTPROTECT_UI_FORBIDDEN, &clear))
                return std::nullopt;
            std::unique_ptr<BYTE, LocalFreeBuffer> release(clear.pbData);
            try {
                return Json::parse(clear.pbData, clear.pbData + clear.cbData);
            } catch (const Json::exception &) {
                return std::nullopt;
            }
        }

        void WriteProtectedJson(const std::filesystem::path &file, const Json &document) {
            auto text = document.dump();
            DATA_BLOB source{static_cast<DWORD>(text.size()), reinterpret_cast<BYTE *>(text.data())}, encrypted{};
            if (!CryptProtectData(&source, nullptr, nullptr, nullptr, nullptr, CRYPTPROTECT_UI_FORBIDDEN, &encrypted))
                throw std::runtime_error("Cannot protect saved local login record");
            std::unique_ptr<BYTE, LocalFreeBuffer> release(encrypted.pbData);
            auto temporary = file;
            temporary += L".tmp";
            {
                std::ofstream output(temporary, std::ios::binary | std::ios::trunc);
                output.write(reinterpret_cast<const char *>(encrypted.pbData), encrypted.cbData);
                output.close();
                if (!output) throw std::runtime_error("Cannot write saved local login record");
            }
            if (!MoveFileExW(temporary.c_str(), file.c_str(), MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH))
                throw std::runtime_error("Cannot replace saved local login record");
        }

        bool ValidRecord(const LocalLoginRecord &record) {
            return record.port >= 1 && record.port <= 65535 && !record.host.empty() && record.host.size() <= 253 &&
                   ValidOriginLoginId(record.identity);
        }

        std::optional<LocalLoginRecord> ParseRecord(const Json &item) {
            try {
                LocalLoginRecord record{item.at("host").get<std::string>(), item.at("identity").get<std::string>(),
                                        static_cast<unsigned>(item.at("port").get<int>()),
                                        item.value("official", false)};
                if (ValidRecord(record)) return record;
            } catch (const Json::exception &) {
            }
            return std::nullopt;
        }

        std::vector<LocalLoginRecord> ReadLegacyResume(const std::filesystem::path &config) {
            const auto document = ReadProtectedJson(LegacyResumeFile(config));
            if (!document) return {};
            try {
                if (document->at("version") != 1) return {};
                LocalLoginRecord record{document->at("host").get<std::string>(),
                                        document->at("identity").get<std::string>(),
                                        static_cast<unsigned>(document->at("port").get<int>()), false};
                // C01 resume_token is discarded. A02 keeps only host/port/id isolation.
                if (ValidRecord(record)) return {record};
            } catch (const Json::exception &) {
            }
            return {};
        }
    }

    bool ValidOriginLoginId(const std::string_view identity) {
        if (identity == "NoName") return true;
        if (identity.size() != 19 || identity.compare(0, 2, "ID") != 0 || identity[10] != '-') return false;
        const auto alnum = [](const char c) {
            return (c >= '0' && c <= '9') || (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z');
        };
        return std::all_of(identity.begin() + 2, identity.begin() + 10, alnum) &&
               std::all_of(identity.begin() + 11, identity.end(), alnum);
    }

    std::vector<LocalLoginRecord> ReadLocalLoginRecords(const std::filesystem::path &config) {
        std::vector<LocalLoginRecord> records;
        if (const auto document = ReadProtectedJson(RecordFile(config))) {
            try {
                if (document->at("version") == 2 && document->at("records").is_array()) {
                    for (const auto &item : document->at("records")) {
                        if (const auto record = ParseRecord(item)) records.push_back(*record);
                    }
                    return records;
                }
            } catch (const Json::exception &) {
            }
        }
        return ReadLegacyResume(config);
    }

    std::optional<LocalLoginRecord> FindLocalLoginRecord(const std::filesystem::path &config,
                                                         const std::string_view host, const unsigned port,
                                                         const bool official) {
        for (const auto &record : ReadLocalLoginRecords(config)) {
            if (SameTarget(record, host, port, official)) return record;
        }
        return std::nullopt;
    }

    void SaveLocalLoginRecord(const std::filesystem::path &config, const LocalLoginRecord &record) {
        if (config.empty() || !ValidRecord(record))
            throw std::runtime_error("Invalid local login record");
        auto records = ReadLocalLoginRecords(config);
        records.erase(std::remove_if(records.begin(), records.end(), [&](const LocalLoginRecord &item) {
                          return SameTarget(item, record.host, record.port, record.official);
                      }),
                      records.end());
        records.push_back(record);
        Json list = Json::array();
        for (const auto &item : records) {
            list.push_back({{"host", NormalizeHost(item.host)},
                            {"port", item.port},
                            {"identity", item.identity},
                            {"official", item.official}});
        }
        WriteProtectedJson(RecordFile(config), Json{{"version", 2}, {"records", list}});
    }

    void RemoveLocalLoginRecord(const std::filesystem::path &config, const std::string_view host, const unsigned port,
                                const std::string_view identity, const bool official) {
        if (config.empty()) return;
        auto records = ReadLocalLoginRecords(config);
        const auto before = records.size();
        records.erase(std::remove_if(records.begin(), records.end(), [&](const LocalLoginRecord &item) {
                          return SameTarget(item, host, port, official) && item.identity == identity;
                      }),
                      records.end());
        if (records.size() == before) return;
        if (records.empty()) {
            std::filesystem::remove(RecordFile(config));
            return;
        }
        Json list = Json::array();
        for (const auto &item : records) {
            list.push_back({{"host", NormalizeHost(item.host)},
                            {"port", item.port},
                            {"identity", item.identity},
                            {"official", item.official}});
        }
        WriteProtectedJson(RecordFile(config), Json{{"version", 2}, {"records", list}});
    }
}
