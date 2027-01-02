#pragma once

#include "controller/ControllerType.h"
#include "mapping/InputDispatcher.h"
#include "mapping/MappingEngine.h"
#include "mapping/MappingProtocol.h"
#include "platform/PhysicalInputSource.h"
#include "platform/RearButtonBindings.h"

#include <chrono>
#include <functional>
#include <memory>
#include <optional>
#include <string>
#include <vector>

namespace asb::mapping {

struct MappingCounters {
    std::uint64_t profileLoads = 0;
    std::uint64_t profileErrors = 0;
    std::uint64_t actionsFired = 0;
    std::uint64_t sendFailures = 0;
    std::uint64_t emergencyStops = 0;
};

// What type: actions asked for, as the mode button's commands.
struct TypeRequest {
    std::optional<controller::ControllerType> requested;
    bool saveRequested = false;
};

// Capture ends unless the client repeats CAPTURE ON.
inline constexpr std::chrono::milliseconds kCaptureTimeout{6000};
// After a session starts or the controller returns, PS cannot start a double tap:
// it may be the press that turned the controller on.
inline constexpr std::chrono::milliseconds kPowerOnPsGuard{2000};
inline constexpr std::uint8_t kCaptureReleaseTravel = 30;
inline constexpr double kCaptureReleaseStick = 0.25;
// Keys the Tray can hold at once.
inline constexpr std::size_t kMaximumTrayKeys = 16;

// After capture, what is still held does nothing until it is let go, and a
// stick reads centre until it has been near the centre.
class CaptureRelease {
public:
    void arm() noexcept { armed_ = active_ = true; }
    [[nodiscard]] bool active() const noexcept { return active_; }
    [[nodiscard]] bool hidesL2() const noexcept { return l2_; }
    [[nodiscard]] bool hidesR2() const noexcept { return r2_; }
    void apply(dualsense::DualSenseInputState& state,
               platform::PhysicalRawButtons& raw) noexcept;

private:
    bool armed_ = false;
    bool active_ = false;
    std::uint16_t buttons_ = 0;
    std::uint8_t dpad_ = 0;
    std::uint8_t rear_ = 0;
    bool l2_ = false;
    bool r2_ = false;
    bool left_ = false;
    bool right_ = false;
};

// Joins the mapping channel, the engine, tuning and the keyboard/mouse output
// for the bridge's input loop.
class MappingRuntime final : private MappingSink {
public:
    using Clock = std::chrono::steady_clock;
    static constexpr std::chrono::milliseconds kInputInterval{34}; // under 30 per second

    // modeSource: the mode button's source index, when it is one of M1-M4.
    MappingRuntime(std::optional<unsigned> modeSource, std::unique_ptr<InputInjector> injector);
    ~MappingRuntime() override;

    // False while the Tray's keys must not be typed: the secure desktop. Set
    // before the first poll.
    void setTrayKeyGate(std::function<bool()> allowed) { trayKeysAllowed_ = std::move(allowed); }

    // Used by the pipe server, on its own thread.
    void clientConnected();
    void clientData(std::string_view bytes);
    void clientDisconnected();
    OutgoingQueue& outgoing() noexcept { return outgoing_; }
    // Unblocks a reader waiting for the input loop, before the server stops.
    void closeInbox() { inbox_.close(); }

    // Everything below runs on the input thread.
    void poll(Clock::time_point now = Clock::now());
    // True after a profile was loaded or removed.
    [[nodiscard]] bool takeProfileChange() noexcept;
    // True when --rear-map and the mode button's own action are replaced.
    [[nodiscard]] bool replacesRearMap() const noexcept {
        return engine_.profile() != nullptr || engine_.blocked() != 0;
    }
    // Removes the source's rear mapping from the state. Call before the mode
    // button filter; raw.mapped is cleared to match.
    void restorePhysical(dualsense::DualSenseInputState& state,
                         platform::PhysicalRawButtons& raw) const noexcept;
    // Input capture: the game gets a neutral controller. gate() comes before the
    // mode button filter and process() or silence(); it neutralizes while
    // captured and hides what was held when capture ended. process() calls it
    // itself when the caller did not.
    void gate(dualsense::DualSenseInputState& state, platform::PhysicalRawButtons& raw,
              Clock::time_point now);
    [[nodiscard]] bool captured() const noexcept { return capturing_; }
    // True while the game gets a neutral controller: capture or mouse mode.
    [[nodiscard]] bool neutralized() const noexcept { return capturing_ || mouseOn_; }
    [[nodiscard]] bool mouseMode() const noexcept { return mouseOn_; }
    // Confirmation pulses after a switch: 1 on, 2 off, 0 none.
    [[nodiscard]] unsigned takeMousePulse() noexcept;
    // True once after capture started or ended: the mode button filter starts over.
    [[nodiscard]] bool takeCaptureChange() noexcept;
    // A lost controller ends capture, and there is none to capture until it returns.
    void setControllerPresent(bool present);
    // Ends capture for good and gives the client its line.
    void shutdown();
    void modeTap(Clock::time_point now);
    // Mapping and tuning, in place.
    void process(dualsense::DualSenseInputState& state, const platform::PhysicalRawButtons& raw,
                 const platform::rear::RearButtonBindings& rearBindings, Clock::time_point now);
    // The input stream stopped reporting: nothing mapped stays pressed.
    void silence(dualsense::DualSenseInputState& state);
    void releaseAll();
    // True once for each emergency stop.
    [[nodiscard]] bool takeStopPulse() noexcept;
    [[nodiscard]] TypeRequest takeTypeRequest() noexcept;
    // True while a closed menu's stick still reads centre.
    [[nodiscard]] bool hidesStick() const noexcept { return engine_.hidesStick(); }
    [[nodiscard]] MappingCounters counters() const noexcept;
    void flushOutput() { dispatcher_.flush(); }

private:
    void key(std::uint16_t code, bool down) override;
    void repeatKey(std::uint16_t code) override;
    void mouse(MouseButton button, bool down) override;
    void wheel(WheelDirection direction) override;
    void run(const std::string& actionId, std::uint32_t revision) override;
    void menu(const std::string& line) override;
    void type(std::uint8_t code) override;
    void toggleMouseMode() override { toggleMouse_ = true; }
    // False when it cannot be turned on. Releases everything on a change.
    bool setMouseMode(bool on, bool announce = true);
    // The engine's profile: the app's, or in mouse mode the layout's.
    void applyProfile();
    void publishMotion(const MotionInput& input);
    void sendMouse(bool on);
    void sendLine(std::string line);
    void announceStopChange();
    [[nodiscard]] bool trayKeyboardUsable() noexcept;
    void trayKey(std::uint16_t code, bool down);
    void releaseTrayKeys();
    // Tells the client when the Tray's keys can or cannot be taken.
    void syncKeyboard();
    void startCapture(Clock::time_point now);
    void endCapture(bool announce = true);
    void expireCapture(Clock::time_point now);
    void sendCapture(bool on);
    void reportInput(std::uint32_t physical, const dualsense::DualSenseInputState& raw,
                     std::uint8_t l2, std::uint8_t r2,
                     const dualsense::DualSenseInputState& tuned, Clock::time_point now);
    void restartInput() noexcept;

    // What the controller really reported, when gate() changed it.
    struct Physical {
        dualsense::DualSenseInputState state;
        platform::PhysicalRawButtons raw;
    };
    std::optional<Physical> physical_;
    bool gated_ = false;
    bool capturing_ = false;
    bool captureChanged_ = false;
    bool controllerPresent_ = true;
    Clock::time_point captureAt_{};
    std::uint64_t captureTicket_ = 0;
    CaptureRelease release_;
    bool captureCombo_ = false;
    Clock::time_point captureComboSince_{};
    // Button states not yet reported, so that a short tap is not lost.
    std::array<std::uint32_t, 6> inputSteps_{};
    std::size_t inputStepCount_ = 0;
    std::uint32_t sentButtons_ = 0;

    std::function<bool()> trayKeysAllowed_;
    std::vector<std::uint16_t> trayKeys_; // held, in the order pressed
    // What the client was last told; empty without a greeted client.
    std::optional<bool> keyboardTold_;

    std::optional<unsigned> modeSource_;
    CommandInbox inbox_;
    OutgoingQueue outgoing_;
    ProtocolReader reader_;
    InputDispatcher dispatcher_;
    MappingEngine engine_;
    std::vector<ClientCommand> commands_;
    bool profileChanged_ = false;
    std::shared_ptr<const Profile> appProfile_;
    std::shared_ptr<const Profile> layout_;
    bool mouseOn_ = false;
    bool toggleMouse_ = false;
    // PS is kept from the engine while PS has a multi-press action and it is the
    // power-on press: held at the start or pressed in the first moments.
    [[nodiscard]] std::uint32_t guardPs(std::uint32_t down, Clock::time_point now) noexcept;
    bool guardArmed_ = true;
    Clock::time_point guardUntil_{};
    bool psIgnored_ = false;
    // The app profile changed while a button was in use in mouse mode.
    bool remerge_ = false;
    // This pass switched: the controller is neutral for it.
    bool switched_ = false;
    unsigned mousePulse_ = 0;
    MotionInput motion_;
    bool ignoreModeTap_ = false;
    // A shortcut used the mode button: its release is not a tap.
    bool modeUsed_ = false;
    bool announcedStopped_ = false;
    bool stopPulse_ = false;
    TypeRequest typeRequest_;
    bool inputOn_ = false;
    std::uint8_t lastRear_ = 0;
    bool l2Down_ = false;
    bool r2Down_ = false;
    Clock::time_point lastInputAt_{};
    std::string lastInputLine_;
    std::uint64_t profileLoads_ = 0;
    std::uint64_t profileErrors_ = 0;
    std::uint64_t seenStops_ = 0;
};

} // namespace asb::mapping
