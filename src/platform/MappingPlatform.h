#pragma once

#include "mapping/InputDispatcher.h"

#include <memory>
#include <string>
#include <string_view>

namespace asb::mapping {
class MappingRuntime;
}

namespace asb::platform {

// Serves the mapping channel to one client at a time, on its own thread.
// Destroying it cancels pending I/O and joins the thread.
class MappingPipeServer {
public:
    virtual ~MappingPipeServer() = default;
};

[[nodiscard]] std::string mappingPipeName(std::string_view token);

// The runtime must outlive the server.
[[nodiscard]] std::unique_ptr<MappingPipeServer> createMappingPipeServer(
    std::string_view token, mapping::MappingRuntime& runtime, std::string& error);

// SendInput on Windows.
[[nodiscard]] std::unique_ptr<mapping::InputInjector> createKeyboardMouseInjector();

} // namespace asb::platform
