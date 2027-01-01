#pragma once

#include "stream/StreamSession.h"

#include <cstdint>
#include <filesystem>
#include <optional>
#include <string>
#include <vector>

namespace asb::stream {

struct StreamOptions {
    Settings session;
    std::optional<std::string> sessionToken;
    std::optional<std::uint32_t> ownerProcessId;
    std::filesystem::path viiper;
    bool mappingSendInput = false;
};

// The arguments of bridge-stream, without the program and command names.
[[nodiscard]] bool parseStreamOptions(const std::vector<std::wstring>& arguments,
                                      StreamOptions& options, std::string& error);

} // namespace asb::stream
