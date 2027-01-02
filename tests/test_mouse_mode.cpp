// Mouse and keyboard mode. The keyboard and mouse output is a fake that only
// records: these tests never send real input.
#include "mapping_test_support.h"

#include "mapping/MappingRuntime.h"
#include "mapping/ModeButtonFilter.h"
#include "mapping/MouseLayout.h"
#include "mapping/MouseMotion.h"

#include <algorithm>
#include <cmath>
#include <mutex>
#include <random>
#include <thread>

#ifdef _WIN32
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#endif

using namespace test;
using namespace asb::mapping;
namespace rear = asb::platform::rear;
using asb::platform::PhysicalRawButtons;

namespace {

struct Output {
    std::mutex mutex;
    std::vector<std::string> events; // keys, buttons and wheel notches
    long long x = 0, y = 0, wheelX = 0, wheelY = 0;
    int moves = 0;
    int fine = 0;

    std::string take() {
        std::lock_guard lock(mutex);
        std::string joined;
        for (const auto& event : events) joined += (joined.empty() ? "" : " ") + event;
        events.clear();
        return joined;
    }
    int count() {
        std::lock_guard lock(mutex);
        return moves;
    }
    void forget() {
        std::lock_guard lock(mutex);
        x = y = wheelX = wheelY = 0;
        moves = 0;
    }
};

class FakeInjector final : public InputInjector {
public:
    explicit FakeInjector(Output& output) : output_(output) {}
    bool send(const OutputEvent& event) noexcept override {
        std::lock_guard lock(output_.mutex);
        if (event.type == OutputEvent::Type::Move || event.type == OutputEvent::Type::Scroll) {
            const bool move = event.type == OutputEvent::Type::Move;
            (move ? output_.x : output_.wheelX) += event.x;
            (move ? output_.y : output_.wheelY) += event.y;
            ++output_.moves;
            return true;
        }
        char text[16];
        std::snprintf(text, sizeof(text), "%c%s%X", event.down ? '+' : '-',
                      event.type == OutputEvent::Type::Key ? "" :
                          event.type == OutputEvent::Type::Mouse ? "m" : "w",
                      static_cast<unsigned>(event.code));
        output_.events.emplace_back(text);
        return true;
    }
    void setFineTiming(bool fine) noexcept override {
        std::lock_guard lock(output_.mutex);
        output_.fine += fine ? 1 : -1;
    }

private:
    Output& output_;
};

const std::vector<std::string> kLayout{
    "STICK right role=pointer speed=50", "STICK left role=scroll speed=40",
    "MAP R2 single mouse:left",      "MAP L2 single mouse:right",
    "MAP L1 single slow",            "MAP R1 single mouse:middle",
    "MAP DpadUp single key:26",      "MAP DpadDown single key:28",
    "MAP DpadLeft single key:25",    "MAP DpadRight single key:27",
    "MAP Cross single key:0D",       "MAP Circle single key:1B",
    "MAP Square single key:08",      "MAP Triangle single run:keyboard",
    "MAP Options single key:5B",     "MAP Create single key:09"};

const std::vector<std::string> kApp{
    "MAP M1 single key:41",  "MAP M2 single switcher",     "MAP M4 single menu:wheel",
    "MAP L3+R3 single mousemode",                          "MAP Cross single key:42",
    "MAP M1+Triangle single run:combo",
    "MENU wheel mode=hold",  "ITEM wheel 1 mousemode",     "ITEM wheel 2 key:43",
    "ITEM wheel 3 run:item"};

constexpr unsigned kM1 = 0, kM2 = 1, kM3 = 2, kM4 = 3;

struct Harness {
    Output output;
    MappingRuntime runtime;
    MappingRuntime::Clock::time_point now{std::chrono::seconds(100)};
    rear::RearButtonBindings rearMap{};
    PhysicalRawButtons raw{};
    std::uint8_t lx = 128, ly = 128, rx = 128, ry = 128;
    std::optional<ModeButtonFilter> filter;
    DualSenseInputState state;
    std::string lines;

    explicit Harness(std::optional<unsigned> mode = std::nullopt)
        : runtime(mode, std::make_unique<FakeInjector>(output)) {
        raw.valid = true;
        if (mode) filter.emplace(rear::kRearButtonMasks[*mode - source::kM1]);
    }

    void send(const std::string& line) {
        runtime.clientData(line + "\n");
        runtime.poll(now);
        drain();
    }
    void block(const char* name, const std::vector<std::string>& body, int revision) {
        runtime.clientData(std::string(name) + " BEGIN " + std::to_string(revision) + "\n");
        for (const auto& line : body) runtime.clientData(line + "\n");
        send(std::string(name) + " END " + std::to_string(revision));
    }
    // The usual start: a client with the layout and an app profile.
    void connect(const std::vector<std::string>& app = kApp) {
        runtime.clientConnected();
        send("HELLO 1");
        send("OVERLAY ON");
        block("LAYOUT", kLayout, 3);
        if (!app.empty()) block("PROFILE", app, 9);
        run(2);
        lines.clear();
    }
    void drain() {
        runtime.flushOutput();
        std::string line;
        std::uint64_t ticket = 0;
        while (runtime.outgoing().pop(line, ticket)) {
            lines += line;
            runtime.outgoing().markWritten(ticket);
        }
    }
    std::string take() {
        drain();
        std::string result;
        result.swap(lines);
        return result;
    }
    // Passes of the input loop, in the bridge's order.
    void run(int count = 1, int advance = 1) {
        for (int i = 0; i < count; ++i) {
            now += std::chrono::milliseconds(advance);
            state = {};
            state.lx = lx;
            state.ly = ly;
            state.rx = rx;
            state.ry = ry;
            state.buttons = raw.physical;
            state.dpad = raw.dpad;
            state.l2 = raw.l2;
            state.r2 = raw.r2;
            state.batteryPercent = 55;
            rear::applyRearButtons(raw.rear, rearMap, state);
            auto copy = raw;
            runtime.poll(now);
            runtime.restorePhysical(state, copy);
            runtime.gate(state, copy, now);
            if (filter) {
                if (runtime.takeCaptureChange() || runtime.captured()) filter->reset();
                if (runtime.takeProfileChange()) filter->forgetAction();
                if (!runtime.captured() && filter->apply(state, copy, {}, now).tapped) {
                    runtime.modeTap(now);
                }
            }
            runtime.process(state, copy, rearMap, now);
        }
        drain();
    }
    void rearButton(unsigned index, bool down) {
        const auto bit = rear::kRearButtonMasks[index];
        raw.rear = static_cast<std::uint8_t>(down ? raw.rear | bit : raw.rear & ~bit);
    }
    void tapRear(unsigned index) {
        rearButton(index, true);
        run(80);
        rearButton(index, false);
        run(80);
    }
    void on() {
        send("MOUSE ON");
        run(2);
        assert(runtime.mouseMode());
    }
    bool neutral() const {
        DualSenseInputState expected;
        expected.batteryPercent = 55;
        return state == expected;
    }
    // The pointer or wheel moves within half a second.
    bool moves() {
        output.forget();
        for (int i = 0; i < 100 && output.count() == 0; ++i) {
            std::this_thread::sleep_for(std::chrono::milliseconds(5));
        }
        return output.count() != 0;
    }
    bool still() {
        runtime.flushOutput();
        output.forget();
        std::this_thread::sleep_for(std::chrono::milliseconds(80));
        return output.count() == 0;
    }
};

// ---- The maths, with a fake clock. ----

MotionInput pointing(float x, float y, int speed = 50, int accel = 0) {
    MotionInput input;
    input.sticks[1] = {StickRole::Pointer, x, y, static_cast<std::uint8_t>(speed),
                       static_cast<std::uint8_t>(accel)};
    return input;
}

struct Total {
    long long x = 0, y = 0, wheelX = 0, wheelY = 0;
    int largest = 0;
    void add(const MotionStep& step) {
        x += step.x;
        y += step.y;
        wheelX += step.wheelX;
        wheelY += step.wheelY;
        largest = std::max({largest, std::abs(step.x), std::abs(step.y)});
    }
};

// Steps at the given rate for the given time.
Total simulate(const MotionInput& input, int rate, int milliseconds) {
    MouseMotion motion;
    Total total;
    const auto start = MouseMotion::Clock::time_point(std::chrono::seconds(10));
    const auto period = std::chrono::microseconds(1000000 / rate);
    for (auto at = start; at <= start + std::chrono::milliseconds(milliseconds); at += period) {
        total.add(motion.step(input, at));
    }
    return total;
}

void sameDistanceAtEveryRate() {
    for (const auto& input : {pointing(1, 0), pointing(0.1F, -0.033F, 1),
                              pointing(0.6F, 0.8F, 100)}) {
        const auto base = simulate(input, 250, 4000);
        for (const int rate : {125, 500, 1000}) {
            const auto other = simulate(input, rate, 4000);
            assert(std::llabs(other.x - base.x) <= 1 && std::llabs(other.y - base.y) <= 1);
        }
    }
    // 50 is 1500 pixels a second (the first step counts as one tick).
    const auto full = simulate(pointing(1, 0), 250, 1000);
    assert(full.x >= 1500 && full.x <= 1507 && full.y == 0);
    // Slow movement is not lost in fractions.
    const auto slow = simulate(pointing(0.1F, 0, 1), 1000, 4000);
    assert(slow.x == 12 && slow.largest == 1);
    auto quarter = pointing(1, 0);
    quarter.slow = true;
    assert(std::llabs(simulate(quarter, 250, 1000).x - full.x / 4) <= 1);
}

// The same through the engine: reports at the controller's rate, motion steps
// on the fixed tick in between.
void reportRateDoesNotChangeThePointer() {
    asb::mapping::ParseError error;
    const auto parsed = parseProfile(
        std::vector<std::string>{"STICK right role=pointer speed=50"}, 1, std::nullopt, error, true);
    assert(parsed);
    std::vector<long long> distances;
    for (const int rate : {125, 250, 500, 1000}) {
        Sink sink;
        MappingEngine engine(sink);
        engine.setProfile(parsed);
        MouseMotion motion;
        Total total;
        const auto start = MouseMotion::Clock::time_point(std::chrono::seconds(10));
        MotionInput input;
        for (int us = 0; us <= 2000000; us += 1000) {
            const auto at = start + std::chrono::microseconds(us);
            if (us % (1000000 / rate) == 0) {
                engine.step(0, at, {128, 128, 220, 128});
                input = engine.motion();
            }
            if (us % 4000 == 0) total.add(motion.step(input, at));
        }
        distances.push_back(total.x);
    }
    assert(distances.front() > 1000);
    for (const auto distance : distances) assert(distance == distances.front());
}

void longGapsNeverJump() {
    MouseMotion motion;
    auto at = MouseMotion::Clock::time_point(std::chrono::seconds(10));
    (void)motion.step(pointing(1, 1, 100), at);
    for (const auto gap : {100, 1000, 3600000}) {
        at += std::chrono::milliseconds(gap);
        const auto step = motion.step(pointing(1, 0, 100), at);
        assert(step.x <= 61); // 20 ms at 3000 pixels a second
    }
    // After the stick was centred, the next push starts with one tick.
    (void)motion.step({}, at += std::chrono::seconds(5));
    assert(motion.step(pointing(1, 0, 100), at += std::chrono::seconds(5)).x == 12);
    // A clock that does not advance moves nothing.
    assert(motion.step(pointing(1, 0, 100), at).x == 0);
}

void accelerationAndScroll() {
    const auto plain = simulate(pointing(1, 0), 250, 2000);
    const auto boosted = simulate(pointing(1, 0, 50, 100), 250, 2000);
    assert(boosted.x > plain.x * 2 && boosted.x < plain.x * 5 / 2);
    // Only at the edge.
    assert(simulate(pointing(0.5F, 0, 50, 100), 250, 2000).x ==
           simulate(pointing(0.5F, 0), 250, 2000).x);
    // And it starts over once the stick comes back.
    MouseMotion motion;
    auto at = MouseMotion::Clock::time_point(std::chrono::seconds(10));
    for (int i = 0; i < 300; ++i) (void)motion.step(pointing(1, 0, 50, 100), at += kMotionTick);
    (void)motion.step(pointing(0.5F, 0, 50, 100), at += kMotionTick);
    assert(motion.step(pointing(1, 0, 50, 100), at += kMotionTick).x <= 7);

    MotionInput scroll;
    scroll.sticks[0] = {StickRole::Scroll, 0.5F, -1, 50, 0};
    const auto up = simulate(scroll, 250, 1000);
    // Stick up scrolls up, stick right scrolls right; 120 units are a notch.
    assert(up.wheelY >= 2000 && up.wheelY <= 2010 && up.wheelX >= 1000 && up.wheelX <= 1005);
    assert(up.x == 0 && up.y == 0);
}

// ---- The layout. ----

void parsing() {
    const auto parse = [](const std::string& line, bool layout) {
        asb::mapping::ParseError error;
        return parseProfile(std::vector<std::string>{line}, 1, std::nullopt, error, layout) != nullptr;
    };
    assert(parse("MAP L1 single slow", true) && !parse("MAP L1 single slow", false));
    assert(parse("MAP L1 single mousemode", true) && parse("MAP L1 single mousemode", false));
    assert(parse("MAP L1+R1 long mousemode", false));
    assert(!parse("MAP L1 single mousemode turbo=100", false));
    assert(!parse("MAP L1 single mousemode toggle=1", false));
    assert(!parse("MAP L1 single slow turbo=100", true));
    for (const char* line : {"STICK right role=pointer", "STICK right speed=50",
                             "STICK right accel=5"}) {
        assert(parse(line, true) && !parse(line, false));
    }
    for (const char* line : {"STICK right role=mouse", "STICK right speed=0",
                             "STICK right speed=101", "STICK right accel=101"}) {
        assert(!parse(line, true));
    }
    asb::mapping::ParseError error;
    const auto layout = parseProfile(
        std::vector<std::string>{"STICK right role=pointer", "STICK left role=scroll inner=0"}, 1,
        std::nullopt, error, true);
    assert(layout->mouseSticks[1].shape.inner == kMouseStickInner);
    assert(layout->mouseSticks[0].shape.inner == 0);
}

void layoutMessages() {
    Harness h;
    h.runtime.clientConnected();
    h.send("HELLO 1");
    (void)h.take();
    h.send("MOUSE ON");
    assert(h.take() == "MOUSE OFF\n"); // no layout
    h.send("MOUSE OFF");
    assert(h.take() == "MOUSE OFF\n");
    h.block("LAYOUT", {"MAP Cross single key:zz"}, 4);
    assert(h.take().starts_with("LAYOUT ERROR 4 1 "));
    h.send("MOUSE ON");
    assert(h.take() == "MOUSE OFF\n");
    h.block("LAYOUT", kLayout, 5);
    assert(h.take() == "LAYOUT OK 5\n");
    h.send("MOUSE ON");
    assert(h.take() == "MOUSE ON\n" && h.runtime.takeMousePulse() == 1);
    h.send("MOUSE ON");
    assert(h.take() == "MOUSE ON\n" && h.runtime.takeMousePulse() == 0);
    h.send("HELLO 1");
    assert(h.take().find("capture,mouse,subopen\nMOUSE ON\n") != std::string::npos);
    h.send("MOUSE OFF");
    assert(h.take() == "MOUSE OFF\n" && h.runtime.takeMousePulse() == 2);
    h.on();
    (void)h.take();
    // A rejected layout keeps the old one; an empty LAYOUT removes it.
    h.block("LAYOUT", {"nonsense"}, 6);
    assert(h.take().starts_with("LAYOUT ERROR 6 1 ") && h.runtime.mouseMode());
    h.runtime.clientData("PROFILE BEGIN 1\n");
    h.send("LAYOUT END 1");
    assert(h.take().empty()); // a line of the profile block
    h.send("PROFILE END 1");
    assert(h.take().starts_with("PROFILE ERROR 1 1 "));
    h.send("LAYOUT");
    assert(h.take() == "MOUSE OFF\nLAYOUT CLEARED\n" && !h.runtime.mouseMode());
    h.send("MOUSE ON");
    assert(h.take() == "MOUSE OFF\n");
}

// ---- The mode in the input loop. ----

void layoutDrivesKeysAndPointer() {
    Harness h;
    h.connect();
    h.on();
    assert(h.neutral());
    h.raw.physical = button::kCross;
    h.run();
    assert(h.output.take() == "+D" && h.neutral()); // not the app's key:42
    h.raw.physical = button::kTriangle;
    h.run();
    assert(h.take().find("RUN keyboard 3\n") != std::string::npos);
    assert(h.output.take() == "-D");
    h.raw.physical = 0;
    h.raw.r2 = 255;
    h.run(2);
    assert(h.output.take() == "+m0" && h.neutral());
    h.raw.r2 = 0;
    h.run(2);
    assert(h.output.take() == "-m0");

    assert(h.still());
    h.rx = 255;
    h.run();
    assert(h.moves() && h.neutral());
    {
        std::lock_guard lock(h.output.mutex);
        assert(h.output.x > 0 && h.output.y == 0 && h.output.fine == 1);
    }
    h.rx = 128;
    h.run();
    assert(h.still());
    {
        std::lock_guard lock(h.output.mutex);
        assert(h.output.fine == 0);
    }
    h.ly = 0;
    h.run();
    assert(h.moves());
    {
        std::lock_guard lock(h.output.mutex);
        assert(h.output.wheelY > 0 && h.output.x == 0);
    }
    h.ly = 128;
    // Inside the dead zone nothing moves and the worker sleeps.
    h.rx = 134;
    h.run(5);
    assert(h.still());
}

void slowAndStickKeys() {
    Harness h;
    h.connect({});
    h.block("LAYOUT", {"STICK left role=wasd", "STICK right role=arrows"}, 8);
    h.on();
    (void)h.output.take();
    h.lx = 255;
    h.ly = 0;
    h.run(2);
    assert(h.output.take() == "+57 +44" && h.neutral());
    h.lx = 128;
    h.run(2);
    assert(h.output.take() == "-44");
    h.ry = 255;
    h.run(2);
    assert(h.output.take() == "+28");
    h.send("MOUSE OFF");
    h.run(3);
    const auto released = h.output.take();
    assert(released.find("-57") != std::string::npos && released.find("-28") != std::string::npos);
    assert(h.neutral()); // the sticks are still pushed
    h.ly = h.ry = 128;
    h.run(2);
    h.ly = 0;
    h.run(2);
    assert(h.state.ly == 0 && h.output.take().empty());
}

// Arrow keys repeat like a keyboard's while the stick is held; wasd does not.
void arrowsRepeat() {
    const auto held = [](Harness& h) {
        h.connect();
        h.block("LAYOUT", {"STICK right role=arrows", "STICK left role=wasd",
                           "MAP Circle single switcher"}, 8);
        h.on();
        (void)h.output.take();
        h.ly = 0;
        h.ry = 0;
        h.run(1);
        assert(h.output.take() == "+57 +26");
        h.run(399);
        assert(h.output.take().empty());
        h.run(1);
        assert(h.output.take() == "+26");
        h.run(120);
        assert(h.output.take() == "+26 +26 +26");
    };
    const auto quiet = [](Harness& h) {
        h.run(3);
        const auto released = h.output.take();
        assert(released.find("-26") != std::string::npos);
        assert(released.find("+26", released.find("-26")) == std::string::npos);
        h.run(1000);
        assert(h.output.take().find("+26") == std::string::npos);
    };
    {
        Harness h;
        held(h);
        h.ry = 128;
        quiet(h);
        h.ry = 0; // again: the delay starts over
        h.run(400);
        assert(h.output.take() == "+26");
        h.run(2);
        assert(h.output.take() == "+26");
    }
    {
        Harness h;
        held(h);
        h.send("MOUSE OFF");
        quiet(h);
    }
    {
        Harness h;
        held(h);
        h.send("CAPTURE ON");
        quiet(h);
    }
    {
        Harness h;
        held(h);
        h.rearButton(kM4, true); // the app's menu takes the right stick
        quiet(h);
    }
    {
        Harness h;
        held(h);
        h.raw.physical = button::kCircle; // so does the switcher
        h.run(600);
        const auto events = h.output.take();
        const auto released = events.find("-26");
        // After its own Alt+Tab, no arrow of the layout's comes again.
        assert(released != std::string::npos && events.find("+26", released) == std::string::npos);
        h.run(1000);
        assert(h.output.take().find("+26") == std::string::npos);
    }
    {
        Harness h;
        held(h);
        h.runtime.releaseAll();
        h.runtime.setControllerPresent(false);
        h.runtime.flushOutput();
        const auto released = h.output.take();
        assert(released.find("-26") != std::string::npos);
        std::this_thread::sleep_for(std::chrono::milliseconds(80));
        assert(h.output.take().empty());
    }
    {
        Harness h;
        held(h);
        h.send("STOP");
        quiet(h);
    }
}

void everyWayToSwitch() {
    // A back button's mapping, both ways.
    {
        Harness h;
        h.connect({"MAP M1 single mousemode"});
        h.tapRear(kM1);
        assert(h.runtime.mouseMode() && h.take() == "MOUSE ON\n");
        h.tapRear(kM1);
        assert(!h.runtime.mouseMode() && h.take() == "MOUSE OFF\n");
    }
    // A radial menu entry, with the menu's button still held.
    {
        Harness h;
        h.connect();
        for (const bool expected : {true, false}) {
            h.rearButton(kM4, true);
            h.run(5);
            assert(h.take().find("MENU OPEN wheel 9\n") != std::string::npos);
            h.ry = 0; // the first entry
            h.run(5);
            assert(h.still()); // the menu owns the stick
            h.raw.physical = button::kCross;
            h.run(3);
            const auto lines = h.take();
            assert(lines.find("MENU CLOSE\n") != std::string::npos);
            assert(lines.find(expected ? "MOUSE ON\n" : "MOUSE OFF\n") != std::string::npos);
            assert(h.runtime.mouseMode() == expected);
            // Stick, Cross and M4 are still held: nothing comes of it.
            h.run(500);
            assert(h.still() && h.take().empty() && h.output.take().empty());
            h.ry = 128;
            h.raw.physical = 0;
            h.rearButton(kM4, false);
            h.run(100);
            assert(h.output.take().empty() && h.take().empty());
        }
    }
    // A combo of standard buttons, both ways.
    {
        Harness h;
        h.connect();
        for (const bool expected : {true, false, true}) {
            h.raw.physical = button::kL3 | button::kR3;
            h.run(100);
            assert(h.runtime.mouseMode() == expected);
            h.raw.physical = 0;
            h.run(100);
            assert(h.runtime.mouseMode() == expected);
        }
    }
    // The mode button: its own tap, and a combo with it.
    {
        Harness h(source::kM1 + kM3);
        h.connect({"MAP M3 single mousemode", "MAP M3+L1 single mousemode"});
        h.tapRear(kM3);
        assert(h.runtime.mouseMode());
        h.rearButton(kM3, true);
        h.run(100);
        h.raw.physical = button::kL1;
        h.run(100);
        assert(!h.runtime.mouseMode());
        h.run(500);
        h.raw.physical = 0;
        h.run(100);
        h.rearButton(kM3, false);
        h.run(100);
        assert(!h.runtime.mouseMode());
        h.tapRear(kM3);
        assert(h.runtime.mouseMode());
    }
    // Refused from a button without a layout: nothing changes or is sent.
    {
        Harness h;
        h.runtime.clientConnected();
        h.send("HELLO 1");
        h.block("PROFILE", {"MAP M1 single mousemode"}, 1);
        (void)h.take();
        h.tapRear(kM1);
        assert(!h.runtime.mouseMode() && h.take().empty() && h.runtime.takeMousePulse() == 0);
    }
}

void heldButtonsWaitForRelease() {
    Harness h;
    h.connect();
    h.raw.physical = button::kCross | button::kSquare;
    h.raw.r2 = 255;
    h.rx = 255;
    h.run(3);
    assert(h.output.take() == "+42");
    h.send("MOUSE ON");
    h.run(200);
    assert(h.output.take() == "-42" && h.neutral() && h.still());
    h.raw.physical = 0;
    h.raw.r2 = 0;
    h.rx = 128;
    h.run(2);
    h.raw.physical = button::kCross;
    h.raw.r2 = 255;
    h.rx = 255;
    h.run(2);
    assert(h.output.take() == "+D +m0");
    assert(h.moves());

    // And back: the click and the key are let go, the pad waits.
    h.send("MOUSE OFF");
    h.run(200);
    const auto released = h.output.take();
    assert(released.find("-m0") != std::string::npos && released.find("-D") != std::string::npos);
    assert(h.still() && h.neutral());
    h.raw.physical = 0;
    h.raw.r2 = 0;
    h.rx = 128;
    h.run(2);
    h.raw.physical = button::kSquare;
    h.run(2);
    assert(h.state.buttons == button::kSquare);
}

void nothingReachesThePad() {
    Harness h;
    h.connect();
    h.on();
    std::mt19937 random(5);
    for (int i = 0; i < 600; ++i) {
        if (random() % 8 == 0) h.raw.physical = static_cast<std::uint16_t>(random());
        if (random() % 8 == 0) h.raw.dpad = static_cast<std::uint8_t>(random() & 0x0F);
        if (random() % 8 == 0) h.raw.rear = static_cast<std::uint8_t>(random() & 0x3C);
        if (random() % 8 == 0) h.raw.l2 = static_cast<std::uint8_t>(random());
        if (random() % 8 == 0) h.rx = static_cast<std::uint8_t>(random());
        if (random() % 8 == 0) h.ly = static_cast<std::uint8_t>(random());
        h.run(1, static_cast<int>(random() % 40));
        if (!h.runtime.mouseMode()) {
            h.raw = {};
            h.raw.valid = true;
            h.run(600);
            h.send("RESUME");
            h.on();
        }
        assert(h.neutral());
    }
    // Ending leaves nothing held.
    h.runtime.releaseAll();
    h.runtime.flushOutput();
    h.send("HELLO 1");
    assert(h.take().find("HELD -\n") != std::string::npos);
    assert(h.still());
}

// Mouse on, with a click held and the pointer moving.
void busy(Harness& h) {
    h.on();
    h.raw.r2 = 255;
    h.rx = 255;
    h.run(3);
    assert(h.output.take().find("+m0") != std::string::npos && h.moves());
    (void)h.take();
    (void)h.runtime.takeMousePulse();
}

void captureSuspends() {
    Harness h;
    h.connect();
    busy(h);
    h.send("CAPTURE ON");
    h.run(3);
    assert(h.take().find("MOUSE") == std::string::npos);
    assert(h.output.take() == "-m0" && h.neutral() && h.still() && h.runtime.mouseMode());
    h.raw.r2 = 0;
    h.rx = 128;
    h.send("MOUSE ON"); // allowed, and stays suspended
    h.raw.physical = button::kCross;
    h.rx = 255;
    h.run(5);
    assert(h.output.take().empty() && h.still());
    h.raw.physical = 0;
    h.rx = 128;
    h.send("CAPTURE OFF");
    h.run(3);
    h.rx = 255;
    h.raw.physical = button::kCross;
    h.run(3);
    assert(h.output.take() == "+D" && h.moves() && h.neutral());
    // Switching off while captured leaves the game with nothing held.
    h.send("CAPTURE ON");
    h.send("MOUSE OFF");
    h.run(2);
    h.send("CAPTURE OFF");
    h.run(3);
    assert(!h.runtime.mouseMode() && h.neutral() && h.still());
}

void globalBackButtonsStay() {
    Harness h;
    h.connect();
    h.on();
    (void)h.take();
    h.rearButton(kM1, true);
    h.run(100);
    assert(h.output.take() == "+41");
    h.rearButton(kM1, false);
    h.run(3);
    assert(h.output.take() == "-41");
    h.rearButton(kM1, true);
    h.run(10);
    h.raw.physical = button::kTriangle;
    h.run(10);
    assert(h.take().find("RUN combo 9\n") != std::string::npos);
    h.raw.physical = 0;
    h.rearButton(kM1, false);
    h.run(100);
    (void)h.output.take();
    // The menu, its entries and its revision; its stick does not move the pointer.
    h.rearButton(kM4, true);
    h.run(3);
    assert(h.take().find("MENU OPEN wheel 9\n") != std::string::npos);
    h.rx = 255; // the second or third entry
    h.run(5);
    assert(h.still());
    h.raw.physical = button::kCross;
    h.run(3);
    h.raw.physical = 0;
    h.run(3);
    const auto lines = h.take();
    assert(h.output.take().starts_with("+43"));
    h.rearButton(kM4, false);
    h.run(3);
    assert(h.still()); // until the stick was centred
    h.rx = 128;
    h.run(3);
    h.rx = 255;
    h.run(3);
    assert(h.moves() && h.runtime.mouseMode());
    // The switcher, held open with the stick: Alt and Tab, and no pointer.
    h.rx = 128;
    h.run(3);
    (void)h.output.take();
    h.rearButton(kM2, true);
    h.run(400, 2);
    assert(h.output.take().starts_with("+12 +9"));
    h.rx = 255;
    h.run(10);
    assert(h.still());
    h.send("MOUSE OFF");
    h.run(3);
    const auto keys = h.output.take();
    assert(keys.find("+1B") != std::string::npos && keys.find("-12") != std::string::npos);
    assert(h.neutral());
}

void typeSwitchReleasesAndStays() {
    Harness h;
    h.connect();
    busy(h);
    h.runtime.releaseAll();
    h.run(100);
    assert(h.runtime.mouseMode() && h.output.take() == "-m0" && h.still() && h.neutral());
    h.raw.r2 = 0;
    h.rx = 128;
    h.run(2);
    h.rx = 255;
    h.run(2);
    assert(h.moves());
}

void profileChanges() {
    Harness h;
    h.connect();
    busy(h);
    // A drag is not let go by the profile of the window it started in.
    h.block("PROFILE", {"MAP M1 single key:58"}, 10);
    h.run(100);
    assert(h.take().find("PROFILE OK 10\n") != std::string::npos);
    assert(h.output.take().empty() && h.moves() && h.neutral());
    h.raw.r2 = 0;
    h.rx = 128;
    h.run(3);
    assert(h.output.take() == "-m0");
    h.run(3);
    h.rearButton(kM1, true);
    h.run(3);
    assert(h.output.take() == "+58");
    h.rearButton(kM1, false);
    h.run(3);
    h.send("CLEAR");
    h.run(3);
    h.rearButton(kM1, true);
    h.run(3);
    assert(h.output.take() == "-58" && h.runtime.mouseMode() && h.neutral());
    h.rearButton(kM1, false);
    // A new layout takes over at once, with nothing held over.
    h.run(3);
    h.raw.physical = button::kCross;
    h.run(3);
    assert(h.output.take() == "+D");
    h.block("LAYOUT", {"MAP Cross single key:5A"}, 12);
    h.run(100);
    assert(h.output.take() == "-D" && h.neutral());
    h.raw.physical = 0;
    h.run(2);
    h.raw.physical = button::kCross;
    h.run(2);
    assert(h.output.take() == "+5A");
    // Without an app profile, off goes back to a plain controller.
    h.raw.physical = 0;
    h.send("MOUSE OFF");
    h.run(3);
    h.raw.physical = button::kCross;
    h.run(2);
    assert(h.state.buttons == button::kCross);
}

void controllerLossAndSilence() {
    Harness h;
    h.connect();
    busy(h);
    h.runtime.releaseAll();
    h.runtime.setControllerPresent(false);
    h.runtime.flushOutput();
    assert(h.output.take() == "-m0" && h.still() && h.runtime.mouseMode());
    h.send("MOUSE ON");
    assert(h.take().find("MOUSE ON\n") != std::string::npos); // already on
    h.send("MOUSE OFF");
    h.send("MOUSE ON");
    assert(h.take().ends_with("MOUSE OFF\nMOUSE OFF\n") && !h.runtime.mouseMode());
    h.runtime.setControllerPresent(true);
    h.raw.r2 = 0;
    h.rx = 128;
    h.run(3);
    busy(h);
    h.runtime.silence(h.state);
    h.runtime.flushOutput();
    assert(h.neutral() && h.output.take() == "-m0" && h.still() && h.runtime.mouseMode());
}

void emergencyStopEndsIt() {
    for (const bool fromClient : {false, true}) {
        Harness h;
        h.connect();
        busy(h);
        if (fromClient) {
            h.send("STOP");
        } else {
            h.raw.physical = button::kCreate | button::kOptions | button::kL1 | button::kR1;
            h.run(600);
        }
        h.run(3);
        const auto lines = h.take();
        assert(lines.find("MOUSE OFF\n") != std::string::npos);
        assert(lines.find("STOPPED\n") != std::string::npos);
        assert(!h.runtime.mouseMode() && h.still());
        assert(h.output.take().find("-m0") != std::string::npos);
        assert(h.runtime.takeStopPulse() && h.runtime.takeMousePulse() == 0);
        h.raw.physical = 0;
        h.raw.r2 = 0;
        h.rx = 128;
        h.run(5);
        h.send("MOUSE ON");
        assert(h.take().find("MOUSE OFF\n") != std::string::npos);
        // Still stopped: the app's mappings did not come back with the switch.
        h.raw.physical = button::kCross;
        h.run(3);
        assert(h.state.buttons == button::kCross && h.output.take().empty());
    }
}

void disconnectEndsIt() {
    Harness h;
    h.connect();
    busy(h);
    h.runtime.clientDisconnected();
    h.run(3);
    assert(!h.runtime.mouseMode() && h.output.take() == "-m0" && h.still() && h.neutral());
    h.runtime.clientConnected();
    h.send("HELLO 1");
    h.send("MOUSE ON");
    assert(h.take().find("MOUSE OFF\n") != std::string::npos); // the layout went too
}

// With the mode off, or on and the sticks centred, nothing runs.
void idleCostsNothing() {
    Harness h;
    h.connect();
    const auto processTime = [] {
#ifdef _WIN32
        FILETIME created, exited, kernel, user;
        GetProcessTimes(GetCurrentProcess(), &created, &exited, &kernel, &user);
        const auto value = [](const FILETIME& time) {
            return (static_cast<unsigned long long>(time.dwHighDateTime) << 32) | time.dwLowDateTime;
        };
        return (value(kernel) + value(user)) / 10000ULL; // milliseconds
#else
        return 0ULL;
#endif
    };
    for (const bool on : {false, true}) {
        if (on) h.on();
        h.run(10);
        const auto before = processTime();
        std::this_thread::sleep_for(std::chrono::milliseconds(1500));
        const auto used = processTime() - before;
        std::printf("idle, mouse %s: %llu ms of processor time in 1.5 s\n", on ? "on" : "off",
                    static_cast<unsigned long long>(used));
        assert(used <= 100 && h.output.count() == 0);
    }
}

// The real worker: distance over real time, at any report rate.
void workerMovesAtItsOwnRate() {
    for (const int report : {8, 1}) {
        Harness h;
        h.connect();
        h.on();
        h.output.forget();
        h.rx = 255;
        const auto start = std::chrono::steady_clock::now();
        while (std::chrono::steady_clock::now() - start < std::chrono::milliseconds(600)) {
            h.run(1, report);
            std::this_thread::sleep_for(std::chrono::milliseconds(report));
        }
        h.rx = 128;
        h.run();
        h.runtime.flushOutput();
        const auto seconds = std::chrono::duration<double>(
            std::chrono::steady_clock::now() - start).count();
        std::lock_guard lock(h.output.mutex);
        const double speed = h.output.x / seconds;
        std::printf("worker, a report every %d ms: %.0f pixels/s in %d steps\n", report, speed,
                    h.output.moves);
        // 1500 wanted; a loaded machine may tick late, never early.
        assert(speed > 750 && speed < 1600);
    }
}

void timed(const char* name, void (*test)()) {
    const auto start = std::chrono::steady_clock::now();
    test();
    std::printf("%s %lld ms\n", name, static_cast<long long>(
        std::chrono::duration_cast<std::chrono::milliseconds>(
            std::chrono::steady_clock::now() - start).count()));
}

void psDoubleTapWorksInMouseMode() {
    Harness h;
    auto app = kApp;
    app.push_back("MAP PS double run:play");
    h.connect(app);
    h.on();
    h.run(2100);
    (void)h.take();
    for (int tap = 0; tap < 2; ++tap) {
        h.raw.physical = button::kPs;
        h.run(60);
        h.raw.physical = 0;
        h.run(80);
    }
    assert(h.take().find("RUN play 9\n") != std::string::npos);
    assert(h.runtime.mouseMode() && h.neutral());
}

} // namespace

int main() {
    quietFailures();
    std::setvbuf(stdout, nullptr, _IONBF, 0);
    timed("sameDistanceAtEveryRate", sameDistanceAtEveryRate);
    timed("reportRateDoesNotChangeThePointer", reportRateDoesNotChangeThePointer);
    timed("longGapsNeverJump", longGapsNeverJump);
    timed("accelerationAndScroll", accelerationAndScroll);
    timed("parsing", parsing);
    timed("layoutMessages", layoutMessages);
    timed("layoutDrivesKeysAndPointer", layoutDrivesKeysAndPointer);
    timed("slowAndStickKeys", slowAndStickKeys);
    timed("arrowsRepeat", arrowsRepeat);
    timed("everyWayToSwitch", everyWayToSwitch);
    timed("heldButtonsWaitForRelease", heldButtonsWaitForRelease);
    timed("nothingReachesThePad", nothingReachesThePad);
    timed("captureSuspends", captureSuspends);
    timed("globalBackButtonsStay", globalBackButtonsStay);
    timed("typeSwitchReleasesAndStays", typeSwitchReleasesAndStays);
    timed("profileChanges", profileChanges);
    timed("controllerLossAndSilence", controllerLossAndSilence);
    timed("emergencyStopEndsIt", emergencyStopEndsIt);
    timed("disconnectEndsIt", disconnectEndsIt);
    timed("psDoubleTapWorksInMouseMode", psDoubleTapWorksInMouseMode);
    timed("idleCostsNothing", idleCostsNothing);
    timed("workerMovesAtItsOwnRate", workerMovesAtItsOwnRate);
    std::puts("mouse mode tests passed");
}
