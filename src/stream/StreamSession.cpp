#include "stream/StreamSession.h"

#include <algorithm>
#include <utility>

namespace asb::stream {

namespace rear = platform::rear;
using controller::ControllerType;

std::vector<PadInfo> viGEmXboxPads(const std::vector<platform::XusbDevice>& devices) {
    std::vector<PadInfo> pads;
    for (const auto& device : devices) {
        if (device.chain.empty() ||
            platform::classifyPad(device.chain) != platform::PadOrigin::ViGEm) continue;
        auto id = device.chain.front().instanceId;
        std::wstring upper = id;
        for (auto& c : upper) {
            if (c >= L'a' && c <= L'z') c = static_cast<wchar_t>(c - L'a' + L'A');
        }
        if (upper.find(L"VID_045E&PID_028E") == std::wstring::npos) continue;
        // Windows adds the HID device a moment later; hiding without it is not enough.
        if (std::none_of(device.subtree.begin(), device.subtree.end(), [](const std::wstring& node) {
                return node.starts_with(L"HID\\");
            })) continue;
        pads.push_back({device.path, std::move(id), device.subtree});
    }
    return pads;
}

dualsense::DualSenseInputState mapStreamPad(const platform::XInputSnapshot& snapshot) noexcept {
    namespace button = dualsense::button;
    constexpr std::uint16_t kGuide = 0x0400;
    auto state = platform::mapXInputState(snapshot);
    if ((snapshot.buttons & platform::xinputButton::kBack) != 0) {
        state.buttons = static_cast<std::uint16_t>(
            (state.buttons & ~button::kTouchpadClick) | button::kCreate);
    }
    if ((snapshot.buttons & kGuide) != 0) {
        state.buttons = static_cast<std::uint16_t>(state.buttons | button::kPs);
    }
    return state;
}

StreamSession::StreamSession(Dependencies dependencies, Settings settings)
    : deps_(std::move(dependencies)), settings_(std::move(settings)),
      type_(streamType(settings_.type)),
      modeButton_(settings_.modeButton ? rear::kRearButtonMasks[*settings_.modeButton]
                                       : std::uint8_t{0}) {}

StreamSession::~StreamSession() { stop(); }

void StreamSession::logReport(const VisibilityReport& report) {
    for (const auto& line : report.describe()) deps_.log(line);
}

bool StreamSession::start(std::string& error) {
    const auto pads = deps_.pads.list();
    const auto chosen = std::find_if(pads.begin(), pads.end(), [this](const PadInfo& pad) {
        return pad.instanceId == settings_.pad;
    });
    if (chosen == pads.end()) {
        error = "The stream's controller is gone.";
        return false;
    }
    for (const auto& pad : pads) {
        if (pad.instanceId != settings_.pad) others_.push_back(pad.instanceId);
    }
    // Opened before it is hidden, so that it stays usable if hiding goes wrong.
    pad_ = deps_.pads.open(*chosen);
    if (!pad_) {
        error = "The stream's controller could not be opened.";
        return false;
    }

    std::string hideError;
    if (!deps_.hiding.hide(chosen->nodes, hideError)) {
        expose("HidHide could not hide it: " + hideError);
        return true;
    }
    hidden_ = true;
    const auto report = deps_.check(*chosen);
    logReport(report);
    if (!report.hidden()) {
        expose("the check after hiding did not find it hidden.");
        return true;
    }
    if (!createController(type_, error)) {
        stop();
        return false;
    }
    return true;
}

// Never a second controller beside one that games can see.
void StreamSession::expose(std::string reason) {
    exposure_ = std::move(reason);
    deps_.log("The stream controller is NOT hidden, so no virtual controller is added: " +
              exposure_ + " Menus, mouse mode and the keyboard still work.");
    std::string error;
    if (plugged_ && !removeController(error)) deps_.log("Warning: " + error);
    if (hidden_ && !deps_.hiding.restore(error)) {
        deps_.log("Warning: HidHide was not restored: " + error);
    }
    hidden_ = false;
}

bool StreamSession::createController(ControllerType type, std::string& error) {
    // Runs on libVIIPER's thread.
    const auto handler = [this](const dualsense::DualSenseFeedback& feedback) {
        if (feedback.kind != dualsense::FeedbackKind::HidOutput) return;
        game_.store((static_cast<std::uint32_t>(feedback.rumbleLeft) << 8) |
                    feedback.rumbleRight);
    };
    if (!deps_.gamepad.open(type, handler, deps_.stopRequested, error)) return false;
    plugged_ = true;
    type_ = type;
    sent_.reset();
    return true;
}

bool StreamSession::removeController(std::string& error) {
    neutralize();
    plugged_ = false;
    game_.store(0);
    return deps_.gamepad.closeAndConfirm(error);
}

void StreamSession::neutralize() {
    if (!plugged_) return;
    std::string ignored;
    (void)deps_.gamepad.updateInput({}, ignored);
    sent_ = dualsense::DualSenseInputState{};
}

StreamSession::SwitchResult StreamSession::requestType(ControllerType type) {
    const auto wanted = streamType(type);
    if (wanted == type_) return SwitchResult::Switched;
    if (!plugged_) {
        type_ = wanted;
        return SwitchResult::Switched;
    }
    if (mapping_) mapping_->releaseAll();
    const auto previous = type_;
    std::string error;
    if (!removeController(error)) {
        deps_.log("The virtual controller could not be removed: " + error);
        return SwitchResult::Failed;
    }
    if (createController(wanted, error)) {
        pulse_.start(1, Clock::now());
        return SwitchResult::Switched;
    }
    deps_.log("Controller type change failed: " + error);
    std::string ignored;
    (void)deps_.gamepad.closeAndConfirm(ignored);
    return createController(previous, error) ? SwitchResult::Reverted : SwitchResult::Failed;
}

bool StreamSession::takeSaveRequest() noexcept { return std::exchange(saveRequested_, false); }

void StreamSession::setMapping(mapping::MappingRuntime* mapping) { mapping_ = mapping; }

void StreamSession::lost() {
    pad_.reset();
    motors_ = 0;
    deck_.reset();
    modeButton_.reset();
    if (mapping_) {
        mapping_->releaseAll();
        mapping_->setControllerPresent(false);
    }
    neutralize();
    deps_.log("The stream controller disconnected.");
}

void StreamSession::reconnect(Clock::time_point now) {
    if (now - scannedAt_ < kScanInterval) return;
    scannedAt_ = now;
    for (const auto& candidate : deps_.pads.list()) {
        if (std::find(others_.begin(), others_.end(), candidate.instanceId) != others_.end()) {
            continue;
        }
        auto pad = deps_.pads.open(candidate);
        if (!pad) continue;
        if (hidden_) {
            std::string error;
            if (!deps_.hiding.refresh(candidate.nodes, error)) {
                expose("HidHide could not hide the reconnected controller: " + error);
            } else {
                const auto report = deps_.check(candidate);
                logReport(report);
                if (!report.hidden()) expose("the reconnected controller was not found hidden.");
            }
        }
        pad_ = std::move(pad);
        if (mapping_) mapping_->setControllerPresent(true);
        deps_.log("The stream controller is back.");
        return;
    }
}

bool StreamSession::step(Clock::time_point now, std::string& error) {
    if (stopped_) return false;
    if (mapping_) mapping_->poll(now);
    if (!pad_) {
        reconnect(now);
        neutralize();
    } else {
        platform::XInputSnapshot snapshot;
        if (pad_->read(snapshot)) forward(snapshot, now);
        else lost();
    }
    if (!forwardError_.empty() || (plugged_ && !deps_.gamepad.connected())) {
        error = forwardError_.empty() ? "The virtual controller disconnected." : forwardError_;
        return false;
    }
    rumble(now);
    return true;
}

void StreamSession::forward(const platform::XInputSnapshot& snapshot, Clock::time_point now) {
    auto state = mapStreamPad(snapshot);
    const auto held = deck_.apply(state, now);

    platform::PhysicalRawButtons raw;
    raw.rear = held;
    raw.physical = state.buttons;
    raw.dpad = state.dpad;
    raw.l2 = state.l2;
    raw.r2 = state.r2;
    raw.valid = true;
    auto mapped = held;
    if (settings_.modeButton) {
        mapped = static_cast<std::uint8_t>(mapped & ~rear::kRearButtonMasks[*settings_.modeButton]);
    }
    rear::applyRearButtons(mapped, settings_.rearBindings, state);
    raw.mapped = static_cast<std::uint16_t>(state.buttons & ~raw.physical);

    if (mapping_) {
        mapping_->restorePhysical(state, raw);
        mapping_->gate(state, raw, now);
    }
    if (settings_.modeButton) {
        // As in the APEX session: capture and profiles take the button over.
        bool captured = false;
        if (mapping_) {
            if (mapping_->takeCaptureChange() || mapping_->captured()) modeButton_.reset();
            captured = mapping_->captured();
        }
        if (!captured) {
            const bool replaced = mapping_ && mapping_->replacesRearMap();
            const auto events = modeButton_.apply(
                state, raw,
                replaced ? rear::RearAction{} : settings_.rearBindings[*settings_.modeButton], now);
            if (events.tapped && mapping_) mapping_->modeTap(now);
            if (events.requested) (void)requestType(*events.requested);
            if (events.saveRequested) saveRequested_ = true;
        }
    }
    if (mapping_) {
        if (mapping_->takeProfileChange()) modeButton_.forgetAction();
        mapping_->process(state, raw, settings_.rearBindings, now);
        if (const auto pulses = mapping_->takeMousePulse()) pulse_.start(pulses, now);
        if (mapping_->takeStopPulse()) pulse_.start(2, now);
        const auto type = mapping_->takeTypeRequest();
        if (type.requested) (void)requestType(*type.requested);
        if (type.saveRequested) saveRequested_ = true;
    }

    if (!plugged_ || (sent_ && *sent_ == state && now - sentAt_ < kKeepAlive)) return;
    if (!deps_.gamepad.updateInput(state, forwardError_)) {
        if (forwardError_.empty()) forwardError_ = "The virtual controller refused input.";
        return;
    }
    sent_ = state;
    sentAt_ = now;
}

void StreamSession::rumble(Clock::time_point now) {
    const auto game = game_.load();
    const auto scale = [this](std::uint32_t value) {
        return (std::min)(value * settings_.vibrationPercent / 100U, 255U);
    };
    auto motors = (scale(game >> 8) << 8) | scale(game & 0xFFU);
    if (pulse_.on(now)) motors = (150U << 8) | 150U;
    if (!pad_ || motors == motors_) return;
    motors_ = motors;
    (void)pad_->rumble(static_cast<std::uint8_t>(motors >> 8),
                       static_cast<std::uint8_t>(motors & 0xFFU));
}

void StreamSession::stop() {
    if (stopped_) return;
    stopped_ = true;
    if (mapping_) mapping_->releaseAll();
    if (pad_) (void)pad_->rumble(0, 0);
    std::string error;
    if (plugged_ && !removeController(error)) deps_.log("Warning: " + error);
    if (hidden_ && !deps_.hiding.restore(error)) {
        deps_.log("Warning: HidHide was not restored: " + error);
    }
    hidden_ = false;
    pad_.reset();
}

} // namespace asb::stream
