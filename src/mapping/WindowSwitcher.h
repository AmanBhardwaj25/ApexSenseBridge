#pragma once

#include "mapping/RadialMenu.h"

#include <chrono>
#include <cstdint>
#include <deque>
#include <vector>

namespace asb::mapping {

inline constexpr double kSwitcherPress = 0.50;
inline constexpr double kSwitcherRearm = 0.35;
inline constexpr std::chrono::milliseconds kSwitcherRepeatDelay{350};
inline constexpr std::chrono::milliseconds kSwitcherRepeat{130};
// How long Tab, Esc and the arrows stay down.
inline constexpr std::chrono::milliseconds kSwitcherTap{40};

struct SwitcherKey {
    std::uint16_t code = 0;
    bool down = false;
};

// Drives Windows' own window switcher with keys. No clock and no output of its
// own; key events come out in the order they have to be sent.
class WindowSwitcher {
public:
    using Clock = std::chrono::steady_clock;

    // The opening button went down.
    void press(Clock::time_point pressedAt) noexcept;
    // Pressed or showing the switcher.
    [[nodiscard]] bool busy() const noexcept { return phase_ != Phase::Idle; }
    // Alt stays down and the player is picking a window.
    [[nodiscard]] bool picking() const noexcept { return phase_ == Phase::Picking; }

    // released: the opening button was let go. dpad: up, down, left, right
    // from bit 0. cancel: the cancel button was just pressed.
    void update(const Sticks& sticks, std::uint8_t dpad, bool released, bool cancel,
                std::chrono::milliseconds longPress, Clock::time_point now,
                std::vector<SwitcherKey>& keys);
    // Forced end: nothing stays down and nothing is chosen.
    void end(std::vector<SwitcherKey>& keys);

private:
    enum class Phase { Idle, Waiting, Picking };
    struct Step {
        SwitcherKey key;
        bool tap; // held for kSwitcherTap before anything else
    };

    void queueTap(std::uint16_t code);
    [[nodiscard]] unsigned direction(const Sticks& sticks, std::uint8_t dpad) noexcept;
    void emit(const SwitcherKey& key, std::vector<SwitcherKey>& keys);
    void drain(Clock::time_point now, std::vector<SwitcherKey>& keys);

    Phase phase_ = Phase::Idle;
    Clock::time_point pressedAt_{};
    std::deque<Step> queue_;
    std::vector<std::uint16_t> down_; // keys emitted as down
    Clock::time_point readyAt_{};
    bool stickOut_ = false;
    unsigned sector_ = 0;
    unsigned dpadDirection_ = 0;
    unsigned direction_ = 0;
    Clock::time_point nextRepeat_{};
    bool repeats_ = false;
};

} // namespace asb::mapping
