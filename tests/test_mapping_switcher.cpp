#include "mapping_test_support.h"

#include "mapping/MappingRuntime.h"
#include "mapping/ModeButtonFilter.h"
#include "mapping/WindowSwitcher.h"

#include <algorithm>
#include <cmath>
#include <mutex>

using namespace test;
using namespace asb::mapping;
using asb::platform::PhysicalRawButtons;

namespace {

Sticks aim(double degrees, double travel = 1.0) {
    const double radians = degrees * 3.14159265358979323846 / 180.0;
    const auto byte = [](double v) {
        return static_cast<std::uint8_t>(128 + std::lround(v >= 0 ? v * 127 : v * 128));
    };
    Sticks sticks;
    sticks.rx = byte(std::sin(radians) * travel);
    sticks.ry = byte(-std::cos(radians) * travel);
    return sticks;
}

struct Pad {
    Sink sink;
    MappingEngine engine{sink};
    MappingEngine::Clock::time_point now{std::chrono::seconds(100)};
    std::uint32_t down = 0;
    Sticks sticks;

    explicit Pad(std::vector<std::string> lines = {"MAP M2 single switcher"}) {
        engine.setProfile(profile(lines));
        engine.setOverlay(true);
    }
    void step(int ms = 1) {
        for (int i = 0; i < ms; ++i) {
            now += 1ms;
            engine.step(down, now, sticks);
        }
    }
    void hold(std::initializer_list<const char*> names) {
        down = mask(names);
        step();
    }
    void point(const Sticks& where, int ms = 1) {
        sticks = where;
        step(ms);
    }
    // Holds M2 until the switcher is up and its first Tab is released.
    void open() {
        hold({"M2"});
        step(350);
        assert(sink.take() == "+12 +9 -9");
    }
    DualSenseInputState output(std::uint16_t buttons = 0, std::uint8_t dpad = 0) const {
        DualSenseInputState state = pressing(buttons, dpad);
        state.rx = sticks.rx;
        state.ry = sticks.ry;
        engine.compose(state);
        return state;
    }
};

void parsing() {
    const auto fails = [](std::vector<std::string> lines) {
        ParseError error;
        assert(!parseProfile(lines, 1, 20U, error));
        assert(error.line >= 1 && !error.text.empty());
    };
    for (const char* bad : {"MAP M2 long switcher", "MAP M2 single switcher turbo=100",
                            "MAP M2 single switcher toggle=1", "MAP M2 single switcher hold=1",
                            "MAP M3 single switcher", "MAP M3+Cross single key:41",
                            "MAP M3+Circle single key:41", "MAP M3+Square+L1 single key:41",
                            "MAP M3+Triangle long key:41", "MAP M3 double key:41"}) {
        fails({bad});
    }
    fails({"MAP M2 single switcher", "MAP M2 long key:41"});
    fails({"MAP M2 start key:41", "MAP M2 single switcher"});
    fails({"MENU m", "ITEM m 1 switcher", "ITEM m 2 none", "ITEM m 3 none"});
    for (const char* good : {"MAP M2 single switcher", "MAP M3+L1 single switcher",
                             "MAP M3+L1 long key:41", "MAP M3+L1+R1 double key:41",
                             "MAP M3+DpadUp release key:41", "MAP M3+M4 start key:41"}) {
        assert(parseProfile(std::vector<std::string>{good}, 1, 20U, *std::make_unique<ParseError>()));
    }
}

void tapAndHold() {
    Pad pad;
    pad.hold({"M2"});
    pad.step(100);
    assert(pad.sink.take().empty());
    pad.hold({});
    assert(pad.sink.take() == "+12 +9");
    pad.step(39);
    assert(pad.sink.take().empty());
    pad.step();
    assert(pad.sink.take() == "-9 -12" && pad.sink.idle());

    pad.hold({"M2"});
    pad.step(299);
    assert(pad.sink.take().empty());
    pad.step(2);
    assert(pad.sink.take() == "+12 +9");
    pad.step(40);
    assert(pad.sink.take() == "-9");
    pad.step(1000);
    assert(pad.sink.take().empty());
    pad.hold({});
    assert(pad.sink.take() == "-12" && pad.sink.idle());

    // Let go in the middle of the Tab tap.
    pad.hold({"M2"});
    pad.step(305);
    pad.hold({});
    assert(pad.sink.take() == "+12 +9");
    pad.step(50);
    assert(pad.sink.take() == "-9 -12");

    // Each quick press is one Alt+Tab, however fast.
    for (int i = 0; i < 3; ++i) {
        pad.hold({"M2"});
        pad.hold({});
    }
    pad.step(400);
    assert(pad.sink.take() == "+12 +9 -9 -12 +12 +9 -9 -12 +12 +9 -9 -12" && pad.sink.idle());
}

void repeatAndDirections() {
    Pad pad;
    pad.open();
    std::vector<int> presses;
    pad.sticks = aim(90);
    for (int ms = 0; ms < 800; ++ms) {
        pad.step();
        const auto said = pad.sink.take();
        if (said == "+27") presses.push_back(ms);
        else if (!said.empty()) assert(said == "-27" && ms - presses.back() == 40);
    }
    assert((presses == std::vector<int>{0, 350, 480, 610, 740}));
    // A new direction steps at once, then waits the long delay again.
    pad.point(aim(180), 41);
    assert(pad.sink.take() == "+28 -28");
    pad.step(300);
    assert(pad.sink.take().empty());
    pad.point(aim(270), 41);
    assert(pad.sink.take() == "+25 -25");
    pad.point(aim(0), 41);
    assert(pad.sink.take() == "+26 -26");
    // Re-arms below 35%, steps past 50%.
    pad.point(aim(0, 0.40), 30);
    pad.point(aim(0, 0.60), 30);
    assert(pad.sink.take().empty());
    pad.point(aim(0, 0.30), 30);
    pad.point(aim(0, 0.45), 30);
    assert(pad.sink.take().empty());
    pad.point(aim(0, 0.55), 41);
    assert(pad.sink.take() == "+26 -26");

    // Diagonals go to the nearest of the four.
    pad.point(Sticks{}, 10);
    pad.point(aim(40), 41);
    assert(pad.sink.take() == "+26 -26");
    pad.point(Sticks{}, 10);
    pad.point(aim(50), 41);
    assert(pad.sink.take() == "+27 -27");
    pad.point(Sticks{}, 10);

    // The D-pad does the same; on a diagonal the first direction stays.
    pad.hold({"M2", "DpadRight"});
    pad.step(40);
    assert(pad.sink.take() == "+27 -27");
    pad.hold({"M2", "DpadRight", "DpadUp"});
    pad.step(100);
    assert(pad.sink.take().empty());
    pad.hold({"M2", "DpadUp"});
    pad.step(40);
    assert(pad.sink.take() == "+26 -26");
    pad.step(315);
    assert(pad.sink.take() == "+26");
    pad.hold({});
    pad.step(60);
    assert(pad.sink.take() == "-26 -12" && pad.sink.idle());

    // A stick already aimed when the switcher opens does not step.
    Pad aimed;
    aimed.sticks = aim(90);
    aimed.open();
    aimed.step(600);
    assert(aimed.sink.take().empty());
}

void hiding() {
    Pad pad({"MAP M2 single switcher", "MAP Circle release key:59", "MAP DpadUp single key:58"});
    pad.sticks = aim(90, 0.2);
    pad.hold({"M2"});
    // Nothing is taken before the switcher is up.
    assert(pad.output(0, 0x08).dpad == 0x08 && pad.output().rx == pad.sticks.rx);
    pad.step(350);
    (void)pad.sink.take();
    assert(pad.output().rx == 128 && pad.output().ry == 128);
    pad.hold({"M2", "DpadRight"});
    assert(pad.output(0, 0x08).dpad == 0);
    pad.point(aim(90));
    pad.hold({"M2", "DpadRight", "Cross"});
    assert(pad.output(button::kCross).buttons == button::kCross); // the rest passes
    pad.step(60);
    pad.hold({"DpadRight"});
    (void)pad.sink.take();
    // Hidden until released, and the stick until it has been centred.
    assert(pad.output(0, 0x08).dpad == 0 && pad.output().rx == 128);
    pad.hold({});
    assert(pad.output(0, 0x08).dpad == 0x08);
    pad.point(aim(90, 0.36));
    assert(pad.output().rx == 128);
    pad.point(aim(90, 0.3));
    pad.point(aim(90));
    assert(pad.output().rx == 255);
}

// A switcher on Circle: holding it must not cancel itself.
void onCircle() {
    Pad pad({"MAP Circle single switcher"});
    pad.hold({"Circle"});
    pad.step(350);
    assert(pad.sink.take() == "+12 +9 -9");
    assert(pad.output(button::kCircle).buttons == 0);
    pad.step(2000);
    assert(pad.sink.take().empty());
    pad.point(aim(90));
    pad.step(40);
    assert(pad.sink.take() == "+27 -27");
    pad.point({});
    pad.hold({});
    pad.step(40);
    assert(pad.sink.take() == "-12" && pad.sink.idle()); // chosen, no Esc

    pad.hold({"Circle"});
    pad.hold({});
    pad.step(100);
    assert(pad.sink.take() == "+12 +9 -9 -12" && pad.sink.idle());
}

void cancel() {
    Pad pad({"MAP M2 single switcher", "MAP Circle release key:59"});
    pad.open();
    pad.hold({"M2", "Circle"});
    assert(pad.sink.take() == "+1B");
    assert(pad.output(button::kCircle).buttons == 0);
    pad.step(40);
    assert(pad.sink.take() == "-1B -12" && pad.sink.idle());
    pad.hold({"Circle"});
    pad.step(100);
    assert(pad.sink.take().empty() && pad.output(button::kCircle).buttons == 0);
    pad.hold({});
    assert(pad.sink.take().empty()); // Circle's own mapping stayed quiet

    // Circle already held as it opens is not a cancel.
    pad.hold({"Circle"});
    pad.hold({"Circle", "M2"});
    pad.step(350);
    assert(pad.sink.take() == "+12 +9 -9");
    pad.hold({});
    assert(pad.sink.take() == "-12");
}

void forcedEnds() {
    for (int reason = 0; reason < 6; ++reason) {
        for (const int after : {350, 301, 320}) { // picking, or mid-tap
            Pad pad;
            pad.hold({"M2"});
            pad.step(after);
            auto before = pad.sink.take();
            if (reason == 0) pad.engine.stop();
            if (reason == 1) pad.engine.setProfile(profile({"MAP M2 single switcher"}));
            if (reason == 2) pad.engine.setProfile(nullptr);
            if (reason == 3) pad.engine.releaseAll(); // loss, type switch, shutdown
            if (reason == 4) pad.engine.setOverlay(false); // also a lost client
            if (reason == 5) {
                pad.hold({"M2", "Create", "Options", "L1", "R1"});
                pad.step(501);
            }
            const auto said = pad.sink.take();
            const std::string tab = before == "+12 +9" ? "-9 " : "";
            if (reason == 5 && after < 350) {
                assert(said == "-9 +1B -1B -12"); // the combo takes longer than a tap
            } else {
                assert(said == tab + "+1B -1B -12");
            }
            assert(pad.sink.idle());
            pad.hold({});
            pad.step(500);
            assert(pad.sink.take().empty());
        }
    }
    // Before Alt is down there is nothing to send.
    Pad waiting;
    waiting.hold({"M2"});
    waiting.engine.releaseAll();
    waiting.step(500);
    assert(waiting.sink.take().empty());
    // A quick Alt+Tab in flight is finished, not cancelled.
    Pad quick;
    quick.hold({"M2"});
    quick.hold({});
    quick.engine.releaseAll();
    assert(quick.sink.take() == "+12 +9 -9 -12" && quick.sink.idle());
    // A cancel not yet sent still puts Esc before Alt up.
    Pad cancelling;
    cancelling.hold({"M2"});
    cancelling.step(305);
    cancelling.hold({"M2", "Circle"});
    (void)cancelling.sink.take();
    cancelling.engine.releaseAll();
    assert(cancelling.sink.take() == "-9 +1B -1B -12");
}

void sharedAlt() {
    Pad pad({"MAP M2 single switcher", "MAP L1 single key:12"});
    pad.hold({"L1"});
    pad.hold({"L1", "M2"});
    pad.step(350);
    assert(pad.sink.take() == "+12 +9 -9");
    pad.hold({"L1"});
    assert(pad.sink.take().empty());
    pad.hold({});
    assert(pad.sink.take() == "-12");

    pad.hold({"M2"});
    pad.step(350);
    pad.hold({"M2", "L1"});
    pad.hold({"M2"});
    assert(pad.sink.take() == "+12 +9 -9"); // the switcher still holds Alt
    pad.hold({"M2", "L1"});
    pad.engine.releaseAll();
    assert(pad.sink.take() == "+1B -1B -12" && pad.sink.idle());
}

void menuExclusion() {
    const std::vector<std::string> lines{"MAP M2 single switcher", "MAP L1 single menu:m",
                                         "MENU m", "ITEM m 1 run:a", "ITEM m 2 none",
                                         "ITEM m 3 none"};
    Pad menu(lines);
    menu.hold({"L1"});
    menu.hold({"L1", "M2"});
    menu.step(400);
    menu.hold({});
    menu.step(100);
    assert(menu.sink.take().empty());
    Pad switcher(lines);
    switcher.hold({"M2"});
    switcher.hold({"M2", "L1"});
    assert(!switcher.engine.menuOpen() && switcher.sink.takeMenu().empty());
    switcher.step(350);
    switcher.hold({"L1"});
    assert(switcher.sink.take() == "+12 +9 -9 -12" && !switcher.engine.menuOpen());
}

class Recorder final : public InputInjector {
public:
    Recorder(std::mutex& mutex, std::string& keys) : mutex_(mutex), keys_(keys) {}
    bool send(const OutputEvent& event) noexcept override {
        std::lock_guard lock(mutex_);
        char text[12];
        std::snprintf(text, sizeof(text), "%c%X ", event.down ? '+' : '-',
                      static_cast<unsigned>(event.code));
        keys_ += text;
        return true;
    }

private:
    std::mutex& mutex_;
    std::string& keys_;
};

constexpr std::uint8_t kM3 = 0x10;

// The bridge's loop: the mode button filter, then the runtime.
struct Loop {
    std::mutex mutex;
    std::string keys;
    MappingRuntime runtime{20U, std::make_unique<Recorder>(mutex, keys)};
    ModeButtonFilter filter{kM3};
    MappingRuntime::Clock::time_point now{std::chrono::seconds(100)};
    PhysicalRawButtons raw{};
    std::vector<asb::controller::ControllerType> requested;
    DualSenseInputState state;

    explicit Loop(const std::vector<std::string>& lines) {
        raw.valid = true;
        runtime.clientConnected();
        send("HELLO 1");
        send("OVERLAY ON");
        load(lines);
    }
    void send(const std::string& line) { runtime.clientData(line + "\n"); }
    void load(const std::vector<std::string>& lines) {
        send("PROFILE BEGIN 1");
        for (const auto& line : lines) send(line);
        send("PROFILE END 1");
        runtime.poll();
    }
    void step(int ms = 1) {
        for (int i = 0; i < ms; ++i) {
            now += 1ms;
            state = {};
            state.buttons = raw.physical;
            auto copy = raw;
            runtime.poll();
            runtime.restorePhysical(state, copy);
            const auto events = filter.apply(state, copy, {}, now);
            if (events.tapped) runtime.modeTap(now);
            if (events.requested) requested.push_back(*events.requested);
            runtime.process(state, copy, {}, now);
        }
    }
    void press(std::uint16_t buttons, bool mode) {
        raw.physical = buttons;
        raw.rear = mode ? kM3 : 0;
        step();
    }
    std::string take() {
        runtime.flushOutput();
        std::lock_guard lock(mutex);
        auto result = keys;
        keys.clear();
        if (!result.empty()) result.pop_back();
        return result;
    }
    // The lines for the client, without HELD.
    std::string said() {
        std::string all, line;
        std::uint64_t ticket = 0;
        while (runtime.outgoing().pop(line, ticket)) {
            if (!line.starts_with("HELD")) all += line;
            runtime.outgoing().markWritten(ticket);
        }
        return all;
    }
};

void modeButton() {
    const std::vector<std::string> lines{"MAP M3 single key:4D", "MAP M3+L1 single key:41",
                                         "MAP M3+R1 single key:42", "MAP M3+L3+R3 single key:43"};
    Loop loop(lines);
    assert(loop.said().find("menu,switcher") != std::string::npos);

    // Alone it is still a tap.
    loop.press(0, true);
    loop.step(2000);
    assert(loop.take().empty());
    loop.press(0, false);
    loop.step(100);
    assert(loop.take() == "+4D -4D");

    // Without the mode button its partners are not delayed.
    loop.press(button::kL1, false);
    assert(loop.state.buttons == button::kL1);
    loop.press(0, false);

    // Held for long, then a partner: fires at once, and no tap afterwards.
    loop.press(0, true);
    loop.step(3000);
    loop.press(button::kL1, true);
    assert(loop.take() == "+41" && loop.state.buttons == 0);
    loop.press(0, true);
    assert(loop.take() == "-41");
    // Another one during the same hold.
    loop.press(button::kR1, true);
    loop.press(0, true);
    assert(loop.take() == "+42 -42");
    // The mode button let go first releases the shortcut.
    loop.press(button::kL1, true);
    loop.press(button::kL1, false);
    assert(loop.take() == "+41 -41");
    loop.step(100);
    assert(loop.take().empty() && loop.state.buttons == 0);
    loop.press(0, false);
    loop.step(100);
    assert(loop.take().empty());

    // Three members: the two others within the window of each other.
    loop.press(0, true);
    loop.step(1000);
    loop.press(button::kL3, true);
    loop.step(30);
    loop.press(button::kL3 | button::kR3, true);
    assert(loop.take() == "+43");
    loop.press(0, false);
    loop.step(100);
    assert(loop.take() == "-43");

    // Pressed together in one report.
    loop.press(button::kL1, true);
    loop.press(0, false);
    loop.step(100);
    assert(loop.take() == "+41 -41");

    // The face button combos are as before, with and without a shortcut.
    for (const std::uint16_t face : {button::kSquare, button::kTriangle, button::kCircle}) {
        loop.requested.clear();
        loop.press(0, true);
        loop.press(face, true);
        assert(loop.requested.size() == 1 && loop.state.buttons == 0);
        loop.press(0, false);
        loop.step(100);
        assert(loop.take().empty());
    }
    loop.press(0, true);
    loop.press(button::kL1, true);
    loop.requested.clear();
    loop.press(button::kL1 | button::kSquare, true);
    assert(loop.requested.size() == 1 && loop.take() == "+41");
    loop.press(0, false);
    loop.step(100);
    assert(loop.take() == "-41");

    // A tap after all that is a tap again.
    loop.press(0, true);
    loop.press(0, false);
    loop.step(100);
    assert(loop.take() == "+4D -4D");

    // Held over a profile change it does nothing.
    loop.press(0, true);
    loop.load(lines);
    loop.press(button::kL1, true);
    loop.press(0, false);
    loop.step(100);
    assert(loop.take().empty());
}

void modeMenuAndSwitcher() {
    Loop loop({"MAP M3 single menu:m", "MAP M3+L1 single switcher", "MAP M3+R1 single menu:m",
               "MENU m", "ITEM m 1 run:a", "ITEM m 2 none", "ITEM m 3 none"});
    loop.said();
    // The tap opens a menu that is not held.
    loop.press(0, true);
    loop.press(0, false);
    loop.step(200);
    assert(loop.said() == "MENU OPEN m 1\n");
    loop.press(0, true);
    loop.press(0, false);
    loop.step(100);
    assert(loop.said() == "MENU CLOSE\n");
    // A shortcut holds it.
    loop.press(0, true);
    loop.press(button::kR1, true);
    assert(loop.said() == "MENU OPEN m 1\n");
    loop.press(0, true);
    assert(loop.said() == "MENU CLOSE\n");
    loop.press(0, false);
    loop.step(100);
    assert(loop.said().empty());
    // The switcher on a shortcut.
    loop.press(0, true);
    loop.press(button::kL1, true);
    loop.step(350);
    assert(loop.take() == "+12 +9 -9");
    loop.press(0, false);
    loop.step(100);
    assert(loop.take() == "-12" && loop.said().find("MENU") == std::string::npos);
}

} // namespace

int main() {
    quietFailures();
    parsing();
    tapAndHold();
    repeatAndDirections();
    hiding();
    onCircle();
    cancel();
    forcedEnds();
    sharedAlt();
    menuExclusion();
    modeButton();
    modeMenuAndSwitcher();
    std::puts("mapping_switcher ok");
    return 0;
}
