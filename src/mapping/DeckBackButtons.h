#pragma once

#include "dualsense/DualSenseInput.h"

#include <array>
#include <chrono>
#include <cstdint>

namespace asb::mapping {

// A handheld's back buttons arrive through the stream as button combinations
// that Steam Input sends. This turns them back into M1-M4. The buttons that
// take part are held back for a moment, so that a game never sees part of a
// combination. Only the stream session uses it.
class DeckBackButtons {
public:
    using Clock = std::chrono::steady_clock;
    static constexpr std::chrono::milliseconds kWindow{50};
    static constexpr std::chrono::milliseconds kTap{50};

    // Removes the combination's buttons from the state and returns the held
    // back buttons as rear::kRearButtonMasks bits.
    [[nodiscard]] std::uint8_t apply(dualsense::DualSenseInputState& state,
                                     Clock::time_point now) noexcept;
    void reset() noexcept { *this = DeckBackButtons{}; }

private:
    std::uint16_t previous_ = 0;
    // Part of a combination: nothing until it is let go.
    std::uint16_t consumed_ = 0;
    // Held for longer than the window: an ordinary button.
    std::uint16_t passed_ = 0;
    std::uint8_t rear_ = 0;
    std::array<Clock::time_point, 16> since_{};
    std::array<Clock::time_point, 16> tapUntil_{};
};

} // namespace asb::mapping
