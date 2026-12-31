#include "mapping_test_support.h"

#include "mapping/Tuning.h"

#include <cmath>

using namespace test;
using namespace asb::mapping;

namespace {

TuningSettings tuning(const std::vector<std::string>& lines) { return profile(lines)->tuning; }

DualSenseInputState sticks(int lx, int ly, int rx = 128, int ry = 128) {
    DualSenseInputState state;
    state.lx = static_cast<std::uint8_t>(lx);
    state.ly = static_cast<std::uint8_t>(ly);
    state.rx = static_cast<std::uint8_t>(rx);
    state.ry = static_cast<std::uint8_t>(ry);
    return state;
}

DualSenseInputState tuned(const TuningSettings& settings, DualSenseInputState state) {
    applyTuning(settings, state);
    return state;
}

double magnitude(const DualSenseInputState& state) {
    const auto unit = [](int value) { return (value - 128) / (value >= 128 ? 127.0 : 128.0); };
    return std::hypot(unit(state.lx), unit(state.ly));
}

void neutralIsIdentical() {
    const auto neutral = tuning({"STICK left", "STICK right inner=0 sens=100", "TRIGGER left",
                                 "GYRO sens=100", "STICKSWAP 0"});
    for (int value = 0; value < 256; ++value) {
        auto state = sticks(value, 255 - value, value, value);
        state.l2 = state.r2 = static_cast<std::uint8_t>(value);
        state.buttons = button::kL2;
        state.gyroX = static_cast<std::int16_t>(value * 100 - 12800);
        assert(tuned(neutral, state) == state);
    }
}

void centreEdgesAndDiagonals() {
    const auto settings = tuning({"STICK left inner=20 outer=10 anti=15"});
    assert(tuned(settings, sticks(128, 128)) == sticks(128, 128));
    assert(tuned(settings, sticks(128 + 24, 128)) == sticks(128, 128)); // inside the dead zone
    const auto edge = tuned(settings, sticks(128 + 28, 128));
    assert(edge.lx >= 128 + 19 && edge.ly == 128); // jumps to the anti dead zone
    assert(tuned(settings, sticks(255, 128)) == sticks(255, 128));
    assert(tuned(settings, sticks(0, 128)) == sticks(0, 128));
    assert(tuned(settings, sticks(128, 0)) == sticks(128, 0));
    assert(tuned(settings, sticks(128 + 116, 128)).lx == 255); // within the outer zone
    assert(tuned(settings, sticks(255, 255)) == sticks(255, 255)); // square corner kept

    for (int offset = 0; offset <= 127; ++offset) {
        const auto diagonal = tuned(settings, sticks(128 + offset, 128 + offset));
        assert(diagonal.lx == diagonal.ly); // direction preserved
        const auto before = magnitude(sticks(128 + offset, 128 + offset));
        assert(magnitude(diagonal) <= std::max(1.0, before) + 0.01);
    }
    // The right stick is untouched.
    assert(tuned(settings, sticks(128, 128, 150, 90)) == sticks(128, 128, 150, 90));
}

void curveAndSensitivity() {
    assert(applyCurve(kLinearCurve, 0.5) == 0.5);
    const Curve steep{0, 100, 40, 100, 60, 100, 80, 100};
    assert(applyCurve(steep, 0.0) == 100 / 100.0 && applyCurve(steep, 1.0) == 1.0);
    const Curve flat{97, 0, 98, 0, 99, 0, 100, 0};
    assert(applyCurve(flat, 0.9) == 0.0 && applyCurve(flat, 1.0) == 0.0);

    // A curve that starts high must not move a resting stick.
    const auto high = tuning({"STICK left curve=1,100,40,100,60,100,80,100"});
    assert(tuned(high, sticks(128, 128)) == sticks(128, 128));
    assert(tuned(high, sticks(130, 128)).lx == 255);

    const auto slow = tuning({"STICK left sens=50"});
    assert(tuned(slow, sticks(255, 128)).lx == 192);
    const auto fast = tuning({"STICK left sens=400"});
    assert(tuned(fast, sticks(192, 128)).lx == 255);
    assert(magnitude(tuned(fast, sticks(175, 175))) <= 1.01);
}

void swapInvertRotate() {
    assert(tuned(tuning({"STICKSWAP 1"}), sticks(1, 2, 3, 4)) == sticks(3, 4, 1, 2));
    assert(tuned(tuning({"STICK left invertx=1"}), sticks(255, 200)) == sticks(0, 200));
    const auto inverted = tuned(tuning({"STICK left inverty=1"}), sticks(128, 0));
    assert(inverted == sticks(128, 255));
    assert(tuned(tuning({"STICK left rotate=90"}), sticks(255, 128)) == sticks(128, 255));
    assert(tuned(tuning({"STICK left rotate=-90"}), sticks(255, 128)) == sticks(128, 0));
}

void triggerTravelAndGyro() {
    const auto settings = tuning({"TRIGGER left start=20 end=80"});
    DualSenseInputState state;
    state.l2 = 51;
    state.buttons = button::kL2;
    auto output = tuned(settings, state);
    assert(output.l2 == 0 && output.buttons == 0); // the digital bit follows
    state.l2 = 204;
    assert(tuned(settings, state).l2 == 255);
    state.l2 = 128;
    state.buttons = 0;
    output = tuned(settings, state);
    assert(output.l2 > 120 && output.l2 < 136 && output.buttons == button::kL2);
    state.r2 = 100;
    assert(tuned(settings, state).r2 == 100);

    state.gyroX = 1000;
    state.gyroY = -30000;
    assert(tuned(tuning({}), state) == state);
    output = tuned(tuning({"GYRO sens=200"}), state);
    assert(output.gyroX == 2000 && output.gyroY == -32768);
}

} // namespace

int main() {
    quietFailures();
    neutralIsIdentical();
    centreEdgesAndDiagonals();
    curveAndSensitivity();
    swapInvertRotate();
    triggerTravelAndGyro();
}
