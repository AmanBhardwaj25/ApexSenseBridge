#ifdef NDEBUG
#undef NDEBUG
#endif

#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "platform/SessionTuning.h"

#include <atomic>
#include <cassert>
#include <cstddef>
#include <string>
#include <string_view>

namespace {

using namespace asb::platform;

std::wstring widen(std::string_view value) {
    return std::wstring(value.begin(), value.end());
}

void writeRequest(SessionTuningBlock* block, const SessionTuningRequest& request) {
    std::atomic_ref<std::uint32_t> sequence(block->request.sequence);
    std::uint32_t expected = sequence.load();
    while ((expected & 1U) != 0U ||
           !sequence.compare_exchange_weak(expected, expected + 1U)) {
        if ((expected & 1U) != 0U) expected = sequence.load();
    }
    block->request.triggerStrengthPercent = request.triggerStrengthPercent;
    block->request.vibrationStrengthPercent = request.vibrationStrengthPercent;
    block->request.gripMute = request.gripMute;
    block->request.triggerEffectsOff = request.triggerEffectsOff;
    block->request.touchpadProfile = request.touchpadProfile;
    block->request.apexProfileSlot = request.apexProfileSlot;
    block->request.rearButtonMap = request.rearButtonMap;
    sequence.store(expected + 2U);
}

void testInterpretation() {
    SessionTuningLimits limits;
    limits.maxVibrationPercent = 100;
    limits.maxTouchpadProfile = 7;
    limits.maxApexSlot = 3;

    SessionTuningRequest untouched;
    assert(!interpretSessionTuningRequest(untouched, limits).any());

    SessionTuningRequest valid;
    valid.triggerStrengthPercent = 40;
    valid.vibrationStrengthPercent = 100;
    valid.gripMute = 1;
    valid.triggerEffectsOff = 0;
    valid.touchpadProfile = 7;
    valid.apexProfileSlot = 3;
    const auto accepted = interpretSessionTuningRequest(valid, limits);
    assert(accepted.triggerStrengthPercent == 40U);
    assert(accepted.vibrationStrengthPercent == 100U);
    assert(accepted.gripMute == true);
    assert(accepted.triggerEffectsOff == false);
    assert(accepted.touchpadProfile == 7U);
    assert(accepted.apexProfileSlot == 3U);

    SessionTuningRequest outOfRange;
    outOfRange.triggerStrengthPercent = 101;
    outOfRange.vibrationStrengthPercent = 101;
    outOfRange.gripMute = 2;
    outOfRange.triggerEffectsOff = 7;
    outOfRange.touchpadProfile = 8;
    outOfRange.apexProfileSlot = 4;
    assert(!interpretSessionTuningRequest(outOfRange, limits).any());

    limits.maxVibrationPercent = 200;
    SessionTuningRequest wide;
    wide.vibrationStrengthPercent = 200;
    assert(interpretSessionTuningRequest(wide, limits).vibrationStrengthPercent == 200U);
    wide.triggerStrengthPercent = 200;
    assert(!interpretSessionTuningRequest(wide, limits).triggerStrengthPercent);
    limits.maxTriggerPercent = 200;
    assert(interpretSessionTuningRequest(wide, limits).triggerStrengthPercent == 200U);
    wide.triggerStrengthPercent = 201;
    assert(!interpretSessionTuningRequest(wide, limits).triggerStrengthPercent);
}

rear::RearButtonBindings backButtons(std::string_view spec) {
    rear::RearButtonBindings bindings{};
    assert(rear::parseRearMap(spec, bindings));
    return bindings;
}

void testRearMapWord() {
    static_assert(sizeof(SessionTuningBlock) == 128);
    static_assert(offsetof(SessionTuningBlock, request) == 8);
    static_assert(offsetof(SessionTuningBlock, applied) == 40);
    static_assert(offsetof(SessionTuningRequest, rearButtonMap) == 28);
    static_assert(offsetof(SessionTuningApplied, rearButtonMap) == 40);

    // The C# client test expects the same word for the same map.
    const auto bindings = backButtons("M1=Cross,M2=DpadRight,M4=Options");
    assert(encodeSessionTuningRearMap(bindings) == 787651U);
    assert(decodeSessionTuningRearMap(787651U) == bindings);

    for (std::size_t action = 0; action < rear::kActionTable.size(); ++action) {
        rear::RearButtonBindings all{};
        for (std::size_t i = 0; i < 4; ++i) all[i] = rear::kActionTable[action].action;
        assert(decodeSessionTuningRearMap(encodeSessionTuningRearMap(all)) == all);
    }

    // "All None" is a change; zero and keep are not.
    assert(encodeSessionTuningRearMap({}) == kSessionTuningRearMapPresent);
    assert(decodeSessionTuningRearMap(kSessionTuningRearMapPresent) == rear::RearButtonBindings{});
    assert(!decodeSessionTuningRearMap(0U));
    assert(!decodeSessionTuningRearMap(kSessionTuningKeep));
    assert(!decodeSessionTuningRearMap(787650U));

    // One bad index or a stray high bit rejects the whole map.
    for (std::size_t button = 0; button < 4; ++button) {
        assert(!decodeSessionTuningRearMap(787651U | (31U << (1U + button * 5U))));
        assert(!decodeSessionTuningRearMap(1U | (20U << (1U + button * 5U))));
    }
    assert(!decodeSessionTuningRearMap(787651U | (1U << 21U)));

    SessionTuningRequest request;
    assert(!interpretSessionTuningRequest(request, {}).any());
    request.rearButtonMap = kSessionTuningKeep;
    assert(!interpretSessionTuningRequest(request, {}).any());
    request.rearButtonMap = 787651U;
    assert(interpretSessionTuningRequest(request, {}).rearButtonBindings == bindings);
}

void testHeldButtonChange() {
    using asb::dualsense::DualSenseInputState;
    namespace button = asb::dualsense::button;
    rear::RearButtonMapper mapper;
    const auto press = [&](std::uint8_t pressed) {
        DualSenseInputState state{};
        mapper.apply(pressed, state);
        return state;
    };
    constexpr std::uint8_t m1 = 0x04;
    constexpr std::uint8_t m2 = 0x08;

    mapper.setBindings(backButtons("M1=Cross,M2=L2"));
    assert(press(m1).buttons == button::kCross);

    // Held M1 keeps Cross; M2, pressed after the change, is new already.
    mapper.setBindings(backButtons("M1=Circle,M2=R2"));
    assert(press(m1).buttons == button::kCross);
    auto state = press(m1 | m2);
    assert(state.buttons == (button::kCross | button::kR2));
    assert(state.r2 == 0xFF && state.l2 == DualSenseInputState{}.l2);
    assert(press(0).buttons == 0);
    assert(press(m1).buttons == button::kCircle);

    // Changed to None while held: released cleanly, then silent.
    mapper.setBindings({});
    assert(press(m1).buttons == button::kCircle);
    assert(press(0).buttons == 0);
    assert(press(m1).buttons == 0);

    // Mapped while held: nothing appears until the next press.
    mapper.setBindings(backButtons("M1=PS"));
    assert(press(m1).buttons == 0);
    assert(press(0).buttons == 0);
    assert(press(m1).buttons == button::kPs);
}

void testReopenedSourceGetsNewMap() {
    // What the engine does: the change goes into the options, and a reopened
    // input source is configured from the options.
    auto options = backButtons("M1=Cross,LM=L1,RM=R1");
    rear::replaceBackButtons(backButtons("M2=Options"), options);
    assert(options == backButtons("M2=Options,LM=L1,RM=R1"));

    rear::RearButtonMapper reopened;
    reopened.setBindings(options);
    asb::dualsense::DualSenseInputState state{};
    reopened.apply(0x08, state);
    assert(state.buttons == asb::dualsense::button::kOptions);
}

void testNaming() {
    constexpr std::string_view token = "0123456789abcdef0123456789abcdef";
    assert(sessionTuningMappingName(token) ==
           "Local\\ApexSenseBridge.Session.0123456789abcdef0123456789abcdef.Tuning");
}

void testRoundTrip() {
    constexpr std::string_view token = "fedcba9876543210fedcba9876543210";
    std::string error;
    assert(createSessionTuning("short", error) == nullptr);
    assert(!error.empty());

    error.clear();
    auto tuning = createSessionTuning(token, error);
    assert(tuning && error.empty());
    assert(createSessionTuning(token, error) == nullptr);

    const auto name = widen(sessionTuningMappingName(token));
    HANDLE clientMapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name.c_str());
    assert(clientMapping);
    auto* block = static_cast<SessionTuningBlock*>(MapViewOfFile(
        clientMapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, kSessionTuningBlockSize));
    assert(block);
    assert(block->magic == kSessionTuningMagic);
    assert(block->version == kSessionTuningVersion);

    SessionTuningRequest polled;
    assert(!tuning->poll(polled));

    SessionTuningRequest first;
    first.vibrationStrengthPercent = 55;
    first.gripMute = 1;
    writeRequest(block, first);
    assert(tuning->poll(polled));
    assert(polled.sequence == 2U);
    assert(polled.vibrationStrengthPercent == 55U);
    assert(polled.gripMute == 1U);
    assert(polled.triggerStrengthPercent == kSessionTuningKeep);
    assert(!tuning->poll(polled));

    std::atomic_ref<std::uint32_t>(block->request.sequence).store(3U);
    assert(!tuning->poll(polled));
    std::atomic_ref<std::uint32_t>(block->request.sequence).store(4U);
    assert(tuning->poll(polled));
    assert(polled.sequence == 4U);

    SessionTuningRequest second;
    second.triggerStrengthPercent = 10;
    writeRequest(block, second);
    assert(tuning->poll(polled));
    assert(polled.sequence == 6U);
    assert(polled.triggerStrengthPercent == 10U);

    SessionTuningRequest mapped;
    mapped.rearButtonMap = 787651U;
    writeRequest(block, mapped);
    assert(tuning->poll(polled));
    assert(polled.rearButtonMap == 787651U);

    SessionTuningApplied applied;
    applied.requestSequence = polled.sequence;
    applied.triggerStrengthPercent = 10;
    applied.vibrationStrengthPercent = 55;
    applied.gripMute = 1;
    applied.touchpadProfile = 2;
    applied.apexProfileSlot = 1;
    applied.sampleRateHz = 2000;
    applied.controllerModel = 6;
    applied.rearButtonMap = 787651U;
    tuning->publishApplied(applied);
    const auto firstSequence = block->applied.sequence;
    assert((firstSequence & 1U) == 0U);
    assert(block->applied.requestSequence == 8U);
    assert(block->applied.triggerStrengthPercent == 10U);
    assert(block->applied.vibrationStrengthPercent == 55U);
    assert(block->applied.gripMute == 1U);
    assert(block->applied.touchpadProfile == 2U);
    assert(block->applied.apexProfileSlot == 1U);
    assert(block->applied.sampleRateHz == 2000U);
    assert(block->applied.controllerModel == 6U);
    assert(block->applied.rearButtonMap == 787651U);

    tuning->publishApplied(applied);
    assert(block->applied.sequence == firstSequence + 2U);

    UnmapViewOfFile(block);
    CloseHandle(clientMapping);
    tuning.reset();

    HANDLE gone = OpenFileMappingW(FILE_MAP_READ, FALSE, name.c_str());
    assert(gone == nullptr);
}

} // namespace

void testControllerWords() {
    static_assert(offsetof(SessionTuningBlock, applied) == 40);
    static_assert(offsetof(SessionTuningBlock, controller) == 88);
    static_assert(offsetof(SessionTuningController, requestedType) == 0);
    static_assert(offsetof(SessionTuningController, appliedType) == 4);
    static_assert(offsetof(SessionTuningController, switchCounter) == 8);
    static_assert(offsetof(SessionTuningController, switchResult) == 12);
    static_assert(offsetof(SessionTuningController, saveRequestCounter) == 16);
    static_assert(offsetof(SessionTuningController, saveAcknowledged) == 20);

    const std::string token = "0123456789abcdef0123456789abcde7";
    std::string error;
    auto tuning = createSessionTuning(token, error);
    assert(tuning);
    const auto name = widen(sessionTuningMappingName(token));
    HANDLE mapping = OpenFileMappingW(FILE_MAP_READ | FILE_MAP_WRITE, FALSE, name.c_str());
    assert(mapping);
    auto* block = static_cast<SessionTuningBlock*>(
        MapViewOfFile(mapping, FILE_MAP_READ | FILE_MAP_WRITE, 0, 0, kSessionTuningBlockSize));
    assert(block);

    assert(tuning->takeControllerRequest() == 0);
    block->controller.requestedType = 3;
    assert(tuning->takeControllerRequest() == 3);
    assert(block->controller.requestedType == 0);
    assert(tuning->takeControllerRequest() == 0);

    block->controller.saveAcknowledged = 5;
    SessionTuningController state;
    state.appliedType = 2;
    state.switchCounter = 7;
    state.switchResult = kControllerSwitched;
    state.saveRequestCounter = 5;
    tuning->publishController(state);
    assert(block->controller.appliedType == 2 && block->controller.switchCounter == 7);
    assert(block->controller.switchResult == kControllerSwitched);
    assert(block->controller.saveRequestCounter == 5);
    assert(tuning->saveAcknowledged() == 5);

    UnmapViewOfFile(block);
    CloseHandle(mapping);
}

int main() {
    testControllerWords();
    testNaming();
    testInterpretation();
    testRearMapWord();
    testHeldButtonChange();
    testReopenedSourceGetsNewMap();
    testRoundTrip();
    return 0;
}
