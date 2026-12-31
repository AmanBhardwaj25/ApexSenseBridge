#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <sddl.h>

#include "mapping/MappingRuntime.h"
#include "platform/MappingPlatform.h"
#include "platform/SessionControl.h"

#include <array>
#include <thread>
#include <vector>

namespace asb::platform {
namespace {

std::string lastError(std::string_view operation) {
    return std::string(operation) + " failed with Windows error " +
           std::to_string(GetLastError()) + '.';
}

// Access for the current user and nobody else.
PSECURITY_DESCRIPTOR currentUserDescriptor(std::string& error) {
    HANDLE token = nullptr;
    if (!OpenProcessToken(GetCurrentProcess(), TOKEN_QUERY, &token)) {
        error = lastError("OpenProcessToken");
        return nullptr;
    }
    DWORD size = 0;
    GetTokenInformation(token, TokenUser, nullptr, 0, &size);
    std::vector<BYTE> buffer(size);
    LPWSTR sid = nullptr;
    const bool found =
        size != 0 && GetTokenInformation(token, TokenUser, buffer.data(), size, &size) &&
        ConvertSidToStringSidW(reinterpret_cast<TOKEN_USER*>(buffer.data())->User.Sid, &sid);
    CloseHandle(token);
    if (!found) {
        error = lastError("Reading the current user");
        return nullptr;
    }
    const std::wstring sddl = std::wstring(L"D:P(A;;GA;;;") + sid + L")";
    LocalFree(sid);
    PSECURITY_DESCRIPTOR descriptor = nullptr;
    if (!ConvertStringSecurityDescriptorToSecurityDescriptorW(
            sddl.c_str(), SDDL_REVISION_1, &descriptor, nullptr)) {
        error = lastError("Building the pipe security descriptor");
        return nullptr;
    }
    return descriptor;
}

class WindowsMappingPipeServer final : public MappingPipeServer {
public:
    WindowsMappingPipeServer(mapping::MappingRuntime& runtime, HANDLE pipe) noexcept
        : runtime_(runtime), pipe_(pipe) {}

    bool start(std::string& error) {
        for (HANDLE* event : {&stop_, &wake_}) {
            *event = CreateEventW(nullptr, FALSE, FALSE, nullptr);
        }
        for (HANDLE* event : {&readEvent_, &writeEvent_}) {
            *event = CreateEventW(nullptr, TRUE, FALSE, nullptr);
        }
        if (!stop_ || !wake_ || !readEvent_ || !writeEvent_) {
            error = lastError("CreateEvent(mapping pipe)");
            return false;
        }
        runtime_.outgoing().setWake([wake = wake_] { SetEvent(wake); });
        thread_ = std::thread([this] { run(); });
        return true;
    }

    ~WindowsMappingPipeServer() override {
        runtime_.closeInbox();
        if (thread_.joinable()) {
            SetEvent(stop_);
            thread_.join();
        }
        runtime_.outgoing().setWake({});
        for (const HANDLE handle : {pipe_, stop_, wake_, readEvent_, writeEvent_}) {
            if (handle && handle != INVALID_HANDLE_VALUE) CloseHandle(handle);
        }
    }

private:
    // Cancels and waits, so the buffers can be reused or freed.
    void cancel(OVERLAPPED& overlapped, bool& pending) noexcept {
        if (!pending) return;
        CancelIoEx(pipe_, &overlapped);
        DWORD ignored = 0;
        GetOverlappedResult(pipe_, &overlapped, &ignored, TRUE);
        pending = false;
    }

    bool connect() {
        OVERLAPPED overlapped{};
        overlapped.hEvent = readEvent_;
        ResetEvent(readEvent_);
        if (ConnectNamedPipe(pipe_, &overlapped)) return true;
        const DWORD code = GetLastError();
        if (code == ERROR_PIPE_CONNECTED) return true;
        if (code != ERROR_IO_PENDING) {
            // A client that left before it was accepted, or a lasting fault.
            DisconnectNamedPipe(pipe_);
            if (WaitForSingleObject(stop_, 100) == WAIT_OBJECT_0) stopped_ = true;
            return false;
        }
        const std::array<HANDLE, 2> handles{stop_, readEvent_};
        bool pending = true;
        if (WaitForMultipleObjects(2, handles.data(), FALSE, INFINITE) != WAIT_OBJECT_0 + 1) {
            stopped_ = true;
            cancel(overlapped, pending);
            return false;
        }
        DWORD ignored = 0;
        return GetOverlappedResult(pipe_, &overlapped, &ignored, FALSE) != FALSE;
    }

    void serve() {
        OVERLAPPED reading{}, writing{};
        reading.hEvent = readEvent_;
        writing.hEvent = writeEvent_;
        bool readPending = false, writePending = false;
        std::array<char, 4096> input{};
        std::string output;
        std::uint64_t ticket = 0;

        for (;;) {
            if (!readPending) {
                ResetEvent(readEvent_);
                if (!ReadFile(pipe_, input.data(), static_cast<DWORD>(input.size()), nullptr,
                              &reading) && GetLastError() != ERROR_IO_PENDING) {
                    break;
                }
                readPending = true;
            }
            if (!writePending && runtime_.outgoing().pop(output, ticket)) {
                ResetEvent(writeEvent_);
                if (!WriteFile(pipe_, output.data(), static_cast<DWORD>(output.size()), nullptr,
                               &writing) && GetLastError() != ERROR_IO_PENDING) {
                    break;
                }
                writePending = true;
            }
            const std::array<HANDLE, 4> handles{stop_, wake_, readEvent_, writeEvent_};
            const DWORD count = writePending ? 4 : 3;
            const DWORD result = WaitForMultipleObjects(count, handles.data(), FALSE, INFINITE);
            if (result == WAIT_OBJECT_0 || result >= WAIT_OBJECT_0 + count) {
                stopped_ = true;
                break;
            }
            DWORD transferred = 0;
            // Check both, so neither side can starve the other.
            if (writePending && WaitForSingleObject(writeEvent_, 0) == WAIT_OBJECT_0) {
                writePending = false;
                if (!GetOverlappedResult(pipe_, &writing, &transferred, FALSE)) break;
                runtime_.outgoing().markWritten(ticket);
            }
            if (WaitForSingleObject(readEvent_, 0) == WAIT_OBJECT_0) {
                readPending = false;
                if (!GetOverlappedResult(pipe_, &reading, &transferred, FALSE)) break;
                runtime_.clientData(std::string_view(input.data(), transferred));
            }
        }
        cancel(reading, readPending);
        cancel(writing, writePending);
    }

    void run() {
        while (!stopped_ && WaitForSingleObject(stop_, 0) != WAIT_OBJECT_0) {
            if (!connect()) continue;
            runtime_.clientConnected();
            serve();
            runtime_.clientDisconnected();
            DisconnectNamedPipe(pipe_);
        }
    }

    mapping::MappingRuntime& runtime_;
    HANDLE pipe_ = INVALID_HANDLE_VALUE;
    HANDLE stop_ = nullptr;
    HANDLE wake_ = nullptr;
    HANDLE readEvent_ = nullptr;
    HANDLE writeEvent_ = nullptr;
    bool stopped_ = false; // server thread only
    std::thread thread_;
};

} // namespace

std::unique_ptr<MappingPipeServer> createMappingPipeServer(
    std::string_view token, mapping::MappingRuntime& runtime, std::string& error) {
    if (!isValidSessionToken(token)) {
        error = "The mapping channel requires a valid session token.";
        return nullptr;
    }
    PSECURITY_DESCRIPTOR descriptor = currentUserDescriptor(error);
    if (!descriptor) return nullptr;
    SECURITY_ATTRIBUTES attributes{sizeof(attributes), descriptor, FALSE};
    const auto narrow = mappingPipeName(token);
    const std::wstring name(narrow.begin(), narrow.end());
    const HANDLE pipe = CreateNamedPipeW(
        name.c_str(),
        PIPE_ACCESS_DUPLEX | FILE_FLAG_OVERLAPPED | FILE_FLAG_FIRST_PIPE_INSTANCE,
        PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT | PIPE_REJECT_REMOTE_CLIENTS,
        1, 64 * 1024, 64 * 1024, 0, &attributes);
    if (pipe == INVALID_HANDLE_VALUE) error = lastError("CreateNamedPipe(mapping)");
    LocalFree(descriptor);
    if (pipe == INVALID_HANDLE_VALUE) return nullptr;
    auto server = std::make_unique<WindowsMappingPipeServer>(runtime, pipe);
    if (!server->start(error)) return nullptr;
    return server;
}

} // namespace asb::platform
