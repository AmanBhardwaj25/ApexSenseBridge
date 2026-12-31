#include "platform/SessionTuning.h"

namespace asb::platform {
namespace {

std::optional<std::uint32_t> boundedValue(std::uint32_t value, std::uint32_t maximum) noexcept {
    if (value == kSessionTuningKeep || value > maximum) return std::nullopt;
    return value;
}

std::optional<bool> flagValue(std::uint32_t value) noexcept {
    if (value > 1U) return std::nullopt;
    return value == 1U;
}

} // namespace

std::uint32_t encodeSessionTuningRearMap(const rear::RearButtonBindings& bindings) noexcept {
    std::uint32_t word = kSessionTuningRearMapPresent;
    for (std::size_t button = 0; button < kSessionTuningRearButtons; ++button) {
        for (std::size_t action = 0; action < rear::kActionTable.size(); ++action) {
            if (rear::kActionTable[action].action != bindings[button]) continue;
            word |= static_cast<std::uint32_t>(action)
                    << (1U + button * kSessionTuningRearActionBits);
            break;
        }
    }
    return word;
}

std::optional<rear::RearButtonBindings> decodeSessionTuningRearMap(std::uint32_t word) noexcept {
    constexpr auto usedBits =
        1U + static_cast<unsigned int>(kSessionTuningRearButtons) * kSessionTuningRearActionBits;
    if ((word & kSessionTuningRearMapPresent) == 0U || (word >> usedBits) != 0U) {
        return std::nullopt;
    }
    rear::RearButtonBindings bindings{};
    for (std::size_t button = 0; button < kSessionTuningRearButtons; ++button) {
        const auto action = (word >> (1U + button * kSessionTuningRearActionBits)) &
                            ((1U << kSessionTuningRearActionBits) - 1U);
        if (action >= rear::kActionTable.size()) return std::nullopt;
        bindings[button] = rear::kActionTable[action].action;
    }
    return bindings;
}

std::string sessionTuningMappingName(std::string_view token) {
    std::string result = "Local\\ApexSenseBridge.Session.";
    result.append(token);
    result.append(".Tuning");
    return result;
}

SessionTuningChange interpretSessionTuningRequest(
    const SessionTuningRequest& request,
    const SessionTuningLimits& limits) noexcept {
    SessionTuningChange change;
    change.triggerStrengthPercent = boundedValue(request.triggerStrengthPercent, limits.maxTriggerPercent);
    change.vibrationStrengthPercent =
        boundedValue(request.vibrationStrengthPercent, limits.maxVibrationPercent);
    change.gripMute = flagValue(request.gripMute);
    change.triggerEffectsOff = flagValue(request.triggerEffectsOff);
    change.touchpadProfile = boundedValue(request.touchpadProfile, limits.maxTouchpadProfile);
    change.apexProfileSlot = boundedValue(request.apexProfileSlot, limits.maxApexSlot);
    change.rearButtonBindings = decodeSessionTuningRearMap(request.rearButtonMap);
    return change;
}

} // namespace asb::platform
