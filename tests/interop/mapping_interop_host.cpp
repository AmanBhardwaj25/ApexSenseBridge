// Test-only host: the real mapping pipe, runtime, parser and engine around a
// scripted controller. The keyboard/mouse output only prints. The SendInput
// source file is not part of this program.
#include "mapping/MappingRuntime.h"
#include "mapping/ModeButtonFilter.h"
#include "platform/MappingPlatform.h"
#include "platform/SessionControl.h"

#include <atomic>
#include <chrono>
#include <cstdio>
#include <deque>
#include <iostream>
#include <mutex>
#include <sstream>
#include <string>
#include <thread>

namespace {

using namespace asb;
using namespace std::chrono_literals;

std::mutex gPrint;
// What "keyboard on|off" says: no virtual keyboard until a test asks for one.
std::atomic_bool gKeyboard{false};

void print(const std::string& line) {
    std::lock_guard lock(gPrint);
    std::fputs((line + '\n').c_str(), stdout);
    std::fflush(stdout);
}

class PrintingInjector final : public mapping::InputInjector {
public:
    bool keyboardActive() noexcept override { return gKeyboard.load(); }

    bool send(const mapping::OutputEvent& event) noexcept override {
        static constexpr const char* kTypes[]{"K", "M", "W"};
        char line[48];
        if (event.type == mapping::OutputEvent::Type::Move ||
            event.type == mapping::OutputEvent::Type::Scroll) {
            std::snprintf(line, sizeof(line), "%s %d %d",
                          event.type == mapping::OutputEvent::Type::Move ? "MOVE" : "SCROLL",
                          event.x, event.y);
            print(line);
            return true;
        }
        std::snprintf(line, sizeof(line), "SEND %s %c%X",
                      event.type == mapping::OutputEvent::Type::TrayKey
                          ? "T" : kTypes[static_cast<int>(event.type)],
                      event.down ? '+' : '-',
                      static_cast<unsigned>(event.code));
        print(line);
        return true;
    }
};

struct Controller {
    platform::PhysicalRawButtons raw{};
    std::uint8_t lx = 128, ly = 128, rx = 128, ry = 128;
    std::int16_t gyroX = 0;

    bool set(const std::string& name, bool down) {
        std::size_t index = 0;
        while (index < mapping::kSourceCount && mapping::kSourceNames[index] != name) ++index;
        if (name == "Mute") {
            buttons(dualsense::button::kMute, down);
            return true;
        }
        if (index == mapping::kSourceCount) return false;
        namespace button = dualsense::button;
        static constexpr std::uint16_t kBits[]{
            button::kCross, button::kCircle, button::kSquare, button::kTriangle, button::kL1,
            button::kR1, button::kL2, button::kR2, button::kL3, button::kR3, button::kCreate,
            button::kOptions, button::kPs, button::kTouchpadClick};
        if (index >= mapping::source::kM1) {
            const auto mask = platform::rear::kRearButtonMasks[index - mapping::source::kM1];
            raw.rear = static_cast<std::uint8_t>(down ? raw.rear | mask : raw.rear & ~mask);
        } else if (index >= mapping::source::kDpadUp) {
            const auto mask = 1U << (index - mapping::source::kDpadUp);
            raw.dpad = static_cast<std::uint8_t>(down ? raw.dpad | mask : raw.dpad & ~mask);
        } else {
            buttons(kBits[index], down);
            if (index == mapping::source::kL2) raw.l2 = down ? 255 : 0;
            if (index == mapping::source::kR2) raw.r2 = down ? 255 : 0;
        }
        return true;
    }

    void buttons(std::uint16_t mask, bool down) {
        raw.physical = static_cast<std::uint16_t>(down ? raw.physical | mask : raw.physical & ~mask);
    }
};

} // namespace

int main(int argc, char** argv) {
    if (argc < 4 || !platform::isValidSessionToken(argv[1])) {
        std::fputs("usage: host <32 hex token> <M1-M4 mode button> <client exe>\n", stderr);
        return 2;
    }
    std::optional<unsigned> modeSource;
    std::uint8_t modeMask = 0;
    {
        for (unsigned i = 0; i < 4; ++i) {
            if (platform::rear::kRearButtonNames[i] == argv[2]) {
                modeSource = mapping::source::kM1 + i;
                modeMask = platform::rear::kRearButtonMasks[i];
            }
        }
        if (!modeSource) return 2;
    }

    mapping::MappingRuntime runtime(modeSource, std::make_unique<PrintingInjector>());
    std::string error;
    // The test program that started this host is the only client it serves.
    auto server = platform::createMappingPipeServer(argv[1], runtime, argv[3], error);
    if (!server) {
        std::fputs((error + '\n').c_str(), stderr);
        return 1;
    }

    std::mutex inputMutex;
    std::deque<std::string> commands;
    std::thread reader([&] {
        std::string line;
        while (std::getline(std::cin, line)) {
            std::lock_guard lock(inputMutex);
            commands.push_back(line);
        }
        std::lock_guard lock(inputMutex);
        commands.push_back("quit");
    });
    // Blocked in getline until the parent closes stdin; never joined early.
    reader.detach();

    Controller controller;
    controller.raw.valid = true;
    mapping::ModeButtonFilter filter(modeMask);
    dualsense::DualSenseInputState last{};
    print("READY");
    const auto lifetime = std::chrono::steady_clock::now() + 10min;
    for (bool running = true; running && std::chrono::steady_clock::now() < lifetime;) {
        std::string command;
        {
            std::lock_guard lock(inputMutex);
            if (!commands.empty()) {
                command = commands.front();
                commands.pop_front();
            }
        }
        std::istringstream words(command);
        std::string verb, word;
        words >> verb;
        if (verb == "quit") running = false;
        if (verb == "keyboard") {
            words >> word;
            gKeyboard = word == "on";
        }
        if (verb == "press" || verb == "release") {
            while (words >> word) {
                if (!controller.set(word, verb == "press")) print("BAD " + word);
            }
        } else if (verb == "sticks") {
            int lx = 128, ly = 128, rx = 128, ry = 128;
            words >> lx >> ly >> rx >> ry;
            controller.lx = static_cast<std::uint8_t>(lx);
            controller.ly = static_cast<std::uint8_t>(ly);
            controller.rx = static_cast<std::uint8_t>(rx);
            controller.ry = static_cast<std::uint8_t>(ry);
        } else if (verb == "triggers") {
            int l2 = 0, r2 = 0;
            words >> l2 >> r2;
            controller.raw.l2 = static_cast<std::uint8_t>(l2);
            controller.raw.r2 = static_cast<std::uint8_t>(r2);
        } else if (verb == "gyro") {
            int value = 0;
            words >> value;
            controller.gyroX = static_cast<std::int16_t>(value);
        } else if (!command.empty() && verb != "quit" && verb != "keyboard") {
            print("BAD " + verb);
        }

        // The same order as the bridge's input loop.
        runtime.poll();
        if (runtime.takeProfileChange()) filter.forgetAction();
        const auto now = std::chrono::steady_clock::now();
        dualsense::DualSenseInputState state;
        state.lx = controller.lx;
        state.ly = controller.ly;
        state.rx = controller.rx;
        state.ry = controller.ry;
        state.gyroX = controller.gyroX;
        state.buttons = controller.raw.physical;
        state.dpad = controller.raw.dpad;
        state.l2 = controller.raw.l2;
        state.r2 = controller.raw.r2;
        auto raw = controller.raw;
        runtime.restorePhysical(state, raw);
        runtime.gate(state, raw, now);
        if (runtime.takeCaptureChange() || runtime.captured()) filter.reset();
        if (modeSource && !runtime.captured()) {
            const auto events = filter.apply(state, raw, {}, now);
            if (events.tapped) runtime.modeTap(now);
            if (events.requested) print("SWITCH");
        }
        runtime.process(state, raw, {}, now);
        if (runtime.takeStopPulse()) print("PULSE");
        if (const auto pulses = runtime.takeMousePulse()) print("BUZZ " + std::to_string(pulses));
        // What the bridge would hand to the controller switcher.
        const auto type = runtime.takeTypeRequest();
        if (type.requested) print("TYPE " + std::to_string(static_cast<unsigned>(*type.requested)));
        if (type.saveRequested) print("TYPE save");
        if (state != last) {
            last = state;
            char line[96];
            std::snprintf(line, sizeof(line), "STATE %X %X %u %u %u %u %u %u %d",
                          static_cast<unsigned>(state.buttons), static_cast<unsigned>(state.dpad),
                          state.l2, state.r2, state.lx, state.ly, state.rx, state.ry, state.gyroX);
            print(line);
        }
        if (!command.empty() && running) print("ACK");
        std::this_thread::sleep_for(1ms);
    }
    runtime.releaseAll();
    runtime.flushOutput();
    server.reset();
    return 0;
}
