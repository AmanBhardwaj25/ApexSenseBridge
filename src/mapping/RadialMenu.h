#pragma once

#include "mapping/MappingProfile.h"

#include <chrono>
#include <cstdint>
#include <vector>

namespace asb::mapping {

// Raw stick positions, before tuning.
struct Sticks {
    std::uint8_t lx = 128;
    std::uint8_t ly = 128;
    std::uint8_t rx = 128;
    std::uint8_t ry = 128;
};

inline constexpr double kSectorHysteresisDegrees = 4.0;
inline constexpr int kZoneHysteresisPercent = 5;

// Deflection of one stick, 0 to 1.
[[nodiscard]] double stickTravel(const Sticks& sticks, bool right) noexcept;
// Sector 1..count, the first centred at the top and the rest clockwise. A
// current sector is kept until the stick is past its edge by the hysteresis.
[[nodiscard]] unsigned stickSector(const Sticks& sticks, bool right, unsigned count,
                                   unsigned current) noexcept;

struct MenuEvent {
    enum class Type { At, Sub, Fire, Close };
    Type type = Type::Close;
    unsigned item = 0;
    unsigned subitem = 0;
    // For Fire: the entry's control, and whether Apply holds it.
    std::size_t control = 0;
    bool held = false;
};

// Navigation of one open menu. No clock and no output of its own.
class RadialMenu {
public:
    using Clock = std::chrono::steady_clock;

    // held: open only while the opening mapping stays held.
    void open(const Menu& menu, bool held, const Sticks& sticks) noexcept;
    void close() noexcept { menu_ = nullptr; }
    [[nodiscard]] const Menu* menu() const noexcept { return menu_; }
    [[nodiscard]] bool held() const noexcept { return held_; }

    // apply and back: pressed since the last update. released: the opening
    // mapping of a held menu was let go. After a Close event it is closed.
    void update(const Sticks& sticks, bool apply, bool back, bool released,
                Clock::time_point now, std::vector<MenuEvent>& events);

private:
    [[nodiscard]] unsigned ringSize() const noexcept;
    [[nodiscard]] bool runsOnCentre() const noexcept { return !held_ && !menu_->runOnButton; }
    // Nothing is highlighted until the stick leaves where it is now.
    void disarm(const Sticks& sticks) noexcept;
    void highlight(unsigned sector, Clock::time_point now, std::vector<MenuEvent>& events);
    void openSub(unsigned item, const Sticks& sticks, std::vector<MenuEvent>& events);
    // Runs the highlighted entry. True when the menu closed.
    bool run(bool byApply, const Sticks& sticks, std::vector<MenuEvent>& events);
    void finish(std::vector<MenuEvent>& events);

    const Menu* menu_ = nullptr;
    bool held_ = false;
    bool outside_ = false;
    bool armed_ = true;
    unsigned armSector_ = 0;
    unsigned sector_ = 0;    // under the stick
    unsigned sub_ = 0;       // the item whose submenu is shown
    unsigned highlight_ = 0; // on the shown ring
    bool applied_ = false;   // the highlighted entry already ran by Apply
    Clock::time_point since_{};
};

} // namespace asb::mapping
