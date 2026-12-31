#pragma once

#include "controller/ControllerType.h"
#include "platform/PhysicalInputSource.h"
#include "platform/RearButtonBindings.h"

#include <chrono>
#include <cstdint>
#include <optional>

namespace asb::mapping {

inline constexpr std::chrono::milliseconds kModeTapDuration{50};

struct ModeButtonEvents {
    std::optional<controller::ControllerType> requested;
    bool saveRequested = false;
    // The button was released without a command: its own action is due.
    bool tapped = false;
};

// Holding the mode button turns the face buttons into commands. The source
// must not map the mode button itself: its action is passed in here and is
// emitted as a short tap on release when no command was used.
class ModeButtonFilter {
public:
    using Clock = std::chrono::steady_clock;

    explicit constexpr ModeButtonFilter(std::uint8_t modeMask) noexcept : mask_(modeMask) {}

    ModeButtonEvents apply(dualsense::DualSenseInputState& state,
                           const platform::PhysicalRawButtons& raw,
                           const platform::rear::RearAction& modeAction,
                           Clock::time_point now) noexcept {
        namespace button = dualsense::button;
        constexpr std::uint16_t kCommandButtons =
            button::kSquare | button::kTriangle | button::kCircle | button::kCross;
        ModeButtonEvents events;
        const bool held = (raw.rear & mask_) != 0;
        const auto faces = static_cast<std::uint16_t>(raw.physical & kCommandButtons);
        const auto pressed = static_cast<std::uint16_t>(faces & ~previousFaces_);

        if (held && !held_) {
            used_ = false;
            heldAction_ = modeAction;
        }
        if (held) {
            if ((pressed & button::kSquare) != 0) events.requested = controller::ControllerType::Xbox360;
            if ((pressed & button::kTriangle) != 0) events.requested = controller::ControllerType::DualSense;
            if ((pressed & button::kCircle) != 0) events.requested = controller::ControllerType::DualShock4;
            events.saveRequested = (pressed & button::kCross) != 0;
            if (pressed != 0) used_ = true;
        } else if (held_ && !used_) {
            tapAction_ = heldAction_;
            tapUntil_ = now + kModeTapDuration;
            events.tapped = true;
        }
        // Each button stays suppressed until it is released.
        suppressed_ = static_cast<std::uint16_t>((suppressed_ & faces) | (held ? faces : 0));
        held_ = held;
        previousFaces_ = faces;

        // A rear button mapped to the same action keeps working.
        state.buttons = static_cast<std::uint16_t>(state.buttons & ~(suppressed_ & ~raw.mapped));
        if (tapUntil_ && now < *tapUntil_) {
            platform::rear::RearButtonBindings tap{};
            tap[0] = tapAction_;
            platform::rear::applyRearButtons(platform::rear::kRearButtonMasks[0], tap, state);
        } else {
            tapUntil_.reset();
        }
        return events;
    }

    // Drops an action captured before the mappings changed.
    void forgetAction() noexcept {
        heldAction_ = tapAction_ = {};
        tapUntil_.reset();
    }

    void reset() noexcept { *this = ModeButtonFilter(mask_); }

private:
    std::uint8_t mask_;
    bool held_ = false;
    bool used_ = false;
    std::uint16_t previousFaces_ = 0;
    std::uint16_t suppressed_ = 0;
    platform::rear::RearAction heldAction_{};
    platform::rear::RearAction tapAction_{};
    std::optional<Clock::time_point> tapUntil_;
};

} // namespace asb::mapping
