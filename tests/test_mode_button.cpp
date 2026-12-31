#ifdef NDEBUG
#undef NDEBUG
#endif

#include "mapping/FeedbackPulse.h"
#include "mapping/ModeButtonFilter.h"

#include <cassert>

namespace {

using namespace std::chrono_literals;
using asb::controller::ControllerType;
using asb::dualsense::DualSenseInputState;
namespace button = asb::dualsense::button;
namespace rear = asb::platform::rear;

constexpr std::uint8_t kM3 = 0x10;

struct Harness {
    asb::mapping::ModeButtonFilter filter{kM3};
    rear::RearAction action{button::kOptions, 0};
    asb::mapping::ModeButtonFilter::Clock::time_point now{};
    DualSenseInputState state{};

    asb::mapping::ModeButtonEvents step(bool mode, std::uint16_t physical,
                                        std::uint16_t mapped = 0,
                                        std::chrono::milliseconds advance = 1ms) {
        now += advance;
        state = {};
        state.buttons = static_cast<std::uint16_t>(physical | mapped);
        return filter.apply(state, {mode ? kM3 : std::uint8_t{0}, physical, mapped}, action, now);
    }
};

void testCommands() {
    const struct { std::uint16_t face; ControllerType type; } kSwitches[] = {
        {button::kSquare, ControllerType::Xbox360},
        {button::kTriangle, ControllerType::DualSense},
        {button::kCircle, ControllerType::DualShock4},
    };
    for (const auto& entry : kSwitches) {
        Harness h;
        h.step(true, 0);
        const auto events = h.step(true, entry.face);
        assert(events.requested == entry.type && !events.saveRequested);
        assert(h.state.buttons == 0);
        // Held: no repeat.
        assert(!h.step(true, entry.face).requested);
    }
    Harness h;
    const auto save = h.step(true, button::kCross);
    assert(save.saveRequested && !save.requested && h.state.buttons == 0);
}

void testSuppressedUntilReleased() {
    Harness h;
    h.step(true, 0);
    h.step(true, button::kSquare);
    h.step(false, button::kSquare);
    assert(h.state.buttons == 0);
    h.step(false, button::kSquare, 0, 200ms);
    assert(h.state.buttons == 0);
    h.step(false, 0);
    h.step(false, button::kSquare);
    assert(h.state.buttons == button::kSquare);

    // A button held before the mode button is suppressed but is no command.
    Harness held;
    held.step(false, button::kCross);
    assert(held.state.buttons == button::kCross);
    const auto events = held.step(true, button::kCross);
    assert(!events.saveRequested && held.state.buttons == 0);
    held.step(false, button::kCross);
    assert((held.state.buttons & button::kCross) == 0);
    assert((held.state.buttons & button::kOptions) != 0);

    // Other buttons and a rear button mapped to a face button keep working.
    Harness other;
    other.step(true, button::kL1 | button::kSquare, button::kCross);
    assert(other.state.buttons == (button::kL1 | button::kCross));
}

void testTap() {
    Harness h;
    h.step(true, 0);
    assert(h.state.buttons == 0);
    h.step(true, 0, 0, 2000ms);
    assert(h.state.buttons == 0);
    h.step(false, 0);
    assert(h.state.buttons == button::kOptions);
    // Advances with time alone, as in the timeout branch.
    h.step(false, 0, 0, 49ms);
    assert(h.state.buttons == button::kOptions);
    h.step(false, 0, 0, 1ms);
    assert(h.state.buttons == 0);

    Harness used;
    used.step(true, 0);
    used.step(true, button::kTriangle);
    used.step(true, 0);
    used.step(false, 0);
    assert(used.state.buttons == 0);
    // The next press taps again.
    used.step(true, 0);
    used.step(false, 0);
    assert(used.state.buttons == button::kOptions);

    Harness trigger;
    trigger.action = {button::kL2, 0};
    trigger.step(true, 0);
    trigger.step(false, 0);
    assert(trigger.state.l2 == 255 && trigger.state.buttons == button::kL2);

    // The action is the one bound when the button went down.
    Harness changed;
    changed.step(true, 0);
    changed.action = {button::kPs, 0};
    changed.step(false, 0);
    assert(changed.state.buttons == button::kOptions);
}

void testPulse() {
    asb::mapping::FeedbackPulse pulse;
    const asb::mapping::FeedbackPulse::Clock::time_point start{};
    assert(!pulse.on(start));
    pulse.start(1, start);
    assert(pulse.on(start) && pulse.on(start + 149ms));
    assert(!pulse.on(start + 150ms));
    assert(!pulse.on(start + 300ms));
    pulse.start(2, start);
    assert(pulse.on(start + 10ms));
    assert(!pulse.on(start + 200ms));
    assert(pulse.on(start + 280ms));
    assert(!pulse.on(start + 420ms));
    assert(!pulse.on(start + 600ms));
}

} // namespace

int main() {
    testCommands();
    testSuppressedUntilReleased();
    testTap();
    testPulse();
    return 0;
}
