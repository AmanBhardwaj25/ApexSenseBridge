#pragma once

#include "dualsense/DualSenseInput.h"

#include <algorithm>
#include <cstddef>
#include <cstdint>

namespace asb::controller {

// ABI of DS4DeviceState and Xbox360DeviceState in VIIPER v0.9.0
// (lib/viiper/dualshock4.go and xbox360.go). Both are passed by value.
struct Ds4DeviceState {
    std::int8_t lx = 0;
    std::int8_t ly = 0;
    std::int8_t rx = 0;
    std::int8_t ry = 0;
    std::uint16_t buttons = 0;
    // A bit mask (up 1, down 2, left 4, right 8). The DS4_DPAD_* hat values in
    // the generated header are not what the device code reads.
    std::uint8_t dpad = 0;
    std::uint8_t l2 = 0;
    std::uint8_t r2 = 0;
    std::uint16_t touch1X = 0;
    std::uint16_t touch1Y = 0;
    std::uint8_t touch1Active = 0;
    std::uint16_t touch2X = 0;
    std::uint16_t touch2Y = 0;
    std::uint8_t touch2Active = 0;
    std::int16_t gyroX = 0;
    std::int16_t gyroY = 0;
    std::int16_t gyroZ = 0;
    std::int16_t accelX = 0;
    std::int16_t accelY = 0;
    std::int16_t accelZ = 0;
};
static_assert(sizeof(Ds4DeviceState) == 34);
static_assert(offsetof(Ds4DeviceState, buttons) == 4);
static_assert(offsetof(Ds4DeviceState, touch1X) == 10);
static_assert(offsetof(Ds4DeviceState, touch2X) == 16);
static_assert(offsetof(Ds4DeviceState, gyroX) == 22);

struct Xbox360DeviceState {
    std::uint32_t buttons = 0;
    std::uint8_t lt = 0;
    std::uint8_t rt = 0;
    std::int16_t lx = 0;
    std::int16_t ly = 0;
    std::int16_t rx = 0;
    std::int16_t ry = 0;
    std::uint8_t reserved[6] = {};
};
static_assert(sizeof(Xbox360DeviceState) == 20);
static_assert(offsetof(Xbox360DeviceState, lx) == 6);
static_assert(offsetof(Xbox360DeviceState, reserved) == 14);

namespace xbox {
inline constexpr std::uint32_t kDpadUp = 0x0001;
inline constexpr std::uint32_t kDpadDown = 0x0002;
inline constexpr std::uint32_t kDpadLeft = 0x0004;
inline constexpr std::uint32_t kDpadRight = 0x0008;
inline constexpr std::uint32_t kStart = 0x0010;
inline constexpr std::uint32_t kBack = 0x0020;
inline constexpr std::uint32_t kLeftThumb = 0x0040;
inline constexpr std::uint32_t kRightThumb = 0x0080;
inline constexpr std::uint32_t kLeftShoulder = 0x0100;
inline constexpr std::uint32_t kRightShoulder = 0x0200;
inline constexpr std::uint32_t kGuide = 0x0400;
inline constexpr std::uint32_t kA = 0x1000;
inline constexpr std::uint32_t kB = 0x2000;
inline constexpr std::uint32_t kX = 0x4000;
inline constexpr std::uint32_t kY = 0x8000;
}

// Cancels opposite directions; the result is one of the eight ways or neutral.
[[nodiscard]] constexpr std::uint8_t eightWayDpad(std::uint8_t dpad) noexcept {
    std::uint8_t result = dpad & 0x0F;
    if ((result & 0x03) == 0x03) result = static_cast<std::uint8_t>(result & ~0x03);
    if ((result & 0x0C) == 0x0C) result = static_cast<std::uint8_t>(result & ~0x0C);
    return result;
}

// 0..255 around 0x80 to -32768..32767 with an exact centre.
[[nodiscard]] constexpr std::int16_t xboxAxis(std::uint8_t value) noexcept {
    const int offset = static_cast<int>(value) - 128;
    return static_cast<std::int16_t>(offset < 0 ? offset * 32768 / 128 : offset * 32767 / 127);
}

// DualSense Y grows downwards, XInput Y grows upwards.
[[nodiscard]] constexpr std::int16_t xboxAxisInverted(std::uint8_t value) noexcept {
    const int offset = 128 - static_cast<int>(value);
    return static_cast<std::int16_t>(offset > 0 ? offset * 32767 / 128 : offset * 32768 / 127);
}

[[nodiscard]] constexpr Xbox360DeviceState toXbox360State(
    const dualsense::DualSenseInputState& state) noexcept {
    namespace b = dualsense::button;
    struct Entry { std::uint16_t from; std::uint32_t to; };
    constexpr Entry kMap[] = {
        {b::kCross, xbox::kA}, {b::kCircle, xbox::kB}, {b::kSquare, xbox::kX},
        {b::kTriangle, xbox::kY}, {b::kL1, xbox::kLeftShoulder},
        {b::kR1, xbox::kRightShoulder}, {b::kL3, xbox::kLeftThumb},
        {b::kR3, xbox::kRightThumb}, {b::kCreate, xbox::kBack},
        {b::kOptions, xbox::kStart}, {b::kPs, xbox::kGuide},
    };
    Xbox360DeviceState result{};
    for (const auto& entry : kMap) {
        if ((state.buttons & entry.from) != 0) result.buttons |= entry.to;
    }
    // The XInput d-pad bits match the bridge's up/down/left/right mask.
    result.buttons |= eightWayDpad(state.dpad);
    result.lt = state.l2;
    result.rt = state.r2;
    result.lx = xboxAxis(state.lx);
    result.ly = xboxAxisInverted(state.ly);
    result.rx = xboxAxis(state.rx);
    result.ry = xboxAxisInverted(state.ry);
    return result;
}

// The virtual DualSense counts 16.384 per degree/s and the virtual DS4 16.
[[nodiscard]] constexpr std::int16_t ds4Gyro(std::int16_t value) noexcept {
    return static_cast<std::int16_t>(static_cast<int>(value) * 125 / 128);
}

// DualSense touchpad is 1920x1080, DS4 is 1920x942.
inline constexpr std::uint16_t kDs4TouchMaxX = 1919;
inline constexpr std::uint16_t kDs4TouchMaxY = 941;
[[nodiscard]] constexpr std::uint16_t ds4TouchY(std::uint16_t y) noexcept {
    return static_cast<std::uint16_t>((std::min)(y, std::uint16_t{1079}) * 942U / 1080U);
}

[[nodiscard]] constexpr Ds4DeviceState toDs4State(
    const dualsense::DualSenseInputState& state) noexcept {
    const auto stick = [](std::uint8_t value) {
        return static_cast<std::int8_t>(static_cast<int>(value) - 128);
    };
    Ds4DeviceState result{};
    result.lx = stick(state.lx);
    result.ly = stick(state.ly);
    result.rx = stick(state.rx);
    result.ry = stick(state.ry);
    // Same button bits as the DualSense state; the DS4 has no mute button.
    result.buttons = static_cast<std::uint16_t>(state.buttons & ~dualsense::button::kMute);
    result.dpad = eightWayDpad(state.dpad);
    result.l2 = state.l2;
    result.r2 = state.r2;
    result.touch1X = (std::min)(state.touch1X, kDs4TouchMaxX);
    result.touch1Y = ds4TouchY(state.touch1Y);
    result.touch1Active = state.touch1Active ? 1 : 0;
    result.touch2X = (std::min)(state.touch2X, kDs4TouchMaxX);
    result.touch2Y = ds4TouchY(state.touch2Y);
    result.touch2Active = state.touch2Active ? 1 : 0;
    result.gyroX = ds4Gyro(state.gyroX);
    result.gyroY = ds4Gyro(state.gyroY);
    result.gyroZ = ds4Gyro(state.gyroZ);
    // Both count 8192 per g.
    result.accelX = state.accelX;
    result.accelY = state.accelY;
    result.accelZ = state.accelZ;
    return result;
}

} // namespace asb::controller
