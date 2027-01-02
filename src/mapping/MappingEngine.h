#pragma once

#include "dualsense/DualSenseInput.h"
#include "mapping/MappingProfile.h"
#include "mapping/RadialMenu.h"
#include "mapping/WindowSwitcher.h"

#include <array>
#include <chrono>
#include <memory>
#include <optional>
#include <string>
#include <vector>

namespace asb::mapping {

inline constexpr std::chrono::milliseconds kShortTap{40};
// A stick held as arrow keys repeats like a keyboard.
inline constexpr std::chrono::milliseconds kKeyRepeatDelay{400};
inline constexpr std::chrono::milliseconds kKeyRepeat{40};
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
    // A key still held, pressed again as a keyboard repeats it.
    virtual void repeatKey(std::uint16_t /*code*/) {}
    // A MENU line without its first word.
    virtual void menu(const std::string& line) = 0;
    // type: an index of kTypeNames.
    virtual void type(std::uint8_t code) = 0;
    // mousemode. The mode is switched after step() has returned.
    virtual void toggleMouseMode() {}
};

// Shortcuts, activators and held outputs. No clock of its own.
class MappingEngine {
public:
    using Clock = std::chrono::steady_clock;

    explicit MappingEngine(MappingSink& sink) noexcept : sink_(sink) {}

    // Releases everything held, then replaces the profile (null removes it).
    // A new profile also leaves the stopped state, unless resume is false.
    void setProfile(std::shared_ptr<const Profile> profile, bool resume = true);
    // What the sticks of a mouse mode layout ask of the pointer and the wheel.
    [[nodiscard]] MotionInput motion() const noexcept;
    [[nodiscard]] const Profile* profile() const noexcept { return profile_.get(); }

    // down: physical source bits, after the mode button filter.
    void step(std::uint32_t down, Clock::time_point now, const Sticks& sticks = {});
    // A menu opens only while the client can draw it; turning this off closes one.
    void setOverlay(bool on);
    [[nodiscard]] bool menuOpen() const noexcept { return menu_.menu() != nullptr; }
    // True once after a shortcut with the mode button fired.
    [[nodiscard]] bool takeModeUsed() noexcept {
        const bool used = modeUsed_;
        modeUsed_ = false;
        return used;
    }
    // True while a stick still reads centre to the game.
    [[nodiscard]] bool hidesStick() const noexcept {
        return stickHidden(false) || stickHidden(true);
    }
    // The mode button's own single mapping, fired when it is released.
    void modeTap(unsigned modeSource, Clock::time_point now);
    // Releases every output. Mapped buttons still held do nothing until
    // released and pressed again.
    void releaseAll();
    void stop();
    void resume();
    [[nodiscard]] bool stopped() const noexcept { return stopped_; }

    // Applies held pad outputs, removes mapped buttons and centres a stick a
    // menu owns. Leaves the state untouched while stopped.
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

    struct MenuRequest {
        std::size_t control;
        std::size_t activator;
        bool held;
    };

    [[nodiscard]] bool stickHidden(bool right) const noexcept {
        return (menu_.menu() && menu_.menu()->rightStick == right) ||
               (right && switcher_.picking()) || latch_[right ? 1 : 0] > 0;
    }
    void openMenu(const MenuRequest& request);
    void updateMenu(Clock::time_point now);
    void closeMenu();
    // Everything that follows a menu closing.
    void menuClosed(const Menu& menu);
    // Buttons an open menu or the switcher uses: hidden, and their mappings quiet.
    void claim(std::uint32_t buttons);
    void claimButtons();
    // Keeps a stick at centre until it has been below the travel once.
    void latchStick(bool right, double travel) noexcept;
    void updateSwitcher(Clock::time_point now);
    // Forced end, at once: Esc before Alt goes up.
    void endSwitcher();
    void sendSwitcherKeys();
    void pressKey(std::uint16_t code, bool down);
    // The keys of sticks with the wasd or arrows role.
    void updateStickKeys(Clock::time_point now);
    void setStickKeys(unsigned side, unsigned directions);
    // pressed: sources going down in this step.
    [[nodiscard]] bool couldShortcut(unsigned source, std::uint32_t down,
                                     std::uint32_t pressed) const noexcept;
    // False when one of the other buttons in set went down before a back button.
    [[nodiscard]] bool backsCameFirst(std::uint32_t members, std::uint32_t set) const noexcept;
    void findBackShortcuts() noexcept;
    void fireEntry(std::size_t control, bool held, Clock::time_point now);
    void releaseApplied(Clock::time_point now);
    void releaseLatches() noexcept;
    void press(std::size_t index, Clock::time_point pressedAt, Clock::time_point now);
    void release(std::size_t index, Clock::time_point now);
    void update(std::size_t index, Clock::time_point now);
    // PS waiting for a second press is given to the game once it is clearly held.
    void holdThroughPs(Clock::time_point now, bool force);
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
    RadialMenu menu_;
    std::optional<MenuRequest> menuRequest_;
    MenuRequest opener_{};
    std::vector<MenuEvent> menuEvents_;
    WindowSwitcher switcher_;
    std::optional<MenuRequest> switcherRequest_;
    std::vector<SwitcherKey> switcherKeys_;
    std::uint32_t switcherPrevious_ = 0;
    bool modeUsed_ = false;
    Sticks sticks_;
    bool overlay_ = false;
    std::uint32_t openerHeld_ = 0; // opening buttons not yet let go
    std::uint32_t menuPrevious_ = 0;
    // Sources whose normal function a menu hides.
    std::uint32_t hidden_ = 0;
    // Travel below which a closed menu's stick returns to the game; 0 = free.
    std::array<double, 2> latch_{};
    std::optional<std::size_t> applied_; // entry control held by Apply
    std::uint32_t appliedBy_ = 0;
    std::shared_ptr<const Profile> profile_;
    std::vector<ControlState> controls_;
    std::array<std::uint16_t, kPadOutputCount> pad_{};
    std::array<std::uint16_t, kKeyCodeCount> keys_{};
    std::array<std::uint16_t, 5> mouse_{};
    std::uint16_t slow_ = 0;
    std::array<std::uint8_t, 2> stickKeys_{}; // up, down, left, right
    std::array<StickRole, 2> stickKeyRoles_{};
    std::array<std::array<Clock::time_point, 4>, 2> repeatAt_{};
    std::array<Clock::time_point, kSourceCount> pendingSince_{};
    std::uint32_t lastDown_ = 0;
    std::uint32_t previous_ = 0; // unblocked sources at the last step
    std::uint32_t blocked_ = 0;
    std::uint32_t pending_ = 0;  // waiting for a shortcut window
    std::uint32_t consumed_ = 0; // used by a shortcut that fired
    // For shortcuts of back buttons (M1-M4) together with other buttons:
    std::uint32_t freeBack_ = 0;    // back members with no mapping of their own
    std::uint32_t backPartners_ = 0; // other members of those with a back button
    std::uint32_t releasing_ = 0;    // let go in this step
    std::array<std::uint32_t, kSourceCount> backAtPress_{};
    bool stopped_ = false;
    bool stopHeld_ = false;
    bool stopFired_ = false;
    Clock::time_point stopSince_{};
    std::uint64_t actionsFired_ = 0;
    std::uint64_t emergencyStops_ = 0;
};

} // namespace asb::mapping
