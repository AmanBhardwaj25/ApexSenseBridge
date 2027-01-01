#pragma once

#include "platform/XInputMapping.h"

#include <array>
#include <cstddef>
#include <cstdint>
#include <memory>
#include <optional>
#include <span>
#include <string>
#include <string_view>
#include <vector>

namespace asb::platform {

// Where an Xbox pad comes from, told by the devices above it.
enum class PadOrigin {
    Hardware,
    // Made by ViGEmBus. The stream host's Xbox 360 pad, and any other ViGEm pad.
    ViGEm,
    // Behind USBip, as our own virtual controller is.
    Usbip,
};

struct DeviceNode {
    std::wstring instanceId;
    std::wstring service;
};

// Nearest first: the device itself, then its parents.
[[nodiscard]] PadOrigin classifyPad(std::span<const DeviceNode> chain) noexcept;

// Messages of the XUSB driver interface, which XInput itself uses. Not
// documented by Microsoft; layouts as in OpenXinput.
namespace xusb {
inline constexpr std::uint32_t kGetState = 0x8000E00C;
inline constexpr std::uint32_t kSetState = 0x8000A010;
inline constexpr std::uint32_t kGetLed = 0x8000E008;
inline constexpr std::size_t kStateSize = 29;

struct Report {
    XInputSnapshot pad;
    std::uint32_t packet = 0;
};

[[nodiscard]] std::array<std::uint8_t, 3> stateRequest() noexcept;
[[nodiscard]] std::array<std::uint8_t, 5> rumbleRequest(std::uint8_t low,
                                                        std::uint8_t high) noexcept;
[[nodiscard]] std::optional<Report> parseState(std::span<const std::uint8_t> data) noexcept;
// XInput slot (0 to 3) that a player LED value stands for.
[[nodiscard]] std::optional<unsigned> slotFromLed(std::uint8_t led) noexcept;
} // namespace xusb

// One pad read directly, so that it is known which device it is.
class StreamPad {
public:
    virtual ~StreamPad() = default;
    // False once the pad is gone.
    virtual bool read(XInputSnapshot& pad) = 0;
    virtual bool rumble(std::uint8_t low, std::uint8_t high) = 0;
};

struct XusbDevice {
    std::wstring path;
    std::vector<DeviceNode> chain;
    // The device and everything below it: what has to be hidden from games.
    std::vector<std::wstring> subtree;
};

// Windows only. Lists without opening anything.
std::vector<XusbDevice> listXusbDevices();
std::unique_ptr<StreamPad> openXusbPad(const std::wstring& path);

} // namespace asb::platform
