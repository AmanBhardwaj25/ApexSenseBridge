#ifdef NDEBUG
#undef NDEBUG
#endif

#include "platform/AudioEndpointProtection.h"

#include <cassert>
#include <sstream>

int main() {
    using namespace asb::platform;
    assert(classifyHapticAudioFormat(4, 0x33, 0x33) == HapticAudioFormatStatus::Quadraphonic);
    assert(classifyHapticAudioFormat(4, 0x33, 0) == HapticAudioFormatStatus::Quadraphonic);
    assert(classifyHapticAudioFormat(2, 0x03, 0x03) == HapticAudioFormatStatus::NeedsConfiguration);
    assert(classifyHapticAudioFormat(4, 0x33, 0x03) == HapticAudioFormatStatus::NeedsConfiguration);
    assert(classifyHapticAudioFormat(4, 0x0F, 0x0F) == HapticAudioFormatStatus::NeedsConfiguration);
    assert(classifyHapticAudioFormat(6, 0x3F, 0x3F) == HapticAudioFormatStatus::NeedsConfiguration);
    assert(classifyHapticAudioFormat(0, 0, 0) == HapticAudioFormatStatus::Unknown);
    assert(classifyHapticAudioFormat(4, 0, 0) == HapticAudioFormatStatus::Unknown);
    using asb::platform::detail::matchesVirtualDualSenseAudioIdentity;
    using asb::platform::detail::HapticSetupStep;
    using asb::platform::detail::nextHapticSetupStep;
    using std::chrono::milliseconds;

    // Not wanted, nothing observed yet, or already done: nothing is touched.
    assert(nextHapticSetupStep(false, false, false, 1, milliseconds(0)) == HapticSetupStep::Wait);
    assert(nextHapticSetupStep(true, false, false, 0, std::nullopt) == HapticSetupStep::Wait);
    assert(nextHapticSetupStep(true, false, false, 0, milliseconds(300)) == HapticSetupStep::Wait);
    assert(nextHapticSetupStep(true, true, true, 1, milliseconds(300)) == HapticSetupStep::Wait);
    // Configured at once, verified after the settle time.
    assert(nextHapticSetupStep(true, false, false, 1, milliseconds(0)) == HapticSetupStep::Configure);
    assert(nextHapticSetupStep(true, true, false, 1, milliseconds(249)) == HapticSetupStep::Wait);
    assert(nextHapticSetupStep(true, true, false, 1, milliseconds(250)) == HapticSetupStep::Verify);
    assert(nextHapticSetupStep(true, false, false, 1, milliseconds(400)) == HapticSetupStep::Verify);
    // Two matching endpoints are never written to.
    assert(nextHapticSetupStep(true, false, false, 2, milliseconds(0)) == HapticSetupStep::Wait);
    assert(nextHapticSetupStep(true, false, false, 2, milliseconds(250)) == HapticSetupStep::Ambiguous);

    HapticAudioFormat result{};
    assert(!hapticAudioFormatNeedsWarning(result));
    for (const auto status : {HapticAudioFormatStatus::NotObserved, HapticAudioFormatStatus::Unknown,
                              HapticAudioFormatStatus::NeedsConfiguration}) {
        result.status = status;
        assert(hapticAudioFormatNeedsWarning(result));
    }
    result = {HapticAudioFormatStatus::Quadraphonic, 4, 0x33, 0x33};
    assert(!hapticAudioFormatNeedsWarning(result));
    result.configurationResult = 0x80070005U;
    std::ostringstream lines;
    writeVirtualAudioFormat(lines, result);
    assert(lines.str() ==
           "virtual_audio_format=quadraphonic\n"
           "virtual_audio_mix_channels=4\n"
           "virtual_audio_channel_mask=51\n"
           "virtual_audio_physical_speaker_mask=51\n"
           "virtual_audio_configuration_result=0x80070005\n");

    assert(matchesVirtualDualSenseAudioIdentity(
        L"USB\\VID_054C&PID_0CE6&MI_00\\3&253044F8&0&0000", L""));
    assert(matchesVirtualDualSenseAudioIdentity(
        L"usb\\vid_054c&pid_0ce6&mi_00\\virtual", L""));
    assert(matchesVirtualDualSenseAudioIdentity(L"", L"Wireless Controller"));
    assert(matchesVirtualDualSenseAudioIdentity(L"", L"wireless controller"));

    assert(!matchesVirtualDualSenseAudioIdentity(
        L"USB\\VID_054C&PID_0CE6&MI_03\\virtual", L""));
    assert(!matchesVirtualDualSenseAudioIdentity(
        L"USB\\VID_1234&PID_5678&MI_00\\speakers", L"Speakers"));
    return 0;
}
