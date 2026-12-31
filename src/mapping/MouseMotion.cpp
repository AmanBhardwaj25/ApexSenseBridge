#include "mapping/MouseMotion.h"

#include <algorithm>
#include <cmath>

namespace asb::mapping {

MotionStep MouseMotion::step(const MotionInput& input, Clock::time_point now) noexcept {
    if (!input.active()) {
        reset();
        return {};
    }
    const auto elapsed = running_
        ? std::clamp<Clock::duration>(now - last_, Clock::duration::zero(), kMotionLongestStep)
        : Clock::duration(kMotionTick);
    running_ = true;
    last_ = now;
    const double seconds = std::chrono::duration<double>(elapsed).count();
    const double ramp = std::chrono::duration<double>(kBoostRamp).count();

    for (std::size_t i = 0; i < input.sticks.size(); ++i) {
        const auto& stick = input.sticks[i];
        if (!stick.moves()) {
            edge_[i] = 0;
            continue;
        }
        edge_[i] = std::hypot(stick.x, stick.y) >= kBoostTravel
            ? std::min(edge_[i] + seconds, ramp) : 0.0;
        const double boost = 1.0 + stick.accel / 100.0 * kBoostFactor * (edge_[i] / ramp);
        if (stick.role == StickRole::Pointer) {
            const double distance = stick.speed * kPointerPixelsPerSpeed * boost *
                                    (input.slow ? kSlowFactor : 1.0) * seconds;
            rest_[0] += stick.x * distance;
            rest_[1] += stick.y * distance;
        } else {
            const double distance = stick.speed * kScrollUnitsPerSpeed * boost * seconds;
            rest_[2] += stick.x * distance;
            rest_[3] -= stick.y * distance;
        }
    }

    std::array<int, 4> whole{};
    for (std::size_t i = 0; i < rest_.size(); ++i) {
        // A sum that is a hair short of a whole number is that number.
        whole[i] = static_cast<int>(rest_[i] + std::copysign(1e-7, rest_[i]));
        rest_[i] -= whole[i];
    }
    return {whole[0], whole[1], whole[2], whole[3]};
}

} // namespace asb::mapping
