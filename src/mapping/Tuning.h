#pragma once

#include "dualsense/DualSenseInput.h"
#include "mapping/MappingProfile.h"

namespace asb::mapping {

// Stick, trigger and gyro tuning. Neutral settings leave every byte unchanged.
void applyTuning(const TuningSettings& tuning, dualsense::DualSenseInputState& state) noexcept;

[[nodiscard]] double applyCurve(const Curve& curve, double value) noexcept;

// Rotation, inversion, dead zones, curve and sensitivity of one stick, -1 to 1.
void shapeStick(const StickSettings& settings, double& x, double& y) noexcept;

} // namespace asb::mapping
