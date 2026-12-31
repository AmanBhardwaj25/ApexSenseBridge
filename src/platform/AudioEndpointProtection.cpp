#include "platform/AudioEndpointProtection.h"

#include <cwctype>
#include <iomanip>
#include <ostream>
#include <sstream>
#include <string>

namespace asb::platform {
namespace {

std::wstring upperAscii(std::wstring_view value) {
    std::wstring result(value);
    for (auto& character : result) {
        character = static_cast<wchar_t>(std::towupper(character));
    }
    return result;
}

} // namespace

const char* audioDefaultProtectionStatusName(
    AudioDefaultProtectionStatus status) noexcept {
    switch (status) {
    case AudioDefaultProtectionStatus::NotCaptured:
        return "not-captured";
    case AudioDefaultProtectionStatus::Unchanged:
        return "unchanged";
    case AudioDefaultProtectionStatus::Restored:
        return "restored";
    case AudioDefaultProtectionStatus::VirtualEndpointNotObserved:
        return "virtual-endpoint-not-observed";
    case AudioDefaultProtectionStatus::Failed:
        return "failed";
    }
    return "unknown";
}

const char* hapticAudioFormatStatusName(HapticAudioFormatStatus status) noexcept {
    switch (status) {
    case HapticAudioFormatStatus::NotRequested: return "not-requested";
    case HapticAudioFormatStatus::NotObserved: return "not-observed";
    case HapticAudioFormatStatus::Unknown: return "unknown";
    case HapticAudioFormatStatus::Quadraphonic: return "quadraphonic";
    case HapticAudioFormatStatus::NeedsConfiguration: return "needs-quadraphonic-configuration";
    }
    return "unknown";
}

HapticAudioFormatStatus classifyHapticAudioFormat(
    std::uint16_t channels, std::uint32_t channelMask,
    std::uint32_t physicalSpeakerMask) noexcept {
    constexpr std::uint32_t kQuadraphonic = 0x33; // FL/FR/BL/BR, in PCM channel order.
    if (channels == 0) return HapticAudioFormatStatus::Unknown;
    if (channels != 4) return HapticAudioFormatStatus::NeedsConfiguration;
    if (channelMask == 0) return HapticAudioFormatStatus::Unknown;
    if (channelMask != kQuadraphonic ||
        (physicalSpeakerMask != 0 && physicalSpeakerMask != kQuadraphonic)) {
        return HapticAudioFormatStatus::NeedsConfiguration;
    }
    return HapticAudioFormatStatus::Quadraphonic;
}

bool hapticAudioFormatNeedsWarning(const HapticAudioFormat& format) noexcept {
    return format.status != HapticAudioFormatStatus::NotRequested &&
           format.status != HapticAudioFormatStatus::Quadraphonic;
}

void writeVirtualAudioFormat(std::ostream& output, const HapticAudioFormat& format) {
    std::ostringstream result;
    result << "0x" << std::hex << std::uppercase << std::setw(8) << std::setfill('0')
           << format.configurationResult;
    output << "virtual_audio_format=" << hapticAudioFormatStatusName(format.status) << '\n'
           << "virtual_audio_mix_channels=" << format.channels << '\n'
           << "virtual_audio_channel_mask=" << format.channelMask << '\n'
           << "virtual_audio_physical_speaker_mask=" << format.physicalSpeakerMask << '\n'
           << "virtual_audio_configuration_result=" << result.str() << '\n';
}

namespace detail {

HapticSetupStep nextHapticSetupStep(
    bool requested, bool configured, bool finished, std::size_t candidates,
    std::optional<std::chrono::milliseconds> sinceFirstObserved) noexcept {
    if (!requested || finished || !sinceFirstObserved || candidates == 0) {
        return HapticSetupStep::Wait;
    }
    const bool settled = *sinceFirstObserved >= kHapticSettleTime;
    if (candidates > 1) return settled ? HapticSetupStep::Ambiguous : HapticSetupStep::Wait;
    if (settled) return HapticSetupStep::Verify;
    return configured ? HapticSetupStep::Wait : HapticSetupStep::Configure;
}

bool matchesVirtualDualSenseAudioIdentity(
    std::wstring_view deviceInstanceId,
    std::wstring_view friendlyName) noexcept {
    const auto instance = upperAscii(deviceInstanceId);
    if (instance.find(L"VID_054C&PID_0CE6&MI_00") != std::wstring::npos) {
        return true;
    }

    // Some Windows audio endpoint property stores omit the USB instance ID.
    // The caller also requires the endpoint to be new relative to the snapshot,
    // so this fallback cannot select an already-connected physical controller.
    return upperAscii(friendlyName) == L"WIRELESS CONTROLLER";
}

} // namespace detail
} // namespace asb::platform
