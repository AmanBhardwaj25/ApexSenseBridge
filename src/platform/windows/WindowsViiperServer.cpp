#define WIN32_LEAN_AND_MEAN
#include <windows.h>

#include "platform/windows/WindowsViiperServer.h"

#include <array>

namespace asb::platform {
namespace {

// ABI from VIIPER v0.9.0 lib/viiper/server.go.
struct USBServerConfig {
    char* address;
    std::uint64_t connectionTimeoutMilliseconds;
    std::uint64_t deviceHandlerConnectTimeoutMilliseconds;
    std::uint32_t writeBatchFlushIntervalMilliseconds;
};

} // namespace

std::shared_ptr<ViiperServer> ViiperServer::acquire(void* library) {
    using NewFn = std::uint8_t(__cdecl*)(USBServerConfig*, std::uintptr_t*, void*);
    static std::mutex mutex;
    static std::weak_ptr<ViiperServer> current;
    std::lock_guard lock(mutex);
    if (auto server = current.lock()) return server;

    const auto module = static_cast<HMODULE>(library);
    const auto start = reinterpret_cast<NewFn>(
        GetProcAddress(module, "NewUSBServerASBLoopback"));
    const auto close = reinterpret_cast<CloseFn>(GetProcAddress(module, "CloseUSBServer"));
    if (!start || !close) return nullptr;

    std::array<char, 3> address{':', '0', '\0'};
    USBServerConfig config{};
    config.address = address.data();
    config.connectionTimeoutMilliseconds = 30000;
    config.deviceHandlerConnectTimeoutMilliseconds = 5000;
    config.writeBatchFlushIntervalMilliseconds = 1;
    std::uintptr_t handle = 0;
    if (!start(&config, &handle, nullptr) || handle == 0) return nullptr;
    std::shared_ptr<ViiperServer> server(new ViiperServer(handle, close));
    current = server;
    return server;
}

std::mutex& ViiperServer::changes() {
    static std::mutex mutex;
    return mutex;
}

ViiperServer::~ViiperServer() { (void)close_(handle_); }

} // namespace asb::platform
