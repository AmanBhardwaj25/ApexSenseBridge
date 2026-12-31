#include "platform/MappingPlatform.h"

namespace asb::platform {

std::unique_ptr<MappingPipeServer> createMappingPipeServer(
    std::string_view, mapping::MappingRuntime&, std::string& error) {
    error = "The mapping channel is only supported on Windows.";
    return nullptr;
}

MappingOutput createMappingOutput(bool) {
    class Unsupported final : public mapping::InputInjector {
        bool send(const mapping::OutputEvent&) noexcept override { return false; }
    };
    return {std::make_unique<Unsupported>(), [] { return std::optional<std::string>(); }};
}

} // namespace asb::platform
