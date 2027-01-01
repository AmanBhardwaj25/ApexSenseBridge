#pragma once

#include "controller/VirtualController.h"
#include "mapping/DeckBackButtons.h"
#include "mapping/FeedbackPulse.h"
#include "mapping/MappingRuntime.h"
#include "mapping/ModeButtonFilter.h"
#include "platform/StreamPad.h"
#include "stream/VisibilityReport.h"

#include <atomic>
#include <chrono>
#include <cstddef>
#include <functional>
#include <memory>
#include <optional>
#include <string>
#include <vector>

// A session for a streamed handheld with no APEX: the stream host's Xbox pad is
// hidden from games and read here, and games get our virtual pad instead.
namespace asb::stream {

struct PadInfo {
    std::wstring path;
    std::wstring instanceId;
    std::vector<std::wstring> nodes;
};

// The ViGEm Xbox 360 pads among the listed devices; never our own virtual pad.
[[nodiscard]] std::vector<PadInfo> viGEmXboxPads(const std::vector<platform::XusbDevice>& devices);

// The pad as a game would get it: View is View, not the touchpad click the APEX
// fallback makes of it, and the guide button is PS.
[[nodiscard]] dualsense::DualSenseInputState mapStreamPad(
    const platform::XInputSnapshot& snapshot) noexcept;

class Pads {
public:
    virtual ~Pads() = default;
    virtual std::vector<PadInfo> list() = 0;
    virtual std::unique_ptr<platform::StreamPad> open(const PadInfo& pad) = 0;
};

class Hiding {
public:
    virtual ~Hiding() = default;
    virtual bool hide(const std::vector<std::wstring>& nodes, std::string& error) = 0;
    // Adds the nodes of a pad that came back.
    virtual bool refresh(const std::vector<std::wstring>& nodes, std::string& error) = 0;
    virtual bool restore(std::string& error) = 0;
};

struct Settings {
    std::wstring pad;
    controller::ControllerType type = controller::ControllerType::Xbox360;
    unsigned vibrationPercent = 100;
    platform::rear::RearButtonBindings rearBindings{};
    std::optional<std::size_t> modeButton;
};

// A Deck has no DualSense features to offer: a saved DualSense becomes Xbox 360.
[[nodiscard]] constexpr controller::ControllerType streamType(
    controller::ControllerType type) noexcept {
    return type == controller::ControllerType::DualShock4 ? type
                                                          : controller::ControllerType::Xbox360;
}

struct Dependencies {
    Pads& pads;
    Hiding& hiding;
    std::function<VisibilityReport(const PadInfo&)> check;
    controller::GamepadController& gamepad;
    std::function<void(const std::string&)> log;
    std::function<bool()> stopRequested;
};

// Driven by step() from one thread; only the game's rumble arrives on another.
class StreamSession {
public:
    using Clock = std::chrono::steady_clock;
    static constexpr std::chrono::milliseconds kScanInterval{500};
    static constexpr std::chrono::milliseconds kKeepAlive{8};

    enum class SwitchResult { Switched, Reverted, Failed };

    StreamSession(Dependencies dependencies, Settings settings);
    ~StreamSession();

    // Takes the pad, hides it, checks that, then adds the virtual pad. False
    // when there is no session to run; nothing is left changed then.
    bool start(std::string& error);
    // Without a mapping runtime there are no menus; set it before the first step.
    void setMapping(mapping::MappingRuntime* mapping);
    // False once the session has to end.
    bool step(Clock::time_point now, std::string& error);
    // Removes the virtual pad first, then gives the pad back.
    void stop();

    // Games can see the stream's pad, so there is no virtual pad beside it.
    [[nodiscard]] bool exposed() const noexcept { return !exposure_.empty(); }
    [[nodiscard]] const std::string& exposure() const noexcept { return exposure_; }
    [[nodiscard]] bool padPresent() const noexcept { return pad_ != nullptr; }
    [[nodiscard]] controller::ControllerType type() const noexcept { return type_; }
    SwitchResult requestType(controller::ControllerType type);
    [[nodiscard]] bool takeSaveRequest() noexcept;
    void pulse(unsigned count, Clock::time_point now) noexcept { pulse_.start(count, now); }
    void setVibrationPercent(unsigned percent) noexcept { settings_.vibrationPercent = percent; }
    void setRearBindings(const platform::rear::RearButtonBindings& bindings) noexcept {
        settings_.rearBindings = bindings;
    }
    [[nodiscard]] const Settings& settings() const noexcept { return settings_; }

private:
    void expose(std::string reason);
    bool createController(controller::ControllerType type, std::string& error);
    bool removeController(std::string& error);
    void neutralize();
    void lost();
    void reconnect(Clock::time_point now);
    void forward(const platform::XInputSnapshot& snapshot, Clock::time_point now);
    void rumble(Clock::time_point now);
    void logReport(const VisibilityReport& report);

    Dependencies deps_;
    Settings settings_;
    controller::ControllerType type_;
    mapping::MappingRuntime* mapping_ = nullptr;
    std::unique_ptr<platform::StreamPad> pad_;
    // ViGEm pads that were there beside ours: some other program's.
    std::vector<std::wstring> others_;
    std::string exposure_;
    bool hidden_ = false;
    bool plugged_ = false;
    bool stopped_ = false;
    bool saveRequested_ = false;
    std::string forwardError_;
    mapping::DeckBackButtons deck_;
    mapping::ModeButtonFilter modeButton_{0};
    mapping::FeedbackPulse pulse_;
    std::optional<dualsense::DualSenseInputState> sent_;
    Clock::time_point sentAt_{};
    Clock::time_point scannedAt_{};
    // Low and high motor, as the game last set them.
    std::atomic<std::uint32_t> game_{0};
    std::uint32_t motors_ = 0;
};

} // namespace asb::stream
