// The virtual keyboard and mouse output, on fake devices and a fake fallback:
// these tests never send real input.
#include "mapping_test_support.h"

#include "mapping/MappingRuntime.h"
#include "mapping/VirtualHidInjector.h"

#include <algorithm>
#include <memory>

using namespace test;
using namespace asb::mapping;

namespace {

using State = HidDevices::State;

// What both outputs received, in order.
struct Log {
    std::vector<std::string> events;
    State keyboard = State::Ready;
    State mouse = State::Ready;
    bool accepts = true;   // the devices take reports
    bool fallback = true;  // the fallback takes events
    int buttons = 0;
    long long x = 0, y = 0;
    HidDevices::Clock::time_point now{std::chrono::seconds(10)};
    std::vector<long long> gaps; // ms of each pause

    std::string take() {
        std::string joined;
        for (const auto& event : events) joined += (joined.empty() ? "" : " ") + event;
        events.clear();
        return joined;
    }
};

// "K[modifiers:usage,usage]" and "M[buttons x y wheel pan]".
class FakeDevices final : public HidDevices {
public:
    explicit FakeDevices(Log& log) : log_(log) {}
    State keyboardState() noexcept override { return log_.keyboard; }
    State mouseState() noexcept override { return log_.mouse; }
    bool send(const KeyboardReport& report) noexcept override {
        if (!log_.accepts) return false;
        char text[64];
        std::snprintf(text, sizeof(text), "K[%X:", report.modifiers);
        std::string line = text;
        bool first = true;
        for (unsigned usage = 0; usage < 256; ++usage) {
            if ((report.keys[usage / 8] & (1U << (usage % 8))) == 0) continue;
            std::snprintf(text, sizeof(text), "%s%X", first ? "" : ",", usage);
            line += text;
            first = false;
        }
        log_.events.push_back(line + "]");
        return true;
    }
    bool send(const MouseReport& report) noexcept override {
        if (!log_.accepts) return false;
        char text[64];
        std::snprintf(text, sizeof(text), "M[%X %d %d %d %d]", report.buttons, report.x, report.y,
                      report.wheel, report.pan);
        log_.events.emplace_back(text);
        log_.x += report.x;
        log_.y += report.y;
        log_.buttons = report.buttons;
        return true;
    }
    Clock::time_point now() noexcept override { return log_.now; }
    void pause(Clock::duration duration) noexcept override {
        log_.now += duration;
        log_.gaps.push_back(
            std::chrono::duration_cast<std::chrono::milliseconds>(duration).count());
    }

private:
    Log& log_;
};

// "+41" and "-41" for keys, "+m0" buttons, "w0" wheel, "move x y", "scroll x y".
class FakeFallback final : public InputInjector {
public:
    explicit FakeFallback(Log& log) : log_(log) {}
    bool send(const OutputEvent& event) noexcept override {
        if (!log_.fallback) return false;
        char text[48];
        const char sign = event.down ? '+' : '-';
        switch (event.type) {
        case OutputEvent::Type::Key:
            std::snprintf(text, sizeof(text), "%c%X%s", sign, event.code, event.repeat ? "r" : "");
            break;
        case OutputEvent::Type::TrayKey:
            std::snprintf(text, sizeof(text), "%ct%X", sign, event.code);
            break;
        case OutputEvent::Type::Mouse:
            std::snprintf(text, sizeof(text), "%cm%X", sign, event.code);
            break;
        case OutputEvent::Type::Wheel:
            std::snprintf(text, sizeof(text), "w%X", event.code);
            break;
        default:
            std::snprintf(text, sizeof(text), "%s %d %d",
                          event.type == OutputEvent::Type::Move ? "move" : "scroll", event.x,
                          event.y);
        }
        log_.events.emplace_back(text);
        return true;
    }

private:
    Log& log_;
};

// A US layout, as MapVirtualKey reports it.
std::uint32_t scanOf(std::uint16_t vk) {
    struct Scan { std::uint16_t vk; std::uint32_t scan; };
    static constexpr Scan scans[]{
        {0x08, 0x0E}, {0x09, 0x0F}, {0x0D, 0x1C}, {0x10, 0x2A}, {0x11, 0x1D}, {0x12, 0x38},
        {0x13, 0x45}, {0x1B, 0x01}, {0x25, 0x4B}, {0x26, 0x48}, {0x27, 0x4D}, {0x28, 0x50},
        {0x2C, 0x54}, {0x41, 0x1E}, {0x42, 0x30}, {0x43, 0x2E}, {0x44, 0x20}, {0x45, 0x12},
        {0x46, 0x21}, {0x47, 0x22}, {0x48, 0x23}, {0x57, 0x11}, {0x5B, 0xE05B}, {0x60, 0x52},
        {0x6F, 0xE035}, {0x73, 0x3E}, {0x87, 0x76}, {0xA1, 0x36}, {0xA3, 0xE01D},
        {0xA5, 0xE038}, {0xAD, 0xE020}, {0xB3, 0xE022}};
    for (const auto& entry : scans) {
        if (entry.vk == vk) return entry.scan;
    }
    return 0;
}

std::unique_ptr<VirtualHidInjector> injector(Log& log) {
    return std::make_unique<VirtualHidInjector>(std::make_unique<FakeDevices>(log),
                                                std::make_unique<FakeFallback>(log), scanOf);
}

OutputEvent key(std::uint16_t code, bool down) { return {OutputEvent::Type::Key, code, down}; }
OutputEvent repeat(std::uint16_t code) {
    return {OutputEvent::Type::Key, code, true, 0, 0, true};
}
OutputEvent button(MouseButton which, bool down) {
    return {OutputEvent::Type::Mouse, static_cast<std::uint16_t>(which), down};
}
OutputEvent wheel(WheelDirection direction) {
    return {OutputEvent::Type::Wheel, static_cast<std::uint16_t>(direction), true};
}
OutputEvent move(int x, int y) { return {OutputEvent::Type::Move, 0, false, x, y}; }

void usages() {
    const auto of = [](std::uint16_t code) {
        const auto found = hidKey(keyStroke(code, scanOf(static_cast<std::uint16_t>(code & 0xFF))));
        return found ? found->modifier * 256 + found->usage : -1;
    };
    assert(of(0x41) == 0x04 && of(0x57) == 0x1A && of(0x1B) == 0x29 && of(0x0D) == 0x28);
    assert(of(kNumpadEnter) == 0x58 && of(0x60) == 0x62 && of(0x6F) == 0x54);
    assert(of(0x26) == 0x52 && of(0x25) == 0x50 && of(0x28) == 0x51 && of(0x27) == 0x4F);
    assert(of(0x2C) == 0x46 && of(0x13) == 0x48 && of(0x87) == 0x73 && of(0x73) == 0x3D);
    assert(of(0x11) == 0x100 && of(0xA3) == 0x1000 && of(0x10) == 0x200 && of(0xA1) == 0x2000);
    assert(of(0x12) == 0x400 && of(0xA5) == 0x4000 && of(0x5B) == 0x800);
    // Media keys and keys the layout does not have.
    assert(of(0xAD) == -1 && of(0xB3) == -1 && of(0x99) == -1);
}

void chordsAndRollover() {
    Log log;
    auto output = injector(log);
    for (const auto code : std::initializer_list<std::uint16_t>{0x11, 0x10, 0x41}) assert(output->send(key(code, true)));
    assert(log.take() == "K[1:] K[3:] K[3:4]");
    // Every change is far enough from the one before to be read on its own.
    assert((log.gaps == std::vector<long long>{4, 4}));
    for (const auto code : std::initializer_list<std::uint16_t>{0x42, 0x43, 0x44, 0x45, 0x46, 0x47, 0x48}) output->send(key(code, true));
    assert(log.events.back() == "K[3:4,5,6,7,8,9,A,B]");
    log.take();
    for (const auto code : std::initializer_list<std::uint16_t>{0x48, 0x47, 0x46, 0x45, 0x44, 0x43, 0x42, 0x41, 0x10, 0x11}) {
        assert(output->send(key(code, false)));
    }
    assert(log.events.back() == "K[0:]");
    log.take();

    // Two codes for one key: letting go of one keeps it down.
    output->send(key(0x10, true));
    output->send(key(0xA0, true)); // not in the fake layout: fallback
    output->send(key(0x10, false));
    assert(log.take() == "K[2:] +A0 K[0:]");
    output->send(key(0xA0, false));
    assert(log.take() == "-A0");
}

void mouseReports() {
    Log log;
    auto output = injector(log);
    output->send(button(MouseButton::Left, true));
    output->send(button(MouseButton::X2, true));
    output->send(move(3, -2));
    output->send(button(MouseButton::Left, false));
    output->send(button(MouseButton::X2, false));
    assert(log.take() == "M[1 0 0 0 0] M[11 0 0 0 0] M[11 3 -2 0 0] M[10 0 0 0 0] M[0 0 0 0 0]");

    for (const auto direction : {WheelDirection::Up, WheelDirection::Down, WheelDirection::Left,
                                 WheelDirection::Right}) {
        output->send(wheel(direction));
    }
    assert(log.take() == "M[0 0 0 1 0] M[0 0 0 -1 0] M[0 0 0 0 -1] M[0 0 0 0 1]");

    log.x = log.y = 0;
    log.gaps.clear();
    assert(output->send(move(80000, -40000)));
    assert(log.take() == "M[0 32767 -32767 0 0] M[0 32767 -7233 0 0] M[0 14466 0 0 0]");
    assert(log.x == 80000 && log.y == -40000);
    assert((log.gaps == std::vector<long long>{4, 4}));

    // Smooth scrolling never goes to the device.
    output->send({OutputEvent::Type::Scroll, 0, false, 0, 17});
    assert(log.take() == "scroll 0 17");
}

void fallbackUntilReady() {
    Log log;
    log.keyboard = log.mouse = State::Starting;
    auto output = injector(log);
    output->send(key(0x41, true));
    output->send(button(MouseButton::Right, true));
    output->send(move(1, 1));
    output->send(wheel(WheelDirection::Up));
    assert(log.take() == "+41 +m1 move 1 1 w0");
    log.keyboard = log.mouse = State::Ready;
    // Released the way they were pressed; new presses use the devices.
    output->send(repeat(0x41));
    output->send(key(0x41, false));
    output->send(button(MouseButton::Right, false));
    output->send(key(0x42, true));
    assert(log.take() == "+41r -41 -m1 K[0:5]");
    assert(!output->degraded());
}

void mediaKeysUseTheFallback() {
    Log log;
    auto output = injector(log);
    output->send(key(0xAD, true));
    output->send(key(0x41, true));
    output->send(key(0xAD, false));
    assert(log.take() == "+AD K[0:4] -AD");
    assert(!output->degraded());
}

void lossInTheMiddleOfAHold() {
    Log log;
    auto output = injector(log);
    output->send(key(0x26, true));
    output->send(button(MouseButton::Left, true));
    log.take();
    log.keyboard = State::Gone;
    // Windows does not let go by itself: the fallback releases what was held.
    assert(output->send(repeat(0x26)));
    assert(output->send(key(0x26, false)));
    assert(log.take() == "+26r -26" && output->degraded());
    output->send(key(0x41, true));
    output->send(key(0x41, false));
    assert(log.take() == "+41 -41");
    // The mouse is still there.
    output->send(button(MouseButton::Left, false));
    assert(log.take() == "M[0 0 0 0 0]");

    log.accepts = false;
    output->send(move(5, 0));
    output->send(button(MouseButton::Left, true));
    output->send(button(MouseButton::Left, false));
    // The button let go just before may never have arrived.
    assert(log.take() == "-m0 move 5 0 +m0 -m0");
}

// A release handed to a device that was already gone is sent again.
void releaseLostWithTheDevice() {
    Log log;
    auto output = injector(log);
    output->send(key(0x42, true));
    output->send(key(0x42, false));
    log.now += std::chrono::seconds(10); // long delivered
    output->send(key(0x41, true));
    output->send(key(0x41, false));
    log.take();
    log.keyboard = State::Gone;
    output->send(key(0x43, true));
    assert(log.take() == "-41 +43");

    // A report that fails releases what it carried the other way.
    Log other;
    auto second = injector(other);
    second->send(key(0x11, true));
    second->send(key(0x41, true));
    other.take();
    other.accepts = false;
    assert(second->send(key(0x41, false)));
    assert(other.take() == "-41");
    assert(second->send(key(0x11, false)));
    assert(other.take() == "-11");
}

void failedReportFallsBack() {
    Log log;
    auto output = injector(log);
    log.accepts = false;
    assert(output->send(key(0x41, true)));
    assert(output->send(key(0x41, false)));
    assert(log.take() == "+41 -41" && output->degraded());

    // A release the fallback refuses is kept and tried again.
    log.fallback = true;
    output->send(key(0x42, true));
    log.fallback = false;
    assert(!output->send(key(0x42, false)));
    log.fallback = true;
    assert(output->send(key(0x42, false)));
    assert(log.take() == "+42 -42");
}

void olderLibraryHasNoMouse() {
    Log log;
    log.mouse = State::Off;
    auto output = injector(log);
    output->send(key(0x41, true));
    output->send(button(MouseButton::Left, true));
    output->send(move(2, 2));
    output->send(wheel(WheelDirection::Down));
    assert(log.take() == "K[0:4] +m0 move 2 2 w1");
    assert(!output->degraded());
}

void repeatOnlyOnTheFallback() {
    Log log;
    auto output = injector(log);
    output->send(key(0x26, true));
    log.take();
    assert(output->send(repeat(0x26)));
    assert(log.take().empty());
    output->send(key(0x26, false));
}

// What a held real key would repeat to harm is tapped.
void oneShotsAreTapped() {
    const auto pressed = [](std::initializer_list<std::uint16_t> codes) {
        Log log;
        auto output = injector(log);
        for (const auto code : codes) output->send(key(code, true));
        const auto last = *(codes.end() - 1);
        const auto down = log.take();
        output->send(repeat(last));
        output->send(key(last, false));
        const auto release = log.take();
        return std::pair{down, release};
    };
    using Result = std::pair<std::string, std::string>;
    assert((pressed({0x12, 0x73}) == Result{"K[4:] K[4:3D] K[4:]", ""}));  // Alt+F4
    assert((pressed({0x12, 0x09}) == Result{"K[4:] K[4:2B] K[4:]", ""}));  // Alt+Tab
    assert((pressed({0x5B, 0x44}) == Result{"K[8:] K[8:7] K[8:]", ""}));   // Win+D
    assert((pressed({0x11, 0x10, 0x1B}) == Result{"K[1:] K[3:] K[3:29] K[3:]", ""}));
    // Everything else is held, as on a keyboard.
    assert((pressed({0x11, 0x43}) == Result{"K[1:] K[1:6]", "K[1:]"}));    // Ctrl+C
    assert((pressed({0x1B}) == Result{"K[0:29]", "K[0:]"}));
    assert((pressed({0x5B}) == Result{"K[8:]", "K[0:]"}));
}

// The dispatcher releases through the devices, and reports a loss once per profile.
void dispatcherReleasesAndReports() {
    Log log;
    int lost = 0, failed = 0;
    {
        InputDispatcher dispatcher(injector(log), {}, [&] { ++failed; });
        dispatcher.setDegradedHandler([&] { ++lost; });
        dispatcher.submit(key(0x11, true));
        dispatcher.submit(key(0x41, true));
        dispatcher.submit(button(MouseButton::Left, true));
        dispatcher.flush();
    }
    assert(log.take() == "K[1:] K[1:4] M[1 0 0 0 0] M[0 0 0 0 0] K[1:] K[0:]");
    assert(lost == 0 && failed == 0);

    log.keyboard = State::Gone;
    InputDispatcher dispatcher(injector(log), {}, [&] { ++failed; });
    dispatcher.setDegradedHandler([&] { ++lost; });
    for (int i = 0; i < 3; ++i) {
        dispatcher.submit(key(0x41, true));
        dispatcher.submit(key(0x41, false));
    }
    dispatcher.flush();
    assert(lost == 1 && failed == 0);
    dispatcher.rearmErrorReport();
    dispatcher.submit(key(0x41, true));
    dispatcher.flush();
    assert(lost == 2);
}

// Every release path of the runtime ends with an empty report.
void runtimeReleasePaths() {
    Log log;
    MappingRuntime runtime(std::nullopt, injector(log));
    MappingRuntime::Clock::time_point now{std::chrono::seconds(100)};
    const asb::platform::rear::RearButtonBindings rearMap{};
    const auto send = [&](const std::string& line) {
        runtime.clientData(line + "\n");
        runtime.poll(now);
    };
    const auto run = [&](std::uint16_t buttons) {
        for (int i = 0; i < 100; ++i) {
            now += std::chrono::milliseconds(1);
            DualSenseInputState state{};
            state.lx = state.ly = state.rx = state.ry = 128;
            state.buttons = buttons;
            asb::platform::PhysicalRawButtons raw{};
            raw.valid = true;
            raw.physical = buttons;
            runtime.poll(now);
            runtime.restorePhysical(state, raw);
            runtime.gate(state, raw, now);
            runtime.process(state, raw, rearMap, now);
        }
        runtime.flushOutput();
    };
    const auto connect = [&] {
        runtime.clientConnected();
        send("HELLO 1");
        send("PROFILE BEGIN 1");
        send("MAP Cross single key:41");
        send("PROFILE END 1");
        run(0);
    };
    const auto hold = [&] {
        run(0);
        run(button::kCross);
        assert(log.take() == "K[0:4]");
    };
    const auto released = [&] {
        runtime.flushOutput();
        assert(log.take() == "K[0:]");
        run(0);
        assert(log.take().empty());
    };
    connect();

    hold();
    runtime.releaseAll(); // stop
    released();

    hold();
    send("PROFILE BEGIN 2");
    send("MAP Circle single key:42");
    send("PROFILE END 2");
    run(button::kCross);
    released();
    send("PROFILE BEGIN 3");
    send("MAP Cross single key:41");
    send("PROFILE END 3");

    hold();
    send("CAPTURE ON");
    released();
    send("CAPTURE OFF");

    hold();
    runtime.releaseAll(); // controller lost
    runtime.setControllerPresent(false);
    released();
    runtime.setControllerPresent(true);
}

} // namespace

void trayKeysShareTheKeyboard() {
    // As many scan codes as the Tray's own table lists.
    int usable = 0;
    for (int code = 0; code <= 0xE0FF; code += code == 0xFF ? 0xE000 - 0xFF : 1) {
        if (hidKey(scanStroke(static_cast<std::uint16_t>(code)))) ++usable;
    }
    assert(usable == 123);

    Log log;
    VirtualHidInjector injector(std::make_unique<FakeDevices>(log),
                                std::make_unique<FakeFallback>(log),
                                [](std::uint16_t vk) { return vk == 0x41 ? 0x1EU : 0U; });
    assert(injector.keyboardActive());
    const OutputEvent mapped{OutputEvent::Type::Key, 0x41, true};
    const OutputEvent tray{OutputEvent::Type::TrayKey, 0x1E, true};
    const auto up = [](OutputEvent event) {
        event.down = false;
        return event;
    };
    // The same key from both: it stays down until both let go.
    injector.send(mapped);
    injector.send(tray);
    injector.send(up(tray));
    assert(log.take() == "K[0:4] K[0:4] K[0:4]");
    injector.send(up(mapped));
    assert(log.take() == "K[0:]");
    injector.send(tray);
    injector.send(mapped);
    injector.send(up(mapped));
    injector.send(up(tray));
    assert(log.take() == "K[0:4] K[0:4] K[0:4] K[0:]");

    // Losing the keyboard moves the Tray's keys to the fallback too, and the
    // second holder's release is the one that lifts the key.
    injector.send(mapped);
    injector.send(tray);
    log.take();
    log.keyboard = State::Gone;
    injector.send(up(tray));
    assert(!injector.keyboardActive() && log.take().empty());
    injector.send(up(mapped));
    assert(log.take() == "-41");
    injector.send(tray);
    injector.send(up(tray));
    assert(log.take() == "+t1E -t1E");
}

int main() {
    trayKeysShareTheKeyboard();
    quietFailures();
    usages();
    chordsAndRollover();
    mouseReports();
    fallbackUntilReady();
    mediaKeysUseTheFallback();
    lossInTheMiddleOfAHold();
    releaseLostWithTheDevice();
    failedReportFallsBack();
    olderLibraryHasNoMouse();
    repeatOnlyOnTheFallback();
    oneShotsAreTapped();
    dispatcherReleasesAndReports();
    runtimeReleasePaths();
    std::puts("virtual keyboard and mouse tests passed");
}
