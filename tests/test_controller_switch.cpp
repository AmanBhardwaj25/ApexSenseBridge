#ifdef NDEBUG
#undef NDEBUG
#endif

#include "controller/ControllerSwitch.h"

#include <atomic>
#include <cassert>
#include <chrono>
#include <mutex>
#include <set>
#include <string>
#include <thread>
#include <vector>

namespace {

using namespace asb::controller;
constexpr auto DS = ControllerType::DualSense;
constexpr auto DS4 = ControllerType::DualShock4;
constexpr auto XB = ControllerType::Xbox360;

// Records every call and checks that two devices never exist at once.
struct FakeDevices {
    std::mutex mutex;
    std::vector<std::string> log;
    std::set<ControllerType> present{DS};
    std::set<ControllerType> failCreate;
    std::set<ControllerType> failRemove;
    std::atomic_bool blockCreate{false};
    bool stop = false;

    SwitchHooks hooks() {
        SwitchHooks result;
        result.remove = [this](ControllerType type, std::string& error) {
            std::lock_guard lock(mutex);
            log.push_back("remove " + std::string(controllerTypeName(type)));
            if (failRemove.contains(type)) {
                error = "stuck";
                return false;
            }
            present.erase(type);
            return true;
        };
        result.create = [this](ControllerType type, std::string& error) {
            while (blockCreate.load()) std::this_thread::sleep_for(std::chrono::milliseconds(1));
            std::lock_guard lock(mutex);
            log.push_back("create " + std::string(controllerTypeName(type)));
            assert(present.empty());
            present.insert(type);
            if (failCreate.contains(type)) {
                error = "no device";
                return false;
            }
            return true;
        };
        result.stopRequested = [this] { return stop; };
        return result;
    }
};

using Log = std::vector<std::string>;

void testPerform() {
    FakeDevices ok;
    auto report = performControllerSwitch(DS, XB, ok.hooks());
    assert(report.outcome == SwitchOutcome::Switched && report.active == XB);
    assert((ok.log == Log{"remove dualsense", "create xbox"}));

    FakeDevices fallback;
    fallback.failCreate = {DS4};
    report = performControllerSwitch(DS, DS4, fallback.hooks());
    assert(report.outcome == SwitchOutcome::Reverted && report.active == DS);
    assert((fallback.log ==
            Log{"remove dualsense", "create ds4", "remove ds4", "create dualsense"}));
    assert(fallback.present == std::set<ControllerType>{DS});

    FakeDevices both;
    both.failCreate = {DS4, DS};
    report = performControllerSwitch(DS, DS4, both.hooks());
    assert(report.outcome == SwitchOutcome::Failed && both.present.empty());

    FakeDevices stuck;
    stuck.failRemove = {DS};
    report = performControllerSwitch(DS, XB, stuck.hooks());
    assert(report.outcome == SwitchOutcome::Failed);
    assert((stuck.log == Log{"remove dualsense"}));

    FakeDevices stuckNew;
    stuckNew.failCreate = {XB};
    stuckNew.failRemove = {XB};
    report = performControllerSwitch(DS, XB, stuckNew.hooks());
    assert(report.outcome == SwitchOutcome::Failed);
    assert((stuckNew.log == Log{"remove dualsense", "create xbox", "remove xbox"}));

    FakeDevices cancelled;
    cancelled.stop = true;
    report = performControllerSwitch(DS, XB, cancelled.hooks());
    assert(report.outcome == SwitchOutcome::Cancelled);
    assert((cancelled.log == Log{"remove dualsense"}));
}

std::optional<SwitchReport> waitFor(ControllerSwitcher& switcher) {
    for (int i = 0; i < 2000; ++i) {
        if (auto report = switcher.tick()) return report;
        std::this_thread::sleep_for(std::chrono::milliseconds(1));
    }
    return std::nullopt;
}

void testCoalescing() {
    FakeDevices devices;
    int neutralized = 0;
    ControllerSwitcher switcher(DS, devices.hooks(), [&neutralized] { ++neutralized; });

    // Repeating the current type does nothing.
    switcher.request(DS);
    assert(!switcher.changePending());
    assert(!switcher.tick() && !switcher.busy() && neutralized == 0);
    // A request that has not been started yet, as during a controller absence.
    switcher.request(XB);
    assert(switcher.changePending() && !switcher.busy() && switcher.current() == DS);

    // Only the last of several requests counts.
    switcher.request(XB);
    switcher.request(DS4);
    devices.blockCreate = true;
    assert(!switcher.tick() && switcher.busy() && neutralized == 1);
    assert(switcher.current() == DS);
    // Requests during a switch do not block and coalesce too.
    switcher.request(DS);
    switcher.request(XB);
    assert(!switcher.tick() && switcher.busy());
    devices.blockCreate = false;
    auto report = waitFor(switcher);
    assert(report && report->active == DS4 && switcher.current() == DS4);
    report = waitFor(switcher);
    assert(report && report->active == XB && neutralized == 2);
    assert((devices.log == Log{"remove dualsense", "create ds4", "remove ds4", "create xbox"}));

    // A request for the type being created is dropped afterwards.
    devices.blockCreate = true;
    switcher.request(DS);
    (void)switcher.tick();
    switcher.request(DS);
    devices.blockCreate = false;
    assert(waitFor(switcher));
    assert(!switcher.tick() && !switcher.busy() && neutralized == 3);

    // finish() waits and drops what is pending.
    switcher.request(XB);
    (void)switcher.tick();
    switcher.request(DS4);
    report = switcher.finish();
    assert(report && report->active == XB);
    assert(!switcher.tick() && !switcher.busy());
}

} // namespace

int main() {
    testPerform();
    testCoalescing();
    return 0;
}
