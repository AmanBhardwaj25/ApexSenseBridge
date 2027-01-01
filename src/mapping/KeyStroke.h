#pragma once

#include "mapping/MappingProfile.h"

#include <cstdint>

namespace asb::mapping {

// How a key code is put on the wire: by scan code, or by virtual key.
struct KeyStroke {
    std::uint16_t vk = 0;
    std::uint16_t scan = 0;
    bool extended = false;
    bool useScan = false;
};

// A scan code as MAPVK_VK_TO_VSC_EX writes it: 0xE0 in the high byte for
// extended keys.
[[nodiscard]] constexpr KeyStroke scanStroke(std::uint16_t code) noexcept {
    KeyStroke stroke;
    stroke.scan = static_cast<std::uint16_t>(code & 0xFF);
    stroke.extended = (code & 0xFF00) != 0;
    stroke.useScan = true;
    return stroke;
}

// mappedScan is MapVirtualKey(vk, MAPVK_VK_TO_VSC_EX) on the current layout.
[[nodiscard]] constexpr KeyStroke keyStroke(std::uint16_t code, std::uint32_t mappedScan) noexcept {
    KeyStroke stroke;
    stroke.vk = static_cast<std::uint16_t>(code & 0xFF);
    if (code == kNumpadEnter) return {stroke.vk, 0x1C, true, true};
    // Print Screen maps to the Alt+SysRq code instead of its own.
    if (stroke.vk == 0x2C) return {stroke.vk, 0x37, true, true};
    // Pause, browser, volume, media and launch keys have no usable scan code.
    if (mappedScan == 0 || stroke.vk == 0x13 || (stroke.vk >= 0xA6 && stroke.vk <= 0xB7)) {
        return stroke;
    }
    stroke.scan = static_cast<std::uint16_t>(mappedScan & 0xFF);
    stroke.useScan = true;
    stroke.extended = (mappedScan & 0xFF00) != 0;
    switch (stroke.vk) {
    case 0x21: case 0x22: case 0x23: case 0x24: // PgUp, PgDn, End, Home
    case 0x25: case 0x26: case 0x27: case 0x28: // arrows
    case 0x2D: case 0x2E:                       // Ins, Del
    case 0x5B: case 0x5C: case 0x5D:            // Win keys, menu
    case 0x6F: case 0x90:                       // number pad divide, NumLock
    case 0xA3: case 0xA5:                       // right Ctrl, right Alt
        stroke.extended = true;
        break;
    default:
        break;
    }
    return stroke;
}

} // namespace asb::mapping
