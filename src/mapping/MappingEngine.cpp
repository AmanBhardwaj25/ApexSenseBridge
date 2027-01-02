#include "mapping/MappingEngine.h"

#include "mapping/Tuning.h"

#include <algorithm>
#include <bit>
#include <cmath>

namespace asb::mapping {
namespace {

namespace button = dualsense::button;

// Button bit of each standard source; zero marks the D-pad.
constexpr std::array<std::uint16_t, kStandardSourceCount> kButtonBits{
    button::kCross, button::kCircle, button::kSquare, button::kTriangle, button::kL1,
    button::kR1, button::kL2, button::kR2, button::kL3, button::kR3, button::kCreate,
    button::kOptions, button::kPs, button::kTouchpadClick, 0, 0, 0, 0};

constexpr bool isTrigger(std::size_t index) noexcept {
    return index == source::kL2 || index == source::kR2;
}

constexpr std::chrono::milliseconds ms(std::uint32_t value) noexcept {
    return std::chrono::milliseconds(value);
}

constexpr std::uint32_t kBackSources = sourceBit(source::kM1) | sourceBit(source::kM1 + 1) |
                                       sourceBit(source::kM1 + 2) | sourceBit(source::kM1 + 3);

constexpr bool mixesBackAndOther(std::uint32_t members) noexcept {
    return (members & kBackSources) != 0 && (members & ~kBackSources) != 0;
}

// A direction of a stick as keys: pressed past the first, let go below the second.
constexpr double kStickKeyPress = 0.45;
constexpr double kStickKeyRelease = 0.35;
// Up, down, left, right.
constexpr std::array<std::uint16_t, 4> kWasdKeys{0x57, 0x53, 0x41, 0x44};
constexpr std::array<std::uint16_t, 4> kArrowKeys{0x26, 0x28, 0x25, 0x27};

// One stick after its layout's shaping, at most full travel.
void shaped(const MouseStick& stick, std::uint8_t rawX, std::uint8_t rawY,
            double& x, double& y) noexcept {
    const auto unit = [](std::uint8_t value) {
        const int offset = static_cast<int>(value) - 128;
        return offset >= 0 ? offset / 127.0 : offset / 128.0;
    };
    x = unit(rawX);
    y = unit(rawY);
    shapeStick(stick.shape, x, y);
    const double travel = std::hypot(x, y);
    if (travel > 1.0) {
        x /= travel;
        y /= travel;
    }
}

} // namespace

void MappingEngine::setProfile(std::shared_ptr<const Profile> profile, bool resume) {
    const std::uint32_t oldManaged = profile_ && !stopped_ ? profile_->managed : 0;
    releaseAll();
    if (profile && resume) stopped_ = false;
    profile_ = std::move(profile);
    controls_.assign(profile_ ? profile_->controls.size() : 0, ControlState{});
    findBackShortcuts();
    blocked_ = stopped_ ? 0
        : (blocked_ | (lastDown_ & (oldManaged | (profile_ ? profile_->managed : 0))));
    previous_ = lastDown_ & ~blocked_;
}

void MappingEngine::releaseAll() {
    // First, so that Esc precedes Alt going up whoever else holds Alt.
    endSwitcher();
    closeMenu();
    menuRequest_.reset();
    applied_.reset();
    for (unsigned side = 0; side < 2; ++side) setStickKeys(side, 0);
    for (std::size_t i = controls_.size(); i-- > 0;) {
        for (std::size_t a = kActivatorCount; a-- > 0;) disengage(i, a);
        controls_[i] = ControlState{};
    }
    pending_ = consumed_ = 0;
    if (profile_ && !stopped_) blocked_ |= lastDown_ & profile_->managed;
    previous_ = lastDown_ & ~blocked_;
}

void MappingEngine::stop() {
    if (stopped_) return;
    releaseAll();
    stopped_ = true;
    blocked_ = 0;
    // Plain input passes at once, sticks included.
    hidden_ = 0;
    latch_ = {};
    previous_ = lastDown_;
    ++emergencyStops_;
}

void MappingEngine::resume() {
    if (!stopped_) return;
    stopped_ = false;
    blocked_ = profile_ ? lastDown_ & profile_->managed : 0;
    previous_ = lastDown_ & ~blocked_;
}

void MappingEngine::step(std::uint32_t down, Clock::time_point now, const Sticks& sticks) {
    lastDown_ = down;
    blocked_ &= down;
    sticks_ = sticks;
    openerHeld_ &= down;
    if (!menuOpen()) hidden_ &= down;
    releaseLatches();
    if (applied_ && (down & appliedBy_) == 0) releaseApplied(now);

    const bool comboHeld = (down & kEmergencyStopSources) == kEmergencyStopSources;
    if (comboHeld && !stopHeld_) {
        stopSince_ = now;
        stopFired_ = false;
    }
    stopHeld_ = comboHeld;
    if (comboHeld && !stopFired_ && !stopped_ && profile_ &&
        now - stopSince_ >= kEmergencyStopHold) {
        stopFired_ = true;
        stop();
    }

    if (stopped_ || !profile_) {
        previous_ = down & ~blocked_;
        return;
    }

    claimButtons();
    const std::uint32_t current = down & ~blocked_;
    const std::uint32_t pressed = current & ~previous_;
    const std::uint32_t released = previous_ & ~current;
    previous_ = current;

    // Timers that ran out before these events.
    for (std::size_t i = 0; i < controls_.size(); ++i) update(i, now);

    releasing_ = released;
    for (auto rest = released; rest != 0; rest &= rest - 1) {
        releaseSource(static_cast<unsigned>(std::countr_zero(rest)), now);
    }
    releasing_ = 0;
    // Another button while PS is down: it is a PS chord, not a double tap.
    if ((pressed & ~sourceBit(source::kPS)) != 0) holdThroughPs(now, true);
    for (auto rest = pressed; rest != 0; rest &= rest - 1) {
        const auto source = static_cast<unsigned>(std::countr_zero(rest));
        // Its own mapping arrives by modeTap().
        if (sourceBit(source) == profile_->modeBit) continue;
        backAtPress_[source] = current & kBackSources;
        if (couldShortcut(source, current, pressed)) {
            pending_ |= sourceBit(source);
            pendingSince_[source] = now;
        } else {
            press(source, now, now);
        }
    }

    resolveShortcuts(now, false);
    for (auto rest = pending_; rest != 0; rest &= rest - 1) {
        const auto source = static_cast<unsigned>(std::countr_zero(rest));
        if (now - pendingSince_[source] > ms(profile_->timing.shortcutMs)) {
            commitPending(source, now);
        }
    }
    // A back button was let go or acted on its own: nothing left to wait for.
    for (auto rest = pending_ & backPartners_; rest != 0; rest &= rest - 1) {
        const auto source = static_cast<unsigned>(std::countr_zero(rest));
        if (!couldShortcut(source, current, 0)) commitPending(source, now);
    }

    for (std::size_t i = 0; i < controls_.size(); ++i) update(i, now);
    if (menuRequest_) {
        const auto request = *menuRequest_;
        menuRequest_.reset();
        openMenu(request);
    }
    updateMenu(now);
    updateSwitcher(now);
    evaluate(now);
    updateStickKeys(now);
}

MotionInput MappingEngine::motion() const noexcept {
    MotionInput result;
    if (stopped_ || !profile_) return result;
    for (unsigned side = 0; side < 2; ++side) {
        const auto& stick = profile_->mouseSticks[side];
        if ((stick.role != StickRole::Pointer && stick.role != StickRole::Scroll) ||
            stickHidden(side == 1)) {
            continue;
        }
        double x = 0, y = 0;
        shaped(stick, side == 0 ? sticks_.lx : sticks_.rx, side == 0 ? sticks_.ly : sticks_.ry,
               x, y);
        if (x == 0 && y == 0) continue;
        result.sticks[side] = {stick.role, static_cast<float>(x), static_cast<float>(y),
                               static_cast<std::uint8_t>(stick.speed),
                               static_cast<std::uint8_t>(stick.accel)};
    }
    result.slow = slow_ != 0;
    return result;
}

void MappingEngine::updateStickKeys(Clock::time_point now) {
    for (unsigned side = 0; side < 2; ++side) {
        const auto& stick = profile_->mouseSticks[side];
        unsigned wanted = 0;
        if ((stick.role == StickRole::Wasd || stick.role == StickRole::Arrows) &&
            !stickHidden(side == 1)) {
            double x = 0, y = 0;
            shaped(stick, side == 0 ? sticks_.lx : sticks_.rx,
                   side == 0 ? sticks_.ly : sticks_.ry, x, y);
            const std::array<double, 4> travel{-y, y, -x, x};
            for (unsigned i = 0; i < travel.size(); ++i) {
                const bool held = (stickKeys_[side] & (1U << i)) != 0;
                if (travel[i] >= (held ? kStickKeyRelease : kStickKeyPress)) wanted |= 1U << i;
            }
            stickKeyRoles_[side] = stick.role;
        }
        const unsigned before = stickKeys_[side];
        setStickKeys(side, wanted);
        // Only layouts have these roles. wasd is for games: no repeat.
        if (stick.role != StickRole::Arrows) continue;
        for (unsigned i = 0; i < kArrowKeys.size(); ++i) {
            if ((wanted & (1U << i)) == 0) continue;
            auto& at = repeatAt_[side][i];
            if ((before & (1U << i)) == 0) {
                at = now + kKeyRepeatDelay;
            } else if (now >= at) {
                sink_.repeatKey(kArrowKeys[i]);
                // No burst after a gap between reports.
                at = std::max(at + kKeyRepeat, now + kKeyRepeat / 2);
            }
        }
    }
}

void MappingEngine::setStickKeys(unsigned side, unsigned directions) {
    const auto changed = directions ^ stickKeys_[side];
    if (changed == 0) return;
    const auto& keys = stickKeyRoles_[side] == StickRole::Wasd ? kWasdKeys : kArrowKeys;
    // Releases first.
    for (unsigned i = 0; i < keys.size(); ++i) {
        if ((changed & stickKeys_[side] & (1U << i)) != 0) pressKey(keys[i], false);
    }
    for (unsigned i = 0; i < keys.size(); ++i) {
        if ((changed & directions & (1U << i)) != 0) pressKey(keys[i], true);
    }
    stickKeys_[side] = static_cast<std::uint8_t>(directions);
}

// A press waits only for shortcuts it can still complete: one with the mode
// button needs that button down already, and another button needs every back
// button down and still usable.
bool MappingEngine::couldShortcut(unsigned source, std::uint32_t down,
                                  std::uint32_t pressed) const noexcept {
    const auto bit = sourceBit(source);
    if ((profile_->shortcutMembers & bit) == 0) return false;
    const auto mode = profile_->modeBit;
    for (std::size_t i = kSourceCount; i < profile_->entryBase; ++i) {
        const auto members = profile_->controls[i].members;
        if ((members & bit) == 0 || ((members & mode) != 0 && (down & mode) == 0)) continue;
        const auto backs = members & kBackSources & ~mode;
        if ((bit & kBackSources) == 0 && backs != 0) {
            const auto others = members & ~kBackSources & down & ~bit;
            if ((down & backs) != backs || (backs & ~(freeBack_ | pending_ | pressed)) != 0 ||
                (others & ~(pending_ | pressed)) != 0 ||
                !backsCameFirst(members, others & pending_)) {
                continue;
            }
        }
        return true;
    }
    return false;
}

bool MappingEngine::backsCameFirst(std::uint32_t members, std::uint32_t set) const noexcept {
    const auto backs = members & kBackSources & ~profile_->modeBit;
    for (auto rest = members & set & ~kBackSources; rest != 0; rest &= rest - 1) {
        if ((backs & ~backAtPress_[static_cast<unsigned>(std::countr_zero(rest))]) != 0) {
            return false;
        }
    }
    return true;
}

void MappingEngine::findBackShortcuts() noexcept {
    freeBack_ = backPartners_ = 0;
    if (!profile_) return;
    for (std::size_t i = kSourceCount; i < profile_->entryBase; ++i) {
        const auto members = profile_->controls[i].members;
        if (!mixesBackAndOther(members)) continue;
        const auto backs = members & kBackSources & ~profile_->modeBit;
        if (backs == 0) continue;
        backPartners_ |= members & ~kBackSources;
        for (auto rest = backs; rest != 0; rest &= rest - 1) {
            const auto source = static_cast<unsigned>(std::countr_zero(rest));
            bool mapped = false;
            for (const auto& binding : profile_->controls[source].bindings) {
                mapped = mapped || (binding.present && binding.action.kind != ActionKind::None);
            }
            if (!mapped) freeBack_ |= sourceBit(source);
        }
    }
}

void MappingEngine::setOverlay(bool on) {
    overlay_ = on;
    if (on) return;
    menuRequest_.reset();
    endSwitcher();
    closeMenu();
    releaseApplied(Clock::time_point{});
}

void MappingEngine::releaseLatches() noexcept {
    for (unsigned side = 0; side < 2; ++side) {
        if (latch_[side] > 0 && stickTravel(sticks_, side == 1) < latch_[side]) latch_[side] = 0;
    }
}

void MappingEngine::openMenu(const MenuRequest& request) {
    const auto& binding = profile_->controls[request.control].bindings[request.activator];
    const auto& menu = profile_->menus[binding.action.code];
    if (menu_.menu()) {
        // Triggering an open menu again closes it; another one is ignored.
        if (menu_.menu() == &menu && !menu_.held()) closeMenu();
        return;
    }
    if (!overlay_ || switcher_.busy()) return;
    opener_ = request;
    const auto members = profile_->controls[request.control].members;
    openerHeld_ = members & lastDown_;
    hidden_ |= members | sourceBit(menu.apply) | sourceBit(menu.back);
    menuPrevious_ = lastDown_;
    menu_.open(menu, request.held && !menu.toggle, sticks_);
    sink_.menu("OPEN " + menu.id + ' ' +
               std::to_string(menu.revision != 0 ? menu.revision : profile_->revision));
    claimButtons();
}

void MappingEngine::claimButtons() {
    if (const auto* menu = menu_.menu()) {
        claim(sourceBit(menu->apply) | sourceBit(menu->back));
    } else if (switcher_.picking()) {
        claim(sourceBit(source::kCircle) | (0x0FU << source::kDpadUp));
    }
}

void MappingEngine::claim(std::uint32_t buttons) {
    const auto claimed = buttons & lastDown_ & ~openerHeld_ & ~blocked_;
    if (claimed == 0) return;
    // Held already: let go without firing anything.
    for (std::size_t i = 0; i < profile_->entryBase; ++i) {
        if ((profile_->controls[i].members & claimed) == 0) continue;
        auto& state = controls_[i];
        state.down = state.decided = state.waiting = false;
        state.count = 0;
        for (auto& binding : state.bindings) binding.held = binding.tapping = false;
    }
    blocked_ |= claimed;
    previous_ &= ~claimed;
    pending_ &= ~claimed;
    consumed_ &= ~claimed;
}

void MappingEngine::updateMenu(Clock::time_point now) {
    const auto* menu = menu_.menu();
    if (!menu) return;
    const auto pressed = lastDown_ & ~menuPrevious_;
    menuPrevious_ = lastDown_;
    const bool released = menu_.held() &&
        !controls_[opener_.control].bindings[opener_.activator].held;
    menuEvents_.clear();
    menu_.update(sticks_, (pressed & sourceBit(menu->apply)) != 0,
                 (pressed & sourceBit(menu->back)) != 0, released, now, menuEvents_);
    for (const auto& event : menuEvents_) {
        const auto place = std::to_string(event.item) + ' ' + std::to_string(event.subitem);
        switch (event.type) {
        case MenuEvent::Type::At:
            sink_.menu("AT " + place);
            break;
        case MenuEvent::Type::Sub:
            sink_.menu("SUB " + std::to_string(event.item));
            break;
        case MenuEvent::Type::Fire:
            sink_.menu("FIRED " + place);
            if (event.held) appliedBy_ = sourceBit(menu->apply);
            fireEntry(event.control, event.held, now);
            break;
        case MenuEvent::Type::Close:
            menuClosed(*menu);
            break;
        }
    }
}

void MappingEngine::closeMenu() {
    const auto* menu = menu_.menu();
    if (!menu) return;
    menu_.close();
    menuClosed(*menu);
}

void MappingEngine::latchStick(bool right, double travel) noexcept {
    latch_[right ? 1 : 0] = travel;
    releaseLatches();
}

void MappingEngine::updateSwitcher(Clock::time_point now) {
    if (switcherRequest_) {
        const auto request = *switcherRequest_;
        switcherRequest_.reset();
        if (!menuOpen() && !switcher_.busy()) {
            opener_ = request;
            openerHeld_ = profile_->controls[request.control].members & lastDown_;
            switcher_.press(controls_[request.control].pressedAt);
        }
    }
    const auto pressed = lastDown_ & ~switcherPrevious_;
    switcherPrevious_ = lastDown_;
    const bool wasPicking = switcher_.picking();
    const bool released = switcher_.busy() &&
        !controls_[opener_.control].bindings[opener_.activator].held;
    switcher_.update(sticks_,
                     static_cast<std::uint8_t>((lastDown_ >> source::kDpadUp) & 0x0F),
                     released, (pressed & sourceBit(source::kCircle)) != 0,
                     ms(profile_->timing.longMs), now, switcherKeys_);
    sendSwitcherKeys();
    if (!wasPicking && switcher_.picking()) claimButtons();
    if (wasPicking && !switcher_.picking()) latchStick(true, kSwitcherRearm);
}

void MappingEngine::endSwitcher() {
    switcherRequest_.reset();
    const bool wasPicking = switcher_.picking();
    switcher_.end(switcherKeys_);
    sendSwitcherKeys();
    if (wasPicking) latchStick(true, kSwitcherRearm);
}

void MappingEngine::sendSwitcherKeys() {
    for (const auto& key : switcherKeys_) pressKey(key.code, key.down);
    switcherKeys_.clear();
}

// One count for every holder of a key, so the last one releases it.
void MappingEngine::pressKey(std::uint16_t code, bool down) {
    if (down) {
        if (keys_[code]++ == 0) sink_.key(code, true);
    } else if (--keys_[code] == 0) {
        sink_.key(code, false);
    }
}

void MappingEngine::menuClosed(const Menu& menu) {
    latchStick(menu.rightStick, (menu.zone - kZoneHysteresisPercent) / 100.0);
    hidden_ &= lastDown_;
    sink_.menu("CLOSE");
}

void MappingEngine::fireEntry(std::size_t control, bool held, Clock::time_point now) {
    releaseApplied(now);
    trigger(control, Activator::Single, held, now);
    if (held) applied_ = control;
}

// Apply was let go, or its menu was taken away.
void MappingEngine::releaseApplied(Clock::time_point now) {
    if (!applied_) return;
    auto& state = controls_[*applied_].bindings[static_cast<std::size_t>(Activator::Single)];
    applied_.reset();
    if (!state.held) return;
    state.held = false;
    if (state.shown || now == Clock::time_point{}) return;
    state.tapping = true;
    state.tapUntil = now + kShortTap;
    state.since = now;
}

void MappingEngine::commitPending(unsigned source, Clock::time_point now) {
    pending_ &= ~sourceBit(source);
    press(source, pendingSince_[source], now);
}

void MappingEngine::releaseSource(unsigned source, Clock::time_point now) {
    const auto bit = sourceBit(source);
    // A quick shortcut can end before its window does.
    if ((pending_ & bit) != 0 || ((freeBack_ & bit) != 0 && (pending_ & backPartners_) != 0)) {
        resolveShortcuts(now, true);
    }
    if ((consumed_ & bit) != 0) {
        consumed_ &= ~bit;
        for (std::size_t i = kSourceCount; i < profile_->entryBase; ++i) {
            if ((profile_->controls[i].members & bit) != 0 && controls_[i].down) release(i, now);
        }
        return;
    }
    if ((pending_ & bit) != 0) {
        commitPending(source, now);
        update(source, now);
    }
    release(source, now);
}

// The longest complete shortcut wins. Without force, it waits while a longer
// one that contains it can still be completed.
void MappingEngine::resolveShortcuts(Clock::time_point now, bool force) {
    const auto window = ms(profile_->timing.shortcutMs);
    const auto mode = profile_->modeBit;
    for (;;) {
        // A held mode button counts for any length of time, and so does a free
        // back button in a shortcut with other buttons.
        const auto readyFor = [&](std::uint32_t members) {
            auto ready = pending_ | (previous_ & mode);
            if (mixesBackAndOther(members)) ready |= (previous_ | releasing_) & freeBack_;
            return ready;
        };
        std::size_t best = 0;
        Clock::time_point bestFirst{}, bestLast{};
        for (std::size_t i = kSourceCount; i < profile_->entryBase; ++i) {
            const auto members = profile_->controls[i].members;
            if ((readyFor(members) & members) != members) continue;
            if (!backsCameFirst(members, members)) continue;
            const auto anyTime = mode | (mixesBackAndOther(members) ? freeBack_ : 0U);
            auto first = Clock::time_point::max();
            auto last = Clock::time_point::min();
            for (auto rest = members & ~anyTime; rest != 0; rest &= rest - 1) {
                const auto at = pendingSince_[static_cast<unsigned>(std::countr_zero(rest))];
                if (at < first) first = at;
                if (at > last) last = at;
            }
            if (last - first > window) continue;
            if (best != 0 &&
                std::popcount(members) <= std::popcount(profile_->controls[best].members)) {
                continue;
            }
            best = i;
            bestFirst = first;
            bestLast = last;
        }
        if (best == 0) return;
        const auto members = profile_->controls[best].members;
        if (!force && now - bestFirst <= window) {
            for (std::size_t i = kSourceCount; i < profile_->entryBase; ++i) {
                const auto longer = profile_->controls[i].members;
                if (longer != members && (longer & members) == members &&
                    ((longer & mode) == 0 || (previous_ & mode) != 0) &&
                    ((longer & ~members) & (previous_ | blocked_) & ~readyFor(longer)) == 0 &&
                    backsCameFirst(longer, pending_)) {
                    return;
                }
            }
        }
        pending_ &= ~members;
        consumed_ |= members;
        if ((members & mode) != 0) modeUsed_ = true;
        // A multi-press already counting on a member is dropped.
        for (auto rest = members; rest != 0; rest &= rest - 1) {
            auto& member = controls_[static_cast<unsigned>(std::countr_zero(rest))];
            member.count = 0;
            member.waiting = false;
        }
        press(best, bestLast, now);
    }
}

void MappingEngine::press(std::size_t index, Clock::time_point pressedAt, Clock::time_point now) {
    const auto& control = profile_->controls[index];
    auto& state = controls_[index];
    state.down = true;
    state.pressedAt = pressedAt;
    if (control.has(Activator::Start)) {
        trigger(index, Activator::Start, control.binding(Activator::Start).hold, now);
    }
    if (!control.timed()) {
        if (control.has(Activator::Single)) trigger(index, Activator::Single, true, now);
        return;
    }
    ++state.count;
    state.decided = false;
    state.waiting = false;
    const unsigned highest = control.has(Activator::Triple) ? 3
        : control.has(Activator::Double) ? 2 : 1;
    if (highest > 1 && state.count >= highest) decide(index, state.count, true, now);
}

void MappingEngine::release(std::size_t index, Clock::time_point now) {
    const auto& control = profile_->controls[index];
    auto& state = controls_[index];
    if (!state.down) return;
    state.down = false;
    for (auto& binding : state.bindings) {
        if (!binding.held) continue;
        binding.held = false;
        // Pressed and released within one step: still show it.
        if (!binding.shown) {
            binding.tapping = true;
            binding.tapUntil = now + kShortTap;
            binding.since = now;
        }
    }
    if (control.has(Activator::Release)) trigger(index, Activator::Release, false, now);
    if (!control.timed()) return;
    if (state.decided) {
        state.count = 0;
        return;
    }
    const bool longOnly = !control.has(Activator::Double) && !control.has(Activator::Triple);
    if (state.count == 1 && control.has(Activator::Long) &&
        now - state.pressedAt >= ms(profile_->timing.longMs)) {
        trigger(index, Activator::Long, false, now);
        state.count = 0;
    } else if (longOnly) {
        decide(index, 1, false, now);
        state.count = 0;
    } else {
        state.waiting = true;
        state.deadline = now + ms(profile_->timing.multiMs);
    }
}

void MappingEngine::holdThroughPs(Clock::time_point now, bool force) {
    const auto& control = profile_->controls[source::kPS];
    auto& state = controls_[source::kPS];
    // Only PS as its normal function: a mapped single still decides on release.
    if (!state.down || state.decided || state.count != 1 || control.has(Activator::Long) ||
        !control.binding(Activator::Single).implicit || !control.timed()) {
        return;
    }
    if (force || now - state.pressedAt >= ms(profile_->timing.multiMs)) {
        decide(source::kPS, 1, true, now);
    }
}

void MappingEngine::update(std::size_t index, Clock::time_point now) {
    const auto& control = profile_->controls[index];
    auto& state = controls_[index];
    if (state.down) {
        if (index == source::kPS) holdThroughPs(now, false);
        if (!state.decided && state.count == 1 && control.has(Activator::Long) &&
            now - state.pressedAt >= ms(profile_->timing.longMs)) {
            state.decided = true;
            trigger(index, Activator::Long, true, now);
        }
        return;
    }
    if (!state.waiting || now < state.deadline) return;
    // A press still inside its shortcut window counts if it came in time.
    if (index < kSourceCount && (pending_ & sourceBit(index)) != 0 &&
        pendingSince_[index] < state.deadline) {
        return;
    }
    state.waiting = false;
    decide(index, state.count, false, now);
    state.count = 0;
}

void MappingEngine::decide(std::size_t index, unsigned count, bool held, Clock::time_point now) {
    const auto& control = profile_->controls[index];
    auto activator = count >= 3 ? Activator::Triple
        : count == 2 ? Activator::Double : Activator::Single;
    if (!control.has(activator)) activator = Activator::Single;
    controls_[index].decided = true;
    if (control.has(activator)) trigger(index, activator, held, now);
}

void MappingEngine::trigger(std::size_t index, Activator activator, bool held,
                            Clock::time_point now) {
    const auto a = static_cast<std::size_t>(activator);
    const auto& binding = profile_->controls[index].bindings[a];
    auto& state = controls_[index].bindings[a];
    // An opening button's normal function stays hidden with its menu.
    if (binding.implicit && (hidden_ & profile_->controls[index].members) != 0) return;
    if (!binding.implicit) ++actionsFired_;
    if (binding.action.kind == ActionKind::None) return;
    if (binding.action.kind == ActionKind::Run) {
        const auto revision = profile_->controls[index].revision;
        sink_.run(binding.action.runId, revision != 0 ? revision : profile_->revision);
        return;
    }
    if (binding.action.kind == ActionKind::MouseMode) {
        sink_.toggleMouseMode();
        return;
    }
    if (binding.action.kind == ActionKind::Type) {
        sink_.type(binding.action.code);
        return;
    }
    // A menu and the switcher are never open together: the first one wins.
    if (binding.action.kind == ActionKind::Menu) {
        state.held = held;
        if (!menuRequest_ && !switcherRequest_) menuRequest_ = MenuRequest{index, a, held};
        return;
    }
    if (binding.action.kind == ActionKind::Switcher) {
        state.held = held;
        if (!menuRequest_ && !switcherRequest_) switcherRequest_ = MenuRequest{index, a, held};
        return;
    }
    if (binding.toggle) {
        state.latched = !state.latched;
        state.since = now;
        return;
    }
    if (held) {
        state.held = true;
        state.shown = state.engaged;
        state.since = now;
        return;
    }
    // A repeated tap is a new press.
    if (!state.held && !state.latched) disengage(index, a);
    state.tapping = true;
    state.tapUntil = now + kShortTap;
    state.since = now;
}

void MappingEngine::engage(std::size_t index, std::size_t activator) {
    const auto& binding = profile_->controls[index].bindings[activator];
    auto& state = controls_[index].bindings[activator];
    if (state.engaged) return;
    state.engaged = state.shown = true;
    const auto& action = binding.action;
    switch (action.kind) {
    case ActionKind::Pad:
        // A held trigger's normal function is its analog value, not a full press.
        state.pressedPad = !(binding.implicit && isTrigger(index) && state.held);
        if (!state.pressedPad) break;
        for (auto rest = action.pad; rest != 0; rest &= rest - 1) {
            ++pad_[static_cast<unsigned>(std::countr_zero(rest))];
        }
        break;
    case ActionKind::Key:
        for (std::size_t i = 0; i < action.keyCount; ++i) pressKey(action.keys[i], true);
        break;
    case ActionKind::Mouse:
        if (mouse_[action.code]++ == 0) sink_.mouse(static_cast<MouseButton>(action.code), true);
        break;
    case ActionKind::Wheel:
        sink_.wheel(static_cast<WheelDirection>(action.code));
        break;
    case ActionKind::Slow:
        ++slow_;
        break;
    case ActionKind::None:
    case ActionKind::Run:
    case ActionKind::Menu:
    case ActionKind::Type:
    case ActionKind::Switcher:
    case ActionKind::MouseMode:
        break;
    }
}

void MappingEngine::disengage(std::size_t index, std::size_t activator) {
    auto& state = controls_[index].bindings[activator];
    if (!state.engaged) return;
    state.engaged = false;
    const auto& action = profile_->controls[index].bindings[activator].action;
    switch (action.kind) {
    case ActionKind::Pad:
        if (!state.pressedPad) break;
        state.pressedPad = false;
        for (auto rest = action.pad; rest != 0; rest &= rest - 1) {
            --pad_[static_cast<unsigned>(std::countr_zero(rest))];
        }
        break;
    case ActionKind::Key:
        for (std::size_t i = action.keyCount; i-- > 0;) pressKey(action.keys[i], false);
        break;
    case ActionKind::Mouse:
        if (--mouse_[action.code] == 0) sink_.mouse(static_cast<MouseButton>(action.code), false);
        break;
    case ActionKind::Slow:
        --slow_;
        break;
    default:
        break;
    }
}

void MappingEngine::evaluate(Clock::time_point now) {
    const auto wanted = [now](const Binding& binding, BindingState& state) {
        if (state.tapping && now >= state.tapUntil) state.tapping = false;
        if (!state.held && !state.latched && !state.tapping) return false;
        if (binding.turboMs == 0) return true;
        const auto elapsed = std::chrono::duration_cast<std::chrono::milliseconds>(
            now - state.since).count();
        return elapsed % binding.turboMs < binding.turboMs / 2;
    };
    // Presses first, so an output passing between holders is never released.
    for (std::size_t i = 0; i < controls_.size(); ++i) {
        for (std::size_t a = 0; a < kActivatorCount; ++a) {
            if (wanted(profile_->controls[i].bindings[a], controls_[i].bindings[a])) engage(i, a);
        }
    }
    for (std::size_t i = 0; i < controls_.size(); ++i) {
        for (std::size_t a = 0; a < kActivatorCount; ++a) {
            if (!wanted(profile_->controls[i].bindings[a], controls_[i].bindings[a])) {
                disengage(i, a);
            }
        }
    }
}

void MappingEngine::modeTap(unsigned modeSource, Clock::time_point now) {
    if (!profile_ || stopped_ || modeSource >= controls_.size() ||
        !profile_->controls[modeSource].has(Activator::Single)) {
        return;
    }
    trigger(modeSource, Activator::Single, false, now);
}

bool MappingEngine::passesAnalog(unsigned source) const noexcept {
    if (!profile_ || ((blocked_ | pending_ | consumed_ | hidden_) & sourceBit(source)) != 0) {
        return false;
    }
    const auto& control = profile_->controls[source];
    return control.binding(Activator::Single).implicit && !control.timed();
}

void MappingEngine::compose(dualsense::DualSenseInputState& state) const noexcept {
    if (stopped_) return;
    if (stickHidden(false)) state.lx = state.ly = 0x80;
    if (stickHidden(true)) state.rx = state.ry = 0x80;
    // Mute is never a source, so the controller's own bit is left alone.
    if (pad_[kPadMute] != 0) {
        state.buttons = static_cast<std::uint16_t>(state.buttons | button::kMute);
    }
    const std::uint32_t strip = (profile_ ? profile_->managed : 0U) | blocked_;
    for (unsigned i = 0; i < kStandardSourceCount; ++i) {
        const bool stripped = (strip & sourceBit(i)) != 0;
        const bool pressed = pad_[i] != 0;
        if (!stripped && !pressed) continue;
        if (stripped && !(isTrigger(i) && passesAnalog(i))) {
            if (i >= source::kDpadUp) {
                state.dpad = static_cast<std::uint8_t>(
                    state.dpad & ~(1U << (i - source::kDpadUp)));
            } else {
                state.buttons = static_cast<std::uint16_t>(state.buttons & ~kButtonBits[i]);
                if (i == source::kL2) state.l2 = 0;
                if (i == source::kR2) state.r2 = 0;
            }
        }
        if (!pressed) continue;
        if (i >= source::kDpadUp) {
            state.dpad = static_cast<std::uint8_t>(state.dpad | (1U << (i - source::kDpadUp)));
        } else {
            state.buttons = static_cast<std::uint16_t>(state.buttons | kButtonBits[i]);
            if (i == source::kL2) state.l2 = 0xFF;
            if (i == source::kR2) state.r2 = 0xFF;
        }
    }
}

} // namespace asb::mapping
