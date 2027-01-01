#pragma once

#include "mapping/InputDispatcher.h"

#include <filesystem>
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
    // The next line for the bridge's log, if any. Any thread.
    [[nodiscard]] virtual std::optional<std::string> takeLogLine() { return std::nullopt; }
};

[[nodiscard]] std::string mappingPipeName(std::string_view token);

// The Tray that belongs to this program: the one in the same folder.
[[nodiscard]] std::filesystem::path trayImagePath();

// The runtime must outlive the server. Only a process running the file at
// client is served, because the client can type into administrator windows.
// That raises the bar for other programs of the same user; it is no boundary
// against them, as such code can run inside the Tray.
[[nodiscard]] std::unique_ptr<MappingPipeServer> createMappingPipeServer(
    std::string_view token, mapping::MappingRuntime& runtime,
    const std::filesystem::path& client, std::string& error);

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

// False while Windows shows the secure desktop.
[[nodiscard]] bool inputDesktopReachable() noexcept;

} // namespace asb::platform
