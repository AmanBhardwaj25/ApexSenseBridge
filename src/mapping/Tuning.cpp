#include "mapping/Tuning.h"

#include <algorithm>
#include <cmath>
#include <utility>

namespace asb::mapping {
namespace {

double toUnit(std::uint8_t value) noexcept {
    const int offset = static_cast<int>(value) - 128;
    return offset >= 0 ? offset / 127.0 : offset / 128.0;
}

std::uint8_t fromUnit(double value) noexcept {
    value = std::clamp(value, -1.0, 1.0);
    return static_cast<std::uint8_t>(
        128 + std::lround(value >= 0 ? value * 127.0 : value * 128.0));
}

void applyStick(const StickSettings& settings, std::uint8_t& rawX, std::uint8_t& rawY) noexcept {
    if (settings == StickSettings{}) return;
    double x = toUnit(rawX);
    double y = toUnit(rawY);
    shapeStick(settings, x, y);
    rawX = fromUnit(x);
    rawY = fromUnit(y);
}

void applyTrigger(const TriggerSettings& settings, std::uint8_t& value, std::uint16_t bit,
                  std::uint16_t& buttons) noexcept {
    if (settings == TriggerSettings{}) return;
    const double start = settings.start / 100.0;
    const double end = settings.end / 100.0;
    const double travel = std::clamp((value / 255.0 - start) / (end - start), 0.0, 1.0);
    value = static_cast<std::uint8_t>(std::lround(applyCurve(settings.curve, travel) * 255.0));
    buttons = static_cast<std::uint16_t>(value > 0 ? buttons | bit : buttons & ~bit);
}

std::int16_t scaleGyro(std::int16_t value, int percent) noexcept {
    return static_cast<std::int16_t>(std::clamp(value * percent / 100, -32768, 32767));
}

} // namespace

void shapeStick(const StickSettings& settings, double& x, double& y) noexcept {
    if (settings.rotate != 0) {
        const double radians = settings.rotate * 3.14159265358979323846 / 180.0;
        const double turnedX = x * std::cos(radians) - y * std::sin(radians);
        y = x * std::sin(radians) + y * std::cos(radians);
        x = turnedX;
    }
    if (settings.invertX) x = -x;
    if (settings.invertY) y = -y;

    const double magnitude = std::hypot(x, y);
    const bool radial = settings.inner != 0 || settings.outer != 0 || settings.anti != 0 ||
                        settings.sensitivity != 100 || settings.curve != kLinearCurve;
    if (radial) {
        const double inner = settings.inner / 100.0;
        const double outer = settings.outer / 100.0;
        double result = std::clamp(
            (std::min(magnitude, 1.0) - inner) / (1.0 - inner - outer), 0.0, 1.0);
        result = std::min(applyCurve(settings.curve, result) * settings.sensitivity / 100.0, 1.0);
        if (result > 0.0) {
            const double anti = settings.anti / 100.0;
            result = anti + (1.0 - anti) * result;
        }
        // A corner beyond the circle stays where it was at full deflection.
        if (result >= 1.0 - 1e-9) result = std::max(1.0, magnitude);
        const double scale = magnitude > 1e-9 ? result / magnitude : 0.0;
        x *= scale;
        y *= scale;
    }
}

double applyCurve(const Curve& curve, double value) noexcept {
    value = std::clamp(value, 0.0, 1.0);
    double fromX = 0.0, fromY = 0.0;
    for (std::size_t i = 0; i <= curve.size(); i += 2) {
        const double toX = i < curve.size() ? curve[i] / 100.0 : 1.0;
        const double toY = i < curve.size() ? curve[i + 1] / 100.0 : 1.0;
        if (value <= toX) {
            if (toX - fromX <= 0.0) return toY;
            return fromY + (toY - fromY) * (value - fromX) / (toX - fromX);
        }
        fromX = toX;
        fromY = toY;
    }
    return 1.0;
}

void applyTuning(const TuningSettings& tuning, dualsense::DualSenseInputState& state) noexcept {
    if (tuning.swapSticks) {
        std::swap(state.lx, state.rx);
        std::swap(state.ly, state.ry);
    }
    applyStick(tuning.left, state.lx, state.ly);
    applyStick(tuning.right, state.rx, state.ry);
    applyTrigger(tuning.leftTrigger, state.l2, dualsense::button::kL2, state.buttons);
    applyTrigger(tuning.rightTrigger, state.r2, dualsense::button::kR2, state.buttons);
    if (tuning.gyroSensitivity != 100) {
        state.gyroX = scaleGyro(state.gyroX, tuning.gyroSensitivity);
        state.gyroY = scaleGyro(state.gyroY, tuning.gyroSensitivity);
        state.gyroZ = scaleGyro(state.gyroZ, tuning.gyroSensitivity);
    }
}

} // namespace asb::mapping
