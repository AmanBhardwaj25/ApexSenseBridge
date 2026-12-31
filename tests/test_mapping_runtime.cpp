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
    bool send(const OutputEvent& event) noexcept override {
        std::lock_guard lock(keyboard_.mutex);
        if (keyboard_.blocked) return false;
        char text[16];
        std::snprintf(text, sizeof(text), "%c%s%X", event.down ? '+' : '-',
                      event.type == OutputEvent::Type::Key ? "" :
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
        runtime.poll();
    }
    std::string lines() {
        runtime.poll();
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
        runtime.poll();
        runtime.restorePhysical(state, copy);
        runtime.process(state, copy, rearMap, now);
        return state;
    }
};

constexpr std::uint8_t kM1 = 0x04, kM3 = 0x10;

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
    assert(h.lines() == "HELLO 1 map,tune,keys,input,menu,switcher\nHELD -\n");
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
    assert(h.lines().starts_with("HELLO 1 map,tune,keys,input,menu,switcher,stopped\nSTOPPED\n"));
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
    auto server = asb::platform::createMappingPipeServer(token, runtime, error);
    assert(server);
    assert(!asb::platform::createMappingPipeServer(token, runtime, error)); // first instance only
    assert(!asb::platform::createMappingPipeServer("short", runtime, error));

    PhysicalRawButtons raw{};
    raw.valid = true;
    const auto step = [&] {
        DualSenseInputState state;
        runtime.process(state, raw, {}, MappingRuntime::Clock::now());
    };
    {
        Client client(name);
        client.send("HELLO 1\n");
        client.expect(runtime, "HELLO 1 map,tune,keys,input,menu,switcher\n");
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
            runtime, error);
        assert(server);
    }
}
#endif

} // namespace

int main() {
    quietFailures();
    noProfileChangesNothing();
    profileReplacesRearMapAndClearRestoresIt();
    errorsKeepTheOldProfile();
    heldRunsAndStop();
    liveInput();
    modeButtonTapAndSuppression();
    overflowDropsPressesNeverReleases();
    blockedInputReportsOnce();
    shutdownReleasesEverything();
#ifdef _WIN32
    pipeLoopback();
    pipeStopsWhileWaiting();
#endif
}
