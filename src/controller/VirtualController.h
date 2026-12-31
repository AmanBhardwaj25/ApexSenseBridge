#pragma once

#include "controller/ControllerType.h"
#include "controller/GamepadOutputStats.h"
#include "dualsense/DualSenseInput.h"
#include "dualsense/VirtualDualSense.h"

#include <cstdint>
#include <filesystem>
#include <functional>
#include <memory>
#include <string>

namespace asb::controller {

// What the engine loop needs from whichever virtual controller is plugged in.
class VirtualController {
public:
    virtual ~VirtualController() = default;
    virtual bool updateInput(const dualsense::DualSenseInputState& state, std::string& error) = 0;
    [[nodiscard]] virtual bool connected() const noexcept = 0;
    virtual void close() noexcept = 0;
};

class DualSenseController final : public VirtualController {
public:
    explicit DualSenseController(dualsense::VirtualDualSense& backend) noexcept
        : backend_(backend) {}
    bool updateInput(const dualsense::DualSenseInputState& state, std::string& error) override {
        return backend_.updateInput(state, error);
    }
    bool connected() const noexcept override { return backend_.connected(); }
    void close() noexcept override { backend_.close(); }

private:
    dualsense::VirtualDualSense& backend_;
};

// Virtual DualShock 4 or Xbox 360 pad from the integrated libVIIPER. Game
// rumble is delivered as a DualSense HID output report so that it takes the
// same path as DualSense rumble.
class GamepadController : public VirtualController {
public:
    // Creates the device and returns once Windows lists it.
    virtual bool open(ControllerType type,
                      dualsense::VirtualDualSense::FeedbackHandler handler,
                      const std::function<bool()>& stopRequested,
                      std::string& error) = 0;
    // Removes the device and confirms that Windows no longer lists it.
    virtual bool closeAndConfirm(std::string& error) = 0;
    [[nodiscard]] virtual std::string backendVersion() const = 0;
    [[nodiscard]] virtual std::uint64_t inputUpdates() const noexcept = 0;
    // Session totals for this pad type.
    [[nodiscard]] virtual GamepadOutputStats outputStats(ControllerType type) const noexcept = 0;
};

// An empty path means libVIIPER.dll next to the executable.
[[nodiscard]] std::unique_ptr<GamepadController> createViiperGamepad(
    std::filesystem::path library = {});

} // namespace asb::controller
