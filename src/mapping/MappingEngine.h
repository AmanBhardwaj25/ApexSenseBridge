#pragma once

#include "dualsense/DualSenseInput.h"
#include "mapping/MappingProfile.h"

#include <array>
#include <chrono>
#include <memory>
#include <string>
#include <vector>

namespace asb::mapping {

inline constexpr std::chrono::milliseconds kShortTap{40};
inline constexpr std::chrono::milliseconds kEmergencyStopHold{500};
inline constexpr std::uint32_t kEmergencyStopSources =
    sourceBit(source::kCreate) | sourceBit(source::kOptions) | sourceBit(source::kL1) |
    sourceBit(source::kR1);

// Where keys, mouse input and Tray actions go. Calls must not block.
class MappingSink {
public:
    virtual ~MappingSink() = default;
    virtual void key(std::uint16_t code, bool down) = 0;
    virtual void mouse(MouseButton button, bool down) = 0;
    virtual void wheel(WheelDirection direction) = 0;
    virtual void run(const std::string& actionId, std::uint32_t revision) = 0;
};

// Shortcuts, activators and held outputs. No clock of its own.
class MappingEngine {
public:
    using Clock = std::chrono::steady_clock;

    explicit MappingEngine(MappingSink& sink) noexcept : sink_(sink) {}

    // Releases everything held, then replaces the profile (null removes it).
    // A new profile also leaves the stopped state.
    void setProfile(std::shared_ptr<const Profile> profile);
    [[nodiscard]] const Profile* profile() const noexcept { return profile_.get(); }

    // down: physical source bits, after the mode button filter.
    void step(std::uint32_t down, Clock::time_point now);
    // The mode button's own single mapping, fired when it is released.
    void modeTap(unsigned modeSource, Clock::time_point now);
    // Releases every output. Mapped buttons still held do nothing until
    // released and pressed again.
    void releaseAll();
    void stop();
    void resume();
    [[nodiscard]] bool stopped() const noexcept { return stopped_; }

    // Applies held pad outputs and removes mapped buttons. Leaves the state
    // untouched while stopped.
    void compose(dualsense::DualSenseInputState& state) const noexcept;

    // Buttons held across a profile change that still do nothing.
    [[nodiscard]] std::uint32_t blocked() const noexcept { return blocked_; }
    [[nodiscard]] std::uint64_t actionsFired() const noexcept { return actionsFired_; }
    [[nodiscard]] std::uint64_t emergencyStops() const noexcept { return emergencyStops_; }

private:
    struct BindingState {
        bool held = false;
        bool latched = false;
        bool tapping = false;
        bool engaged = false;
        bool shown = false; // engaged at least once since it was held
        bool pressedPad = false;
        Clock::time_point tapUntil{};
        Clock::time_point since{};
    };
    struct ControlState {
        bool down = false;
        bool decided = false;
        bool waiting = false;
        unsigned count = 0;
        Clock::time_point pressedAt{};
        Clock::time_point deadline{};
        std::array<BindingState, kActivatorCount> bindings{};
    };

    void press(std::size_t index, Clock::time_point pressedAt, Clock::time_point now);
    void release(std::size_t index, Clock::time_point now);
    void update(std::size_t index, Clock::time_point now);
    void decide(std::size_t index, unsigned count, bool held, Clock::time_point now);
    void trigger(std::size_t index, Activator activator, bool held, Clock::time_point now);
    void engage(std::size_t index, std::size_t activator);
    void disengage(std::size_t index, std::size_t activator);
    void releaseSource(unsigned source, Clock::time_point now);
    void resolveShortcuts(Clock::time_point now, bool force);
    void commitPending(unsigned source, Clock::time_point now);
    void evaluate(Clock::time_point now);
    [[nodiscard]] bool passesAnalog(unsigned source) const noexcept;

    MappingSink& sink_;
    std::shared_ptr<const Profile> profile_;
    std::vector<ControlState> controls_;
    std::array<std::uint16_t, kStandardSourceCount> pad_{};
    std::array<std::uint16_t, kKeyCodeCount> keys_{};
    std::array<std::uint16_t, 5> mouse_{};
    std::array<Clock::time_point, kSourceCount> pendingSince_{};
    std::uint32_t lastDown_ = 0;
    std::uint32_t previous_ = 0; // unblocked sources at the last step
    std::uint32_t blocked_ = 0;
    std::uint32_t pending_ = 0;  // waiting for a shortcut window
    std::uint32_t consumed_ = 0; // used by a shortcut that fired
    bool stopped_ = false;
    bool stopHeld_ = false;
    bool stopFired_ = false;
    Clock::time_point stopSince_{};
    std::uint64_t actionsFired_ = 0;
    std::uint64_t emergencyStops_ = 0;
};

} // namespace asb::mapping
