#include "mapping/VirtualHidInjector.h"

#include <algorithm>

namespace asb::mapping {
namespace {

// USB HID keyboard usages for scan codes (set 1) without and with the E0 prefix.
std::uint8_t plainUsage(std::uint16_t scan) noexcept {
    static constexpr std::array<std::uint8_t, 0x59> kUsages{
        0,    0x29, 0x1E, 0x1F, 0x20, 0x21, 0x22, 0x23, // 00: Esc, 1-6
        0x24, 0x25, 0x26, 0x27, 0x2D, 0x2E, 0x2A, 0x2B, // 08: 7-0, - =, Back, Tab
        0x14, 0x1A, 0x08, 0x15, 0x17, 0x1C, 0x18, 0x0C, // 10: q w e r t y u i
        0x12, 0x13, 0x2F, 0x30, 0x28, 0,    0x04, 0x16, // 18: o p [ ] Enter, Ctrl, a s
        0x07, 0x09, 0x0A, 0x0B, 0x0D, 0x0E, 0x0F, 0x33, // 20: d f g h j k l ;
        0x34, 0x35, 0,    0x31, 0x1D, 0x1B, 0x06, 0x19, // 28: ' `, Shift, \ z x c v
        0x05, 0x11, 0x10, 0x36, 0x37, 0x38, 0,    0x55, // 30: b n m , . /, Shift, pad *
        0,    0x2C, 0x39, 0x3A, 0x3B, 0x3C, 0x3D, 0x3E, // 38: Alt, Space, Caps, F1-F5
        0x3F, 0x40, 0x41, 0x42, 0x43, 0x53, 0x47, 0x5F, // 40: F6-F10, Num, Scroll, pad 7
        0x60, 0x61, 0x56, 0x5C, 0x5D, 0x5E, 0x57, 0x59, // 48: pad 8 9 - 4 5 6 + 1
        0x5A, 0x5B, 0x62, 0x63, 0,    0,    0x64, 0x44, // 50: pad 2 3 0 ., 102nd, F11
        0x45};
    if (scan < kUsages.size()) return kUsages[scan];
    if (scan >= 0x64 && scan <= 0x6E) return static_cast<std::uint8_t>(0x68 + scan - 0x64); // F13-F23
    switch (scan) {
    case 0x70: return 0x88; // Katakana/Hiragana
    case 0x73: return 0x87; // International 1
    case 0x76: return 0x73; // F24
    case 0x79: return 0x8A; // Convert
    case 0x7B: return 0x8B; // Non-convert
    case 0x7D: return 0x89; // Yen
    case 0x7E: return 0x85; // pad comma
    default: return 0;
    }
}

std::uint8_t extendedUsage(std::uint16_t scan) noexcept {
    switch (scan) {
    case 0x1C: return 0x58; // pad Enter
    case 0x35: return 0x54; // pad /
    case 0x37: return 0x46; // Print Screen
    case 0x45: return 0x53; // Num Lock
    case 0x47: return 0x4A; // Home
    case 0x48: return 0x52; // Up
    case 0x49: return 0x4B; // Page Up
    case 0x4B: return 0x50; // Left
    case 0x4D: return 0x4F; // Right
    case 0x4F: return 0x4D; // End
    case 0x50: return 0x51; // Down
    case 0x51: return 0x4E; // Page Down
    case 0x52: return 0x49; // Insert
    case 0x53: return 0x4C; // Delete
    case 0x5D: return 0x65; // Menu
    default: return 0;
    }
}

std::uint8_t modifierBit(std::uint16_t scan, bool extended) noexcept {
    if (extended) {
        switch (scan) {
        case 0x1D: return 0x10; // right Ctrl
        case 0x38: return 0x40; // right Alt
        case 0x5B: return 0x08; // left Windows
        case 0x5C: return 0x80; // right Windows
        default: return 0;
        }
    }
    switch (scan) {
    case 0x1D: return 0x01;
    case 0x2A: return 0x02;
    case 0x38: return 0x04;
    case 0x36: return 0x20; // right Shift
    default: return 0;
    }
}

// A held key repeats on a real keyboard. These would do their work again and
// again while a button is held, so they are tapped instead.
bool isOneShot(std::uint8_t modifiers, std::uint8_t usage) noexcept {
    const bool ctrl = (modifiers & 0x11) != 0;
    const bool shift = (modifiers & 0x22) != 0;
    const bool alt = (modifiers & 0x44) != 0;
    const bool windows = (modifiers & 0x88) != 0;
    return windows ||
           (alt && (usage == 0x3D || usage == 0x2B)) || // Alt+F4, Alt+Tab
           (ctrl && shift && usage == 0x29);            // Ctrl+Shift+Esc
}

bool isKey(OutputEvent::Type type) noexcept {
    return type == OutputEvent::Type::Key || type == OutputEvent::Type::TrayKey;
}

std::int16_t clamped(int value) noexcept {
    return static_cast<std::int16_t>(std::clamp(value, -32767, 32767));
}

} // namespace

std::optional<HidKey> hidKey(const KeyStroke& stroke) noexcept {
    if (!stroke.useScan) {
        if (stroke.vk == 0x13) return HidKey{0, 0x48}; // Pause has no scan code
        return std::nullopt;
    }
    if (const auto modifier = modifierBit(stroke.scan, stroke.extended)) return HidKey{modifier, 0};
    const auto usage = stroke.extended ? extendedUsage(stroke.scan) : plainUsage(stroke.scan);
    if (usage == 0) return std::nullopt;
    return HidKey{0, usage};
}

VirtualHidInjector::VirtualHidInjector(std::unique_ptr<HidDevices> devices,
                                       std::unique_ptr<InputInjector> fallback,
                                       std::function<std::uint32_t(std::uint16_t)> scanOf)
    : devices_(std::move(devices)), fallback_(std::move(fallback)), scanOf_(std::move(scanOf)) {
    held_.reserve(32);
    released_.reserve(32);
}

// The dispatcher has released everything by now.
VirtualHidInjector::~VirtualHidInjector() = default;

bool VirtualHidInjector::send(const OutputEvent& event) noexcept {
    if (event.type == OutputEvent::Type::Scroll) return fallback_->send(event);
    noteLoss();
    switch (event.type) {
    case OutputEvent::Type::Key:
    case OutputEvent::Type::TrayKey: return key(event);
    case OutputEvent::Type::Mouse: return button(event);
    case OutputEvent::Type::Move: return move(event);
    default: return wheel(event);
    }
}

void VirtualHidInjector::noteLoss() noexcept {
    if (!keyboardLost_ && devices_->keyboardState() == HidDevices::State::Gone) {
        lose(OutputEvent::Type::Key);
    }
    if (!mouseLost_ && devices_->mouseState() == HidDevices::State::Gone) {
        lose(OutputEvent::Type::Mouse);
    }
}

// Windows does not let go of what a device held when it disappears: those are
// released through the fallback.
void VirtualHidInjector::lose(OutputEvent::Type type) noexcept {
    const bool keyboard = isKey(type);
    if (keyboard) keyboardLost_ = true;
    else mouseLost_ = true;
    for (auto& held : held_) {
        if (isKey(held.type) == keyboard && held.route == Route::Device) held.route = Route::Fallback;
    }
    const auto now = devices_->now();
    for (const auto& released : released_) {
        if (isKey(released.type) != keyboard || now - released.at > kLossNotice) continue;
        // Not one that is down again by now.
        if (find(released.type, released.code) < held_.size()) continue;
        (void)fallback_->send({released.type, released.code, false});
    }
    std::erase_if(released_, [keyboard](const Released& released) {
        return isKey(released.type) == keyboard;
    });
}

bool VirtualHidInjector::sharedKey(std::size_t index) const noexcept {
    const auto& key = held_[index].key;
    if (key.modifier == 0 && key.usage == 0) return false;
    for (std::size_t i = 0; i < held_.size(); ++i) {
        const auto& other = held_[i];
        if (i != index && isKey(other.type) && other.route != Route::Spent &&
            other.key.modifier == key.modifier && other.key.usage == key.usage) {
            return true;
        }
    }
    return false;
}

void VirtualHidInjector::remember(OutputEvent::Type type, std::uint16_t code) noexcept {
    const auto now = devices_->now();
    std::erase_if(released_, [&](const Released& released) {
        return now - released.at > kLossNotice || (released.type == type && released.code == code);
    });
    released_.push_back({type, code, now});
}

bool VirtualHidInjector::keyboardReady() noexcept {
    return !keyboardLost_ && devices_->keyboardState() == HidDevices::State::Ready;
}

bool VirtualHidInjector::mouseReady() noexcept {
    return !mouseLost_ && devices_->mouseState() == HidDevices::State::Ready;
}

std::size_t VirtualHidInjector::find(OutputEvent::Type type, std::uint16_t code) const noexcept {
    std::size_t i = 0;
    while (i < held_.size() && (held_[i].type != type || held_[i].code != code)) ++i;
    return i;
}

void VirtualHidInjector::space() noexcept {
    const auto wait = changedAt_ + kReportGap - devices_->now();
    if (wait > HidDevices::Clock::duration::zero()) devices_->pause(wait);
    changedAt_ = devices_->now();
}

bool VirtualHidInjector::sendKeyboard() noexcept {
    KeyboardReport report;
    for (const auto& held : held_) {
        if (!isKey(held.type) || held.route != Route::Device) continue;
        report.modifiers |= held.key.modifier;
        if (held.key.usage != 0) {
            report.keys[held.key.usage / 8] |= static_cast<std::uint8_t>(1U << (held.key.usage % 8));
        }
    }
    space();
    if (devices_->send(report)) return true;
    lose(OutputEvent::Type::Key);
    return false;
}

// Adds the buttons held on the device.
bool VirtualHidInjector::sendMouse(MouseReport report) noexcept {
    for (const auto& held : held_) {
        if (held.type == OutputEvent::Type::Mouse && held.route == Route::Device) {
            report.buttons |= static_cast<std::uint8_t>(1U << held.code);
        }
    }
    if (devices_->send(report)) return true;
    lose(OutputEvent::Type::Mouse);
    return false;
}

bool VirtualHidInjector::key(const OutputEvent& event) noexcept {
    const auto index = find(event.type, event.code);
    const bool known = index < held_.size();
    // Windows repeats a key held on a real keyboard by itself.
    if (event.repeat) {
        return known && held_[index].route != Route::Fallback ? true : fallback_->send(event);
    }
    if (!event.down) {
        if (!known) return fallback_->send(event);
        const auto route = held_[index].route;
        // A failed release stays known, to be tried again. Not let go while the
        // other holder has it: Windows would lift it for both.
        if (route == Route::Fallback && !sharedKey(index) && !fallback_->send(event)) return false;
        held_.erase(held_.begin() + static_cast<std::ptrdiff_t>(index));
        if (route == Route::Device) {
            remember(event.type, event.code);
            (void)sendKeyboard(); // a failure releases it the other way
        }
        return true;
    }
    if (known) return true;
    const auto mapped = hidKey(event.type == OutputEvent::Type::TrayKey
        ? scanStroke(event.code)
        : keyStroke(event.code, scanOf_(static_cast<std::uint16_t>(event.code & 0xFF))));
    if (mapped && keyboardReady()) {
        std::uint8_t modifiers = 0;
        for (const auto& held : held_) {
            if (isKey(held.type) && held.route == Route::Device) modifiers |= held.key.modifier;
        }
        held_.push_back({event.type, event.code, Route::Device, *mapped});
        if (sendKeyboard()) {
            if (mapped->usage != 0 && isOneShot(modifiers, mapped->usage)) {
                held_.back().route = Route::Spent;
                remember(event.type, event.code);
                (void)sendKeyboard();
            }
            return true;
        }
        held_.pop_back();
    }
    if (!fallback_->send(event)) return false;
    held_.push_back({event.type, event.code, Route::Fallback, mapped.value_or(HidKey{})});
    return true;
}

bool VirtualHidInjector::button(const OutputEvent& event) noexcept {
    if (event.code >= kMouseNames.size()) return false;
    const auto index = find(event.type, event.code);
    const bool known = index < held_.size();
    if (!event.down) {
        if (!known) return fallback_->send(event);
        const auto route = held_[index].route;
        if (route == Route::Fallback && !fallback_->send(event)) return false;
        held_.erase(held_.begin() + static_cast<std::ptrdiff_t>(index));
        if (route == Route::Device) {
            remember(event.type, event.code);
            space();
            (void)sendMouse({});
        }
        return true;
    }
    if (known) return true;
    if (mouseReady()) {
        held_.push_back({event.type, event.code, Route::Device, {}});
        space();
        if (sendMouse({})) return true;
        held_.pop_back();
    }
    if (!fallback_->send(event)) return false;
    held_.push_back({event.type, event.code, Route::Fallback, {}});
    return true;
}

bool VirtualHidInjector::move(const OutputEvent& event) noexcept {
    if (!mouseReady()) return fallback_->send(event);
    int x = event.x, y = event.y;
    for (bool first = true; x != 0 || y != 0; first = false) {
        MouseReport report;
        report.x = clamped(x);
        report.y = clamped(y);
        // Parts of one move must not be added up again before they are read.
        if (!first) devices_->pause(kReportGap);
        if (!sendMouse(report)) {
            auto rest = event;
            rest.x = x;
            rest.y = y;
            return fallback_->send(rest);
        }
        x -= report.x;
        y -= report.y;
    }
    return true;
}

bool VirtualHidInjector::wheel(const OutputEvent& event) noexcept {
    if (!mouseReady()) return fallback_->send(event);
    MouseReport report;
    switch (static_cast<WheelDirection>(event.code)) {
    case WheelDirection::Up: report.wheel = 1; break;
    case WheelDirection::Down: report.wheel = -1; break;
    case WheelDirection::Left: report.pan = -1; break;
    case WheelDirection::Right: report.pan = 1; break;
    }
    // After a held Ctrl or Shift, so that the notch comes with it.
    space();
    return sendMouse(report) || fallback_->send(event);
}

} // namespace asb::mapping
