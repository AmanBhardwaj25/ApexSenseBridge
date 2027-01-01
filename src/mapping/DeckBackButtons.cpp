#include "mapping/DeckBackButtons.h"

#include "platform/RearButtonBindings.h"

namespace asb::mapping {
namespace {

namespace button = dualsense::button;

constexpr std::uint16_t kMembers =
    button::kCreate | button::kOptions | button::kL3 | button::kR3;

struct Combination {
    std::uint16_t buttons;
    std::uint8_t rear;
};

// Top left (M4), top right (M3), bottom left (M2), bottom right (M1). None has
// L1 or R1, so none comes near the emergency stop.
constexpr std::array<Combination, 4> kCombinations{{
    {button::kCreate | button::kOptions | button::kL3, platform::rear::kRearButtonMasks[3]},
    {button::kCreate | button::kOptions | button::kR3, platform::rear::kRearButtonMasks[2]},
    {button::kCreate | button::kL3 | button::kR3, platform::rear::kRearButtonMasks[1]},
    {button::kOptions | button::kL3 | button::kR3, platform::rear::kRearButtonMasks[0]},
}};

} // namespace

std::uint8_t DeckBackButtons::apply(dualsense::DualSenseInputState& state,
                                    Clock::time_point now) noexcept {
    const auto down = static_cast<std::uint16_t>(state.buttons & kMembers);
    const auto pressed = static_cast<std::uint16_t>(down & ~previous_);
    const auto released = static_cast<std::uint16_t>(previous_ & ~down);
    for (unsigned bit = 0; bit < 16; ++bit) {
        const auto mask = static_cast<std::uint16_t>(1U << bit);
        if ((pressed & mask) != 0) since_[bit] = now;
        // Let go before the window ran out: the game still gets the press.
        if ((released & mask) != 0 && ((consumed_ | passed_) & mask) == 0) {
            tapUntil_[bit] = now + kTap;
        }
    }
    consumed_ &= down;
    passed_ &= down;

    for (const auto& combination : kCombinations) {
        if ((down & combination.buttons) != combination.buttons) {
            rear_ = static_cast<std::uint8_t>(rear_ & ~combination.rear);
        } else if ((rear_ & combination.rear) == 0 && (passed_ & combination.buttons) == 0 &&
                   (combination.buttons & ~consumed_) != 0) {
            rear_ = static_cast<std::uint8_t>(rear_ | combination.rear);
            consumed_ = static_cast<std::uint16_t>(consumed_ | combination.buttons);
        }
    }

    std::uint16_t shown = 0;
    for (unsigned bit = 0; bit < 16; ++bit) {
        const auto mask = static_cast<std::uint16_t>(1U << bit);
        if ((down & ~consumed_ & mask) != 0 && now - since_[bit] >= kWindow) {
            passed_ = static_cast<std::uint16_t>(passed_ | mask);
        }
        if ((kMembers & mask) != 0 && now < tapUntil_[bit]) {
            shown = static_cast<std::uint16_t>(shown | mask);
        }
    }
    previous_ = down;
    state.buttons = static_cast<std::uint16_t>((state.buttons & ~kMembers) | passed_ | shown);
    return rear_;
}

} // namespace asb::mapping
