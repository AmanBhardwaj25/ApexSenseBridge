#pragma once

#include <chrono>

namespace asb::mapping {

// Timing of the short confirmation pulses on the grip motors.
class FeedbackPulse {
public:
    using Clock = std::chrono::steady_clock;
    static constexpr std::chrono::milliseconds kOn{150};
    static constexpr std::chrono::milliseconds kOff{120};

    void start(unsigned count, Clock::time_point now) noexcept {
        count_ = count;
        started_ = now;
    }

    void cancel() noexcept { count_ = 0; }

    // True while the motors should run.
    [[nodiscard]] bool on(Clock::time_point now) noexcept {
        if (count_ == 0) return false;
        const auto elapsed = now - started_;
        const auto period = kOn + kOff;
        if (elapsed >= period * count_ - kOff) {
            count_ = 0;
            return false;
        }
        return elapsed % period < kOn;
    }

private:
    unsigned count_ = 0;
    Clock::time_point started_{};
};

} // namespace asb::mapping
