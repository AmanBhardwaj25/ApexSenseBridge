#pragma once

#include <cstdint>
#include <memory>
#include <mutex>

namespace asb::platform {

// The in-process libVIIPER USB server, shared by the virtual controller and the
// virtual keyboard and mouse. It runs while anyone holds it.
class ViiperServer {
public:
    // library is the loaded libVIIPER.dll. Null when the server cannot start.
    [[nodiscard]] static std::shared_ptr<ViiperServer> acquire(void* library);
    // Held while a bus or a device is added or removed: libVIIPER does not
    // guard those against each other.
    [[nodiscard]] static std::mutex& changes();

    ~ViiperServer();
    ViiperServer(const ViiperServer&) = delete;
    ViiperServer& operator=(const ViiperServer&) = delete;
    [[nodiscard]] std::uintptr_t handle() const noexcept { return handle_; }

private:
    using CloseFn = std::uint8_t(__cdecl*)(std::uintptr_t);
    ViiperServer(std::uintptr_t handle, CloseFn close) : handle_(handle), close_(close) {}

    std::uintptr_t handle_;
    CloseFn close_;
};

} // namespace asb::platform
