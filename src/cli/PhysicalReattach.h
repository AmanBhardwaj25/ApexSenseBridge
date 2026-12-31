#pragma once

#include "core/DeviceInfo.h"
#include "dualsense/DualSenseInput.h"
#include "flydigi/Apex5Protocol.h"
#include "platform/PhysicalInputSource.h"

#include <algorithm>
#include <array>
#include <cctype>
#include <chrono>
#include <cstddef>
#include <cstdint>
#include <optional>
#include <string>
#include <string_view>
#include <vector>

namespace asb::cli {

inline constexpr std::chrono::milliseconds kReattachPollInterval{500};
inline constexpr std::chrono::milliseconds kReattachNeutralKeepalive{100};
inline constexpr std::chrono::milliseconds kWiredApex5SilenceTolerance{600};
inline constexpr std::chrono::milliseconds kShortSilence{2000};
inline constexpr std::chrono::milliseconds kReattachBackoffFirst{5000};
inline constexpr std::chrono::milliseconds kReattachBackoffMaximum{30000};
inline constexpr std::uint8_t kReturnHeldTriggerTravel = 30;

// Compares elapsed time, so that no duration is ever added to a time point.
[[nodiscard]] constexpr bool reattachDeadlinePassed(
    std::chrono::steady_clock::duration lostFor, std::chrono::seconds window,
    bool unlimited) noexcept {
    return !unlimited && lostFor >= window;
}

// How long to leave a returning controller alone. strikes counts the losses
// over the budget and the failures that would otherwise have ended the session.
[[nodiscard]] constexpr std::chrono::milliseconds reattachBackoff(unsigned int strikes) noexcept {
    if (strikes == 0) return std::chrono::milliseconds(0);
    const auto wait = kReattachBackoffFirst * (1 << (std::min)(strikes - 1U, 3U));
    return (std::min)(wait, kReattachBackoffMaximum);
}

// Buttons, D-pad directions and triggers held when the controller comes back do
// nothing until they are released.
class ReturnHeldInput {
public:
    void arm() noexcept { armed_ = true; }

    void apply(dualsense::DualSenseInputState& state,
               platform::PhysicalRawButtons& raw) noexcept {
        const auto buttons = static_cast<std::uint16_t>(state.buttons | raw.physical);
        const auto dpad = static_cast<std::uint8_t>(state.dpad | raw.dpad);
        const bool l2 = (std::max)(state.l2, raw.l2) > kReturnHeldTriggerTravel;
        const bool r2 = (std::max)(state.r2, raw.r2) > kReturnHeldTriggerTravel;
        if (armed_) {
            armed_ = false;
            buttons_ = buttons;
            dpad_ = dpad;
            rear_ = raw.rear;
            l2_ = l2;
            r2_ = r2;
        } else {
            buttons_ = static_cast<std::uint16_t>(buttons_ & buttons);
            dpad_ = static_cast<std::uint8_t>(dpad_ & dpad);
            rear_ = static_cast<std::uint8_t>(rear_ & raw.rear);
            l2_ = l2_ && l2;
            r2_ = r2_ && r2;
        }
        state.buttons = static_cast<std::uint16_t>(state.buttons & ~buttons_);
        raw.physical = static_cast<std::uint16_t>(raw.physical & ~buttons_);
        raw.mapped = static_cast<std::uint16_t>(raw.mapped & ~buttons_);
        state.dpad = static_cast<std::uint8_t>(state.dpad & ~dpad_);
        raw.dpad = static_cast<std::uint8_t>(raw.dpad & ~dpad_);
        raw.rear = static_cast<std::uint8_t>(raw.rear & ~rear_);
        if (l2_) state.l2 = raw.l2 = 0;
        if (r2_) state.r2 = raw.r2 = 0;
    }

private:
    bool armed_ = false;
    std::uint16_t buttons_ = 0;
    std::uint8_t dpad_ = 0;
    std::uint8_t rear_ = 0;
    bool l2_ = false;
    bool r2_ = false;
};

enum class PhysicalLossCause {
    InputDisconnected,
    InputStale,
    InputFailed,
    FeedbackFailed,
};

[[nodiscard]] constexpr std::string_view describePhysicalLossCause(
    PhysicalLossCause cause) noexcept {
    switch (cause) {
    case PhysicalLossCause::InputDisconnected: return "physical input disconnected";
    case PhysicalLossCause::InputStale: return "physical input silent";
    case PhysicalLossCause::InputFailed: return "physical input failed";
    case PhysicalLossCause::FeedbackFailed: return "feedback write failed";
    }
    return "unknown";
}

class PhysicalReattachBudget {
public:
    using Clock = std::chrono::steady_clock;
    static constexpr auto kWindow = std::chrono::minutes(10);
    static constexpr std::size_t kMaximumPerWindow = 6;

    [[nodiscard]] bool allows(Clock::time_point now = Clock::now()) const noexcept {
        return recent(now) < kMaximumPerWindow;
    }

    void record(Clock::time_point now = Clock::now()) noexcept {
        losses_[next_] = now;
        next_ = (next_ + 1) % kMaximumPerWindow;
    }

    void forgiveLatest() noexcept {
        next_ = (next_ + kMaximumPerWindow - 1) % kMaximumPerWindow;
        losses_[next_].reset();
    }

    [[nodiscard]] std::size_t recent(Clock::time_point now = Clock::now()) const noexcept {
        std::size_t count = 0;
        for (const auto& at : losses_) {
            if (at && now - *at < kWindow) ++count;
        }
        return count;
    }

private:
    std::array<std::optional<Clock::time_point>, kMaximumPerWindow> losses_{};
    std::size_t next_ = 0;
};

class IsolationRefreshGrace {
public:
    using Clock = std::chrono::steady_clock;
    static constexpr auto kMaximum = std::chrono::seconds(30);

    [[nodiscard]] bool exhausted(Clock::time_point now = Clock::now()) noexcept {
        if (!failingSince_) failingSince_ = now;
        return now - *failingSince_ >= kMaximum;
    }

    void reset() noexcept { failingSince_.reset(); }

private:
    std::optional<Clock::time_point> failingSince_;
};

class ControllerOutputRestartBudget {
public:
    static constexpr unsigned int kMaximumPerLoss = 2;

    [[nodiscard]] bool take(std::uint64_t mappedReports, std::uint64_t vendorStates) noexcept {
        if (mappedReports != 0 || vendorStates == 0 || used_ >= kMaximumPerLoss) return false;
        ++used_;
        return true;
    }

    void reset() noexcept { used_ = 0; }

private:
    unsigned int used_ = 0;
};

[[nodiscard]] constexpr bool isShortSilence(PhysicalLossCause cause,
                                            std::chrono::milliseconds lostFor) noexcept {
    return cause == PhysicalLossCause::InputStale && lostFor < kShortSilence;
}

[[nodiscard]] inline dualsense::DualSenseInputState holdDuringSilence(
    dualsense::DualSenseInputState state) noexcept {
    const dualsense::DualSenseInputState neutral{};
    state.lx = neutral.lx;
    state.ly = neutral.ly;
    state.rx = neutral.rx;
    state.ry = neutral.ry;
    state.gyroX = neutral.gyroX;
    state.gyroY = neutral.gyroY;
    state.gyroZ = neutral.gyroZ;
    return state;
}

namespace detail {

[[nodiscard]] inline bool equalsIgnoreCase(const std::wstring& left,
                                           const std::wstring& right) noexcept {
    if (left.size() != right.size()) return false;
    for (std::size_t index = 0; index < left.size(); ++index) {
        const auto a = left[index];
        const auto b = right[index];
        if (a == b) continue;
        if (a < 128 && b < 128 &&
            std::tolower(static_cast<unsigned char>(a)) ==
                std::tolower(static_cast<unsigned char>(b))) {
            continue;
        }
        return false;
    }
    return true;
}

[[nodiscard]] inline bool sameModel(const HidDeviceInfo& original,
                                    const HidDeviceInfo& candidate) noexcept {
    return candidate.vendorId == original.vendorId &&
           candidate.productId == original.productId &&
           candidate.usagePage == original.usagePage;
}

}

[[nodiscard]] inline std::optional<std::size_t> selectReturningController(
    const HidDeviceInfo& original,
    const std::vector<HidDeviceInfo>& candidates,
    bool allowSingleModelFallback) {
    for (std::size_t index = 0; index < candidates.size(); ++index) {
        if (!original.path.empty() &&
            detail::equalsIgnoreCase(candidates[index].path, original.path)) {
            return index;
        }
    }
    if (!original.serial.empty()) {
        for (std::size_t index = 0; index < candidates.size(); ++index) {
            if (detail::sameModel(original, candidates[index]) &&
                candidates[index].serial == original.serial) {
                return index;
            }
        }
    }
    if (!original.containerId.empty()) {
        for (std::size_t index = 0; index < candidates.size(); ++index) {
            if (detail::sameModel(original, candidates[index]) &&
                detail::equalsIgnoreCase(candidates[index].containerId, original.containerId)) {
                return index;
            }
        }
    }
    if (!allowSingleModelFallback) return std::nullopt;
    std::optional<std::size_t> only;
    for (std::size_t index = 0; index < candidates.size(); ++index) {
        if (!detail::sameModel(original, candidates[index])) continue;
        if (only) return std::nullopt;
        only = index;
    }
    return only;
}

[[nodiscard]] constexpr bool hasApex6VendorImu(std::string_view backend) noexcept {
    return backend == "apex6-hid+xinput-triggers+vendor-imu" ||
           backend == "apex6-hid+vendor-triggers+vendor-imu";
}

[[nodiscard]] constexpr bool compatibleApex6ReattachBackend(
    std::string_view previous, std::string_view returned) noexcept {
    return previous == returned || (hasApex6VendorImu(previous) && hasApex6VendorImu(returned));
}

struct PhysicalReattachSteps {
    bool applyProfile = false;
    bool setInputTransport = false;

    bool operator==(const PhysicalReattachSteps&) const = default;
};

[[nodiscard]] inline PhysicalReattachSteps planPhysicalReattach(
    std::optional<std::uint8_t> requestedProfileSlot,
    const std::optional<flydigi::ProfileStatus>& profile,
    const std::optional<flydigi::InputTransportStatus>& transport) noexcept {
    PhysicalReattachSteps steps;
    steps.applyProfile = requestedProfileSlot &&
        (!profile || profile->switchBank || profile->slot != *requestedProfileSlot);
    steps.setInputTransport = !transport || !transport->controllerData || !transport->rawData;
    return steps;
}

[[nodiscard]] inline bool sameControllerFamily(bool originalApex4, bool originalApex5,
                                               bool returnedApex4, bool returnedApex5) noexcept {
    return originalApex4 == returnedApex4 && originalApex5 == returnedApex5;
}

}
