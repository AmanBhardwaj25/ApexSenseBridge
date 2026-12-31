#pragma once

#ifdef NDEBUG
#undef NDEBUG
#endif

#include "mapping/MappingEngine.h"
#include "mapping/ProfileParser.h"

#include <cassert>
#include <cstdio>
#include <cstdlib>
#include <initializer_list>
#include <set>
#include <string>
#include <vector>

#ifdef _MSC_VER
#include <crtdbg.h>
#endif

namespace test {

using namespace std::chrono_literals;
using asb::dualsense::DualSenseInputState;
using asb::mapping::MappingEngine;
using asb::mapping::Profile;
namespace button = asb::dualsense::button;

// A failed assert ends the test instead of opening a dialog.
inline void quietFailures() {
#ifdef _MSC_VER
    _set_abort_behavior(0, _WRITE_ABORT_MSG | _CALL_REPORTFAULT);
    _CrtSetReportMode(_CRT_ASSERT, _CRTDBG_MODE_FILE);
    _CrtSetReportFile(_CRT_ASSERT, _CRTDBG_FILE_STDERR);
    _set_error_mode(_OUT_TO_STDERR);
#endif
}

inline std::shared_ptr<const Profile> profile(const std::vector<std::string>& lines,
                                              std::optional<unsigned> mode = std::nullopt,
                                              std::uint32_t revision = 7) {
    asb::mapping::ParseError error;
    auto result = asb::mapping::parseProfile(lines, revision, mode, error);
    if (!result) std::fprintf(stderr, "line %zu: %s\n", error.line, error.text.c_str());
    assert(result);
    return result;
}

inline std::uint32_t mask(std::initializer_list<const char*> names) {
    std::uint32_t result = 0;
    for (const std::string name : names) {
        bool found = false;
        for (std::size_t i = 0; i < asb::mapping::kSourceCount; ++i) {
            if (asb::mapping::kSourceNames[i] == name) {
                result |= asb::mapping::sourceBit(i);
                found = true;
            }
        }
        assert(found);
    }
    return result;
}

// Records output and fails on a repeated press or a release of nothing.
class Sink final : public asb::mapping::MappingSink {
public:
    std::vector<std::string> log;
    std::set<std::uint16_t> keys;
    std::set<int> buttons;

    void key(std::uint16_t code, bool down) override {
        if (down) assert(keys.insert(code).second);
        else assert(keys.erase(code) == 1);
        char text[12];
        std::snprintf(text, sizeof(text), "%c%X", down ? '+' : '-', static_cast<unsigned>(code));
        log.push_back(text);
    }
    void mouse(asb::mapping::MouseButton mouseButton, bool down) override {
        const int code = static_cast<int>(mouseButton);
        if (down) assert(buttons.insert(code).second);
        else assert(buttons.erase(code) == 1);
        log.push_back((down ? "+m" : "-m") + std::to_string(code));
    }
    void wheel(asb::mapping::WheelDirection direction) override {
        log.push_back("w" + std::to_string(static_cast<int>(direction)));
    }
    void run(const std::string& id, std::uint32_t revision) override {
        log.push_back("run " + id + " " + std::to_string(revision));
    }
    void repeatKey(std::uint16_t code) override {
        assert(keys.count(code) == 1);
        char text[12];
        std::snprintf(text, sizeof(text), "*%X", static_cast<unsigned>(code));
        log.push_back(text);
    }
    std::vector<std::string> menus;
    void menu(const std::string& line) override { menus.push_back(line); }
    void type(std::uint8_t code) override { log.push_back("type " + std::to_string(code)); }
    std::string takeMenu() {
        std::string joined;
        for (const auto& entry : menus) joined += (joined.empty() ? "" : "; ") + entry;
        menus.clear();
        return joined;
    }
    [[nodiscard]] std::string take() {
        std::string joined;
        for (const auto& entry : log) joined += (joined.empty() ? "" : " ") + entry;
        log.clear();
        return joined;
    }
    [[nodiscard]] bool idle() const { return keys.empty() && buttons.empty(); }
};

struct Rig {
    Sink sink;
    MappingEngine engine{sink};
    MappingEngine::Clock::time_point now{std::chrono::seconds(100)};
    std::uint32_t down = 0;

    Rig() = default;
    explicit Rig(const std::vector<std::string>& lines) { engine.setProfile(profile(lines)); }

    void step() { engine.step(down, now); }
    // Changes the held buttons one millisecond later.
    void set(std::uint32_t sources) {
        now += 1ms;
        down = sources;
        step();
    }
    void set(std::initializer_list<const char*> names) { set(mask(names)); }
    void wait(std::chrono::milliseconds time) {
        for (auto passed = 0ms; passed < time; passed += 1ms) {
            now += 1ms;
            step();
        }
    }
    // As the loop does it: the physical state, then the engine's changes.
    [[nodiscard]] DualSenseInputState output(DualSenseInputState state = {}) const {
        engine.compose(state);
        return state;
    }
};

inline DualSenseInputState pressing(std::uint16_t buttons, std::uint8_t dpad = 0) {
    DualSenseInputState state;
    state.buttons = buttons;
    state.dpad = dpad;
    return state;
}

} // namespace test
