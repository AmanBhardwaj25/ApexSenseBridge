#include "mapping/WindowSwitcher.h"

#include <algorithm>
#include <array>

namespace asb::mapping {
namespace {

constexpr std::uint16_t kAlt = 0x12;
constexpr std::uint16_t kTab = 0x09;
constexpr std::uint16_t kEscape = 0x1B;
// Directions 1 to 4, in the order of the stick's sectors: up, right, down, left.
constexpr std::array<std::uint16_t, 4> kArrows{0x26, 0x27, 0x28, 0x25};
constexpr std::array<std::uint8_t, 4> kDpadBits{1U << 0, 1U << 3, 1U << 1, 1U << 2};

} // namespace

void WindowSwitcher::press(Clock::time_point pressedAt) noexcept {
    phase_ = Phase::Waiting;
    pressedAt_ = pressedAt;
}

void WindowSwitcher::queueTap(std::uint16_t code) {
    queue_.push_back({{code, true}, true});
    queue_.push_back({{code, false}, false});
}

// The D-pad wins over the stick. On a D-pad diagonal the direction already
// taken stays.
unsigned WindowSwitcher::direction(const Sticks& sticks, std::uint8_t dpad) noexcept {
    const double travel = stickTravel(sticks, true);
    stickOut_ = travel >= (stickOut_ ? kSwitcherRearm : kSwitcherPress);
    sector_ = stickOut_ ? stickSector(sticks, true, 4, sector_) : 0;
    if (dpadDirection_ == 0 || (dpad & kDpadBits[dpadDirection_ - 1]) == 0) {
        dpadDirection_ = 0;
        for (const unsigned candidate : {1U, 3U, 2U, 4U}) {
            if ((dpad & kDpadBits[candidate - 1]) != 0) {
                dpadDirection_ = candidate;
                break;
            }
        }
    }
    return dpadDirection_ != 0 ? dpadDirection_ : sector_;
}

void WindowSwitcher::emit(const SwitcherKey& key, std::vector<SwitcherKey>& keys) {
    if (key.down) down_.push_back(key.code);
    else std::erase(down_, key.code);
    keys.push_back(key);
}

void WindowSwitcher::drain(Clock::time_point now, std::vector<SwitcherKey>& keys) {
    while (!queue_.empty() && now >= readyAt_) {
        const auto step = queue_.front();
        queue_.pop_front();
        emit(step.key, keys);
        if (step.tap) readyAt_ = now + kSwitcherTap;
    }
}

void WindowSwitcher::update(const Sticks& sticks, std::uint8_t dpad, bool released,
                            bool cancel, std::chrono::milliseconds longPress,
                            Clock::time_point now, std::vector<SwitcherKey>& keys) {
    if (phase_ == Phase::Waiting) {
        if (released) {
            // A short press: straight to the previous window.
            queue_.push_back({{kAlt, true}, false});
            queueTap(kTab);
            queue_.push_back({{kAlt, false}, false});
            phase_ = Phase::Idle;
        } else if (now - pressedAt_ >= longPress) {
            queue_.push_back({{kAlt, true}, false});
            queueTap(kTab);
            phase_ = Phase::Picking;
            // A stick or D-pad already held does not step until it moves.
            stickOut_ = false;
            sector_ = dpadDirection_ = 0;
            direction_ = direction(sticks, dpad);
            repeats_ = false;
        }
    } else if (phase_ == Phase::Picking) {
        if (cancel) {
            queueTap(kEscape);
            queue_.push_back({{kAlt, false}, false});
            phase_ = Phase::Idle;
        } else if (released) {
            queue_.push_back({{kAlt, false}, false});
            phase_ = Phase::Idle;
        } else {
            const auto wanted = direction(sticks, dpad);
            const bool moved = wanted != direction_;
            if (wanted != 0 && (moved || (repeats_ && now >= nextRepeat_))) {
                queueTap(kArrows[wanted - 1]);
                nextRepeat_ = now + (moved ? kSwitcherRepeatDelay : kSwitcherRepeat);
                repeats_ = true;
            }
            direction_ = wanted;
            if (wanted == 0) repeats_ = false;
        }
    }
    drain(now, keys);
}

void WindowSwitcher::end(std::vector<SwitcherKey>& keys) {
    // Esc is still owed while picking, or when a cancel has not been sent yet.
    const bool escape = phase_ == Phase::Picking ||
        std::any_of(queue_.begin(), queue_.end(), [](const Step& step) {
            return step.key.code == kEscape && step.key.down;
        });
    queue_.clear();
    phase_ = Phase::Idle;
    readyAt_ = {};
    for (std::size_t i = down_.size(); i-- > 0;) {
        if (down_[i] != kAlt) emit({down_[i], false}, keys);
    }
    if (std::find(down_.begin(), down_.end(), kAlt) == down_.end()) return;
    if (escape) {
        emit({kEscape, true}, keys);
        emit({kEscape, false}, keys);
    }
    emit({kAlt, false}, keys);
}

} // namespace asb::mapping
