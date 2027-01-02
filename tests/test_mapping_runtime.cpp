#include "mapping_test_support.h"

#include "mapping/MappingRuntime.h"
#include "mapping/ModeButtonFilter.h"
#include "platform/MappingPlatform.h"

#include <algorithm>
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

// Records instead of sending: these tests never touch the keyboard or mouse.
struct Keyboard {
    std::mutex mutex;
    std::vector<std::string> events;
    bool blocked = false;
    std::atomic_bool active{false}; // a virtual keyboard is there

    std::string take() {
        std::lock_guard lock(mutex);
        std::string joined;
        for (const auto& event : events) joined += (joined.empty() ? "" : " ") + event;
        events.clear();
        return joined;
    }
};

class FakeInjector final : public InputInjector {
public:
    explicit FakeInjector(Keyboard& keyboard) : keyboard_(keyboard) {}
    bool keyboardActive() noexcept override { return keyboard_.active.load(); }
    bool send(const OutputEvent& event) noexcept override {
        std::lock_guard lock(keyboard_.mutex);
        if (keyboard_.blocked) return false;
        char text[16];
        std::snprintf(text, sizeof(text), "%c%s%X", event.down ? '+' : '-',
                      event.type == OutputEvent::Type::Key ? "" :
                          event.type == OutputEvent::Type::TrayKey ? "t" :
                          event.type == OutputEvent::Type::Mouse ? "m" : "w",
                      static_cast<unsigned>(event.code));
        keyboard_.events.emplace_back(text);
        return true;
    }

private:
    Keyboard& keyboard_;
};

struct Harness {
    Keyboard keyboard;
    MappingRuntime runtime;
    MappingRuntime::Clock::time_point now{std::chrono::seconds(100)};
    rear::RearButtonBindings rearMap{};
    PhysicalRawButtons raw{};

    explicit Harness(std::optional<unsigned> mode = std::nullopt)
        : runtime(mode, std::make_unique<FakeInjector>(keyboard)) {
        raw.valid = true;
        rearMap[0] = {button::kCross, 0};
    }
    void connect() {
        runtime.clientConnected();
        send("HELLO 1");
    }
    void send(const std::string& line) { runtime.clientData(line + "\n"); }
    void load(const std::vector<std::string>& lines, int revision = 1) {
        send("PROFILE BEGIN " + std::to_string(revision));
        for (const auto& line : lines) send(line);
        send("PROFILE END " + std::to_string(revision));
        runtime.poll(now);
    }
    std::string lines() {
        runtime.poll(now);
        runtime.flushOutput();
        std::string all, line;
        std::uint64_t ticket = 0;
        while (runtime.outgoing().pop(line, ticket)) {
            all += line;
            runtime.outgoing().markWritten(ticket);
        }
        return all;
    }
    // One pass of the input loop with the source's rear map applied.
    DualSenseInputState step(int advance = 1) {
        now += std::chrono::milliseconds(advance);
        DualSenseInputState state;
        state.buttons = raw.physical;
        state.dpad = raw.dpad;
        state.l2 = raw.l2;
        state.r2 = raw.r2;
        rear::applyRearButtons(raw.rear, rearMap, state);
        auto copy = raw;
        DualSenseInputState mapped;
        rear::applyRearButtons(raw.rear, rearMap, mapped);
        copy.mapped = mapped.buttons;
        runtime.poll(now);
        runtime.restorePhysical(state, copy);
        runtime.process(state, copy, rearMap, now);
        return state;
    }
};

constexpr std::uint8_t kM1 = 0x04, kM3 = 0x10;

void trayKeysAreOwnedApartAndReleased() {
    Harness h;
    h.keyboard.active = true;
    bool allowed = true;
    h.runtime.setTrayKeyGate([&allowed] { return allowed; });
    h.connect();
    assert(h.lines() == "HELLO 1 map,tune,keys,input,menu,switcher,capture,mouse,subopen,keyout\nHELD -\n");

    // Tray keys are never named in HELD, and are not the mappings' to release.
    h.load({"MAP M1 single key:A0"});
    h.send("KEY DOWN 2A");
    h.send("KEY DOWN 1E");
    assert(h.lines() == "PROFILE OK 1\n");
    assert(h.keyboard.take() == "+t2A +t1E");
    h.raw.rear = kM1;
    h.step();
    assert(h.lines() == "HELD k:A0\n" && h.keyboard.take() == "+A0");
    h.send("KEY UP 1E");
    h.send("KEY UP 1E");  // twice
    h.send("KEY UP 30");  // never pressed
    assert(h.lines().empty() && h.keyboard.take() == "-t1E");
    // Capture, which the on-screen keyboard uses, and a new profile keep them.
    h.send("CAPTURE ON");
    h.lines();
    assert(h.keyboard.take() == "-A0");
    h.send("CAPTURE OFF");
    h.load({"MAP M2 single key:42"}, 2);
    h.lines();
    assert(h.keyboard.take().empty());
    h.raw.rear = 0;
    h.step();

    // Every path that lets go: loss and type switch, silence, a new client's
    // HELLO, the client going, the secure desktop.
    h.send("KEY DOWN 1E");
    h.lines();
    assert(h.keyboard.take() == "+t1E");
    h.runtime.releaseAll();
    h.lines();
    assert(h.keyboard.take() == "-t1E -t2A");
    const auto press = [&h] {
        h.send("KEY DOWN E01D");
        h.send("KEY DOWN E053");
        h.lines();
        assert(h.keyboard.take() == "+tE01D +tE053");
    };
    press();
    DualSenseInputState quiet;
    h.runtime.silence(quiet);
    h.lines();
    assert(h.keyboard.take() == "-tE053 -tE01D");
    press();
    h.send("HELLO 1");
    h.lines();
    assert(h.keyboard.take() == "-tE053 -tE01D");
    press();
    allowed = false;
    h.lines();
    assert(h.keyboard.take() == "-tE053 -tE01D");
    h.send("KEY DOWN 1E");
    h.lines();
    assert(h.keyboard.take().empty());
    allowed = true;
    press();
    h.runtime.clientDisconnected();
    h.runtime.poll(h.now);
    h.runtime.flushOutput();
    assert(h.keyboard.take() == "-tE053 -tE01D");
    h.connect();
    h.lines();

    // Emergency stop releases and refuses them; the client is told both ways.
    press();
    h.send("STOP");
    const auto stopped = h.lines();
    assert(stopped.find("STOPPED\nKEYOUT OFF\n") != std::string::npos);
    assert(h.keyboard.take() == "-tE053 -tE01D");
    h.send("KEY DOWN 1E");
    h.lines();
    assert(h.keyboard.take().empty());
    h.send("RESUME");
    assert(h.lines() == "RESUMED\nKEYOUT ON\n");

    // The keyboard going away mid-session, and coming back.
    h.keyboard.active = false;
    assert(h.lines() == "KEYOUT OFF\n");
    h.keyboard.active = true;
    assert(h.lines() == "KEYOUT ON\n");

    // Only keys a USB keyboard has.
    for (const char* bad : {"KEY DOWN E020", "KEY DOWN 0", "KEY DOWN 11E", "KEY UP xy", "KEY DOWN "}) {
        h.send(bad);
        assert(h.lines() == "ERROR not a keyboard key\n");
    }
    assert(h.keyboard.take().empty());

    // Not without HELLO, and no more than the limit.
    h.send("HELLO 1");
    h.lines();
    for (int scan = 0x10; scan < 0x28; ++scan) {
        char line[16];
        std::snprintf(line, sizeof(line), "KEY DOWN %X", scan);
        h.send(line);
        h.runtime.poll(h.now);
    }
    h.lines();
    const auto held = h.keyboard.take();
    assert(static_cast<std::size_t>(std::count(held.begin(), held.end(), '+')) == kMaximumTrayKeys);

    // Shutdown.
    Keyboard closing;
    closing.active = true;
    {
        MappingRuntime runtime(std::nullopt, std::make_unique<FakeInjector>(closing));
        runtime.clientConnected();
        runtime.clientData("HELLO 1\nKEY DOWN 1D\n");
        runtime.poll();
        runtime.flushOutput();
    }
    assert(closing.take() == "+t1D -t1D");
}

void noProfileChangesNothing() {
    Harness h;
    std::mt19937 random(1);
    for (int i = 0; i < 5000; ++i) {
        h.raw.rear = static_cast<std::uint8_t>(random() & 0x3C);
        h.raw.physical = static_cast<std::uint16_t>(random());
        h.raw.dpad = static_cast<std::uint8_t>(random() & 0x0F);
        h.raw.l2 = static_cast<std::uint8_t>(random());
        DualSenseInputState expected;
        expected.buttons = h.raw.physical;
        expected.dpad = h.raw.dpad;
        expected.l2 = h.raw.l2;
        rear::applyRearButtons(h.raw.rear, h.rearMap, expected);
        assert(h.step() == expected);
    }
    assert(h.keyboard.take().empty());
}

void profileReplacesRearMapAndClearRestoresIt() {
    Harness h;
    h.connect();
    assert(h.lines() == "HELLO 1 map,tune,keys,input,menu,switcher,capture,mouse,subopen\nHELD -\n");
    h.load({"MAP M1 single key:41"}, 9);
    assert(h.lines() == "PROFILE OK 9\n");
    h.raw.rear = kM1;
    assert(h.step().buttons == 0); // no Cross from the rear map
    assert(h.lines() == "HELD k:41\n");
    assert(h.keyboard.take() == "+41");

    h.send("CLEAR");
    assert(h.step().buttons == 0); // held over: nothing until released
    // The release is reported by the output thread, so the two may swap.
    const auto cleared = h.lines();
    assert(cleared == "CLEARED\nHELD -\n" || cleared == "HELD -\nCLEARED\n");
    assert(h.keyboard.take() == "-41");
    h.raw.rear = 0;
    assert(h.step().buttons == 0);
    h.raw.rear = kM1;
    assert(h.step().buttons == button::kCross);
    assert(h.runtime.counters().profileLoads == 1);
}

void errorsKeepTheOldProfile() {
    Harness h;
    h.connect();
    h.load({"MAP M1 single key:41"});
    (void)h.lines();
    h.load({"MAP M1 single key:zz"}, 2);
    assert(h.lines().starts_with("PROFILE ERROR 2 1 "));
    h.raw.rear = kM1;
    h.step();
    h.runtime.flushOutput();
    assert(h.keyboard.take() == "+41");
    assert(h.runtime.counters().profileErrors == 1);
}

void heldRunsAndStop() {
    Harness h;
    h.connect();
    h.load({"MAP M1 single key:11+0Dn", "MAP M2 single mouse:left", "MAP M3 single run:app",
            "MAP M4 single wheel:down"}, 3);
    (void)h.lines();
    h.raw.rear = kM1 | kM3;
    h.step();
    const auto lines = h.lines();
    assert(lines.find("HELD k:11,k:0Dn\n") != std::string::npos);
    assert(lines.find("RUN app 3\n") != std::string::npos);
    h.raw.rear = kM1 | kM3 | 0x08;
    h.step();
    assert(h.lines() == "HELD k:11,k:0Dn,m:left\n");
    assert(h.keyboard.take() == "+11 +10D +m0");

    h.send("STOP");
    h.step();
    assert(h.lines().find("STOPPED\n") != std::string::npos);
    h.send("HELLO 1");
    assert(h.lines().starts_with("HELLO 1 map,tune,keys,input,menu,switcher,capture,mouse,subopen,stopped\nSTOPPED\n"));
    assert(h.runtime.takeStopPulse() && !h.runtime.takeStopPulse());
    assert(h.keyboard.take() == "-m0 -10D -11");
    h.send("RESUME");
    assert(h.lines() == "RESUMED\n");

    // The combo on the controller, then a new profile.
    h.raw.rear = 0;
    h.raw.physical = button::kCreate | button::kOptions | button::kL1 | button::kR1;
    h.step();
    h.step(500);
    assert(h.lines() == "STOPPED\n" && h.runtime.takeStopPulse());
    h.load({}, 4);
    assert(h.lines() == "PROFILE OK 4\nRESUMED\n");
    assert(h.runtime.counters().emergencyStops == 2);
}

void liveInput() {
    Harness h;
    h.connect();
    h.send("INPUT ON");
    (void)h.lines();
    h.load({"STICK left invertx=1", "MAP M1 single none"});
    (void)h.lines();
    h.raw.rear = kM1;
    h.raw.physical = button::kCross;
    h.step(100);
    const auto first = h.lines();
    assert(first == "INPUT 40001 128 128 128 128 0 0 128 128 128 128 0 0\n");
    h.step(100);
    assert(h.lines().empty()); // unchanged
    h.raw.physical = 0;
    h.step(1);
    assert(h.lines().starts_with("INPUT 40000 "));
    h.raw.physical = button::kCircle;
    h.step(1);
    assert(h.lines().empty()); // too soon
    h.step(34);
    assert(h.lines().starts_with("INPUT 40002 "));
    h.send("INPUT OFF");
    h.step(100);
    h.raw.physical = 0;
    h.step(100);
    assert(h.lines().empty());
}

void modeButtonTapAndSuppression() {
    constexpr unsigned kModeSource = source::kM1 + 2;
    Harness h(kModeSource);
    h.connect();
    h.load({"MAP M3 single key:41", "MAP Cross single key:42"});
    (void)h.lines();
    ModeButtonFilter filter{kM3};
    const auto step = [&](std::uint8_t rearButtons, std::uint16_t physical) {
        h.now += 1ms;
        h.raw.rear = rearButtons;
        h.raw.physical = physical;
        DualSenseInputState state;
        state.buttons = physical;
        const auto events = filter.apply(state, h.raw, {}, h.now);
        if (events.tapped) h.runtime.modeTap(h.now);
        h.runtime.process(state, h.raw, h.rearMap, h.now);
        h.runtime.flushOutput();
        return events;
    };
    step(kM3, 0);
    assert(h.keyboard.take().empty()); // only on release
    assert(step(0, 0).tapped);
    assert(h.keyboard.take() == "+41");
    h.now += 40ms;
    step(0, 0);
    assert(h.keyboard.take() == "-41");

    // A combo command: the face button reaches neither the game nor its mapping.
    step(kM3, 0);
    assert(step(kM3, button::kCross).saveRequested);
    assert(!step(0, button::kCross).tapped);
    step(0, 0);
    assert(h.keyboard.take().empty());
}

DualSenseInputState neutralState() { return {}; }

bool has(const std::string& text, const std::string& part) {
    return text.find(part) != std::string::npos;
}

// A full controller state through the bridge's order of calls.
struct CaptureRig : Harness {
    ModeButtonFilter filter{kM3};
    DualSenseInputState input{};
    bool withMode = false;

    explicit CaptureRig(bool mode = false)
        : Harness(mode ? std::optional<unsigned>(source::kM1 + 2) : std::nullopt),
          withMode(mode) {
        rearMap = {};
        connect();
        (void)lines();
    }
    DualSenseInputState frame(int advance = 1) {
        now += std::chrono::milliseconds(advance);
        auto state = input;
        state.buttons = raw.physical;
        state.dpad = raw.dpad;
        state.l2 = raw.l2;
        state.r2 = raw.r2;
        auto copy = raw;
        runtime.poll(now);
        runtime.restorePhysical(state, copy);
        runtime.gate(state, copy, now);
        if (runtime.takeCaptureChange() || runtime.captured()) filter.reset();
        if (withMode && !runtime.captured()) {
            const auto events = filter.apply(state, copy, {}, now);
            if (events.tapped) runtime.modeTap(now);
        }
        runtime.process(state, copy, rearMap, now);
        runtime.flushOutput();
        return state;
    }
    void letGo() {
        raw.physical = 0;
        raw.dpad = raw.rear = raw.l2 = raw.r2 = 0;
        input = {};
    }
};

void captureReleasesAndNeutralizes() {
    CaptureRig h;
    h.load({"MAP M1 single key:41", "MAP M2 single mouse:left", "MAP M4 single key:43 toggle=1",
            "MAP Square single key:44 turbo=100", "MAP Triangle single pad:L1",
            "STICK left invertx=1"});
    assert(has(h.lines(), "PROFILE OK"));
    h.raw.rear = 0x08;
    h.frame();
    h.raw.rear = kM1 | 0x20;
    h.raw.physical = button::kSquare | button::kTriangle | button::kCircle;
    h.raw.l2 = 200;
    h.input.lx = 250;
    h.input.ry = 5;
    h.input.gyroX = 900;
    h.input.accelX = 100;
    h.input.accelZ = 4000;
    h.input.batteryPercent = 40;
    h.input.touch1Active = true;
    h.input.touch1X = 30;
    h.frame();
    assert(has(h.lines(), "HELD k:"));
    (void)h.keyboard.take();

    h.send("INPUT ON");
    h.send("CAPTURE ON");
    auto state = h.frame(100);
    auto expected = neutralState();
    expected.batteryPercent = 40;
    expected.accelY = 8192;
    assert(state == expected);
    auto lines = h.lines();
    assert(has(lines, "CAPTURE ON\n") && has(lines, "HELD -\n") && !has(lines, "RUN "));
    // Physical buttons, raw values, neutral tuned values.
    assert(has(lines, "INPUT 24004E 250 128 128 5 200 0 128 128 128 128 0 0\n"));
    const auto released = h.keyboard.take();
    assert(has(released, "-41") && has(released, "-43") && !has(released, "+"));

    h.send("CAPTURE ON");
    h.raw.physical = button::kCross | button::kPs | button::kTouchpadClick | button::kMute;
    h.raw.dpad = 0x05;
    state = h.frame(100);
    assert(state == expected);
    assert(!has(h.lines(), "CAPTURE"));
    assert(h.keyboard.take().empty());

    // What is still held does nothing until let go; sticks return through centre.
    h.raw.physical = button::kSquare;
    h.raw.dpad = 0x01;
    h.raw.rear = kM1;
    h.input = {};
    h.input.lx = 200;
    h.input.rx = 150;
    h.raw.l2 = 200;
    h.raw.r2 = 31;
    h.send("CAPTURE OFF");
    state = h.frame(100);
    assert(state.buttons == 0 && state.dpad == 0 && state.l2 == 0 && state.r2 == 0);
    assert(state.lx == 128 && state.ly == 128 && state.rx == 150);
    assert(has(h.lines(), "CAPTURE OFF\n"));
    h.raw.l2 = 31;
    state = h.frame(500);
    assert(state.l2 == 0 && state.lx == 128);
    assert(h.keyboard.take().empty());
    h.raw.l2 = 30;
    h.raw.r2 = 30;
    h.raw.physical = 0;
    h.raw.dpad = 0;
    h.raw.rear = 0;
    h.input.lx = 162; // still outside a quarter of the travel
    assert(h.frame().lx == 128);
    h.input.lx = 150;
    state = h.frame();
    assert(state.lx != 128 && state.l2 == 30 && state.r2 == 30);
    h.raw.rear = kM1;
    h.raw.physical = button::kSquare;
    h.raw.l2 = 200;
    state = h.frame();
    assert(state.l2 == 200);
    assert(has(h.keyboard.take(), "+41"));
}

void captureClosesMenuAndSwitcher() {
    CaptureRig h;
    h.load({"MAP L1 single menu:m", "MENU m", "ITEM m 1 key:41", "ITEM m 2 run:two",
            "ITEM m 3 key:43", "MAP M2 single switcher"});
    h.send("OVERLAY ON");
    assert(has(h.lines(), "PROFILE OK"));
    h.raw.physical = button::kL1;
    h.frame(400);
    assert(has(h.lines(), "MENU OPEN m "));
    h.input.ry = 0;
    h.frame(50);
    (void)h.lines();
    h.send("CAPTURE ON");
    h.frame();
    auto lines = h.lines();
    assert(has(lines, "MENU CLOSE\n") && !has(lines, "FIRED") && has(lines, "CAPTURE ON\n"));
    h.raw.physical = 0;
    h.input = {};
    h.frame(50);
    assert(!has(h.lines(), "MENU") && h.keyboard.take().empty());
    // No menu and no switcher while captured.
    h.raw.physical = button::kL1;
    h.raw.rear = 0x08;
    h.frame(600);
    assert(!has(h.lines(), "MENU") && h.keyboard.take().empty());
    h.letGo();
    h.send("CAPTURE OFF");
    h.frame();
    (void)h.lines();

    h.raw.rear = 0x08;
    for (int i = 0; i < 60; ++i) h.frame(10);
    assert(has(h.keyboard.take(), "+12 +9"));
    h.send("CAPTURE ON");
    h.frame();
    assert(h.keyboard.take() == "+1B -1B -12");
    h.letGo();
    h.frame(1000);
    assert(h.keyboard.take().empty());
}

void captureTimesOut() {
    CaptureRig h;
    h.send("CAPTURE ON");
    h.frame();
    assert(h.lines() == "CAPTURE ON\n" && h.runtime.captured());
    h.frame(5999);
    assert(h.runtime.captured());
    h.send("CAPTURE ON"); // keep-alive
    h.frame(1);
    h.frame(5999);
    assert(h.runtime.captured() && h.lines().empty());
    h.raw.physical = button::kCross;
    assert(h.frame(1).buttons == 0); // held when it ran out
    assert(!h.runtime.captured() && h.lines() == "CAPTURE OFF\n");
    h.raw.physical = 0;
    h.frame();
    h.raw.physical = button::kCross;
    assert(h.frame().buttons == button::kCross);

    // Also without any controller frames.
    h.letGo();
    h.send("CAPTURE ON");
    h.runtime.poll(h.now);
    h.runtime.poll(h.now + 5999ms);
    assert(h.runtime.captured());
    h.runtime.poll(h.now + 6000ms);
    assert(!h.runtime.captured());
    assert(h.lines() == "CAPTURE ON\nCAPTURE OFF\n");

    // Capture off asked twice is answered each time.
    h.send("CAPTURE OFF");
    assert(h.lines() == "CAPTURE OFF\n");
}

void captureEndsAndSurvives() {
    CaptureRig h;
    const auto start = [&] {
        h.send("CAPTURE ON");
        h.frame();
        assert(h.runtime.captured());
        (void)h.lines();
    };
    // A profile, CLEAR and a type switch keep it.
    start();
    h.raw.physical = button::kCross;
    h.load({"MAP Cross single key:41"}, 2);
    assert(h.frame().buttons == 0);
    h.send("CLEAR");
    assert(h.frame().buttons == 0);
    h.runtime.releaseAll();
    assert(h.frame().buttons == 0 && h.runtime.captured());
    assert(!has(h.lines(), "CAPTURE") && h.keyboard.take().empty());

    // The controller sleeps and returns: the Tray asks again.
    h.runtime.setControllerPresent(false);
    assert(!h.runtime.captured() && h.lines() == "CAPTURE OFF\n");
    h.send("CAPTURE ON");
    h.runtime.poll(h.now);
    assert(!h.runtime.captured() && h.lines() == "CAPTURE OFF\n");
    h.runtime.setControllerPresent(true);
    h.letGo();
    h.frame();
    start();

    // A gone client, with its successor already connected, hears nothing.
    h.runtime.clientDisconnected();
    h.runtime.clientConnected();
    h.send("HELLO 1");
    h.frame();
    assert(!h.runtime.captured() && !has(h.lines(), "CAPTURE OFF"));
    start();
    h.send("HELLO 1");
    h.frame();
    assert(!h.runtime.captured() && has(h.lines(), "CAPTURE OFF\n"));

    start();
    h.send("STOP");
    h.frame();
    auto lines = h.lines();
    assert(has(lines, "CAPTURE OFF\n") && has(lines, "STOPPED\n"));
    h.send("CAPTURE ON");
    h.frame();
    assert(!h.runtime.captured() && h.lines() == "CAPTURE OFF\n");
    h.send("RESUME");
    h.frame();
    (void)h.lines();

    // The emergency stop on the controller, without and with a profile.
    for (int round = 0; round < 2; ++round) {
        if (round == 1) h.load({"MAP M1 single key:41"}, 5);
        h.letGo();
        h.frame();
        (void)h.runtime.takeStopPulse();
        start();
        h.raw.physical = button::kCreate | button::kOptions | button::kL1 | button::kR1;
        h.frame();
        h.frame(499);
        assert(h.runtime.captured());
        assert(h.frame(1).buttons == 0);
        lines = h.lines();
        assert(!h.runtime.captured() && has(lines, "CAPTURE OFF\n") && has(lines, "STOPPED\n"));
        assert(h.runtime.takeStopPulse());
        // Held through the end, so still hidden while stopped.
        assert(h.frame().buttons == 0);
        h.send("RESUME");
        h.frame();
        (void)h.lines();
    }

    h.letGo();
    h.frame();
    start();
    h.runtime.shutdown();
    assert(!h.runtime.captured() && h.lines() == "CAPTURE OFF\n");
}

void captureTakesTheModeButton() {
    CaptureRig h(true);
    h.load({"MAP M3 single key:41", "MAP M3+L1 single key:42"});
    assert(has(h.lines(), "PROFILE OK"));
    h.send("CAPTURE ON");
    h.raw.rear = kM3;
    h.frame();
    h.raw.physical = button::kCross | button::kL1;
    h.frame(100);
    h.raw.physical = 0;
    h.raw.rear = 0;
    h.frame();
    assert(!h.runtime.takeTypeRequest().saveRequested && h.keyboard.take().empty());

    // Held into capture, and held out of it.
    h.send("CAPTURE OFF");
    h.frame();
    h.raw.rear = kM3;
    h.frame();
    h.send("CAPTURE ON");
    h.frame();
    h.raw.rear = 0;
    h.frame();
    h.raw.rear = kM3;
    h.frame();
    h.send("CAPTURE OFF");
    h.frame();
    h.frame(100);
    h.raw.rear = 0;
    h.frame(100);
    assert(h.keyboard.take().empty());

    // Started and ended between two frames, with the button down.
    h.raw.rear = kM3;
    h.frame();
    h.send("CAPTURE ON");
    h.send("CAPTURE OFF");
    h.frame();
    h.raw.rear = 0;
    h.frame();
    h.frame(100);
    assert(h.keyboard.take().empty());

    h.raw.rear = kM3;
    h.frame();
    h.raw.rear = 0;
    h.frame();
    assert(h.keyboard.take() == "+41");
}

void captureOffChangesNothing() {
    CaptureRig used, never;
    used.send("CAPTURE ON");
    used.frame();
    used.send("CAPTURE OFF");
    used.frame();
    never.frame();
    never.frame();
    std::mt19937 random(3);
    for (int i = 0; i < 3000; ++i) {
        const auto value = random();
        used.raw.physical = never.raw.physical = static_cast<std::uint16_t>(value);
        used.raw.dpad = never.raw.dpad = static_cast<std::uint8_t>(value >> 16 & 0x0F);
        used.raw.l2 = never.raw.l2 = static_cast<std::uint8_t>(value >> 20);
        used.input.lx = never.input.lx = static_cast<std::uint8_t>(random());
        used.input.gyroX = never.input.gyroX = static_cast<std::int16_t>(random());
        assert(used.frame() == never.frame());
    }
}

// Every state the INPUT lines report, in order.
std::vector<std::string> buttonsReported(const std::string& lines) {
    std::vector<std::string> result;
    for (std::size_t at = lines.find("INPUT "); at != std::string::npos;
         at = lines.find("INPUT ", at + 1)) {
        result.push_back(lines.substr(at + 6, lines.find(' ', at + 6) - at - 6));
    }
    return result;
}

void shortTapsReachInput() {
    CaptureRig h;
    h.send("INPUT ON");
    h.frame(100);
    (void)h.lines();
    const auto press = [&](std::uint16_t buttons) {
        h.raw.physical = buttons;
        h.frame(1);
    };
    const auto drain = [&] {
        std::string all;
        for (int i = 0; i < 12; ++i) {
            h.frame(34);
            all += h.lines();
        }
        return buttonsReported(all);
    };
    using List = std::vector<std::string>;
    h.frame(100);
    press(button::kL1); // sent at once
    (void)h.lines();
    press(0);
    assert((drain() == List{"0"}));

    // A tap, then a double tap, each inside one interval.
    h.raw.physical = button::kL1;
    h.frame(100);
    (void)h.lines();
    press(button::kL1 | button::kCross);
    press(button::kL1);
    assert((drain() == List{"11", "10"}));
    press(0);
    (void)drain();
    h.raw.physical = 0;
    h.frame(100);
    (void)h.lines();
    h.raw.physical = button::kR1;
    h.frame(100);
    (void)h.lines();
    press(button::kR1 | button::kCross);
    press(button::kR1);
    press(button::kR1 | button::kCross);
    press(button::kR1);
    assert((drain() == List{"21", "20", "21", "20"}));

    // Presses that undo nothing share a line.
    press(button::kR1 | button::kCross);
    press(button::kR1 | button::kCross | button::kCircle);
    press(button::kR1 | button::kCross | button::kCircle | button::kSquare);
    assert((drain() == List{"21", "27"}));

    // A flood keeps a bounded backlog and ends on the current state.
    for (int i = 0; i < 100; ++i) press((i & 1) != 0 ? button::kCross : 0);
    press(button::kCircle);
    (void)h.lines(); // sent while the presses came in
    const auto flood = drain();
    assert(flood.size() <= 7 && flood.back() == "2");
}

void captureFuzz() {
    for (unsigned seed = 0; seed < 40; ++seed) {
        CaptureRig h(seed % 2 == 0);
        std::mt19937 random(seed);
        std::set<std::string> down;
        const auto balance = [&] {
            const auto events = h.keyboard.take();
            for (std::size_t at = 0; at < events.size();) {
                auto end = events.find(' ', at);
                if (end == std::string::npos) end = events.size();
                const auto event = events.substr(at, end - at);
                at = end + 1;
                if (event[1] == 'w') continue;
                if (event[0] == '+') assert(down.insert(event.substr(1)).second);
                else assert(down.erase(event.substr(1)) == 1);
            }
        };
        const std::vector<std::string> rich{
            "MAP M1 single key:41", "MAP M2 single switcher", "MAP M4 single menu:m",
            "MAP Cross single mouse:left turbo=100", "MAP Circle single key:42 toggle=1",
            "MAP Square long key:43", "MAP Square double key:44", "MAP L1+R1 single key:45",
            "MAP L2 single key:46", "MENU m", "ITEM m 1 key:47", "ITEM m 2 key:48",
            "ITEM m 3 pad:L1"};
        int revision = 1;
        h.load(rich);
        assert(has(h.lines(), "PROFILE OK"));
        h.send("OVERLAY ON");
        // Nobody reads: the output thread must not wait for each HELD line.
        h.runtime.outgoing().setConnected(false);
        for (int step = 0; step < 1500; ++step) {
            switch (random() % 60) {
            case 0: case 1: case 2: h.send("CAPTURE ON"); break;
            case 3: h.send("CAPTURE OFF"); break;
            case 4: h.load(rich, ++revision); break;
            case 5: h.send("CLEAR"); break;
            case 6: h.send("STOP"); break;
            case 7: h.send("RESUME"); break;
            case 8: h.runtime.setControllerPresent(false); break;
            case 9: h.runtime.setControllerPresent(true); break;
            case 10: h.runtime.releaseAll(); break;
            case 11: h.send(random() % 4 == 0 ? "OVERLAY OFF" : "OVERLAY ON"); break;
            case 12:
                h.runtime.clientDisconnected();
                h.runtime.clientConnected();
                h.send("HELLO 1");
                h.send("OVERLAY ON");
                h.runtime.outgoing().setConnected(false);
                break;
            default: break;
            }
            if (random() % 4 == 0) h.raw.physical ^= static_cast<std::uint16_t>(1U << random() % 16);
            if (random() % 8 == 0) h.raw.rear ^= static_cast<std::uint8_t>(0x04U << random() % 4);
            if (random() % 16 == 0) h.raw.dpad = static_cast<std::uint8_t>(random() & 0x0F);
            if (random() % 16 == 0) h.raw.l2 = static_cast<std::uint8_t>(random());
            if (random() % 16 == 0) h.input.rx = static_cast<std::uint8_t>(random());
            if (random() % 16 == 0) h.input.ly = static_cast<std::uint8_t>(random());
            h.runtime.poll(h.now);
            const bool captured = h.runtime.captured();
            h.runtime.flushOutput();
            if (captured) balance(); // whatever went before
            const auto state = h.frame(static_cast<int>(random() % 80));
            if (captured && h.runtime.captured()) {
                assert(state == neutralState());
                const auto events = h.keyboard.take();
                assert(events.empty());
            }
            balance();
            (void)h.runtime.takeStopPulse();
        }
        h.runtime.releaseAll();
        h.runtime.flushOutput();
        balance();
        assert(down.empty());
    }
}

void overflowDropsPressesNeverReleases() {
    Keyboard keyboard;
    std::mutex gate;
    class Slow final : public InputInjector {
    public:
        Slow(std::mutex& gate, Keyboard& keyboard) : gate_(gate), inner_(keyboard) {}
        bool send(const OutputEvent& event) noexcept override {
            std::lock_guard lock(gate_);
            return inner_.send(event);
        }
        std::mutex& gate_;
        FakeInjector inner_;
    };
    {
        std::unique_lock stall(gate);
        InputDispatcher dispatcher(std::make_unique<Slow>(gate, keyboard), {}, {});
        dispatcher.submit({OutputEvent::Type::Key, 0x41, true});
        for (std::uint16_t i = 0; i < 1000; ++i) {
            dispatcher.submit({OutputEvent::Type::Key, static_cast<std::uint16_t>(i % 400), true});
        }
        for (std::uint16_t i = 0; i < 400; ++i) {
            dispatcher.submit({OutputEvent::Type::Key, i, false});
        }
        assert(dispatcher.dropped() > 0);
        stall.unlock();
        dispatcher.flush();
    }
    std::set<std::string> down;
    std::lock_guard lock(keyboard.mutex);
    for (const auto& event : keyboard.events) {
        if (event[0] == '+') down.insert(event.substr(1));
        else assert(down.erase(event.substr(1)) == 1);
    }
    assert(down.empty());
}

void blockedInputReportsOnce() {
    Harness h;
    h.connect();
    h.load({"MAP M1 single key:41"});
    (void)h.lines();
    h.keyboard.blocked = true;
    for (int i = 0; i < 3; ++i) {
        h.raw.rear = kM1;
        h.step();
        h.runtime.flushOutput();
        h.raw.rear = 0;
        h.step();
    }
    const auto lines = h.lines();
    const auto first = lines.find("ERROR ");
    assert(first != std::string::npos && lines.find("ERROR ", first + 1) == std::string::npos);
    assert(lines.ends_with("HELD -\n"));
    assert(h.runtime.counters().sendFailures == 3);
}

void shutdownReleasesEverything() {
    Keyboard keyboard;
    {
        MappingRuntime runtime(std::nullopt, std::make_unique<FakeInjector>(keyboard));
        runtime.clientConnected();
        runtime.clientData("HELLO 1\nPROFILE BEGIN 1\nMAP M1 single key:41 toggle=1\nPROFILE END 1\n");
        runtime.poll();
        PhysicalRawButtons raw{};
        raw.valid = true;
        raw.rear = kM1;
        DualSenseInputState state;
        runtime.process(state, raw, {}, MappingRuntime::Clock::now());
        // No releaseAll: an unwinding stack only runs destructors.
    }
    assert(keyboard.take() == "+41 -41");
}

#ifdef _WIN32
struct Client {
    HANDLE pipe = INVALID_HANDLE_VALUE;
    std::string received;

    explicit Client(const std::string& name) {
        for (int i = 0; i < 200 && pipe == INVALID_HANDLE_VALUE; ++i) {
            pipe = CreateFileA(name.c_str(), GENERIC_READ | GENERIC_WRITE, 0, nullptr,
                               OPEN_EXISTING, 0, nullptr);
            if (pipe == INVALID_HANDLE_VALUE) std::this_thread::sleep_for(5ms);
        }
        assert(pipe != INVALID_HANDLE_VALUE);
    }
    ~Client() { CloseHandle(pipe); }
    void send(const std::string& text) {
        DWORD written = 0;
        assert(WriteFile(pipe, text.data(), static_cast<DWORD>(text.size()), &written, nullptr));
    }
    // Polls the runtime as the input loop would until the text has arrived.
    void expect(MappingRuntime& runtime, const std::string& text) {
        const auto deadline = std::chrono::steady_clock::now() + 5s;
        while (received.find(text) == std::string::npos) {
            assert(std::chrono::steady_clock::now() < deadline);
            runtime.poll();
            DWORD available = 0;
            assert(PeekNamedPipe(pipe, nullptr, 0, nullptr, &available, nullptr));
            if (available == 0) {
                std::this_thread::sleep_for(1ms);
                continue;
            }
            std::string chunk(available, '\0');
            DWORD read = 0;
            assert(ReadFile(pipe, chunk.data(), available, &read, nullptr));
            received += chunk.substr(0, read);
        }
        received.erase(0, received.find(text) + text.size());
    }
};

std::filesystem::path ownPath() {
    std::vector<wchar_t> path(32768);
    const DWORD length = GetModuleFileNameW(nullptr, path.data(), static_cast<DWORD>(path.size()));
    assert(length != 0 && length < path.size());
    return std::wstring(path.data(), length);
}

// This program as another client: exit 0 when refused, without a byte; 1 when
// anything, such as HELLO, came back.
int pipeClient(const char* name) {
    const auto deadline = std::chrono::steady_clock::now() + 5s;
    HANDLE pipe = INVALID_HANDLE_VALUE;
    while (pipe == INVALID_HANDLE_VALUE) {
        if (std::chrono::steady_clock::now() >= deadline) return 2;
        pipe = CreateFileA(name, GENERIC_READ | GENERIC_WRITE, 0, nullptr, OPEN_EXISTING, 0, nullptr);
        if (pipe == INVALID_HANDLE_VALUE) std::this_thread::sleep_for(10ms);
    }
    DWORD written = 0;
    (void)WriteFile(pipe, "HELLO 1\n", 8, &written, nullptr);
    char byte = 0;
    DWORD read = 0;
    const bool answered = ReadFile(pipe, &byte, 1, &read, nullptr) && read != 0;
    CloseHandle(pipe);
    return answered ? 1 : 0;
}

int runClient(const std::filesystem::path& program, const std::string& name,
              MappingRuntime& runtime) {
    auto command = L"\"" + program.wstring() + L"\" --pipe-client " +
                   std::wstring(name.begin(), name.end());
    STARTUPINFOW startup{sizeof(startup)};
    PROCESS_INFORMATION process{};
    const BOOL started = CreateProcessW(program.c_str(), command.data(), nullptr, nullptr, FALSE,
                                        CREATE_NO_WINDOW, nullptr, nullptr, &startup, &process);
    assert(started);
    const auto deadline = std::chrono::steady_clock::now() + 20s;
    // The runtime answers only while polled.
    while (WaitForSingleObject(process.hProcess, 1) != WAIT_OBJECT_0) {
        assert(std::chrono::steady_clock::now() < deadline);
        runtime.poll();
    }
    DWORD code = 99;
    GetExitCodeProcess(process.hProcess, &code);
    CloseHandle(process.hThread);
    CloseHandle(process.hProcess);
    return static_cast<int>(code);
}

void pipeServesOnlyItsTray() {
    namespace fs = std::filesystem;
    assert(asb::platform::trayImagePath() == ownPath().parent_path() / L"ApexSenseBridgeTray.exe");
    const auto folder = fs::temp_directory_path() /
                        ("asb-pipe-" + std::to_string(GetCurrentProcessId()));
    fs::create_directories(folder);
    const auto copy = folder / L"other-client.exe";
    const auto link = folder / L"same-file.exe";
    fs::copy_file(ownPath(), copy, fs::copy_options::overwrite_existing);
    fs::create_hard_link(copy, link);

    const std::string token(32, 'B');
    const auto name = asb::platform::mappingPipeName(
        token.substr(0, 24) + std::to_string(10000000 + GetCurrentProcessId() % 1000000));
    const auto suffix = name.substr(name.rfind('.') + 1);
    Keyboard keyboard;
    std::string error;
    // A runtime each: stopping a server closes its runtime's inbox.
    {
        MappingRuntime runtime(std::nullopt, std::make_unique<FakeInjector>(keyboard));
        // This program, written another way, is the client.
        auto spelled = (ownPath().parent_path() / L"." / ownPath().filename()).wstring();
        for (auto& character : spelled) character = static_cast<wchar_t>(towupper(character));
        auto server = asb::platform::createMappingPipeServer(suffix, runtime, spelled, error);
        assert(server);
        assert(!server->takeLogLine());
        // Another image is told nothing, however often it tries; one log line.
        assert(runClient(copy, name, runtime) == 0);
        assert(runClient(copy, name, runtime) == 0);
        const auto line = server->takeLogLine();
        assert(line && line->find("other-client") == std::string::npos);
        assert(!server->takeLogLine());
        // The right one still gets in.
        Client client(name);
        client.send("HELLO 1\n");
        client.expect(runtime, "HELLO 1 ");
    }
    {
        MappingRuntime runtime(std::nullopt, std::make_unique<FakeInjector>(keyboard));
        // Another name of the same file.
        auto server = asb::platform::createMappingPipeServer(suffix, runtime, link, error);
        assert(server);
        assert(runClient(copy, name, runtime) == 1);
    }
    {
        MappingRuntime runtime(std::nullopt, std::make_unique<FakeInjector>(keyboard));
        // A client that cannot be compared is refused.
        auto server = asb::platform::createMappingPipeServer(suffix, runtime, folder / L"none.exe",
                                                             error);
        assert(server);
        assert(runClient(copy, name, runtime) == 0);
    }
    std::error_code ignored;
    for (int i = 0; i < 100 && fs::exists(folder, ignored); ++i) {
        fs::remove_all(folder, ignored);
        std::this_thread::sleep_for(20ms);
    }
}

void pipeLoopback() {
    std::random_device random;
    std::string token;
    for (int i = 0; i < 32; ++i) token += "0123456789abcdef"[random() % 16];
    const auto name = asb::platform::mappingPipeName(token);
    assert(name.starts_with(R"(\\.\pipe\ApexSenseBridge.Mapping.)"));
    assert(std::none_of(name.begin() + 34, name.end(), [](char c) { return c >= 'a' && c <= 'f'; }));

    Keyboard keyboard;
    MappingRuntime runtime(std::nullopt, std::make_unique<FakeInjector>(keyboard));
    std::string error;
    auto server = asb::platform::createMappingPipeServer(token, runtime, ownPath(), error);
    assert(server);
    // first instance only
    assert(!asb::platform::createMappingPipeServer(token, runtime, ownPath(), error));
    assert(!asb::platform::createMappingPipeServer("short", runtime, ownPath(), error));

    PhysicalRawButtons raw{};
    raw.valid = true;
    const auto step = [&] {
        DualSenseInputState state;
        runtime.process(state, raw, {}, MappingRuntime::Clock::now());
    };
    {
        Client client(name);
        client.send("HELLO 1\n");
        client.expect(runtime, "HELLO 1 map,tune,keys,input,menu,switcher,capture,mouse,subopen\n");
        client.send("PROFILE BEGIN 2\nMAP M1 single key:41\nPROFILE END 2\n");
        client.expect(runtime, "PROFILE OK 2\n");
        raw.rear = kM1;
        step();
        client.expect(runtime, "HELD k:41\n");
    }
    // The profile and the held key survive the client; a new one is told.
    {
        Client client(name);
        client.send("HELLO 1\n");
        client.expect(runtime, "HELD k:41\n");
        raw.rear = 0;
        step();
        client.expect(runtime, "HELD -\n");
        // Flood without reading: the loop side must not block.
        client.send("INPUT ON\n");
        const auto started = std::chrono::steady_clock::now();
        for (int i = 0; i < 2000; ++i) {
            runtime.poll();
            raw.physical = static_cast<std::uint16_t>(i);
            DualSenseInputState state;
            runtime.process(state, raw, {}, started + std::chrono::milliseconds(40 * i));
        }
        assert(std::chrono::steady_clock::now() - started < 2s);
        server.reset(); // with a client connected and I/O pending
    }
    runtime.releaseAll();
    runtime.flushOutput();
    assert(keyboard.take() == "+41 -41");
}

void pipeStopsWhileWaiting() {
    Keyboard keyboard;
    MappingRuntime runtime(std::nullopt, std::make_unique<FakeInjector>(keyboard));
    std::string error;
    const std::string token(32, 'A');
    for (int i = 0; i < 20; ++i) {
        auto server = asb::platform::createMappingPipeServer(
            token.substr(0, 24) + std::to_string(10000000 + GetCurrentProcessId() % 1000000),
            runtime, ownPath(), error);
        assert(server);
    }
}
#endif

// Passes of the input loop with the PS button down or up.
bool ps(Harness& h, bool down, int milliseconds) {
    h.raw.physical = down ? button::kPs : 0;
    bool seen = false;
    for (int i = 0; i < milliseconds; i += 10) seen = (h.step(10).buttons & button::kPs) != 0;
    return seen;
}

void psDoubleTapRunsAndSingleStaysPs() {
    Harness h;
    h.connect();
    h.load({"MAP PS double run:play"}, 4);
    h.step();
    (void)h.lines();
    ps(h, false, 2100); // past the power-on window

    // A double tap runs the action; the game never sees PS.
    assert(!ps(h, true, 60));
    assert(!ps(h, false, 100));
    assert(!ps(h, true, 60));
    for (int i = 0; i < 60; ++i) assert(!ps(h, false, 10));
    assert(h.lines().find("RUN play 4\n") != std::string::npos);

    // A single tap reaches the game, after the 250 ms window.
    assert(!ps(h, true, 60));
    assert(!ps(h, false, 240));
    assert(ps(h, false, 20));
    assert(!ps(h, false, 100));
    assert(h.lines().find("RUN ") == std::string::npos);

    // A hold passes through after 250 ms and stays for as long as it lasts.
    assert(!ps(h, true, 240));
    assert(ps(h, true, 30));
    assert(ps(h, true, 2000));
    assert(!ps(h, false, 20));
    assert(!ps(h, false, 600));

    // Another button while PS is down is a chord: PS is given at once.
    assert(!ps(h, true, 50));
    h.raw.physical = button::kPs | button::kCross;
    assert((h.step(10).buttons & button::kPs) != 0);
    assert(!ps(h, false, 600));
    assert(h.lines().find("RUN ") == std::string::npos);
}

void powerOnPsIsIgnored() {
    Harness h;
    h.connect();
    h.load({"MAP PS double run:play"}, 4);
    (void)h.lines();
    // Held as the session starts, however long.
    assert(!ps(h, true, 3000));
    assert(!ps(h, false, 100));
    assert(!ps(h, true, 60));
    assert(!ps(h, false, 600) && h.lines().find("RUN ") == std::string::npos);

    // After the controller returned: taps in the first moments count for nothing.
    h.runtime.setControllerPresent(false);
    h.runtime.setControllerPresent(true);
    assert(!ps(h, true, 60));
    assert(!ps(h, false, 100));
    assert(!ps(h, true, 60));
    assert(!ps(h, false, 600) && h.lines().find("RUN ") == std::string::npos);
    ps(h, false, 1500);
    ps(h, true, 60);
    ps(h, false, 100);
    ps(h, true, 60);
    ps(h, false, 100);
    assert(h.lines().find("RUN play 4\n") != std::string::npos);
}

void psIsUntouchedWithoutADoubleTapOrWhenStopped() {
    Harness plain;
    plain.connect();
    plain.load({"MAP M1 single key:41"});
    assert(ps(plain, true, 20) && !ps(plain, false, 20));

    Harness h;
    h.connect();
    h.load({"MAP PS double run:play"}, 4);
    ps(h, false, 2100);
    h.raw.physical = button::kCreate | button::kOptions | button::kL1 | button::kR1;
    for (int i = 0; i < 80; ++i) h.step(10);
    h.raw.physical = 0;
    h.step(10);
    (void)h.lines();
    assert(ps(h, true, 20) && !ps(h, false, 100));
    assert(ps(h, true, 20) && !ps(h, false, 100));
    assert(h.lines().find("RUN ") == std::string::npos);
}

} // namespace

int main(int argc, char** argv) {
#ifdef _WIN32
    if (argc == 3 && std::string_view(argv[1]) == "--pipe-client") return pipeClient(argv[2]);
#else
    (void)argc;
    (void)argv;
#endif
    trayKeysAreOwnedApartAndReleased();
    psDoubleTapRunsAndSingleStaysPs();
    powerOnPsIsIgnored();
    psIsUntouchedWithoutADoubleTapOrWhenStopped();
    quietFailures();
    noProfileChangesNothing();
    profileReplacesRearMapAndClearRestoresIt();
    errorsKeepTheOldProfile();
    heldRunsAndStop();
    liveInput();
    modeButtonTapAndSuppression();
    captureReleasesAndNeutralizes();
    captureClosesMenuAndSwitcher();
    captureTimesOut();
    captureEndsAndSurvives();
    captureTakesTheModeButton();
    captureOffChangesNothing();
    shortTapsReachInput();
    captureFuzz();
    overflowDropsPressesNeverReleases();
    blockedInputReportsOnce();
    shutdownReleasesEverything();
#ifdef _WIN32
    pipeLoopback();
    pipeStopsWhileWaiting();
    pipeServesOnlyItsTray();
#endif
}
