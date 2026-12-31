#include "mapping_test_support.h"

#include "mapping/MappingRuntime.h"
#include "mapping/RadialMenu.h"

#include <cmath>
#include <map>
#include <random>

using namespace test;
using namespace asb::mapping;
using asb::platform::PhysicalRawButtons;

namespace {

Sticks aim(double degrees, double travel = 1.0, bool right = true) {
    const double radians = degrees * 3.14159265358979323846 / 180.0;
    const auto byte = [](double v) {
        return static_cast<std::uint8_t>(128 + std::lround(v >= 0 ? v * 127 : v * 128));
    };
    Sticks sticks;
    (right ? sticks.rx : sticks.lx) = byte(std::sin(radians) * travel);
    (right ? sticks.ry : sticks.ly) = byte(-std::cos(radians) * travel);
    return sticks;
}

struct MenuRig {
    Sink sink;
    MappingEngine engine{sink};
    MappingEngine::Clock::time_point now{std::chrono::seconds(100)};
    std::uint32_t down = 0;
    Sticks sticks;

    explicit MenuRig(const std::vector<std::string>& lines) {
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
    void point(const Sticks& where) {
        sticks = where;
        step();
    }
    void centre() { point(Sticks{}); }
    DualSenseInputState output(std::uint16_t buttons = 0) const {
        DualSenseInputState state;
        state.buttons = buttons;
        state.lx = sticks.lx;
        state.ly = sticks.ly;
        state.rx = sticks.rx;
        state.ry = sticks.ry;
        engine.compose(state);
        return state;
    }
    // Once back inside the zone, the stick reaches the game again.
    bool stickLive() {
        centre();
        sticks = aim(90);
        step();
        return output().rx == 255;
    }
};

// A menu "m" opened by L1, with `items` entries running a1, a2, ...
std::vector<std::string> ring(int items, const std::string& options = "",
                              const std::string& opener = "MAP L1 single menu:m") {
    std::vector<std::string> lines{opener, "MENU m " + options};
    for (int i = 1; i <= items; ++i) {
        lines.push_back("ITEM m " + std::to_string(i) + " run:a" + std::to_string(i));
    }
    return lines;
}

void parsing() {
    const auto plain = profile(ring(3));
    const auto& menu = plain->menus.at(0);
    assert(!menu.toggle && menu.rightStick && menu.zone == 35 && !menu.runOnButton);
    assert(menu.apply == 0 && menu.back == 1 && menu.closeAfter && !menu.keep);
    assert(menu.subDelayMs == 300 && menu.items.size() == 3 && !menu.subByDelay);
    assert(profile(ring(3, "subopen=delay"))->menus.at(0).subByDelay);
    assert(!profile(ring(3, "subopen=button"))->menus.at(0).subByDelay);
    const auto fails = [](std::vector<std::string> lines) {
        ParseError error;
        assert(!parseProfile(lines, 1, 20U, error));
        assert(error.line >= 1 && !error.text.empty());
    };
    fails(ring(2));
    fails(ring(3, "", "MAP L1 single menu:other"));
    fails(ring(3, "", "MAP L1 single menu:m turbo=100"));
    fails(ring(3, "", "MAP L1 single menu:m toggle=1"));
    for (const char* bad : {"mode=x", "zone=9", "zone=91", "subdelay=2001", "apply=Mute",
                            "apply=Circle", "back=M3", "stick=up", "close=2", "what=1",
                            "subopen=x", "subopen=1"}) {
        fails(ring(3, bad));
    }
    const auto with = [](std::vector<std::string> extra) {
        auto lines = ring(3);
        lines.insert(lines.end(), extra.begin(), extra.end());
        return lines;
    };
    fails(with({"MENU m"}));
    fails(with({"ITEM m 5 none"}));
    fails(with({"ITEM m 3 none"}));
    fails(with({"ITEM m 17 none"}));
    fails(with({"ITEM m 4 menu:m"}));
    fails(with({"ITEM m 4 sub"}));
    fails(with({"ITEM m 4 sub turbo=100"}));
    fails(with({"SUBITEM m 1 1 none"}));
    fails(with({"ITEM m 4 sub", "SUBITEM m 4 2 none"}));
    fails(with({"ITEM m 4 sub", "SUBITEM m 4 9 none"}));
    fails(with({"ITEM other 1 none"}));
    fails({"MAP L1 single type:ps5"});
    std::vector<std::string> many;
    for (int m = 0; m < 17; ++m) many.push_back("MENU m" + std::to_string(m));
    fails(many);
    // Entries may come before their MENU line, and SUBITEMs before the ITEM.
    auto lines = std::vector<std::string>{"SUBITEM m 4 1 type:xbox", "ITEM m 4 sub"};
    const auto rest = ring(3);
    lines.insert(lines.end(), rest.begin(), rest.end());
    assert(profile(lines)->menus.at(0).items.at(3).sub.size() == 1);
}

void everySize() {
    for (int n = 3; n <= 16; ++n) {
        for (int i = 1; i <= n; ++i) {
            MenuRig rig(ring(n));
            rig.hold({"L1"});
            assert(rig.sink.takeMenu() == "OPEN m 7");
            rig.point(aim((i - 1) * 360.0 / n));
            assert(rig.sink.takeMenu() == "AT " + std::to_string(i) + " 0");
            assert(rig.output().rx == 128 && rig.output().ry == 128);
            rig.hold({});
            assert(rig.sink.takeMenu() == "FIRED " + std::to_string(i) + " 0; CLOSE");
            assert(rig.sink.take() == "run a" + std::to_string(i) + " 7");
        }
    }
}

void edges() {
    const auto at = [](double degrees, unsigned count, unsigned current) {
        return stickSector(aim(degrees), true, count, current);
    };
    assert(at(44, 4, 0) == 1 && at(46, 4, 0) == 2 && at(314, 4, 0) == 4 && at(316, 4, 0) == 1);
    assert(at(48, 4, 1) == 1 && at(50, 4, 1) == 2 && at(42, 4, 2) == 2 && at(40, 4, 2) == 1);
    // A sector of 22.5 degrees: 4 degrees past its edge.
    assert(at(15, 16, 1) == 1 && at(16, 16, 1) == 2);

    MenuRig rig(ring(4, "subopen=delay")); // where a centred stick clears
    rig.hold({"L1"});
    rig.sink.takeMenu();
    rig.point(aim(0, 0.33));
    assert(rig.sink.takeMenu().empty());
    rig.point(aim(0, 0.37));
    assert(rig.sink.takeMenu() == "AT 1 0");
    rig.point(aim(0, 0.32));
    assert(rig.sink.takeMenu().empty());
    rig.point(aim(0, 0.28));
    assert(rig.sink.takeMenu() == "AT 0 0");
    rig.hold({});
    assert(rig.sink.takeMenu() == "CLOSE" && rig.sink.take().empty());
}

// Every combination of mode, run, close and keep.
void runSettings() {
    for (int bits = 0; bits < 32; ++bits) {
        const bool toggle = bits & 1, button = bits & 2, close = bits & 4, keep = bits & 8;
        const bool delay = bits & 16;
        MenuRig rig(ring(4, std::string("mode=") + (toggle ? "toggle" : "hold") +
                                " run=" + (button ? "button" : "release") +
                                " close=" + (close ? "1" : "0") + " keep=" + (keep ? "1" : "0") +
                                " subopen=" + (delay ? "delay" : "button")));
        rig.hold({"L1"});
        if (toggle) rig.hold({});
        rig.sink.takeMenu();
        rig.point(aim(90));
        assert(rig.sink.takeMenu() == "AT 2 0");
        rig.centre();
        const bool centreRuns = toggle && !button;
        // With subopen=button every entry stays lit for Apply.
        const bool lit = (keep || !delay) && !centreRuns;
        if (centreRuns) {
            assert(rig.sink.take() == "run a2 7");
            assert(rig.sink.takeMenu() ==
                   (close ? "FIRED 2 0; CLOSE" : "FIRED 2 0; AT 0 0"));
        } else {
            assert(rig.sink.take().empty());
            assert(rig.sink.takeMenu() == (lit ? "" : "AT 0 0"));
        }
        if (!toggle) {
            rig.hold({});
            const bool runs = !button && keep;
            assert(rig.sink.take() == (runs ? "run a2 7" : ""));
            assert(!rig.engine.menuOpen());
        } else if (!(centreRuns && close)) {
            assert(rig.engine.menuOpen());
            rig.hold({"L1"});
            rig.hold({});
            assert(!rig.engine.menuOpen() && rig.sink.take().empty());
        }
        rig.sink.takeMenu();
        assert(rig.stickLive() && rig.sink.idle());

        // Apply runs it in every combination.
        rig.centre();
        rig.hold({"L1"});
        if (toggle) rig.hold({});
        rig.point(aim(180));
        rig.sink.takeMenu();
        rig.hold(toggle ? std::initializer_list<const char*>{"Cross"}
                        : std::initializer_list<const char*>{"L1", "Cross"});
        assert(rig.sink.take() == "run a3 7");
        assert(rig.sink.takeMenu() == (close ? "FIRED 3 0; CLOSE" : "FIRED 3 0"));
        assert((rig.output(button::kCross).buttons & button::kCross) == 0);
        assert(rig.engine.menuOpen() == !close);
        // Letting go or centring does not run it a second time.
        rig.centre();
        rig.hold({});
        assert(rig.sink.take().empty());
    }
}

void submenu() {
    const std::vector<std::string> lines{
        "MAP L1 single menu:m", "MENU m mode=toggle run=button close=0 subopen=delay",
        "ITEM m 1 run:a", "ITEM m 2 sub", "ITEM m 3 run:c",
        "SUBITEM m 2 1 run:one", "SUBITEM m 2 2 run:two", "SUBITEM m 2 3 run:three"};
    MenuRig rig(lines);
    rig.hold({"L1"});
    rig.hold({});
    rig.sink.takeMenu();
    rig.point(aim(120));
    assert(rig.sink.takeMenu() == "AT 2 0");
    rig.step(298);
    assert(rig.sink.takeMenu().empty());
    rig.step(3);
    assert(rig.sink.takeMenu() == "SUB 2");
    // Nothing until the stick leaves the sector it is in.
    rig.step(50);
    assert(rig.sink.takeMenu().empty());
    rig.point(aim(0));
    assert(rig.sink.takeMenu() == "AT 2 1");
    rig.hold({"Cross"});
    rig.hold({});
    assert(rig.sink.take() == "run one 7" && rig.sink.takeMenu() == "FIRED 2 1");
    rig.hold({"Circle"});
    assert(rig.sink.takeMenu() == "SUB 0; AT 0 0");
    rig.hold({});
    rig.step(400);
    assert(rig.sink.takeMenu().empty()); // does not reopen under a still stick
    rig.point(aim(120));
    assert(rig.sink.takeMenu() == "AT 2 0");
    rig.hold({"Cross"}); // at once
    assert(rig.sink.takeMenu() == "SUB 2" && rig.sink.take().empty());
    rig.hold({});
    rig.centre(); // arms
    rig.point(aim(120));
    assert(rig.sink.takeMenu() == "AT 2 2");
    rig.hold({"Circle"});
    rig.hold({});
    rig.hold({"Circle"});
    assert(rig.sink.takeMenu() == "SUB 0; AT 0 0; CLOSE");
    assert((rig.output(button::kCircle).buttons & button::kCircle) == 0);
    rig.hold({});
    assert((rig.output(button::kCircle).buttons & button::kCircle) != 0);

    // Held, run on release: an entry runs, the sub item itself does not.
    auto held = lines;
    held[1] = "MENU m subopen=delay subdelay=100";
    for (const bool inside : {false, true}) {
        MenuRig h(held);
        h.hold({"L1"});
        h.point(aim(120));
        if (inside) {
            h.step(120);
            h.centre();
            h.point(aim(240));
        }
        h.hold({});
        assert(h.sink.take() == (inside ? "run three 7" : ""));
        assert(!h.engine.menuOpen());
    }
}

std::vector<std::string> nested(const std::string& options) {
    return {"MAP L1 single menu:m", "MENU m " + options,
            "ITEM m 1 run:a", "ITEM m 2 sub", "ITEM m 3 run:c",
            "SUBITEM m 2 1 run:one", "SUBITEM m 2 2 run:two", "SUBITEM m 2 3 run:three"};
}

// An entry lit by a stick that is back in the middle: Apply runs it, letting go
// of the opening button cancels unless keep=1.
void centredEntriesWaitForApply() {
    for (const bool keep : {false, true}) {
        for (const bool inside : {false, true}) {
            MenuRig rig(nested(keep ? "keep=1" : ""));
            rig.hold({"L1"});
            if (inside) {
                rig.point(aim(120));
                rig.hold({"L1", "Cross"});
                rig.hold({"L1"});
                rig.centre();
                rig.point(aim(240));
            } else {
                rig.point(aim(0));
            }
            rig.sink.takeMenu();
            rig.centre();
            rig.step(500);
            assert(rig.sink.takeMenu().empty() && rig.sink.take().empty());
            rig.hold({});
            assert(rig.sink.take() == (keep ? (inside ? "run three 7" : "run a 7") : ""));
            assert(!rig.engine.menuOpen());

            MenuRig apply(nested(keep ? "keep=1" : ""));
            apply.hold({"L1"});
            apply.point(aim(0));
            apply.centre();
            apply.hold({"L1", "Cross"});
            assert(apply.sink.take() == "run a 7");
            apply.hold({});
            assert(apply.sink.take().empty());
        }
    }
}

// subopen=button, the default: Apply opens, resting and centring never do.
void submenuByButton() {
    for (const char* options : {"", "subdelay=0", "keep=1", "run=button",
                                "mode=toggle", "mode=toggle keep=1", "mode=toggle run=button"}) {
        const bool toggle = std::string(options).find("toggle") != std::string::npos;
        MenuRig rig(nested(options));
        rig.hold({"L1"});
        if (toggle) rig.hold({});
        rig.sink.takeMenu();
        rig.point(aim(120));
        assert(rig.sink.takeMenu() == "AT 2 0");
        rig.step(1000);
        rig.point(aim(120, 0.5));
        rig.centre();
        rig.step(1000);
        assert(rig.sink.takeMenu().empty() && rig.engine.menuOpen());
        // Another entry takes over, and the sub entry can be taken again.
        rig.point(aim(0));
        assert(rig.sink.takeMenu() == "AT 1 0");
        rig.point(aim(120));
        assert(rig.sink.takeMenu() == "AT 2 0");
        rig.centre();
        const auto apply = toggle ? mask({"Cross"}) : mask({"L1", "Cross"});
        rig.down = apply;
        rig.step();
        assert(rig.sink.takeMenu() == "SUB 2" && rig.sink.take().empty());
        // Apply is still held: the first aim highlights at once and runs nothing.
        rig.step(500);
        rig.point(aim(0));
        assert(rig.sink.takeMenu() == "AT 2 1" && rig.sink.take().empty());
    }

    // Held, run on release, after Apply with the stick centred.
    MenuRig rig(nested(""));
    rig.hold({"L1"});
    rig.point(aim(120));
    rig.centre();
    rig.hold({"L1", "Cross"});
    rig.hold({"L1"});
    rig.point(aim(240));
    rig.hold({});
    assert(rig.sink.take() == "run three 7" && !rig.engine.menuOpen());

    // Apply with the stick still aimed: nothing is lit until it moves.
    rig.hold({"L1"});
    rig.sink.takeMenu();
    rig.point(aim(120));
    rig.hold({"L1", "Cross"});
    assert(rig.sink.takeMenu() == "AT 2 0; SUB 2");
    rig.hold({"L1"});
    rig.step(400);
    assert(rig.sink.takeMenu().empty());
    rig.hold({});
    assert(rig.sink.take().empty() && !rig.engine.menuOpen());

    // Letting go on a lit sub entry runs nothing, with Apply in the same report or not.
    for (const bool apply : {false, true}) {
        rig.centre();
        rig.hold({"L1"});
        rig.point(aim(120));
        rig.centre();
        rig.sink.takeMenu();
        if (apply) rig.hold({"Cross"});
        else rig.hold({});
        assert(rig.sink.takeMenu() == "CLOSE" && rig.sink.take().empty());
        assert(!rig.engine.menuOpen());
        rig.hold({});
    }

    // Back closes from a lit sub entry, and returns from inside one.
    rig.hold({"L1"});
    rig.point(aim(120));
    rig.centre();
    rig.sink.takeMenu();
    rig.hold({"L1", "Circle"});
    assert(rig.sink.takeMenu() == "CLOSE");
}

void openers() {
    struct Case {
        std::string map;
        bool held;
    };
    for (const auto& c : std::vector<Case>{{"MAP L1 single menu:m", true},
                                           {"MAP L1 start menu:m", false},
                                           {"MAP L1 start menu:m hold=1", true},
                                           {"MAP L1 long menu:m", true},
                                           {"MAP L1 double menu:m", true},
                                           {"MAP L1+R1 single menu:m", true},
                                           {"MAP L1 release menu:m", false}}) {
        MenuRig rig(ring(4, "", c.map));
        const bool chord = c.map.find('+') != std::string::npos;
        const auto press = [&] {
            if (chord) rig.hold({"L1", "R1"});
            else rig.hold({"L1"});
        };
        press();
        if (c.map.find("double") != std::string::npos) {
            rig.hold({});
            rig.step(20);
            press();
        }
        if (c.map.find("long") != std::string::npos) rig.step(320);
        if (c.map.find("release") != std::string::npos) rig.hold({});
        assert(rig.engine.menuOpen());
        // Only the implicit function of a non-timed button had already acted.
        rig.point(aim(90));
        rig.hold({});
        rig.step(400);
        assert(rig.engine.menuOpen() == !c.held);
        assert(rig.sink.take() == (c.held ? "run a2 7" : ""));
        if (!c.held) {
            // Triggering it again closes it and runs nothing.
            rig.centre();
            assert(rig.sink.take() == "run a2 7");
            assert(!rig.engine.menuOpen());
            press();
            rig.hold({});
            assert(rig.engine.menuOpen());
            press();
            assert((rig.output().buttons & button::kL1) == 0);
            rig.hold({});
            assert(!rig.engine.menuOpen() && rig.sink.take().empty());
        }
        assert(rig.stickLive() && rig.sink.idle());
    }
    // The mode button's tap toggles it.
    MenuRig mode({});
    mode.engine.setProfile(profile(ring(4, "", "MAP M3 single menu:m"), 20U));
    mode.engine.modeTap(20, mode.now);
    mode.step();
    assert(mode.engine.menuOpen());
    mode.engine.modeTap(20, mode.now);
    mode.step();
    assert(!mode.engine.menuOpen());
    // Without an overlay nothing opens.
    MenuRig off(ring(4));
    off.engine.setOverlay(false);
    off.hold({"L1"});
    assert(!off.engine.menuOpen() && off.sink.takeMenu().empty() && off.stickLive());
}

void stickAfterClose() {
    MenuRig rig(ring(4, "stick=left"));
    rig.hold({"L1"});
    rig.point(aim(90, 1.0, false));
    assert(rig.output().lx == 128);
    rig.hold({});
    assert(rig.output().lx == 128);
    rig.point(aim(90, 0.33, false));
    assert(rig.output().lx == 128);
    rig.point(aim(90, 0.2, false));
    assert(rig.output().lx == rig.sticks.lx);
    rig.point(aim(90, 1.0, false));
    assert(rig.output().lx == 255);
    // The other stick is never touched.
    rig.hold({"L1"});
    assert(rig.stickLive());
}

void aimingWhenOpened() {
    // Being let go to centre runs entries here, so an aimed stick must move first.
    MenuRig rig(ring(4, "mode=toggle"));
    rig.point(aim(90));
    rig.hold({"L1"});
    rig.hold({});
    rig.sink.takeMenu();
    rig.centre();
    assert(rig.sink.takeMenu().empty() && rig.sink.take().empty());
    rig.point(aim(90));
    rig.centre();
    assert(rig.sink.take() == "run a2 7");
}

void hiddenButtonsAndOutputs() {
    const std::vector<std::string> lines{
        "MAP L1 single menu:m", "MAP Cross single key:58", "MAP Circle release key:59",
        "MENU m close=0", "ITEM m 1 pad:L1", "ITEM m 2 key:41 turbo=100",
        "ITEM m 3 key:42 toggle=1", "ITEM m 4 type:xbox"};
    MenuRig rig(lines);
    // Apply and Back already held: their mappings let go without firing.
    rig.hold({"Cross", "Circle"});
    assert(rig.sink.take() == "+58");
    rig.hold({"Cross", "Circle", "L1"});
    assert(rig.sink.take() == "-58");
    assert(rig.output(button::kCircle).buttons == 0);
    rig.hold({"L1"});
    assert(rig.sink.take().empty() && rig.engine.menuOpen()); // held Back did not close

    // pad: from the hidden opening button still reaches the game.
    rig.point(aim(0));
    rig.hold({"L1", "Cross"});
    rig.step(100);
    assert(rig.output().buttons == button::kL1);
    rig.hold({"L1"});
    assert(rig.output().buttons == 0);

    rig.point(aim(90));
    rig.hold({"L1", "Cross"});
    rig.step(249);
    assert(rig.sink.take() == "+41 -41 +41 -41 +41");
    rig.hold({"L1"});
    assert(rig.sink.take() == "-41" && rig.sink.idle());

    rig.point(aim(180));
    rig.hold({"L1", "Cross"});
    rig.hold({"L1"});
    assert(rig.sink.take() == "+42");
    rig.point(aim(270));
    rig.hold({"L1", "Cross"});
    assert(rig.sink.take() == "type 3");
    rig.hold({"L1"});
    // Apply already ran it: letting go runs nothing more; the toggle stays.
    rig.hold({});
    assert(rig.sink.take().empty() && !rig.engine.menuOpen() && !rig.sink.idle());
    rig.engine.releaseAll();
    assert(rig.sink.take() == "-42" && rig.sink.idle());

    // With close=1 the output lasts as long as Apply does.
    auto closing = lines;
    closing[3] = "MENU m";
    MenuRig c(closing);
    c.hold({"L1"});
    c.point(aim(0));
    c.hold({"L1", "Cross"});
    assert(!c.engine.menuOpen());
    c.hold({"Cross"});
    c.step(200);
    assert(c.output(button::kCross).buttons == button::kL1);
    c.hold({});
    c.step(50);
    assert(c.output().buttons == 0);
    // Hidden until released, then normal again.
    c.hold({"Cross"});
    assert(c.sink.take() == "+58");
}

void closingReasons() {
    for (int reason = 0; reason < 7; ++reason) {
        MenuRig rig({"MAP L1 single menu:m", "MENU m close=0", "ITEM m 1 key:41",
                     "ITEM m 2 run:b", "ITEM m 3 none"});
        rig.hold({"L1"});
        rig.point(aim(0));
        rig.hold({"L1", "Cross"});
        assert(rig.sink.take() == "+41");
        rig.sink.takeMenu();
        if (reason == 0) rig.engine.stop();
        if (reason == 1) rig.engine.setProfile(profile(ring(3)));
        if (reason == 2) rig.engine.setProfile(nullptr);
        if (reason == 3) rig.engine.releaseAll(); // loss, type switch, shutdown
        if (reason == 4) rig.engine.setOverlay(false);
        if (reason == 5) { // the combo, while the menu is open
            rig.hold({"Create", "Options", "L1", "R1"});
            rig.step(501);
            assert(rig.engine.stopped() && rig.engine.emergencyStops() == 1);
        }
        if (reason == 6) rig.hold({"L1", "Circle"});
        assert(!rig.engine.menuOpen() && rig.sink.takeMenu() == "CLOSE");
        rig.step(5);
        assert(rig.sink.take() == "-41");
        // Stopped passes plain input at once.
        if (reason == 0 || reason == 5) assert(rig.output().ry == 0);
        else assert(rig.output().ry == 128);
        rig.hold({});
        rig.centre();
        assert(rig.stickLive() && rig.sink.idle());
    }
}

void identicalWithoutMenu() {
    auto lines = ring(8);
    lines[0] = "MAP M1 single menu:m";
    MenuRig rig(lines);
    std::mt19937 random(3);
    for (int i = 0; i < 5000; ++i) {
        rig.sticks = {static_cast<std::uint8_t>(random()), static_cast<std::uint8_t>(random()),
                      static_cast<std::uint8_t>(random()), static_cast<std::uint8_t>(random())};
        rig.down = random() & 0x3FFFF;
        rig.step();
        DualSenseInputState state;
        state.lx = rig.sticks.lx;
        state.ly = rig.sticks.ly;
        state.rx = rig.sticks.rx;
        state.ry = rig.sticks.ry;
        state.buttons = static_cast<std::uint16_t>(random());
        state.l2 = static_cast<std::uint8_t>(random());
        auto composed = state;
        rig.engine.compose(composed);
        assert(composed == state);
    }
}

void fuzz() {
    std::mt19937 random(20261231);
    const auto pick = [&random](std::initializer_list<const char*> values) {
        return std::string(*(values.begin() + random() % values.size()));
    };
    const std::initializer_list<const char*> actions{
        "none", "pad:L1", "pad:Cross+R2", "key:41", "key:11+42", "mouse:left", "wheel:up",
        "run:x", "type:save", "type:ds4x"};
    for (int round = 0; round < 400; ++round) {
        std::vector<std::string> lines{
            "MENU m mode=" + pick({"hold", "toggle"}) + " run=" + pick({"release", "button"}) +
            " close=" + pick({"0", "1"}) + " keep=" + pick({"0", "1"}) + " subdelay=" +
            pick({"0", "20", "300"}) + " subopen=" + pick({"button", "delay"}) + " apply=" + pick({"Cross", "L2", "M1"}) +
            " back=" + pick({"Circle", "R2"})};
        const auto action = [&] {
            auto text = pick(actions);
            if (text == "type:ds4x") text = "type:xbox";
            if (random() % 4 == 0) text += " toggle=1";
            else if (random() % 4 == 0) text += " turbo=40";
            return text;
        };
        const int items = 3 + static_cast<int>(random() % 5);
        for (int i = 1; i <= items; ++i) {
            const auto name = "ITEM m " + std::to_string(i) + ' ';
            if (random() % 3 == 0) {
                lines.push_back(name + "sub");
                for (int s = 1; s <= 1 + static_cast<int>(random() % 3); ++s) {
                    lines.push_back("SUBITEM m " + std::to_string(i) + ' ' + std::to_string(s) +
                                    ' ' + action());
                }
            } else {
                lines.push_back(name + action());
            }
        }
        lines.push_back("MAP " + pick({"L1", "R1", "Square", "L1+R1"}) + ' ' +
                        pick({"single", "start", "long", "release"}) + " menu:m");
        lines.push_back("MAP Triangle single menu:m");
        lines.push_back("MAP Cross single key:43");
        lines.push_back("MAP M2 single switcher");
        lines.push_back("MAP M3+R1 single switcher");
        lines.push_back("MAP M3+L2 long key:12");
        lines.push_back("MAP DpadUp single key:12");
        lines.push_back("TIMING long=80");
        MenuRig rig(lines);
        rig.engine.setProfile(profile(lines, 20U));
        for (int i = 0; i < 600; ++i) {
            if (random() % 4 == 0) {
                rig.down ^= sourceBit(std::array<unsigned, 12>{0, 1, 2, 3, 4, 5, 6, 14, 17,
                                                               18, 19, 20}[random() % 12]);
            }
            if (random() % 5 == 0) {
                rig.sticks = random() % 3 == 0 ? Sticks{}
                                               : aim(random() % 360, (random() % 100) / 90.0);
            }
            if (random() % 300 == 0) rig.engine.setOverlay(random() % 2 == 0);
            if (random() % 500 == 0) rig.engine.releaseAll();
            if (random() % 700 == 0) rig.engine.stop();
            if (random() % 100 == 0) rig.engine.resume();
            rig.step(1 + static_cast<int>(random() % 60));
            rig.sink.log.clear();
            rig.sink.menus.clear();
        }
        rig.down = 0;
        rig.sticks = {};
        rig.step(1500);
        rig.engine.setOverlay(false);
        rig.engine.resume();
        rig.step(100);
        rig.engine.releaseAll();
        assert(rig.sink.idle() && !rig.engine.menuOpen() && !rig.engine.hidesStick());
        assert(rig.stickLive());
        assert(rig.output().buttons == 0 && rig.output().dpad == 0);
        // PS is never mapped here.
        assert(rig.output(button::kPs).buttons == button::kPs);
    }
}

class NullInjector final : public InputInjector {
public:
    bool send(const OutputEvent&) noexcept override { return true; }
};

struct Loop {
    MappingRuntime runtime{std::nullopt, std::make_unique<NullInjector>()};
    MappingRuntime::Clock::time_point now{std::chrono::seconds(100)};
    PhysicalRawButtons raw{};
    Sticks sticks;

    Loop() {
        raw.valid = true;
        runtime.clientConnected();
        send("HELLO 1");
        take();
    }
    void send(const std::string& line) { runtime.clientData(line + "\n"); }
    void load(const std::vector<std::string>& lines) {
        send("PROFILE BEGIN 1");
        for (const auto& line : lines) send(line);
        send("PROFILE END 1");
        runtime.poll();
    }
    DualSenseInputState step() {
        now += 1ms;
        DualSenseInputState state;
        state.buttons = raw.physical;
        state.lx = sticks.lx;
        state.ly = sticks.ly;
        state.rx = sticks.rx;
        state.ry = sticks.ry;
        runtime.poll();
        runtime.process(state, raw, {}, now);
        return state;
    }
    // The lines for the client, without HELD.
    std::string take() {
        runtime.poll();
        runtime.flushOutput();
        std::string all, line;
        std::uint64_t ticket = 0;
        while (runtime.outgoing().pop(line, ticket)) {
            if (!line.starts_with("HELD")) all += line;
            runtime.outgoing().markWritten(ticket);
        }
        return all;
    }
};

void channel() {
    Loop loop;
    auto lines = ring(3, "stick=left");
    lines[2] = "ITEM m 1 type:dualshock4";
    lines[3] = "ITEM m 2 type:save";
    lines.push_back("STICKSWAP 1");
    loop.load(lines);
    assert(loop.take() == "PROFILE OK 1\n");

    // Off until the client says it can draw.
    loop.raw.physical = button::kL1;
    loop.step();
    assert(loop.take().empty());
    loop.raw.physical = 0;
    loop.step();
    loop.send("OVERLAY ON");

    // The physical left stick is the menu's; with swapped sticks the game's right one.
    loop.raw.physical = button::kL1;
    loop.sticks = aim(0, 1.0, false);
    loop.sticks.rx = 200;
    auto state = loop.step();
    assert(loop.take() == "MENU OPEN m 1\nMENU AT 1 0\n");
    assert(state.rx == 128 && state.ry == 128 && state.lx == 200);
    loop.raw.physical = 0;
    state = loop.step();
    assert(loop.take() == "MENU FIRED 1 0\nMENU CLOSE\n" && state.ry == 128);
    auto type = loop.runtime.takeTypeRequest();
    assert(type.requested == asb::controller::ControllerType::DualShock4 && !type.saveRequested);
    assert(!loop.runtime.takeTypeRequest().requested);

    // CLEAR does not let the stick jump.
    loop.send("CLEAR");
    state = loop.step();
    assert(state.lx == 128 && state.ly == 128 && state.rx == 200); // no swap any more
    loop.sticks = {};
    loop.step();
    loop.sticks = aim(0, 1.0, false);
    assert(loop.step().ly == 0);
    loop.take();

    for (const bool disconnect : {false, true}) {
        loop.load(lines);
        loop.send("OVERLAY ON");
        loop.sticks = {};
        loop.raw.physical = button::kL1;
        loop.step();
        assert(loop.runtime.takeTypeRequest().saveRequested == false);
        loop.take();
        if (disconnect) {
            loop.runtime.clientDisconnected();
            loop.runtime.clientConnected();
            loop.runtime.poll();
            loop.send("HELLO 1");
        } else {
            loop.send("OVERLAY OFF");
        }
        const auto said = loop.take();
        assert(said.find("MENU CLOSE\n") != std::string::npos);
        assert(said.find("FIRED") == std::string::npos);
        // Off again for the new connection.
        loop.raw.physical = 0;
        loop.step();
        loop.raw.physical = button::kL1;
        loop.step();
        assert(loop.take().find("MENU OPEN") == std::string::npos);
        loop.raw.physical = 0;
        loop.step();
    }

    // MENU lines survive a full queue.
    OutgoingQueue queue;
    queue.setConnected(true);
    for (std::size_t i = 0; i < OutgoingQueue::kCapacity; ++i) {
        queue.push("x", OutgoingQueue::Kind::Other);
    }
    assert(queue.push("MENU CLOSE", OutgoingQueue::Kind::Menu) != 0);
}

} // namespace

int main() {
    quietFailures();
    parsing();
    everySize();
    edges();
    runSettings();
    submenu();
    submenuByButton();
    centredEntriesWaitForApply();
    openers();
    stickAfterClose();
    aimingWhenOpened();
    hiddenButtonsAndOutputs();
    closingReasons();
    identicalWithoutMenu();
    fuzz();
    channel();
    std::puts("mapping_menu ok");
    return 0;
}
