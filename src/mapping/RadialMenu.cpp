#include "mapping/RadialMenu.h"

#include <algorithm>
#include <cmath>

namespace asb::mapping {
namespace {

double axis(std::uint8_t value) noexcept {
    const int offset = static_cast<int>(value) - 128;
    return offset >= 0 ? offset / 127.0 : offset / 128.0;
}

} // namespace

double stickTravel(const Sticks& sticks, bool right) noexcept {
    return std::min(1.0, std::hypot(axis(right ? sticks.rx : sticks.lx),
                                    axis(right ? sticks.ry : sticks.ly)));
}

unsigned stickSector(const Sticks& sticks, bool right, unsigned count,
                     unsigned current) noexcept {
    const double x = axis(right ? sticks.rx : sticks.lx);
    const double y = axis(right ? sticks.ry : sticks.ly);
    // Clockwise from the top; up is a negative y.
    double angle = std::atan2(x, -y) * 180.0 / 3.14159265358979323846;
    if (angle < 0) angle += 360.0;
    const double width = 360.0 / count;
    if (current >= 1 && current <= count) {
        const double away = std::abs(std::remainder(angle - (current - 1) * width, 360.0));
        if (away <= width / 2 + std::min(kSectorHysteresisDegrees, width / 4)) return current;
    }
    return static_cast<unsigned>((angle + width / 2) / width) % count + 1;
}

void RadialMenu::open(const Menu& menu, bool held, const Sticks& sticks) noexcept {
    menu_ = &menu;
    held_ = held;
    outside_ = false;
    armed_ = true;
    armSector_ = sector_ = sub_ = highlight_ = 0;
    applied_ = false;
    // A stick that was already aiming must not run an entry by being let go.
    if (runsOnCentre()) disarm(sticks);
}

unsigned RadialMenu::ringSize() const noexcept {
    return static_cast<unsigned>(sub_ == 0 ? menu_->items.size()
                                           : menu_->items[sub_ - 1].sub.size());
}

void RadialMenu::disarm(const Sticks& sticks) noexcept {
    outside_ = stickTravel(sticks, menu_->rightStick) >= menu_->zone / 100.0;
    sector_ = outside_ ? stickSector(sticks, menu_->rightStick, ringSize(), 0) : 0;
    armed_ = !outside_;
    armSector_ = sector_;
}

void RadialMenu::highlight(unsigned sector, Clock::time_point now,
                           std::vector<MenuEvent>& events) {
    if (sector == highlight_) return;
    highlight_ = sector;
    applied_ = false;
    since_ = now;
    events.push_back({MenuEvent::Type::At, sub_ ? sub_ : sector, sub_ ? sector : 0U});
}

void RadialMenu::openSub(unsigned item, const Sticks& sticks, std::vector<MenuEvent>& events) {
    sub_ = item;
    highlight_ = 0;
    applied_ = false;
    events.push_back({MenuEvent::Type::Sub, item});
    disarm(sticks);
}

void RadialMenu::finish(std::vector<MenuEvent>& events) {
    events.push_back({MenuEvent::Type::Close});
    close();
}

bool RadialMenu::run(bool byApply, const Sticks& sticks, std::vector<MenuEvent>& events) {
    if (highlight_ == 0) return false;
    const auto& item = menu_->items[(sub_ ? sub_ : highlight_) - 1];
    if (sub_ == 0 && !item.sub.empty()) {
        openSub(highlight_, sticks, events);
        return false;
    }
    MenuEvent fire{MenuEvent::Type::Fire, sub_ ? sub_ : highlight_, sub_ ? highlight_ : 0U};
    fire.control = sub_ ? item.sub[highlight_ - 1] : item.control;
    fire.held = byApply;
    events.push_back(fire);
    if (!menu_->closeAfter) return false;
    finish(events);
    return true;
}

void RadialMenu::update(const Sticks& sticks, bool apply, bool back, bool released,
                        Clock::time_point now, std::vector<MenuEvent>& events) {
    if (!menu_) return;
    const bool right = menu_->rightStick;
    const double edge = (menu_->zone - (outside_ ? kZoneHysteresisPercent : 0)) / 100.0;
    outside_ = stickTravel(sticks, right) >= edge;
    sector_ = outside_ ? stickSector(sticks, right, ringSize(), sector_) : 0;
    if (!armed_) {
        if (!outside_) armed_ = true;
        else if (armSector_ == 0) armSector_ = sector_;
        else if (sector_ != armSector_) armed_ = true;
    }
    if (armed_) {
        const bool onSubEntry = sub_ == 0 && highlight_ != 0 &&
                                !menu_->items[highlight_ - 1].sub.empty();
        if (outside_) {
            highlight(sector_, now, events);
        } else if (!menu_->subByDelay && (onSubEntry || !runsOnCentre())) {
            // The thumb that aims also presses Apply, so the entry stays lit.
        } else if (runsOnCentre()) {
            if (highlight_ != 0) {
                const bool sub = sub_ == 0 && !menu_->items[highlight_ - 1].sub.empty();
                if (!applied_ && run(false, sticks, events)) return;
                if (!sub || applied_) highlight(0, now, events);
            }
        } else if (!menu_->keep) {
            highlight(0, now, events);
        }
    }

    if (back) {
        if (sub_ == 0) {
            finish(events);
            return;
        }
        sub_ = highlight_ = 0;
        applied_ = false;
        events.push_back({MenuEvent::Type::Sub, 0});
        events.push_back({MenuEvent::Type::At, 0, 0});
        disarm(sticks);
        return;
    }

    const bool onSub = sub_ == 0 && highlight_ != 0 && !menu_->items[highlight_ - 1].sub.empty();
    if (onSub && !released &&
        (apply || (menu_->subByDelay &&
                   now - since_ >= std::chrono::milliseconds(menu_->subDelayMs)))) {
        openSub(highlight_, sticks, events);
        return;
    }
    if (apply && !onSub && highlight_ != 0) {
        applied_ = true;
        if (run(true, sticks, events)) return;
    }
    if (released) {
        // Lit is not the same as chosen: with the stick back in the middle,
        // letting go cancels unless the menu keeps its highlight.
        if (!menu_->runOnButton && !applied_ && !onSub && highlight_ != 0 &&
            (outside_ || menu_->keep)) {
            MenuEvent fire{MenuEvent::Type::Fire, sub_ ? sub_ : highlight_,
                           sub_ ? highlight_ : 0U};
            const auto& item = menu_->items[fire.item - 1];
            fire.control = sub_ ? item.sub[highlight_ - 1] : item.control;
            events.push_back(fire);
        }
        finish(events);
    }
}

} // namespace asb::mapping
