#pragma once

#include "controller/ControllerType.h"
#include "mapping/InputDispatcher.h"
#include "mapping/MappingEngine.h"
#include "mapping/MappingProtocol.h"
#include "platform/PhysicalInputSource.h"
#include "platform/RearButtonBindings.h"

#include <chrono>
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

// Joins the mapping channel, the engine, tuning and the keyboard/mouse output
// for the bridge's input loop.
class MappingRuntime final : private MappingSink {
public:
    using Clock = std::chrono::steady_clock;
    static constexpr std::chrono::milliseconds kInputInterval{34}; // under 30 per second

    // modeSource: the mode button's source index, when it is one of M1-M4.
    MappingRuntime(std::optional<unsigned> modeSource, std::unique_ptr<InputInjector> injector);
    ~MappingRuntime() override;

    // Used by the pipe server, on its own thread.
    void clientConnected();
    void clientData(std::string_view bytes);
    void clientDisconnected();
    OutgoingQueue& outgoing() noexcept { return outgoing_; }
    // Unblocks a reader waiting for the input loop, before the server stops.
    void closeInbox() { inbox_.close(); }

    // Everything below runs on the input thread.
    void poll();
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
    void modeTap(Clock::time_point now);
    // Mapping and tuning, in place.
    void process(dualsense::DualSenseInputState& state, const platform::PhysicalRawButtons& raw,
                 const platform::rear::RearButtonBindings& rearBindings, Clock::time_point now);
    // The input stream stopped reporting: nothing mapped stays pressed.
    void silence(dualsense::DualSenseInputState& state);
    void releaseAll() { engine_.releaseAll(); }
    // True once for each emergency stop.
    [[nodiscard]] bool takeStopPulse() noexcept;
    [[nodiscard]] TypeRequest takeTypeRequest() noexcept;
    // True while a closed menu's stick still reads centre.
    [[nodiscard]] bool hidesStick() const noexcept { return engine_.hidesStick(); }
    [[nodiscard]] MappingCounters counters() const noexcept;
    void flushOutput() { dispatcher_.flush(); }

private:
    void key(std::uint16_t code, bool down) override;
    void mouse(MouseButton button, bool down) override;
    void wheel(WheelDirection direction) override;
    void run(const std::string& actionId, std::uint32_t revision) override;
    void menu(const std::string& line) override;
    void type(std::uint8_t code) override;
    void sendLine(std::string line);
    void announceStopChange();

    std::optional<unsigned> modeSource_;
    CommandInbox inbox_;
    OutgoingQueue outgoing_;
    ProtocolReader reader_;
    InputDispatcher dispatcher_;
    MappingEngine engine_;
    std::vector<ClientCommand> commands_;
    bool profileChanged_ = false;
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
