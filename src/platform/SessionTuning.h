#pragma once

#include "platform/RearButtonBindings.h"

#include <cstdint>
#include <memory>
#include <optional>
#include <string>
#include <string_view>

namespace asb::platform {

inline constexpr std::uint32_t kSessionTuningMagic = 0x54425341;
inline constexpr std::uint32_t kSessionTuningVersion = 1;
inline constexpr std::uint32_t kSessionTuningKeep = 0xFFFFFFFFU;
inline constexpr std::uint32_t kSessionTuningNoSlot = 0xFFU;

// Back-button map word: bit 0 marks a map as present, then 5 bits each for
// M1-M4 holding an index in rear::kActionTable. Bits 21-31 are zero. A word of
// 0 or kSessionTuningKeep means "no change".
inline constexpr std::uint32_t kSessionTuningRearMapPresent = 1U;
inline constexpr std::size_t kSessionTuningRearButtons = 4;
inline constexpr unsigned int kSessionTuningRearActionBits = 5;
static_assert(rear::kActionTable.size() <= (1U << kSessionTuningRearActionBits));

struct SessionTuningRequest {
    std::uint32_t sequence = 0;
    std::uint32_t triggerStrengthPercent = kSessionTuningKeep;
    std::uint32_t vibrationStrengthPercent = kSessionTuningKeep;
    std::uint32_t gripMute = kSessionTuningKeep;
    std::uint32_t triggerEffectsOff = kSessionTuningKeep;
    std::uint32_t touchpadProfile = kSessionTuningKeep;
    std::uint32_t apexProfileSlot = kSessionTuningKeep;
    std::uint32_t rearButtonMap = 0;
};
static_assert(sizeof(SessionTuningRequest) == 32);

struct SessionTuningApplied {
    std::uint32_t sequence = 0;
    std::uint32_t requestSequence = 0;
    std::uint32_t triggerStrengthPercent = 0;
    std::uint32_t vibrationStrengthPercent = 0;
    std::uint32_t gripMute = 0;
    std::uint32_t triggerEffectsOff = 0;
    std::uint32_t touchpadProfile = 0;
    std::uint32_t apexProfileSlot = kSessionTuningNoSlot;
    std::uint32_t sampleRateHz = 0;
    std::uint32_t controllerModel = 0;
    // 0 when the controller has no mappable back buttons.
    std::uint32_t rearButtonMap = 0;
    std::uint32_t reserved = 0;
};
static_assert(sizeof(SessionTuningApplied) == 48);

// Controller type and save requests. Each word is independent of the request
// and applied sequences, and 0 always means none or unchanged.
struct SessionTuningController {
    // Written by a client; the engine takes it and writes 0 back.
    std::uint32_t requestedType = 0;
    // The rest are written by the engine, except saveAcknowledged.
    std::uint32_t appliedType = 0;
    // Rises with each completed, rejected or failed switch, after switchResult.
    std::uint32_t switchCounter = 0;
    std::uint32_t switchResult = 0;
    std::uint32_t saveRequestCounter = 0;
    // The client writes the saveRequestCounter value it has saved.
    std::uint32_t saveAcknowledged = 0;
};
static_assert(sizeof(SessionTuningController) == 24);

inline constexpr std::uint32_t kControllerSwitched = 1;
// The new type failed; the previous one is back.
inline constexpr std::uint32_t kControllerSwitchReverted = 2;
// Not possible with this controller, or not a known type.
inline constexpr std::uint32_t kControllerSwitchRejected = 3;
// The session is ending.
inline constexpr std::uint32_t kControllerSwitchFailed = 4;

struct SessionTuningBlock {
    std::uint32_t magic = kSessionTuningMagic;
    std::uint32_t version = kSessionTuningVersion;
    SessionTuningRequest request{};
    SessionTuningApplied applied{};
    SessionTuningController controller{};
    std::uint32_t reserved[4] = {};
};
static_assert(sizeof(SessionTuningBlock) == 128);

inline constexpr std::size_t kSessionTuningBlockSize = sizeof(SessionTuningBlock);

struct SessionTuningLimits {
    std::uint32_t maxTriggerPercent = 100;
    std::uint32_t maxVibrationPercent = 100;
    std::uint32_t maxTouchpadProfile = 0;
    std::uint32_t maxApexSlot = 3;
};

struct SessionTuningChange {
    std::optional<std::uint32_t> triggerStrengthPercent;
    std::optional<std::uint32_t> vibrationStrengthPercent;
    std::optional<bool> gripMute;
    std::optional<bool> triggerEffectsOff;
    std::optional<std::uint32_t> touchpadProfile;
    std::optional<std::uint32_t> apexProfileSlot;
    // M1-M4 only; the other entries are empty.
    std::optional<rear::RearButtonBindings> rearButtonBindings;

    [[nodiscard]] bool any() const noexcept {
        return triggerStrengthPercent || vibrationStrengthPercent || gripMute ||
               triggerEffectsOff || touchpadProfile || apexProfileSlot ||
               rearButtonBindings;
    }
};

[[nodiscard]] std::uint32_t encodeSessionTuningRearMap(
    const rear::RearButtonBindings& bindings) noexcept;

// Empty for "no change" and for a word with any invalid part.
[[nodiscard]] std::optional<rear::RearButtonBindings> decodeSessionTuningRearMap(
    std::uint32_t word) noexcept;

[[nodiscard]] std::string sessionTuningMappingName(std::string_view token);

[[nodiscard]] SessionTuningChange interpretSessionTuningRequest(
    const SessionTuningRequest& request,
    const SessionTuningLimits& limits) noexcept;

class SessionTuning {
public:
    virtual ~SessionTuning() = default;

    [[nodiscard]] virtual bool poll(SessionTuningRequest& request) noexcept = 0;
    virtual void publishApplied(const SessionTuningApplied& applied) noexcept = 0;
    // Returns a new controller-type request once, or 0.
    [[nodiscard]] virtual std::uint32_t takeControllerRequest() noexcept { return 0; }
    [[nodiscard]] virtual std::uint32_t saveAcknowledged() noexcept { return 0; }
    // Ignores saveAcknowledged and requestedType.
    virtual void publishController(const SessionTuningController& state) noexcept {
        (void)state;
    }
};

[[nodiscard]] std::unique_ptr<SessionTuning> createSessionTuning(
    std::string_view token, std::string& error);

} // namespace asb::platform
