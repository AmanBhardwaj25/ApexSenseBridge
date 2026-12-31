#pragma once

#include "mapping/InputDispatcher.h"

#include <functional>
#include <memory>
#include <optional>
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

// Where mapped keys and mouse input go.
struct MappingOutput {
    std::unique_ptr<mapping::InputInjector> injector;
    // The next line for the bridge's log, if any. Any thread; stays valid after
    // the injector is gone.
    std::function<std::optional<std::string>()> takeLogLine;
};

// On Windows a virtual USB keyboard and mouse, with SendInput for what they
// cannot do or when they are not there. sendInputOnly skips the devices.
[[nodiscard]] MappingOutput createMappingOutput(bool sendInputOnly);

} // namespace asb::platform
