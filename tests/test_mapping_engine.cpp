#include "mapping_test_support.h"

#include <random>

using namespace test;
using namespace asb::mapping;

namespace {

void passThrough() {
    Rig rig({"MAP M1 single key:41"});
    rig.set({"Cross", "DpadUp"});
    auto state = pressing(button::kCross, 0x01);
    state.l2 = 77;
    state.lx = 12;
    assert(rig.output(state) == state);
    assert(rig.sink.take().empty());
}

void simpleSingle() {
    Rig rig({"MAP M1 single key:11+10+1B", "MAP Cross single pad:Circle", "MAP L1 single none"});
    rig.set({"M1"});
    assert(rig.sink.take() == "+11 +10 +1B");
    rig.wait(2000ms);
    rig.set(0);
    assert(rig.sink.take() == "-1B -10 -11");

    rig.set({"Cross", "L1"});
    assert(rig.output(pressing(button::kCross | button::kL1)).buttons == button::kCircle);
    rig.set(0);
    assert(rig.output().buttons == 0);
}

void longPress() {
    Rig rig({"MAP M1 long key:42", "MAP M1 single key:41"});
    rig.set({"M1"});
    rig.wait(299ms);
    assert(rig.sink.take().empty());
    rig.wait(1ms);
    assert(rig.sink.take() == "+42");
    rig.wait(500ms);
    rig.set(0);
    assert(rig.sink.take() == "-42");

    // Released one millisecond early: a short tap.
    rig.set({"M1"});
    rig.wait(298ms);
    rig.set(0);
    assert(rig.sink.take() == "+41");
    rig.wait(39ms);
    assert(rig.sink.take().empty());
    rig.wait(1ms);
    assert(rig.sink.take() == "-41");

    // Released exactly at the limit counts as long.
    rig.set({"M1"});
    rig.wait(299ms);
    rig.set(0);
    rig.wait(100ms);
    assert(rig.sink.take() == "+42 -42");
}

void multiPress() {
    Rig rig({"MAP M1 single key:41", "MAP M1 double key:42", "MAP M1 triple key:43"});
    const auto tap = [&] {
        rig.set({"M1"});
        rig.set(0);
    };
    tap();
    rig.wait(249ms);
    assert(rig.sink.take().empty());
    rig.wait(1ms);
    assert(rig.sink.take() == "+41");
    rig.wait(100ms);
    assert(rig.sink.take() == "-41");

    tap();
    rig.wait(200ms);
    tap();
    rig.wait(400ms);
    assert(rig.sink.take() == "+42 -42");

    tap();
    tap();
    rig.set({"M1"}); // highest count: decided at once and held
    assert(rig.sink.take() == "+43");
    rig.wait(600ms);
    rig.set(0);
    assert(rig.sink.take() == "-43");

    tap();
    rig.wait(250ms); // too late for a double
    tap();
    rig.wait(400ms);
    assert(rig.sink.take() == "+41 -41 +41 -41");
}

void doubleWithoutSingle() {
    // Cross keeps its own function.
    Rig rig({"MAP Cross double key:42"});
    rig.set({"Cross"});
    assert(rig.output(pressing(button::kCross)).buttons == 0);
    rig.set(0);
    rig.wait(250ms);
    assert(rig.output().buttons == button::kCross);
    rig.wait(40ms);
    assert(rig.output().buttons == 0);
}

void startAndRelease() {
    Rig rig({"MAP M1 start key:41", "MAP M1 release key:42", "MAP M2 start key:43 hold=1"});
    rig.set({"M1"});
    assert(rig.sink.take() == "+41");
    rig.wait(40ms);
    assert(rig.sink.take() == "-41");
    rig.wait(500ms);
    rig.set(0);
    assert(rig.sink.take() == "+42");
    rig.wait(40ms);
    assert(rig.sink.take() == "-42");

    rig.set({"M2"});
    rig.wait(500ms);
    assert(rig.sink.take() == "+43");
    rig.set(0);
    assert(rig.sink.take() == "-43");

    // Release fires after a long press too.
    Rig both({"MAP M1 long key:41", "MAP M1 release key:42"});
    both.set({"M1"});
    both.wait(400ms);
    both.set(0);
    both.wait(100ms);
    assert(both.sink.take() == "+41 +42 -41 -42");
}

void turboAndToggle() {
    Rig rig({"MAP M1 single key:41 turbo=100", "MAP M2 single key:42 toggle=1",
             "MAP M3 single wheel:up turbo=100", "MAP M4 single run:app"});
    rig.set({"M1"});
    rig.wait(199ms);
    rig.set(0);
    assert(rig.sink.take() == "+41 -41 +41 -41");

    rig.set({"M2"});
    rig.set(0);
    rig.wait(1000ms);
    assert(rig.sink.take() == "+42");
    rig.set({"M2"});
    assert(rig.sink.take() == "-42");
    rig.set(0);

    rig.set({"M3"});
    rig.wait(250ms);
    rig.set(0);
    assert(rig.sink.take() == "w0 w0 w0");

    rig.set({"M4"});
    rig.wait(500ms);
    rig.set(0);
    rig.set({"M4"});
    rig.set(0);
    assert(rig.sink.take() == "run app 7 run app 7");
}

void sharedOutputs() {
    Rig rig({"MAP M1 single key:11+41", "MAP M2 single key:11+42", "MAP M3 single mouse:left",
             "MAP M4 single mouse:left"});
    rig.set({"M1"});
    rig.set({"M1", "M2"});
    rig.set({"M2"});
    assert(rig.sink.take() == "+11 +41 +42 -41");
    rig.set(0);
    assert(rig.sink.take() == "-42 -11");

    rig.set({"M3"});
    rig.set({"M3", "M4"});
    rig.set({"M4"});
    assert(rig.sink.take() == "+m0");
    rig.set(0);
    assert(rig.sink.take() == "-m0");

    Rig enter({"MAP M1 single key:0D", "MAP M2 single key:0Dn"});
    enter.set({"M1", "M2"});
    enter.set({"M2"});
    assert(enter.sink.take() == "+D +10D -D");
    enter.set(0);
    assert(enter.sink.take() == "-10D");
}

void shortcuts() {
    Rig rig({"MAP M1 single key:41", "MAP M2 single key:42", "MAP M1+M2 single key:43",
             "MAP M1+M2+M3 single key:44"});
    // Alone: delayed by the window, then held.
    rig.set({"M1"});
    rig.wait(60ms);
    assert(rig.sink.take().empty());
    rig.wait(1ms);
    assert(rig.sink.take() == "+41");
    rig.set(0);
    assert(rig.sink.take() == "-41");

    // A quick tap inside the window still arrives.
    rig.set({"M1"});
    rig.set(0);
    rig.wait(100ms);
    assert(rig.sink.take() == "+41 -41");

    // Exactly at the window's edge still combines; waits for the longer one.
    rig.set({"M2"});
    rig.wait(59ms);
    rig.set({"M1", "M2"});
    assert(rig.sink.take().empty());
    rig.wait(1ms);
    assert(rig.sink.take() == "+43");
    rig.set({"M1"});
    assert(rig.sink.take() == "-43");
    rig.wait(500ms); // M1 stays consumed until released
    rig.set(0);
    assert(rig.sink.take().empty());

    // The longest wins.
    rig.set({"M1", "M2"});
    rig.wait(30ms);
    rig.set({"M1", "M2", "M3"});
    assert(rig.sink.take() == "+44");
    rig.set(0);
    assert(rig.sink.take() == "-44");

    // A quick shortcut inside the window is not lost.
    rig.set({"M1", "M2"});
    rig.set(0);
    rig.wait(100ms);
    assert(rig.sink.take() == "+43 -43");

    // Past the window both act on their own.
    rig.set({"M1"});
    rig.wait(61ms);
    rig.set({"M1", "M2"});
    rig.wait(61ms);
    assert(rig.sink.take() == "+41 +42");
    rig.set(0);
}

void shortcutActivators() {
    Rig rig({"MAP M1+M2 long key:41", "MAP M1+M2 double key:42", "MAP M1+M2 start key:43",
             "MAP M1+M2 release key:44", "MAP M1+M2 single key:45", "MAP M1 release key:46"});
    rig.set({"M1", "M2"});
    rig.wait(299ms);
    assert(rig.sink.take() == "+43 -43");
    rig.wait(1ms);
    assert(rig.sink.take() == "+41");
    rig.set({"M2"}); // breaking the combination releases it
    rig.wait(100ms);
    assert(rig.sink.take() == "+44 -41 -44");
    rig.set(0);
    assert(rig.sink.take().empty()); // M1's own release never fired

    rig.set({"M1", "M2"});
    rig.set(0);
    rig.wait(100ms);
    rig.set({"M1", "M2"});
    assert(rig.sink.take().find("+42") != std::string::npos);
    rig.set(0);
    rig.wait(500ms);
    assert(rig.sink.idle());
}

void timeCountsFromRealPress() {
    Rig rig({"MAP M1 long key:41", "MAP M1+M2 single key:42"});
    rig.set({"M1"});
    rig.wait(299ms);
    assert(rig.sink.take().empty());
    rig.wait(1ms);
    assert(rig.sink.take() == "+41");
    rig.set(0);
}

void triggers() {
    Rig passive({"MAP L2+M1 single key:41"});
    auto state = pressing(0);
    state.l2 = 60;
    assert(passive.output(state) == state); // below the threshold: analog passes

    Rig rig({"MAP R2 release key:41"});
    rig.set({"R2"});
    state = pressing(button::kR2);
    state.r2 = 200;
    assert(rig.output(state) == state); // its own function stays analog
    rig.set(0);

    Rig mapped({"MAP L2 single key:41", "MAP M1 single pad:R2"});
    mapped.set({"L2", "M1"});
    state = pressing(button::kL2);
    state.l2 = 200;
    const auto output = mapped.output(state);
    assert(output.l2 == 0 && output.r2 == 255 && output.buttons == button::kR2);
}

void emergencyStop() {
    Rig rig({"MAP M1 single key:41", "MAP L1 single key:42", "STICK left inner=50"});
    rig.set({"M1", "Create", "Options", "L1", "R1"});
    rig.wait(499ms);
    assert(!rig.engine.stopped());
    rig.wait(1ms);
    assert(rig.engine.stopped() && rig.engine.emergencyStops() == 1);
    assert(rig.sink.idle() && rig.engine.blocked() == 0);
    (void)rig.sink.take();
    const auto state = pressing(button::kL1 | button::kR1);
    assert(rig.output(state) == state); // plain input passes through
    rig.set(0);
    rig.set({"M1", "L1"});
    assert(rig.sink.take().empty());

    rig.engine.resume();
    rig.set({"M1", "L1"});
    assert(rig.sink.take().empty()); // held over: wait for a release
    rig.set(0);
    rig.set({"M1"});
    assert(rig.sink.take() == "+41");

    rig.engine.stop();
    rig.engine.setProfile(profile({"MAP M1 single key:43"}));
    assert(!rig.engine.stopped()); // a new profile leaves the stopped state
}

void profileSwapWithHeldButtons() {
    Rig rig({"MAP M1 single key:41", "MAP Cross single pad:Circle"});
    rig.set({"M1", "Cross", "Square", "Triangle"});
    assert(rig.sink.take() == "+41");
    rig.engine.setProfile(profile({"MAP M1 single key:42", "MAP Square single none"}));
    assert(rig.sink.take() == "-41");
    rig.wait(500ms);
    assert(rig.sink.take().empty());
    // Cross was mapped, Square is mapped now; Triangle never was.
    const auto held = pressing(button::kCross | button::kSquare | button::kTriangle);
    assert(rig.output(held).buttons == button::kTriangle);
    rig.set(0);
    rig.set({"M1", "Cross"});
    assert(rig.sink.take() == "+42");
    assert(rig.output(pressing(button::kCross)).buttons == button::kCross);

    rig.engine.setProfile(nullptr);
    assert(rig.sink.take() == "-42" && rig.sink.idle());
    assert(rig.engine.blocked() == mask({"M1"}));

    rig.engine.setProfile(profile({"MAP M1 single key:43"}));
    rig.wait(10ms);
    assert(rig.sink.take().empty());
}

// A button held over a profile change stays blocked through a later release-all.
void blockedSurvivesReleaseAll() {
    Rig rig({"MAP Cross single key:41"});
    rig.set({"Cross"});
    rig.engine.setProfile(profile({}));
    rig.engine.releaseAll();
    rig.wait(5ms);
    assert(rig.output(pressing(button::kCross)).buttons == 0);
    rig.set(0);
    rig.set({"Cross"});
    assert(rig.output(pressing(button::kCross)).buttons == button::kCross);
}

void mutePadOutput() {
    Rig rig({"MAP M1 single pad:Mute+Cross", "MAP M2 single pad:Mute", "MAP M3 single pad:Mute toggle=1",
             "MAP M4 single pad:Mute turbo=100"});
    rig.set({"M1", "M2"});
    assert(rig.output().buttons == (button::kMute | button::kCross));
    rig.set({"M2"});
    assert(rig.output().buttons == button::kMute); // still held by M2
    rig.set(0);
    assert(rig.output().buttons == 0);

    rig.set({"M3"});
    rig.set(0);
    assert(rig.output().buttons == button::kMute);
    rig.engine.releaseAll();
    assert(rig.output().buttons == 0);

    rig.set({"M4"});
    assert(rig.output().buttons == button::kMute);
    rig.wait(50ms);
    assert(rig.output().buttons == 0);
    rig.wait(50ms);
    assert(rig.output().buttons == button::kMute);
    rig.set(0);

    // The controller's own mute bit is never removed.
    rig.set({"M2"});
    assert(rig.output(pressing(button::kMute)).buttons == button::kMute);
    rig.set(0);
    assert(rig.output(pressing(button::kMute)).buttons == button::kMute);
    rig.engine.setProfile(profile({"MAP Cross single none"}));
    assert(rig.output(pressing(button::kMute | button::kCross)).buttons == button::kMute);
}

void releaseAllPaths() {
    Rig rig({"MAP M1 single key:41 toggle=1", "MAP M2 long mouse:left", "MAP M3 single key:42 turbo=80"});
    rig.set({"M1", "M2", "M3"});
    rig.wait(310ms);
    rig.engine.releaseAll();
    assert(rig.sink.idle());
    rig.wait(500ms);
    assert(rig.sink.idle()); // still held: nothing comes back
    rig.set(0);
    rig.set({"M3"});
    assert(!rig.sink.idle());
    rig.engine.releaseAll();
    assert(rig.sink.idle());
}

bool shows(const Rig& rig, std::uint16_t buttons) {
    return rig.output(pressing(buttons)).buttons == buttons;
}

void backShortcutsDoNotDelay() {
    Rig rig({"MAP M1+Triangle single key:41"});
    // M1 up: Triangle acts in the same step.
    rig.set({"Triangle"});
    assert(shows(rig, button::kTriangle));
    // Triangle first, then M1: no shortcut.
    rig.wait(10ms);
    rig.set({"Triangle", "M1"});
    rig.wait(100ms);
    assert(shows(rig, button::kTriangle) && rig.sink.take().empty());
    rig.set(0);

    // A free back button counts for any length of time, and again and again.
    rig.set({"M1"});
    rig.wait(5000ms);
    for (int i = 0; i < 3; ++i) {
        rig.set({"M1", "Triangle"});
        assert(rig.sink.take() == "+41" && rig.output(pressing(button::kTriangle)).buttons == 0);
        rig.set({"M1"});
        assert(rig.sink.take() == "-41");
    }
    rig.set(0);
    assert(rig.sink.take().empty());

    // The same report completes it.
    rig.set({"M1", "Triangle"});
    assert(rig.sink.take() == "+41");
    rig.set(0);
    assert(rig.sink.take() == "-41");

    // An explicit none is no mapping.
    Rig none({"MAP M1 single none", "MAP M1+Triangle single key:41"});
    none.set({"M1"});
    none.wait(1000ms);
    none.set({"M1", "Triangle"});
    assert(none.sink.take() == "+41");
}

void backShortcutWithItsOwnMapping() {
    Rig rig({"MAP M1 single key:42", "MAP M1+Triangle single key:41"});
    rig.set({"M1"});
    rig.wait(59ms);
    rig.set({"M1", "Triangle"});
    assert(rig.sink.take() == "+41");
    rig.set(0);
    assert(rig.sink.take() == "-41");

    rig.set({"M1"});
    rig.wait(61ms);
    assert(rig.sink.take() == "+42");
    rig.set({"M1", "Triangle"});
    assert(shows(rig, button::kTriangle) && rig.sink.take().empty());
    rig.set(0);
    assert(rig.sink.take() == "-42");

    // M1 acting on its own ends the wait of a button held for a longer one.
    Rig longer({"MAP M1 single key:42", "MAP M1+Triangle+Circle single key:43"});
    longer.set({"M1"});
    longer.wait(30ms);
    longer.set({"M1", "Triangle"});
    assert(longer.output(pressing(button::kTriangle)).buttons == 0);
    longer.wait(31ms);
    assert(longer.sink.take() == "+42" && shows(longer, button::kTriangle));
}

void twoBackShortcuts() {
    Rig rig({"MAP M1+M2+Triangle single key:41"});
    rig.set({"M1"});
    rig.wait(500ms);
    rig.set({"M1", "Triangle"});
    assert(shows(rig, button::kTriangle));
    rig.set({"M1", "M2", "Triangle"}); // M2 came after Triangle
    rig.wait(100ms);
    assert(shows(rig, button::kTriangle) && rig.sink.take().empty());
    rig.set(0);

    rig.set({"M2"});
    rig.wait(2000ms);
    rig.set({"M1", "M2"});
    rig.wait(2000ms);
    rig.set({"M1", "M2", "Triangle"});
    assert(rig.sink.take() == "+41");
    rig.set(0);
    assert(rig.sink.take() == "-41");

    // One back button free, the other with its own mapping.
    Rig mixed({"MAP M2 single key:42", "MAP M1+M2+Triangle single key:41"});
    mixed.set({"M1"});
    mixed.wait(1000ms);
    mixed.set({"M1", "M2"});
    mixed.wait(20ms);
    mixed.set({"M1", "M2", "Triangle"});
    assert(mixed.sink.take() == "+41");
    mixed.set(0);
    mixed.sink.log.clear();
    mixed.set({"M1", "M2"});
    mixed.wait(61ms);
    mixed.set({"M1", "M2", "Triangle"});
    assert(mixed.sink.take() == "+42" && shows(mixed, button::kTriangle));
}

void longerBackShortcuts() {
    Rig rig({"MAP M1+Triangle single key:41", "MAP M1+M2+Triangle single key:42",
             "MAP M1+Triangle+Circle single key:43"});
    rig.set({"M1", "M2"});
    rig.wait(1000ms);
    rig.set({"M1", "M2", "Triangle"});
    rig.wait(60ms);
    assert(rig.sink.take() == "+42");
    rig.set(0);
    rig.sink.log.clear();

    // Waits only for Circle, which can still come.
    rig.set({"M1"});
    rig.set({"M1", "Triangle"});
    rig.wait(59ms);
    assert(rig.sink.take().empty());
    rig.wait(2ms);
    assert(rig.sink.take() == "+41");
    rig.set(0);
    rig.sink.log.clear();

    rig.set({"M1", "Triangle"});
    rig.wait(30ms);
    rig.set({"M1", "Triangle", "Circle"});
    assert(rig.sink.take() == "+43");
    rig.set(0);
    rig.sink.log.clear();

    // Let go inside the window, in any order: the shorter one still arrives.
    for (const auto first : {mask({"M1"}), mask({"Triangle"}), mask({})}) {
        rig.set({"M1"});
        rig.wait(200ms);
        rig.set({"M1", "Triangle"});
        rig.set(first);
        rig.set(0);
        rig.wait(100ms);
        assert(rig.sink.take() == "+41 -41");
    }

    // A shortcut without back buttons does not wait for one pressed later.
    Rig plain({"MAP Triangle+Circle single key:41", "MAP M1+Triangle+Circle single key:42"});
    plain.set({"Triangle", "Circle"});
    assert(plain.sink.take() == "+41");
    plain.set({"M1", "Triangle", "Circle"});
    assert(plain.sink.take().empty());
    plain.set(0);
    plain.sink.log.clear();
    plain.set({"M1"});
    plain.wait(500ms);
    plain.set({"M1", "Triangle", "Circle"});
    assert(plain.sink.take() == "+42");

    // Triangle waiting for Circle does not take a later M1.
    Rig late({"MAP Triangle+Circle single key:41", "MAP M1+Triangle single key:42"});
    late.set({"Triangle"});
    late.wait(10ms);
    late.set({"Triangle", "M1"});
    late.wait(100ms);
    assert(late.sink.take().empty() && shows(late, button::kTriangle));

    // Back-only first, then the longer one with another button.
    Rig back({"MAP M1+M2 single key:41", "MAP M1+M2+Triangle single key:42"});
    back.set({"M1", "M2"});
    back.wait(30ms);
    back.set({"M1", "M2", "Triangle"});
    assert(back.sink.take() == "+42");
}

void backShortcutActivators() {
    Rig rig({"MAP M1+Triangle double key:41"});
    rig.set({"M1"});
    rig.wait(1000ms);
    rig.set({"M1", "Triangle"});
    rig.set({"M1"});
    rig.wait(50ms);
    rig.set({"M1", "Triangle"});
    assert(rig.sink.take() == "+41");
}

// Whatever else happens, a button pressed with the back buttons it needs up
// reaches the game at once and for as long as it is held.
void randomBackShortcuts() {
    Rig rig({"MAP M1+Triangle single key:41", "MAP M1+M2+Cross long key:42", "MAP M3 single key:43",
             "MAP M3+Circle single key:44", "MAP M1+M4 single key:45"});
    struct Watched {
        const char* name;
        std::uint16_t button;
        std::uint32_t backs;
        bool free = false;
    };
    std::array<Watched, 3> watched{{{"Triangle", button::kTriangle, mask({"M1"})},
                                    {"Cross", button::kCross, mask({"M1", "M2"})},
                                    {"Circle", button::kCircle, mask({"M3"})}}};
    const auto pool = mask({"Triangle", "Cross", "Circle", "M1", "M2", "M3", "M4"});
    std::mt19937 random(777);
    int checked = 0;
    for (int i = 0; i < 200000; ++i) {
        const auto before = rig.down;
        if (random() % 4 == 0) rig.down ^= pool & sourceBit(random() % kSourceCount);
        rig.now += std::chrono::milliseconds(random() % 30);
        rig.step();
        rig.sink.log.clear();
        for (auto& item : watched) {
            const auto bit = mask({item.name});
            if ((rig.down & bit) == 0) item.free = false;
            else if ((before & bit) == 0) item.free = (rig.down & item.backs) != item.backs;
            if (!item.free) continue;
            ++checked;
            assert((rig.output(pressing(item.button)).buttons & item.button) != 0);
        }
    }
    assert(checked > 10000);
    rig.down = 0;
    rig.wait(3000ms);
    assert(rig.sink.idle());
}

void modeTap() {
    constexpr unsigned kM3 = source::kM1 + 2;
    Rig rig;
    rig.engine.setProfile(profile({"MAP M3 single key:41"}, kM3));
    rig.engine.modeTap(kM3, rig.now);
    rig.wait(1ms);
    rig.wait(39ms);
    assert(rig.sink.take() == "+41 -41");
}

void randomEvents() {
    const std::vector<std::vector<std::string>> profiles{
        {"MAP M1 single key:41", "MAP M1 long key:42", "MAP M2 double key:41+43 turbo=60",
         "MAP M2 triple mouse:right", "MAP M1+M2 single key:43 toggle=1",
         "MAP M1+M2+M3 long key:44+41", "MAP Cross release key:45", "MAP Cross+M4 start key:46 hold=1",
         "MAP L2 long pad:R2+Cross", "MAP M4 start mouse:left turbo=40", "MAP M3 double wheel:down"},
        {"TIMING long=50 multi=30 shortcut=10", "MAP M1+M2 double key:41", "MAP M1+M2 release key:42",
         "MAP M3 single key:41 toggle=1", "MAP L1+R1 single pad:PS", "MAP Create long key:0Dn+0D"},
        {"MAP M1+Cross single key:41", "MAP M1+M2+Cross double key:42", "MAP M3 single key:43",
         "MAP M3+L1+R1 single key:44", "MAP M2+Options long key:45", "MAP L1+Cross single key:46",
         "MAP M1+M2 single key:47", "MAP M4+Create start key:48 hold=1"},
        {}};
    const std::uint32_t pool = mask({"Cross", "L1", "R1", "L2", "Create", "Options", "M1", "M2",
                                     "M3", "M4"});
    std::mt19937 random(12345);
    Rig rig(profiles[0]);
    for (int i = 0; i < 200000; ++i) {
        const auto choice = random() % 100;
        if (choice < 25) rig.down ^= (random() % 2 ? pool : 0) & sourceBit(random() % kSourceCount);
        else if (choice == 25) rig.down = pool & random();
        else if (choice == 26 && random() % 20 == 0) {
            rig.engine.setProfile(profile(profiles[random() % profiles.size()]));
        } else if (choice == 27 && random() % 20 == 0) {
            rig.engine.releaseAll();
            assert(rig.sink.idle());
        } else if (choice == 28 && random() % 20 == 0) {
            rig.engine.stop();
            assert(rig.sink.idle());
        } else if (choice == 29 && random() % 5 == 0) rig.engine.resume();
        rig.now += std::chrono::milliseconds(random() % 8 == 0 ? random() % 400 : random() % 12);
        rig.step();
        rig.sink.log.clear();
        if (i % 5000 == 4999) {
            // Everything let go: only toggles may stay, and release clears them.
            rig.down = 0;
            rig.wait(3000ms);
            rig.engine.releaseAll();
            assert(rig.sink.idle());
            assert(rig.output() == DualSenseInputState{});
        }
    }
    // Without toggles, letting go is enough.
    Rig plain({"MAP M1 single key:41 turbo=50", "MAP M1 double key:42", "MAP M2 long key:43",
               "MAP M1+M2 single key:44", "MAP M3 start key:45 hold=1", "MAP M4 release key:46"});
    for (int i = 0; i < 50000; ++i) {
        if (random() % 5 == 0) plain.down ^= pool & sourceBit(source::kM1 + random() % 4);
        plain.now += std::chrono::milliseconds(random() % 40);
        plain.step();
        plain.sink.log.clear();
        if (i % 1000 == 999) {
            plain.down = 0;
            plain.wait(2000ms);
            assert(plain.sink.idle());
        }
    }
}

} // namespace

int main() {
    quietFailures();
    passThrough();
    simpleSingle();
    longPress();
    multiPress();
    doubleWithoutSingle();
    startAndRelease();
    turboAndToggle();
    sharedOutputs();
    shortcuts();
    shortcutActivators();
    timeCountsFromRealPress();
    triggers();
    emergencyStop();
    profileSwapWithHeldButtons();
    blockedSurvivesReleaseAll();
    mutePadOutput();
    releaseAllPaths();
    modeTap();
    backShortcutsDoNotDelay();
    backShortcutWithItsOwnMapping();
    twoBackShortcuts();
    longerBackShortcuts();
    backShortcutActivators();
    randomBackShortcuts();
    randomEvents();
}
