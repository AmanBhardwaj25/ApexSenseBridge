#pragma once

#include "mapping/InputDispatcher.h"
#include "mapping/KeyStroke.h"

#include <array>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <functional>
#include <memory>
#include <optional>
#include <vector>

namespace asb::mapping {

// What the virtual keyboard reports: one bit for each usage.
struct KeyboardReport {
    std::uint8_t modifiers = 0; // bit 0 is left Ctrl, bit 7 right Windows
    std::array<std::uint8_t, 32> keys{};
};

// Buttons are a state; the rest is movement since the last report.
struct MouseReport {
    std::uint8_t buttons = 0;
    std::int16_t x = 0;
    std::int16_t y = 0;
    std::int16_t wheel = 0; // notches, positive upwards
    std::int16_t pan = 0;   // notches, positive to the right
};

// The virtual keyboard and mouse. Reports are sent from one thread.
class HidDevices {
public:
    enum class State : std::uint8_t {
        Starting, // not listed by Windows yet
        Ready,
        Off,      // not offered: the other output is used without complaint
        Gone,     // could not be created, or was lost
    };
    using Clock = std::chrono::steady_clock;

    virtual ~HidDevices() = default;
    [[nodiscard]] virtual State keyboardState() noexcept = 0;
    [[nodiscard]] virtual State mouseState() noexcept = 0;
    virtual bool send(const KeyboardReport& report) noexcept = 0;
    virtual bool send(const MouseReport& report) noexcept = 0;
    [[nodiscard]] virtual Clock::time_point now() noexcept { return Clock::now(); }
    virtual void pause(Clock::duration duration) noexcept = 0;
};

// A key as the keyboard report carries it: a modifier bit or a usage.
struct HidKey {
    std::uint8_t modifier = 0;
    std::uint8_t usage = 0;
};

// Empty for keys the report cannot carry, such as the media keys.
[[nodiscard]] std::optional<HidKey> hidKey(const KeyStroke& stroke) noexcept;

// The device reads the latest state at its own pace: two changes closer than
// this could be seen as one, and a tap lost.
inline constexpr std::chrono::milliseconds kReportGap{4};
// Longer than it takes to notice that a device is gone.
inline constexpr std::chrono::seconds kLossNotice{3};

// Sends through the virtual devices, and through the fallback whatever they
// cannot carry or while they are not there. A key or button is released the way
// it was pressed. Smooth scrolling always uses the fallback: the virtual wheel
// has whole notches only.
class VirtualHidInjector final : public InputInjector {
public:
    // scanOf is MapVirtualKey(vk, MAPVK_VK_TO_VSC_EX) on the current layout.
    VirtualHidInjector(std::unique_ptr<HidDevices> devices,
                       std::unique_ptr<InputInjector> fallback,
                       std::function<std::uint32_t(std::uint16_t)> scanOf);
    ~VirtualHidInjector() override;

    bool send(const OutputEvent& event) noexcept override;
    void setFineTiming(bool fine) noexcept override { fallback_->setFineTiming(fine); }
    [[nodiscard]] bool degraded() const noexcept override {
        return keyboardLost_ || mouseLost_;
    }
    [[nodiscard]] bool keyboardActive() noexcept override { return keyboardReady(); }

private:
    enum class Route : std::uint8_t {
        Device,
        Fallback,
        Spent, // nothing left to release: it was tapped
    };
    struct Held {
        OutputEvent::Type type;
        std::uint16_t code;
        Route route;
        HidKey key; // keys on the device
    };

    void noteLoss() noexcept;
    void lose(OutputEvent::Type type) noexcept;
    void remember(OutputEvent::Type type, std::uint16_t code) noexcept;
    bool key(const OutputEvent& event) noexcept;
    bool button(const OutputEvent& event) noexcept;
    bool move(const OutputEvent& event) noexcept;
    bool wheel(const OutputEvent& event) noexcept;
    bool sendKeyboard() noexcept;
    bool sendMouse(MouseReport report) noexcept;
    void space() noexcept;
    [[nodiscard]] std::size_t find(OutputEvent::Type type, std::uint16_t code) const noexcept;
    [[nodiscard]] bool keyboardReady() noexcept;
    [[nodiscard]] bool mouseReady() noexcept;
    // Another holder, mappings or Tray, has this physical key down.
    [[nodiscard]] bool sharedKey(std::size_t index) const noexcept;

    std::unique_ptr<HidDevices> devices_;
    std::unique_ptr<InputInjector> fallback_;
    std::function<std::uint32_t(std::uint16_t)> scanOf_;
    std::vector<Held> held_;
    struct Released {
        OutputEvent::Type type;
        std::uint16_t code;
        HidDevices::Clock::time_point at;
    };
    // What the devices released lately: a device that is already gone never
    // delivered it.
    std::vector<Released> released_;
    HidDevices::Clock::time_point changedAt_{};
    std::atomic_bool keyboardLost_{false}; // also read by the input thread
    bool mouseLost_ = false;
};

} // namespace asb::mapping
