#pragma once

#include "core/DeviceInfo.h"

#include <cstdint>
#include <optional>
#include <string_view>

namespace asb::controller {

// The values are part of the session-tuning protocol; 0 means "none".
enum class ControllerType : std::uint32_t {
    DualSense = 1,
    DualShock4 = 2,
    Xbox360 = 3,
};

inline constexpr std::uint16_t kSonyVendorId = 0x054C;
inline constexpr std::uint16_t kDualShock4ProductId = 0x05C4;
inline constexpr std::uint16_t kMicrosoftVendorId = 0x045E;
inline constexpr std::uint16_t kXbox360ProductId = 0x028E;

[[nodiscard]] constexpr std::string_view controllerTypeName(ControllerType type) noexcept {
    switch (type) {
    case ControllerType::DualShock4: return "ds4";
    case ControllerType::Xbox360: return "xbox";
    case ControllerType::DualSense: break;
    }
    return "dualsense";
}

[[nodiscard]] constexpr std::optional<ControllerType> parseControllerType(
    std::string_view text) noexcept {
    for (const auto type : {ControllerType::DualSense, ControllerType::DualShock4,
                            ControllerType::Xbox360}) {
        if (text == controllerTypeName(type)) return type;
    }
    return std::nullopt;
}

[[nodiscard]] constexpr std::optional<ControllerType> controllerTypeFromValue(
    std::uint32_t value) noexcept {
    if (value < 1U || value > 3U) return std::nullopt;
    return static_cast<ControllerType>(value);
}

// HID interface published by the virtual DS4 or Xbox 360 pad. Windows gives an
// XInput device a HID collection with the same vendor and product IDs.
[[nodiscard]] inline bool isVirtualGamepadHid(const HidDeviceInfo& info,
                                              ControllerType type) noexcept {
    if (type == ControllerType::DualShock4) {
        return info.vendorId == kSonyVendorId && info.productId == kDualShock4ProductId;
    }
    if (type == ControllerType::Xbox360) {
        return info.vendorId == kMicrosoftVendorId && info.productId == kXbox360ProductId;
    }
    return false;
}

} // namespace asb::controller
