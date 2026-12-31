#pragma once

#include "mapping/MappingProfile.h"

#include <cstddef>
#include <memory>
#include <optional>
#include <span>
#include <string>

namespace asb::mapping {

inline constexpr std::size_t kMaximumLineBytes = 1024;
inline constexpr std::size_t kMaximumProfileLines = 2048;

struct ParseError {
    std::size_t line = 0; // 1 is the first line after PROFILE BEGIN
    std::string text;
};

// Parses the lines between PROFILE BEGIN and PROFILE END. modeSource is the
// source index of the mode button, when it is one of M1-M4.
[[nodiscard]] std::shared_ptr<const Profile> parseProfile(
    std::span<const std::string> lines, std::uint32_t revision,
    std::optional<unsigned> modeSource, ParseError& error);

} // namespace asb::mapping
