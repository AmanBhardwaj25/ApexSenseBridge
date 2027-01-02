#pragma once

#include "mapping/MouseMotion.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <string>
#include <string_view>
#include <vector>

namespace asb::mapping {

// Position-based source names, in the bit order of the INPUT line.
inline constexpr std::size_t kSourceCount = 22;
inline constexpr std::size_t kStandardSourceCount = 18; // M1-M4 follow
inline constexpr std::array<std::string_view, kSourceCount> kSourceNames{
    "Cross", "Circle", "Square", "Triangle", "L1", "R1", "L2", "R2", "L3", "R3",
    "Create", "Options", "PS", "TouchpadClick", "DpadUp", "DpadDown", "DpadLeft",
    "DpadRight", "M1", "M2", "M3", "M4"};

namespace source {
inline constexpr unsigned kCircle = 1, kL1 = 4, kR1 = 5, kL2 = 6, kR2 = 7, kCreate = 10, kOptions = 11,
                          kPS = 12, kDpadUp = 14, kM1 = 18;
}

[[nodiscard]] constexpr std::uint32_t sourceBit(std::size_t index) noexcept {
    return std::uint32_t{1} << index;
}

// The mute button can be pressed by pad: but is not a source.
inline constexpr std::size_t kPadMute = kSourceCount;
inline constexpr std::size_t kPadOutputCount = kPadMute + 1;

// A key code is a virtual key; number pad Enter is VK_RETURN with this bit.
inline constexpr std::uint16_t kNumpadBit = 0x100;
inline constexpr std::uint16_t kNumpadEnter = kNumpadBit | 0x0D;
inline constexpr std::size_t kKeyCodeCount = 0x200;

enum class Activator : std::uint8_t { Single, Long, Double, Triple, Start, Release };
inline constexpr std::size_t kActivatorCount = 6;

// MouseMode toggles mouse and keyboard mode; Slow is for its layout only.
enum class ActionKind : std::uint8_t {
    None, Pad, Key, Mouse, Wheel, Run, Menu, Type, Switcher, MouseMode, Slow };
enum class MouseButton : std::uint8_t { Left, Right, Middle, X1, X2 };
enum class WheelDirection : std::uint8_t { Up, Down, Left, Right };

// type: names, in the order of the controller type values; 0 saves it.
inline constexpr std::array<std::string_view, 4> kTypeNames{
    "save", "dualsense", "dualshock4", "xbox"};

inline constexpr std::size_t kMaximumMenus = 16;
inline constexpr std::size_t kMinimumMenuItems = 3;
inline constexpr std::size_t kMaximumMenuItems = 16;
inline constexpr std::size_t kMaximumSubItems = 8;

inline constexpr std::array<std::string_view, 5> kMouseNames{
    "left", "right", "middle", "x1", "x2"};
inline constexpr std::array<std::string_view, 4> kWheelNames{"up", "down", "left", "right"};

struct Action {
    ActionKind kind = ActionKind::None;
    std::uint32_t pad = 0; // standard source bits, and kPadMute
    std::array<std::uint16_t, 6> keys{};
    std::uint8_t keyCount = 0;
    std::uint8_t code = 0; // MouseButton, WheelDirection, type or menu index
    std::string runId; // for run: and menu:
};

struct Binding {
    Action action;
    std::uint16_t turboMs = 0;
    bool toggle = false;
    bool hold = false;
    bool present = false;
    // The button's normal function, kept because nothing replaces it.
    bool implicit = false;
};

// One physical button, or a shortcut of 2-4 of them.
struct Control {
    std::uint32_t members = 0;
    std::array<Binding, kActivatorCount> bindings{};
    // For RUN lines, when it is not the profile's own.
    std::uint32_t revision = 0;

    [[nodiscard]] const Binding& binding(Activator activator) const noexcept {
        return bindings[static_cast<std::size_t>(activator)];
    }
    [[nodiscard]] bool has(Activator activator) const noexcept {
        return binding(activator).present;
    }
    [[nodiscard]] bool timed() const noexcept {
        return has(Activator::Long) || has(Activator::Double) || has(Activator::Triple);
    }
};

struct Timing {
    std::uint32_t longMs = 300;
    std::uint32_t multiMs = 250;
    std::uint32_t shortcutMs = 60;
};

using Curve = std::array<std::uint8_t, 8>; // x1,y1 .. x4,y4
inline constexpr Curve kLinearCurve{20, 20, 40, 40, 60, 60, 80, 80};

struct StickSettings {
    int inner = 0;
    int outer = 0;
    int anti = 0;
    int sensitivity = 100;
    Curve curve = kLinearCurve;
    bool invertX = false;
    bool invertY = false;
    int rotate = 0;

    bool operator==(const StickSettings&) const = default;
};

struct TriggerSettings {
    int start = 0;
    int end = 100;
    Curve curve = kLinearCurve;

    bool operator==(const TriggerSettings&) const = default;
};

struct TuningSettings {
    StickSettings left;
    StickSettings right;
    bool swapSticks = false;
    TriggerSettings leftTrigger;
    TriggerSettings rightTrigger;
    int gyroSensitivity = 100;
};

struct MenuItem {
    std::size_t control = 0;      // unused for a submenu
    std::vector<std::size_t> sub; // its entries' controls
};

struct Menu {
    std::string id;
    bool toggle = false;
    bool rightStick = true;
    int zone = 35;
    bool runOnButton = false;
    unsigned apply = 0; // Cross
    unsigned back = 1;  // Circle
    bool closeAfter = true;
    bool keep = false;
    // A submenu opens by Apply only, or also by resting on its entry.
    bool subByDelay = false;
    std::uint32_t subDelayMs = 300;
    std::vector<MenuItem> items;
    // For its OPEN line, when it is not the profile's own.
    std::uint32_t revision = 0;
};

// What a stick does in mouse and keyboard mode.
struct MouseStick {
    StickRole role = StickRole::Off;
    int speed = 50;
    int accel = 0;
    StickSettings shape;
};

struct Profile {
    std::uint32_t revision = 0;
    Timing timing;
    // controls[0, kSourceCount) are the single buttons, then shortcuts up to
    // entryBase, then one for each menu entry.
    std::vector<Control> controls;
    std::size_t entryBase = 0;
    std::vector<Menu> menus;
    // Sources with a mapping of their own or in a shortcut.
    std::uint32_t managed = 0;
    std::uint32_t shortcutMembers = 0;
    // The mode button's source bit; it only ever acts in shortcuts here.
    std::uint32_t modeBit = 0;
    TuningSettings tuning;
    // Left and right; in a mouse mode layout only.
    std::array<MouseStick, 2> mouseSticks{};
};

} // namespace asb::mapping
