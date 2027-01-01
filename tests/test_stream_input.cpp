// The stream session with fake pads, hiding, check and virtual controller. The
// mapping runtime is the real one. Nothing here touches a device or HidHide.
#include "mapping_test_support.h"

#include "mapping/MappingRuntime.h"
#include "platform/StreamPad.h"
#include "stream/StreamOptions.h"
#include "stream/StreamSession.h"

#include <algorithm>
#include <memory>

namespace {

using namespace test;
using namespace asb;
using Clock = std::chrono::steady_clock;
using controller::ControllerType;
namespace xi = platform::xinputButton;

constexpr auto kDeckM4 = static_cast<std::uint16_t>(xi::kBack | xi::kStart | xi::kLeftThumb);

struct NoOutput final : mapping::InputInjector {
    bool send(const mapping::OutputEvent&) noexcept override { return true; }
};

struct World {
    std::vector<std::string> events;
    std::vector<stream::PadInfo> pads{{L"path1", L"USB\\PAD\\1", {L"USB\\PAD\\1", L"HID\\A"}}};
    platform::XInputSnapshot input;
    bool padGone = false;
    bool hideFails = false;
    bool refreshFails = false;
    bool createFails = false;
    stream::Seen xinput = stream::Seen::Hidden;
    stream::Seen hid = stream::Seen::Hidden;
    std::optional<ControllerType> plugged;
    int controllers = 0;
    bool hidden = false;
    dualsense::DualSenseInputState sent;
    dualsense::VirtualDualSense::FeedbackHandler feedback;
    std::pair<int, int> motors{0, 0};

    [[nodiscard]] bool happened(const std::string& event) const {
        return std::find(events.begin(), events.end(), event) != events.end();
    }
};

struct FakePad final : platform::StreamPad {
    explicit FakePad(World& w) : world(w) {}
    World& world;
    bool read(platform::XInputSnapshot& pad) override {
        pad = world.input;
        return !world.padGone;
    }
    bool rumble(std::uint8_t low, std::uint8_t high) override {
        world.motors = {low, high};
        return true;
    }
};

struct FakePads final : stream::Pads {
    explicit FakePads(World& w) : world(w) {}
    World& world;
    std::vector<stream::PadInfo> list() override { return world.pads; }
    std::unique_ptr<platform::StreamPad> open(const stream::PadInfo& pad) override {
        std::string name;
        for (const auto c : pad.path) name += static_cast<char>(c);
        world.events.push_back("open " + name);
        world.padGone = false;
        return std::make_unique<FakePad>(world);
    }
};

struct FakeHiding final : stream::Hiding {
    explicit FakeHiding(World& w) : world(w) {}
    World& world;
    bool hide(const std::vector<std::wstring>&, std::string& error) override {
        world.events.push_back("hide");
        error = "no HidHide";
        world.hidden = !world.hideFails;
        return world.hidden;
    }
    bool refresh(const std::vector<std::wstring>&, std::string& error) override {
        world.events.push_back("refresh");
        error = "refused";
        return !world.refreshFails;
    }
    bool restore(std::string&) override {
        world.events.push_back("restore");
        world.hidden = false;
        return true;
    }
};

struct FakeGamepad final : controller::GamepadController {
    explicit FakeGamepad(World& w) : world(w) {}
    World& world;
    bool open(ControllerType type, dualsense::VirtualDualSense::FeedbackHandler handler,
              const std::function<bool()>&, std::string& error) override {
        if (world.createFails) {
            error = "no libVIIPER";
            return false;
        }
        assert(!world.plugged && "two virtual controllers");
        world.plugged = type;
        ++world.controllers;
        world.feedback = std::move(handler);
        world.events.push_back("plug");
        return true;
    }
    bool closeAndConfirm(std::string&) override {
        if (world.plugged) world.events.push_back("unplug");
        world.plugged.reset();
        return true;
    }
    bool updateInput(const dualsense::DualSenseInputState& state, std::string&) override {
        world.sent = state;
        return true;
    }
    bool connected() const noexcept override { return world.plugged.has_value(); }
    void close() noexcept override { world.plugged.reset(); }
    std::string backendVersion() const override { return "fake"; }
    std::uint64_t inputUpdates() const noexcept override { return 0; }
    controller::GamepadOutputStats outputStats(ControllerType) const noexcept override {
        return {};
    }
};

struct Rig {
    World world;
    FakePads pads{world};
    FakeHiding hiding{world};
    FakeGamepad gamepad{world};
    Clock::time_point now{std::chrono::hours(1)};
    std::unique_ptr<stream::StreamSession> session;
    std::string error;

    stream::Settings settings() {
        stream::Settings result;
        result.pad = L"USB\\PAD\\1";
        return result;
    }
    bool start(std::optional<stream::Settings> chosen = std::nullopt) {
        stream::Dependencies dependencies{
            pads, hiding,
            [this](const stream::PadInfo&) {
                world.events.push_back("check");
                stream::VisibilityReport report;
                report.xinput = world.xinput;
                report.hid = world.hid;
                report.rawInput = stream::Seen::Visible;
                return report;
            },
            gamepad, [](const std::string&) {}, [] { return false; }};
        session = std::make_unique<stream::StreamSession>(std::move(dependencies),
                                                          chosen ? *chosen : settings());
        return session->start(error);
    }
    void run(std::chrono::milliseconds time) {
        for (auto end = now + time; now < end; now += 2ms) {
            assert(session->step(now, error));
        }
    }
};

void selection() {
    using platform::DeviceNode;
    const auto device = [](const wchar_t* path, const wchar_t* id, const wchar_t* root) {
        return platform::XusbDevice{
            path, {DeviceNode{id, L"xusb22"}, DeviceNode{L"ROOT\\SYSTEM\\1", root}},
            {id, L"HID\\A"}};
    };
    const auto found = stream::viGEmXboxPads({
        device(L"a", L"USB\\VID_045E&PID_028E\\01", L"ViGEmBus"),
        // Our own virtual pad, a real one and another ViGEm type.
        device(L"b", L"USB\\VID_045E&PID_028E\\02", L"usbip2_ude"),
        device(L"c", L"USB\\VID_045E&PID_028E\\03", L"USBHUB3"),
        device(L"d", L"USB\\VID_054C&PID_05C4\\04", L"ViGEmBus"),
    });
    assert(found.size() == 1 && found[0].path == L"a" && found[0].nodes.size() == 2);
    // Not ready until its HID device is there.
    auto early = device(L"a", L"USB\\VID_045E&PID_028E\\01", L"ViGEmBus");
    early.subtree.pop_back();
    assert(stream::viGEmXboxPads({early}).empty());
}

void startsAndStops() {
    Rig rig;
    assert(rig.start());
    // Taken, hidden and checked before games get a controller.
    assert((rig.world.events == std::vector<std::string>{"open path1", "hide", "check", "plug"}));
    assert(!rig.session->exposed() && rig.world.plugged == ControllerType::Xbox360);
    rig.world.input.buttons = xi::kA;
    rig.run(20ms);
    assert((rig.world.sent.buttons & button::kCross) != 0);
    rig.world.events.clear();
    rig.session->stop();
    // The virtual pad goes first, and nothing is left held.
    assert((rig.world.events == std::vector<std::string>{"unplug", "restore"}));
    assert(rig.world.sent.buttons == 0 && !rig.world.hidden);
    assert(!rig.session->step(rig.now, rig.error));
}

void missingPadOrController() {
    Rig rig;
    rig.world.pads.clear();
    assert(!rig.start() && !rig.world.happened("hide"));

    Rig failing;
    failing.world.createFails = true;
    assert(!failing.start());
    assert(failing.world.happened("restore") && !failing.world.hidden);
}

void neverTwoControllers() {
    for (int fault = 0; fault < 3; ++fault) {
        Rig rig;
        rig.world.hideFails = fault == 0;
        if (fault == 1) rig.world.xinput = stream::Seen::Visible;
        if (fault == 2) rig.world.hid = stream::Seen::Unknown;
        assert(rig.start());
        assert(rig.session->exposed() && !rig.session->exposure().empty());
        assert(rig.world.controllers == 0 && !rig.world.hidden);
        // The pad is still read.
        rig.run(20ms);
        assert(rig.session->padPresent());
        rig.session->stop();
    }
}

void quickDropAndReturn() {
    Rig rig;
    assert(rig.start());
    rig.world.input.buttons = xi::kA;
    rig.run(20ms);
    rig.world.padGone = true;
    const auto pad = rig.world.pads[0];
    rig.world.pads.clear();
    rig.run(100ms);
    assert(!rig.session->padPresent() && rig.world.sent.buttons == 0);
    assert(rig.world.plugged && rig.world.controllers == 1);
    rig.world.pads = {pad};
    rig.world.events.clear();
    rig.run(600ms);
    assert(rig.session->padPresent() && rig.world.controllers == 1);
    assert(rig.world.happened("refresh") && rig.world.happened("check"));
    assert((rig.world.sent.buttons & button::kCross) != 0);
}

void returnThatCannotBeHidden() {
    Rig rig;
    assert(rig.start());
    rig.world.refreshFails = true;
    rig.world.padGone = true;
    rig.run(600ms);
    assert(rig.session->exposed() && !rig.world.plugged && !rig.world.hidden);
}

void anotherViGEmPadIsLeftAlone() {
    Rig rig;
    rig.world.pads.push_back({L"other", L"USB\\PAD\\9", {L"USB\\PAD\\9"}});
    assert(rig.start());
    rig.world.padGone = true;
    rig.world.pads.erase(rig.world.pads.begin());
    rig.world.events.clear();
    rig.run(1200ms);
    assert(!rig.session->padPresent() && !rig.world.happened("open other"));
}

void types() {
    static_assert(stream::streamType(ControllerType::DualSense) == ControllerType::Xbox360);
    static_assert(stream::streamType(ControllerType::DualShock4) == ControllerType::DualShock4);
    Rig rig;
    auto settings = rig.settings();
    settings.type = ControllerType::DualSense;
    assert(rig.start(settings) && rig.world.plugged == ControllerType::Xbox360);
    // Asking for a DualSense changes nothing.
    assert(rig.session->requestType(ControllerType::DualSense) ==
           stream::StreamSession::SwitchResult::Switched);
    assert(rig.world.controllers == 1);
    (void)rig.session->requestType(ControllerType::DualShock4);
    assert(rig.world.plugged == ControllerType::DualShock4 && rig.world.controllers == 2);
}

void rumble() {
    Rig rig;
    assert(rig.start());
    dualsense::DualSenseFeedback feedback;
    feedback.rumbleLeft = 200;
    feedback.rumbleRight = 100;
    rig.world.feedback(feedback);
    rig.run(10ms);
    assert((rig.world.motors == std::pair<int, int>{200, 100}));
    rig.session->setVibrationPercent(50);
    rig.run(10ms);
    assert((rig.world.motors == std::pair<int, int>{100, 50}));
    rig.session->stop();
    assert((rig.world.motors == std::pair<int, int>{0, 0}));
}

std::uint16_t xinputOf(Rig& rig, std::uint16_t buttons, std::chrono::milliseconds time) {
    rig.world.input.buttons = buttons;
    rig.run(time);
    return rig.world.sent.buttons;
}

void backButtonCombinations() {
    // Each of the four, and that none reaches the game.
    const std::pair<std::uint16_t, int> combos[] = {
        {kDeckM4, 3},
        {static_cast<std::uint16_t>(xi::kBack | xi::kStart | xi::kRightThumb), 2},
        {static_cast<std::uint16_t>(xi::kBack | xi::kLeftThumb | xi::kRightThumb), 1},
        {static_cast<std::uint16_t>(xi::kStart | xi::kLeftThumb | xi::kRightThumb), 0},
    };
    for (const auto& [combo, index] : combos) {
        mapping::DeckBackButtons deck;
        auto state = stream::mapStreamPad({0, 0, 0, 0, 0, 0, combo});
        Clock::time_point now{std::chrono::hours(1)};
        assert(deck.apply(state, now) == platform::rear::kRearButtonMasks[index]);
        assert(state.buttons == 0);
        // Still consumed while one of them stays down.
        state = stream::mapStreamPad({0, 0, 0, 0, 0, 0, xi::kBack});
        assert(deck.apply(state, now + 100ms) == 0);
    }

    Rig rig;
    auto settings = rig.settings();
    assert(platform::rear::parseRearMap("M4=Triangle", settings.rearBindings));
    assert(rig.start(settings));
    // The buttons may arrive one after another within the window.
    assert(xinputOf(rig, xi::kBack, 10ms) == 0);
    assert(xinputOf(rig, xi::kBack | xi::kStart, 10ms) == 0);
    assert(xinputOf(rig, kDeckM4, 100ms) == button::kTriangle);
    assert(xinputOf(rig, 0, 100ms) == 0);
    // A single button works, a moment later; a short tap is not lost.
    assert(xinputOf(rig, xi::kBack, 10ms) == 0);
    assert(xinputOf(rig, xi::kBack, 80ms) == button::kCreate);
    assert(xinputOf(rig, 0, 10ms) == 0);
    assert(xinputOf(rig, xi::kStart, 10ms) == 0);
    assert(xinputOf(rig, 0, 10ms) == button::kOptions);
    assert(xinputOf(rig, 0, 100ms) == 0);
    // Other buttons are not delayed.
    assert(xinputOf(rig, xi::kA, 4ms) == button::kCross);
    // The emergency stop's buttons come through.
    const auto stop = static_cast<std::uint16_t>(xi::kBack | xi::kStart | xi::kLeftShoulder |
                                                 xi::kRightShoulder);
    assert(xinputOf(rig, stop, 100ms) ==
           (button::kCreate | button::kOptions | button::kL1 | button::kR1));
}

void mappingsRunFromTheStreamPad() {
    mapping::MappingRuntime runtime(std::nullopt, std::make_unique<NoOutput>());
    runtime.clientConnected();
    runtime.clientData("HELLO 1\nPROFILE BEGIN 1\nMAP M4 single pad:Square\nPROFILE END 1\n");
    Rig rig;
    assert(rig.start());
    rig.session->setMapping(&runtime);
    const auto got = xinputOf(rig, kDeckM4, 100ms);
    assert(got == button::kSquare);
    // The emergency stop works as with the APEX.
    assert(!runtime.takeStopPulse());
    (void)xinputOf(rig, 0, 100ms);
    (void)xinputOf(rig, xi::kBack | xi::kStart | xi::kLeftShoulder | xi::kRightShoulder, 800ms);
    assert(runtime.counters().emergencyStops == 1);
    rig.session->stop();
    rig.session->setMapping(nullptr);
}

void options() {
    stream::StreamOptions parsed;
    std::string error;
    assert(stream::parseStreamOptions(
        {L"--pad", L"USB\\VID_045E&PID_028E\\01", L"--controller-type", L"dualsense",
         L"--rear-map", L"M1=Cross", L"--mode-button", L"M2", L"--session-token",
         L"0123456789ABCDEF0123456789ABCDEF", L"--session-owner-pid", L"12"},
        parsed, error));
    assert(parsed.session.type == ControllerType::Xbox360 && parsed.session.modeButton == 1U);
    assert(parsed.ownerProcessId == 12U && parsed.session.pad == L"USB\\VID_045E&PID_028E\\01");
    assert(!stream::parseStreamOptions({}, parsed, error));
    assert(!stream::parseStreamOptions({L"--pad", L"x", L"--bogus", L"1"}, parsed, error));
}

void checkOutput() {
    const auto report = stream::parseVisibility(
        "xinput=hidden\r\nhid=hidden\r\nrawinput=visible\r\nnote=two pads\r\n");
    assert(report.hidden() && report.rawInput == stream::Seen::Visible);
    assert(report.describe().size() == 4);
    assert(!stream::parseVisibility("xinput=hidden\n").hidden());
    assert(!stream::parseVisibility("").hidden());
}

} // namespace

int main() {
    test::quietFailures();
    selection();
    startsAndStops();
    missingPadOrController();
    neverTwoControllers();
    quickDropAndReturn();
    returnThatCannotBeHidden();
    anotherViGEmPadIsLeftAlone();
    types();
    rumble();
    backButtonCombinations();
    mappingsRunFromTheStreamPad();
    options();
    checkOutput();
    std::puts("stream session tests passed");
    return 0;
}
