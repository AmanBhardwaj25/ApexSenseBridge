#include "platform/StreamPad.h"

#include <algorithm>
#include <cwctype>

namespace asb::platform {
namespace {

bool equals(std::wstring_view a, std::wstring_view b) noexcept {
    return std::equal(a.begin(), a.end(), b.begin(), b.end(), [](wchar_t x, wchar_t y) {
        return std::towupper(x) == std::towupper(y);
    });
}

std::uint16_t word(std::span<const std::uint8_t> data, std::size_t at) noexcept {
    return static_cast<std::uint16_t>(data[at] | (data[at + 1] << 8));
}

} // namespace

PadOrigin classifyPad(std::span<const DeviceNode> chain) noexcept {
    for (const auto& node : chain) {
        if (equals(node.service, L"ViGEmBus")) return PadOrigin::ViGEm;
        if (equals(node.service, L"usbip2_ude") || equals(node.service, L"usbip2_vhci")) {
            return PadOrigin::Usbip;
        }
    }
    return PadOrigin::Hardware;
}

namespace xusb {

// Protocol version 1.1, device 0: each interface holds one pad.
std::array<std::uint8_t, 3> stateRequest() noexcept { return {0x01, 0x01, 0x00}; }

std::array<std::uint8_t, 5> rumbleRequest(std::uint8_t low, std::uint8_t high) noexcept {
    return {0x00, 0x00, low, high, 0x02};
}

std::optional<Report> parseState(std::span<const std::uint8_t> data) noexcept {
    // Byte 2 is 1 while the device is active.
    if (data.size() < kStateSize || data[2] != 1) return std::nullopt;
    Report report;
    report.packet = static_cast<std::uint32_t>(word(data, 5)) |
                    (static_cast<std::uint32_t>(word(data, 7)) << 16);
    report.pad.buttons = word(data, 11);
    report.pad.leftTrigger = data[13];
    report.pad.rightTrigger = data[14];
    report.pad.leftX = static_cast<std::int16_t>(word(data, 15));
    report.pad.leftY = static_cast<std::int16_t>(word(data, 17));
    report.pad.rightX = static_cast<std::int16_t>(word(data, 19));
    report.pad.rightY = static_cast<std::int16_t>(word(data, 21));
    return report;
}

std::optional<unsigned> slotFromLed(std::uint8_t led) noexcept {
    // 2 to 5 blink first, 6 to 9 are steady.
    if (led < 2 || led > 9) return std::nullopt;
    return (led - 2U) % 4U;
}

} // namespace xusb
} // namespace asb::platform
