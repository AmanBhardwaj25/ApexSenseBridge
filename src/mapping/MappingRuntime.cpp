#include "mapping/MappingRuntime.h"

#include "mapping/MouseLayout.h"
#include "mapping/RadialMenu.h"
#include "mapping/Tuning.h"

#include <algorithm>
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

// The virtual controller lying still: gravity stays on Y when there is motion.
void neutralize(dualsense::DualSenseInputState& state) noexcept {
    dualsense::DualSenseInputState neutral{};
    neutral.batteryPercent = state.batteryPercent;
    neutral.chargeState = state.chargeState;
    if (state.accelX != 0 || state.accelY != 0 || state.accelZ != 0) {
        neutral.accelY = static_cast<std::int16_t>(dualsense::kAccelCountsPerG);
    }
    state = neutral;
}

} // namespace

void CaptureRelease::apply(dualsense::DualSenseInputState& state,
                           platform::PhysicalRawButtons& raw) noexcept {
    if (!active_) return;
    const auto buttons = static_cast<std::uint16_t>(state.buttons | raw.physical);
    const auto dpad = static_cast<std::uint8_t>(state.dpad | raw.dpad);
    const bool l2 = std::max(state.l2, raw.l2) > kCaptureReleaseTravel;
    const bool r2 = std::max(state.r2, raw.r2) > kCaptureReleaseTravel;
    const Sticks sticks{state.lx, state.ly, state.rx, state.ry};
    const bool left = stickTravel(sticks, false) >= kCaptureReleaseStick;
    const bool right = stickTravel(sticks, true) >= kCaptureReleaseStick;
    if (armed_) {
        armed_ = false;
        buttons_ = buttons;
        dpad_ = dpad;
        rear_ = raw.rear;
        l2_ = l2;
        r2_ = r2;
        left_ = left;
        right_ = right;
    } else {
        buttons_ = static_cast<std::uint16_t>(buttons_ & buttons);
        dpad_ = static_cast<std::uint8_t>(dpad_ & dpad);
        rear_ = static_cast<std::uint8_t>(rear_ & raw.rear);
        l2_ = l2_ && l2;
        r2_ = r2_ && r2;
        left_ = left_ && left;
        right_ = right_ && right;
    }
    state.buttons = static_cast<std::uint16_t>(state.buttons & ~buttons_);
    raw.physical = static_cast<std::uint16_t>(raw.physical & ~buttons_);
    raw.mapped = static_cast<std::uint16_t>(raw.mapped & ~buttons_);
    state.dpad = static_cast<std::uint8_t>(state.dpad & ~dpad_);
    raw.dpad = static_cast<std::uint8_t>(raw.dpad & ~dpad_);
    raw.rear = static_cast<std::uint8_t>(raw.rear & ~rear_);
    if (l2_) state.l2 = raw.l2 = 0;
    if (r2_) state.r2 = raw.r2 = 0;
    if (left_) state.lx = state.ly = 0x80;
    if (right_) state.rx = state.ry = 0x80;
    active_ = buttons_ != 0 || dpad_ != 0 || rear_ != 0 || l2_ || r2_ || left_ || right_;
}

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
      engine_(*this) {
    dispatcher_.setDegradedHandler([this] {
        outgoing_.push("ERROR Virtual keyboard or mouse unavailable, using Windows input\n",
                       OutgoingQueue::Kind::Other);
    });
}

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
    if (announcedStopped_) releaseTrayKeys();
    sendLine(announcedStopped_ ? "STOPPED" : "RESUMED");
    syncKeyboard();
}

bool MappingRuntime::trayKeyboardUsable() noexcept {
    return dispatcher_.keyboardActive() && !engine_.stopped();
}

void MappingRuntime::trayKey(std::uint16_t code, bool down) {
    const auto held = std::find(trayKeys_.begin(), trayKeys_.end(), code);
    if (down) {
        // Taken even when the keyboard was just lost: the output then sends it
        // the other way, and releases it the same way.
        if (held != trayKeys_.end() || trayKeys_.size() >= kMaximumTrayKeys || engine_.stopped() ||
            (trayKeysAllowed_ && !trayKeysAllowed_())) {
            return;
        }
        trayKeys_.push_back(code);
    } else {
        if (held == trayKeys_.end()) return;
        trayKeys_.erase(held);
    }
    dispatcher_.submit({OutputEvent::Type::TrayKey, code, down});
}

void MappingRuntime::releaseTrayKeys() {
    // Last pressed first, so that modifiers come up after their key.
    while (!trayKeys_.empty()) trayKey(trayKeys_.back(), false);
}

void MappingRuntime::syncKeyboard() {
    if (!keyboardTold_) return;
    const bool usable = trayKeyboardUsable();
    if (usable == *keyboardTold_) return;
    keyboardTold_ = usable;
    sendLine(usable ? "KEYOUT ON" : "KEYOUT OFF");
}

void MappingRuntime::sendCapture(bool on) {
    const auto ticket = outgoing_.push(on ? "CAPTURE ON\n" : "CAPTURE OFF\n",
                                       OutgoingQueue::Kind::Capture);
    if (ticket != 0) captureTicket_ = ticket;
}

void MappingRuntime::startCapture(Clock::time_point now) {
    if (engine_.stopped() || !controllerPresent_) {
        sendCapture(false);
        return;
    }
    captureAt_ = now;
    if (capturing_) return;
    // Releases every output, closes a menu and cancels the switcher.
    engine_.releaseAll();
    publishMotion({});
    capturing_ = true;
    captureChanged_ = true;
    captureCombo_ = false;
    sendCapture(true);
}

void MappingRuntime::endCapture(bool announce) {
    if (!capturing_) return;
    capturing_ = false;
    captureChanged_ = true;
    release_.arm();
    if (announce) sendCapture(false);
}

void MappingRuntime::expireCapture(Clock::time_point now) {
    if (capturing_ && now - captureAt_ >= kCaptureTimeout) endCapture();
}

bool MappingRuntime::takeCaptureChange() noexcept {
    const bool changed = captureChanged_;
    captureChanged_ = false;
    return changed;
}

void MappingRuntime::setControllerPresent(bool present) {
    controllerPresent_ = present;
    if (present) {
        guardArmed_ = true;
        return;
    }
    publishMotion({});
    endCapture();
    restartInput();
}

void MappingRuntime::shutdown() {
    endCapture();
    // Out before the pipe closes, but never for long.
    if (captureTicket_ != 0) {
        outgoing_.waitWritten(captureTicket_, std::chrono::milliseconds(50));
    }
}

void MappingRuntime::releaseAll() {
    releaseTrayKeys();
    engine_.releaseAll();
    publishMotion({});
    // Sticks and buttons count again once they were let go.
    if (mouseOn_) release_.arm();
}

void MappingRuntime::publishMotion(const MotionInput& input) {
    if (input == motion_) return;
    motion_ = input;
    dispatcher_.setMotion(input);
}

void MappingRuntime::sendMouse(bool on) {
    outgoing_.push(on ? "MOUSE ON\n" : "MOUSE OFF\n", OutgoingQueue::Kind::Mouse);
}

void MappingRuntime::applyProfile() {
    remerge_ = false;
    engine_.setProfile(mouseOn_ ? mouseModeProfile(*layout_, appProfile_.get()) : appProfile_,
                       false);
}

bool MappingRuntime::setMouseMode(bool on, bool announce) {
    if (on && (!layout_ || engine_.stopped() || !controllerPresent_)) return false;
    if (on == mouseOn_) return true;
    publishMotion({});
    mouseOn_ = on;
    applyProfile();
    profileChanged_ = true;
    // As after capture: what is held now does nothing until it is let go.
    release_.arm();
    switched_ = true;
    if (modeSource_ && (lastRear_ & rearMask(*modeSource_)) != 0) ignoreModeTap_ = true;
    mousePulse_ = on ? 1U : 2U;
    if (announce) sendMouse(on);
    return true;
}

unsigned MappingRuntime::takeMousePulse() noexcept {
    const unsigned pulse = mousePulse_;
    mousePulse_ = 0;
    return pulse;
}

void MappingRuntime::restartInput() noexcept {
    lastInputLine_.clear();
    inputStepCount_ = 0;
    sentButtons_ = 0;
}

void MappingRuntime::poll(Clock::time_point now) {
    // A held key repeats by itself, also into a UAC prompt.
    if (!trayKeys_.empty() && trayKeysAllowed_ && !trayKeysAllowed_()) releaseTrayKeys();
    syncKeyboard();
    if (!inbox_.tryDrain(commands_)) {
        expireCapture(now);
        return;
    }
    for (auto& command : commands_) {
        switch (command.type) {
        case ClientCommand::Type::Hello:
            inputOn_ = false;
            engine_.setOverlay(false);
            releaseTrayKeys();
            keyboardTold_ = trayKeyboardUsable();
            sendLine(std::string("HELLO 1 map,tune,keys,input,menu,switcher,capture,mouse,subopen") +
                     (*keyboardTold_ ? ",keyout" : "") + (engine_.stopped() ? ",stopped" : ""));
            if (engine_.stopped()) sendLine("STOPPED");
            if (mouseOn_) sendMouse(true);
            endCapture();
            dispatcher_.repeatHeld();
            break;
        case ClientCommand::Type::Profile: {
            const auto revision = command.profile->revision;
            appProfile_ = std::move(command.profile);
            // Mouse mode takes it in once no button is in use, so that a drag
            // across windows is not let go by the profile that follows it.
            if (mouseOn_) remerge_ = true;
            else engine_.setProfile(appProfile_);
            dispatcher_.rearmErrorReport();
            profileChanged_ = true;
            ignoreModeTap_ = modeSource_ && (lastRear_ & rearMask(*modeSource_)) != 0;
            ++profileLoads_;
            sendLine("PROFILE OK " + std::to_string(revision));
            break;
        }
        case ClientCommand::Type::Clear:
            appProfile_ = nullptr;
            if (mouseOn_) remerge_ = true;
            else engine_.setProfile(nullptr);
            profileChanged_ = true;
            sendLine("CLEARED");
            break;
        case ClientCommand::Type::Layout: {
            const auto revision = command.profile->revision;
            layout_ = std::move(command.profile);
            if (mouseOn_) {
                publishMotion({});
                applyProfile();
                release_.arm();
                profileChanged_ = true;
            }
            dispatcher_.rearmErrorReport();
            sendLine("LAYOUT OK " + std::to_string(revision));
            break;
        }
        case ClientCommand::Type::LayoutClear:
            setMouseMode(false);
            layout_ = nullptr;
            sendLine("LAYOUT CLEARED");
            break;
        case ClientCommand::Type::MouseOn:
        case ClientCommand::Type::MouseOff: {
            const bool on = command.type == ClientCommand::Type::MouseOn;
            // A change announces itself; anything else is answered with the state.
            const bool before = mouseOn_;
            if (!setMouseMode(on) || before == mouseOn_) sendMouse(mouseOn_);
            break;
        }
        case ClientCommand::Type::InputOn:
            inputOn_ = true;
            restartInput();
            break;
        case ClientCommand::Type::InputOff:
            inputOn_ = false;
            break;
        case ClientCommand::Type::Disconnected:
            // A new client may be connected already: nothing to tell it.
            releaseTrayKeys();
            keyboardTold_.reset();
            endCapture(false);
            setMouseMode(false, false);
            layout_ = nullptr;
            inputOn_ = false;
            engine_.setOverlay(false);
            break;
        case ClientCommand::Type::OverlayOn:
            engine_.setOverlay(true);
            break;
        case ClientCommand::Type::OverlayOff:
            engine_.setOverlay(false);
            break;
        case ClientCommand::Type::CaptureOn:
            startCapture(now);
            break;
        case ClientCommand::Type::CaptureOff:
            if (capturing_) endCapture();
            else sendCapture(false);
            break;
        case ClientCommand::Type::KeyDown:
        case ClientCommand::Type::KeyUp:
            trayKey(command.key, command.type == ClientCommand::Type::KeyDown);
            break;
        case ClientCommand::Type::Stop:
            endCapture();
            if (!engine_.stopped()) stopPulse_ = true;
            engine_.stop();
            seenStops_ = engine_.emergencyStops();
            if (mouseOn_) {
                setMouseMode(false);
                // The stop's own pulses say it.
                mousePulse_ = 0;
            }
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
    expireCapture(now);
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

void MappingRuntime::gate(dualsense::DualSenseInputState& state,
                          platform::PhysicalRawButtons& raw, Clock::time_point now) {
    gated_ = true;
    expireCapture(now);
    physical_.reset();
    if (!capturing_ && !release_.active()) return;
    physical_ = Physical{state, raw};
    if (!capturing_) {
        release_.apply(state, raw);
        return;
    }
    neutralize(state);
    raw.physical = raw.mapped = 0;
    raw.dpad = raw.rear = raw.l2 = raw.r2 = 0;
}

void MappingRuntime::modeTap(Clock::time_point now) {
    if (modeSource_ && !capturing_ && !ignoreModeTap_ && !modeUsed_) {
        engine_.modeTap(*modeSource_, now);
    }
}

void MappingRuntime::process(dualsense::DualSenseInputState& state,
                             const platform::PhysicalRawButtons& gatedRaw,
                             const platform::rear::RearButtonBindings& rearBindings,
                             Clock::time_point now) {
    auto raw = gatedRaw;
    if (!gated_) gate(state, raw, now);
    gated_ = false;
    const auto rawState = physical_ ? physical_->state : state;
    const auto rawButtons = physical_ ? physical_->raw : raw;
    physical_.reset();

    lastRear_ = rawButtons.rear;
    if (modeSource_ && (rawButtons.rear & rearMask(*modeSource_)) == 0) ignoreModeTap_ = false;
    l2Down_ = rawState.l2 >= (l2Down_ ? kReleaseTravel : kPressTravel);
    r2Down_ = rawState.r2 >= (r2Down_ ? kReleaseTravel : kPressTravel);
    const std::uint32_t triggers = (l2Down_ ? sourceBit(source::kL2) : 0U) |
                                   (r2Down_ ? sourceBit(source::kR2) : 0U);
    const std::uint32_t visible =
        triggers & ~((release_.hidesL2() ? sourceBit(source::kL2) : 0U) |
                     (release_.hidesR2() ? sourceBit(source::kR2) : 0U));
    std::uint32_t down = sourceBits(state.buttons, state.dpad) | rearBits(raw.rear) | visible;
    // For the live view: the mode button and buttons it hides are still pressed.
    const std::uint32_t physical =
        (rawButtons.valid ? sourceBits(rawButtons.physical, rawButtons.dpad)
                          : sourceBits(rawState.buttons, rawState.dpad)) |
        rearBits(rawButtons.rear) | triggers;

    if (capturing_) {
        // Nothing is mapped; only the emergency stop still listens.
        const bool combo = (physical & kEmergencyStopSources) == kEmergencyStopSources;
        if (combo && !captureCombo_) captureComboSince_ = now;
        captureCombo_ = combo;
        if (combo && now - captureComboSince_ >= kEmergencyStopHold) {
            endCapture();
            engine_.stop();
        }
        engine_.step(0, now);
        neutralize(state);
    } else {
        if (remerge_ && down == 0 && !engine_.menuOpen()) applyProfile();
        // The engine uses the mode button in shortcuts only.
        down = guardPs(down, now);
        engine_.step(down, now, {state.lx, state.ly, state.rx, state.ry});
    }
    if (engine_.takeModeUsed()) modeUsed_ = true;
    if (modeSource_ && (rawButtons.rear & rearMask(*modeSource_)) == 0) modeUsed_ = false;
    if (engine_.emergencyStops() != seenStops_) {
        seenStops_ = engine_.emergencyStops();
        stopPulse_ = true;
    }
    announceStopChange();

    // Switches asked for while the engine stepped, or by the mode button's tap.
    const bool stopped = engine_.stopped() && mouseOn_;
    if (stopped) {
        setMouseMode(false);
        mousePulse_ = 0;
    } else if (toggleMouse_ && !capturing_) {
        setMouseMode(!mouseOn_);
    }
    toggleMouse_ = false;
    publishMotion(mouseOn_ && !capturing_ && !switched_ ? engine_.motion() : MotionInput{});
    const bool quiet = mouseOn_ || switched_;
    if (quiet) neutralize(state);
    switched_ = false;

    const auto* profile = engine_.profile();
    const bool clearing = !profile && (engine_.blocked() != 0 || engine_.hidesStick());
    // A neutral controller stays exactly neutral: no tuning, no rear map.
    if (!capturing_ && !quiet && (profile || clearing)) {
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

    if (inputOn_) {
        reportInput(physical, rawState, rawButtons.valid ? rawButtons.l2 : rawState.l2,
                    rawButtons.valid ? rawButtons.r2 : rawState.r2, state, now);
    }
}

std::uint32_t MappingRuntime::guardPs(std::uint32_t down, Clock::time_point now) noexcept {
    if (guardArmed_) {
        guardArmed_ = false;
        guardUntil_ = now + kPowerOnPsGuard;
    }
    constexpr auto bit = sourceBit(source::kPS);
    if ((down & bit) == 0) {
        psIgnored_ = false;
        return down;
    }
    const auto* profile = engine_.profile();
    if (now < guardUntil_ && profile && !engine_.stopped() &&
        (profile->controls[source::kPS].has(Activator::Double) ||
         profile->controls[source::kPS].has(Activator::Triple))) {
        psIgnored_ = true;
    }
    return psIgnored_ ? down & ~bit : down;
}

void MappingRuntime::reportInput(std::uint32_t physical,
                                 const dualsense::DualSenseInputState& raw, std::uint8_t l2,
                                 std::uint8_t r2, const dualsense::DualSenseInputState& tuned,
                                 Clock::time_point now) {
    // A line carries one button state, so changes between two lines queue up.
    // They merge unless that would undo a press or a release.
    auto& count = inputStepCount_;
    const std::uint32_t last = count != 0 ? inputSteps_[count - 1] : sentButtons_;
    if (physical != last) {
        const std::uint32_t before = count > 1 ? inputSteps_[count - 2] : sentButtons_;
        if (count != 0 && (((before ^ last) & (last ^ physical)) == 0 || count == inputSteps_.size())) {
            inputSteps_[count - 1] = physical;
        } else {
            inputSteps_[count++] = physical;
        }
    }
    if (now - lastInputAt_ < kInputInterval) return;
    const std::uint32_t buttons = count != 0 ? inputSteps_[0] : sentButtons_;
    char line[128];
    std::snprintf(line, sizeof(line), "INPUT %X %u %u %u %u %u %u %u %u %u %u %u %u\n",
                  static_cast<unsigned>(buttons), raw.lx, raw.ly, raw.rx, raw.ry, l2, r2,
                  tuned.lx, tuned.ly, tuned.rx, tuned.ry, tuned.l2, tuned.r2);
    if (lastInputLine_ != line) {
        if (outgoing_.push(line, OutgoingQueue::Kind::Input) == 0) return;
        lastInputLine_ = line;
        lastInputAt_ = now;
    }
    sentButtons_ = buttons;
    if (count != 0) {
        std::copy(inputSteps_.begin() + 1, inputSteps_.begin() + count, inputSteps_.begin());
        --count;
    }
}

void MappingRuntime::silence(dualsense::DualSenseInputState& state) {
    gated_ = false;
    physical_.reset();
    releaseTrayKeys();
    engine_.releaseAll();
    publishMotion({});
    if (neutralized()) neutralize(state);
    else if (replacesRearMap() || engine_.hidesStick()) engine_.compose(state);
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

void MappingRuntime::repeatKey(std::uint16_t code) {
    dispatcher_.submit({OutputEvent::Type::Key, code, true, 0, 0, true});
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
