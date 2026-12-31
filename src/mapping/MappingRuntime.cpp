#include "mapping/MappingRuntime.h"

#include "mapping/Tuning.h"

#include <cstdio>

namespace asb::mapping {
namespace {

namespace button = dualsense::button;
constexpr std::uint8_t kPressTravel = 128; // 50%
constexpr std::uint8_t kReleaseTravel = 102; // 40%

std::uint32_t sourceBits(std::uint16_t buttons, std::uint8_t dpad) noexcept {
    constexpr std::array<std::uint16_t, source::kDpadUp> kBits{
        button::kCross, button::kCircle, button::kSquare, button::kTriangle, button::kL1,
        button::kR1, 0, 0, button::kL3, button::kR3, button::kCreate, button::kOptions,
        button::kPs, button::kTouchpadClick};
    std::uint32_t result = static_cast<std::uint32_t>(dpad & 0x0F) << source::kDpadUp;
    for (unsigned i = 0; i < kBits.size(); ++i) {
        if ((buttons & kBits[i]) != 0) result |= sourceBit(i);
    }
    return result;
}

std::uint32_t rearBits(std::uint8_t rear) noexcept {
    std::uint32_t result = 0;
    for (unsigned i = 0; i < 4; ++i) {
        if ((rear & platform::rear::kRearButtonMasks[i]) != 0) result |= sourceBit(source::kM1 + i);
    }
    return result;
}

std::uint8_t rearMask(unsigned sourceIndex) noexcept {
    return platform::rear::kRearButtonMasks[sourceIndex - source::kM1];
}

} // namespace

MappingRuntime::MappingRuntime(std::optional<unsigned> modeSource,
                               std::unique_ptr<InputInjector> injector)
    : modeSource_(modeSource),
      reader_(modeSource, [this](ClientCommand command) { inbox_.push(std::move(command)); }),
      dispatcher_(
          std::move(injector),
          [this](const std::string& line) {
              // Out on the pipe before the key goes down, but never for long.
              const auto ticket = outgoing_.push(line + '\n', OutgoingQueue::Kind::Held);
              if (ticket != 0) outgoing_.waitWritten(ticket, std::chrono::milliseconds(50));
          },
          [this] {
              outgoing_.push("ERROR Windows blocked keyboard or mouse input\n",
                             OutgoingQueue::Kind::Other);
          }),
      engine_(*this) {}

MappingRuntime::~MappingRuntime() {
    inbox_.close();
    engine_.releaseAll();
}

void MappingRuntime::clientConnected() {
    reader_.reset();
    outgoing_.setConnected(true);
}

void MappingRuntime::clientData(std::string_view bytes) { reader_.feed(bytes); }

void MappingRuntime::clientDisconnected() {
    outgoing_.setConnected(false);
    ClientCommand command;
    command.type = ClientCommand::Type::Disconnected;
    inbox_.push(std::move(command));
}

void MappingRuntime::sendLine(std::string line) {
    outgoing_.push(line + '\n', OutgoingQueue::Kind::Other);
}

void MappingRuntime::announceStopChange() {
    if (engine_.stopped() == announcedStopped_) return;
    announcedStopped_ = engine_.stopped();
    sendLine(announcedStopped_ ? "STOPPED" : "RESUMED");
}

void MappingRuntime::poll() {
    if (!inbox_.tryDrain(commands_)) return;
    for (auto& command : commands_) {
        switch (command.type) {
        case ClientCommand::Type::Hello:
            inputOn_ = false;
            engine_.setOverlay(false);
            sendLine(engine_.stopped() ? "HELLO 1 map,tune,keys,input,menu,switcher,stopped"
                                       : "HELLO 1 map,tune,keys,input,menu,switcher");
            if (engine_.stopped()) sendLine("STOPPED");
            dispatcher_.repeatHeld();
            break;
        case ClientCommand::Type::Profile: {
            const auto revision = command.profile->revision;
            engine_.setProfile(std::move(command.profile));
            dispatcher_.rearmErrorReport();
            profileChanged_ = true;
            ignoreModeTap_ = modeSource_ && (lastRear_ & rearMask(*modeSource_)) != 0;
            ++profileLoads_;
            sendLine("PROFILE OK " + std::to_string(revision));
            break;
        }
        case ClientCommand::Type::Clear:
            engine_.setProfile(nullptr);
            profileChanged_ = true;
            sendLine("CLEARED");
            break;
        case ClientCommand::Type::InputOn:
            inputOn_ = true;
            lastInputLine_.clear();
            break;
        case ClientCommand::Type::InputOff:
            inputOn_ = false;
            break;
        case ClientCommand::Type::Disconnected:
            inputOn_ = false;
            engine_.setOverlay(false);
            break;
        case ClientCommand::Type::OverlayOn:
            engine_.setOverlay(true);
            break;
        case ClientCommand::Type::OverlayOff:
            engine_.setOverlay(false);
            break;
        case ClientCommand::Type::Stop:
            if (!engine_.stopped()) stopPulse_ = true;
            engine_.stop();
            seenStops_ = engine_.emergencyStops();
            break;
        case ClientCommand::Type::Resume:
            engine_.resume();
            break;
        case ClientCommand::Type::Reply:
            if (command.profileError) ++profileErrors_;
            sendLine(std::move(command.reply));
            break;
        }
        announceStopChange();
    }
    commands_.clear();
}

bool MappingRuntime::takeProfileChange() noexcept {
    const bool changed = profileChanged_;
    profileChanged_ = false;
    return changed;
}

void MappingRuntime::restorePhysical(dualsense::DualSenseInputState& state,
                                     platform::PhysicalRawButtons& raw) const noexcept {
    if (!raw.valid || !replacesRearMap()) return;
    state.buttons = raw.physical;
    state.dpad = raw.dpad;
    state.l2 = raw.l2;
    state.r2 = raw.r2;
    raw.mapped = 0;
}

void MappingRuntime::modeTap(Clock::time_point now) {
    if (modeSource_ && !ignoreModeTap_ && !modeUsed_) engine_.modeTap(*modeSource_, now);
}

void MappingRuntime::process(dualsense::DualSenseInputState& state,
                             const platform::PhysicalRawButtons& raw,
                             const platform::rear::RearButtonBindings& rearBindings,
                             Clock::time_point now) {
    const auto rawState = state;
    lastRear_ = raw.rear;
    if (modeSource_ && (raw.rear & rearMask(*modeSource_)) == 0) ignoreModeTap_ = false;
    l2Down_ = state.l2 >= (l2Down_ ? kReleaseTravel : kPressTravel);
    r2Down_ = state.r2 >= (r2Down_ ? kReleaseTravel : kPressTravel);
    const std::uint32_t triggers = (l2Down_ ? sourceBit(source::kL2) : 0U) |
                                   (r2Down_ ? sourceBit(source::kR2) : 0U);
    std::uint32_t down = sourceBits(state.buttons, state.dpad) | rearBits(raw.rear) | triggers;
    // For the live view: the mode button and buttons it hides are still pressed.
    const std::uint32_t physical = raw.valid
        ? sourceBits(raw.physical, raw.dpad) | rearBits(raw.rear) | triggers
        : down;
    // The engine uses the mode button in shortcuts only.
    engine_.step(down, now, {state.lx, state.ly, state.rx, state.ry});
    if (engine_.takeModeUsed()) modeUsed_ = true;
    if (modeSource_ && (raw.rear & rearMask(*modeSource_)) == 0) modeUsed_ = false;
    if (engine_.emergencyStops() != seenStops_) {
        seenStops_ = engine_.emergencyStops();
        stopPulse_ = true;
    }
    announceStopChange();

    const auto* profile = engine_.profile();
    const bool clearing = !profile && (engine_.blocked() != 0 || engine_.hidesStick());
    if (profile || clearing) {
        engine_.compose(state);
        if (profile && !engine_.stopped()) applyTuning(profile->tuning, state);
        // After a CLEAR, the rear map returns for buttons that are not held over.
        if (clearing && raw.valid) {
            auto rear = raw.rear;
            for (unsigned i = 0; i < 4; ++i) {
                if ((engine_.blocked() & sourceBit(source::kM1 + i)) != 0) {
                    rear = static_cast<std::uint8_t>(rear & ~rearMask(source::kM1 + i));
                }
            }
            if (modeSource_) rear = static_cast<std::uint8_t>(rear & ~rearMask(*modeSource_));
            platform::rear::applyRearButtons(rear, rearBindings, state);
        }
    }

    if (!inputOn_ || now - lastInputAt_ < kInputInterval) return;
    char line[128];
    std::snprintf(line, sizeof(line), "INPUT %X %u %u %u %u %u %u %u %u %u %u %u %u\n",
                  static_cast<unsigned>(physical),
                  rawState.lx, rawState.ly, rawState.rx, rawState.ry,
                  raw.valid ? raw.l2 : rawState.l2, raw.valid ? raw.r2 : rawState.r2,
                  state.lx, state.ly, state.rx, state.ry, state.l2, state.r2);
    if (lastInputLine_ == line) return;
    if (outgoing_.push(line, OutgoingQueue::Kind::Input) != 0) {
        lastInputLine_ = line;
        lastInputAt_ = now;
    }
}

void MappingRuntime::silence(dualsense::DualSenseInputState& state) {
    engine_.releaseAll();
    if (replacesRearMap() || engine_.hidesStick()) engine_.compose(state);
}

bool MappingRuntime::takeStopPulse() noexcept {
    const bool pulse = stopPulse_;
    stopPulse_ = false;
    return pulse;
}

MappingCounters MappingRuntime::counters() const noexcept {
    return {profileLoads_, profileErrors_, engine_.actionsFired(), dispatcher_.failures(),
            engine_.emergencyStops()};
}

TypeRequest MappingRuntime::takeTypeRequest() noexcept {
    const auto request = typeRequest_;
    typeRequest_ = {};
    return request;
}

void MappingRuntime::menu(const std::string& line) {
    outgoing_.push("MENU " + line + '\n', OutgoingQueue::Kind::Menu);
}

void MappingRuntime::type(std::uint8_t code) {
    if (code == 0) typeRequest_.saveRequested = true;
    else typeRequest_.requested = controller::controllerTypeFromValue(code);
}

void MappingRuntime::key(std::uint16_t code, bool down) {
    dispatcher_.submit({OutputEvent::Type::Key, code, down});
}

void MappingRuntime::mouse(MouseButton button, bool down) {
    dispatcher_.submit({OutputEvent::Type::Mouse, static_cast<std::uint16_t>(button), down});
}

void MappingRuntime::wheel(WheelDirection direction) {
    dispatcher_.submit({OutputEvent::Type::Wheel, static_cast<std::uint16_t>(direction), true});
}

void MappingRuntime::run(const std::string& actionId, std::uint32_t revision) {
    sendLine("RUN " + actionId + ' ' + std::to_string(revision));
}

} // namespace asb::mapping
