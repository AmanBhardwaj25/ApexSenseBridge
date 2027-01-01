// The bridge-stream command: a session on the stream host's pad, with no APEX.
// The APEX session is bridge-triggers; the two share nothing at run time but the
// rule that only one engine runs.
#include "cli/Commands.h"
#include "cli/CommandSupport.h"

#include <iostream>
#include <string>

#ifdef _WIN32

#define WIN32_LEAN_AND_MEAN
#include <windows.h>
#include <shellapi.h>
#include <timeapi.h>

#include "controller/VirtualController.h"
#include "mapping/MappingRuntime.h"
#include "platform/MappingPlatform.h"
#include "platform/PhysicalControllerIsolation.h"
#include "platform/SessionControl.h"
#include "platform/SessionTuning.h"
#include "platform/StreamPad.h"
#include "stream/StreamOptions.h"
#include "stream/StreamSession.h"

#include <algorithm>
#include <chrono>
#include <filesystem>
#include <memory>
#include <thread>
#include <vector>

namespace asb::cli {
namespace {

class WindowsPads final : public stream::Pads {
public:
    std::vector<stream::PadInfo> list() override {
        return stream::viGEmXboxPads(platform::listXusbDevices());
    }
    std::unique_ptr<platform::StreamPad> open(const stream::PadInfo& pad) override {
        return platform::openXusbPad(pad.path);
    }
};

class HidHideHiding final : public stream::Hiding {
public:
    HidHideHiding(std::string token, std::function<bool()> stopRequested)
        : token_(std::move(token)), stopRequested_(std::move(stopRequested)) {}
    bool hide(const std::vector<std::wstring>& nodes, std::string& error) override {
        return isolation_.activateDevices(nodes, token_, error, stopRequested_);
    }
    bool refresh(const std::vector<std::wstring>& nodes, std::string& error) override {
        return isolation_.refreshDevices(nodes, error);
    }
    bool restore(std::string& error) override { return isolation_.restore(error); }

private:
    platform::TemporaryPhysicalControllerIsolation isolation_;
    std::string token_;
    std::function<bool()> stopRequested_;
};

std::filesystem::path besideThisProgram(const wchar_t* name) {
    wchar_t path[MAX_PATH * 4]{};
    const auto length = GetModuleFileNameW(nullptr, path, static_cast<DWORD>(std::size(path)));
    if (length == 0 || length >= std::size(path)) return {};
    return std::filesystem::path(path).parent_path() / name;
}

// Runs the check program and reads what it printed.
stream::VisibilityReport runVisibilityCheck(const stream::PadInfo& pad) {
    stream::VisibilityReport failed;
    const auto program = besideThisProgram(L"ApexSenseBridgeCheck.exe");
    std::wstring command = L"\"" + program.wstring() + L"\"";
    for (const auto& node : pad.nodes) command += L" \"" + node + L"\"";

    SECURITY_ATTRIBUTES inherit{sizeof(inherit), nullptr, TRUE};
    HANDLE read = nullptr;
    HANDLE write = nullptr;
    if (!CreatePipe(&read, &write, &inherit, 1U << 16)) return failed;
    SetHandleInformation(read, HANDLE_FLAG_INHERIT, 0);
    STARTUPINFOW startup{};
    startup.cb = sizeof(startup);
    startup.dwFlags = STARTF_USESTDHANDLES;
    startup.hStdOutput = write;
    startup.hStdError = write;
    PROCESS_INFORMATION process{};
    const bool started = CreateProcessW(program.c_str(), command.data(), nullptr, nullptr, TRUE,
                                        CREATE_NO_WINDOW, nullptr, nullptr, &startup,
                                        &process) != FALSE;
    CloseHandle(write);
    std::string output;
    if (started) {
        // The output is a few lines, well within the pipe's buffer.
        if (WaitForSingleObject(process.hProcess, 10000) != WAIT_OBJECT_0) {
            TerminateProcess(process.hProcess, 1);
        } else {
            char buffer[512];
            DWORD size = 0;
            while (ReadFile(read, buffer, sizeof(buffer), &size, nullptr) && size != 0) {
                output.append(buffer, size);
            }
        }
        CloseHandle(process.hThread);
        CloseHandle(process.hProcess);
    }
    CloseHandle(read);
    auto report = stream::parseVisibility(output);
    if (!started) report.notes.push_back("ApexSenseBridgeCheck.exe could not be run.");
    return report;
}

std::vector<std::wstring> wideArguments() {
    int count = 0;
    auto* values = CommandLineToArgvW(GetCommandLineW(), &count);
    std::vector<std::wstring> result;
    // The program and the command names come first.
    for (int i = 2; values && i < count; ++i) result.emplace_back(values[i]);
    if (values) LocalFree(values);
    return result;
}

} // namespace

int commandBridgeStream() {
    namespace platform = asb::platform;
    using Clock = std::chrono::steady_clock;
    g_stopRequested.store(false, std::memory_order_relaxed);
    installConsoleHandler();

    stream::StreamOptions options;
    std::string error;
    if (!stream::parseStreamOptions(wideArguments(), options, error)) {
        std::cerr << error << '\n';
        return 1;
    }
    // One engine at a time: the APEX session and this one never run together.
    auto globalStop = platform::createGlobalSessionStop(error);
    if (!globalStop) {
        std::cerr << "Bridge session ownership failed: " << error << '\n';
        return 13;
    }
    platform::ControllerRecoveryReport recovery;
    if (!platform::TemporaryPhysicalControllerIsolation::recoverPending(recovery, error)) {
        std::cerr << "Warning: pending controller recovery is incomplete: " << error << '\n';
    }
    if (!recovery.notice.empty()) std::cout << recovery.notice << '\n';

    std::unique_ptr<platform::SessionControl> control;
    std::unique_ptr<platform::SessionTuning> tuning;
    if (options.sessionToken) {
        control = platform::connectSessionControl(*options.sessionToken, options.ownerProcessId,
                                                  error);
        if (!control ||
            !control->publish(platform::SessionPhase::Starting, 0,
                              "Bridge initialization started.", error)) {
            std::cerr << "Bridge session IPC connection failed: " << error << '\n';
            return 13;
        }
        std::string tuningError;
        tuning = platform::createSessionTuning(*options.sessionToken, tuningError);
        if (!tuning) std::cerr << "Live tuning is unavailable: " << tuningError << '\n';
    }
    const auto fail = [&control](int exitCode, const std::string& message) {
        std::cerr << message << '\n';
        if (control) {
            std::string ignored;
            (void)control->publish(platform::SessionPhase::Failed, exitCode, message, ignored);
            (void)control->signalReady(ignored);
        }
        return exitCode;
    };
    const std::function<bool()> stopRequested = [&] {
        return g_stopRequested.load(std::memory_order_relaxed) || globalStop->stopRequested() ||
               (control && control->stopRequested());
    };

    WindowsPads pads;
    HidHideHiding hiding(options.sessionToken.value_or(std::string()), stopRequested);
    auto gamepad = asb::controller::createViiperGamepad(options.viiper);
    const auto log = [](const std::string& line) { std::cout << line << std::endl; };
    stream::StreamSession session(
        {pads, hiding, runVisibilityCheck, *gamepad, log, stopRequested}, options.session);
    // A pad that has just arrived may still be getting its devices.
    for (int i = 0; i < 30 && !stopRequested(); ++i) {
        const auto listed = pads.list();
        if (std::any_of(listed.begin(), listed.end(), [&](const stream::PadInfo& pad) {
                return pad.instanceId == options.session.pad;
            })) break;
        std::this_thread::sleep_for(std::chrono::milliseconds(100));
    }
    if (!session.start(error)) return fail(5, error);

    std::function<std::optional<std::string>()> mappingLog;
    std::unique_ptr<asb::mapping::MappingRuntime> mapping;
    std::unique_ptr<platform::MappingPipeServer> pipe;
    if (control) {
        std::optional<unsigned> modeSource;
        if (options.session.modeButton) {
            modeSource = asb::mapping::source::kM1 +
                         static_cast<unsigned>(*options.session.modeButton);
        }
        auto output = platform::createMappingOutput(options.mappingSendInput);
        mappingLog = std::move(output.takeLogLine);
        mapping = std::make_unique<asb::mapping::MappingRuntime>(modeSource,
                                                                 std::move(output.injector));
        mapping->setTrayKeyGate([] { return platform::inputDesktopReachable(); });
        std::string pipeError;
        pipe = platform::createMappingPipeServer(*options.sessionToken, *mapping,
                                                 platform::trayImagePath(), pipeError);
        if (!pipe) {
            std::cerr << "Controller mapping is unavailable: " << pipeError << '\n';
            mapping.reset();
        }
    }
    session.setMapping(mapping.get());

    platform::SessionTuningController controllerState;
    const auto publishController = [&] {
        controllerState.appliedType = static_cast<std::uint32_t>(session.type());
        if (tuning) tuning->publishController(controllerState);
    };
    const auto publishApplied = [&](std::uint32_t sequence) {
        if (!tuning) return;
        platform::SessionTuningApplied applied;
        applied.requestSequence = sequence;
        applied.triggerStrengthPercent = 100;
        applied.vibrationStrengthPercent = session.settings().vibrationPercent;
        applied.apexProfileSlot = platform::kSessionTuningNoSlot;
        applied.rearButtonMap =
            platform::encodeSessionTuningRearMap(session.settings().rearBindings);
        tuning->publishApplied(applied);
    };
    publishApplied(0);
    publishController();

    // The Tray reads which of the two it is from the message.
    bool announcedExposed = false;
    const auto publishReady = [&] {
        announcedExposed = session.exposed();
        return !control || control->publish(platform::SessionPhase::Ready, 0,
                                            announcedExposed ? "ASB_READY|stream-visible"
                                                             : "ASB_READY|stream",
                                            error);
    };
    if (!publishReady() || (control && !control->signalReady(error))) {
        return fail(13, "Bridge session readiness notification failed: " + error);
    }
    if (control) control->markProgress(platform::SessionProgress::RuntimeReady);
    std::cout << "Stream controller session running." << std::endl;

    // 1 ms timer resolution, so that the short sleep below is short.
    timeBeginPeriod(1);
    int result = 0;
    bool present = true;
    std::uint32_t reportedType = static_cast<std::uint32_t>(session.type());
    std::uint32_t savedAcknowledged = 0;
    while (!stopRequested()) {
        if (tuning) {
            platform::SessionTuningRequest request;
            if (tuning->poll(request)) {
                platform::SessionTuningLimits limits;
                const auto change = platform::interpretSessionTuningRequest(request, limits);
                if (change.vibrationStrengthPercent) {
                    session.setVibrationPercent(*change.vibrationStrengthPercent);
                }
                if (change.rearButtonBindings) {
                    auto bindings = session.settings().rearBindings;
                    platform::rear::replaceBackButtons(*change.rearButtonBindings, bindings);
                    session.setRearBindings(bindings);
                }
                publishApplied(request.sequence);
            }
            if (const auto requested = tuning->takeControllerRequest(); requested != 0) {
                auto state = platform::kControllerSwitchRejected;
                if (const auto type = asb::controller::controllerTypeFromValue(requested)) {
                    const auto switched = session.requestType(*type);
                    using Result = stream::StreamSession::SwitchResult;
                    state = switched == Result::Switched   ? platform::kControllerSwitched
                            : switched == Result::Reverted ? platform::kControllerSwitchReverted
                                                           : platform::kControllerSwitchFailed;
                }
                controllerState.switchResult = state;
                ++controllerState.switchCounter;
                reportedType = static_cast<std::uint32_t>(session.type());
                publishController();
            }
            const auto acknowledged = tuning->saveAcknowledged();
            if (acknowledged != savedAcknowledged &&
                acknowledged == controllerState.saveRequestCounter) {
                savedAcknowledged = acknowledged;
                session.pulse(2, Clock::now());
            }
        }
        if (mappingLog) {
            if (const auto line = mappingLog()) log(*line);
        }
        if (pipe) {
            if (const auto line = pipe->takeLogLine()) log(*line);
        }
        if (!session.step(Clock::now(), error)) {
            std::cerr << error << '\n';
            result = 6;
            break;
        }
        // Switches made with the controller itself.
        if (static_cast<std::uint32_t>(session.type()) != reportedType) {
            reportedType = static_cast<std::uint32_t>(session.type());
            controllerState.switchResult = platform::kControllerSwitched;
            ++controllerState.switchCounter;
            publishController();
        }
        if (session.takeSaveRequest()) {
            ++controllerState.saveRequestCounter;
            publishController();
        }
        if (session.exposed() != announcedExposed) (void)publishReady();
        if (control && session.padPresent() != present) {
            present = session.padPresent();
            if (present) control->clearProgress(platform::SessionProgress::PhysicalLost);
            else control->markProgress(platform::SessionProgress::PhysicalLost);
        }
        std::this_thread::sleep_for(std::chrono::milliseconds(present ? 2 : 50));
    }
    timeEndPeriod(1);

    // The virtual controller goes first, then the stream's pad is given back.
    session.stop();
    if (mapping) {
        mapping->releaseAll();
        mapping->flushOutput();
        mapping->shutdown();
        session.setMapping(nullptr);
        pipe.reset();
        mapping.reset();
    }
    if (control) {
        std::string ignored;
        (void)control->publish(result == 0 ? platform::SessionPhase::Stopped
                                           : platform::SessionPhase::Failed,
                               result, result == 0 ? "Bridge stopped." : error, ignored);
    }
    return result;
}

} // namespace asb::cli

#else

namespace asb::cli {

int commandBridgeStream() {
    std::cerr << "bridge-stream is only available on Windows.\n";
    return 1;
}

} // namespace asb::cli

#endif
