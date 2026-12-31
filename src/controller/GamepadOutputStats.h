#pragma once

#include <atomic>
#include <cstdint>
#include <ostream>
#include <string_view>

namespace asb::controller {

// What games sent to a virtual DualShock 4 or Xbox 360 pad, to tell a game that
// sends no rumble from rumble the bridge lost.
struct GamepadOutputStats {
    std::uint64_t reports = 0;
    std::uint64_t rumbleRequests = 0;
    // Counted whether or not the report asked for a rumble update.
    std::uint64_t nonZeroMotorReports = 0;
    // DualShock 4 only.
    std::uint8_t lastFlags = 0;
    std::uint8_t maximumSmallMotor = 0;
    std::uint8_t maximumLargeMotor = 0;
};

// record() runs on the backend's callback thread, one call at a time.
class GamepadOutputCounters {
public:
    void record(std::uint8_t flags, bool requestsRumble, std::uint8_t smallMotor,
                std::uint8_t largeMotor) noexcept {
        reports_.fetch_add(1, std::memory_order_relaxed);
        if (requestsRumble) rumbleRequests_.fetch_add(1, std::memory_order_relaxed);
        if (smallMotor != 0 || largeMotor != 0) {
            nonZeroMotorReports_.fetch_add(1, std::memory_order_relaxed);
        }
        lastFlags_.store(flags, std::memory_order_relaxed);
        if (smallMotor > maximumSmallMotor_.load(std::memory_order_relaxed)) {
            maximumSmallMotor_.store(smallMotor, std::memory_order_relaxed);
        }
        if (largeMotor > maximumLargeMotor_.load(std::memory_order_relaxed)) {
            maximumLargeMotor_.store(largeMotor, std::memory_order_relaxed);
        }
    }

    [[nodiscard]] GamepadOutputStats snapshot() const noexcept {
        return {reports_.load(std::memory_order_relaxed),
                rumbleRequests_.load(std::memory_order_relaxed),
                nonZeroMotorReports_.load(std::memory_order_relaxed),
                lastFlags_.load(std::memory_order_relaxed),
                maximumSmallMotor_.load(std::memory_order_relaxed),
                maximumLargeMotor_.load(std::memory_order_relaxed)};
    }

private:
    std::atomic_uint64_t reports_{0};
    std::atomic_uint64_t rumbleRequests_{0};
    std::atomic_uint64_t nonZeroMotorReports_{0};
    std::atomic_uint8_t lastFlags_{0};
    std::atomic_uint8_t maximumSmallMotor_{0};
    std::atomic_uint8_t maximumLargeMotor_{0};
};

// One key=value line per field, each key starting with the prefix.
inline void writeGamepadOutputStats(std::ostream& output, std::string_view prefix,
                                    const GamepadOutputStats& stats) {
    output << prefix << "_output_reports=" << stats.reports << '\n'
           << prefix << "_rumble_reports=" << stats.rumbleRequests << '\n'
           << prefix << "_nonzero_motor_reports=" << stats.nonZeroMotorReports << '\n'
           << prefix << "_last_flags=" << static_cast<unsigned>(stats.lastFlags) << '\n'
           << prefix << "_max_small_motor=" << static_cast<unsigned>(stats.maximumSmallMotor) << '\n'
           << prefix << "_max_large_motor=" << static_cast<unsigned>(stats.maximumLargeMotor) << '\n';
}

} // namespace asb::controller
