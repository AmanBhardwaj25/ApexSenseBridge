#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <sddl.h>

#include "mapping/MappingRuntime.h"
#include "platform/MappingPlatform.h"
#include "platform/SessionControl.h"

#include <array>
#include <atomic>
#include <cstring>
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

bool fileIdentity(const std::filesystem::path& path, FILE_ID_INFO& identity) noexcept {
    // Follows links, so that any spelling of a file answers for the file itself.
    const HANDLE file = CreateFileW(path.c_str(), FILE_READ_ATTRIBUTES,
                                    FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE,
                                    nullptr, OPEN_EXISTING, FILE_ATTRIBUTE_NORMAL, nullptr);
    if (file == INVALID_HANDLE_VALUE) return false;
    const bool read =
        GetFileInformationByHandleEx(file, FileIdInfo, &identity, sizeof(identity)) != FALSE;
    CloseHandle(file);
    return read;
}

// True when the connected process runs the expected file. False whenever that
// cannot be found out.
bool clientRuns(HANDLE pipe, const std::filesystem::path& expected) {
    ULONG id = 0;
    if (!GetNamedPipeClientProcessId(pipe, &id)) return false;
    const HANDLE process = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, FALSE, id);
    if (!process) return false;
    std::vector<wchar_t> image(32768);
    DWORD length = static_cast<DWORD>(image.size());
    const bool named = QueryFullProcessImageNameW(process, 0, image.data(), &length) != FALSE;
    CloseHandle(process);
    FILE_ID_INFO actual{}, wanted{};
    return named && fileIdentity(std::wstring(image.data(), length), actual) &&
           fileIdentity(expected, wanted) &&
           actual.VolumeSerialNumber == wanted.VolumeSerialNumber &&
           std::memcmp(&actual.FileId, &wanted.FileId, sizeof(actual.FileId)) == 0;
}

class WindowsMappingPipeServer final : public MappingPipeServer {
public:
    WindowsMappingPipeServer(mapping::MappingRuntime& runtime, HANDLE pipe,
                             std::filesystem::path client)
        : runtime_(runtime), pipe_(pipe), client_(std::move(client)) {}

    std::optional<std::string> takeLogLine() override {
        // Said once: a program that keeps trying must not fill the log.
        int pending = 1;
        if (!refused_.compare_exchange_strong(pending, 2)) return std::nullopt;
        return "Controller mapping refused a program that is not this installation's Tray.";
    }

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
            // Before any byte of it is read.
            if (!clientRuns(pipe_, client_)) {
                int none = 0;
                refused_.compare_exchange_strong(none, 1);
                DisconnectNamedPipe(pipe_);
                // So that trying again and again does not spin this thread.
                if (WaitForSingleObject(stop_, 250) == WAIT_OBJECT_0) stopped_ = true;
                continue;
            }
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
    const std::filesystem::path client_;
    std::atomic_int refused_{0}; // 0 none, 1 to be logged, 2 logged
    std::thread thread_;
};

} // namespace

std::filesystem::path trayImagePath() {
    std::vector<wchar_t> own(32768);
    const DWORD length = GetModuleFileNameW(nullptr, own.data(), static_cast<DWORD>(own.size()));
    // Empty when unknown: no client is then accepted.
    if (length == 0 || length >= own.size()) return {};
    return std::filesystem::path(std::wstring(own.data(), length)).parent_path() /
           L"ApexSenseBridgeTray.exe";
}

std::unique_ptr<MappingPipeServer> createMappingPipeServer(
    std::string_view token, mapping::MappingRuntime& runtime,
    const std::filesystem::path& client, std::string& error) {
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
    auto server = std::make_unique<WindowsMappingPipeServer>(runtime, pipe, client);
    if (!server->start(error)) return nullptr;
    return server;
}

} // namespace asb::platform
