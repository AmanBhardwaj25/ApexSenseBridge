#pragma once

#include <array>
#include <chrono>
#include <cstdint>

namespace asb::mapping {

enum class StickRole : std::uint8_t { Off, Pointer, Scroll, Wasd, Arrows };

// Units per second of a fully deflected stick, for each step of speed=.
inline constexpr double kPointerPixelsPerSpeed = 30.0; // 50 is 1500 pixels
inline constexpr double kScrollUnitsPerSpeed = 40.0;   // 120 units are one notch
inline constexpr double kSlowFactor = 0.25;
// Acceleration: at the edge the speed climbs to 1 + accel/100 * this.
inline constexpr double kBoostFactor = 1.5;
inline constexpr double kBoostTravel = 0.9;
inline constexpr std::chrono::milliseconds kBoostRamp{500};
inline constexpr std::chrono::milliseconds kMotionTick{4};
// A longer gap counts as this much, so that nothing ever jumps.
inline constexpr std::chrono::milliseconds kMotionLongestStep{20};

// One stick after dead zone and curve: -1 to 1, y downwards.
struct MotionStick {
    StickRole role = StickRole::Off;
    float x = 0;
    float y = 0;
    std::uint8_t speed = 50;
    std::uint8_t accel = 0;

    [[nodiscard]] bool moves() const noexcept {
        return (role == StickRole::Pointer || role == StickRole::Scroll) && (x != 0 || y != 0);
    }
    bool operator==(const MotionStick&) const = default;
};

struct MotionInput {
    std::array<MotionStick, 2> sticks{};
    bool slow = false;

    [[nodiscard]] bool active() const noexcept {
        return sticks[0].moves() || sticks[1].moves();
    }
    bool operator==(const MotionInput&) const = default;
};

// Whole pixels and wheel units; wheel is positive upwards and to the right.
struct MotionStep {
    int x = 0;
    int y = 0;
    int wheelX = 0;
    int wheelY = 0;
};

// Pointer and scroll distance over time. No clock and no output of its own.
class MouseMotion {
public:
    using Clock = std::chrono::steady_clock;

    // The distance since the last call, with fractions carried over. Input
    // that is not active starts everything over.
    [[nodiscard]] MotionStep step(const MotionInput& input, Clock::time_point now) noexcept;
    void reset() noexcept { *this = MouseMotion{}; }

private:
    bool running_ = false;
    Clock::time_point last_{};
    std::array<double, 2> edge_{}; // seconds at the edge, per stick
    std::array<double, 4> rest_{}; // x, y, wheelX, wheelY
};

} // namespace asb::mapping
